using System.Collections;
using System.Net;
using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// A completed row saved before acquisition revision keys acquires them at its next observation. Its first receipt under
// the new evidence used to take a download slot (Ready); it is measured by the background lane instead. The journal keeps
// the pre-revision row until the lane's migration job has bound the new references and verified the original, so a job
// that never runs (inactive watch, full schedule, tray, exit) cannot leave keys in the journal without a manifest binding.
public sealed class CompletedEvidenceUpgradeTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string Download = "https://stub.test/m1.bin";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task ACompletedPreRevisionRowStaysUnchangedUntilItsMigrationJobCommits()
    {
        await using Fixture fixture = await Fixture.CreateAsync(renewable: true);
        Assert.False(await fixture.Queue.EnqueueObservedMediaAsync(fixture.Observed, CancellationToken.None));

        // Nothing is written before the binding: the row is still the pre-revision completion.
        Assert.True(WorkStateComparison.Equal(fixture.Saved, Assert.Single(fixture.Store.LoadMedia(Url, 1))));
        Assert.Equal(0, ((ICollection)typeof(DownloadQueue).GetField("_pendingDownloads", Hidden)!.GetValue(fixture.Queue)!).Count);
        object scheduled = fixture.SingleScheduled();
        Assert.True((bool)scheduled.GetType().GetProperty("VerifyCompleted")!.GetValue(scheduled)!);
        Assert.True((bool)scheduled.GetType().GetProperty("Migration")!.GetValue(scheduled)!);
        Assert.True(WorkStateComparison.Equal(fixture.Saved, (MediaWork)scheduled.GetType().GetProperty("Work")!.GetValue(scheduled)!));
        Assert.Equal("revision", ((DownloadItem)scheduled.GetType().GetProperty("Item")!.GetValue(scheduled)!).AcquisitionRevisionKey);

        // The next observation proposes the same migration: the waiting job is kept, nothing is added or written.
        Assert.False(await fixture.Queue.EnqueueObservedMediaAsync(fixture.Observed, CancellationToken.None));
        Assert.Equal(1, fixture.Queue.ScheduledWorkCount);
        Assert.True(WorkStateComparison.Equal(fixture.Saved, Assert.Single(fixture.Store.LoadMedia(Url, 1))));
    }

    [Fact]
    public async Task AWatchThatNoLongerPollsStillGetsItsMigrationAndTheTrayProfileDoesNotHoldIt()
    {
        // The probe thread runs no monitor: a renewal would be refused, the one-time binding is not.
        await using Fixture fixture = await Fixture.CreateAsync(renewable: false);
        Assert.False(await fixture.Queue.EnqueueObservedMediaAsync(fixture.Observed, CancellationToken.None));
        object scheduled = fixture.SingleScheduled();
        Assert.True((bool)scheduled.GetType().GetProperty("Migration")!.GetValue(scheduled)!);
        Assert.True(WorkStateComparison.Equal(fixture.Saved, Assert.Single(fixture.Store.LoadMedia(Url, 1))));

        fixture.Queue.DeferCompletedMediaVerification = true;
        MethodInfo canStart = typeof(DownloadQueue).GetMethod("CanStartBackgroundLaneLocked", Hidden)!;
        object sync = typeof(DownloadQueue).GetField("_stateLock", Hidden)!.GetValue(fixture.Queue)!;
        lock (sync)
        {
            // Observe the dispatch decision before the scheduler can claim the waiting migration.
            fixture.Queue.SetPaused(false);
            Assert.False((bool)canStart.Invoke(fixture.Queue, [false])!);
            Assert.True((bool)canStart.Invoke(fixture.Queue, [true])!);
        }
        fixture.Queue.SetPaused(true);
    }

    [Fact]
    public async Task AFailedMigrationWritesTheEvidenceAsARetryWithoutTheOldAsset()
    {
        await using Fixture fixture = await Fixture.CreateAsync(renewable: true);
        Assert.False(await fixture.Queue.EnqueueObservedMediaAsync(fixture.Observed, CancellationToken.None));
        DownloadItem job = (DownloadItem)fixture.SingleScheduled().GetType().GetProperty("Item")!.GetValue(fixture.SingleScheduled())!;

        MethodInfo record = typeof(DownloadQueue).GetMethod("RecordDurableResult", Hidden)!;
        Assert.NotNull(record.Invoke(fixture.Queue,
            [job, new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable), null, null, null]));
        MediaWork failed = Assert.Single(fixture.Store.LoadMedia(Url, 1));
        Assert.Equal((MediaWorkStatus.Waiting, (string?)null, "revision", 1),
            (failed.Status, failed.CommittedAssetId, failed.AcquisitionRevisionKey, failed.Attempts));
        Assert.Null(failed.VerificationReceipt);
    }

    [Fact]
    public async Task AMissingOriginalTakesTheRepairPathWithoutItsOldAsset()
    {
        await using Fixture fixture = await Fixture.CreateAsync(renewable: true);
        File.Delete(fixture.Path);
        await fixture.Queue.EnqueueObservedMediaAsync(fixture.Observed, CancellationToken.None);

        MediaWork repair = Assert.Single(fixture.Store.LoadMedia(Url, 1));
        Assert.Equal((MediaWorkStatus.Ready, (string?)null, "revision"),
            (repair.Status, repair.CommittedAssetId, repair.AcquisitionRevisionKey));
        Assert.DoesNotContain(((IDictionary)typeof(DownloadQueue).GetField("_scheduled", Hidden)!.GetValue(fixture.Queue)!)
            .Values.Cast<object>(), entry => (bool)entry.GetType().GetProperty("VerifyCompleted")!.GetValue(entry)!);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TempDirectory _directory;
        private readonly StubImageBoard _board;

        private Fixture(TempDirectory directory, StubImageBoard board, DownloadQueue queue, MemoryWorkStateStore store,
            string path, MediaWork saved, DownloadItem observed)
        {
            _directory = directory;
            _board = board;
            Queue = queue;
            Store = store;
            Path = path;
            Saved = saved;
            Observed = observed;
        }

        internal DownloadQueue Queue { get; }
        internal MemoryWorkStateStore Store { get; }
        internal string Path { get; }
        internal MediaWork Saved { get; }
        internal DownloadItem Observed { get; }

        internal static async Task<Fixture> CreateAsync(bool renewable)
        {
            TempDirectory directory = new();
            MemoryWorkStateStore store = new();
            WorkResource owner = store.CommitIntent(new()
                { Url = Url, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
            StubImageBoard board = new();
            ProbeThread thread = new(board.Board, new Uri(Url));
            DownloadQueue queue = new(1, 1L << 30);
            queue.SetPaused(true); // nothing starts: the decision stays visible in the schedule and the download list
            queue.CheckInactiveMediaOnlyOnChange = !renewable;
            queue.ConfigureWorkState(store);
            queue.BindWork(thread, owner);
            string path = System.IO.Path.Combine(directory.Path, "m1.bin");
            await File.WriteAllBytesAsync(path, [1, 2, 3]);
            MediaWork saved = new()
            {
                ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", DestinationPath = path, DownloadUrl = Download,
                TargetVolume = DownloadVolumeIdentity.Read(directory.Path), ExpectedSize = 3,
                Status = MediaWorkStatus.Succeeded, CommittedAssetId = new string('a', 64)
            };
            Assert.True(store.CommitMedia(saved));
            DownloadItem observed = new(new Uri(Download), path, board, thread, "m1", expectedSize: 3)
                { AcquisitionRevisionKey = "revision" };
            return new Fixture(directory, board, queue, store, path, Assert.Single(store.LoadMedia(Url, 1)), observed);
        }

        internal object SingleScheduled() => Assert.Single(((IDictionary)typeof(DownloadQueue)
            .GetField("_scheduled", Hidden)!.GetValue(Queue)!).Values.Cast<object>());

        public async ValueTask DisposeAsync()
        {
            try { await Queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
            finally
            {
                await Queue.DisposeAsync();
                _board.Dispose();
                _directory.Dispose();
            }
        }
    }
}
