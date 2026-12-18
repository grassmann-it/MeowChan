using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Ratings;
using MeowChan.Tags;

namespace MeowChan.Tests;

// P-058: the media filter stops an obsolete scan inside its loop, and a tag delta is judged for the touched occurrences only.
[Collection("PerformanceDiagnostics")]
public partial class ArchiveProjectionDeltaTests
{
    private static readonly DateTimeOffset MediaFilterDay = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid MediaFilterCat = Guid.Parse("00000000-0000-0000-0000-0000000005a1");
    private static readonly Guid MediaFilterDog = Guid.Parse("00000000-0000-0000-0000-0000000005a2");
    private static readonly IReadOnlyList<FavoriteEntry> MediaFilterFavorites = [];
    private static readonly IReadOnlyList<MediaRatingEntry> MediaFilterRatings = [];

    [Fact]
    public void MediaFilterScanStopsInsideTheLoopOnceItsRevisionIsReplaced()
    {
        MediaLibraryEntry[] entries = MediaFilterEntries(100_000);
        MediaLibraryFilter images = new(kind: MediaLibraryKindFilter.Image);
        using CancellationTokenSource replaced = new();
        int yielded = 0;
        IEnumerable<MediaLibraryEntry> Scan()
        {
            foreach (MediaLibraryEntry entry in entries)
            {
                // A newer filter revision arrives while the scan is at entry 5,000.
                if (++yielded == 5_000) replaced.Cancel();
                yield return entry;
            }
        }

        Assert.ThrowsAny<OperationCanceledException>(() => MediaLibraryFilterEngine.Evaluate(Scan(), images, MediaLibraryUserData.Unavailable,
            cancellationToken: replaced.Token));
        Assert.InRange(yielded, 5_000, 5_000 + MediaLibraryFilterEngine.CancellationCheckMask + 1);

        // A token that is already cancelled reads nothing; an untouched token gives exactly the answer without one.
        yielded = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => MediaLibraryFilterEngine.Apply(Scan(), images, MediaLibraryUserData.Unavailable,
            cancellationToken: replaced.Token));
        Assert.Equal(0, yielded);
        using CancellationTokenSource live = new();
        Assert.Equal(MediaLibraryFilterEngine.Apply(entries, images, MediaLibraryUserData.Unavailable),
            MediaLibraryFilterEngine.Apply(entries, images, MediaLibraryUserData.Unavailable, cancellationToken: live.Token));
    }

    [Fact]
    public void MediaFilterTagDeltaNamesOnlyTheChangedTargetsAndRefusesEverythingElse()
    {
        MediaLibraryEntry[] entries = MediaFilterEntries(20);
        MediaLibraryUserData before = MediaFilterData(1, [MediaFilterTag(MediaFilterCat, entries[3])]);
        MediaLibraryUserData after = MediaFilterData(2, [MediaFilterTag(MediaFilterCat, entries[3]), MediaFilterTag(MediaFilterDog, entries[7])]);

        MediaLibraryTagDelta delta = Assert.IsType<MediaLibraryTagDelta>(MediaLibraryTagDelta.Between(before, after));
        Assert.Equal(new[] { MediaLibraryFilterEngine.TagTarget(entries[7])! }, delta.MediaTargets);
        Assert.Empty(delta.Threads);
        Assert.Equal(new[] { entries[7] }, entries.Where(delta.Touches));
        Assert.Contains(entries[7].Thread, delta.AffectedThreads);

        // A thread tag touches every occurrence of the thread.
        MediaLibraryUserData threadTagged = MediaFilterData(3, [MediaFilterTag(MediaFilterCat, entries[3])],
            [new PrivateThreadTagAssignment(new TagId(MediaFilterDog), entries[0].Thread)]);
        MediaLibraryTagDelta thread = Assert.IsType<MediaLibraryTagDelta>(MediaLibraryTagDelta.Between(before, threadTagged));
        Assert.Equal(entries.Where(entry => entry.Thread == entries[0].Thread), entries.Where(thread.Touches));

        // Another vocabulary, another favourite source or unavailable tags are no pure tag delta.
        MediaLibraryUserData renamed = new(new PrivateTagStoreSnapshot(4, "fp", [MediaFilterDefinition(MediaFilterCat, "kitten"),
            MediaFilterDefinition(MediaFilterDog, "dog")], [], [MediaFilterTag(MediaFilterCat, entries[3])]), MediaFilterFavorites, MediaFilterRatings);
        Assert.Null(MediaLibraryTagDelta.Between(before, renamed));
        FavoriteEntry favorite = new(new FavoriteAssetKey(entries[0].Thread, "fixture", "original", new string('a', 64)), 3, null);
        MediaLibraryUserData otherFavorites = new(after.TagSnapshot, [favorite], MediaFilterRatings);
        Assert.Null(MediaLibraryTagDelta.Between(before, otherFavorites));
        Assert.Null(MediaLibraryTagDelta.Between(before, MediaLibraryUserData.Unavailable));
    }

    [Fact]
    public void MediaFilterPatchJudgesTouchedEntriesLikeTheFullEvaluation()
    {
        MediaLibraryEntry[] entries = MediaFilterEntries(50);
        MediaLibraryUserData before = MediaFilterData(1, []);
        MediaLibraryUserData after = MediaFilterData(2, [MediaFilterTag(MediaFilterCat, entries[4]), MediaFilterTag(MediaFilterCat, entries[9])]);
        MediaLibraryTagDelta delta = MediaLibraryTagDelta.Between(before, after)!;
        MediaLibraryEntry[] touched = entries.Where(delta.Touches).ToArray();
        Assert.Equal(new[] { entries[4], entries[9] }, touched);

        // "Without media tags": the two tagged files leave, nothing joins; the same as filtering everything again.
        MediaLibraryFilter untagged = new(withoutMediaTags: true);
        Assert.True(MediaLibraryFilterEngine.DependsOnTags(untagged));
        MediaLibraryFilterPatch left = Assert.IsType<MediaLibraryFilterPatch>(MediaLibraryFilterEngine.Patch(untagged, before, after, touched));
        Assert.Equal(2, left.Judged);
        Assert.Empty(left.Joined);
        IReadOnlyList<MediaLibraryEntry> full = MediaLibraryFilterEngine.Apply(entries, untagged, after);
        Assert.Equal(MediaLibraryFilterEngine.Apply(entries, untagged, before).Where(entry => !left.Left.Contains(entry)), full);

        // A tag filter: they join.
        MediaLibraryFilter cat = new(tags: new ArchiveTagFilter([MediaFilterCat], []));
        MediaLibraryFilterPatch joined = Assert.IsType<MediaLibraryFilterPatch>(MediaLibraryFilterEngine.Patch(cat, before, after, touched));
        Assert.Equal(touched, joined.Joined.OrderBy(entry => Array.IndexOf(entries, entry)));
        Assert.Empty(joined.Left);

        // A type filter does not read tags; a text is refused (its tally would change).
        Assert.False(MediaLibraryFilterEngine.DependsOnTags(new MediaLibraryFilter(kind: MediaLibraryKindFilter.Image)));
        Assert.Null(MediaLibraryFilterEngine.Patch(new MediaLibraryFilter(nameContains: "file"), before, after, touched));
    }

    [Fact]
    public void MediaFilterPatchResolvesEachRevisionOnceAndUsesItsOwnMergedTag()
    {
        MediaLibraryEntry[] entries = MediaFilterEntries(2);
        Guid former = Guid.NewGuid();
        PrivateTagDefinition cat = MediaFilterDefinition(MediaFilterCat, "cat"), dog = MediaFilterDefinition(MediaFilterDog, "dog");
        PrivateTagName oldName = MediaFilterDefinition(former, "old tag").Name;
        MediaLibraryUserData Data(long revision, TagId target) => new(new PrivateTagStoreSnapshot(revision, "fp", [cat, dog], [],
            [MediaFilterTag(MediaFilterCat, entries[0]), MediaFilterTag(MediaFilterDog, entries[1])],
            formatVersion: 3, aliases: [new(oldName, target, new(former))]), MediaFilterFavorites, MediaFilterRatings);
        MediaLibraryFilter filter = new(tags: new ArchiveTagFilter([former], null));
        MediaLibraryUserData before = Data(11, cat.Id), after = Data(12, dog.Id);

        using (var run = PerformanceDiagnostics.BeginRun("media-filter-patch-resolve", "", "", countEveryEvent: true))
        {
            var patch = Assert.IsType<MediaLibraryFilterPatch>(MediaLibraryFilterEngine.Patch(filter, before, after, entries));
            Assert.Same(entries[0], Assert.Single(patch.Left));
            Assert.Same(entries[1], Assert.Single(patch.Joined));
            Assert.Equal([11L, 12L], run.Snapshot().Events.Where(item => item.Phase == "archive.tags.resolve").Select(item => item.Revision));
        }
        Assert.Null(MediaLibraryFilterEngine.Patch(filter, before, MediaFilterData(13, []), entries));
        Assert.Null(MediaLibraryFilterEngine.Patch(filter, MediaLibraryUserData.Unavailable, after, entries));
    }

    private static MediaLibraryEntry[] MediaFilterEntries(int count) => Enumerable.Range(0, count).Select(index =>
    {
        string hash = index.ToString("x64");
        string thread = "t" + (index / 10);
        return new MediaLibraryEntry(new ResourceId("s" + (index % 10), "b", thread), "T" + thread, 1, MediaFilterDay, MediaFilterDay,
            index.ToString(), index, null, 0, "att-v1:" + hash, "/dir/" + thread, "asset-" + index, hash, 1,
            "m" + index, "original", "file" + index + ".png", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
    }).ToArray();

    private static PrivateTagDefinition MediaFilterDefinition(Guid id, string name)
    {
        Assert.True(PrivateTagName.TryCreate(name, out PrivateTagName? tagName, out _));
        return new PrivateTagDefinition(new TagId(id), tagName!);
    }

    private static PrivateMediaTagAssignment MediaFilterTag(Guid id, MediaLibraryEntry entry) =>
        new(new TagId(id), MediaLibraryFilterEngine.TagTarget(entry)!);

    private static MediaLibraryUserData MediaFilterData(long revision, IEnumerable<PrivateMediaTagAssignment> media,
        IEnumerable<PrivateThreadTagAssignment>? threads = null) =>
        new(new PrivateTagStoreSnapshot(revision, "fp", [MediaFilterDefinition(MediaFilterCat, "cat"), MediaFilterDefinition(MediaFilterDog, "dog")],
            threads ?? [], media), MediaFilterFavorites, MediaFilterRatings);
}
