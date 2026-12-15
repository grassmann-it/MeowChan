using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class DownloadVerificationScopeTests
{
    [Theory]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Active, ThreadActivity.Finished, false, false, true)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Archived, ThreadActivity.Finished, false, true, false)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.NotFound, ThreadActivity.NotFound, false, true, false)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Active, ThreadActivity.SourceUnavailable, false, false, false)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Active, ThreadActivity.Stopped, false, false, false)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Active, ThreadActivity.Finished, true, false, false)]
    [InlineData(WorkIntent.Watching, ThreadSourceStateValue.Active, ThreadActivity.Finished, false, true, false)]
    [InlineData(WorkIntent.Completed, ThreadSourceStateValue.Active, ThreadActivity.Finished, false, false, false)]
    [InlineData(WorkIntent.Repairing, ThreadSourceStateValue.Active, ThreadActivity.Finished, false, false, false)]
    [InlineData(WorkIntent.Suppressed, ThreadSourceStateValue.Active, ThreadActivity.Finished, false, false, false)]
    public async Task OnlyLiveReachableWatchesRenew(WorkIntent intent, ThreadSourceStateValue source,
        ThreadActivity activity, bool archiveOnce, bool ended, bool expected)
    {
        using var directory = new TempDirectory();
        using var board = new StubImageBoard();
        await using var queue = new DownloadQueue(1, 1L << 30);
        var thread = new ProbeThread(board.Board, new Uri("https://stub.test/g/thread/123"));
        thread.StartMonitoring(queue, directory.Path, TimeSpan.FromHours(1));
        try
        {
            await TestWait.UntilAsync(() => !thread.RequestedIntervals.IsEmpty);
            thread.Activity = activity;
            Assert.Equal(expected, DownloadQueue.CanRenewWatchedMedia(thread, intent, source, archiveOnce, ended));
        }
        finally { await thread.StopMonitoringAsync(); }
        Assert.False(DownloadQueue.CanRenewWatchedMedia(thread, WorkIntent.Watching, ThreadSourceStateValue.Active, false, false));
    }
}
