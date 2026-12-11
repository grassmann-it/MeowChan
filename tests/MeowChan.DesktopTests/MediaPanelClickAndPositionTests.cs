using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPanelClickAndPositionTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "310");

    private static string PositionTip(string description) => description + Environment.NewLine
        + CommandBindings.Tooltip("media.stage.goto", keyContext: CommandCatalog.MediaStageContext);

    [Fact]
    public void MediaPanelPositionCounterTracksSelectionFiltersAndObscuredFilterUpdates() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new("media-1", "original", "alpha.png", "alpha.png", PngBytes(320, 180, SKColors.Teal)),
            new("media-2", "original", "beta.png", "beta.png", PngBytes(320, 180, SKColors.Coral)),
            new("media-3", "original", "gamma.png", "gamma.png", PngBytes(320, 180, SKColors.Gold)));
        await ArchiveCleanupFixtures.RegisterAsync(profile.Path, downloads, ThreadId);
        PrivateTagStoreSnapshot tags = ReadEmptyTags(profile.Path);
        MediaLibraryEntry? readerTarget = null;

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            OpenGallery = (_, _) => Task.CompletedTask,
            ShowInThread = entry => { readerTarget = entry; return Task.CompletedTask; }
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 480, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1600, Height = 850, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.Activate();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            Assert.Equal(3, page.Tiles.Count);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            TextBlock position = SidePanelDesignTests.ById<TextBlock>(panel, "MediaStagePosition");
            // r87: the counter is the position part of the shared stage bar ("n / count", always complete, never "No. n").
            Assert.Same(position, page.PostDock!.StageBar.Position);
            Assert.Equal(Avalonia.Media.TextTrimming.None, position.TextTrimming);

            for (int index = 0; index < 3; index++)
            {
                page.Grid.SelectedIndex = index;
                string expectedShort = $"{index + 1} / 3";
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.PanelRow?.Index == index && page.PanelTask.IsCompleted && position.Text == expectedShort;
                }, $"Media panel counter {expectedShort}");
                await page.PanelTask;
                window.UpdateLayout();

                string expectedLong = Texts.T("tags.quick.gallery.position", index + 1, 3);
                Assert.True(position.IsEffectivelyVisible);
                Assert.False(panel.PositionPill.IsVisible);
                Assert.Equal(expectedShort, position.Text);
                Assert.Equal(PositionTip(expectedLong), ToolTip.GetTip(position));
                Assert.Equal(expectedLong, AutomationProperties.GetName(position));
                Assert.True(panel.Card.Bounds.Height > page.PostDock!.StageBar.Bounds.Height);
                Point picture = panel.Card.TranslatePoint(new Point(0, panel.Card.Bounds.Height), window)!.Value;
                Point actions = page.PostDock.StageBar.TranslatePoint(default, window)!.Value;
                Assert.True(picture.Y <= actions.Y + 0.5, $"The stage actions overlap the picture at {picture.Y} and {actions.Y}.");
            }

            Texts.SetLanguage("de");
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return Equals(ToolTip.GetTip(position), PositionTip(Texts.T("tags.quick.gallery.position", 3, 3)));
            }, "German Media panel position tooltip");
            Assert.Equal("3 / 3", position.Text);
            Assert.Equal(Texts.T("tags.quick.gallery.position", 3, 3), AutomationProperties.GetName(position));

            Texts.SetLanguage("en");
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return Equals(ToolTip.GetTip(position), PositionTip(Texts.T("tags.quick.gallery.position", 3, 3)));
            }, "English Media panel position tooltip");

            // Filtering to the currently shown third tile renumbers it to 1 / 1 on the same-medium path.
            string thirdName = page.Tiles[2].Entry.Name!;
            page.NameFilter.Text = thirdName;
            page.NameFilter.FlushQuery();
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.Tiles.Count == 1 && page.PanelTask.IsCompleted && position.Text == "1 / 1";
            }, "Media panel counter after narrowing filter");
            Assert.Equal(PositionTip(Texts.T("tags.quick.gallery.position", 1, 1)), ToolTip.GetTip(position));
            Assert.Equal(Texts.T("tags.quick.gallery.position", 1, 1), AutomationProperties.GetName(position));

            // Clearing the filter restores 3 / 3.
            page.NameFilter.Text = string.Empty;
            page.NameFilter.FlushQuery();
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.Tiles.Count == 3 && page.PanelTask.IsCompleted && position.Text == "3 / 3";
            }, "Media panel counter after clearing filter");

            // Filtering while obscured by the gallery must mark the panel dirty and refresh n/N on uncover.
            page.SetObscuredByGallery(true);
            page.NameFilter.Text = thirdName;
            page.NameFilter.FlushQuery();
            await page.PresentTask;
            Assert.Equal(1, page.Tiles.Count);

            page.SetObscuredByGallery(false);
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelTask.IsCompleted && position.Text == "1 / 1";
            }, "Media panel counter after uncovering from gallery");
            Assert.Equal(PositionTip(Texts.T("tags.quick.gallery.position", 1, 1)), ToolTip.GetTip(position));
            Assert.Equal(Texts.T("tags.quick.gallery.position", 1, 1), AutomationProperties.GetName(position));

            InlineLinkRow origins = SidePanelDesignTests.ById<InlineLinkRow>(panel, "ReaderMediaSidebarOriginLinks");
            InlineLinkText board = Assert.Single(origins.Children.OfType<InlineLinkText>(), link => link.IsLink && link.Text == "/g/");
            InlineLinkText thread = Assert.Single(origins.Children.OfType<InlineLinkText>(), link => link.IsLink && link.Text == "Thread 310");
            ContextGestures.Click(board);
            await page.PresentTask;
            Assert.Contains(MediaFilterTerm.Board("4chan", "g"), page.FilterTerms);
            Assert.Contains(MediaFilterTerm.Name(thirdName), page.FilterTerms);
            await BooruTestSupport.WaitAsync(() => page.PanelTask.IsCompleted && thread.IsEffectivelyVisible && thread.IsLink,
                "the current thread link after board filtering");
            ContextGestures.Click(thread);
            Assert.Equal(ThreadId, readerTarget?.Thread);
            Assert.Equal(thirdName, readerTarget?.Name);
            ContextGestures.MiddleClick(thread);
            await page.PresentTask;
            Assert.Equal(new[] { MediaFilterTerm.InThread(ThreadId) }, page.FilterTerms);
            await BooruTestSupport.WaitAsync(() => page.Tiles.Count == 3 && page.PanelTask.IsCompleted && !string.IsNullOrEmpty(position.Text),
                "the three thread media after middle-click");
            var editor = SidePanelDesignTests.ById<TextBox>(panel, "MediaStageGoToNumber");
            ContextGestures.Click(position);
            editor.Text = "2";
            ContextGestures.KeyStroke(editor, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(1, page.Grid.SelectedIndex);
            Assert.False(editor.IsVisible);

            // Filtering everything out hides the position counter in the empty panel state.
            page.NameFilter.Text = "does-not-match-any-file";
            page.NameFilter.FlushQuery();
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.Tiles.Count == 0 && page.PanelTask.IsCompleted
                    && (!position.IsEffectivelyVisible || string.IsNullOrEmpty(position.Text));
            }, "hidden position counter when filter yields no matches");
        }
        finally
        {
            Texts.SetLanguage("en");
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void MediaPanelFollowsUnifiedClickRuleForImagesVideosAndMiddleClick() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
        byte[] clipBytes = await File.ReadAllBytesAsync(ThemePaletteTests.Root("tests/Fixtures/gallery-playback-vp8.webm"));
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new("media-1", "original", "photo.png", "photo.png", PngBytes(320, 180, SKColors.Teal)),
            new("media-2", "original", "clip.webm", "clip.webm", clipBytes));
        await ArchiveCleanupFixtures.RegisterAsync(profile.Path, downloads, ThreadId);
        string posterCache = Path.Combine(profile.Path, "posters");
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory);
        MediaAssetReference videoAsset = manifest.GetPage().Single(asset => asset.RequestedFileName == "clip.webm");
        await SeedVideoPosterAsync(manifest, videoAsset, posterCache);
        PrivateTagStoreSnapshot tags = ReadEmptyTags(profile.Path);

        List<MediaLibraryEntry> opened = [];
        List<(string Id, MediaLibraryEntry Entry, bool Current)> commands = [];
        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            PosterCacheDirectory = posterCache,
            OpenGallery = (entries, start) => { opened.Add(entries[start]); return Task.CompletedTask; },
            ExecuteMediaMenuActionAsync = (id, entry, current) => { commands.Add((id, entry, current())); return Task.CompletedTask; }
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 480, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1600, Height = 850, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            var rows = Assert.IsType<MediaLibraryTileRow[]>(page.Grid.ItemsSource);
            Assert.Equal(2, rows.Length);
            int imageIndex = Assert.Single(rows, row => row.Entry.Kind == SavedMediaKind.Image).Index;
            int videoIndex = Assert.Single(rows, row => row.Entry.Kind == SavedMediaKind.Video).Index;
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Image picture = SidePanelDesignTests.ById<Image>(panel, "ReaderMediaSidebarPicture");

            // Image: single-click focuses frame (does not open gallery), Space does not open gallery, double-click opens gallery, middle-click opens externally.
            page.Grid.SelectedIndex = imageIndex;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelRow?.Index == imageIndex && page.PanelTask.IsCompleted
                    && picture.Source is Bitmap && panel.Open.IsEffectivelyEnabled;
            }, "Media panel image preview");

            Assert.False(panel.SingleClickActs);
            Assert.True(panel.UseGalleryCursor);
            Assert.True(panel.FrameClickable);
            Assert.Same(PointerCursors.Hand, panel.Frame.Cursor);

            Assert.True(page.NameFilter.Focus());
            ContextGestures.Click(picture);
            Assert.Empty(opened);
            Assert.Same(panel.Frame, window.FocusManager!.GetFocusedElement());

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            ContextGestures.Settle(window);
            Assert.Empty(opened);

            Point imageCenter = new Rect(picture.Bounds.Size).Center;
            ContextGestures.DoubleClick(picture, new Point(imageCenter.X + picture.Bounds.Width / 3, imageCenter.Y));
            await BooruTestSupport.WaitAsync(() => opened.Count > 0, "double-click on Media panel image to open gallery");
            Assert.Equal(rows[imageIndex].Entry.AssetId, Assert.Single(opened).AssetId);
            opened.Clear();

            ContextGestures.MiddleClick(picture);
            await BooruTestSupport.WaitAsync(() => commands.Count > 0, "middle-click on Media panel image to open externally");
            var external = Assert.Single(commands);
            Assert.Equal("media.open-external", external.Id);
            Assert.Equal(rows[imageIndex].Entry.AssetId, external.Entry.AssetId);
            Assert.True(external.Current);
            Assert.Empty(opened);

            // Video: SingleClickActs becomes true, single-click toggles video (does not open gallery), double-click opens gallery.
            page.Grid.SelectedIndex = videoIndex;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelRow?.Index == videoIndex && page.PanelTask.IsCompleted
                    && picture.Source is Bitmap && panel.Open.IsEffectivelyEnabled;
            }, "Media panel video poster");

            ReaderInlineVideoSlot slot = Assert.IsType<ReaderInlineVideoSlot>(page.PanelVideo);
            Assert.True(slot.IsOffered);
            Assert.True(panel.SingleClickActs);
            Assert.True(panel.UseGalleryCursor);
            Assert.Same(PointerCursors.Hand, panel.Frame.Cursor);

            int videoStarts = 0;
            slot.Offer(page.PanelVideoController, MediaPage.PanelVideoKey(page.PanelRow!.Entry), _ =>
            {
                videoStarts++;
                return Task.FromResult<GalleryEntry?>(null);
            }, page.PanelRow.Name, () => OpenActions.Start(page.OpenPanelMediaAsync, "test.media.panel.open"),
                posterKey: panel.DescribedMediumKey);
            ContextGestures.Settle(window);

            ContextGestures.Click(slot.Activator);
            await slot.ActivationTask;
            Assert.Equal(1, videoStarts);
            Assert.Empty(opened);

            Point activatorCenter = new Rect(slot.Activator.Bounds.Size).Center;
            ContextGestures.DoubleClick(slot.Activator,
                new Point(activatorCenter.X + slot.Activator.Bounds.Width / 3, activatorCenter.Y));
            await BooruTestSupport.WaitAsync(() => opened.Count > 0, "double-click on Media panel video to open gallery");
            Assert.Equal(rows[videoIndex].Entry.AssetId, Assert.Single(opened).AssetId);
            Assert.Equal(2, videoStarts); // Only the first click of the pair starts inline playback.

            commands.Clear();
            ContextGestures.MiddleClick(picture);
            await BooruTestSupport.WaitAsync(() => commands.Count > 0, "middle-click on Media panel video to open externally");
            external = Assert.Single(commands);
            Assert.Equal("media.open-external", external.Id);
            Assert.Equal(rows[videoIndex].Entry.AssetId, external.Entry.AssetId);
            Assert.True(external.Current);
            Assert.Equal(rows[videoIndex].Entry.AssetId, Assert.Single(opened).AssetId);
            Assert.Equal(2, videoStarts);

            // Moving back to an image clears SingleClickActs again.
            page.Grid.SelectedIndex = imageIndex;
            await BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return page.PanelRow?.Index == imageIndex && page.PanelTask.IsCompleted;
            }, "Media panel back on image tile");
            Assert.False(panel.SingleClickActs);
        }
        finally
        {
            Texts.SetLanguage("en");
            window.Close();
            page.EndLifetime();
        }
    });

    private static PrivateTagStoreSnapshot ReadEmptyTags(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        return new PrivateTagStore(profile, lease).ReadSnapshot();
    }

    private static byte[] PngBytes(int width, int height, SKColor color)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(color);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static async Task SeedVideoPosterAsync(MediaAssetSnapshot manifest, MediaAssetReference asset, string cacheDirectory)
    {
        byte[] poster = PngBytes(160, 90, SKColors.SlateBlue);
        VideoPosterCacheTestSeam decoder = new()
        {
            Decoder = (original, _) =>
            {
                using (original) return Task.FromResult(poster);
            }
        };
        Assert.Equal(poster, await VideoPosterCache.GetPngAsync(manifest, asset, cacheDirectory, CancellationToken.None, testSeam: decoder));
    }
}
