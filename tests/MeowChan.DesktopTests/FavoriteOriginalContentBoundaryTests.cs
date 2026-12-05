using System.Security.Cryptography;
using System.Text.Json;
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
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false, true)]
    public async Task PlainExportRechecksTheLiveContentBoundaryAtPublication(bool changeCatalog, bool duringCopy, bool existingTarget, bool blacklist = false)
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

        string? existingPath = null;
        if (existingTarget)
        {
            FavoriteExportResult initialExport = await FavoriteOriginalExporter.ExportAsync([laterBlocked], destination,
                filenameTemplate: null, sidecar: null, cancellationToken: default, publishWithContentCheck: session.PublishFavoriteOriginal);
            FavoriteExportItem copied = Assert.Single(initialExport.Items);
            Assert.Equal(FavoriteExportStatus.Copied, copied.Status);
            existingPath = Assert.IsType<string>(copied.Path);
        }

        bool revoked = false, wrappedBlockedOutput = false;
        void Revoke()
        {
            if (changeCatalog) catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), initial.AddMinutes(1));
            else if (blacklist) WriteCeiling("explicit", 2, "blocked_tag");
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
                if (asset.Key == laterBlocked.Key)
                {
                    wrappedBlockedOutput = true;
                    Assert.True(duringCopy, "An original already outside the boundary must never reach staging.");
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
        Assert.Equal(duringCopy, wrappedBlockedOutput);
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
        List<string> expectedFiles = [foreign, result.Items[0].Path!];
        if (existingPath != null)
        {
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(existingPath));
            expectedFiles.Add(existingPath);
        }
        Assert.Equal(expectedFiles.Order(StringComparer.Ordinal),
            Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

        void WriteCeiling(string maximum, long revision, string blacklistRule = "") => File.WriteAllText(rulesPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision,
            settings = new { maximumRating = maximum, globalBlacklist = blacklistRule, sourceBlacklists = Array.Empty<string>() }
        }));
    }

    [Fact]
    public async Task FavoriteAndLabelWritesFollowTheContentBoundary()
    {
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "general", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        FavoriteExportAsset blocked = MakeOriginal(profile, "42", [4, 5, 6]);
        FavoriteEntry favorite = new(blocked.Key, blocked.Length, blocked.OriginalFileName);
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetFavoriteAsync(favorite, true));
        Assert.DoesNotContain(session.GetFavorites(), item => item.Key == blocked.Key);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaLabelAsync(blocked.Key, "red"));
        Assert.Null(session.GetMediaLabel(blocked.Key));

        WriteContentCeiling(rulesPath, "explicit", 2);
        Assert.True(session.AllowsLocalMediaThread(blocked.Key.Thread));
        Assert.True(await session.SetFavoriteAsync(favorite, true));
        Assert.Contains(session.GetFavorites(), item => item.Key == blocked.Key);
        Assert.True((await session.SetMediaLabelAsync(blocked.Key, "red")).Changed);
    }

    private static void WriteContentCeiling(string rulesPath, string maximum, long revision) =>
        File.WriteAllText(rulesPath, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            revision,
            settings = new { maximumRating = maximum, globalBlacklist = "", sourceBlacklists = Array.Empty<string>() }
        }));

    private static BooruPostClaim Claim(string id, BooruPostClaimRating rating) =>
        new("danbooru", id, BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags, Rating: rating,
            Tags: id == "42" ? [new("blocked_tag", BooruPostClaimTagCategory.General)] : []);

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
