using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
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
        Assert.Same(clock.MediaWait.Task, await Task.WhenAny(check, clock.MediaWait.Task).WaitAsync(stop.Token));
        Assert.False(check.IsCompleted);

        clock.Advance();
        Assert.Equal(1L, (await check.WaitAsync(stop.Token)).Verified);
    }

    private sealed class ArchiveBudgetClock : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new();
        internal TaskCompletionSource MediaWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override long TimestampFrequency => _clock.TimestampFrequency;
        public override long GetTimestamp() => _clock.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
        internal void Advance() => _clock.Advance(TimeSpan.FromSeconds(2));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _clock.CreateTimer(callback, state, dueTime, period);
            // A 32 KiB hash read at 1 MiB/min owes approximately 1.875 s.
            if (period == Timeout.InfiniteTimeSpan && dueTime > TimeSpan.FromSeconds(1.8) && dueTime < TimeSpan.FromSeconds(1.9))
                MediaWait.TrySetResult();
            return timer;
        }
    }
}
