using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class ManualRetryClockSkewTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string DownloadUrl = "https://stub.test/m1.bin";

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualRetrySucceedsWhenClockSteppedBackwardBehindLastAttemptAt(bool sqliteStore)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";
        string path = Path.Combine(downloads.Path, "m1.bin");
        DateTimeOffset now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        using ProfileLease? lease = sqliteStore ? ProfileLease.Acquire(profile.Path) : null;
        IWorkStateStore store = sqliteStore ? new WorkStateStore(profile.Path, lease!) : new MemoryWorkStateStore();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = downloads.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching
        });
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = path,
            TargetVolume = volume, DownloadUrl = DownloadUrl, ExpectedSize = 3,
            Status = MediaWorkStatus.NeedsIntervention, Attempts = 1,
            LastAttemptAt = now.AddMinutes(10), Failure = "previous failure"
        }));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: new FixedClock(now));
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        // The SQLite fixture has finished seeding; the queue requires ordinary producer admission.
        lease?.Admission.CompleteStartup();
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        int accepted;
        using (ProfileAdmissionToken? admission = lease?.Admission.EnterStoreWriter())
        {
            accepted = queue.RequestMediaRetryAdmitted(thread, null, admission);
        }

        Assert.Equal(1, accepted);
        MediaWork queued = Assert.Single(store.LoadMedia(Url, 1));
        Assert.Equal(MediaWorkStatus.Ready, queued.Status);
        Assert.True(queued.ManualAttempt);
        Assert.Null(queued.DueAt);

        await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() => Assert.Single(store.LoadMedia(Url, 1)).Status == MediaWorkStatus.Succeeded);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(path));
    }
}
