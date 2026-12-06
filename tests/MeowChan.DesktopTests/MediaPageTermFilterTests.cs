using System.Collections;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

// MP1/MP4: the page-side terms of the media filter: membership in the tagging queue ("queue:yes/no") and the provider's source tags
// ("booru:name"). Their place in the term model (exclusion, chips' order, the core filter skips them), the query syntax and the filter
// the page applies after the core filter, with its refusals. Pure: no controls.
[Collection("Localization")]
public sealed class MediaPageTermFilterTests : IDisposable
{
    public MediaPageTermFilterTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static MediaLibraryEntry Entry(int index, string? booruPost = null) => MediaTagCountsTests.Entry(index, booruPost);

    [Fact]
    public void QueueAndSourceTagTermsExcludeAndTheCoreFilterLeavesThemToThePage()
    {
        MediaFilterTerm queued = MediaFilterTerm.InQueue(), notQueued = MediaFilterTerm.InQueue(inQueue: false);
        Assert.Equal((MediaFilterField.Queue, false), (queued.Field, queued.Exclude));
        Assert.Equal(notQueued, queued.Toggled());
        Assert.Equal("blue_eyes", MediaFilterTerm.SourceTag("  Blue_Eyes ").Value);
        Assert.Throws<ArgumentException>(() => MediaFilterTerm.SourceTag("two words"));
        Assert.Throws<ArgumentException>(() => MediaFilterTerm.SourceTag(""));
        Assert.True(MediaFilterTerms.ToFilter([queued, MediaFilterTerm.SourceTag("solo", exclude: true)]).IsEmpty);
        Assert.Throws<ArgumentException>(() => MediaFilterTerms.ToFilter([new MediaFilterTerm(MediaFilterField.SourceTag, "a b")]));
        Assert.True(MediaFilterTerms.IsPageTerm(queued) && MediaFilterTerms.IsPageTerm(MediaFilterTerm.SourceTag("solo")));
        Assert.False(MediaFilterTerms.IsPageTerm(MediaFilterTerm.Flag(MediaFilterField.Favorite)));
        // One queue term at a time: the other polarity replaces it; source tags add up like own tags.
        IReadOnlyList<MediaFilterTerm> set = MediaFilterTermSet.With([queued], notQueued);
        Assert.Equal([notQueued], set);
        set = MediaFilterTermSet.With(MediaFilterTermSet.With(set, MediaFilterTerm.SourceTag("solo")), MediaFilterTerm.SourceTag("comic", exclude: true));
        Assert.Equal(3, set.Count);
        // Chips: source tags right after the own tags, the queue with the favourites.
        Assert.Equal([MediaFilterField.Tag, MediaFilterField.SourceTag, MediaFilterField.SourceTag, MediaFilterField.Favorite, MediaFilterField.Queue],
            MediaFilterTermSet.Ordered([notQueued, MediaFilterTerm.Flag(MediaFilterField.Favorite), MediaFilterTerm.SourceTag("solo"), MediaFilterTerm.Tag(Guid.NewGuid()),
                MediaFilterTerm.SourceTag("comic", exclude: true)]).Select(term => term.Field));
    }

    [Fact]
    public void TheQueryReadsAndWritesTheQueueAndSourceTags()
    {
        MediaFilterQueryResult parsed = MediaFilterQuery.Parse("queue booru:Cat_Ears -booru:comic fox");
        Assert.Equal([MediaFilterTerm.InQueue(), MediaFilterTerm.SourceTag("cat_ears"), MediaFilterTerm.SourceTag("comic", exclude: true)], parsed.Terms);
        Assert.Equal("fox", parsed.FreeText);
        Assert.Equal([MediaFilterTerm.InQueue(false)], MediaFilterQuery.Parse("-queue").Terms);
        Assert.Equal([MediaFilterTerm.InQueue(false)], MediaFilterQuery.Parse("queue:no").Terms);
        Assert.Equal([MediaFilterTerm.InQueue(true)], MediaFilterQuery.Parse("-queue:no").Terms);
        Assert.Equal([MediaFilterTerm.InQueue(true)], MediaFilterQuery.Parse("QUEUE:yes").Terms);
        Assert.Equal(MediaFilterQueryProblem.UnknownValue, MediaFilterQuery.Parse("queue:maybe").Problems.Single().Problem);
        Assert.Equal(MediaFilterQueryProblem.NeedsValue, MediaFilterQuery.Parse("booru:").Problems.Single().Problem);
        MediaFilterTerm[] terms = [MediaFilterTerm.SourceTag("cat_ears"), MediaFilterTerm.SourceTag("comic", exclude: true), MediaFilterTerm.InQueue(false)];
        string text = MediaFilterQuery.Serialize(terms);
        Assert.Equal("booru:cat_ears -booru:comic queue:no", text);
        Assert.Equal(terms, MediaFilterQuery.Parse(text).Terms);
    }

