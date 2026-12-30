using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaPictureHoverTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LocalTilesFilmstripsAndStagesKeepTheirPicturePixelsOnHover(bool dark, bool highContrast) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using Bitmap picture = SolidPicture();
            Window window = new()
            {
                Width = 840, Height = 620, Classes = { MotionPolicy.OffClass },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window.Classes.Set("high-contrast", highContrast);
            window.Resources["Workspace.Raised"] = Brushes.Magenta;
            window.Resources["Workspace.AccentSurface"] = Brushes.Gold;
            window.Resources["Workspace.Text"] = Brushes.Black;
            try
            {
                window.Show();
                CheckTile(new MediaLibraryTileView(MediaTileMetrics.For(MediaTileSize.Medium, MediaTileCaption.All), stretchToCell: true), "media-tile-grid");
                CheckTile(new ArchiveMediaTileView(), "media-tile-grid");

                TaggingQueueTileView tagging = new(new TaggingThumbnails(), MediaTileMetrics.Standard, _ => default, 16);
                var (taggingList, taggingRow) = MountTile(tagging, "workspace-selection-bar");
                SlotImage taggingPicture = tagging.Preview.GetVisualDescendants().OfType<SlotImage>().Single();
                taggingPicture.Bitmap = picture;
                CheckSelection(taggingList, taggingRow, taggingPicture);

                PostMediaFilmstrip postStrip = new() { PixelOwner = PreviewOwner.InspectorInline };
                postStrip.Show(2, 0, index => $"image-{index}.png", samePost: false);
                Mount(postStrip);
                Assert.True(postStrip.SetPicture(0, picture, _ => { }));
                var postTile = postStrip.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PostMediaThumbnail1");
                AssertPictureSurvivesHover(window, postTile.GetVisualDescendants().OfType<Image>().Single(image => image.Source != null), SKColors.Cyan);
                postStrip.Clear();

                GalleryFilmstrip galleryStrip = new() { ThumbnailLoader = (_, _, _) => Task.FromResult<Bitmap?>(SolidPicture()) };
                var asset = new MediaAssetReference("asset", "media", "original", "image.png", "image.png", 1,
                    new string('a', 64), "https://offline.invalid/image.png", "image.png", true);
                var manifest = new MediaAssetSnapshot(".", MediaManifestStatus.Available, 1, "fixture", [asset]);
                GalleryEntry entry = new(new(new("fixture", "b", "1"), ".", asset.AssetId), manifest, asset, null, null, false, true);
                galleryStrip.SetEntries([entry], 1);
                galleryStrip.SetCurrent(0);
                Mount(galleryStrip);
                try
                {
                    Image? thumbnail = null;
                    BooruComponentDispatcher.WaitUntil(() => (thumbnail = galleryStrip.TileControl(0)?.GetVisualDescendants()
                        .OfType<Image>().SingleOrDefault(image => image.Source is Bitmap)) != null, "Gallery filmstrip thumbnail");
                    AssertPictureSurvivesHover(window, thumbnail!, SKColors.Cyan);
                }
                finally { galleryStrip.Retire(); }

                CheckStage(new ReaderMediaSidebar(), "ReaderMediaStageBar");
                CheckStage(new ReaderMediaSidebar(keyboardActions: true, bottomColorLabel: true, keepInlineEditor: true), "TaggingStageBar");
                CheckStage(InspectorStagePicture.Create("InspectorMediaStage", docked: true), "InspectorStageBar");
                using DialogMediaStage dialog = new("FavoritesStage", new InspectorMediaGrid(), new ThumbnailDecodeGate(1), new(), "archive", openPicture: true);
                dialog.IsVisible = true;
                Mount(dialog);
                CheckStagePicture(Assert.IsType<ReaderMediaSidebar>(dialog.Children[0]));
            }
            finally { window.Close(); }

            void Mount(Control content)
            {
                window.Content = content;
                ContextGestures.Settle(window);
            }

            (ListBox List, ListBoxItem Row) MountTile(Control content, string listClass)
            {
                ListBoxItem row = new() { Content = content };
                ListBox list = new() { Classes = { listClass }, Items = { row } };
                Mount(list);
                return (list, row);
            }

            void CheckTile(Control tile, string listClass)
            {
                var (list, row) = MountTile(tile, listClass);
                MediaTileView content = tile.GetVisualDescendants().OfType<MediaTileView>().Single();
                content.Thumbnail = picture;
                Image image = content.PictureSlot.GetVisualDescendants().OfType<Image>()
                    .Single(candidate => candidate is SlotImage { Bitmap: not null } || candidate.Source == picture);
                CheckSelection(list, row, image);
                content.Thumbnail = null;
            }

            void CheckSelection(ListBox list, ListBoxItem row, Control pixels)
            {
                AssertPictureSurvivesHover(window, pixels, SKColors.Cyan);
                list.SelectedIndex = 0;
                Assert.True(row.Focus(NavigationMethod.Tab));
                AssertPictureSurvivesHover(window, pixels, SKColors.Cyan);
            }

            void CheckStage(ReaderMediaSidebar stage, string bar)
            {
                stage.AttachStageBar(bar, _ => true);
                Mount(stage);
                CheckStagePicture(stage);
            }

            void CheckStagePicture(ReaderMediaSidebar stage)
            {
                stage.Describe("No. 1", "image.png", "64 × 64", canOpen: true, mediumKey: "image");
                stage.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, mediumKey: "image");
                try { AssertPictureSurvivesHover(window, stage.Picture, SKColors.Cyan); }
                finally { stage.ReleasePicture(); }
            }
        });

    internal static Bitmap SolidPicture()
    {
        using SKBitmap pixels = new(64, 64);
        pixels.Erase(SKColors.Cyan);
        using SKData encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = encoded.AsStream();
        return new Bitmap(stream);
    }

    [Fact]
    public void VerifiedPicturesStayVisibleInTheGalleryPostAndBothComparisonPanes() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        using Bitmap source = SolidPicture();
        using MemoryStream png = new();
        source.Save(png);
        byte[] bytes = png.ToArray();
        await ArchiveCleanupFixtures.AssetsAsync(folder.Path, new("left", "original", "left.png", "left.png", bytes),
            new("right", "original", "right.png", "right.png", bytes));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(folder.Path);
        ResourceId thread = new("fixture", "b", "1");
        GalleryEntry[] entries = manifest.GetPage().Select(asset => new GalleryEntry(new(thread, folder.Path, asset.AssetId),
            manifest, asset, null, null, false, true)).ToArray();
        Assert.Equal(2, entries.Length);

        await using var gallery = new GalleryViewer();
        Window window = new() { Content = gallery, Width = 1120, Height = 760, Classes = { MotionPolicy.OffClass } };
        PostMediaView post = new() { FitInlineWidth = true };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            await gallery.ShowAsync(entries[0], default);
            AssertPictureSurvivesHover(window, gallery.GetVisualDescendants().OfType<Image>().Single(image => image.Name == "GalleryImage"), SKColors.Cyan);

            post.Configure(new ThumbnailDecodeGate(ThumbnailDecodeGate.InspectorPostMediaSlots), () => (320, 4), null);
            post.SetDecodePaused(true);
            window.Content = post;
            ContextGestures.Settle(window);
            post.Items = entries;
            post.SetInViewport(true);
            post.SetDecodePaused(false);
            Image? inlinePicture = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                ContextGestures.Settle(window);
                inlinePicture = post.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Name == "PostMediaPicture")?
                    .GetVisualDescendants().OfType<Image>().FirstOrDefault(image => image.Source is Bitmap);
                return inlinePicture != null;
            }, "the verified post picture");
            AssertPictureSurvivesHover(window, inlinePicture!, SKColors.Cyan);
        }
        finally { post.Release(); window.Close(); }

        MediaLibraryEntry[] selected = entries.Select(entry => new MediaLibraryEntry(thread, "Fixture", 1,
            DateTimeOffset.UnixEpoch, null, null, null, null, null, null, folder.Path, entry.Asset.AssetId,
            entry.Asset.Sha256, entry.Asset.Length, entry.Asset.MediaIdentifier, entry.Asset.Variant,
            Path.GetFileName(entry.Asset.Path), SavedMediaKind.Image, MediaLibraryPresence.Present, true, false)).ToArray();
        var comparison = new MediaComparisonDialog(selected, _ => Task.FromResult<IReadOnlyList<GalleryEntry>>(entries), () => true);
        try
        {
            comparison.Show();
            var panes = new[] { "MediaCompareLeft", "MediaCompareRight" };
            foreach (string pane in panes)
            {
                Image picture = BooruMediaSidebarTests.ById<Canvas>(comparison, pane).Children.OfType<Image>().Single();
                await BooruTestSupport.WaitAsync(() => picture.Source is Bitmap, $"the picture in {pane}");
                AssertPictureSurvivesHover(comparison, picture, SKColors.Cyan);
            }
        }
        finally { comparison.Close(); }
    });

    internal static void AssertPictureSurvivesHover(Window window, Control picture, SKColor? expected = null, Action? dismissPreview = null)
    {
        window.MouseMove(new Point(window.ClientSize.Width - 2, window.ClientSize.Height - 2));
        ContextGestures.Settle(window);
        WaitForUnchangedPicture(window, picture);
        Rect drawn = picture is SlotImage slot ? slot.PictureBounds : new Rect(picture.Bounds.Size);
        Assert.True(picture.IsEffectivelyVisible && drawn.Width > 6 && drawn.Height > 6);
        Point center = picture.TranslatePoint(drawn.Center, window)!.Value;
        SKColor[] normal = ReadCenter(window, center);
        if (expected is { } color) Assert.All(normal, pixel => Assert.Equal(color, pixel));
        window.MouseMove(center);
        dismissPreview?.Invoke();
        Assert.Equal(normal, ReadCenter(window, center));
        Assert.Contains(picture.GetSelfAndVisualAncestors().OfType<Control>(), control => control != window && control.IsPointerOver);
    }

    /// <summary>A background decode can still replace the preview or move the picture. Compare only a finished picture with its hovered state.</summary>
    private static void WaitForUnchangedPicture(Window window, Control picture)
    {
        (Rect, Point?, string)? previous = null;
        int unchanged = 0;
        BooruComponentDispatcher.WaitUntil(() =>
        {
            ContextGestures.Settle(window);
            Rect drawn = picture is SlotImage slot ? slot.PictureBounds : new Rect(picture.Bounds.Size);
            Point? center = picture.TranslatePoint(drawn.Center, window);
            if (center is not { } point || drawn.Width <= 6 || drawn.Height <= 6) return false;
            (Rect, Point?, string) current = (drawn, center, string.Join(',', ReadCenter(window, point)));
            unchanged = current.Equals(previous) ? unchanged + 1 : 0;
            previous = current;
            return unchanged >= 3;
        }, "the finished picture before the pointer enters it");
    }

    private static SKColor[] ReadCenter(Window window, Point center)
    {
        ContextGestures.Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
        using MemoryStream png = new();
        frame.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        using SKBitmap pixels = SKBitmap.Decode(png);
        int x = (int)(center.X * window.RenderScaling), y = (int)(center.Y * window.RenderScaling);
        return [pixels.GetPixel(x, y), pixels.GetPixel(x - 2, y), pixels.GetPixel(x + 2, y)];
    }
}
