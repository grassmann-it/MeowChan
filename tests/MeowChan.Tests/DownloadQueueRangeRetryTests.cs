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
    private static readonly byte[] Payload = Enumerable.Range(0, 2048).Select(i => (byte)(i % 251)).ToArray();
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
        byte[] replacement = reply is "resume" or "last-modified" ? Payload : Payload.Reverse().ToArray();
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
            await rig.WaitForAttemptAsync(1);
            Assert.False(File.Exists(rig.Item.DestinationPath));
            Assert.Null(rig.Row.CommittedAssetId);
            Assert.Equal(2, body.Reads);
            Assert.Equal(Payload[..Offset], await File.ReadAllBytesAsync(Assert.Single(rig.Partials())));
            LogEvent warning = Assert.Single(rig.TransferLogs);
            Assert.Equal(LogEventLevel.Warning, warning.Level);
            Assert.Equal("stub.test", Assert.IsType<ScalarValue>(warning.Properties["Host"]).Value);
            Assert.Equal(1, Assert.IsType<ScalarValue>(warning.Properties["Attempt"]).Value);
            Assert.Equal(3, Assert.IsType<ScalarValue>(warning.Properties["MaxAttempts"]).Value);
            Assert.Equal(rig.Row.DueAt, Assert.IsType<ScalarValue>(warning.Properties["DueAt"]).Value);
            Assert.Equal("1 KiB (1024 bytes)", Assert.IsType<ScalarValue>(warning.Properties["Received"]).Value);
            Assert.Equal("2 KiB (2048 bytes)", Assert.IsType<ScalarValue>(warning.Properties["Expected"]).Value);
            var failure = Assert.IsType<HttpIOException>(warning.Exception);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeInterruptedAttemptsStopAndManualRetryStartsFresh(bool startWithPrefix)
    {
        ConcurrentQueue<string?> ranges = new();
        int calls = 0;
        await using (Rig rig = new((request, _) =>
        {
            ranges.Enqueue(request.Headers.Range?.ToString());
            int attempt = Interlocked.Increment(ref calls);
            byte[] prefix = startWithPrefix && attempt == 1 ? Payload[..Offset] : [];
            int offset = startWithPrefix && attempt is 2 or 3 ? Offset : 0;
            return Task.FromResult(Response(new StreamContent(new InterruptedBody(prefix)), offset));
        }))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            await rig.WaitForAttemptAsync(1);
            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(1));
            await rig.WaitForAttemptAsync(2);
            await rig.AdvanceToRetryAsync(TimeSpan.FromMinutes(5));
            await rig.WaitForAttemptAsync(3);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, rig.Row.Status);
            Assert.Null(rig.Row.DueAt);
            Assert.Null(rig.Row.CommittedAssetId);
            Assert.False(File.Exists(rig.Item.DestinationPath));
            Assert.Empty(rig.Partials());
            Assert.Equal([LogEventLevel.Warning, LogEventLevel.Warning, LogEventLevel.Error], rig.TransferLogs.Select(log => log.Level));

            Assert.Equal(1, rig.Queue.RequestMediaRetry(rig.Item.Thread));
            await rig.WaitForAttemptAsync(4);
            Assert.Equal(MediaWorkStatus.NeedsIntervention, rig.Row.Status);
            string? expectedRange = startWithPrefix ? $"bytes={Offset}-" : null;
            Assert.Equal(new[] { null, expectedRange, expectedRange, null }, ranges.ToArray());
            Assert.Empty(rig.Partials());
        }
    }

    [Fact]
    public async Task CancellingAWaitingRetryDiscardsItsPrivatePartial()
    {
        await using (Rig rig = new((_, _) => Task.FromResult(Response(new StreamContent(new InterruptedBody(Payload[..Offset])), 0))))
        {
            Assert.True(rig.Queue.TryEnqueue(rig.Item));
            await rig.WaitForAttemptAsync(1);
            Assert.Single(rig.Partials());
            await rig.Queue.CancelDownloadsForThreadAsync(rig.Item.Thread);
            Assert.Empty(rig.Partials());
        }
    }

    [Fact]
    public async Task AReplacementMediaRevisionStartsAtZeroEvenWithTheSameHttpValidator()
    {
        ConcurrentQueue<string?> ranges = new();
        byte[] replacement = Payload.Reverse().ToArray();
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
            await rig.WaitForAttemptAsync(1);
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
        private readonly BudgetTime _clock = new();
        private readonly MemoryWorkStateStore _journal = new();
        private readonly StubImageBoard _board;
        private readonly ProfileLease _lease;
        private readonly ProfileProducerEpoch _epoch;
        private readonly Logger _logger;
        private readonly DateTimeOffset _start;
        private readonly ConcurrentQueue<LogEvent> _logs = new();
        internal DownloadItem Item { get; }
        internal DownloadQueue Queue { get; }
        internal MediaWork Row => _journal.LoadMedia(Item.Thread.Url, 1).Single();
        internal IEnumerable<LogEvent> TransferLogs => _logs.Where(log => log.Exception is HttpIOException);

        internal Rig(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            _start = _clock.GetUtcNow();
            _lease = ProfileLease.Acquire(_root.Path);
            _lease.Admission.CompleteStartup();
            _epoch = new(_lease.Admission.EnterOrdinaryWriter());
            _logger = new LoggerConfiguration().WriteTo.Sink(this).CreateLogger();
            _board = StubImageBoardFactory.Create(send);
            var thread = _board.GetThread(new Uri("https://stub.test/g/thread/123"));
            Item = new DownloadItem(new Uri("https://stub.test/media/video.mp4"), Path.Combine(_root.Path, "video.mp4"),
                _board, thread, "video") { ContentProfileLease = _lease };
            WorkResource owner = _journal.CommitIntent(new()
            {
                Url = thread.Url, Generation = 1, OutputRoot = _root.Path, Intent = WorkIntent.Watching, IsThread = true
            });
            Queue = new DownloadQueue(1, long.MaxValue, timeProvider: new TransferClock(_clock), logger: _logger);
            Queue.ConfigureWorkState(_journal);
            Queue.BindProfileLease(_lease);
            Queue.InstallProfileEpoch(_epoch);
            Queue.BindWork(thread, owner);
        }

        internal string[] Partials() => Directory.GetFiles(_root.Path, ".meowchan-media-*.part");
        internal Task WaitForAttemptAsync(int attempt) => TestWait.UntilAsync(() =>
            _journal.LoadMedia(Item.Thread.Url, 1).SingleOrDefault()?.Attempts == attempt && Queue.GetCapacitySnapshot().Active == 0);

        internal async Task AdvanceToRetryAsync(TimeSpan delay)
        {
            Assert.Equal(MediaWorkStatus.Waiting, Row.Status);
            Assert.Equal(delay, Row.DueAt - Row.LastAttemptAt);
            await _clock.WaitForTimerAtAsync(Row.DueAt!.Value - _start);
            _clock.Advance(delay);
        }

        void ILogEventSink.Emit(LogEvent logEvent) => _logs.Enqueue(logEvent);
        public async ValueTask DisposeAsync()
        {
            await Queue.StopAllAsync();
            await _epoch.Close();
            _epoch.Dispose();
            _logger.Dispose();
            _board.Dispose();
            _lease.Dispose();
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