    [Fact]
    public void ArtistQueryDistinguishesCategoryAndVisibilityAndRoundTrips()
    {
        const string artist = "same_name";
        string source = BooruMediaIdentity.Source;
        BooruPostRecord Post(string id, BooruPostClaimTagCategory category, BooruPostClaimRating rating) => new(source, id,
            new BooruPostClaim(source, id, BooruPostClaimPresence.Tags | BooruPostClaimPresence.Rating, Rating: rating,
                Tags: [new BooruPostClaimTag(artist, category)]), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        var filter = new BooruContentFilter(1, new(BooruPostClaimRating.General, string.Empty, []));
        BooruCatalogSnapshot catalog = new(BooruCatalogSnapshot.ScopedIdentitySchemaVersion,
            [Post("10", BooruPostClaimTagCategory.Artist, BooruPostClaimRating.General),
             Post("11", BooruPostClaimTagCategory.General, BooruPostClaimRating.General),
             Post("12", BooruPostClaimTagCategory.Artist, BooruPostClaimRating.Explicit)], [])
        {
            PresentationFilter = filter
        };
        MediaLibraryEntry a = Entry(1, "10"), b = Entry(2, "11"), hidden = Entry(3, "12");
        MediaFilterTerm onlyArtist = Assert.Single(MediaFilterQuery.Parse("booru-artist:Same_Name").Terms);
        Assert.Equal("booru-artist:same_name", MediaFilterQuery.Serialize([onlyArtist]));
        var index = new MediaSourceTagIndexCache(artistsOnly: true).For(catalog);
        Assert.Equal([a], MediaPageTermFilter.From([onlyArtist])!.Apply([a, b, hidden], null, MediaSourceTagIndex.From(catalog)));
        Assert.Equal([a, b], MediaPageTermFilter.From([MediaFilterTerm.SourceTag(artist)])!
            .Apply([a, b, hidden], null, MediaSourceTagIndex.From(catalog)));

        var rows = ArtistOverviewSession.Build([a, b, hidden], MediaLibraryUserData.Unavailable,
            new MediaContentBoundary(filter, () => catalog), index, default);
        ArtistOverviewRow row = Assert.Single(rows);
        Assert.Equal((artist, 1, onlyArtist), (row.Name, row.MediaCount, row.Filter));
    }

    [Fact]
    public void AStoredKindQueryFindsLaterAssignmentsWithEitherArtistTag()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore tags = new(temp.Path, lease);
        SavedFilterStore saved = new(temp.Path, lease);
        saved.Save("Artists", "kind:artist");
        TagId alice = tags.DefineWithKind("Alice", PrivateTagKind.Artist).Tag;
        TagId bob = tags.DefineWithKind("Bob", PrivateTagKind.Artist).Tag;
        MediaLibraryEntry a = Entry(1), b = Entry(2), general = Entry(3);
        string query = Assert.Single(saved.Load().Filters).QueryText;
        var terms = MediaFilterQuery.Parse(query).Terms;
        Assert.Equal(query, MediaFilterQuery.Serialize(terms));
        var pageFilter = MediaPageTermFilter.From(terms)!;
        Assert.Empty(pageFilter.Apply([a, b, general], null, null, userData: new(tags.ReadSnapshot(), null, null)));

        tags.SetThread(alice, a.Thread, true);
        tags.SetThread(bob, b.Thread, true);
        Assert.Equal([a, b], pageFilter.Apply([a, b, general], null, null,
            userData: new(tags.ReadSnapshot(), null, null)));
        Assert.Equal("kind:artist", Assert.Single(saved.Load().Filters).QueryText);
    }

