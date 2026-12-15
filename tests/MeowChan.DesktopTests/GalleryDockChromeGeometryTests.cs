using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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

// F1 & F4 (dock-concept-fable-2026-12-06):
// - Full-height docked side panel with an aligned resize grip between picture and panel
//   at 1380, 1000, and 800 dip, both with visible and hidden footer.
// - Floating insets on WorkspaceMetrics tokens and breakpoints defined in a single place (GalleryChromePlan).
[Collection("Avalonia global state")]
public sealed class GalleryDockChromeGeometryTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Gap = WorkspaceMetrics.GalleryChromeGap;
    private const double Tolerance = 0.75;

    [Theory]
    [InlineData(1380)]
    [InlineData(1000)]
    public void DockedSidePanelIsFullHeightAndEdgesAlignAtWideAndMediumWidths(double width) => WithViewer(width, 800, (viewer, host) =>
    {
        OpenContextPanel(viewer, host);
        Assert.False(viewer.IsContextOverPicture);

        Border panel = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        GalleryFilmstrip filmstrip = viewer.Filmstrip;

        // 1. Docked footer visible: the picture, dock, info and bottom filmstrip align with the splitter.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        Layout(host);

        double viewerW = viewer.Bounds.Width, viewerH = viewer.Bounds.Height;
        AssertNear(width, viewerW, $"viewer width at {width}");
        AssertNear(800, viewerH, $"viewer height at {width}");

        Rect panelRect = RectIn(panel, viewer);
        Rect viewportRect = RectIn(viewport, viewer);
        Rect chromeRect = RectIn(chrome, viewer);
        Rect infoRect = RectIn(info, viewer);
        Rect filmstripRect = RectIn(filmstrip, viewer);
        Rect splitterRect = RectIn(viewer.PanelSplitter, viewer);

        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(chrome.IsEffectivelyVisible);
        Assert.True(info.IsEffectivelyVisible);
        Assert.True(filmstrip.IsEffectivelyVisible);

        AssertNear(viewerW - Gap, panelRect.Right, $"docked panel right at {width}");
        AssertNear(viewerH - Gap, panelRect.Bottom, $"docked panel bottom at {width}");
        AssertNear(Gap, panelRect.Top, $"docked panel top at {width}");
        AssertNear(GalleryViewer.PanelSplitterWidth, splitterRect.Width, $"splitter width at {width}");
        AssertNear(panelRect.Left, splitterRect.Right, $"splitter right vs panel left at {width}");
        AssertNear(splitterRect.Left, viewportRect.Right, $"viewport right vs splitter at {width}");
        AssertNear(viewportRect.Right, chromeRect.Right, $"dock chrome right flush with picture at {width}");
        AssertNear(Gap, chromeRect.Left, $"dock chrome left at {width}");
        AssertNear(splitterRect.Left, infoRect.Right, $"info right vs splitter at {width}");
        AssertNear(panelRect.Bottom, infoRect.Bottom, $"dock bottom flush with panel bottom at {width}");
        AssertNear(splitterRect.Left, filmstripRect.Right, $"bottom filmstrip right vs splitter at {width}");

        // 2. Overlay footer visible: panel keeps full height and the footer stays in the picture column.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetOverlayHidden(viewer, false, host);
        StackPanel footer = Find<StackPanel>(viewer, "GalleryOverlayFooter");

        Rect overlayPanelVisible = RectIn(panel, viewer);
        Rect overlayChrome = RectIn(chrome, viewer);
        Rect overlayInfo = RectIn(info, viewer);
        Rect overlayFooterRect = RectIn(footer, viewer);

        Assert.True(footer.IsEffectivelyVisible);
        AssertNear(viewerW - Gap, overlayPanelVisible.Right, $"overlay-visible docked panel right at {width}");
        AssertNear(viewerH - Gap, overlayPanelVisible.Bottom, $"overlay-visible docked panel bottom at {width}");
        AssertNear(overlayPanelVisible.Left - GalleryViewer.PanelSplitterWidth, overlayChrome.Right, $"overlay chrome right vs splitter at {width}");
        AssertNear(overlayPanelVisible.Bottom, overlayInfo.Bottom, $"overlay footer bottom flush with panel bottom at {width}");
        Assert.True(overlayFooterRect.Right <= overlayPanelVisible.Left + Tolerance,
            $"Overlay footer ({overlayFooterRect.Right:0.##}) must not overlap docked panel ({overlayPanelVisible.Left:0.##}).");

        // 3. Overlay footer hidden: docked panel bounds stay completely unchanged.
        SetOverlayHidden(viewer, true, host);
        Assert.False(footer.IsEffectivelyVisible);

        Rect overlayPanelHidden = RectIn(panel, viewer);
        Rect hiddenViewportRect = RectIn(viewport, viewer);

        AssertNear(overlayPanelVisible.Left, overlayPanelHidden.Left, $"panel left invariant when footer hides at {width}");
        AssertNear(overlayPanelVisible.Top, overlayPanelHidden.Top, $"panel top invariant when footer hides at {width}");
        AssertNear(overlayPanelVisible.Right, overlayPanelHidden.Right, $"panel right invariant when footer hides at {width}");
        AssertNear(overlayPanelVisible.Bottom, overlayPanelHidden.Bottom, $"panel bottom invariant when footer hides at {width}");
        AssertNear(overlayPanelHidden.Left - GalleryViewer.PanelSplitterWidth, hiddenViewportRect.Right, $"viewport right vs splitter when footer hides at {width}");
    });

    [Fact]
    public void NarrowViewerOverlaysPanelWithFlushRightEdgeAndSharedFooterGapAt800Dip() => WithViewer(800, 800, (viewer, host) =>
    {
        OpenContextPanel(viewer, host);
        Assert.True(viewer.IsContextOverPicture);

        Border panel = Find<Border>(viewer, "GalleryContext");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        StackPanel dock = Find<StackPanel>(viewer, "GalleryDock");

        // 1. Docked footer visible at 800 dip: right edges flush at W - Gap; panel clears dock by Gap.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        Layout(host);

        double viewerW = viewer.Bounds.Width, viewerH = viewer.Bounds.Height;
        AssertNear(800, viewerW, "narrow viewer width");
        AssertNear(800, viewerH, "narrow viewer height");

        Rect dockedPanel = RectIn(panel, viewer);
        Rect dockedChrome = RectIn(chrome, viewer);
        Rect dockedInfo = RectIn(info, viewer);
        Rect dockRect = RectIn(dock, viewer);

        Assert.True(panel.IsEffectivelyVisible);
        Assert.True(dock.IsEffectivelyVisible);
        AssertNear(viewerW - Gap, dockedPanel.Right, "narrow overlaid panel right (docked footer)");
        AssertNear(viewerW - Gap, dockedChrome.Right, "narrow dock chrome right");
        AssertNear(viewerW - Gap, dockedInfo.Right, "narrow dock info right");
        AssertNear(dockedChrome.Right, dockedPanel.Right, "narrow panel right flush with dock right");
        AssertNear(dockRect.Top - Gap, dockedPanel.Bottom, "narrow panel bottom clears docked footer by Gap");

        // 2. Overlay footer visible at 800 dip: right edges flush at W - Gap; panel clears overlay footer by Gap.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetOverlayHidden(viewer, false, host);
        StackPanel footer = Find<StackPanel>(viewer, "GalleryOverlayFooter");

        Rect overPanelVisible = RectIn(panel, viewer);
        Rect overChrome = RectIn(chrome, viewer);
        Rect overFooter = RectIn(footer, viewer);

        Assert.True(footer.IsEffectivelyVisible);
        AssertNear(viewerW - Gap, overPanelVisible.Right, "narrow overlaid panel right (overlay footer visible)");
        AssertNear(overChrome.Right, overPanelVisible.Right, "narrow panel right flush with overlay footer");
        AssertNear(overFooter.Top - Gap, overPanelVisible.Bottom, "narrow panel bottom clears overlay footer by Gap");

        // 3. Overlay footer hidden at 800 dip: panel extends down to H - Gap.
        SetOverlayHidden(viewer, true, host);
        Assert.False(footer.IsEffectivelyVisible);

        Rect overPanelHidden = RectIn(panel, viewer);
        AssertNear(viewerW - Gap, overPanelHidden.Right, "narrow overlaid panel right (overlay footer hidden)");
        AssertNear(viewerH - Gap, overPanelHidden.Bottom, "narrow overlaid panel bottom (overlay footer hidden)");
    });

    [Fact]
    public void ClosingDockedPanelReleasesColumnSpacingSoPictureAndDockSpanFullWidth() => WithViewer(1380, 800, (viewer, host) =>
    {
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        OpenContextPanel(viewer, host);
        Invoke(viewer, "SetContextOpen", false, false, false);
        Layout(host);

        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");

        AssertNear(1380, RectIn(viewport, viewer).Right, "viewport spans full width when panel is closed");
        AssertNear(1380 - Gap, RectIn(chrome, viewer).Right, "dock chrome right returns to outer Gap when panel is closed");
        AssertNear(1380 - Gap, RectIn(info, viewer).Right, "dock info right returns to outer Gap when panel is closed");
    });

    [Fact]
    public void BreakpointsHaveASingleOwnerAndFloatingInsetsUseWorkspaceMetricsTokens()
    {
        Assert.Equal(1100, GalleryChromePlan.CompactWidth);
        Assert.Equal(900, GalleryChromePlan.NarrowWidth);
        Assert.Equal(420, GalleryChromePlan.FilmstripMinimumHeight);

        Assert.Equal(GalleryChromePlan.CompactWidth, GalleryViewer.CompactToolbarWidth);
        Assert.Equal(GalleryChromePlan.NarrowWidth, GalleryViewer.CompactPostWidth);
        Assert.Equal(GalleryChromePlan.FilmstripMinimumHeight, GalleryViewer.FilmstripMinimumHeight);

        Assert.Equal(8, WorkspaceMetrics.GalleryChromeGap);
        Assert.Equal(12, WorkspaceMetrics.GalleryFloatingInset);
        Assert.Equal(4, WorkspaceMetrics.GalleryEdgeHandleInset);
        Assert.Equal(WorkspaceMetrics.GalleryChromeGap, GalleryFilmstripPlan.DockMargin);
        Assert.Equal(WorkspaceMetrics.GalleryFloatingInset, GalleryFilmstripPlan.PictureMargin);
        Assert.Equal(WorkspaceMetrics.GalleryFloatingInset, GalleryBackLabel.EdgeMargin);
        Assert.Equal(WorkspaceMetrics.GalleryChromeGap, GalleryViewer.StarGap);

        string overflow = ReadSource("Desktop/GalleryViewer.Overflow.cs");
        string filmstrip = ReadSource("Desktop/GalleryViewer.Filmstrip.cs");
        Assert.Contains("CompactToolbarWidth = GalleryChromePlan.CompactWidth;", overflow);
        Assert.Contains("CompactPostWidth = GalleryChromePlan.NarrowWidth;", overflow);
        Assert.Contains("FilmstripMinimumHeight = GalleryChromePlan.FilmstripMinimumHeight;", filmstrip);
        Assert.DoesNotMatch(@"CompactToolbarWidth\s*=\s*1100", overflow);
        Assert.DoesNotMatch(@"CompactPostWidth\s*=\s*900", overflow);
        Assert.DoesNotMatch(@"FilmstripMinimumHeight\s*=\s*420", filmstrip);
    }

    private static void OpenContextPanel(GalleryViewer viewer, Window host)
    {
        Invoke(viewer, "SetContextOpen", true, false, false);
        Layout(host);
    }

    private static void SetOverlayHidden(GalleryViewer viewer, bool hidden, Window host)
    {
        Field("_overlayHidden").SetValue(viewer, hidden);
        StackPanel footer = (StackPanel)Field("_overlayFooter").GetValue(viewer)!;
        footer.IsVisible = !hidden;
        footer.IsHitTestVisible = !hidden;
        Invoke(viewer, "UpdateEdgeIndicators");
        Invoke(viewer, "LayoutContextPlacement");
        Layout(host);
    }

    private static void WithViewer(double width, double height, Action<GalleryViewer, Window> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        BooruComponentDispatcher.Wait(Exercise());

        async Task<bool> Exercise()
        {
            string directory = TemporaryWorkspacePaths.CreateDirectory("gallery-dock-chrome-geom-");
            try
            {
                await using var viewer = new GalleryViewer();
                viewer.ApplyWorkView(WorkView.Advanced);
                viewer.ConfigureFilmstrip(enabled: true, height: 56, preload: 2);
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
        using SKBitmap bitmap = new(640, 360);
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

    private static Rect RectIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void AssertNear(double expected, double actual, string label) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance, $"{label}: expected {expected:0.##}, actual {actual:0.##}.");

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static FieldInfo Field(string name) => typeof(GalleryViewer).GetField(name, Private)!;
    private static void Invoke(GalleryViewer viewer, string method, params object[] args) =>
        typeof(GalleryViewer).GetMethod(method, Private)!.Invoke(viewer, args);

    private static string ReadSource(string relative, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../..", relative)));
}
