using System.Collections.Immutable;
using MeowChan.Persistence;

namespace MeowChan.Tests;

// A written media row of an otherwise unchanged watch is tracked and read alone. The work cache no longer parses every
// media row of the thread for one finished download, receipt or retry state.
public sealed class WorkCacheRowRefreshTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void AWrittenMediaRowIsTrackedAloneAndAResourceChangeWins()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.True(access.TakeDirtyChanges().Full); // the initial view is always built in full
        MediaWorkKey a = Key("a"), b = Key("b");
        access.MarkMediaDirty(a);
        access.MarkMediaDirty(a);
        access.MarkMediaDirty(b);
        Assert.True(access.IsDirty(Url));
        Assert.Equal((false, 1), access.DirtyCount);

        (bool full, WorkCacheChange[] entries) = access.TakeDirtyChanges();
        Assert.False(full);
        WorkCacheChange entry = Assert.Single(entries);
        Assert.Equal(Url, entry.Url);
        Assert.Equal(new[] { a, b }, entry.MediaKeys!.OrderBy(key => key.MediaId, StringComparer.Ordinal).ToArray());
        Assert.False(access.IsDirty(Url));

        // A change of the watch row itself makes the whole resource due, whether it comes before or after row marks.
        access.MarkMediaDirty(a);
        access.MarkDirty(Url);
        access.MarkMediaDirty(b);
        Assert.Null(Assert.Single(access.TakeDirtyChanges().Changes).MediaKeys);

        // The URL view of the dirty set is unchanged.
        access.MarkMediaDirty(a);
        (bool rebuild, string[] urls) = access.TakeDirty();
        Assert.False(rebuild);
        Assert.Equal([Url], urls);
    }

    [Fact]
    public void ManyWrittenRowsOfOneResourceBecomeOneResourceReread()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.True(access.TakeDirtyChanges().Full);
        for (int index = 0; index < WorkStateAccess.DirtyMediaRowLimit; index++) access.MarkMediaDirty(Key("m" + index));
        access.MarkMediaDirty(Key("m0")); // already tracked: still row by row
        Assert.Equal(WorkStateAccess.DirtyMediaRowLimit, Assert.Single(access.TakeDirtyChanges().Changes).MediaKeys!.Length);

        for (int index = 0; index <= WorkStateAccess.DirtyMediaRowLimit; index++) access.MarkMediaDirty(Key("m" + index));
        Assert.Null(Assert.Single(access.TakeDirtyChanges().Changes).MediaKeys);
    }

    [Fact]
    public void RowMarksCountOncePerResourceInTheDirtyBudget()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        access.DirtyResourceBudget = WorkStateAccess.DirtyResourceBudgetMinimum;
        Assert.True(access.TakeDirtyChanges().Full);
        for (int index = 0; index < WorkStateAccess.DirtyResourceBudgetMinimum; index++)
            access.MarkMediaDirty(new MediaWorkKey(Url + index, 1, "a", "original", "/media/a"));
        access.MarkMediaDirty(new MediaWorkKey(Url + 0, 1, "b", "original", "/media/b"));
        Assert.Equal((false, WorkStateAccess.DirtyResourceBudgetMinimum), access.DirtyCount);

        access.MarkMediaDirty(new MediaWorkKey(Url + "x", 1, "a", "original", "/media/a"));
        Assert.Equal((true, 0), access.DirtyCount);
        Assert.Equal(1, access.DirtyOverflows);
        Assert.True(access.TakeDirtyChanges().Full);
    }

    [Fact]
    public void OneWrittenRowIsReadAloneAndItsNeighboursKeepTheirInstances()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        WorkStateAccess access = WorkStateAccess.For(work);
        Seed(work, profile.Path, 5);
        ImmutableList<MediaWork> cached = work.LoadMedia(Url, 1).ToImmutableList();
        Assert.True(access.TakeDirtyChanges().Full);

        MediaWork changed = cached[2] with { Status = MediaWorkStatus.NeedsIntervention, Attempts = 1, Failure = "changed" };
        Assert.True(work.CommitMedia(changed));
        (bool full, WorkCacheChange[] entries) = access.TakeDirtyChanges();
        Assert.False(full);
        MediaWorkKey[] rows = Assert.Single(entries).MediaKeys!;
        Assert.Equal(MediaWorkKey.Of(changed), Assert.Single(rows));

        WorkStoreQueryCounts before = work.QueryCounts;
        var updated = Registry.TryRefreshMediaRows(access, cached, 1, rows, CompletionMediaCounts.From(cached));
        WorkStoreQueryCounts after = work.QueryCounts;

        Assert.True(updated.HasValue);
        var (refreshed, counts) = updated.Value;
        Assert.Equal(CompletionMediaCounts.From(refreshed), counts);
        Assert.Equal(before.MediaBatchReads, after.MediaBatchReads);
        Assert.Equal(1, after.MediaPointReads - before.MediaPointReads);
        Assert.Equal(1, after.MaterializedRows - before.MaterializedRows);
        Assert.Equal(changed, refreshed[2]);
        for (int index = 0; index < cached.Count; index++)
            if (index != 2) Assert.Same(cached[index], refreshed[index]);
        // Exactly the rows, in the order, that a reread of the whole thread publishes.
        Assert.Equal(work.LoadMedia(Url, 1).ToArray(), refreshed.ToArray());
    }

    [Fact]
    public void NewRemovedOrOtherGenerationRowsFallBackToTheResourceReread()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        WorkStateAccess access = WorkStateAccess.For(work);
        Seed(work, profile.Path, 2);
        ImmutableList<MediaWork> cached = work.LoadMedia(Url, 1).ToImmutableList();

        // The first admission of a medium: the cache does not hold the row yet.
        MediaWork added = Row(profile.Path, "new");
        Assert.True(work.CommitMedia(added));
        Assert.Null(Registry.TryRefreshMediaRows(access, cached, 1, [MediaWorkKey.Of(added)], default));
        // A row of another generation than the cached watch.
        Assert.Null(Registry.TryRefreshMediaRows(access, cached, 2, [MediaWorkKey.Of(cached[0])], default));
        // A cached row that the journal no longer holds.
        MediaWork ghost = Row(profile.Path, "ghost");
        Assert.Null(Registry.TryRefreshMediaRows(access, cached.Add(ghost), 1, [MediaWorkKey.Of(ghost)], default));
        // Several rows are exchanged together or not at all.
        Assert.Null(Registry.TryRefreshMediaRows(access, cached, 1, [MediaWorkKey.Of(cached[0]), MediaWorkKey.Of(added)], default));
    }

    [Fact]
    public void AStoreWithoutPointReadsKeepsTheBatchReread()
    {
        using TempDirectory profile = new();
        MemoryWorkStateStore inner = new();
        inner.CommitIntent(new WorkResource { Url = Url, OutputRoot = profile.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        for (int index = 0; index < 3; index++) Assert.True(inner.CommitMedia(Row(profile.Path, "m" + index)));
        BatchOnlyStore store = new(inner);
        WorkStateAccess access = WorkStateAccess.For(store);
        ImmutableList<MediaWork> cached = store.LoadMedia(Url, 1).ToImmutableList();

        // Reading single rows from such a store would load all rows of the thread once per changed row.
        Assert.False(access.SupportsPointReads);
        Assert.Null(Registry.TryRefreshMediaRows(access, cached, 1, [MediaWorkKey.Of(cached[0])], default));
        Assert.Equal(0, access.Counts.FallbackReads);
        Assert.True(WorkStateAccess.For(inner).SupportsPointReads);
    }

    private sealed class BatchOnlyStore(IWorkStateStore inner) : IWorkStateStore
    {
        public IReadOnlyList<WorkResource> LoadResources() => inner.LoadResources();
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation) => inner.LoadMedia(url, generation);
        public WorkResource CommitIntent(WorkResource resource) => inner.CommitIntent(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source, DateTimeOffset observedAt,
            string? finalSnapshotJson = null) => inner.CommitEnd(url, generation, source, observedAt, finalSnapshotJson);
        public WorkResource? CommitState(WorkResource resource) => inner.CommitState(resource);
        public bool CommitMedia(MediaWork media) => inner.CommitMedia(media);
    }

    private static MediaWorkKey Key(string id) => new(Url, 1, id, "original", "/media/" + id);

    private static void Seed(WorkStateStore work, string root, int media)
    {
        work.CommitIntent(new WorkResource { Url = Url, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        for (int index = 0; index < media; index++) Assert.True(work.CommitMedia(Row(root, "m" + index)));
    }

    private static MediaWork Row(string root, string id) => new()
    {
        ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = Path.Combine(root, "media", id + ".png"),
        DownloadUrl = $"https://stub.test/{id}.png", Status = MediaWorkStatus.Waiting
    };
}
