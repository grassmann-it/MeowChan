using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MeowChan.Tests;

public sealed class DownloadQueueRangeRetryTests
{
    private static readonly byte[] Payload = WithMp4Header(Enumerable.Range(0, 2048).Select(i => (byte)(i % 251)).ToArray());
    private const int Offset = 1024;
    private const string ETag = "\"first\"";
    private static readonly DateTimeOffset LastModified = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("resume")]
    [InlineData("last-modified")]
    [InlineData("ignored")]
    [InlineData("changed-etag")]
    [InlineData("wrong-offset")]
    [InlineData("wrong-total")]
    [InlineData("unsatisfiable")]
    public async Task RetryPublishesTheCompleteObjectAndItsHash(string reply)
    {
        ConcurrentQueue<(string? Range, string? IfRange)> requests = new();
        using InterruptedBody body = new(Payload[..Offset]);
        byte[] replacement = reply is "resume" or "last-modified" ? Payload : WithMp4Header(Payload.Reverse().ToArray());
        bool useDate = reply == "last-modified";
        int calls = 0;
        await using (Rig rig = new((request, _) =>
        {
            requests.Enqueue((request.Headers.Range?.ToString(), request.Headers.IfRange?.ToString()));
            return Task.FromResult(Interlocked.Increment(ref calls) switch
            {
                1 => Response(new StreamContent(body), 0, useDate),
                2 when reply == "unsatisfiable" => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable),
                2 when reply != "ignored" => Response(new ByteArrayContent(Payload[Offset..]),
                    reply == "wrong-offset" ? Offset - 1 : Offset, useDate,
                    reply == "changed-etag" ? "\"changed\"" : ETag, reply == "wrong-total" ? Payload.Length + 1 : Payload.Length),
                _ => Response(new ByteArrayContent(replacement), 0, useDate, "\"replacement\"")
            });
        }))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            await rig.WaitForAttemptAsync(0, Offset);
            Assert.False(File.Exists(rig.Item.DestinationPath));
            Assert.Null(rig.Row.CommittedAssetId);
            Assert.Equal(MediaWorkFailureReason.ResponseEnded, rig.Row.FailureReason);
            Assert.Null(rig.Row.Failure);
            Assert.Equal(2, body.Reads);
            Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(Assert.Single(rig.Partials())));
            LogEvent warning = Assert.Single(rig.TransferWarnings);
            Assert.Equal(LogEventLevel.Warning, warning.Level);
            Assert.Null(warning.Exception);
            Assert.Equal("stub.test", Assert.IsType<ScalarValue>(warning.Properties["Host"]).Value);
            Assert.Equal(0, Assert.IsType<ScalarValue>(warning.Properties["Attempt"]).Value);
            Assert.Equal(3, Assert.IsType<ScalarValue>(warning.Properties["MaxAttempts"]).Value);
            Assert.Equal(rig.Row.DueAt, Assert.IsType<ScalarValue>(warning.Properties["DueAt"]).Value);
            Assert.Equal("1 KiB (1024 bytes)", Assert.IsType<ScalarValue>(warning.Properties["Received"]).Value);
            Assert.Equal("2 KiB (2048 bytes)", Assert.IsType<ScalarValue>(warning.Properties["Expected"]).Value);
            LogEvent attempt = Assert.Single(rig.TransferFailures);
            Assert.Equal(LogEventLevel.Debug, attempt.Level);
            var failure = Assert.IsType<HttpIOException>(attempt.Exception);
            Assert.DoesNotContain("ProfileBodyStream.DisposeAsync", failure.StackTrace, StringComparison.Ordinal);

            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
            await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
            Assert.Equal(replacement, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
            var media = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(rig.Item.DestinationPath)!);
            MediaAssetReference asset = Assert.Single(media.GetPage());
            Assert.Equal(rig.Row.CommittedAssetId, asset.AssetId);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), asset.Sha256, ignoreCase: true);
            Assert.Empty(rig.Partials());
            var sent = requests.ToArray();
            Assert.Equal(reply is "resume" or "last-modified" or "ignored" ? 2 : 3, sent.Length);
            Assert.Equal((null, null), sent[0]);
            Assert.Equal(($"bytes={Offset}-", useDate ? LastModified.ToString("R") : ETag), sent[1]);
            if (sent.Length == 3) Assert.Equal((null, null), sent[2]);
        }
    }

    [Fact]
    public async Task ThreeGrowingPrefixesLeaveTheRetryBudgetAvailableUntilTheCompleteHashIsPublished()
    {
        const int Chunk = 256;
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            int offset = (Interlocked.Increment(ref calls) - 1) * Chunk;
            HttpContent content = offset == 3 * Chunk ? new ByteArrayContent(Payload[offset..])
                : new StreamContent(new MemoryStream(Payload[offset..(offset + Chunk)]));
            return Task.FromResult(Response(content, offset));
        });
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        for (int offset = Chunk; offset <= 3 * Chunk; offset += Chunk)
        {
            await rig.WaitForAttemptAsync(0, offset);
            Assert.Equal(Payload[..offset], await File.ReadAllBytesAsync(Assert.Single(rig.Partials())));
            Assert.False(File.Exists(rig.Item.DestinationPath));
            Assert.Null(rig.Row.CommittedAssetId);
            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        }
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(rig.Item.DestinationPath)!);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        Assert.Equal(rig.Row.CommittedAssetId, asset.AssetId);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Payload)), asset.Sha256, ignoreCase: true);
        Assert.Equal<string?>([null, "bytes=256-", "bytes=512-", "bytes=768-"], ranges);
        Assert.Null(rig.Row.ResumeReceipt);
        Assert.Empty(rig.Partials());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeAttemptsWithoutProgressStopAndManualRetryStartsFresh(bool startWithPrefix)
    {
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using (Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            int attempt = Interlocked.Increment(ref calls);
            byte[] prefix = startWithPrefix && attempt == 1 ? Payload[..Offset] : [];
            int offset = startWithPrefix && attempt is >= 2 and <= 4 ? Offset : 0;
            return Task.FromResult(Response(new StreamContent(new InterruptedBody(prefix)), offset));
        }))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            if (startWithPrefix)
            {
                await rig.WaitForAttemptAsync(0, Offset);
                await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
            }
            await rig.WaitForAttemptAsync(1);
            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
            await rig.WaitForAttemptAsync(2);
            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(5));
            await rig.WaitForAttemptAsync(3);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, rig.Row.Status);
            Assert.Null(rig.Row.DueAt);
            Assert.Null(rig.Row.CommittedAssetId);
            Assert.False(File.Exists(rig.Item.DestinationPath));
            Assert.Null(rig.Row.ResumeReceipt);
            Assert.Empty(rig.Partials());
            Assert.Equal(["Waiting", "NeedsIntervention"],
                rig.TransferWarnings.Select(log => Assert.IsType<ScalarValue>(log.Properties["Status"]).Value?.ToString()));
            Assert.All(rig.TransferWarnings, log => Assert.Null(log.Exception));
            Assert.Equal(startWithPrefix ? 4 : 3, rig.TransferFailures.Count());
            Assert.All(rig.TransferFailures, log => Assert.Equal(LogEventLevel.Debug, log.Level));

            Assert.Equal(1, rig.Queue.RequestMediaRetry(rig.Item.Thread));
            await rig.WaitForAttemptAsync(4);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, rig.Row.Status);
            string range = $"bytes={Offset}-";
            Assert.Equal(startWithPrefix ? [null, range, range, range, null] : new string?[4], ranges.ToArray());
            Assert.Empty(rig.Partials());
        }
    }

    [Fact]
    public async Task ChangedRetryPolicyAppliesAtNextFailureWithoutReschedulingJournaledDeadline()
    {
        await using Rig rig = new((_, _) => Task.FromResult(Response(new StreamContent(new InterruptedBody([])), 0)),
            persistent: true);
        rig.Queue.SetDownloadRetryPolicy(new(3, 2, 5));
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(1);
        DateTimeOffset? originalDueAt = rig.Row.DueAt;
        Assert.NotNull(originalDueAt);

        rig.Queue.SetDownloadRetryPolicy(new(4, 7, 11));
        Assert.Equal(originalDueAt, rig.Row.DueAt);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(2));
        await rig.WaitForAttemptAsync(2);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(11));
        await rig.WaitForAttemptAsync(3);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(11));
        await rig.WaitForAttemptAsync(4);
        Assert.Equal(MediaWorkStatus.NeedsIntervention, rig.Row.Status);
        Assert.Null(rig.Row.DueAt);
    }

    [Fact]
    public async Task RestoredOverBudget404BecomesTerminalBeforeItsOldDueTimeAndCanBeRepaired()
    {
        int requests = 0;
        await using Rig rig = new((_, _) => Task.FromResult(Interlocked.Increment(ref requests) == 1
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Response(new ByteArrayContent(Payload), 0)), persistent: true);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(1);
        await rig.RestartAsync((store, row) => Assert.True(store.CommitMedia(row with { Attempts = 14, ConsecutiveNotFound = 14 })));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Expired);
        Assert.Equal(MediaWorkFailureReason.SourceRemoved, rig.Row.FailureReason);
        Assert.Null(rig.Row.DueAt);
        Assert.Equal(14, rig.Row.Attempts);
        Assert.Equal(14, rig.Row.ConsecutiveNotFound);
        Assert.False(rig.Queue.TryEnqueue(rig.Item));
        Assert.Equal(1, requests);

        await rig.RestartAsync((_, row) =>
        {
            Assert.Equal(MediaWorkStatus.Expired, row.Status);
            Assert.Equal(MediaWorkFailureReason.SourceRemoved, row.FailureReason);
        });
        Assert.Equal(1, rig.Queue.RequestMediaRetry(rig.Item.Thread, rig.Item.MediaIdentifier));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal(2, requests);
        Assert.Equal(0, rig.Row.ConsecutiveNotFound);
        Assert.Null(rig.Row.FailureReason);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
    }

    [Fact]
    public async Task MissingMediaLogsOnlyStatusChangesAtWarningLevel()
    {
        await using Rig rig = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Gone)));
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(1);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(15));
        await rig.WaitForAttemptAsync(2);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(30));
        await rig.WaitForAttemptAsync(3);

        Assert.Equal(MediaWorkFailureReason.SourceRemoved, rig.Row.FailureReason);
        Assert.Equal(["Waiting", "Expired"],
            rig.TransferWarnings.Select(log => Assert.IsType<ScalarValue>(log.Properties["Status"]).Value?.ToString()));
        Assert.All(rig.TransferWarnings, log => Assert.Null(log.Exception));
        Assert.Equal(3, rig.TransferFailures.Count());
        Assert.All(rig.TransferFailures, log =>
        {
            Assert.Equal(LogEventLevel.Debug, log.Level);
            Assert.Equal(HttpStatusCode.Gone, Assert.IsType<HttpRequestException>(log.Exception).StatusCode);
        });
    }

    [Fact]
    public async Task TransientFailureKeepsItsBackoffAndResetsMissingConfirmations()
    {
        int requests = 0;
        await using Rig rig = new((_, _) => Task.FromResult(new HttpResponseMessage(Interlocked.Increment(ref requests) switch
        {
            1 => HttpStatusCode.NotFound,
            2 => HttpStatusCode.ServiceUnavailable,
            _ => HttpStatusCode.Gone
        })));
        rig.Queue.SetDownloadRetryPolicy(DownloadRetryPolicy.Default with { NotFoundRetries = 1 });
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(1);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(15));
        await rig.WaitForAttemptAsync(2);
        Assert.Equal(0, rig.Row.ConsecutiveNotFound);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(5));
        await rig.WaitForAttemptAsync(3);
        Assert.Equal(1, rig.Row.ConsecutiveNotFound);
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(15));
        await rig.WaitForAttemptAsync(4);
        Assert.Equal(2, rig.Row.ConsecutiveNotFound);
        Assert.Equal(MediaWorkStatus.Expired, rig.Row.Status);
        Assert.Equal(MediaWorkFailureReason.SourceRemoved, rig.Row.FailureReason);
    }

    [Fact]
    public async Task CancellingAWaitingRetryDiscardsItsPrivatePartial()
    {
        await using (Rig rig = new((_, _) => Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0))))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            await rig.WaitForAttemptAsync(0, Offset);
            Assert.Single(rig.Partials());
            await rig.Queue.CancelDownloadsForThreadAsync(rig.Item.Thread);
            Assert.Empty(rig.Partials());
        }
    }

    [Fact]
    public async Task AReplacementMediaRevisionStartsAtZeroEvenWithTheSameHttpValidator()
    {
        ConcurrentQueue<string?> ranges = new();
        byte[] replacement = WithMp4Header(Payload.Reverse().ToArray());
        int calls = 0;
        await using (Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            HttpContent content = Interlocked.Increment(ref calls) == 1
                ? new StreamContent(new InterruptedBody(Payload[..Offset])) : new ByteArrayContent(replacement);
            return Task.FromResult(Response(content, 0));
        }))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            await rig.WaitForAttemptAsync(0, Offset);
            Assert.Single(rig.Partials());
            DownloadItem revised = new(rig.Item.DownloadUri, rig.Item.DestinationPath, rig.Item.ImageBoard,
                rig.Item.Thread, rig.Item.MediaIdentifier, originalFileName: "observed-new-name.mp4")
                { ContentProfileLease = rig.Item.ContentProfileLease };
            Assert.True(rig.Queue.TryEnqueue(revised));
            await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
            Assert.Equal(new string?[2], ranges.ToArray());
            Assert.Equal(replacement, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
            Assert.Empty(rig.Partials());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdmissionAndWorkerProbeTheRemainingBytesEvenWithoutProviderSize(bool providerSizeKnown)
    {
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                return Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0));
            if (Assert.IsType<RangeHeaderValue>(request.Headers.Range).Ranges.Single().From != Offset)
                throw new InvalidOperationException("The retry did not begin at the validated offset.");
            return Task.FromResult(Response(new ByteArrayContent(Payload[Offset..]), Offset));
        }, expectedSize: providerSizeKnown ? Payload.Length : null);
        SpaceProbe space = new(Payload.Length);
        rig.Queue.TargetGate.ProbeOverride = space.ProbeAsync;
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        space.Demands.Clear();
        space.Available = Payload.Length - Offset;

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal(2, calls);
        Assert.Equal([(long?)Payload.Length - Offset, Payload.Length - Offset], space.Demands.ToArray());
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
    }

    [Fact]
    public async Task KnownRemainderCanBlockAdmissionWhenProviderSizeIsMissing()
    {
        int calls = 0;
        await using Rig rig = new((_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1
            ? Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0)
            : Response(new ByteArrayContent(Payload[Offset..]), Offset)));
        SpaceProbe space = new(Payload.Length);
        rig.Queue.TargetGate.ProbeOverride = space.ProbeAsync;
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        space.Available = Payload.Length - Offset - 1;

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Queue.TargetWaitStates.Any(state => state.Reason == "free-space-reserve"));
        Assert.Equal(1, calls);
        Assert.Single(rig.Partials());
        Assert.Equal((long?)Payload.Length - Offset, space.Demands.Last());
        space.Available++;
        await rig.Queue.CheckTargetsAsync();
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FallbackChecksFullDemandBeforeReadingOrRequestingTheFullBody(bool ignoredRange)
    {
        ConcurrentQueue<string?> ranges = new();
        using InterruptedBody ignoredBody = new(Payload);
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            return Task.FromResult(Interlocked.Increment(ref calls) switch
            {
                1 => Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0),
                2 when ignoredRange => Response(new StreamContent(ignoredBody), 0),
                2 => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable),
                _ => Response(new ByteArrayContent(Payload), 0)
            });
        });
        SpaceProbe space = new(Payload.Length);
        rig.Queue.TargetGate.ProbeOverride = space.ProbeAsync;
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        space.Available = Payload.Length - Offset;

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Queue.GetCapacitySnapshot().Active == 0
            && rig.Queue.TargetWaitStates.Any(state => state.Reason == "free-space-reserve"));
        Assert.Equal(2, calls);
        Assert.Equal(0, ignoredBody.Reads);
        Assert.False(File.Exists(rig.Item.DestinationPath));
        Assert.Empty(rig.Partials());
        Assert.Equal(0, rig.Row.Attempts);
        Assert.Equal((long?)Payload.Length, space.Demands.Last());

        space.Available = Payload.Length;
        await rig.Queue.CheckTargetsAsync();
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null, $"bytes={Offset}-", null], ranges);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("old-profile")]
    [InlineData("legacy-receipt")]
    [InlineData("wrong-revision")]
    [InlineData("wrong-volume")]
    [InlineData("invalid-validator")]
    [InlineData("replaced-file")]
    public async Task RestartVerifiesTheReceiptBeforeReusingThePrefix(string receiptState)
    {
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            long? offset = request.Headers.Range?.Ranges.Single().From;
            ranges.Enqueue(request.Headers.Range?.ToString());
            HttpContent content = Interlocked.Increment(ref calls) == 1
                ? new StreamContent(new InterruptedBody(Payload[..Offset])) : new ByteArrayContent(Payload[(int)(offset ?? 0)..]);
            return Task.FromResult(Response(content, (int)(offset ?? 0)));
        }, persistent: true);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        string prefix = Assert.Single(rig.Partials());
        await rig.RestartAsync((store, row) =>
        {
            Assert.True(File.Exists(prefix));
            if (receiptState == "old-profile") Assert.True(store.CommitMedia(row with { ResumeReceipt = null }));
            if (receiptState == "legacy-receipt")
                Assert.True(store.CommitMedia(row with { ResumeReceipt = row.ResumeReceipt! with { PrefixSha256 = null } }));
            if (receiptState == "wrong-revision")
                Assert.True(store.CommitMedia(row with { OriginalFileName = "updated.mp4" }));
            if (receiptState == "wrong-volume")
                Assert.True(store.CommitMedia(row with { ResumeReceipt = row.ResumeReceipt! with { TargetVolume = "other-volume" } }));
            if (receiptState == "invalid-validator")
                Assert.True(store.CommitMedia(row with { ResumeReceipt = row.ResumeReceipt! with { ETag = "W/" + ETag } }));
            if (receiptState == "replaced-file")
            {
                File.Move(prefix, prefix + ".moved");
                File.WriteAllBytes(prefix, Payload[^Offset..]);
            }
        });
        Assert.Equal(receiptState is not ("wrong-revision" or "invalid-validator"), File.Exists(prefix));

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null, receiptState is "valid" or "legacy-receipt" ? $"bytes={Offset}-" : null], ranges);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
        Assert.Null(rig.Row.ResumeReceipt);
        if (receiptState == "replaced-file") Assert.Equal(Payload[^Offset..], await File.ReadAllBytesAsync(prefix));
        else if (receiptState is "old-profile" or "wrong-volume") Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(prefix));
        else Assert.Empty(rig.Partials());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveRangeKeepsItsConfirmedPrefixAcrossPauseOrShutdown(bool restart)
    {
        // Retransmit more unconfirmed bytes than the 64 KiB comparison buffer
        // in one 80 KiB network read after pause/restart.
        const int unconfirmedLength = 77 * 1024;
        byte[] payload = new byte[Offset + unconfirmedLength + 8192];
        new Random(42).NextBytes(payload);
        WithMp4Header(payload);
        ConcurrentQueue<string?> ranges = new();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var blockingTail = new BlockingTail(payload[Offset..(Offset + unconfirmedLength)], blocked);
        await using Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            return Task.FromResult(ranges.Count switch
            {
                1 => Response(new StreamContent(new InterruptedBody(payload[..Offset])), 0, length: payload.Length),
                2 => Response(new StreamContent(blockingTail), Offset, length: payload.Length),
                _ => Response(new ByteArrayContent(payload[Offset..]), Offset, length: payload.Length)
            });
        }, persistent: true);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        var receipt = Assert.IsType<MediaDownloadResumeReceipt>(rig.Row.ResumeReceipt);
        string part = Assert.Single(rig.Partials());
        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await blocked.Task.WaitAsync(TestWait.Timeout);
        Assert.Equal(unconfirmedLength, blockingTail.LargestRead);

        if (restart)
            await rig.RestartAsync((_, row) =>
            {
                Assert.Equal(receipt, row.ResumeReceipt);
                Assert.Equal(payload[..(Offset + unconfirmedLength)], File.ReadAllBytes(part));
            });
        else
        {
            await rig.Queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
            Assert.Equal(receipt, rig.Row.ResumeReceipt);
            Assert.Equal(payload[..(Offset + unconfirmedLength)], File.ReadAllBytes(part));
            await rig.Queue.SetPausedAsync(false);
        }

        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null, $"bytes={Offset}-", $"bytes={Offset}-"], ranges);
        Assert.Equal(payload, File.ReadAllBytes(rig.Item.DestinationPath));
        Assert.Empty(rig.Partials());
    }

    private static byte[] WithMp4Header(byte[] bytes)
    {
        Convert.FromHexString("00000018667479706D703432000000006D70343269736F6D").CopyTo(bytes, 0);
        return bytes;
    }

    private sealed class BlockingTail(byte[] bytes, TaskCompletionSource blocked) : MemoryStream(bytes)
    {
        internal int LargestRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);
            LargestRead = Math.Max(LargestRead, read);
            if (read != 0) return read;
            blocked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task ReplacedNetworkPartNeverProducesASuccessfulWorkReceipt()
    {
        byte[] replacement = Enumerable.Repeat((byte)77, Payload.Length).ToArray();
        var store = new MediaStore((source, target, replace) =>
        {
            if (Path.GetFileName(target) == "video.mp4")
            {
                File.Move(source, source + ".saved");
                File.WriteAllBytes(source, replacement);
            }
            File.Move(source, target, replace);
        });
        await using Rig rig = new((_, _) => Task.FromResult(Response(new ByteArrayContent(Payload), 0)),
            persistent: true, mediaStore: store);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.NeedsIntervention);
        Assert.Null(rig.Row.CommittedAssetId);
        Assert.Equal(MediaManifestStatus.Missing, (await MediaAssetReader.OpenAsync(Path.GetDirectoryName(rig.Item.DestinationPath)!)).Status);
        Assert.Equal(replacement, File.ReadAllBytes(rig.Item.DestinationPath));
    }

    [Fact]
    public async Task InvalidResumeReceiptPreservesAFileExchangedDuringStartupDiscard()
    {
        var store = new MediaStore();
        await using Rig rig = new((_, _) => Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0)),
            persistent: true, mediaStore: store);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        string prefix = Assert.Single(rig.Partials());
        byte[] replacement = [2, 1, 3];
        store.BeforePartialDiscardForTests = path =>
        {
            Assert.Equal(prefix, path);
            File.Move(path, path + ".saved");
            File.WriteAllBytes(path, replacement);
        };
        await rig.RestartAsync((work, row) =>
            Assert.True(work.CommitMedia(row with { ResumeReceipt = row.ResumeReceipt! with { ETag = "W/" + ETag } })));
        Assert.Equal(replacement, File.ReadAllBytes(prefix));
        Assert.Equal(Payload[..Offset], File.ReadAllBytes(prefix + ".saved"));
        Assert.Null(rig.Row.CommittedAssetId);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("invalid-validator")]
    [InlineData("wrong-revision")]
    [InlineData("needs-intervention")]
    public async Task CopiedProfileNeverResumesOrDeletesOriginalProfilesPartial(string copyState)
    {
        using TempDirectory outer = new();
        string profile1 = Path.Combine(outer.Path, "profile-1");
        string profile2 = Path.Combine(outer.Path, "profile-2");
        string sharedMedia = Path.Combine(outer.Path, "media");
        string originalPart;
        await using (Rig original = new((_, _) =>
            Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0)),
            persistent: true, profileDirectory: profile1, mediaDirectory: sharedMedia))
        {
            Assert.True(original.Queue.TryEnqueue(original.Item));
            await original.WaitForAttemptAsync(0, Offset);
            MediaDownloadResumeReceipt receipt = Assert.IsType<MediaDownloadResumeReceipt>(original.Row.ResumeReceipt);
            Assert.NotNull(receipt.ProfileIdentity);
            Assert.NotNull(receipt.ProfileVolume);
            originalPart = Assert.Single(original.Partials());
        }

        Directory.CreateDirectory(profile2);
        File.Copy(Path.Combine(profile1, "work-state.sqlite"), Path.Combine(profile2, "work-state.sqlite"));

        ConcurrentQueue<string?> copyRanges = new();
        await using Rig copy = new((request, _) =>
        {
            copyRanges.Enqueue(request.Headers.Range?.ToString());
            return Task.FromResult(Response(new ByteArrayContent(Payload), 0));
        }, persistent: true, profileDirectory: profile2, mediaDirectory: sharedMedia,
            beforeBind: (store, row) =>
            {
                if (copyState == "invalid-validator")
                    Assert.True(store.CommitMedia(row with { ResumeReceipt = row.ResumeReceipt! with { ETag = "W/" + ETag } }));
                else if (copyState == "wrong-revision")
                    Assert.True(store.CommitMedia(row with { OriginalFileName = "updated.mp4" }));
                else if (copyState == "needs-intervention")
                    Assert.True(store.CommitMedia(row with { Status = MediaWorkStatus.NeedsIntervention, DueAt = null }));
            });

        // Startup bind of the copied profile must never delete the original profile's partial file.
        Assert.True(File.Exists(originalPart));
        Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(originalPart));
        if (copyState == "needs-intervention") return;

        await copy.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => copy.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null], copyRanges);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(copy.Item.DestinationPath));
        Assert.True(File.Exists(originalPart));
        Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(originalPart));
    }

    [Fact]
    public async Task RebindingAnotherProfileCannotSweepAnOldPartWithoutAReceipt()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string copy = Directory.CreateDirectory(Path.Combine(temp.Path, "copy")).FullName;
        string shared = Path.Combine(temp.Path, "shared");
        string part;
        await using (Rig original = new((_, _) =>
            Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0)),
            persistent: true, profileDirectory: profile, mediaDirectory: shared))
        {
            Assert.True(original.Queue.TryEnqueue(original.Item));
            await original.WaitForAttemptAsync(0, Offset);
            part = Assert.Single(original.Partials());
        }
        File.SetLastWriteTimeUtc(part, DateTime.UtcNow.AddDays(-2));
        File.Copy(Path.Combine(profile, "work-state.sqlite"), Path.Combine(copy, "work-state.sqlite"));
        await using Rig other = new((_, _) => throw new InvalidOperationException(), persistent: true,
            profileDirectory: copy, mediaDirectory: shared,
            beforeBind: (store, row) => Assert.True(store.CommitMedia(row with { ResumeReceipt = null })));
        Assert.Equal(Payload[..Offset], File.ReadAllBytes(part));
    }

    [Theory]
    [InlineData("orphan")]
    [InlineData("receipt")]
    [InlineData("fresh")]
    [InlineData("wrong-volume")]
    [InlineData("replacement")]
    public async Task RebindingCleansOnlyOldOwnedUnreceiptedParts(string state)
    {
        MediaStore media = new();
        await using Rig rig = new((_, _) =>
            Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0)),
            persistent: true, mediaStore: media);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        string part = Assert.Single(rig.Partials());
        string other = Path.Combine(Path.GetDirectoryName(part)!, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        File.WriteAllText(other, "unattributed");
        DateTime old = DateTime.UtcNow.AddDays(-2);
        File.SetLastWriteTimeUtc(other, old);
        if (state != "fresh") File.SetLastWriteTimeUtc(part, old);
        if (state == "replacement") media.BeforePartialDiscardForTests = path =>
        {
            File.Move(path, path + ".saved");
            File.WriteAllText(path, "replacement");
        };

        await rig.RestartAsync((store, row) =>
        {
            Assert.True(store.CommitMedia(row with
            {
                ResumeReceipt = state == "receipt" ? row.ResumeReceipt! with
                    { Identity = RegularProfileFile.TryGetIdentity(part)!.Value } : null,
                TargetVolume = state == "wrong-volume" ? "offline" : row.TargetVolume
            }));
        });

        Assert.Equal("unattributed", File.ReadAllText(other));
        if (state == "orphan") Assert.False(File.Exists(part));
        else if (state == "replacement") Assert.Equal("replacement", File.ReadAllText(part));
        else Assert.Equal(Payload[..Offset], File.ReadAllBytes(part));
    }

    [Fact]
    public async Task UnboundLegacyResumeReceiptIsNeitherResumedNorDeleted()
    {
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            long? offset = request.Headers.Range?.Ranges.Single().From;
            ranges.Enqueue(request.Headers.Range?.ToString());
            HttpContent content = Interlocked.Increment(ref calls) == 1
                ? new StreamContent(new InterruptedBody(Payload[..Offset])) : new ByteArrayContent(Payload[(int)(offset ?? 0)..]);
            return Task.FromResult(Response(content, (int)(offset ?? 0)));
        }, persistent: true);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        string prefix = Assert.Single(rig.Partials());

        await rig.RestartAsync((store, row) => Assert.True(store.CommitMedia(row with
        {
            ResumeReceipt = row.ResumeReceipt! with { ProfileIdentity = null, ProfileVolume = null }
        })));
        LogEvent warning = Assert.Single(rig.LegacyResumeLogs);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Equal(new ScalarValue(1), warning.Properties["LegacyResumeCount"]);
        Assert.DoesNotContain(prefix, warning.RenderMessage(), StringComparison.Ordinal);
        Assert.True(File.Exists(prefix));

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null, null], ranges);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
        Assert.True(File.Exists(prefix));
        Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(prefix));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinuxRemountPreservesResumeOnlyWhenProfileVolumeMatches(bool sameProfileVolume)
    {
        if (!OperatingSystem.IsLinux()) return;
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using Rig rig = new((request, _) =>
        {
            long? offset = request.Headers.Range?.Ranges.Single().From;
            ranges.Enqueue(request.Headers.Range?.ToString());
            HttpContent content = Interlocked.Increment(ref calls) == 1
                ? new StreamContent(new InterruptedBody(Payload[..Offset])) : new ByteArrayContent(Payload[(int)(offset ?? 0)..]);
            return Task.FromResult(Response(content, (int)(offset ?? 0)));
        }, persistent: true);
        Assert.True(rig.Queue.TryEnqueue(rig.Item));
        await rig.WaitForAttemptAsync(0, Offset);
        string prefix = Assert.Single(rig.Partials());

        await rig.RestartAsync((store, row) =>
        {
            MediaDownloadResumeReceipt receipt = Assert.IsType<MediaDownloadResumeReceipt>(row.ResumeReceipt);
            Assert.NotNull(receipt.ProfileIdentity);
            Assert.NotNull(receipt.ProfileVolume);
            Assert.True(store.CommitMedia(row with
            {
                ResumeReceipt = receipt with
                {
                    ProfileIdentity = "ffffffffffffffff" + receipt.ProfileIdentity![16..],
                    ProfileVolume = sameProfileVolume ? receipt.ProfileVolume : "fixture:other-profile-volume"
                }
            }));
        });
        Assert.True(File.Exists(prefix));

        await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => rig.Row.Status == MediaWorkStatus.Succeeded);
        Assert.Equal<string?>([null, sameProfileVolume ? $"bytes={Offset}-" : null], ranges);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(rig.Item.DestinationPath));
        Assert.Equal(!sameProfileVolume, File.Exists(prefix));
    }

    private sealed class SpaceProbe(long available)
    {
        private long _available = available;
        internal long Available { get => Interlocked.Read(ref _available); set => Interlocked.Exchange(ref _available, value); }
        internal ConcurrentQueue<long?> Demands { get; } = new();

        internal Task<string?> ProbeAsync(string path, long reserve, long? size, CancellationToken token)
        {
            Demands.Enqueue(size);
            return Task.FromResult<string?>(size > Available ? "free-space-reserve" : null);
        }
    }

    private static HttpResponseMessage Response(HttpContent content, int offset, bool useDate = false, string tag = ETag, int? length = null)
    {
        int total = length ?? Payload.Length;
        HttpResponseMessage response = new(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content };
        content.Headers.ContentLength = total - offset;
        if (offset > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(offset, total - 1, total);
        if (useDate)
        {
            content.Headers.LastModified = LastModified;
            response.Headers.Date = LastModified.AddMinutes(2);
        }
        else response.Headers.ETag = new EntityTagHeaderValue(tag);
        return response;
    }

    private sealed class InterruptedBody(byte[] prefix) : MemoryStream(prefix)
    {
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            int count = await base.ReadAsync(buffer, cancellationToken);
            if (count > 0) return count;
            await Task.Yield();
            throw new HttpIOException(HttpRequestError.ResponseEnded, "Synthetic premature HTTP body end.");
        }
    }

    private sealed class Rig : IAsyncDisposable, ILogEventSink
    {
        private readonly TempDirectory _root = new();
        private readonly string _profilePath;
        private readonly string _mediaPath;
        private readonly BudgetTime _clock = new();
        private IWorkStateStore _journal = new MemoryWorkStateStore();
        private StubImageBoard _board = null!;
        private ProfileLease _lease = null!;
        private ProfileProducerEpoch _epoch = null!;
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
        private readonly long? _expectedSize;
        private readonly bool _persistent;
        private readonly MediaStore? _mediaStore;
        private readonly Logger _logger;
        private readonly DateTimeOffset _start;
        private readonly ConcurrentQueue<LogEvent> _logs = new();
        internal DownloadItem Item { get; private set; } = null!;
        internal DownloadQueue Queue { get; private set; } = null!;
        internal MediaWork Row => _journal.LoadMedia(Item.Thread.Url, 1).Single();
        internal IEnumerable<LogEvent> TransferWarnings => _logs.Where(log => log.Level == LogEventLevel.Warning
            && log.Properties.ContainsKey("Status") && log.Properties.ContainsKey("MediaId"));
        internal IEnumerable<LogEvent> TransferFailures => _logs.Where(log => log.Exception is HttpIOException or HttpRequestException);
        internal IEnumerable<LogEvent> LegacyResumeLogs => _logs.Where(log => log.Properties.ContainsKey("LegacyResumeCount"));

        internal Rig(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, long? expectedSize = null,
            bool persistent = false, MediaStore? mediaStore = null, string? profileDirectory = null, string? mediaDirectory = null,
            Action<WorkStateStore, MediaWork>? beforeBind = null)
        {
            _profilePath = profileDirectory ?? _root.Path;
            _mediaPath = mediaDirectory ?? _root.Path;
            Directory.CreateDirectory(_profilePath);
            Directory.CreateDirectory(_mediaPath);
            _send = send;
            _expectedSize = expectedSize;
            _persistent = persistent;
            _mediaStore = mediaStore;
            _start = _clock.GetUtcNow();
            _logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(this).CreateLogger();
            OpenQueue(beforeBind);
        }

        private void OpenQueue(Action<WorkStateStore, MediaWork>? beforeBind = null)
        {
            _lease = ProfileLease.Acquire(_profilePath);
            if (_persistent) _journal = new WorkStateStore(_profilePath, _lease);
            _lease.Admission.CompleteStartup();
            _epoch = new(_lease.Admission.EnterOrdinaryWriter());
            _board = StubImageBoardFactory.Create(_send);
            var thread = _board.GetThread(new Uri("https://stub.test/g/thread/123"));
            Item = new DownloadItem(new Uri("https://stub.test/media/video.mp4"), Path.Combine(_mediaPath, "video.mp4"),
                _board, thread, "video", _expectedSize) { ContentProfileLease = _lease };
            WorkResource owner = _journal.LoadResources().SingleOrDefault() ?? _journal.CommitIntent(new()
            {
                Url = thread.Url, Generation = 1, OutputRoot = _mediaPath, Intent = WorkIntent.Watching, IsThread = true
            });
            Queue = new DownloadQueue(1, long.MaxValue, mediaStore: _mediaStore, timeProvider: new TransferClock(_clock), logger: _logger);
            Queue.ConfigureWorkState(_journal);
            Queue.BindProfileLease(_lease);
            Queue.InstallProfileEpoch(_epoch);
            if (beforeBind != null) beforeBind((WorkStateStore)_journal, Row);
            Queue.BindWork(thread, owner);
        }

        internal string[] Partials() => Directory.GetFiles(_mediaPath, ".meowchan-media-*.part");
        internal Task WaitForAttemptAsync(int attempt, int? retainedOffset = null) => TestWait.UntilAsync(() =>
            _journal.LoadMedia(Item.Thread.Url, 1).SingleOrDefault() is { LastAttemptAt: not null } row
            && row.Attempts == attempt && (retainedOffset == null || row.ResumeReceipt?.Identity.Size == retainedOffset)
            && Queue.GetCapacitySnapshot().Active == 0);

        internal async Task AdvanceToRetryAsync(TimeSpan delay)
        {
            Assert.Equal(MediaWorkStatus.Waiting, Row.Status);
            Assert.Equal(delay, Row.DueAt - Row.LastAttemptAt);
            await _clock.WaitForTimerAtAsync(Row.DueAt!.Value - _start);
            _clock.Advance(delay);
        }

        void ILogEventSink.Emit(LogEvent logEvent) => _logs.Enqueue(logEvent);

        internal async Task RestartAsync(Action<WorkStateStore, MediaWork> beforeBind)
        {
            await CloseQueueAsync();
            OpenQueue(beforeBind);
        }

        private async Task CloseQueueAsync()
        {
            await Queue.DisposeAsync();
            await _epoch.Close();
            _epoch.Dispose();
            _board.Dispose();
            _lease.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await CloseQueueAsync();
            _logger.Dispose();
            _root.Dispose();
        }
    }

    // Let bandwidth sleeps run against the monotonic clock while retry deadlines stay under test control.
    private sealed class TransferClock(BudgetTime retryClock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => retryClock.GetUtcNow();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => (dueTime >= TimeSpan.Zero && dueTime < TimeSpan.FromSeconds(1) ? TimeProvider.System : retryClock)
                .CreateTimer(callback, state, dueTime, period);
    }
}
