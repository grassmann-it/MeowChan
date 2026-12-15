using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

// H7 (review R4 Neon): on the tagging page a content boundary change left the open popover and its stars, the sidebar
// facts of a now blocked row (the busy editor suspended the panel follow) and the model suggestions in place, and the
// stars of "R" wrote without a content check.
[Collection("Localization")]
public sealed class TaggingPageContentBoundaryTests
{
    [Fact]
    public void ABoundaryChangeClosesTheEditorClearsTheSidebarAndRefusesItsRatingWrites() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temporary = new();
        new Config
        {
            FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(temporary.Path, "downloads"),
            Language = "en", SaveUrlsOnExit = false, Animations = "Off", TaggingPagePanel = true
        }.SaveConfig(temporary.Path);
        TagQueueItem[] queued;
        using (ProfileLease lease = ProfileLease.Acquire(temporary.Path))
        {
            lease.Admission.CompleteStartup();
            BooruContentProfileStore rules = new(lease);
            using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
                rules.SaveAdmitted(new(BooruPostClaimRating.Sensitive, string.Empty, []), rules.Load().Revision, writer);
            BooruCatalogStore catalog = new(temporary.Path, lease);
            queued = [await SeedAsync(temporary.Path, catalog, "101"), await SeedAsync(temporary.Path, catalog, "102")];
        }

        await using DesktopSessionHost session = new(temporary.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Width = 1700, Height = 900 };
        window.Show();
        await window.StartupTimingRestoreTask;
        window.PlatformImpl!.Activated?.Invoke();
        await session.EnqueueTagQueueAsync(queued);
        Assert.True(window.ShowTaggingPage());
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await BooruTestSupport.WaitAsync(() => page.Rows.Count == 2, "both queued Booru rows");

        CancellationToken ratingToken = default;
        QuickTagPopoverDecision? stars = null;
        var shell = page.DecisionForEntries!;
        page.DecisionForEntries = (entries, focus, token) =>
        {
            ratingToken = token;
            return stars = shell(entries, focus, token);
        };
        Assert.True(page.SelectKey(queued[1].Key));
        await BooruTestSupport.WaitAsync(() => page.PanelForTests is { IsEffectivelyVisible: true, CanUseMediaActions: true } panel
            && panel.Title.Text == queued[1].Name && page.PanelHeaderLine.Contains("102", StringComparison.Ordinal), "the sidebar of post 102");

        Task editing = page.RateAndTagByKeyAsync(null);
        await BooruTestSupport.WaitAsync(() => page.TagPopover is not null, "the rate and tag popover");
        Assert.NotNull(stars);
        Assert.True(ratingToken.CanBeCanceled); // the shell checks the content boundary at each rating write

        // A watcher learns that post 102 is explicit while the popover keeps the page busy.
        new BooruCatalogStore(session.ProfileDirectory, session.ProfileLeaseForTests).UpsertPost(
            new("danbooru", "102", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
            DateTimeOffset.UnixEpoch.AddDays(1));
        await BooruTestSupport.WaitAsync(() => page.TagPopover is null && editing.IsCompleted, "the popover closed by the boundary");
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("102", page.PanelHeaderLine, StringComparison.Ordinal);
        Assert.DoesNotContain(page.Rows, row => row.Item.BooruPost == "102");
        Assert.True(ratingToken.IsCancellationRequested);

        // A rating that arrives late from the closed popover is not written.
        await stars!.SetRating(4);
        FavoriteAssetKey key = MediaLibraryFilterEngine.AssetKey(queued[1].ToLibraryEntry())!;
        Assert.Null(session.GetMediaRating(key));
        Assert.Null(page.ListMenuModel());
    });

    private static async Task<TagQueueItem> SeedAsync(string profile, BooruCatalogStore catalog, string id)
    {
        string directory = Path.Combine(profile, "downloads", id);
        Directory.CreateDirectory(directory);
        string name = $"post-{id}.png";
        string path = Path.Combine(directory, name);
        byte[] bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
        bytes = [.. bytes, .. Guid.NewGuid().ToByteArray()];
        await File.WriteAllBytesAsync(path, bytes);
        var item = new
        {
            MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original", SourceUrl = "https://offline.invalid/" + id,
            FileName = name, OriginalFileName = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Md5 = Convert.ToBase64String(MD5.HashData(bytes))
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [name] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
            DateTimeOffset.UnixEpoch);
        catalog.LinkLocalAsset("danbooru", id, asset.AssetId, path);
        GalleryEntry entry = new(new GalleryAssetKey(BooruMediaIdentity.Thread(id), directory, asset.AssetId), manifest, asset, null, null, false, true);
        TagQueueItem queued = Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch));
        // A saved provider original is tagged through its private local slot.
        return queued.LocalSlot is null ? queued with { LocalSlot = asset.RequestedFileName } : queued;
    }
}
