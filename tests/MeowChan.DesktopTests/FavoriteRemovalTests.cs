using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class FavoriteRemovalTests
{
    [Fact]
    public async Task RemovingUnavailableFavoritePreservesOtherIdentitiesAndLocalFilesAcrossRestart()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        FavoriteEntry missing = new(new FavoriteAssetKey(new ResourceId("4chan", "g", "100"), "old", "original", new string('a', 64)), 7, "gone.png");
        FavoriteEntry keep = missing with { Key = missing.Key with { Sha256 = new string('b', 64) } };
        string original = Path.Combine(temp.Path, "keep.png");
        await File.WriteAllTextAsync(original, "keep bytes");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            FavoriteStore store = new(temp.Path, lease);
            store.SetFavorite(missing, true);
            store.SetFavorite(keep, true);
        }
        GalleryEntry oldEntry = Gallery(missing);
        GalleryEntry keptEntry = Gallery(keep);
        await using (DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>()))
        {
            await host.StartAsync();
            Assert.True(host.IsFavorite(oldEntry));
            Assert.True(host.IsFavorite(keptEntry));
            Assert.True(await host.SetFavoriteAsync(missing, false));
            Assert.False(host.IsFavorite(oldEntry));
            Assert.True(host.IsFavorite(keptEntry));
            Assert.False(await host.SetFavoriteAsync(missing, false));
            Assert.True(await host.SetFavoriteAsync(missing, true));
            Assert.True(host.IsFavorite(oldEntry));
            Assert.True(await host.SetFavoriteAsync(missing, false));
            Assert.Equal(new[] { keep }, host.GetFavorites());
            Assert.Equal("keep bytes", await File.ReadAllTextAsync(original));
        }
        using ProfileLease restored = ProfileLease.Acquire(temp.Path);
        Assert.Equal(new[] { keep }, new FavoriteStore(temp.Path, restored).List());

        GalleryEntry Gallery(FavoriteEntry favorite)
        {
            var key = favorite.Key;
            var asset = new MediaAssetReference(key.Sha256, key.MediaIdentifier, key.Variant,
                favorite.OriginalFileName!, original, favorite.Length, key.Sha256,
                "https://offline.invalid/favorite.png", favorite.OriginalFileName, true);
            var manifest = new MediaAssetSnapshot(temp.Path, MediaManifestStatus.Available, 1, null, [asset]);
            return new(new(key.Thread, temp.Path, asset.AssetId), manifest, asset, null, null, false, true);
        }
    }
}
