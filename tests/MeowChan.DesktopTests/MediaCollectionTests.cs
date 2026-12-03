using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaCollectionTests
{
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
}
