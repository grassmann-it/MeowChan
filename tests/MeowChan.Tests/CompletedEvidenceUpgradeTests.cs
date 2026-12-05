using System.Collections;
using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// A completed row saved before acquisition revision keys acquires them at its next observation. Its first receipt
// under the new evidence used to take a download slot (Ready); it is now measured by the background recheck lane.
public sealed class CompletedEvidenceUpgradeTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string Download = "https://stub.test/m1.bin";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task ACompletedPreRevisionRowStaysSavedAndTakesTheRecheckLaneInsteadOfADownloadSlot()
    {
        using TempDirectory directory = new();
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new()
            { Url = Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.SetPaused(true); // nothing starts: the decision stays visible in the schedule and the download list
        queue.CheckInactiveMediaOnlyOnChange = false;
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        string path = Path.Combine(directory.Path, "m1.bin");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = path, DownloadUrl = Download,
            TargetVolume = "fixture-volume", ExpectedSize = 3, Status = MediaWorkStatus.Succeeded, CommittedAssetId = "asset"
        }));
        try
        {
            DownloadItem observed = new(new Uri(Download), path, board, thread, "m1", expectedSize: 3)
                { AcquisitionRevisionKey = "revision" };
            Assert.False(await queue.EnqueueObservedMediaAsync(observed, CancellationToken.None));

            MediaWork upgraded = Assert.Single(store.LoadMedia(Url, 1));
            Assert.Equal((MediaWorkStatus.Succeeded, "asset", "revision"),
                (upgraded.Status, upgraded.CommittedAssetId, upgraded.AcquisitionRevisionKey));
            Assert.Null(upgraded.VerificationReceipt);
            Assert.Equal(0, ((ICollection)typeof(DownloadQueue).GetField("_pendingDownloads", Hidden)!.GetValue(queue)!).Count);
            object scheduled = Assert.Single(((IDictionary)typeof(DownloadQueue).GetField("_scheduled", Hidden)!.GetValue(queue)!)
                .Values.Cast<object>());
            Assert.True((bool)scheduled.GetType().GetProperty("VerifyCompleted")!.GetValue(scheduled)!);
            Assert.True(WorkStateComparison.Equal(upgraded, (MediaWork)scheduled.GetType().GetProperty("Work")!.GetValue(scheduled)!));

            // The next observation finds the row upgraded: the waiting recheck is kept, nothing is added.
            Assert.False(await queue.EnqueueObservedMediaAsync(observed, CancellationToken.None));
            Assert.Equal(1, queue.ScheduledWorkCount);
            Assert.True(WorkStateComparison.Equal(upgraded, Assert.Single(store.LoadMedia(Url, 1))));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