    [Fact]
    public void TheQueueTermKeepsQueuedOrUnqueuedMediaByTheKeyTheQueueWrites()
    {
        MediaLibraryEntry a = Entry(1), b = Entry(2), c = Entry(3);
        TagQueueItem item = TagQueueItem.From(a, DateTimeOffset.UnixEpoch)!;
        Assert.Equal(item.Key, TagQueueKeys.Of(a));
        IReadOnlySet<TagQueueKey> queue = new HashSet<TagQueueKey> { item.Key };
        Assert.Equal([a], MediaPageTermFilter.From([MediaFilterTerm.InQueue()])!.Apply([a, b, c], queue, null));
        Assert.Equal([b, c], MediaPageTermFilter.From([MediaFilterTerm.InQueue(false)])!.Apply([a, b, c], queue, null));
        // An unreadable queue refuses the filter instead of guessing.
        MediaPageTermException refused = Assert.Throws<MediaPageTermException>(() => MediaPageTermFilter.From([MediaFilterTerm.InQueue()])!.Apply([a], null, null));
        Assert.Equal("media.filter.error.queue", refused.TextKey);
        Assert.Null(MediaPageTermFilter.From([MediaFilterTerm.Flag(MediaFilterField.Favorite)]));
    }

    [Fact]
    public void SourceTagsNarrowLikeABooruSearchAndAnUnreadableCatalogRefuses()
    {
        MediaLibraryEntry chan = Entry(1), cat = Entry(2, "10"), catSolo = Entry(3, "11"), dog = Entry(4, "12");
        MediaSourceTagIndex tags = MediaSourceTagIndex.Of(new Dictionary<string, string[]>
        {
            ["10"] = ["cat_ears"], ["11"] = ["Cat_Ears", "solo"], ["12"] = ["dog"]
        });
        MediaLibraryEntry[] all = [chan, cat, catSolo, dog];
        Assert.Equal([cat, catSolo], MediaPageTermFilter.From([MediaFilterTerm.SourceTag("cat_ears")])!.Apply(all, null, tags));
        Assert.Equal([catSolo], MediaPageTermFilter.From([MediaFilterTerm.SourceTag("cat_ears"), MediaFilterTerm.SourceTag("solo")])!.Apply(all, null, tags));
        // Excluding keeps media without source tags (the chan files) and drops every medium that carries the tag.
        Assert.Equal([chan, cat, dog], MediaPageTermFilter.From([MediaFilterTerm.SourceTag("solo", exclude: true)])!.Apply(all, null, tags));
        Assert.Equal("media.filter.error.sourceTags", Assert.Throws<MediaPageTermException>(() =>
            MediaPageTermFilter.From([MediaFilterTerm.SourceTag("solo")])!.Apply(all, null, null)).TextKey);
    }

