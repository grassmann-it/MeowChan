using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaCollectionTests
{
    [Fact]
    public void CheckingDroppedMediaShowsOnlyLocalMatchesAndLeavesTheSavedFilterIntact()
    {
        BooruComponentDispatcher.Run(async () =>
        {
            MediaPage page = new(_ => throw new InvalidOperationException("Collections only change local filters."));
            try
            {
                MediaLibraryEntry included = Entry("1", 'a', "leaf.png");
                MediaLibraryEntry outsideDrop = Entry("2", 'b', "leaf.png");
                MediaLibraryEntry outsideFilter = Entry("3", 'c', "branch.png");
                MediaLibraryEntry provider = included with { Thread = BooruMediaIdentity.Thread("4"), PostId = "4" };
                page.ShowSnapshotForTests(new MediaLibrarySnapshot([included, outsideDrop, outsideFilter, provider], [], [], complete: true));
                MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([MediaFilterTerm.Name("leaf")], ArchiveTagMatch.All);

                long previous = page.FilterRevision;
                page.ApplyCollection(definition, [MediaAlbumMemberKey.Of(included)!.Value, MediaAlbumMemberKey.Of(outsideFilter)!.Value]);
                await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision > previous
                    && page.PublishedFilterRevision == page.FilterRevision, "the checked collection to publish");

                Assert.Same(included, Assert.Single(page.ShownEntries));
                Assert.Same(included, Assert.Single(Assert.Single(page.Tiles).Occurrences));
                Assert.Throws<InvalidDataException>(() => page.CaptureCollection());

                previous = page.FilterRevision;
                page.ApplyCollection(definition);
                await BooruTestSupport.WaitAsync(() => page.PublishedFilterRevision > previous
                    && page.PublishedFilterRevision == page.FilterRevision, "the saved collection to publish");
                Assert.Contains(outsideDrop, page.ShownEntries);
                Assert.Equal(definition.FilterTerms(), page.CaptureCollection().FilterTerms());
            }
            finally { page.EndLifetime(); }
        });

        static MediaLibraryEntry Entry(string post, char hash, string name) =>
            new(new("fixture", "g", post), "Fixture", 1, DateTimeOffset.UnixEpoch, null, post, 1, null, 0, "revision",
                "media", post, new string(hash, 64), 1, "file", "original", name, SavedMediaKind.Image,
                MediaLibraryPresence.Present, false, false);
    }

    [Fact]
    public async Task ReopeningReappliesTheExistingColorMinimumRatingAndTextScopeTogether()
    {
        using TempDirectory profile = new();
        MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([
            MediaFilterTerm.Rating(3), MediaFilterTerm.Label("blue"), MediaFilterTerm.In(MediaTextFields.Title),
            MediaFilterTerm.Name("woodland"), MediaFilterTerm.Tag(Guid.Parse("7e460f96-8ed6-41f0-8049-435c3069ff04")),
            MediaFilterTerm.Tag(Guid.Parse("8134ed5f-3eaf-457c-aa43-00ddafe65c24"))
        ], ArchiveTagMatch.Any);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            MediaCollectionStore store = new(lease);
            MediaCollectionSnapshot empty = await store.ReadAsync();
            await store.CreateAsync(empty, "Night scenes", definition, CancellationToken.None);
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        SavedMediaCollection saved = Assert.Single((await new MediaCollectionStore(reopened).ReadAsync()).Searches);
        Assert.Equal("Night scenes", saved.Name);
        BooruComponentDispatcher.Run(() =>
        {
            MediaPage page = new(_ => throw new InvalidOperationException("Collections only change local filters."));
            try
            {
                page.ApplyCollection(saved.Definition);
                MediaLibraryFilter current = page.CurrentFilter();
                Assert.Equal(3, current.MinimumRating);
                Assert.Equal("blue", current.Label);
                Assert.Equal("woodland", current.NameContains);
                Assert.Equal(MediaTextFields.Title, current.TextFields);
                ArchiveTagFilter tags = Assert.IsType<ArchiveTagFilter>(current.Tags);
                Assert.Equal(ArchiveTagMatch.Any, tags.Match);
                Assert.Equal(2, tags.Include.Count);
                Assert.Contains(MediaFilterTerm.Label("blue"), page.CaptureCollection().FilterTerms());
            }
            finally { page.EndLifetime(); }
        });
    }

    [Fact]
    public async Task SavedPerformerFilterReopensWithItsProfilePersonId()
    {
        Guid id = Guid.NewGuid();
        using TempDirectory profile = new();
        MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([MediaFilterTerm.Person(id)], ArchiveTagMatch.All);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            MediaCollectionStore store = new(lease);
            await store.CreateAsync(await store.ReadAsync(), "Performer", definition, CancellationToken.None);
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        SavedMediaCollection saved = Assert.Single((await new MediaCollectionStore(reopened).ReadAsync()).Searches);
        Assert.Equal(MediaFilterTerm.Person(id), Assert.Single(saved.Definition.FilterTerms()));
        Assert.Equal(id, Assert.Single(MediaFilterTerms.ToFilter(saved.Definition.FilterTerms()).PersonIds));
    }

    [Fact]
    public async Task ChangesRequireTheReviewedRevisionAndNeverMaterializeMatches()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MediaCollectionStore store = new(lease);
        MediaCollectionSnapshot empty = await store.ReadAsync();
        MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([MediaFilterTerm.Rating(4)], ArchiveTagMatch.All);
        MediaCollectionSnapshot created = await store.CreateAsync(empty, "Older name", definition, CancellationToken.None);
        SavedMediaCollection saved = Assert.Single(created.Searches);
        MediaCollectionSnapshot renamed = await store.RenameAsync(created, saved.Id, "New name", CancellationToken.None);
        Assert.Equal(saved.Id, Assert.Single(renamed.Searches).Id);
        await Assert.ThrowsAsync<MediaCollectionRevisionException>(() => store.DeleteAsync(created, saved.Id, CancellationToken.None));
        Assert.Equal("New name", Assert.Single((await store.ReadAsync()).Searches).Name);
        Assert.Empty((await store.DeleteAsync(renamed, saved.Id, CancellationToken.None)).Searches);
        Assert.False(File.Exists(Path.Combine(profile.Path, "archive-searches.json")));
        Assert.False(Directory.Exists(Path.Combine(profile.Path, "downloads")));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public async Task RatingModesAreRetainedWhenACollectionIsReopened(int? stars)
    {
        using TempDirectory profile = new();
        MediaFilterTerm rating = stars is int exact ? MediaFilterTerm.ExactRating(exact) : MediaFilterTerm.Unrated();
        MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([rating, MediaFilterTerm.Label("blue")], ArchiveTagMatch.All);
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            MediaCollectionStore store = new(lease);
            await store.CreateAsync(await store.ReadAsync(), "Rated scenes", definition, CancellationToken.None);
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        SavedMediaCollection saved = Assert.Single((await new MediaCollectionStore(reopened).ReadAsync()).Searches);
        Assert.Contains(rating, saved.Definition.FilterTerms());
        MediaLibraryFilter filter = MediaFilterTerms.ToFilter(saved.Definition.FilterTerms());
        Assert.Equal(stars, filter.ExactRating);
        Assert.Equal(stars is null, filter.UnratedOnly);
        Assert.Equal("blue", filter.Label);
    }

    [Fact]
    public void ReplacementPreviewDistinguishesStoredTextScopesWithoutSearchText()
    {
        BooruComponentDispatcher.Run(() =>
        {
            MediaPage page = new(_ => throw new InvalidOperationException("The preview only describes local filters."));
            try
            {
                string Describe(MediaTextFields scope) => page.DescribeCollection(
                    MediaCollectionDefinition.Capture([MediaFilterTerm.In(scope)], ArchiveTagMatch.All));

                Assert.Equal(Texts.T("search.scope.name", Texts.T("media.scope.title")), Describe(MediaTextFields.Title));
                Assert.Equal(Texts.T("search.scope.name", Texts.T("media.scope.name")), Describe(MediaTextFields.Name));
            }
            finally { page.EndLifetime(); }
        });
    }

    [Fact]
    public async Task ReplacingFiltersPreservesIdentityNameAndOtherCollections()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MediaCollectionStore store = new(lease);
        MediaCollectionDefinition oldFilters = MediaCollectionDefinition.Capture([MediaFilterTerm.Rating(3)], ArchiveTagMatch.All);
        MediaCollectionDefinition newFilters = MediaCollectionDefinition.Capture(
            [MediaFilterTerm.Label("red"), MediaFilterTerm.Rating(5)], ArchiveTagMatch.Any);
        MediaCollectionSnapshot first = await store.CreateAsync(await store.ReadAsync(), "Scenes", oldFilters, CancellationToken.None);
        MediaCollectionSnapshot two = await store.CreateAsync(first, "Other", oldFilters, CancellationToken.None);
        Guid target = first.Searches[0].Id;

        MediaCollectionSnapshot replaced = await store.ReplaceDefinitionAsync(two, target, newFilters, CancellationToken.None);
        Assert.Equal(two.Revision + 1, replaced.Revision);
        await Assert.ThrowsAsync<MediaCollectionRevisionException>(() =>
            store.ReplaceDefinitionAsync(two, target, oldFilters, CancellationToken.None));

        MediaCollectionSnapshot reopened = await store.ReadAsync();
        Assert.Equal(target, reopened.Searches[0].Id);
        Assert.Equal("Scenes", reopened.Searches[0].Name);
        Assert.Equal(ArchiveTagMatch.Any, reopened.Searches[0].Definition.TagMatch);
        Assert.True(newFilters.FilterTerms().SequenceEqual(reopened.Searches[0].Definition.FilterTerms()));
        Assert.Equal(two.Searches[1].Id, reopened.Searches[1].Id);
        Assert.Equal("Other", reopened.Searches[1].Name);
        Assert.Equal(MediaFilterTerm.Rating(3), Assert.Single(reopened.Searches[1].Definition.FilterTerms()));
    }

    [Fact]
    public async Task UnknownFormatIsPreservedAndTemporaryThreadSetsCannotBecomeCollections()
    {
        Assert.Throws<InvalidDataException>(() => MediaCollectionDefinition.Capture([
            MediaFilterTerm.InThreads(new MediaThreadSet([new("fixture", "g", "42")], MediaThreadSetOrigin.ArchiveSearch))
        ], ArchiveTagMatch.All));
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string path = Path.Combine(profile.Path, SavedArchiveSearchStore.MediaCollectionsFileName);
        const string future = """{"schemaVersion":2,"revision":1,"searches":[]}""";
        File.WriteAllText(path, future);
        await Assert.ThrowsAsync<InvalidDataException>(() => new MediaCollectionStore(lease).ReadAsync());
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Fact]
    public async Task ReadCountsDiskBytesInTransferMeter()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MediaCollectionStore store = new(lease);
        MediaCollectionSnapshot empty = await store.ReadAsync();
        MediaCollectionDefinition definition = MediaCollectionDefinition.Capture([MediaFilterTerm.Rating(4)], ArchiveTagMatch.All);
        await store.CreateAsync(empty, "Rated", definition, CancellationToken.None);
        long fileBytes = new FileInfo(Path.Combine(profile.Path, SavedArchiveSearchStore.MediaCollectionsFileName)).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        MediaCollectionSnapshot loaded = await store.ReadAsync();
        Assert.Single(loaded.Searches);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= fileBytes);
    }
}
