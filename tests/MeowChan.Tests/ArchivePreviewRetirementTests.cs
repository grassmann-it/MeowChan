using System.Collections;
using System.Reflection;
using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class ArchivePreviewRetirementTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private const string OtherUrl = "https://stub.test/g/thread/456";
    private const string OriginalUrl = "https://stub.test/m1.bin";
    private const string PreviewUrl = "https://stub.test/m1s.jpg";
    private static readonly JsonSerializerOptions JournalJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task SuccessfulOriginalRetiresNormalizedScheduledArchivePreviewWork()
    {
        using TempDirectory downloads = new();
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";
        string originalPath = Path.Combine(downloads.Path, "m1.bin");
        // Unnormalized path exercises Prepare(...) normalization identically on Unix and Windows.
        string unnormalizedPreviewPath = Path.Combine(downloads.Path, "sub", "..", "m1~preview.jpg");

        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = Url, OutputRoot = downloads.Path, Generation = 1, IsThread = true, Intent = WorkIntent.Watching
        });
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", Variant = "original",
            DestinationPath = originalPath, TargetVolume = volume, DownloadUrl = OriginalUrl,
            ThumbnailUrl = PreviewUrl, ExpectedSize = 3, Status = MediaWorkStatus.Ready
        }));
        Assert.True(store.CommitMedia(new MediaWork
        {
            ResourceUrl = Url, Generation = 1, MediaIdentifier = "m1", Variant = ArchivePreviewMedia.Variant,
            PreviewOnly = true, DestinationPath = unnormalizedPreviewPath, TargetVolume = volume,
            DownloadUrl = PreviewUrl, Status = MediaWorkStatus.Waiting, DueAt = DateTimeOffset.UtcNow.AddHours(1)
        }));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        FieldInfo scheduledField = typeof(DownloadQueue).GetField("_scheduled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object stateLock = typeof(DownloadQueue).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(queue)!;
        MethodInfo prepare = typeof(DownloadQueue).GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: [typeof(IThread), typeof(string), typeof(string), typeof(string)], modifiers: null)!;
        object prepared = prepare.Invoke(null, [thread, "m1", ArchivePreviewMedia.Variant, unnormalizedPreviewPath])!;
        object previewJob = prepared.GetType().GetProperty("Job")!.GetValue(prepared)!;
        bool IsPreviewScheduled()
        {
            lock (stateLock) return ((IDictionary)scheduledField.GetValue(queue)!).Contains(previewJob);
        }

        Assert.True(IsPreviewScheduled());

        await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
        await TestWait.UntilAsync(() =>
            store.LoadMedia(Url, 1).Single(row => row.Variant == "original").Status == MediaWorkStatus.Succeeded);
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

        MediaWork retired = Assert.Single(store.LoadMedia(Url, 1), row => row.Variant == ArchivePreviewMedia.Variant);
        Assert.Equal(MediaWorkStatus.Excluded, retired.Status);
        Assert.False(IsPreviewScheduled());
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(originalPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VariantLookupHandlesZeroOneAndMultipleTargetsInLoadMediaOrder(bool memory)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        IWorkStateStore store = memory ? new MemoryWorkStateStore() : new WorkStateStore(profile.Path, lease);
        WorkStateStore? sqlite = store as WorkStateStore;
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        store.CommitIntent(ThreadOwner(OtherUrl, downloads.Path, generation: 1));

        List<MediaWork> seedOriginals = new(100);
        for (int index = 0; index < 100; index++)
        {
            string id = $"m{index}";
            seedOriginals.Add(OriginalRow(Url, 1, downloads.Path, volume, id, MediaWorkStatus.Succeeded,
                $"https://stub.test/{id}s.jpg"));
        }
        SeedRows(store, seedOriginals);

        MediaWork m1Preview = PreviewRow(Url, 1, volume, "m1", Path.Combine(downloads.Path, "m1~preview.jpg"));
        // Insert out of target order on purpose to prove ascending ordinal target ordering matches LoadMedia.
        MediaWork m2Relocated = PreviewRow(Url, 1, volume, "m2", Path.Combine(downloads.Path, "z-relocated", "m2~preview.jpg"));
        MediaWork m2Legacy = PreviewRow(Url, 1, volume, "m2", Path.Combine(downloads.Path, "a-legacy", "m2~preview.jpg"));
        MediaWork m2Unnormalized = PreviewRow(Url, 1, volume, "m2", Path.Combine(downloads.Path, "sub", "..", "m2~preview.jpg"));
        MediaWork m3Preview = PreviewRow(Url, 1, volume, "m3", Path.Combine(downloads.Path, "m3~preview.jpg"));
        MediaWork otherThreadPreview = PreviewRow(OtherUrl, 1, volume, "m2", Path.Combine(downloads.Path, "other~preview.jpg"));

        Assert.True(store.CommitMedia(m1Preview));
        Assert.True(store.CommitMedia(m2Relocated));
        Assert.True(store.CommitMedia(m2Legacy));
        Assert.True(store.CommitMedia(m2Unnormalized));
        Assert.True(store.CommitMedia(m3Preview));
        Assert.True(store.CommitMedia(otherThreadPreview));

        WorkStateAccess access = WorkStateAccess.For(store);

        // Zero targets: zero materialized rows and zero JSON payload parses on SQLite.
        WorkStoreQueryCounts? zeroBefore = sqlite?.QueryCounts;
        long zeroVariantsBefore = sqlite?.MediaVariantReads ?? 0;
        long zeroParsesBefore = sqlite?.PayloadParses ?? 0;
        long fallbackBefore = access.Counts.FallbackReads;

        IReadOnlyList<MediaWork> none = access.FindMediaByVariant(Url, 1, "m0", ArchivePreviewMedia.Variant);
        Assert.Empty(none);
        Assert.Equal(fallbackBefore, access.Counts.FallbackReads);
        if (sqlite != null)
        {
            WorkStoreQueryCounts zeroAfter = sqlite.QueryCounts;
            Assert.Equal(0, zeroAfter.MediaBatchReads - zeroBefore!.Value.MediaBatchReads);
            Assert.Equal(0, zeroAfter.MaterializedRows - zeroBefore.Value.MaterializedRows);
            Assert.Equal(0, sqlite.PayloadParses - zeroParsesBefore);
            Assert.Equal(1, sqlite.MediaVariantReads - zeroVariantsBefore);
        }

        long preparedHitsAfterFirst = sqlite?.DatabaseSession.PreparedStats.Hits ?? 0;
        long readerOpensAfterFirst = sqlite?.DatabaseSession.Counters.ReaderOpens ?? 0;

        // One target: exactly one row materialized and parsed.
        WorkStoreQueryCounts? oneBefore = sqlite?.QueryCounts;
        long oneVariantsBefore = sqlite?.MediaVariantReads ?? 0;
        long oneParsesBefore = sqlite?.PayloadParses ?? 0;

        MediaWork single = Assert.Single(access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant));
        Assert.Equal(m1Preview, single);
        if (sqlite != null)
        {
            WorkStoreQueryCounts oneAfter = sqlite.QueryCounts;
            Assert.Equal(0, oneAfter.MediaBatchReads - oneBefore!.Value.MediaBatchReads);
            Assert.Equal(1, oneAfter.MaterializedRows - oneBefore.Value.MaterializedRows);
            Assert.Equal(1, sqlite.PayloadParses - oneParsesBefore);
            Assert.Equal(1, sqlite.MediaVariantReads - oneVariantsBefore);
        }

        // Multiple targets for the same media ID: all targets returned in ascending ordinal target order.
        WorkStoreQueryCounts? multiBefore = sqlite?.QueryCounts;
        long multiVariantsBefore = sqlite?.MediaVariantReads ?? 0;
        long multiParsesBefore = sqlite?.PayloadParses ?? 0;

        IReadOnlyList<MediaWork> multiple = access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant);
        string[] expectedPaths = new[] { m2Legacy.DestinationPath, m2Unnormalized.DestinationPath, m2Relocated.DestinationPath }
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedPaths, multiple.Select(row => row.DestinationPath).ToArray());
        if (sqlite != null)
        {
            WorkStoreQueryCounts multiAfter = sqlite.QueryCounts;
            Assert.Equal(0, multiAfter.MediaBatchReads - multiBefore!.Value.MediaBatchReads);
            Assert.Equal(3, multiAfter.MaterializedRows - multiBefore.Value.MaterializedRows);
            Assert.Equal(3, sqlite.PayloadParses - multiParsesBefore);
            Assert.Equal(1, sqlite.MediaVariantReads - multiVariantsBefore);
            Assert.Equal(2, sqlite.DatabaseSession.PreparedStats.Hits - preparedHitsAfterFirst);
            Assert.Equal(readerOpensAfterFirst, sqlite.DatabaseSession.Counters.ReaderOpens);

            MediaWork[] fromBatch = store.LoadMedia(Url, 1)
                .Where(row => row.MediaIdentifier == "m2" && ArchivePreviewMedia.IsPreviewVariant(row.Variant))
                .ToArray();
            Assert.Equal(fromBatch, multiple.ToArray());
        }

        // Updating an existing single target or one target in a multi-target group replaces in place.
        MediaWork m1Updated = m1Preview with { Status = MediaWorkStatus.Excluded, DueAt = null };
        MediaWork m2LegacyUpdated = m2Legacy with { Status = MediaWorkStatus.Excluded, DueAt = null };
        Assert.True(store.CommitMedia(m1Updated));
        Assert.True(store.CommitMedia(m2LegacyUpdated));
        Assert.Equal(m1Updated, Assert.Single(access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant)));
        IReadOnlyList<MediaWork> updatedMulti = access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant);
        Assert.Equal(3, updatedMulti.Count);
        Assert.Equal(MediaWorkStatus.Excluded, updatedMulti.Single(row => row.DestinationPath == m2Legacy.DestinationPath).Status);

        // Advancing generation keeps generation 1 and generation 2 previews isolated.
        store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 2));
        MediaWork m2Gen2 = PreviewRow(Url, 2, volume, "m2", Path.Combine(downloads.Path, "gen2", "m2~preview.jpg"));
        Assert.True(store.CommitMedia(m2Gen2));
        Assert.Equal(expectedPaths,
            access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant).Select(row => row.DestinationPath).ToArray());
        Assert.Equal(m2Gen2, Assert.Single(access.FindMediaByVariant(Url, 2, "m2", ArchivePreviewMedia.Variant)));
        Assert.Equal(fallbackBefore, access.Counts.FallbackReads);
    }

    [Fact]
    public async Task SqliteOriginalCompletionsAvoidThreadScansAndStayConstantCostAt100And1000Originals()
    {
        const int completedCount = 10;
        (long Rows, long Parses) hundred = await MeasureSqliteOriginalCompletionsAsync(totalOriginals: 100, completedCount);
        (long Rows, long Parses) thousand = await MeasureSqliteOriginalCompletionsAsync(totalOriginals: 1_000, completedCount);

        // Per-completion work is independent of thread size: 1,000 originals materialize the exact same row count as 100.
        Assert.Equal(hundred.Rows, thousand.Rows);
        Assert.Equal(hundred.Parses, thousand.Parses);
        Assert.InRange(thousand.Rows, completedCount, completedCount * 10);
        Assert.InRange(thousand.Parses, completedCount, completedCount * 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulOriginalRetiresAllPreviewTargetsWithoutBatchScanAndPreservesOtherMedia(bool memory)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        IWorkStateStore store = memory ? new MemoryWorkStateStore() : new WorkStateStore(profile.Path, lease);
        WorkStateStore? sqlite = store as WorkStateStore;
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource owner = store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        List<MediaWork> seedOriginals = new(99);
        for (int index = 0; index < 99; index++)
        {
            string id = $"seed-{index}";
            seedOriginals.Add(OriginalRow(Url, 1, downloads.Path, volume, id, MediaWorkStatus.Succeeded,
                $"https://stub.test/{id}s.jpg"));
        }
        SeedRows(store, seedOriginals);

        string originalPath = Path.Combine(downloads.Path, "m1.bin");
        string legacyPreview = Path.Combine(downloads.Path, "legacy", "m1~preview.jpg");
        string relocatedPreview = Path.Combine(downloads.Path, "relocated", "m1~preview.webp");
        string unnormalizedPreview = Path.Combine(downloads.Path, "sub", "..", "m1~preview.jpg");
        string otherPreview = Path.Combine(downloads.Path, "m2~preview.jpg");

        Assert.True(store.CommitMedia(OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Ready, PreviewUrl)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", legacyPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", relocatedPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", unnormalizedPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m2", otherPreview)));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        if (!memory) lease.Admission.CompleteStartup();
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        try
        {
            Assert.True(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, legacyPreview));
            Assert.True(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, relocatedPreview));
            Assert.True(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, unnormalizedPreview));
            Assert.True(IsScheduled(queue, thread, "m2", ArchivePreviewMedia.Variant, otherPreview));

            WorkStateAccess access = WorkStateAccess.For(store);
            WorkStoreQueryCounts? beforeStore = sqlite?.QueryCounts;
            long beforeVariants = sqlite?.MediaVariantReads ?? 0;
            WorkQueryCounts beforeAccess = access.Counts;

            await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
            await TestWait.UntilAsync(() => thread.IsMediaDownloaded("m1"));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            WorkStoreQueryCounts? afterStore = sqlite?.QueryCounts;
            long afterVariants = sqlite?.MediaVariantReads ?? 0;
            WorkQueryCounts afterAccess = access.Counts;

            Assert.Equal(0, afterAccess.FallbackReads - beforeAccess.FallbackReads);
            if (sqlite != null)
            {
                Assert.Equal(0, afterStore!.Value.MediaBatchReads - beforeStore!.Value.MediaBatchReads);
                Assert.Equal(1, afterVariants - beforeVariants);
                Assert.InRange(afterStore.Value.MaterializedRows - beforeStore.Value.MaterializedRows, 3, 24);
            }

            IReadOnlyList<MediaWork> retiredRows = access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant);
            Assert.Equal(3, retiredRows.Count);
            Assert.All(retiredRows, row =>
            {
                Assert.Equal(MediaWorkStatus.Excluded, row.Status);
                Assert.Null(row.CommittedAssetId);
                Assert.Null(row.DueAt);
                Assert.Null(row.Failure);
                Assert.Null(row.FailureReason);
                Assert.Null(row.HttpStatus);
                Assert.False(row.ManualAttempt);
                Assert.Null(row.ResumeReceipt);
                Assert.Null(row.VerificationReceipt);
            });
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, legacyPreview));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, relocatedPreview));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, unnormalizedPreview));

            MediaWork untouched = Assert.Single(access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant));
            Assert.Equal(MediaWorkStatus.Waiting, untouched.Status);
            Assert.NotNull(untouched.DueAt);
            Assert.True(IsScheduled(queue, thread, "m2", ArchivePreviewMedia.Variant, otherPreview));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(originalPath));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task RepeatedCompletionSkipsAlreadyExcludedPreviewsWithZeroConditionalWrites()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource owner = store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        MediaWork original = OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Succeeded, PreviewUrl);
        string firstPreview = Path.Combine(downloads.Path, "first", "m1~preview.jpg");
        string secondPreview = Path.Combine(downloads.Path, "second", "m1~preview.jpg");
        string otherPreview = Path.Combine(downloads.Path, "m2~preview.jpg");
        Assert.True(store.CommitMedia(original));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", firstPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", secondPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m2", otherPreview)));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        lease.Admission.CompleteStartup();
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        DownloadItem item = new(new Uri(OriginalUrl), original.DestinationPath, board, thread, "m1", expectedSize: 3)
        {
            ThumbnailUri = new Uri(PreviewUrl)
        };
        WorkStateAccess access = WorkStateAccess.For(store);
        try
        {
            using (access.Enter(Url))
                queue.RetireArchivePreviewWorkLocked(store, owner, item, original, admission: null);

            Assert.All(access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant),
                row => Assert.Equal(MediaWorkStatus.Excluded, row.Status));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, firstPreview));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, secondPreview));

            WorkQueryCounts beforeAccess = access.Counts;
            WorkStoreQueryCounts beforeStore = store.QueryCounts;
            long beforeVariants = store.MediaVariantReads;

            using (access.Enter(Url))
                queue.RetireArchivePreviewWorkLocked(store, owner, item, original, admission: null);

            Assert.Equal(0, access.Counts.ConditionalWrites - beforeAccess.ConditionalWrites);
            Assert.Equal(0, store.QueryCounts.MediaBatchReads - beforeStore.MediaBatchReads);
            Assert.Equal(1, store.MediaVariantReads - beforeVariants);
            Assert.All(access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant),
                row => Assert.Equal(MediaWorkStatus.Excluded, row.Status));
            Assert.Equal(MediaWorkStatus.Waiting,
                Assert.Single(access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant)).Status);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task StaleGenerationAndConcurrentStateChangeMatchFallbackReferenceBehavior()
    {
        (MediaWorkStatus Gen1, MediaWorkStatus Gen2) narrowStale = await RunStaleGenerationRetirementAsync(useFallback: false);
        (MediaWorkStatus Gen1, MediaWorkStatus Gen2) fallbackStale = await RunStaleGenerationRetirementAsync(useFallback: true);
        Assert.Equal((MediaWorkStatus.Waiting, MediaWorkStatus.Waiting), narrowStale);
        Assert.Equal(fallbackStale, narrowStale);

        MediaWork narrowConcurrent = await RunConcurrentMutationRetirementAsync(useFallback: false);
        MediaWork fallbackConcurrent = await RunConcurrentMutationRetirementAsync(useFallback: true);
        Assert.Equal(MediaWorkStatus.Waiting, narrowConcurrent.Status);
        Assert.Equal(7, narrowConcurrent.Attempts);
        Assert.Equal("concurrent", narrowConcurrent.Failure);
        Assert.Equal(
            (fallbackConcurrent.Status, fallbackConcurrent.Attempts, fallbackConcurrent.Failure),
            (narrowConcurrent.Status, narrowConcurrent.Attempts, narrowConcurrent.Failure));
    }

    [Fact]
    public async Task RetirementForwardsCallerAdmissionTokenAndRejectsUnadmittedWriteDuringShutdown()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource owner = store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        MediaWork original1 = OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Succeeded, PreviewUrl);
        MediaWork original2 = OriginalRow(Url, 1, downloads.Path, volume, "m2", MediaWorkStatus.Succeeded, "https://stub.test/m2s.jpg");
        Assert.True(store.CommitMedia(original1));
        Assert.True(store.CommitMedia(original2));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", Path.Combine(downloads.Path, "m1~preview.jpg"))));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m2", Path.Combine(downloads.Path, "m2~preview.jpg"))));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        lease.Admission.CompleteStartup();
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        int observedWrites = 0;
        store.AdmittedWriteObserver = () => Interlocked.Increment(ref observedWrites);
        WorkStateAccess access = WorkStateAccess.For(store);
        DownloadItem item1 = new(new Uri(OriginalUrl), original1.DestinationPath, board, thread, "m1", expectedSize: 3)
        {
            ThumbnailUri = new Uri(PreviewUrl)
        };
        DownloadItem item2 = new(new Uri("https://stub.test/m2.bin"), original2.DestinationPath, board, thread, "m2", expectedSize: 3)
        {
            ThumbnailUri = new Uri("https://stub.test/m2s.jpg")
        };

        try
        {
            using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
            {
                // Sealing ingress rejects new store-writer reservations while keeping the caller's active token valid.
                lease.Admission.BeginShutdown();
                using (access.Enter(Url))
                {
                    queue.RetireArchivePreviewWorkLocked(store, owner, item1, original1, admission);
                    Assert.Throws<InvalidOperationException>(() =>
                        queue.RetireArchivePreviewWorkLocked(store, owner, item2, original2, admission: null));
                }
            }

            Assert.Equal(1, Volatile.Read(ref observedWrites));
            Assert.Equal(MediaWorkStatus.Excluded,
                Assert.Single(access.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant)).Status);
            Assert.Equal(MediaWorkStatus.Waiting,
                Assert.Single(access.FindMediaByVariant(Url, 1, "m2", ArchivePreviewMedia.Variant)).Status);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task ForeignStoreWithoutVariantCapabilityRetiresMultiplePreviewsViaCompatibleFallback()
    {
        using TempDirectory downloads = new();
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";
        MemoryWorkStateStore inner = new();
        BatchOnlyStore store = new(inner);

        WorkResource owner = store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        string originalPath = Path.Combine(downloads.Path, "m1.bin");
        string firstPreview = Path.Combine(downloads.Path, "legacy", "m1~preview.jpg");
        string secondPreview = Path.Combine(downloads.Path, "sub", "..", "m1~preview.jpg");
        string otherPreview = Path.Combine(downloads.Path, "m2~preview.jpg");

        Assert.True(store.CommitMedia(OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Ready, PreviewUrl)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", firstPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m1", secondPreview)));
        Assert.True(store.CommitMedia(PreviewRow(Url, 1, volume, "m2", otherPreview)));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        try
        {
            WorkStateAccess access = WorkStateAccess.For(store);
            long fallbackBefore = access.Counts.FallbackReads;

            await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
            await TestWait.UntilAsync(() => thread.IsMediaDownloaded("m1"));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            Assert.True(access.Counts.FallbackReads > fallbackBefore);
            MediaWork[] retired = inner.LoadMedia(Url, 1)
                .Where(row => row.MediaIdentifier == "m1" && ArchivePreviewMedia.IsPreviewVariant(row.Variant))
                .ToArray();
            Assert.Equal(2, retired.Length);
            Assert.All(retired, row => Assert.Equal(MediaWorkStatus.Excluded, row.Status));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, firstPreview));
            Assert.False(IsScheduled(queue, thread, "m1", ArchivePreviewMedia.Variant, secondPreview));
            Assert.Equal(MediaWorkStatus.Waiting,
                inner.LoadMedia(Url, 1).Single(row => row.MediaIdentifier == "m2" && ArchivePreviewMedia.IsPreviewVariant(row.Variant)).Status);
            Assert.True(IsScheduled(queue, thread, "m2", ArchivePreviewMedia.Variant, otherPreview));
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(originalPath));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public void CorruptMatchingPreviewRowFailsStrictValidationWithoutPoisoningPreparedStatement()
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        MediaWork valid = PreviewRow(Url, 1, volume, "m-good", Path.Combine(downloads.Path, "good~preview.jpg"));
        MediaWork corruptJson = PreviewRow(Url, 1, volume, "m-bad", Path.Combine(downloads.Path, "bad~preview.jpg"));
        MediaWork wrongKeyTarget = PreviewRow(Url, 1, volume, "m-mismatch", Path.Combine(downloads.Path, "mismatch~preview.jpg"));
        Assert.True(store.CommitMedia(valid));
        Assert.True(store.CommitMedia(corruptJson));
        Assert.True(store.CommitMedia(wrongKeyTarget));

        using (var writer = store.DatabaseSession.Write())
        using (SqliteTransaction transaction = writer.BeginTransaction())
        {
            using (SqliteCommand badJson = writer.CreateCommand())
            {
                badJson.Transaction = transaction;
                badJson.CommandText = "UPDATE work_media SET payload='not-json' WHERE resource_url=$url AND generation=1 AND media_id='m-bad'";
                badJson.Parameters.AddWithValue("$url", Url);
                Assert.Equal(1, badJson.ExecuteNonQuery());
            }
            using (SqliteCommand badKey = writer.CreateCommand())
            {
                badKey.Transaction = transaction;
                badKey.CommandText = "UPDATE work_media SET payload=$payload WHERE resource_url=$url AND generation=1 AND media_id='m-mismatch'";
                badKey.Parameters.AddWithValue("$url", Url);
                badKey.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(
                    wrongKeyTarget with { MediaIdentifier = "m-other" }, JournalJson));
                Assert.Equal(1, badKey.ExecuteNonQuery());
            }
            transaction.Commit();
        }

        WorkStateAccess access = WorkStateAccess.For(store);
        Assert.Equal(valid, Assert.Single(access.FindMediaByVariant(Url, 1, "m-good", ArchivePreviewMedia.Variant)));
        long hitsBefore = store.DatabaseSession.PreparedStats.Hits;

        Assert.ThrowsAny<Exception>(() => access.FindMediaByVariant(Url, 1, "m-bad", ArchivePreviewMedia.Variant));
        Assert.Throws<InvalidDataException>(() => access.FindMediaByVariant(Url, 1, "m-mismatch", ArchivePreviewMedia.Variant));

        // The cached prepared statement stays healthy and reusable after validation errors.
        Assert.Equal(valid, Assert.Single(access.FindMediaByVariant(Url, 1, "m-good", ArchivePreviewMedia.Variant)));
        Assert.True(store.DatabaseSession.PreparedStats.Hits > hitsBefore);
        Assert.True(store.DatabaseSession.PreparedStats.CachedCount > 0);
    }

    private static async Task<(long MaterializedRows, long PayloadParses)> MeasureSqliteOriginalCompletionsAsync(
        int totalOriginals, int completedCount)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource owner = store.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        int seededCount = totalOriginals - completedCount;
        List<MediaWork> seedOriginals = new(seededCount);
        for (int index = 0; index < seededCount; index++)
        {
            string id = $"seed-{index}";
            seedOriginals.Add(OriginalRow(Url, 1, downloads.Path, volume, id, MediaWorkStatus.Succeeded,
                $"https://stub.test/{id}s.jpg"));
        }
        SeedRows(store, seedOriginals);

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.ProbeOverride = (_, _, _, _) => Task.FromResult<string?>(null);
        lease.Admission.CompleteStartup();
        await queue.SetPausedAsync(true).WaitAsync(TestWait.Timeout);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);

        WorkStateAccess access = WorkStateAccess.For(store);
        WorkStoreQueryCounts beforeStore = store.QueryCounts;
        long beforeVariants = store.MediaVariantReads;
        long beforeParses = store.PayloadParses;
        long beforePreparedHits = store.DatabaseSession.PreparedStats.Hits;
        WorkQueryCounts beforeAccess = access.Counts;

        try
        {
            for (int index = 0; index < completedCount; index++)
            {
                string id = $"dl-{index}";
                DownloadItem item = new(new Uri($"https://stub.test/{id}.bin"), Path.Combine(downloads.Path, $"{id}.bin"),
                    board, thread, id, expectedSize: 3)
                {
                    ThumbnailUri = new Uri($"https://stub.test/{id}s.jpg")
                };
                Assert.True(queue.TryEnqueue(item));
            }

            await queue.SetPausedAsync(false).WaitAsync(TestWait.Timeout);
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);

            WorkStoreQueryCounts afterStore = store.QueryCounts;
            long afterVariants = store.MediaVariantReads;
            long afterParses = store.PayloadParses;
            long afterPreparedHits = store.DatabaseSession.PreparedStats.Hits;
            WorkQueryCounts afterAccess = access.Counts;

            Assert.Equal(0, afterStore.MediaBatchReads - beforeStore.MediaBatchReads);
            Assert.Equal(0, afterStore.ResourceBatchReads - beforeStore.ResourceBatchReads);
            Assert.Equal(completedCount, afterVariants - beforeVariants);
            Assert.Equal(0, afterAccess.FallbackReads - beforeAccess.FallbackReads);
            Assert.True(afterPreparedHits - beforePreparedHits >= completedCount - 1);

            for (int index = 0; index < completedCount; index++)
            {
                string id = $"dl-{index}";
                Assert.True(thread.IsMediaDownloaded(id));
                Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(downloads.Path, $"{id}.bin")));
            }

            return (afterStore.MaterializedRows - beforeStore.MaterializedRows, afterParses - beforeParses);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private static async Task<(MediaWorkStatus Gen1, MediaWorkStatus Gen2)> RunStaleGenerationRetirementAsync(bool useFallback)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore sqlite = new(profile.Path, lease);
        IWorkStateStore store = useFallback ? new BatchOnlyStore(sqlite) : sqlite;
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource gen1Owner = sqlite.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        MediaWork gen1Original = OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Succeeded, PreviewUrl);
        Assert.True(sqlite.CommitMedia(gen1Original));
        Assert.True(sqlite.CommitMedia(PreviewRow(Url, 1, volume, "m1", Path.Combine(downloads.Path, "g1~preview.jpg"))));

        sqlite.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 2));
        Assert.True(sqlite.CommitMedia(PreviewRow(Url, 2, volume, "m1", Path.Combine(downloads.Path, "g2~preview.jpg"))));

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        lease.Admission.CompleteStartup();
        DownloadItem item = new(new Uri(OriginalUrl), gen1Original.DestinationPath, board, thread, "m1", expectedSize: 3)
        {
            ThumbnailUri = new Uri(PreviewUrl)
        };

        WorkStateAccess access = WorkStateAccess.For(store);
        WorkStoreQueryCounts beforeStore = sqlite.QueryCounts;
        long beforeVariants = sqlite.MediaVariantReads;
        long beforeFallbacks = access.Counts.FallbackReads;

        try
        {
            using (access.Enter(Url))
                queue.RetireArchivePreviewWorkLocked(store, gen1Owner, item, gen1Original, admission: null);

            if (useFallback)
            {
                Assert.True(access.Counts.FallbackReads > beforeFallbacks);
            }
            else
            {
                Assert.Equal(0, sqlite.QueryCounts.MediaBatchReads - beforeStore.MediaBatchReads);
                Assert.Equal(1, sqlite.MediaVariantReads - beforeVariants);
                Assert.Equal(beforeFallbacks, access.Counts.FallbackReads);
            }

            MediaWork gen1Row = Assert.Single(sqlite.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant));
            MediaWork gen2Row = Assert.Single(sqlite.FindMediaByVariant(Url, 2, "m1", ArchivePreviewMedia.Variant));
            return (gen1Row.Status, gen2Row.Status);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private static async Task<MediaWork> RunConcurrentMutationRetirementAsync(bool useFallback)
    {
        using TempDirectory profile = new();
        using TempDirectory downloads = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore sqlite = new(profile.Path, lease);
        string volume = DownloadVolumeIdentity.Read(downloads.Path) ?? "fixture:volume";

        WorkResource owner = sqlite.CommitIntent(ThreadOwner(Url, downloads.Path, generation: 1));
        MediaWork original = OriginalRow(Url, 1, downloads.Path, volume, "m1", MediaWorkStatus.Succeeded, PreviewUrl);
        MediaWork initialPreview = PreviewRow(Url, 1, volume, "m1", Path.Combine(downloads.Path, "m1~preview.jpg")) with
        {
            Attempts = 1
        };
        Assert.True(sqlite.CommitMedia(original));
        Assert.True(sqlite.CommitMedia(initialPreview));

        void MutateConcurrently()
        {
            Assert.True(sqlite.CommitMedia(initialPreview with { Attempts = 7, Failure = "concurrent" }));
        }

        IWorkStateStore store;
        if (useFallback)
        {
            store = new BatchOnlyStore(sqlite) { AfterNextMediaRead = MutateConcurrently };
        }
        else
        {
            store = new VariantMutatingStore(sqlite) { AfterNextVariantLookup = MutateConcurrently };
        }

        using StubImageBoard board = new();
        ProbeThread thread = new(board.Board, new Uri(Url));
        await using DownloadQueue queue = new(1, 1L << 30);
        lease.Admission.CompleteStartup();
        DownloadItem item = new(new Uri(OriginalUrl), original.DestinationPath, board, thread, "m1", expectedSize: 3)
        {
            ThumbnailUri = new Uri(PreviewUrl)
        };

        WorkStateAccess access = WorkStateAccess.For(store);
        try
        {
            using (access.Enter(Url))
                queue.RetireArchivePreviewWorkLocked(store, owner, item, original, admission: null);
            return Assert.Single(sqlite.FindMediaByVariant(Url, 1, "m1", ArchivePreviewMedia.Variant));
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private static WorkResource ThreadOwner(string url, string root, long generation) => new()
    {
        Url = url,
        OutputRoot = root,
        Generation = generation,
        IsThread = true,
        Intent = WorkIntent.Watching
    };

    private static MediaWork OriginalRow(string url, long generation, string root, string volume, string id,
        MediaWorkStatus status, string? thumbnailUrl) => new()
    {
        ResourceUrl = url,
        Generation = generation,
        MediaIdentifier = id,
        Variant = "original",
        DestinationPath = Path.Combine(root, id + ".bin"),
        TargetVolume = volume,
        DownloadUrl = $"https://stub.test/{id}.bin",
        ThumbnailUrl = thumbnailUrl,
        ExpectedSize = 3,
        Status = status
    };

    private static MediaWork PreviewRow(string url, long generation, string volume, string id, string destinationPath) => new()
    {
        ResourceUrl = url,
        Generation = generation,
        MediaIdentifier = id,
        Variant = ArchivePreviewMedia.Variant,
        PreviewOnly = true,
        DestinationPath = destinationPath,
        TargetVolume = volume,
        DownloadUrl = $"https://stub.test/{id}s.jpg",
        Status = MediaWorkStatus.Waiting,
        DueAt = DateTimeOffset.UtcNow.AddHours(1)
    };

    private static void SeedRows(IWorkStateStore store, IReadOnlyList<MediaWork> rows)
    {
        if (store is not WorkStateStore sqlite)
        {
            foreach (MediaWork row in rows) Assert.True(store.CommitMedia(row));
            return;
        }
        using var writer = sqlite.DatabaseSession.Write();
        using SqliteTransaction transaction = writer.BeginTransaction();
        using SqliteCommand insert = writer.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            "INSERT INTO work_media(resource_url,generation,media_id,variant,target,payload) VALUES($url,$generation,$id,$variant,$target,$payload)";
        SqliteParameter url = insert.Parameters.Add("$url", SqliteType.Text);
        SqliteParameter generation = insert.Parameters.Add("$generation", SqliteType.Integer);
        SqliteParameter id = insert.Parameters.Add("$id", SqliteType.Text);
        SqliteParameter variant = insert.Parameters.Add("$variant", SqliteType.Text);
        SqliteParameter target = insert.Parameters.Add("$target", SqliteType.Text);
        SqliteParameter payload = insert.Parameters.Add("$payload", SqliteType.Text);
        foreach (MediaWork row in rows)
        {
            WorkStateStore.Validate(row);
            url.Value = row.ResourceUrl;
            generation.Value = row.Generation;
            id.Value = row.MediaIdentifier;
            variant.Value = row.Variant;
            target.Value = row.DestinationPath;
            payload.Value = JsonSerializer.Serialize(row, JournalJson);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static bool IsScheduled(DownloadQueue queue, IThread thread, string mediaId, string variant, string destinationPath)
    {
        FieldInfo scheduledField = typeof(DownloadQueue).GetField("_scheduled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object stateLock = typeof(DownloadQueue).GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(queue)!;
        MethodInfo prepare = typeof(DownloadQueue).GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: [typeof(IThread), typeof(string), typeof(string), typeof(string)], modifiers: null)!;
        object prepared = prepare.Invoke(null, [thread, mediaId, variant, destinationPath])!;
        object job = prepared.GetType().GetProperty("Job")!.GetValue(prepared)!;
        lock (stateLock) return ((IDictionary)scheduledField.GetValue(queue)!).Contains(job);
    }

    private sealed class BatchOnlyStore(IWorkStateStore inner) : IWorkStateStore
    {
        internal Action? AfterNextMediaRead;
        public IReadOnlyList<WorkResource> LoadResources() => inner.LoadResources();
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation)
        {
            IReadOnlyList<MediaWork> snapshot = inner.LoadMedia(url, generation);
            Interlocked.Exchange(ref AfterNextMediaRead, null)?.Invoke();
            return snapshot;
        }
        public WorkResource CommitIntent(WorkResource resource) => inner.CommitIntent(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source,
            DateTimeOffset observedAt, string? finalSnapshotJson = null)
            => inner.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        public WorkResource? CommitState(WorkResource resource) => inner.CommitState(resource);
        public bool CommitMedia(MediaWork media) => inner.CommitMedia(media);
    }

    private sealed class VariantMutatingStore(WorkStateStore inner)
        : IWorkStateStore, IConditionalWorkStateStore, IMediaVariantWorkStateStore
    {
        private IConditionalWorkStateStore Conditional => inner;
        private IMediaVariantWorkStateStore VariantLookup => inner;
        internal Action? AfterNextVariantLookup;
        public IReadOnlyList<WorkResource> LoadResources() => inner.LoadResources();
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation) => inner.LoadMedia(url, generation);
        public WorkResource CommitIntent(WorkResource resource) => inner.CommitIntent(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source,
            DateTimeOffset observedAt, string? finalSnapshotJson = null)
            => inner.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        public WorkResource? CommitState(WorkResource resource) => inner.CommitState(resource);
        public bool CommitMedia(MediaWork media) => inner.CommitMedia(media);
        WorkResource? IConditionalWorkStateStore.FindResource(string url) => Conditional.FindResource(url);
        MediaWork? IConditionalWorkStateStore.FindMedia(MediaWorkKey key) => Conditional.FindMedia(key);
        bool IConditionalWorkStateStore.TryCommitMedia(MediaWork next, MediaWork? expected)
            => Conditional.TryCommitMedia(next, expected);
        WorkResource IConditionalWorkStateStore.CommitIntentUnderFence(WorkResource resource)
            => Conditional.CommitIntentUnderFence(resource);
        WorkResource? IConditionalWorkStateStore.CommitStateUnderFence(WorkResource resource)
            => Conditional.CommitStateUnderFence(resource);
        WorkResource? IConditionalWorkStateStore.CommitEndUnderFence(string url, long generation,
            ThreadSourceStateValue source, DateTimeOffset observedAt, string? finalSnapshotJson)
            => Conditional.CommitEndUnderFence(url, generation, source, observedAt, finalSnapshotJson);
        IReadOnlyList<MediaWork> IMediaVariantWorkStateStore.FindMediaByVariant(string url, long generation,
            string mediaId, string variant)
        {
            IReadOnlyList<MediaWork> snapshot = VariantLookup.FindMediaByVariant(url, generation, mediaId, variant);
            Interlocked.Exchange(ref AfterNextVariantLookup, null)?.Invoke();
            return snapshot;
        }
    }
}
