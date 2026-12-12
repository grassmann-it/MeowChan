using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests.Booru;

public sealed class BooruManifestWarningTests
{
    [Fact]
    public async Task CorruptSharedManifestCountsOnceButMissingAssetsDoNotInvalidateIndex()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        BooruCatalogStore store = new(temp.Path, lease);
        string directory = Path.Combine(temp.Path, "media");
        foreach (string id in new[] { "301", "302" })
        {
            store.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.None), DateTimeOffset.UnixEpoch);
            store.LinkLocalAsset("danbooru", id, "missing-" + id, Path.Combine(directory, id + ".png"));
        }
        await MediaLibraryIndexTests.WriteManifestAsync(directory, BooruMediaIdentity.Thread("301"),
            new MediaLibraryIndexTests.File_("other.png", "other", [1, 2, 3]));
        MediaLibrarySnapshot valid = await BuildAsync();
        Assert.True(valid.Complete);
        Assert.Empty(valid.Warnings);
        Assert.Equal(2, valid.Entries.Count);
        Assert.All(valid.Entries, entry => Assert.Equal(MediaLibraryPresence.Missing, entry.Presence));

        await File.WriteAllTextAsync(Path.Combine(directory, MediaStore.ManifestFileName), "{");
        Assert.Equal(MediaManifestStatus.Corrupt, (await MediaAssetReader.OpenAsync(directory)).Status);
        MediaLibrarySnapshot corrupt = await BuildAsync();
        Assert.False(corrupt.Complete);
        Assert.StartsWith("Danbooru: 1 ", Assert.Single(corrupt.Warnings));
        Assert.Equal(2, corrupt.Entries.Count);
        Assert.All(corrupt.Entries, entry => Assert.Equal(MediaLibraryPresence.Missing, entry.Presence));

        var failed = await BooruMediaProjection.EntriesAsync(store.Read(), (_, _) => throw new IOException());
        Assert.Equal(1, failed.Unreadable);

        Task<MediaLibrarySnapshot> BuildAsync() => MediaLibraryIndexBuilder.BuildAsync(
            token => ArchiveReader.OpenAsync(temp.Path, token), MediaAssetReader.OpenAsync, null,
            readBooruCatalog: () => store.Read());
    }
}
