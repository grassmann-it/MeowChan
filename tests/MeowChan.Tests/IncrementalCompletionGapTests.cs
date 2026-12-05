using System.Collections.Immutable;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class IncrementalCompletionGapTests
{
    private const string Url1 = "https://stub.test/g/thread/201";
    private const string Url2 = "https://stub.test/g/thread/202";
    private const string WakeUrl = "https://stub.test/g/thread/299";

    [Fact]
    public async Task CompletionScanSpacingValidatesBoundsAndPreservesPreviousSpacingOnRejection()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([], queue, directory.Path, TimeSpan.FromHours(1), 3600) { CompletionScanClock = clock };

        Assert.Equal((200, 50, 2_000), (Registry.CompletionScanVisibleMillisecondsDefault,
            Registry.CompletionScanVisibleMillisecondsMinimum, Registry.CompletionScanVisibleMillisecondsMaximum));
        Assert.Equal((5_000, 100, 10_000), (Registry.CompletionScanTrayMillisecondsDefault,
            Registry.CompletionScanTrayMillisecondsMinimum, Registry.CompletionScanTrayMillisecondsMaximum));

        registry.SetCompletionScanSpacing(250, 2_500);
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.SetCompletionScanSpacing(49, 2_500));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.SetCompletionScanSpacing(2_001, 2_500));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.SetCompletionScanSpacing(400, 99));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.SetCompletionScanSpacing(400, 10_001));

        // Prove the rejected (400, 99)/(400, 10_001) calls did not partially overwrite the visible spacing of 250 ms.
        registry.SetCompletionWindowVisible(true);
        TaskCompletionSource firstScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0;
        registry.BeforeCompletionScan = () =>
        {
            if (Interlocked.Increment(ref scans) != 1) return Task.CompletedTask;
            firstScan.TrySetResult();
            return releaseFirst.Task;
        };
        try
        {
            await registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", "1"), "https://stub.test/g/thread/1");
            await firstScan.Task.WaitAsync(TestWait.Timeout);
            await registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", "2"), "https://stub.test/g/thread/2");
            releaseFirst.SetResult();
            await clock.WaitForTimerAtAsync(TimeSpan.FromMilliseconds(250));
            clock.Advance(TimeSpan.FromMilliseconds(250));
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
            Assert.Equal(2, Volatile.Read(ref scans));
        }
        finally { releaseFirst.TrySetResult(); }
    }

    [Fact]
    public async Task SwitchingWindowVisibilityUpdatesSubsequentCompletionDebounceWithoutAlteringCurrentWait()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([], queue, directory.Path, TimeSpan.FromHours(1), 3600) { CompletionScanClock = clock };
        registry.SetCompletionScanSpacing(150, 1_500);
        registry.SetCompletionWindowVisible(true);

        TaskCompletionSource scan1Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseScan1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource scan2Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseScan2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource scan3Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseScan3 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0;
        registry.BeforeCompletionScan = () =>
        {
            return Interlocked.Increment(ref scans) switch
            {
                1 => HoldAsync(scan1Entered, releaseScan1),
                2 => HoldAsync(scan2Entered, releaseScan2),
                3 => HoldAsync(scan3Entered, releaseScan3),
                _ => Task.CompletedTask
            };
        };

        Task SignalAsync(string id) => registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", id),
            $"https://stub.test/g/thread/{id}");

        try
        {
            await SignalAsync("1");
            await scan1Entered.Task.WaitAsync(TestWait.Timeout);
            await SignalAsync("2");
            releaseScan1.SetResult();

            // Wait #1 uses visible spacing (150 ms). Flipping to tray during the wait leaves it at 150 ms.
            await clock.WaitForTimerAtAsync(TimeSpan.FromMilliseconds(150));
            registry.SetCompletionWindowVisible(false);
            Assert.True(clock.HasTimerAt(TimeSpan.FromMilliseconds(150)));
            clock.Advance(TimeSpan.FromMilliseconds(150));
            await scan2Entered.Task.WaitAsync(TestWait.Timeout);

            // Wait #2 samples tray spacing (1500 ms).
            await SignalAsync("3");
            int timersBeforeTray = clock.TimerCount;
            releaseScan2.SetResult();
            await clock.WaitForTimerAtAsync(TimeSpan.FromMilliseconds(1_650), after: timersBeforeTray);
            clock.Advance(TimeSpan.FromMilliseconds(1_499));
            Assert.Equal(2, Volatile.Read(ref scans));
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await scan3Entered.Task.WaitAsync(TestWait.Timeout);

            // Flipping back to visible causes wait #3 to return to 150 ms.
            registry.SetCompletionWindowVisible(true);
            await SignalAsync("4");
            int timersBeforeVisible = clock.TimerCount;
            releaseScan3.SetResult();
            await clock.WaitForTimerAtAsync(TimeSpan.FromMilliseconds(1_800), after: timersBeforeVisible);
            clock.Advance(TimeSpan.FromMilliseconds(150));
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
            Assert.Equal(4, Volatile.Read(ref scans));
        }
        finally
        {
            releaseScan1.TrySetResult();
            releaseScan2.TrySetResult();
            releaseScan3.TrySetResult();
        }

        static async Task HoldAsync(TaskCompletionSource entered, TaskCompletionSource release)
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task RegistrySwitchesBetweenPointRefreshPerWatchFallbackAndFullRebuildAcrossBoundaries()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkStateAccess access = WorkStateAccess.For(store);
        Seed(store, Url1, directory.Path, 40);
        Seed(store, Url2, directory.Path, 40);

        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        registry.SetCompletionScanSpacing(50, 100);
        await registry.StartAsync(lease);
        await WakeAsync();

        string volume = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(directory.Path)).Volume;
        // Phase A: single existing row change in Url1 -> incremental point read only (no batch read for Url1 or Url2).
        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            MediaWork row = Row(Url1, directory.Path, "m00");
            Assert.True(store.TryCommitMediaAdmitted(row with { Status = MediaWorkStatus.Succeeded, TargetVolume = volume }, row, admission));
        }
        WorkStoreQueryCounts beforeA = store.QueryCounts;
        await WakeAsync();
        WorkStoreQueryCounts afterA = store.QueryCounts;
        Assert.Equal(1, afterA.MediaPointReads - beforeA.MediaPointReads);
        Assert.Equal(1, afterA.MediaBatchReads - beforeA.MediaBatchReads); // wakeup watch only
        Assert.Equal(1, Snapshot(Url1).SavedMedia);
        Assert.Equal(0, Snapshot(Url2).SavedMedia);

        // Phase B: inserting a new row into Url1 falls back to a per-watch batch read for Url1 only (Url2 untouched).
        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            Assert.True(store.TryCommitMediaAdmitted(Row(Url1, directory.Path, "m99") with { Status = MediaWorkStatus.Succeeded, TargetVolume = volume },
                null, admission));
        }
        WorkStoreQueryCounts beforeB = store.QueryCounts;
        await WakeAsync();
        WorkStoreQueryCounts afterB = store.QueryCounts;
        Assert.Equal(1, afterB.MediaPointReads - beforeB.MediaPointReads); // TryRefreshMediaRows reads m99, sees it is new -> null
        Assert.Equal(2, afterB.MediaBatchReads - beforeB.MediaBatchReads); // Url1 + wakeup watch, not Url2
        Assert.Equal(41, Snapshot(Url1).Media.Count);
        Assert.Equal(2, Snapshot(Url1).SavedMedia);

        // Phase C: modifying more than DirtyMediaRowLimit (32) rows in Url1 collapses to a per-watch batch read without point reads.
        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            for (int i = 1; i <= WorkStateAccess.DirtyMediaRowLimit + 1; i++)
            {
                MediaWork current = Row(Url1, directory.Path, $"m{i:D2}");
                Assert.True(store.TryCommitMediaAdmitted(current with { Status = MediaWorkStatus.Succeeded, TargetVolume = volume }, current, admission));
            }
        }
        WorkStoreQueryCounts beforeC = store.QueryCounts;
        await WakeAsync();
        WorkStoreQueryCounts afterC = store.QueryCounts;
        Assert.Equal(0, afterC.MediaPointReads - beforeC.MediaPointReads);
        Assert.Equal(2, afterC.MediaBatchReads - beforeC.MediaBatchReads); // Url1 + wakeup watch, not Url2
        Assert.Equal(35, Snapshot(Url1).SavedMedia);

        // Phase D: overflowing DirtyResourceBudget forces a full rebuild across every watch (Url1, Url2 and wakeup watch).
        access.DirtyResourceBudget = WorkStateAccess.DirtyResourceBudgetMinimum;
        long overflowsBefore = access.DirtyOverflows;
        for (int i = 0; i <= WorkStateAccess.DirtyResourceBudgetMinimum; i++)
            access.MarkDirty($"https://stub.test/g/thread/overflow-{i}");
        Assert.Equal(overflowsBefore + 1, access.DirtyOverflows);
        WorkStoreQueryCounts beforeD = store.QueryCounts;
        await WakeAsync();
        WorkStoreQueryCounts afterD = store.QueryCounts;
        Assert.Equal(0, afterD.MediaPointReads - beforeD.MediaPointReads);
        Assert.Equal(3, afterD.MediaBatchReads - beforeD.MediaBatchReads); // Url1 + Url2 + wakeup watch
        Assert.Equal(41, Snapshot(Url1).Media.Count);
        Assert.Equal(40, Snapshot(Url2).Media.Count);

        ThreadWorkSnapshot Snapshot(string url) => registry.GetWorkSnapshots().Single(work => work.Url == url);
        async Task WakeAsync()
        {
            await registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", "299"), WakeUrl);
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
        }
    }

    [Fact]
    public async Task IncrementalSingleRowRefreshCompletesEndedWatchWithoutBatchReread()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BudgetTime clock = new();
        WorkStateStore store = new(directory.Path, lease);
        store.CommitIntent(new WorkResource
        {
            Url = Url1,
            OutputRoot = directory.Path,
            Generation = 1,
            IsThread = true,
            Intent = WorkIntent.Watching,
            Source = ThreadSourceStateValue.NotFound,
            EndObservedAt = clock.GetUtcNow().AddHours(-1)
        });
        for (int i = 0; i < 49; i++)
        {
            Assert.True(store.CommitMedia(Row(Url1, directory.Path, $"m{i:D2}") with
            {
                TargetVolume = "vol",
                Status = MediaWorkStatus.Succeeded
            }));
        }
        MediaWork blocker = Row(Url1, directory.Path, "m49") with
        {
            TargetVolume = "vol",
            Status = MediaWorkStatus.Waiting,
            DueAt = clock.GetUtcNow().AddHours(1)
        };
        Assert.True(store.CommitMedia(blocker));

        using StubImageBoard board = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        await using Registry registry = new([board], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        registry.SetCompletionScanSpacing(50, 100);
        await registry.StartAsync(lease);
        await WakeAsync();

        ThreadWorkSnapshot beforeSnapshot = registry.GetWorkSnapshots().Single(work => work.Url == Url1);
        Assert.Equal(WorkIntent.Watching, beforeSnapshot.Intent);
        Assert.Equal(49, beforeSnapshot.SavedMedia);
        Assert.Single(registry.Threads);

        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            Assert.True(store.TryCommitMediaAdmitted(blocker with { Status = MediaWorkStatus.Succeeded, DueAt = null },
                blocker, admission));
        }

        WorkStoreQueryCounts before = store.QueryCounts;
        await WakeAsync();
        WorkStoreQueryCounts after = store.QueryCounts;

        Assert.Equal(1, after.MediaPointReads - before.MediaPointReads);
        Assert.Equal(1, after.MediaBatchReads - before.MediaBatchReads); // wakeup watch only; Url1 was never batch-read
        ThreadWorkSnapshot completedSnapshot = registry.GetWorkSnapshots().Single(work => work.Url == Url1);
        Assert.Equal(WorkIntent.Completed, completedSnapshot.Intent);
        Assert.Equal(50, completedSnapshot.SavedMedia);
        Assert.Empty(registry.Threads);

        async Task WakeAsync()
        {
            await registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", "299"), WakeUrl);
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
        }
    }

    [Fact]
    public void CompletionMediaUpdateMatchesSqliteUtf8BinaryOrderAcrossVariantAndDestinationPath()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        store.CommitIntent(new WorkResource
        {
            Url = Url1, OutputRoot = directory.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Completed
        });

        string[] keys = ["a", "a1", "\uE000", "\uFFFF", "\U00010000", "\U0010FFFF"];
        List<MediaWork> inserted = new();
        foreach (string variant in keys.Reverse())
        foreach (string file in keys.Reverse())
        {
            MediaWork row = new()
            {
                ResourceUrl = Url1,
                Generation = 1,
                MediaIdentifier = "same",
                Variant = variant,
                DestinationPath = Path.Combine(directory.Path, file),
                DownloadUrl = "https://stub.test/same.bin",
                Status = MediaWorkStatus.Waiting
            };
            Assert.True(store.CommitMedia(row));
            inserted.Add(row);
        }

        ImmutableList<MediaWork> incremental = ImmutableList<MediaWork>.Empty;
        foreach (MediaWork row in inserted)
        {
            incremental = CompletionMedia.Update(incremental, row, out MediaWork? previous);
            Assert.Null(previous);
        }

        IReadOnlyList<MediaWork> sqliteOrder = store.LoadMedia(Url1, 1);
        Assert.Equal(sqliteOrder.ToArray(), incremental.ToArray());

        // Replacing one existing entry preserves exact object references of every neighbor.
        MediaWork replacement = incremental[5] with { Status = MediaWorkStatus.Succeeded };
        ImmutableList<MediaWork> updated = CompletionMedia.Update(incremental, replacement, out MediaWork? replaced);
        Assert.Same(incremental[5], replaced);
        Assert.Equal(incremental.Count, updated.Count);
        Assert.Same(replacement, updated[5]);
        for (int i = 0; i < updated.Count; i++)
            if (i != 5) Assert.Same(incremental[i], updated[i]);
    }

    [Fact]
    public void WorkMediaDerivationCacheEnforcesTextCharacterLimitForEvictionAndOversizedEntries()
    {
        ResourceId resource = new("stub", "g", "201");
        WorkMediaDerivationCache cache = new();
        int halfPlus = WorkMediaDerivationCache.TextCharacterLimit / 2 + 1024;
        MediaProviderMetadata firstProvider = new("m1", "original", "https://stub.test/1.bin", new string('a', halfPlus), 4, null, null);
        MediaProviderMetadata secondProvider = new("m2", "original", "https://stub.test/2.bin", new string('b', halfPlus), 4, null, null);
        MediaProviderMetadata oversizedProvider = new("m3", "original", "https://stub.test/3.bin",
            new string('c', WorkMediaDerivationCache.TextCharacterLimit + 1), 4, null, null);

        string firstKey = MediaRevisionKeys.CreateAcquisitionKey(resource, firstProvider);
        MediaAttachmentReferences firstRefs = MediaAttachmentReferences.CopyOf(
            [new AttachmentRevisionReference(resource, "1", 0, MediaRevisionKeys.CreateAttachmentKey(resource, "1", 0, firstProvider))]);
        string secondKey = MediaRevisionKeys.CreateAcquisitionKey(resource, secondProvider);
        MediaAttachmentReferences secondRefs = MediaAttachmentReferences.CopyOf(
            [new AttachmentRevisionReference(resource, "2", 0, MediaRevisionKeys.CreateAttachmentKey(resource, "2", 0, secondProvider))]);
        string oversizedKey = MediaRevisionKeys.CreateAcquisitionKey(resource, oversizedProvider);
        MediaAttachmentReferences oversizedRefs = MediaAttachmentReferences.CopyOf(
            [new AttachmentRevisionReference(resource, "3", 0, MediaRevisionKeys.CreateAttachmentKey(resource, "3", 0, oversizedProvider))]);

        WorkMediaDerivationCache.Validate(firstProvider, firstKey, firstRefs, cache);
        WorkMediaDerivationCache.Validate(firstProvider, firstKey, firstRefs, cache);
        Assert.Equal(2, cache.SuccessfulDerivations);

        // Only 1 reference each, yet combined retained text exceeds TextCharacterLimit -> first is evicted.
        WorkMediaDerivationCache.Validate(secondProvider, secondKey, secondRefs, cache);
        Assert.Equal(4, cache.SuccessfulDerivations);
        WorkMediaDerivationCache.Validate(firstProvider, firstKey, firstRefs, cache);
        Assert.Equal(6, cache.SuccessfulDerivations);

        // An entry larger than TextCharacterLimit is validated without being retained in the cache.
        WorkMediaDerivationCache.Validate(oversizedProvider, oversizedKey, oversizedRefs, cache);
        WorkMediaDerivationCache.Validate(oversizedProvider, oversizedKey, oversizedRefs, cache);
        Assert.Equal(10, cache.SuccessfulDerivations);
    }

    private static void Seed(WorkStateStore store, string url, string root, int count)
    {
        store.CommitIntent(new WorkResource
        {
            Url = url, OutputRoot = root, Generation = 1, IsThread = true, Intent = WorkIntent.Completed
        });
        for (int i = 0; i < count; i++)
            Assert.True(store.CommitMedia(Row(url, root, $"m{i:D2}")));
    }

    private static MediaWork Row(string url, string root, string id) => new()
    {
        ResourceUrl = url,
        Generation = 1,
        MediaIdentifier = id,
        DestinationPath = Path.Combine(root, id + ".bin"),
        DownloadUrl = $"https://stub.test/{id}.bin",
        Status = MediaWorkStatus.Waiting
    };
}
