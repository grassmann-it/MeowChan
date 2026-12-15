using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryLocalPreviewPrivacyTests
{
    [Fact]
    public void TheFilmstripOptsInIndependentlyOfTheOpenPicture() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using LocalPreviewScope scope = new();
        await using GalleryViewer viewer = new()
        {
            DecodeImageAsync = (_, _, _) => Task.FromResult<(Bitmap, GalleryImageInfo)>(
                (Thumbnail(), new GalleryImageInfo(96, 64, "PNG", false)))
        };
        GalleryFilmstrip strip = viewer.Filmstrip;
        strip.ThumbnailLoader = (_, _, _) => Task.FromResult<Bitmap?>(Thumbnail());
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        viewer.SetLayoutChoice(GalleryChromeMode.View, new GalleryLayoutChoice(Filmstrip: true));
        viewer.ConfigureFilmstripLocalPreview(scope.For(LocalPreviewArea.GalleryFilmstrip));
        Window window = new() { Content = viewer, Width = 1100, Height = 820 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            GalleryEntry[] entries = Entries(3);
            await viewer.ShowAsync(entries[0], entries, 1, CancellationToken.None);
            ContextGestures.Settle(window);
            Assert.True(strip.IsEffectivelyVisible && strip.Bounds.Width > 0);
            for (int index = 0; index < 2; index++)
            {
                Assert.Same(entries[index], strip.EntryAt(index));
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return strip.TileControl(index) is { IsEffectivelyVisible: true } && strip.IsTileLoaded(index);
                }, $"the visible filmstrip preview for {entries[index].Asset.AssetId}");
            }
            Image main = Assert.Single(viewer.GetGalleryVisualDescendants().OfType<Image>(), image => image.Name == "GalleryImage");
            Assert.NotNull(main.Source);
            Control first = Assert.IsAssignableFrom<Control>(strip.TileControl(0));
            Control second = Assert.IsAssignableFrom<Control>(strip.TileControl(1));
            Assert.False(IsMasked(first));
            Assert.DoesNotContain(viewer.OverflowItems, IsSessionItem);

            scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
            Assert.True(IsMasked(first));
            Assert.True(IsMasked(second));
            Assert.False(IsMasked(main));
            Assert.True(main.IsEffectivelyVisible);
            Assert.True(Assert.IsAssignableFrom<Avalonia.Controls.Primitives.ToggleButton>(
                Assert.Single(viewer.OverflowItems, IsSessionItem)).IsChecked);

            Assert.True(second.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(first));
            Assert.False(IsMasked(second));
            Assert.Same(entries[0], viewer.CurrentEntry);

            scope.ResetInput(); // The shell calls this on entry to and exit from fullscreen.
            Assert.True(IsMasked(second));
            Assert.False(IsMasked(main));
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(second));
            window.KeyRelease(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            window.KeyPress(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.False(IsMasked(second));
            window.KeyRelease(Key.V, RawInputModifiers.None, PhysicalKey.V, "v");
            Assert.True(IsMasked(second));

            // A provider-restricted strip tile keeps that treatment across a local session pause.
            strip.PreviewTreatment = entry => entry.Key == entries[1].Key ? BooruPreviewTreatment.Blur : BooruPreviewTreatment.Show;
            strip.RefreshPreviewTreatment();
            strip.ToggleLocalPreviewSession();
            Assert.False(IsMasked(first));
            Assert.True(IsMasked(second));
            Assert.False(IsMasked(main));
            Assert.False(strip.LocalPreviewSessionChecked);

            strip.PreviewTreatment = entry => entry.Key == entries[1].Key ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Show;
            strip.RefreshPreviewTreatment();
            Assert.False(strip.IsTileLoaded(1));
            Assert.NotNull(main.Source);
        }
        finally { window.Close(); }
    });

    internal static bool IsMasked(Visual visual) => visual.GetSelfAndVisualDescendants().Any(child => child.Effect is BlurEffect);

    internal static Bitmap Thumbnail() => new WriteableBitmap(new PixelSize(96, 64), new Vector(96, 96));

    internal static GalleryEntry[] Entries(int count)
    {
        ResourceId thread = new("test", "gallery", "1");
        MediaAssetReference[] assets = Enumerable.Range(0, count).Select(i =>
        {
            string name = $"{i}.png";
            return new MediaAssetReference(name, name, "original", name, Path.Combine("fixture", name), i + 1,
                $"{i:x64}", "https://offline.invalid/" + name, name, true);
        }).ToArray();
        MediaAssetSnapshot manifest = new("fixture", MediaManifestStatus.Available, 3, "fixture", assets);
        return assets.Select(asset => new GalleryEntry(new GalleryAssetKey(thread, manifest.Directory, asset.AssetId),
            manifest, asset, null, null, Historical: false, Unassigned: true)).ToArray();
    }

    private static bool IsSessionItem(Control item) => AutomationProperties.GetAutomationId(item) == "mediaPrivacy.session";
}
