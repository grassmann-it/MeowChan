using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Testing;
using SkiaSharp;

namespace MeowChan.DesktopTests;

// F3 (dock-concept-fable-2026-12-06):
// - One shared dock button class with the input height, including the main half of the slideshow split button.
// - Unified layer close button (PanelCloseButton + bar-flat) across side panel and shortcut help.
[Collection("Avalonia global state")]
public sealed class GalleryDockButtonUnificationTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Thickness ExpectedDockPadding = new(8, 0);

    [Theory]
    [InlineData(1380)]
    [InlineData(1000)]
    public void AllDockActionButtonsShareOneClassHeightAndPadding(double width) => WithViewer(width, 800, (viewer, host) =>
    {
        string[] wideOnly = ["GalleryLayoutButton", "GalleryTags", "GallerySlideshowToggle"];
        string[] alwaysOnBar = ["GalleryModeView", "GalleryModeTag", "GalleryFit", "GalleryActual",
            "GalleryToggleContext", "GalleryMore"];
        string[] expectedVisible = width >= GalleryChromePlan.CompactWidth
            ? [.. alwaysOnBar, .. wideOnly]
            : alwaysOnBar;

        foreach (string name in expectedVisible)
        {
            Button button = FindVisual<Button>(viewer, name);
            Assert.True(button.IsEffectivelyVisible, $"{name} should be visible at {width} dip");
            Assert.Contains("gallery-toolbar-action", button.Classes);
            Assert.DoesNotContain("media-control", button.Classes);
            Thickness padding = name == "GallerySlideshowToggle"
                ? Assert.IsType<Thickness>(button.FindResource(button.ActualThemeVariant, "Workspace.Inset.SplitMain"))
                : ExpectedDockPadding;
            Assert.Equal(padding, button.Padding);
            Assert.InRange(button.Bounds.Height, 31.5, 32.5);
        }

        Assert.False(FindLogical<Button>(viewer, "GalleryFavorite").IsEffectivelyVisible);
        if (width == 1380)
        {
            foreach (string name in new[] { "GalleryFit", "GalleryActual", "GalleryToggleContext" })
                Assert.True(Assert.IsType<GalleryToolbarActionContent>(FindVisual<Button>(viewer, name).Content).ShowLabel);
            Assert.IsType<string>(viewer.ModeViewButton.Content);
            Assert.IsType<string>(viewer.ModeTagButton.Content);
        }
        Button favorite = Assert.Single(viewer.OverflowItems, button =>
            button.Tag is GalleryViewer.OverflowItem { Id: "favorites.toggle" });
        Assert.True(favorite.IsVisible && favorite.IsEnabled);

        // Tagging strip buttons live in the same dock and share gallery-toolbar-action (32 high, 8,0 padding).
        viewer.TaggingStrip.IsVisible = true;
        Grid previousTagsRow = FindLogical<Grid>(viewer, "GalleryFocusPreviousTags");
        previousTagsRow.IsVisible = true;
        Layout(host);

        foreach (string name in new[] { "GalleryTaggingBack", "GalleryTaggingSkip", "GalleryTaggingFavorite",
            "GalleryTaggingStamp", "GalleryTaggingDone", "GalleryFocusCopyPreviousTags" })
        {
            Button button = FindVisual<Button>(viewer, name);
            Assert.True(button.IsEffectivelyVisible, $"{name} should be visible when tagging strip is shown");
            Assert.Contains("gallery-toolbar-action", button.Classes);
            Assert.DoesNotContain("media-control", button.Classes);
            Assert.Equal(ExpectedDockPadding, button.Padding);
            Assert.InRange(button.Bounds.Height, 31.5, 32.5);
        }
        Assert.Contains("primary", viewer.TaggingDoneButton.Classes);

        // Icon-only square controls in the dock remain 32 dip high without media-control.
        foreach (string name in width >= GalleryChromePlan.CompactWidth
            ? new[] { "GalleryPrevious", "GalleryNext", "GalleryToolsToggle" } : ["GalleryPrevious", "GalleryNext"])
        {
            Button button = FindVisual<Button>(viewer, name);
            Assert.True(button.IsEffectivelyVisible, $"{name} should be visible");
            Assert.Contains("icon-only", button.Classes);
            Assert.DoesNotContain("media-control", button.Classes);
            Assert.InRange(button.Bounds.Height, 31.5, 32.5);
        }
        ToggleButton gifPlayPause = FindLogical<ToggleButton>(viewer, "GalleryGifPlayPause");
        Assert.Contains("icon-square", gifPlayPause.Classes);
        Assert.Equal(WorkspaceMetrics.InputHeight, gifPlayPause.Width);
        Assert.Equal(WorkspaceMetrics.InputHeight, gifPlayPause.Height);
        Assert.DoesNotContain("media-control", gifPlayPause.Classes);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheGalleryToolsToggleUsesTheSameForegroundForBothEyeIcons(bool dark) => WithViewer(1380, 800, (viewer, host) =>
    {
        host.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Layout(host);
        ToggleButton toggle = FindVisual<ToggleButton>(viewer, "GalleryToolsToggle");
        Button back = FindLogical<Button>(viewer, "GalleryClose");
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(back.FindResource(back.ActualThemeVariant, "Workspace.MediaOverlayScrim")).Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(back.Background).Color);
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(back.FindResource(back.ActualThemeVariant, "Workspace.OnMediaOverlayScrim")).Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(back.Foreground).Color);
        Assert.True(toggle.TryFindResource("Workspace.Text", toggle.ActualThemeVariant, out object? text));
        Color foreground = Assert.IsAssignableFrom<ISolidColorBrush>(text).Color;
        AssertEye("eye-off");

        ContextGestures.Click(toggle);
        host.MouseMove(new Point(host.ClientSize.Width / 2, host.ClientSize.Height / 2));
        Layout(host);
        Assert.True(toggle.IsChecked);
        Assert.False(toggle.IsPointerOver);
        AssertEye("eye");

        void AssertEye(string key)
        {
            Border icon = Assert.IsType<Border>(toggle.Content);
            Assert.True(icon.IsEffectivelyVisible);
            Assert.NotNull(Assert.IsType<ImageBrush>(icon.OpacityMask).Source);
            Assert.Equal(key, MenuIcons.KeyOf(icon));
            Assert.Equal(foreground, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Background).Color);
        }
    });

    [Fact]
    public void SidePanelAndHelpCloseButtonsUseUnifiedPanelCloseButtonWithBarFlat() => WithViewer(1380, 800, (viewer, host) =>
    {
        Invoke(viewer, "SetContextOpen", true, false, false);
        Invoke(viewer, "SetHelp", true, false);
        Layout(host);

        PanelCloseButton sideClose = Assert.IsType<PanelCloseButton>(FindVisual<Button>(viewer, "GalleryReturnImage"));
        PanelCloseButton helpClose = Assert.IsType<PanelCloseButton>(FindVisual<Button>(viewer, "GalleryHelpClose"));

        foreach (PanelCloseButton close in new[] { sideClose, helpClose })
        {
            Assert.True(close.IsEffectivelyVisible, $"{close.Name} should be visible");
            Assert.Contains("bar-flat", close.Classes);
            Assert.Contains("icon-square", close.Classes);
            Assert.DoesNotContain("command-icon", close.Classes);
            Assert.Equal(new Thickness(0), close.Padding);
            double size = close == sideClose
                ? Assert.IsType<double>(close.FindResource(close.ActualThemeVariant, WorkspaceTokens.SizeInput))
                : PanelCloseButton.Size;
            Assert.Equal(size, close.Bounds.Width, 0.5);
            Assert.Equal(size, close.Bounds.Height, 0.5);
            Assert.Contains("panel-close", close.Classes);
        }

        string viewerSource = ReadSource("Desktop/GalleryViewer.cs");
        Assert.DoesNotContain("CloseLayerButton(", viewerSource);
        Assert.DoesNotContain("RefreshCloseLayerButton(", viewerSource);
    });

    [Fact]
    public void GalleryToolbarActionStyleDefinesControlHeightAndSharedPadding()
    {
        XNamespace a = "https://github.com/avaloniaui";
        XDocument doc = XDocument.Parse(ReadSource("Desktop/WorkspaceStyles.axaml"));
        XElement style = Assert.Single(doc.Root!.Elements(a + "Style"),
            element => (string?)element.Attribute("Selector") == "Button.gallery-toolbar-action, ToggleButton.gallery-toolbar-action");

        string? ValueOf(string property) => (string?)style.Elements(a + "Setter")
            .Single(setter => (string?)setter.Attribute("Property") == property).Attribute("Value");

        Assert.Equal("{DynamicResource Workspace.Size.Input}", ValueOf("MinWidth"));
        Assert.Equal("{DynamicResource Workspace.Size.Input}", ValueOf("Height"));
        Assert.Equal("{DynamicResource Workspace.Size.Input}", ValueOf("MinHeight"));
        Assert.Equal("8,0", ValueOf("Padding"));
        Assert.Equal("Center", ValueOf("VerticalAlignment"));
    }

    private static void WithViewer(double width, double height, Action<GalleryViewer, Window> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            string directory = TemporaryWorkspacePaths.CreateDirectory("gallery-dock-buttons-");
            try
            {
                await using var viewer = new GalleryViewer();
                viewer.ApplyWorkView(WorkView.Advanced);
                viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
                viewer.SetPosition("1 / 2", false, true);
                Window host = new() { Width = width, Height = height, Content = viewer, Classes = { MotionPolicy.OffClass } };
                try
                {
                    host.Show();
                    host.PlatformImpl!.Activated?.Invoke();
                    Layout(host);
                    GalleryEntry first = ImageEntry(directory, "first.png", "first");
                    GalleryEntry second = ImageEntry(directory, "second.png", "second");
                    await viewer.ShowAsync(first, [first, second], 1, CancellationToken.None);
                    Layout(host);
                    test(viewer, host);
                }
                finally { host.Close(); }
            }
            finally { Directory.Delete(directory, recursive: true); }
            return true;
        }
    });

    private static GalleryEntry ImageEntry(string directory, string name, string assetId)
    {
        using SKBitmap bitmap = new(320, 180);
        bitmap.Erase(SKColors.SteelBlue);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        byte[] bytes = png.ToArray();
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new(assetId, assetId, "original", name, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), "", name, true);
        MediaAssetSnapshot manifest = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "g", "42"), directory, asset.AssetId), manifest, asset, null, null, false, false);
    }

    private static void Layout(Window host)
    {
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        host.UpdateLayout();
    }

    private static T FindVisual<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static T FindLogical<T>(Control root, string name) where T : Control =>
        Assert.Single(((ILogical)root).GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static void Invoke(GalleryViewer viewer, string method, params object[] args) =>
        typeof(GalleryViewer).GetMethod(method, Private)!.Invoke(viewer, args);

    private static string ReadSource(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative)));
}
