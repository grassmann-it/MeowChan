using System.Collections.Immutable;
using MeowChan.Downloader;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class IncrementalCompletionTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private static readonly DateTimeOffset End = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(120)]
    [InlineData(4913)]
    [InlineData(7821)]
    public void RandomBatchesMatchSqliteFullScanAndOriginalCompletionRules(int seed)
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        WorkStateAccess access = WorkStateAccess.For(store);
        WorkResource owner = Seed(store, directory.Path);
        ImmutableList<MediaWork> view = ImmutableList<MediaWork>.Empty;
        CompletionMediaCounts counts = default;
        Random random = new(seed);
        string[] ids = ["a", "b", "\uE001", "\U00010000", "\U0010FFFF"];
        for (int batch = 0; batch < 100; batch++)
        {
            if (batch > 0 && batch % 20 == 0)
                owner = store.CommitIntent(owner with { Generation = owner.Generation + 1 });
            int writes = random.Next(1, 8);
            for (int i = 0; i < writes; i++)
            {
                MediaWork row = Row(directory.Path, ids[random.Next(ids.Length)], owner.Generation) with
                {
                    Variant = random.Next(2) == 0 ? "original" : "preview",
                    DestinationPath = Path.Combine(directory.Path, $"{random.Next(2)}.bin"),
                    Status = (MediaWorkStatus)random.Next(6),
                    ManualAttempt = random.Next(2) == 0,
                    TargetVolume = random.Next(2) == 0 ? "volume" : null,
                    HttpStatus = random.Next(3) switch { 0 => 404, 1 => 500, _ => null }
                };
                Assert.True(store.CommitMedia(row));
            }
            var (full, changes) = access.TakeDirtyChanges();
            IReadOnlyList<MediaWork> reference = store.LoadMedia(Url, owner.Generation);
            if (full || Assert.Single(changes).MediaKeys is not { } keys)
            {
                view = reference.ToImmutableList();
                counts = CompletionMediaCounts.From(view);
            }
            else
            {
                foreach (MediaWorkKey key in keys)
                {
                    MediaWork row = Assert.IsType<MediaWork>(access.FindMedia(key));
                    view = CompletionMedia.Update(view, row, out MediaWork? previous);
                    counts = counts.Replace(previous, row);
                }
            }
            Assert.Equal(reference.ToArray(), view.ToArray());
            Assert.Equal(CompletionMediaCounts.From(reference), counts);
            foreach (WorkIntent intent in new[] { WorkIntent.Watching, WorkIntent.Repairing })
            foreach (DateTimeOffset? end in new DateTimeOffset?[] { null, End })
            foreach (DateTimeOffset now in new[] { End.AddHours(12).AddTicks(-1), End.AddHours(12) })
                Assert.Equal(OriginalCanComplete(reference, intent, end, now), counts.CanComplete(intent, end, now));
        }
    }

    [Fact]
    public void ChangesCommittedDuringRefreshAreMergedAndKeyOverflowFallsBackPerWatch()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.True(access.TakeDirtyChanges().Full);
        MediaWorkKey first = new(Url, 1, "a", "original", "a.bin");
        MediaWorkKey second = first with { MediaId = "b" };
        access.MarkMediaDirty(first);
        WorkCacheChange batch = Assert.Single(access.TakeDirtyChanges().Changes);
        access.MarkMediaDirty(second);
        access.MarkMediaDirty(first);
        using (access.Enter(Url))
        {
            MediaWorkKey[] merged = Assert.IsType<MediaWorkKey[]>(access.MergeLatestMediaKeys(batch));
            Assert.Equal(2, merged.Length);
            Assert.Contains(first, merged);
            Assert.Contains(second, merged);
        }
        Assert.False(access.IsDirty(Url));
        for (int i = 0; i < 100; i++) access.MarkMediaDirty(first with { MediaId = i.ToString() });
        var (full, changes) = access.TakeDirtyChanges();
        Assert.False(full);
        Assert.Null(Assert.Single(changes).MediaKeys);
    }

    [Fact]
    public void RemovingLastBlockerPreservesExpiryBoundaryAndRepairSemantics()
    {
        MediaWork ready = Row(Path.GetTempPath(), "a") with
        { ManualAttempt = true, TargetVolume = "volume", HttpStatus = 404 };
        CompletionMediaCounts counts = CompletionMediaCounts.From([ready]);
        Assert.False(counts.CanComplete(WorkIntent.Watching, End, End.AddDays(1)));
        Assert.False(counts.CanComplete(WorkIntent.Repairing, End, End));
        MediaWork expired = ready with { Status = MediaWorkStatus.Expired, TargetVolume = null };
        counts = counts.Replace(ready, expired);
        Assert.True(counts.CanComplete(WorkIntent.Repairing, End, End));
        Assert.False(counts.CanComplete(WorkIntent.Watching, null, End.AddDays(1)));
        Assert.False(counts.CanComplete(WorkIntent.Watching, End, End.AddHours(12).AddTicks(-1)));
        Assert.True(counts.CanComplete(WorkIntent.Watching, End, End.AddHours(12)));
        counts = counts.Replace(expired, expired with { Status = MediaWorkStatus.Excluded });
        Assert.True(counts.CanComplete(WorkIntent.Watching, null, End));
    }

    [Fact]
    public async Task RegistryReadsOneRowForRepeatedStatusChangesAndRebuildsAfterExternalDeletion()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        WorkStateStore store = new(directory.Path, lease);
        Seed(store, directory.Path);
        for (int i = 0; i < 200; i++) Assert.True(store.CommitMedia(Row(directory.Path, i.ToString())));
        await using DownloadQueue queue = new(1, 1L << 30);
        await using Registry registry = new([], queue, directory.Path, TimeSpan.FromHours(1), 3600, workStore: store);
        registry.SetCompletionScanSpacing(50, 100);
        await registry.StartAsync(lease);
        await WakeAsync();
        ThreadWorkSnapshot before = Snapshot();
        Assert.Equal(200, before.Media.Count);
        Assert.Equal(0, before.SavedMedia);

        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
        {
            MediaWork row = Row(directory.Path, "12");
            MediaWork waiting = row with { Status = MediaWorkStatus.Waiting };
            Assert.True(store.TryCommitMediaAdmitted(waiting, row, admission));
            Assert.True(store.TryCommitMediaAdmitted(row with { Status = MediaWorkStatus.Succeeded }, waiting, admission));
        }
        WorkStoreQueryCounts beforeScan = store.QueryCounts;
        // Wake using a different, media-free watch; check the point read count for the changed watch.
        await WakeAsync();
        WorkStoreQueryCounts afterScan = store.QueryCounts;
        Assert.Equal(1, afterScan.MediaPointReads - beforeScan.MediaPointReads);
        Assert.Equal(1, afterScan.MediaBatchReads - beforeScan.MediaBatchReads); // only the wakeup watch
        ThreadWorkSnapshot after = Snapshot();
        Assert.Equal(1, after.SavedMedia);
        Assert.Equal(0, before.SavedMedia);

        using (SqliteConnection external = new(new SqliteConnectionStringBuilder
               { DataSource = Path.Combine(directory.Path, "work-state.sqlite"), Pooling = false }.ToString()))
        {
            external.Open();
            using SqliteCommand delete = external.CreateCommand();
            delete.CommandText = "DELETE FROM work_media WHERE resource_url=$url AND media_id='12'";
            delete.Parameters.AddWithValue("$url", Url);
            Assert.Equal(1, delete.ExecuteNonQuery());
        }
        await WakeAsync();
        Assert.Equal(199, Snapshot().Media.Count);
        Assert.Equal(0, Snapshot().SavedMedia);

        ThreadWorkSnapshot Snapshot() => registry.GetWorkSnapshots().Single(work => work.Url == Url);
        async Task WakeAsync()
        {
            await registry.SuppressArchivedThreadAsync(new ResourceId("stub", "g", "124"), "https://stub.test/g/thread/124");
            using CancellationTokenSource timeout = new(TestWait.Timeout);
            await registry.DrainBackgroundTasksAsync(timeout.Token);
        }
    }

    private static WorkResource Seed(WorkStateStore store, string root) => store.CommitIntent(new()
    {
        Url = Url, OutputRoot = root, Generation = 1, IsThread = true, Intent = WorkIntent.Completed
    });

    private static MediaWork Row(string root, string id, long generation = 1) => new()
    {
        ResourceUrl = Url, Generation = generation, MediaIdentifier = id,
        DestinationPath = Path.Combine(root, "media.bin"), DownloadUrl = "https://stub.test/media.bin",
        TargetVolume = "volume"
    };

    private static bool OriginalCanComplete(IReadOnlyList<MediaWork> media, WorkIntent intent, DateTimeOffset? end, DateTimeOffset now)
    {
        if (intent == WorkIntent.Repairing) return !media.Any(item => item.ManualAttempt && !item.RequiresTargetConfirmation);
        return !media.Any(item => item.Status == MediaWorkStatus.NeedsIntervention ||
                item.Status is not (MediaWorkStatus.Succeeded or MediaWorkStatus.Excluded) && item.HttpStatus != 404)
            && !media.Any(item => item.Status is not (MediaWorkStatus.Succeeded or MediaWorkStatus.Excluded or MediaWorkStatus.Expired))
            && !media.Any(item => item.Status is not (MediaWorkStatus.Succeeded or MediaWorkStatus.Excluded) &&
                (end == null || now < end.Value.AddHours(12)));
    }
}
