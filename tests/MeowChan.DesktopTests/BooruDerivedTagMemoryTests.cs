using System.Runtime.CompilerServices;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruDerivedTagMemoryTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MediaSourceTagIndexCompactsTagsAndDoesNotPinCollectedCatalogSnapshots()
    {
        MediaSourceTagIndexCache cache = new();
        WeakReference<BooruCatalogSnapshot> snapshotRef = BuildAndIndex(cache, out MediaSourceTagIndex index);

        // Distinct lowercase tag names are deduplicated into one shared table across posts.
        Assert.Equal(3, index.PostCount);
        Assert.Equal(3, index.UniqueTagCount);
        IReadOnlyList<string> tags1 = index.TagsOf(MediaTagCountsTests.Entry(1, "10"));
        IReadOnlyList<string> tags2 = index.TagsOf(MediaTagCountsTests.Entry(2, "11"));
        Assert.Equal(["cat_ears", "solo"], tags1);
        Assert.Equal(["cat_ears", "blue_sky"], tags2);
        Assert.Same(tags1[0], tags2[0]);

        MediaLibraryEntry e1 = MediaTagCountsTests.Entry(1, "10");
        MediaLibraryEntry e2 = MediaTagCountsTests.Entry(2, "11");
        MediaLibraryEntry e3 = MediaTagCountsTests.Entry(3, "12");
        MediaPageTermFilter filter = MediaPageTermFilter.From(
            [MediaFilterTerm.SourceTag("cat_ears"), MediaFilterTerm.SourceTag("solo", exclude: true)])!;
        Assert.Equal([e2], filter.Apply([e1, e2, e3], null, index));

        // MediaSourceTagIndexCache and MediaSourceTagIndex must not retain the source snapshot strongly.
        CollectUntilDead(snapshotRef);
        Assert.False(snapshotRef.TryGetTarget(out _));
        Assert.Null(index.Catalog);
        GC.KeepAlive(cache);
        GC.KeepAlive(index);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<BooruCatalogSnapshot> BuildAndIndex(MediaSourceTagIndexCache targetCache, out MediaSourceTagIndex built)
        {
            BooruCatalogSnapshot snapshot = new(BooruCatalogSnapshot.CurrentSchemaVersion,
            [
                Post("10", "Cat_Ears", "SOLO", "cat_ears"),
                Post("11", "cat_ears", "Blue_Sky"),
                Post("12")
            ], []);
            built = targetCache.For(snapshot);
            Assert.Same(built, targetCache.For(snapshot));
            return new WeakReference<BooruCatalogSnapshot>(snapshot);
        }
    }

    [Fact]
    public void LocalTagSuggestionsDoNotPinCollectedCatalogSnapshotsAndSupportClear()
    {
        BooruLocalTagSuggestions suggestions = new();
        BooruLocalTagSuggestions.Scope scope = new("danbooru", BooruPostKey.DefaultInstance, null, null);
        WeakReference<BooruCatalogSnapshot> snapshotRef = RunLookup(suggestions, scope);

        Assert.True(suggestions.HasCachedIndexes);
        CollectUntilDead(snapshotRef);
        Assert.False(snapshotRef.TryGetTarget(out _));

        suggestions.Clear();
        Assert.False(suggestions.HasCachedIndexes);
        GC.KeepAlive(suggestions);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<BooruCatalogSnapshot> RunLookup(
            BooruLocalTagSuggestions target, BooruLocalTagSuggestions.Scope queryScope)
        {
            BooruCatalogSnapshot snapshot = new(BooruCatalogSnapshot.CurrentSchemaVersion,
                [Post("20", "cat_ears", "cat_tail")], []);
            BooruLocalTagSuggestions.Suggestion[] matches = target.FindAsync(() => snapshot, queryScope, "ca", 10).GetAwaiter().GetResult();
            Assert.Equal(["cat_ears", "cat_tail"], matches.Select(item => item.Name));
            Assert.True(target.IsCurrent(snapshot));
            return new WeakReference<BooruCatalogSnapshot>(snapshot);
        }
    }

    [Fact]
    public void SourceTagSuggestionsDoNotPinSnapshotAndStillRevokeOnContentBoundaryChanges() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertPost(new BooruPostClaim(
            "danbooru", "30",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g",
            Tags: [new BooruPostClaimTag("cat_ears", BooruPostClaimTagCategory.General)]), Observed);
        store.UpsertPost(Post("31", "blue_sky").Post, Observed);

        BooruWorkspaceContent workspaceContent = BooruWorkspaceContent.ForProfile(lease);
        BooruContentSettings initialSettings = new(BooruPostClaimRating.General, "", []);
        BooruContentFilter initialFilter = new(10, initialSettings);
        workspaceContent.Publish(new BooruContentProfileSnapshot(BooruContentProfileState.Ready, initialSettings, initialFilter));

        SourceTagSuggestions suggestions = new();
        WeakReference<BooruCatalogSnapshot> snapshotRef = await LoadOnceAsync(suggestions, store, initialFilter);

        Assert.NotNull(suggestions.Current);
        Assert.Single(suggestions.Current!.Match("cat"));

        // Releasing the snapshot reference allows GC to collect it even while SourceTagSuggestions remains active.
        CollectUntilDead(snapshotRef);
        Assert.False(snapshotRef.TryGetTarget(out _));

        // Advancing content rules immediately revokes Current until reloaded (content boundary intact).
        BooruContentSettings stricter = new(BooruPostClaimRating.General, "cat_ears", []);
        BooruContentFilter stricterFilter = new(11, stricter);
        Task previousLoad = suggestions.LoadTask;
        suggestions.Read = () => store.Read() with { PresentationFilter = stricterFilter };
        workspaceContent.Publish(new BooruContentProfileSnapshot(BooruContentProfileState.Ready, stricter, stricterFilter));
        Assert.Null(suggestions.Current);

        await BooruTestSupport.WaitAsync(() => suggestions.LoadTask != previousLoad, "the suggestion reload under the stricter filter");
        await suggestions.LoadTask;
        TagSuggestionIndex rebuilt = Assert.IsType<TagSuggestionIndex>(suggestions.Current);
        Assert.Empty(rebuilt.Match("cat"));
        Assert.Single(rebuilt.Match("blue"));
        suggestions.End();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static async Task<WeakReference<BooruCatalogSnapshot>> LoadOnceAsync(
            SourceTagSuggestions target, BooruCatalogStore sourceStore, BooruContentFilter filter)
        {
            BooruCatalogSnapshot? snapshot = sourceStore.Read() with { PresentationFilter = filter };
            WeakReference<BooruCatalogSnapshot> weak = new(snapshot);
            target.Read = () => weak.TryGetTarget(out BooruCatalogSnapshot? current) ? current : null;
            target.Load();
            await target.LoadTask;
            GC.KeepAlive(snapshot);
            snapshot = null; // The completed async state machine may still be reachable during the probe.
            // Clear the reader closure so only SourceTagSuggestions could possibly retain snapshot.
            target.Read = null;
            return weak;
        }
    });

    private static BooruPostRecord Post(string id, params string[] tags) => new(
        BooruMediaIdentity.Source,
        id,
        new BooruPostClaim(
            BooruMediaIdentity.Source,
            id,
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General,
            RawRating: "g",
            Tags: tags.Select(name => new BooruPostClaimTag(name, BooruPostClaimTagCategory.General)).ToArray()),
        Observed,
        Observed);

    private static void CollectUntilDead<T>(WeakReference<T> reference) where T : class
    {
        for (int i = 0; i < 5; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (!HasTarget(reference)) return;
        }
    }

    // Keep the temporary strong reference created by TryGetTarget out of the collection frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasTarget<T>(WeakReference<T> reference) where T : class => reference.TryGetTarget(out _);
}