    // TA-01: the same name once as Artist, once as General: the category term hits only the first, booru: still both.
    [Fact]
    public void ASourceCategoryTermHitsOnlyThePostWhereTheProviderReportedThatCategoryAndBooruStillHitsBoth()
    {
        MediaLibraryEntry chan = Entry(1), asArtist = Entry(2, "10"), asGeneral = Entry(3, "11"), both = Entry(4, "12"), hidden = Entry(5, "99"), unknown = Entry(6, "13");
        MediaSourceTagIndex tags = MediaSourceTagIndex.Of(new Dictionary<string, (string Name, BooruPostClaimTagCategory Category)[]>
        {
            ["10"] = [("Mika", BooruPostClaimTagCategory.Artist)],
            ["11"] = [("mika", BooruPostClaimTagCategory.General)],
            ["12"] = [("mika", BooruPostClaimTagCategory.General), ("mika", BooruPostClaimTagCategory.Artist)],
            ["13"] = [("mika", BooruPostClaimTagCategory.Unknown)]
            // "99" is a hidden post: the catalog's content rule kept it out of the index.
        });
        MediaLibraryEntry[] all = [chan, asArtist, asGeneral, both, hidden, unknown];
        MediaFilterTerm artist = MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.Artist, "Mika");
        Assert.Equal([asArtist, both], MediaPageTermFilter.From([artist])!.Apply(all, null, tags));
        Assert.Equal([asArtist, asGeneral, both, unknown], MediaPageTermFilter.From([MediaFilterTerm.SourceTag("mika")])!.Apply(all, null, tags));
        // Excluded: every provider post without it as an artist, the chan file too; the hidden post is neither a hit nor a miss.
        Assert.Equal([chan, asGeneral, unknown],
            MediaPageTermFilter.From([MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.Artist, "mika", exclude: true)])!.Apply(all, null, tags));
        Assert.Equal([asGeneral, both], MediaPageTermFilter.From([MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.General, "mika")])!.Apply(all, null, tags));
        Assert.Equal([both], MediaPageTermFilter.From([artist, MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.General, "mika")])!.Apply(all, null, tags));
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.Unknown, "mika"));
        Assert.True(MediaPageTermFilter.From([artist])!.NeedsSourceTags);
        Assert.Equal("media.filter.error.sourceTags", Assert.Throws<MediaPageTermException>(() => MediaPageTermFilter.From([artist])!.Apply(all, null, null)).TextKey);
    }

    [Fact]
    public void TheCategoryQueryTokenParsesCopiesAndPastesBackAndLeavesBooruAlone()
    {
        MediaFilterTerm artist = MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.Artist, "mika"), notMeta = MediaFilterTerm.SourceCategory(BooruPostClaimTagCategory.Meta, "tagme", exclude: true);
        MediaFilterQueryResult parsed = MediaFilterQuery.Parse("booru-artist:Mika -booru-meta:tagme booru:mika");
        Assert.Equal([artist, notMeta, MediaFilterTerm.SourceTag("mika")], parsed.Terms);
        Assert.Empty(parsed.Problems);
        string copied = MediaFilterQuery.Serialize(parsed.Terms);
        Assert.Equal("booru-artist:mika -booru-meta:tagme booru:mika", copied);
        Assert.Equal(parsed.Terms, MediaFilterQuery.Parse(copied).Terms);
        Assert.True(MediaFilterTerms.IsPageTerm(artist) && MediaFilterTerm.CanExclude(MediaFilterField.SourceCategory));
        Assert.True(MediaFilterTerms.ToFilter([artist, notMeta]).IsEmpty);
        // Unknown category and missing name are problems, never silently text.
        Assert.Single(MediaFilterQuery.Parse("booru-unknown:x").Problems);
        Assert.Single(MediaFilterQuery.Parse("booru-artist:").Problems);
        // A saved collection keeps the category (its scope) and reads it back.
        MediaCollectionDefinition saved = MediaCollectionDefinition.Capture([artist, MediaFilterTerm.SourceTag("mika")], ArchiveTagMatch.All);
        Assert.Equal([artist, MediaFilterTerm.SourceTag("mika")], saved.FilterTerms());
    }

    [Fact]
    public async Task TheSourceTagIndexReadsTheProvidersTagsOfOneSnapshotOnce()
    {
        static BooruPostRecord Post(string source, string id, params string[] names) => new(source, id,
            new BooruPostClaim(source, id, BooruPostClaimPresence.Tags, Tags: names.Select(name => new BooruPostClaimTag(name, BooruPostClaimTagCategory.General)).ToArray()),
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        using ManualResetEventSlim secondRead = new();
        CountingPosts posts = new(
            [Post(BooruMediaIdentity.Source, "10", "Cat_Ears", "solo", "cat_ears", "with space"), Post("other", "10", "dog")], secondRead);
        BooruCatalogSnapshot catalog = new(BooruCatalogSnapshot.ScopedIdentitySchemaVersion, posts, []);
        MediaSourceTagIndexCache cache = new();
        using Barrier start = new(2);
        Task<MediaSourceTagIndex> RequestIndex() => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            return cache.For(catalog);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        MediaSourceTagIndex[] indexes = await Task.WhenAll(RequestIndex(), RequestIndex());
        MediaSourceTagIndex index = indexes[0];
        Assert.Same(index, indexes[1]);
        Assert.Same(index, cache.For(catalog));
        Assert.Equal(1, posts.Reads);
        cache.Clear();
        Assert.NotSame(index, cache.For(catalog));
        Assert.Equal(2, posts.Reads);
        Assert.Same(MediaSourceTagIndex.Empty, cache.For(null));
        Assert.Equal(["cat_ears", "solo"], index.TagsOf(Entry(1, "10")));
        MediaLibraryEntry otherProvider = Entry(2, "10") with { Thread = BooruMediaIdentity.Thread(BooruPostKey.FromLegacy("other", "10")) };
        Assert.Equal(["dog"], index.TagsOf(otherProvider));
        Assert.Empty(index.TagsOf(Entry(3)));
        Assert.Equal(2, index.PostCount);
    }

    [Fact]
    public async Task ConcurrentSourceTagRequestsShareOneIndex()
    {
        string source = BooruMediaIdentity.Source;
        BooruPostClaimTag[] tags = Enumerable.Range(0, 16_384)
            .Select(i => new BooruPostClaimTag($"tag_{i}", BooruPostClaimTagCategory.General)).ToArray();
        BooruPostRecord post = new(source, "10", new BooruPostClaim(source, "10", BooruPostClaimPresence.Tags, Tags: tags),
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        BooruCatalogSnapshot catalog = new(BooruCatalogSnapshot.CurrentSchemaVersion, [post], []);
        MediaSourceTagIndexCache cache = new();
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<MediaSourceTagIndex>[] requests = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return cache.For(catalog);
        })).ToArray();

        start.SetResult();
        MediaSourceTagIndex[] indexes = await Task.WhenAll(requests);
        Assert.All(indexes, index => Assert.Same(indexes[0], index));
    }

    [Fact]
    public void SourceTagFiltersUseOnlyTheDefaultDanbooruInstanceInEitherOrder()
    {
        static BooruPostRecord Post(string? instance, string name) => new(BooruMediaIdentity.Source, "42",
            new BooruPostClaim(BooruMediaIdentity.Source, "42", BooruPostClaimPresence.Tags,
                Tags: [new(name, BooruPostClaimTagCategory.General)], InstanceId: instance),
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, InstanceId: instance);

        BooruPostRecord legacy = Post(null, "default_tag");
        BooruPostRecord other = Post("test-instance", "foreign_tag");
        MediaLibraryEntry medium = Entry(1, "42");
        MediaPageTermFilter legacyFilter = MediaPageTermFilter.From([MediaFilterTerm.SourceTag("default_tag")])!;
        MediaPageTermFilter otherFilter = MediaPageTermFilter.From([MediaFilterTerm.SourceTag("foreign_tag")])!;
        foreach (BooruPostRecord[] posts in new[] { new[] { legacy, other }, new[] { other, legacy } })
        {
            BooruCatalogSnapshot catalog = new(BooruCatalogSnapshot.ScopedIdentitySchemaVersion, posts, []);
            MediaSourceTagIndex index = MediaSourceTagIndex.From(catalog);
            Assert.Equal([medium], legacyFilter.Apply([medium], null, index));
            Assert.Empty(otherFilter.Apply([medium], null, index));
        }
    }

    private sealed class CountingPosts(BooruPostRecord[] posts, ManualResetEventSlim secondRead) : IReadOnlyList<BooruPostRecord>
    {
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);
        public int Count => posts.Length;
        public BooruPostRecord this[int index] => posts[index];

        public IEnumerator<BooruPostRecord> GetEnumerator()
        {
            // Give the other caller time to enter a duplicate build if the first build is unguarded.
            if (Interlocked.Increment(ref _reads) == 1)
                secondRead.Wait(TimeSpan.FromSeconds(1));
            else
                secondRead.Set();
            return ((IEnumerable<BooruPostRecord>)posts).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void EveryLanguageHasTheChipsTheRefusalsAndQueryNamesOfTheNewFields()
    {
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            foreach (string key in new[] { "media.filter.queueChip", "media.filter.queueExcludeChip", "media.filter.sourceTagChip", "media.filter.sourceTagExcludeChip",
                         "media.filter.error.queue", "media.filter.error.sourceTags", "media.filter.retry", "media.query.alias.queue", "media.query.alias.booru" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.T(key)) || Texts.T(key) == key, code + " lacks " + key);
            Assert.Contains("solo", Texts.T("media.filter.sourceTagChip", "solo"));
            IReadOnlyDictionary<string, MediaFilterField> aliases = MediaFilterQueryVocabulary.AliasesFrom(key => Texts.T(key));
            string queueWord = Texts.T("media.query.alias.queue").Split(' ')[0];
            Assert.Equal(MediaFilterField.Queue, aliases.TryGetValue(queueWord, out MediaFilterField field) ? field : MediaFilterTerm.FieldOf(queueWord));
        }
    }
}
