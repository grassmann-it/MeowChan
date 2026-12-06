using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

public sealed class MediaAlbumStoreTests
{
    [Fact]
    public async Task DropMovesPastATargetInOneRevisionAndRejectsAStaleAlbum()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MediaAlbumStore store = new(lease);
        var (a, b, c, d) = (Key('a'), Key('b'), Key('c'), Key('d'));
        MediaAlbumSnapshot initial = await store.CreateAsync(await store.ReadAsync(), "Drag", [a, b, c, d]);
        Guid id = Assert.Single(initial.Albums).Id;

        MediaAlbumSnapshot down = await store.MovePastAsync(initial, id, a, d);
        Assert.Equal(new[] { b, c, d, a }, Assert.Single(down.Albums).Members);
        Assert.Equal(initial.Revision + 1, down.Revision);
        await Assert.ThrowsAsync<MediaAlbumRevisionException>(() => store.MovePastAsync(initial, id, a, b));
        Assert.Equal(down.Identity, (await store.MovePastAsync(down, id, a, Key('e'))).Identity);

        MediaAlbumSnapshot up = await store.MovePastAsync(down, id, a, b);
        Assert.Equal(new[] { a, b, c, d }, Assert.Single(up.Albums).Members);
    }

    [Fact]
    public async Task OrderAndNamesSurviveReopeningAndRemovingAMemberOnlyWritesAlbumMetadata()
    {
        using TempDirectory profile = new();
        string mediaPath = Path.Combine(profile.Path, "kept-image.jpg");
        File.WriteAllText(mediaPath, "media bytes");
        string collectionPath = Path.Combine(profile.Path, SavedArchiveSearchStore.MediaCollectionsFileName);
        File.WriteAllText(collectionPath, """{"schemaVersion":1,"revision":0,"searches":[]}""");
        string collections = File.ReadAllText(collectionPath);
        MediaAlbumMemberKey first = Key('a');
        MediaAlbumMemberKey second = Key('b');
        MediaAlbumMemberKey third = Key('c');
        Guid id;
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            MediaAlbumStore store = new(lease);
            MediaAlbumSnapshot empty = await store.ReadAsync();
            MediaAlbumSnapshot created = await store.CreateAsync(empty, " Holiday ", [second, first, second]);
            id = Assert.Single(created.Albums).Id;
            MediaAlbumSnapshot appended = await store.AppendAsync(created, id, [first, third]);
            Assert.Equal(new[] { second, first, third }, Assert.Single(appended.Albums).Members);
            Assert.Equal(appended.Identity, (await store.MoveAsync(appended, id, second, -1)).Identity);
            MediaAlbumSnapshot moved = await store.MoveAsync(appended, id, third, -1);
            await store.RenameAsync(moved, id, "Summer");
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        MediaAlbumStore reopenedStore = new(reopened);
        MediaAlbumSnapshot current = await reopenedStore.ReadAsync();
        SavedMediaAlbum album = Assert.Single(current.Albums);
        Assert.Equal(id, album.Id);
        Assert.Equal("Summer", album.Name);
        Assert.Equal(new[] { second, third, first }, album.Members);
        MediaAlbumSnapshot afterRemove = await reopenedStore.RemoveAsync(current, id, [third]);
        Assert.Equal(new[] { second, first }, Assert.Single(afterRemove.Albums).Members);
        MediaAlbumRevisionException stale = await Assert.ThrowsAsync<MediaAlbumRevisionException>(
            () => reopenedStore.DeleteAsync(current, id));
        Assert.Equal(afterRemove.Identity, stale.Snapshot.Identity);
        Assert.Empty((await reopenedStore.DeleteAsync(afterRemove, id)).Albums);
        Assert.Equal("media bytes", File.ReadAllText(mediaPath));
        Assert.Equal(collections, File.ReadAllText(collectionPath));
    }

    [Fact]
    public async Task UnsupportedDocumentIsPreserved()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MediaAlbumStore store = new(lease);
        MediaAlbumSnapshot empty = await store.ReadAsync();
        string path = Path.Combine(profile.Path, MediaAlbumStore.FileName);
        const string future = """{"schemaVersion":2,"revision":1,"albums":[]}""";
        File.WriteAllText(path, future);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CreateAsync(empty, "New", [Key('a')]));
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Fact]
    public void ResolutionPreservesOrderAndAllVerifiedOccurrencesAcrossIndexChanges()
    {
        MediaLibraryEntry first = Entry("10", 'a');
        MediaLibraryEntry duplicate = Entry("20", 'a');
        MediaLibraryEntry second = Entry("30", 'b');
        MediaLibraryEntry otherLength = Entry("40", 'a') with { Length = 2 };
        MediaLibraryEntry missingOccurrence = Entry("50", 'a') with { Presence = MediaLibraryPresence.Missing };
        MediaAlbumMemberKey missing = Key('c');
        SavedMediaAlbum album = new(Guid.NewGuid(), "Album", [Key('b'), missing, Key('a')]);

        IReadOnlyList<MediaAlbumResolvedMember> resolved = MediaAlbumResolver.Resolve(album, [duplicate, otherLength, missingOccurrence, second, first]);
        Assert.Equal(album.Members, resolved.Select(item => item.Key));
        Assert.Equal(second, resolved[0].Tile!.Entry);
        Assert.Null(resolved[1].Tile);
        Assert.Equal(new[] { first, duplicate }, resolved[2].Tile!.Occurrences);

        MediaLibraryEntry changed = first with { Sha256 = new('d', 64) };
        IReadOnlyList<MediaAlbumResolvedMember> refreshed = MediaAlbumResolver.Resolve(album, [changed, duplicate, otherLength, missingOccurrence]);
        Assert.Null(refreshed[0].Tile);
        Assert.Null(refreshed[1].Tile);
        Assert.Equal(duplicate, Assert.Single(refreshed[2].Tile!.Occurrences));
    }

    [Fact]
    public void UnhashedFolderVersionSurvivesHashingButDoesNotFollowAChangedFile()
    {
        MediaLibraryEntry folder = Entry("10", 'a') with
        {
            Sha256 = null, FolderItemId = Guid.NewGuid().ToString("N"), LastCapturedAt = DateTimeOffset.UnixEpoch
        };
        MediaAlbumMemberKey locator = MediaAlbumMemberKey.Of(folder)!.Value;
        MediaLibraryEntry hashed = folder with { Sha256 = new('a', 64) };
        SavedMediaAlbum album = new(Guid.NewGuid(), "Folder", [locator]);
        Assert.Equal(hashed, Assert.Single(MediaAlbumResolver.Resolve(album, [hashed])).Tile!.Entry);
        MediaLibraryEntry replacement = folder with { LastCapturedAt = DateTimeOffset.UnixEpoch.AddSeconds(1) };
        Assert.Null(Assert.Single(MediaAlbumResolver.Resolve(album, [replacement])).Tile);
        Assert.Null(MediaAlbumMemberKey.Of(folder with { Presence = MediaLibraryPresence.Missing }));
    }

    [Fact]
    public void FilteredAlbumUsesManualMemberOrderAndSelectsMatchingOccurrence()
    {
        MediaLibraryEntry first = Entry("10", 'a');
        MediaLibraryEntry matchingDuplicate = Entry("20", 'a') with { Name = "selected again.jpg" };
        MediaLibraryEntry last = Entry("30", 'b') with { Name = "selected first.jpg" };
        MediaLibraryEntry excluded = Entry("40", 'd');
        SavedMediaAlbum album = new(Guid.NewGuid(), "Album", [Key('b'), Key('c'), Key('d'), Key('a')]);
        IReadOnlyList<MediaAlbumResolvedMember> members = MediaAlbumResolver.Resolve(album, [first, matchingDuplicate, last, excluded]);
        MediaLibraryUserData data = MediaLibraryUserData.Unavailable;
        IReadOnlyList<MediaLibraryEntry> matching = MediaLibraryFilterEngine.Evaluate(
            [first, matchingDuplicate, last, excluded], new MediaLibraryFilter(nameContains: "selected", textFields: MediaTextFields.Name), data).Passing;

        IReadOnlyList<MediaLibraryTile> tiles = MediaPage.FilterAlbumMembers(members, matching, data);

        Assert.Equal(new[] { last, matchingDuplicate }, tiles.Select(tile => tile.Entry));
        Assert.Equal(new[] { first, matchingDuplicate }, tiles[1].Occurrences);
    }

    private static MediaAlbumMemberKey Key(char digit) => new(new string(digit, 64), 1, null, null);

    private static MediaLibraryEntry Entry(string thread, char hashDigit) =>
        new(new("fixture", "g", thread), "Thread " + thread, 1, DateTimeOffset.UnixEpoch, null,
            "1", 1, DateTimeOffset.UnixEpoch, 0, "revision", "media", thread, new string(hashDigit, 64), 1,
            "file", "original", "image.jpg", SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
}
