using System.Threading.Channels;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveLocalFileCheckHostTests
{
    [Fact]
    public async Task DesktopArchiveFileCheckWaitsForConfiguredReadBudget()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string media = Path.Combine(temp.Path, "media");
        new Config
        {
            DownloadPath = media,
            DownloadsPaused = true,
            AutomaticUpdateChecks = false,
            SaveUrlsOnExit = false,
            CompletedMediaVerificationReadMiBPerMinute = 1
        }.SaveConfig(profile);

        ResourceId thread = ArchiveCleanupFixtures.Id("42");
        const string fileName = "original.png";
        const string mediaId = "image";
        byte[] bytes = new byte[32 * 1024];
        await ArchiveCleanupFixtures.AssetsAsync(media, new ArchiveCleanupFixtures.Asset(mediaId, "original", fileName, fileName, bytes));
        long manifestBytes = new FileInfo(Path.Combine(media, MediaStore.ManifestFileName)).Length;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
            CapturedPost post = new("42", 0, PostFieldPresence.Attachments, Attachments:
                [new(0, mediaId, Url: "https://offline.invalid/" + fileName, ExpectedSize: bytes.Length)]);
            await catalog.CapturePreservingRevisionsAsync(new(thread, "https://offline.invalid/thread/42", "Fixture",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, media, [post]));
        }

        var clock = new ArchiveBudgetClock();
        TimeSpan deadline = TimeSpan.FromSeconds(15);
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile, [], downloadClock: clock));
        await host.StartAsync().WaitAsync(deadline);
        using CancellationTokenSource stop = new(deadline);
        // No test-created IntegrityReadMeter scope: the production entry point must open it.
        Task<ArchiveLocalFileCheckResult> check = host.CheckArchiveLocalFilesAsync(thread, null, stop.Token);
        try
        {
            const int bytesPerSecond = 1024 * 1024 / 60;
            TimeSpan manifestDelay = TimeSpan.FromTicks((long)Math.Ceiling((decimal)manifestBytes * TimeSpan.TicksPerSecond / bytesPerSecond));
            Assert.Equal(manifestDelay, await WaitForBudgetAsync(manifestBytes));
            clock.Advance(manifestDelay);

            // The hash records its 32 KiB after its budget wait has finished.
            TimeSpan hashDelay = await WaitForBudgetAsync(manifestBytes);
            Assert.True(hashDelay > TimeSpan.FromSeconds(1.8) && hashDelay < TimeSpan.FromSeconds(1.9),
                $"Expected the 32 KiB hash to wait between 1.8 and 1.9 seconds. The clock requested {hashDelay}.");
            clock.Advance(hashDelay);

            // The generation check rereads the manifest after the hash.
            Assert.Equal(manifestDelay, await WaitForBudgetAsync(2 * manifestBytes + bytes.Length));
            clock.Advance(manifestDelay);

            ArchiveLocalFileCheckResult result = await check.WaitAsync(stop.Token);
            Assert.Equal(1, result.Threads);
            Assert.Equal(1L, result.Verified);
            Assert.Empty(result.Issues);
        }
        finally
        {
            await stop.CancelAsync();
            if (!check.IsCompleted)
            {
                try { await check.WaitAsync(deadline); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }

        async Task<TimeSpan> WaitForBudgetAsync(long measuredBytes)
        {
            var pending = clock.WaitForBudgetAsync(stop.Token);
            Task completed = await Task.WhenAny(check, pending).WaitAsync(stop.Token);
            if (completed == check) await check;
            Assert.Same(pending, completed);
            Assert.False(check.IsCompleted);
            var wait = await pending;
            Assert.Equal(measuredBytes, wait.Bytes);
            return wait.Delay;
        }
    }

    private sealed class ArchiveBudgetClock : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new();
        private readonly Channel<(TimeSpan Delay, long Bytes)> _waits = Channel.CreateUnbounded<(TimeSpan, long)>();
        public override long TimestampFrequency => _clock.TimestampFrequency;
        public override long GetTimestamp() => _clock.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
        internal void Advance(TimeSpan delay) => _clock.Advance(delay);
        internal Task<(TimeSpan Delay, long Bytes)> WaitForBudgetAsync(CancellationToken token) => _waits.Reader.ReadAsync(token).AsTask();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _clock.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan && IntegrityReadMeter.ActiveScope is { Limiter: not null } reads)
                _waits.Writer.TryWrite((dueTime, reads.Bytes));
            return timer;
        }
    }
}
