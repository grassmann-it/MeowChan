using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using SkiaSharp;
using static MeowChan.DesktopTests.GalleryLocalPreviewPrivacyTests;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTaggingLocalPreviewPrivacyTests
{
    [Fact]
    public void TheMediaTileAndPanelShareOnlyTheKnownOccurrence() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        TagQueueItem[] items = await CreateQueueItems(fixture.Path);
        using LocalPreviewScope scope = new();
        MediaPage page = new(_ => throw new InvalidOperationException("The fixture uses manifest-backed rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(Thumbnail())
        };
        page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
        MediaLibraryTileRow[] rows = items.Select((item, index) =>
        {
            MediaLibraryEntry entry = item.ToLibraryEntry();
            return new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), index);
        }).ToArray();
        page.Grid.ItemsSource = rows;
        Window window = new() { Content = page, Width = 1800, Height = 920 };
        page.AttachLocalPreviewPrivacy(scope);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            page.Grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => page.Panel?.Shown != null
                && FindTile(0)?.HasThumbnail == true && FindTile(1)?.HasThumbnail == true, "media grid and detail previews");
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            MediaLibraryTileView first = Assert.IsType<MediaLibraryTileView>(FindTile(0));
            MediaLibraryTileView second = Assert.IsType<MediaLibraryTileView>(FindTile(1));
            Assert.False(IsMasked(first));
            Assert.False(IsMasked(panel));

            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.True(IsMasked(first));
            Assert.True(IsMasked(second));
            Assert.True(IsMasked(panel));
            Assert.True(Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0)).Focus(NavigationMethod.Tab));
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.False(IsMasked(first));
            Assert.False(IsMasked(panel));
            Assert.True(IsMasked(second));
            window.KeyRelease(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(first));
            Assert.True(IsMasked(panel));
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        MediaLibraryTileView? FindTile(int index) =>
            (page.Grid.ContainerFromIndex(index) as ListBoxItem)?.Presenter?.Child as MediaLibraryTileView;
    });

    [Fact]
    public void TaggingQueueAndDetailRespectTheSharedSessionPause() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        new Config
        {
            FirstRunSetupVersion = 1, DownloadsPaused = true, DownloadPath = Path.Combine(fixture.Path, "downloads"),
            Language = "en", SaveUrlsOnExit = false, Animations = "Off", TaggingPagePanel = true,
            LocalMediaPreviewPrivacyEnabled = true
        }.SaveConfig(fixture.Path);
        TagQueueItem[] items = await CreateQueueItems(fixture.Path);
        await using DesktopSessionHost session = new(fixture.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        await using MainWindow window = new(session) { Width = 1600, Height = 920 };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        await session.EnqueueTagQueueAsync(items);
        Assert.True(window.ShowTaggingPage());
        TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
        await BooruTestSupport.WaitAsync(() => page.Rows.Count == 2, "the populated local tag queue");
        Assert.True(page.SelectKey(items[0].Key));
        await BooruTestSupport.WaitAsync(() => page.PanelForTests?.Shown != null
            && page.GetVisualDescendants().OfType<TaggingThumbnail>().Count(tile => tile.HasPicture) == 2, "queue and detail previews");
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
        Assert.True(IsMasked(panel));
        Assert.All(page.GetVisualDescendants().OfType<TaggingThumbnail>().Where(tile => tile.HasPicture),
            tile => Assert.True(IsMasked(tile)));

        var item = Assert.Single(page.HeaderMenuModel()!.Sections.SelectMany(section => section),
            entry => entry.Id == "mediaPrivacy.session");
        Assert.True(item.Checked);
        item.Invoke!();
        Assert.False(IsMasked(panel));
        Assert.False(Assert.Single(page.HeaderMenuModel()!.Sections.SelectMany(section => section),
            entry => entry.Id == "mediaPrivacy.session").Checked);
        Assert.All(page.GetVisualDescendants().OfType<TaggingThumbnail>().Where(tile => tile.HasPicture),
            tile => Assert.False(IsMasked(tile)));
    });

    [Fact]
    public void GroupedOccurrencesDoNotUseTheRepresentativeAsARevealIdentity()
    {
        MediaLibraryEntry entry = new(new ResourceId("offline", "media", "100"), "Fixture", 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, null, null, null, null,
            "fixture", "first", new string('a', 64), 100, "medium", "original", "image.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, true, false);
        Assert.Equal(new GalleryAssetKey(entry.Thread, "fixture", "first"),
            MediaLibraryTileView.LocalPreviewAsset(new MediaLibraryTile(entry, [entry])));
        MediaLibraryEntry second = entry with { Directory = "copy", AssetId = "second" };
        Assert.Null(MediaLibraryTileView.LocalPreviewAsset(new MediaLibraryTile(entry, [entry, second])));
    }

    private static async Task<TagQueueItem[]> CreateQueueItems(string directory)
    {
        ResourceId thread = new("4chan", "g", "8200");
        Dictionary<string, object> entries = new();
        foreach ((string name, SKColor color) in new[] { ("first.png", SKColors.Red), ("second.png", SKColors.Blue) })
        {
            using SKBitmap image = new(96, 64);
            image.Erase(color);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            byte[] bytes = encoded.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes);
            entries.Add(name, new
            {
                MediaIdentifier = name, Variant = "original", SourceUrl = "https://offline.invalid/" + name,
                FileName = name, OriginalFileName = name, Length = bytes.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            });
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        return manifest.GetPage().OrderBy(asset => asset.RequestedFileName).Select(asset =>
            Assert.IsType<TagQueueItem>(TagQueueItem.From(new GalleryEntry(new GalleryAssetKey(thread, directory, asset.AssetId),
                manifest, asset, null, null, Historical: false, Unassigned: true), DateTimeOffset.UnixEpoch))).ToArray();
    }
}
