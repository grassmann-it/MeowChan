using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// Every check proposes each saved file without a fresh receipt for a background recheck. The schedule is bounded: a
// watch that still polls keeps further proposals for its next check; a watch that no longer polls is always accepted.
public sealed class CompletedMediaVerificationBacklogTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

    [Fact]
    public async Task TheBacklogLimitIsASettingWithItsPlannedRange()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((4_096, 64, 1_000_000), (DownloadQueue.CompletedMediaVerificationBacklogDefault,
            DownloadQueue.CompletedMediaVerificationBacklogMinimum, DownloadQueue.CompletedMediaVerificationBacklogMaximum));
        Assert.Equal(DownloadQueue.CompletedMediaVerificationBacklogDefault, queue.CompletedMediaVerificationBacklog);
        queue.CompletedMediaVerificationBacklog = 512;
        Assert.Equal(512, queue.CompletedMediaVerificationBacklog);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationBacklog = 63; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationBacklog = 1_000_001; });
        Assert.Equal(512, queue.CompletedMediaVerificationBacklog);
    }

    [Fact]
    public async Task AFullScheduleLeavesFurtherRechecksToTheNextCheckOfAPollingWatch()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new()
            { Url = Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.SetPaused(true); // nothing starts: every accepted proposal stays in the schedule
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        queue.CompletedMediaVerificationsPerMinute = 1;
        queue.CompletedMediaVerificationBacklog = DownloadQueue.CompletedMediaVerificationBacklogMinimum;
        int limit = DownloadQueue.CompletedMediaVerificationBacklogMinimum;
        try
        {
            for (int index = 0; index < limit + 6; index++) Propose(queue, board, thread, owner, directory.Path, index);
            Assert.Equal(limit, queue.ScheduledWorkCount);
            Assert.Equal(6, queue.CompletedMediaVerificationsLeftToNextCheck);

            // A proposal that is already scheduled changes nothing; a changed row replaces its entry in place.
            Propose(queue, board, thread, owner, directory.Path, 0);
            Propose(queue, board, thread, owner, directory.Path, 1, attempts: 1);
            Assert.Equal(limit, queue.ScheduledWorkCount);
            Assert.Equal(6, queue.CompletedMediaVerificationsLeftToNextCheck);

            // The rate setting always keeps room for half an hour of its own work.
            queue.CompletedMediaVerificationsPerMinute = 3;
            for (int index = limit; index < limit + 6; index++) Propose(queue, board, thread, owner, directory.Path, index);
            Assert.Equal(limit + 6, queue.ScheduledWorkCount);
            Assert.Equal(6, queue.CompletedMediaVerificationsLeftToNextCheck);
            queue.CompletedMediaVerificationsPerMinute = 1;

            // A watch that no longer polls would not propose again: it is accepted even though the schedule is full.
            WorkResource ended = owner with { Source = ThreadSourceStateValue.NotFound };
            queue.UpdateWorkOwner(thread, ended);
            Propose(queue, board, thread, ended, directory.Path, 1_000);
            Assert.Equal(limit + 7, queue.ScheduledWorkCount);
            Assert.Equal(6, queue.CompletedMediaVerificationsLeftToNextCheck);
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Fact]
    public void AlreadyDownloadedMediaStillTransitionsDownloadingThreadToFinished()
    {
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        thread.TotalMediaCount = 2;
        thread.MarkMediaAsDownloaded("m1", "/tmp/m1.bin");
        thread.MarkMediaAsDownloaded("m2", "/tmp/m2.bin");
        Assert.Equal(MeowChan.Interfaces.ThreadActivity.Finished, thread.Activity);

        // If a poll or projection left Activity at Downloading even though all media are downloaded,
        // confirming an already-downloaded item still reconciles the thread back to Finished.
        thread.Activity = MeowChan.Interfaces.ThreadActivity.Downloading;
        thread.MarkMediaAsDownloaded("m2", "/tmp/m2.bin");
        Assert.Equal(MeowChan.Interfaces.ThreadActivity.Finished, thread.Activity);
    }

    private static void Propose(DownloadQueue queue, StubImageBoard board, ProbeThread thread, WorkResource owner,
        string root, int index, int attempts = 0)
    {
        string id = "m" + index, download = $"https://stub.test/{id}.bin", path = Path.Combine(root, id + ".bin");
        DownloadItem item = new(new Uri(download), path, board, thread, id);
        MediaWork row = new()
        {
            ResourceUrl = owner.Url, Generation = owner.Generation, MediaIdentifier = id, DestinationPath = path,
            DownloadUrl = download, Status = MediaWorkStatus.Succeeded, Attempts = attempts
        };
        object prepared = typeof(DownloadQueue).GetMethod("Prepare", Hidden, [typeof(DownloadItem)])!.Invoke(null, [item])!;
        object job = prepared.GetType().GetProperty("Job")!.GetValue(prepared)!;
        typeof(DownloadQueue).GetMethod("ScheduleCompletedMediaVerification", Hidden)!.Invoke(queue, [item, owner, row, job, false]);
    }
}
