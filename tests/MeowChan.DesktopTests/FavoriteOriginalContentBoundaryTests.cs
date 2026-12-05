using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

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

    [Fact]
    public async Task RatingWritesFollowTheContentBoundaryByDefault()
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
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));

        // Default rating writes (Gallery keys, Media page menu, QuickTag popover) must reject blocked provider posts.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRatingAsync(blocked.Key, 4));
        Assert.Null(session.GetMediaRating(blocked.Key));

        WriteContentCeiling(rulesPath, "explicit", 2);
        Assert.True(session.AllowsLocalMediaThread(blocked.Key.Thread));
        Assert.True((await session.SetMediaRatingAsync(blocked.Key, 4)).Changed);
        Assert.Equal(4, session.GetMediaRating(blocked.Key));

        // Tightening the boundary again must also refuse clearing the rating of a now-blocked post.
        WriteContentCeiling(rulesPath, "general", 3);
        Assert.False(session.AllowsLocalMediaThread(blocked.Key.Thread));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SetMediaRatingAsync(blocked.Key, null));
        Assert.Equal(4, session.GetMediaRating(blocked.Key));
    }

    [Fact]
    public async Task EnqueueTagQueueReadsBooruCatalogOnceForBatch()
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
        string[] allowedPosts = ["11", "12", "13", "14"];
        foreach (string id in allowedPosts)
            catalog.UpsertPost(Claim(id, BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);

        TagQueueItem[] allowedItems = allowedPosts.Select((id, index) => MakeQueueItem(profile, id, [(byte)(index + 1), 2, 3])).ToArray();
        int before = session.BooruCatalogReads;
        TagQueueAddResult added = await session.EnqueueTagQueueAsync(allowedItems);
        Assert.Equal(allowedPosts.Length, added.Added);
        Assert.Equal(1, session.BooruCatalogReads - before);

        TagQueueItem blockedItem = MakeQueueItem(profile, "42", [9, 8, 7]);
        before = session.BooruCatalogReads;
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.EnqueueTagQueueAsync([allowedItems[0], blockedItem]));
        Assert.Equal(1, session.BooruCatalogReads - before);
        Assert.Equal(allowedPosts.Length, session.GetTagQueue()!.Count);
    }

    [Fact]
    public void MediaRatingsManagerRefreshesContentBoundaryAndReadsBooruCatalogOnce() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        string profile = Directory.CreateDirectory(Path.Combine(fixture.Path, "profile")).FullName;
        new Config
        {
            DownloadPath = Path.Combine(profile, "media"), FirstRunSetupVersion = 1, AutomaticUpdateChecks = false
        }.SaveConfig(profile);
        string rulesPath = Path.Combine(profile, BooruContentProfileStore.FileName);
        WriteContentCeiling(rulesPath, "explicit", 1);

        await using DesktopSessionHost session = new(profile, []);
        await session.StartAsync();
        Assert.Equal(DesktopSessionState.Ready, session.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(session.LocalMediaCatalog);
        catalog.UpsertPost(Claim("41", BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("42", BooruPostClaimRating.Explicit), DateTimeOffset.UnixEpoch);
        catalog.UpsertPost(Claim("43", BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);

        FavoriteExportAsset first = MakeOriginal(profile, "41", [1, 2, 3]);
        FavoriteExportAsset blocked = MakeOriginal(profile, "42", [4, 5, 6]);
        FavoriteExportAsset third = MakeOriginal(profile, "43", [7, 8, 9]);
        await session.SetMediaRatingAsync(first.Key, 5);
        await session.SetMediaRatingAsync(blocked.Key, 4);
        await session.SetMediaRatingAsync(third.Key, 3);

        using MediaRatingsManagerDialog dialog = new(session);
        try
        {
            int beforeShow = session.BooruCatalogReads;
            dialog.Show();
            await BooruTestSupport.WaitAsync(() =>
                dialog.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(c => c.Name == "MediaRatingsList") is { ItemCount: 3 },
                "ratings list loaded");
            Assert.Equal(1, session.BooruCatalogReads - beforeShow);

            ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "MediaRatingsList");
            TextBox identity = dialog.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "MediaRatingsIdentity");
            Button remove = dialog.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaRatingsRemove");
            Button confirm = dialog.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "MediaRatingsConfirmRemove");

            list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
            Assert.True(remove.IsEnabled);
            Assert.NotNull(remove.Command);
            Assert.True(remove.Command.CanExecute(remove.CommandParameter));
            remove.Command.Execute(remove.CommandParameter);
            Assert.True(confirm.IsVisible);
            Assert.Contains("booru-danbooru-42", identity.Text ?? string.Empty);

            WriteContentCeiling(rulesPath, "general", 2);
            int beforeRefresh = session.BooruCatalogReads;
            dialog.RefreshContentBoundary();
            Assert.Equal(1, session.BooruCatalogReads - beforeRefresh);

            Assert.False(confirm.IsVisible);
            Assert.DoesNotContain("booru-danbooru-42", identity.Text ?? string.Empty);
            Assert.Equal(2, list.ItemCount);
            Assert.DoesNotContain(list.Items.Cast<object>(), item => item.ToString()!.Contains("booru-danbooru-42", StringComparison.Ordinal));
        }
        finally { dialog.Close(); }
    });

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

    private static TagQueueItem MakeQueueItem(string profile, string post, byte[] bytes)
    {
        FavoriteExportAsset asset = MakeOriginal(profile, post, bytes);
        TagQueueItem item = new(asset.Key.Thread, asset.Manifest.Directory, asset.AssetId, asset.Key.Sha256, asset.Length,
            asset.Key.MediaIdentifier, asset.Key.Variant, null, null, null, post, false, null, "photo.png",
            SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch);
        Assert.True(item.IsValid());
        return item;
    }
}
