using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class MediaAlbumAvailabilityTests
{
    [Fact]
    public async Task RemovedOriginalFallsBackToAnotherOccurrenceAndThenKeepsAPlaceholder()
    {
        using TempDirectory directory = new();
        string removed = Path.Combine(directory.Path, "removed.jpg");
        string available = Path.Combine(directory.Path, "available.jpg");
        File.WriteAllBytes(available, [1]);
        string digest = new('a', 64);
        MediaLibraryEntry first = Entry("10", removed);
        MediaLibraryEntry second = Entry("20", available);
        MediaAssetSnapshot manifest = new(directory.Path, MediaManifestStatus.Available, 1, "fixture",
            [Asset(first, removed), Asset(second, available)]);
        MediaAlbumMemberKey key = MediaAlbumMemberKey.Of(first)!.Value;
        SavedMediaAlbum album = new(Guid.NewGuid(), "One image", [key]);
        IReadOnlyList<MediaAlbumResolvedMember> candidates = MediaAlbumResolver.Resolve(album, [first, second]);

        MediaAlbumResolvedMember found = Assert.Single(await CheckAsync());
        Assert.Equal(key, found.Key);
        Assert.Equal(second, found.Tile?.Entry);

        MediaAlbumResolvedMember scoped = Assert.Single(await MediaAlbumAvailability.CheckAsync(candidates,
            (_, _) => Task.FromResult(manifest), null, CancellationToken.None, allOccurrences: true));
        Assert.Same(second, Assert.Single(scoped.Tile!.Occurrences));

        File.Delete(available);
        MediaAlbumResolvedMember missing = Assert.Single(await CheckAsync());
        Assert.Equal(key, missing.Key);
        Assert.Null(missing.Tile);

        Task<IReadOnlyList<MediaAlbumResolvedMember>> CheckAsync() => MediaAlbumAvailability.CheckAsync(candidates,
            (_, _) => Task.FromResult(manifest), null, CancellationToken.None);

        MediaLibraryEntry Entry(string thread, string path) => new(new("fixture", "g", thread), "Thread " + thread, 1,
            DateTimeOffset.UnixEpoch, null, "1", 1, DateTimeOffset.UnixEpoch, 0, "revision", directory.Path, thread,
            digest, 1, "file", "original", Path.GetFileName(path), SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

        MediaAssetReference Asset(MediaLibraryEntry entry, string path) => new(entry.AssetId!, "file", "original", Path.GetFileName(path),
            path, 1, digest, "https://offline.invalid/" + entry.AssetId, entry.Name, IsCurrent: true);
    }
}
