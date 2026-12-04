using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class FavoriteOriginalContentBoundaryTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PlainExportRechecksTheLiveContentBoundaryAtPublication(bool changeCatalog, bool duringCopy)
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(fixture.Path, "export")).FullName;
        string foreign = Path.Combine(destination, "foreign.txt");
        await File.WriteAllTextAsync(foreign, "keep");
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteCeiling(changeCatalog ? "general" : "explicit", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        DateTimeOffset initial = DateTimeOffset.UnixEpoch;
        catalog.UpsertPost(Claim("41", BooruPostClaimRating.General), initial);
        catalog.UpsertPost(Claim("42", changeCatalog ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit), initial);

        FavoriteExportAsset allowed = MakeOriginal(profile, "41", [1, 2, 3]);
        FavoriteExportAsset laterBlocked = MakeOriginal(profile, "42", [4, 5, 6]);
        Assert.True(session.AllowsMediaSidecar(allowed.Key.Thread));
        Assert.True(session.AllowsMediaSidecar(laterBlocked.Key.Thread));

        bool revoked = false;
        void Revoke()
        {
            if (changeCatalog) catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), initial.AddMinutes(1));
            else WriteCeiling("general", 2);
            Assert.False(session.AllowsMediaSidecar(laterBlocked.Key.Thread));
            revoked = true;
        }

        // At this point the export input is frozen, as it is when the dialog opens.
        if (!duringCopy) Revoke();
        FavoriteOriginalExporter.Hooks hooks = new()
        {
            WrapOutput = (asset, output) =>
            {
                if (duringCopy && asset.Key == laterBlocked.Key)
                {
                    Assert.True(session.AllowsMediaSidecar(asset.Key.Thread));
                    Assert.Single(Directory.GetFiles(destination, ".favorite-pending-*", SearchOption.AllDirectories));
                    Revoke();
                }
                return output;
            }
        };
        FavoriteExportResult result = await FavoriteOriginalExporter.ExportWithHooksAsync([allowed, laterBlocked],
            destination, hooks, filenameTemplate: null, publishWithContentCheck: session.PublishFavoriteOriginal);

        Assert.True(revoked);
        Assert.Collection(result.Items,
            item =>
            {
                Assert.Equal(FavoriteExportStatus.Copied, item.Status);
                Assert.Equal(allowed.Key, item.Key);
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(item.Path!));
            },
            item =>
            {
                Assert.Equal(FavoriteExportStatus.Failed, item.Status);
                Assert.Equal(laterBlocked.Key, item.Key);
                Assert.Null(item.Path);
                Assert.Equal("This medium is outside the current content boundary.", item.Error);
            });
        Assert.Equal("keep", await File.ReadAllTextAsync(foreign));
        Assert.Equal(new[] { foreign, result.Items[0].Path! }.Order(StringComparer.Ordinal),
            Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

        void WriteCeiling(string maximum, long revision) => File.WriteAllText(rulesPath,
            $$"""{"schemaVersion":1,"revision":{{revision}},"settings":{"maximumRating":"{{maximum}}","globalBlacklist":"","sourceBlacklists":[]}}""");
    }

    private static BooruPostClaim Claim(string id, BooruPostClaimRating rating) =>
        new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating);

    private static FavoriteExportAsset MakeOriginal(string profile, string post, byte[] bytes)
    {
        string directory = Directory.CreateDirectory(Path.Combine(profile, "media", post)).FullName;
        const string name = "photo.png";
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        MediaAssetReference asset = new(digest, BooruMediaIdentity.MediaIdentifier(post), "original",
            name, path, bytes.Length, digest, "https://offline.invalid/photo.png", name, true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, null, [asset]);
        return FavoriteExportAsset.From(BooruMediaIdentity.Thread(post), manifest, asset);
    }
}
