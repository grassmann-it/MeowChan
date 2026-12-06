using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-08 layout &amp; geometry contract for the gallery bottom dock:
/// - Width rules at 899/900, 999/1000, 1279/1280 DIP (gallery width before inspector deduction decides
///   pinning, while the dock frame itself stays strictly inside the left column).
/// - Standard window matrix (1920x1080, 1280x720, 800x600) with inspector closed/open and wish widths
///   280/320/480 DIP, preserving the 300 DIP horizontal image floor and >= 4 compact post rows at 1280x720.
/// - Height floor GalleryMinPictureHeight (160/240/480 DIP) and the concrete 359 vs 360 DIP budget boundary.
/// - Wide -> narrow -> wide resize invariance without mutating the remembered wish height.
/// - F1 full-height docked inspector and flush info-footer invariants preserved alongside the bottom dock.
/// </summary>
[Collection("Avalonia global state")]
public sealed class GalleryBottomDockLayoutTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Gap = WorkspaceMetrics.GalleryChromeGap;
    private const double Tolerance = 0.75;
    private static readonly ResourceId ThreadId = new("4chan", "g", "8100");

    [Fact]
    public void ConcreteHeightFloorBoundarySplitsAt359OverlayVersus360Pinned()
    {
        BottomDockLimits defaults = BottomDockLimits.Default;
        Assert.Equal(240, BottomDockPlan.MinMainHeight);
        Assert.Equal(120, defaults.MinHeight);
        Assert.Equal(70, defaults.MaxHeightPercent);

        BottomDockFitContext gallery = GalleryBottomDockLayout.Resolve(1280, 240,
            overlayFooterHeight: 40, topFilmstripHeight: 0, inlineTransportHeight: 0, nativeVideo: false);
        BottomDockPlan below = BottomDockPlan.Fit(new Size(952, 399),
            new DockWish(DockMode.Pinned, 280), defaults, overlayOpen: true, context: gallery);
        Assert.False(below.CanPinHalf);
        Assert.True(below.IsOverlay);
        Assert.Equal(DockMode.AutoHide, below.Placement.Mode);

        BottomDockPlan atFloor = BottomDockPlan.Fit(new Size(952, 400),
            new DockWish(DockMode.Pinned, 280), defaults, context: gallery);
        Assert.True(atFloor.CanPinHalf);
        Assert.True(atFloor.IsPinned);
        Assert.Equal(DockMode.Pinned, atFloor.Placement.Mode);
        Assert.Equal(120, atFloor.Placement.Extent);
        Assert.Equal(240, atFloor.MainHeight - gallery.ReservedChromeHeight);
    }

    [Theory]
    [InlineData(899, true, false)]
    [InlineData(900, false, false)]
    [InlineData(999, false, false)]
    [InlineData(1000, false, true)]
    [InlineData(1279, false, true)]
    [InlineData(1280, false, true)]
    public void GalleryWidthBreakpointsSeparateInspectorAt900AndDockPinningAt1000Dip(
        int width, bool expectInspectorOverlay, bool expectDockPinned) => WithGalleryShell(width, 820, new Config(),
        async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: true);
            Assert.Equal(expectInspectorOverlay, viewer.IsContextOverPicture);

            Border panel = Find<Border>(viewer, "GalleryContext");
            Border dockFrame = Find<Border>(dock, "BottomDockFrame");
            BottomDockTab posts = FindTab(dock, "post");

            dock.Open(posts.Id, focusDock: true);
            Settle(main);

            if (expectDockPinned)
            {
                Assert.True(dock.Plan.IsPinned, $"Width {width} DIP must pin the gallery bottom dock.");
                Assert.True(dock.Plan.CanPinHalf);
                Assert.True(panel.IsEffectivelyVisible, $"Width {width} DIP must keep the docked inspector visible.");
                AssertDockInsideLeftColumn(viewer, dockFrame, panel, $"width {width}");
            }
            else
            {
                Assert.False(dock.Plan.CanPinHalf, $"Width {width} DIP must not pin half.");
                Assert.True(dock.Plan.IsOverlay, $"Width {width} DIP must open as transient overlay.");
                if (!expectInspectorOverlay)
                {
                    // 900..999 DIP: docked right inspector stays open and non-overlapping alongside the left-column dock overlay.
                    Assert.True(panel.IsEffectivelyVisible, $"Width {width} DIP must keep the docked inspector usable.");
                    AssertDockInsideLeftColumn(viewer, dockFrame, panel, $"width {width} overlay");
                }
                else
                {
                    // < 900 DIP: at most one transient overlay at a time.
                    Assert.False(panel.IsEffectivelyVisible, $"Width {width} DIP must dismiss the right overlay when dock overlay opens.");
                }
            }
        });

    [Fact]
    public void Wide1920StartsOnRailAndOpensHalfAt280DipWithAllInspectorWidths() => WithGalleryShell(1920, 1080, new Config(),
        async (main, viewer, dock) =>
        {
            Assert.True(dock.Plan.IsRail);
            Assert.Equal(BottomDockPlan.RailHeight, dock.Plan.ReservedHeight);

            Border panel = Find<Border>(viewer, "GalleryContext");
            Grid viewport = Find<Grid>(viewer, "GalleryViewport");
            Border info = Find<Border>(viewer, "GalleryOverlayInfo");
            Border dockFrame = Find<Border>(dock, "BottomDockFrame");
            BottomDockTab posts = FindTab(dock, "post");

            // Inspector closed: dock pins at 280 DIP and spans full viewer width.
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(posts.Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned);
            AssertNear(280, dock.Plan.Placement.Extent, "1920x1080 default half extent");

            // Inspector open across wish widths 280 / 320 / 480 DIP.
            await SetInspectorOpenAsync(main, viewer, open: true);
            foreach (double panelWidth in new[] { 280d, 320d, 480d })
            {
                viewer.PanelWidth = panelWidth;
                Settle(main);
                Assert.False(viewer.IsContextOverPicture);
                Assert.True(dock.Plan.IsPinned);
                AssertNear(280, dock.Plan.Placement.Extent, $"1920x1080 half extent with panel {panelWidth}");
                AssertDockInsideLeftColumn(viewer, dockFrame, panel, $"1920x1080 panel {panelWidth}");
                Assert.True(viewport.Bounds.Width >= 300 - Tolerance,
                    $"Horizontal image floor breached at 1920x1080 with panel {panelWidth}: {viewport.Bounds.Width:0.##}.");
                AssertNear(RectIn(panel, viewer).Bottom, RectIn(info, viewer).Bottom,
                    $"1920x1080 info bottom flush with panel {panelWidth}");
            }
        });

    [Fact]
    public void Standard1280x720PinsInLeftColumnAcrossInspectorWidthsWithAtLeastFourPostRows() =>
        WithGalleryShell(1280, 720, new Config(), async (main, viewer, dock) =>
        {
            Border panel = Find<Border>(viewer, "GalleryContext");
            Grid viewport = Find<Grid>(viewer, "GalleryViewport");
            Border dockFrame = Find<Border>(dock, "BottomDockFrame");
            Border dockBody = Find<Border>(dock, "BottomDockBody");
            BottomDockTab posts = FindTab(dock, "post");

            // Closed inspector.
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(posts.Id, focusDock: true);
            Settle(main);
            Assert.True(dock.Plan.IsPinned);
            Assert.InRange(dock.Plan.Placement.Extent, 240 - Tolerance, 280 + Tolerance);
            Assert.True(viewport.Bounds.Height >= 240 - Tolerance,
                $"1280x720 picture height without inspector dropped below 240 DIP: {viewport.Bounds.Height:0.##}.");

            // Open inspector with default 320 DIP wish width: left column <= 952 DIP, yet gallery width 1280 >= 1000 allows pinning.
            await SetInspectorOpenAsync(main, viewer, open: true);
            foreach (double panelWidth in new[] { 280d, 320d, 480d })
            {
                viewer.PanelWidth = panelWidth;
                Settle(main);
                Assert.False(viewer.IsContextOverPicture);
                Assert.True(dock.Plan.IsPinned, $"1280x720 must stay pinned with inspector width {panelWidth}.");
                AssertDockInsideLeftColumn(viewer, dockFrame, panel, $"1280x720 panel {panelWidth}");
                Assert.True(viewport.Bounds.Width >= 300 - Tolerance,
                    $"Horizontal image floor breached at 1280x720 with panel {panelWidth}: {viewport.Bounds.Width:0.##}.");
                Assert.True(viewport.Bounds.Height >= 240 - Tolerance,
                    $"Picture height dropped below 240 DIP at 1280x720 with panel {panelWidth}: {viewport.Bounds.Height:0.##}.");
            }

            // Default 320 DIP inspector acceptance target: 240-280 DIP dock height and >= 4 fully visible compact post rows.
            viewer.PanelWidth = Config.GalleryPanelWidthDefault;
            Settle(main);
            Assert.InRange(dock.Plan.Placement.Extent, 240 - Tolerance, 280 + Tolerance);
            await BooruTestSupport.WaitAsync(() => CountFullyVisibleRows(dockBody) >= 4,
                "at least four fully visible compact post rows at 1280x720");
            Assert.True(CountFullyVisibleRows(dockBody) >= 4);
        });

    [Fact]
    public void GalleryMinPictureHeightControlsPinVersusOverlayAcross160And240And480()
    {
        // Tight height above MainWindow.MinHeight (520 DIP) with dock min 200 DIP:
        // net left budget H is ~384..404 DIP, so 160 DIP picture floor pins (H - 160 >= 200)
        // while 240 DIP picture floor forces overlay (H - 240 < 200).
        WithGalleryShell(1280, 520, new Config
        {
            BottomDockMinHeight = 200,
            BottomDockDefaultHeight = 280,
            GalleryMinPictureHeight = 160
        }, async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned, "GalleryMinPictureHeight=160 should allow pinning at 1280x520 (min dock 200).");
            Grid viewport = Find<Grid>(viewer, "GalleryViewport");
            Assert.True(viewport.Bounds.Height >= 160 - Tolerance,
                $"Picture height {viewport.Bounds.Height:0.##} violated GalleryMinPictureHeight=160.");
        });

        WithGalleryShell(1280, 520, new Config
        {
            BottomDockMinHeight = 200,
            BottomDockDefaultHeight = 280,
            GalleryMinPictureHeight = 240
        }, async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);
            Assert.False(dock.Plan.CanPinHalf, "GalleryMinPictureHeight=240 must refuse pinning at 1280x520 (min dock 200).");
            Assert.True(dock.Plan.IsOverlay, "GalleryMinPictureHeight=240 must open as overlay at 1280x520 (min dock 200).");
        });

        // Medium height (620 DIP) with default dock min 120 DIP: 240 DIP pins half, 480 DIP forces overlay.
        WithGalleryShell(1280, 620, new Config { GalleryMinPictureHeight = 240 }, async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned, "GalleryMinPictureHeight=240 should pin at 1280x620.");
            Grid viewport = Find<Grid>(viewer, "GalleryViewport");
            Assert.True(viewport.Bounds.Height >= 240 - Tolerance,
                $"Picture height {viewport.Bounds.Height:0.##} violated GalleryMinPictureHeight=240.");
        });

        WithGalleryShell(1280, 620, new Config { GalleryMinPictureHeight = 480 }, async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);
            Assert.False(dock.Plan.CanPinHalf, "GalleryMinPictureHeight=480 must refuse pinning at 1280x620.");
            Assert.True(dock.Plan.IsOverlay, "GalleryMinPictureHeight=480 must fall back to overlay at 1280x620.");
        });

        // Tall window (850 DIP): 480 DIP picture floor allows pinning while protecting >= 480 DIP picture height.
        WithGalleryShell(1280, 850, new Config { GalleryMinPictureHeight = 480 }, async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: false);
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned, "GalleryMinPictureHeight=480 should pin at 1280x850.");
            Grid viewport = Find<Grid>(viewer, "GalleryViewport");
            Assert.True(viewport.Bounds.Height >= 480 - Tolerance,
                $"Picture height {viewport.Bounds.Height:0.##} violated GalleryMinPictureHeight=480.");
        });
    }

    [Fact]
    public void WideToNarrowToWideResizeNeverOverwritesRememberedWishHeight() => WithGalleryShell(1920, 1080, new Config(),
        async (main, viewer, dock) =>
        {
            BottomDockTab posts = FindTab(dock, "post");
            dock.SetWish(new DockWish(DockMode.Pinned, 344));
            dock.Open(posts.Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned);
            AssertNear(344, dock.Plan.Placement.Extent, "initial 1920x1080 wish extent");

            // Narrow down to 800x600: dock leaves pinned mode without mutating stored wish extent.
            Resize(main, 800, 600);
            Assert.Equal(344, dock.Wish.Extent);
            Assert.False(dock.Plan.CanPinHalf);

            // Open as transient overlay at 800x600: still does not mutate stored wish extent.
            dock.Open(posts.Id, focusDock: true);
            Settle(main);
            Assert.True(dock.Plan.IsOverlay);
            Assert.Equal(344, dock.Wish.Extent);

            // Return to 1920x1080: exact wish height 344 DIP is restored.
            Resize(main, 1920, 1080);
            dock.Open(posts.Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned);
            Assert.Equal(344, dock.Wish.Extent);
            AssertNear(344, dock.Plan.Placement.Extent, "restored 1920x1080 wish extent");
        });

    [Theory]
    [InlineData(1380)]
    [InlineData(1000)]
    public void F1FullHeightInspectorAndFlushFooterSurviveWithBottomDockOpenAndFooterHidden(int width) =>
        WithGalleryShell(width, 800, new Config(), async (main, viewer, dock) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: true);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
            dock.Open(FindTab(dock, "post").Id, focusDock: false);
            Settle(main);

            Border panel = Find<Border>(viewer, "GalleryContext");
            Border info = Find<Border>(viewer, "GalleryOverlayInfo");
            Border dockFrame = Find<Border>(dock, "BottomDockFrame");

            Rect panelDocked = RectIn(panel, viewer);
            AssertNear(Gap, panelDocked.Top, $"F1 panel top at {width}");
            AssertNear(viewer.Bounds.Width - Gap, panelDocked.Right, $"F1 panel right at {width}");
            AssertNear(viewer.Bounds.Height - Gap, panelDocked.Bottom, $"F1 panel bottom at {width}");
            AssertNear(panelDocked.Bottom, RectIn(info, viewer).Bottom, $"F1 info bottom flush at {width}");
            AssertDockInsideLeftColumn(viewer, dockFrame, panel, $"F1 dock open at {width}");

            // Overlay footer visible -> hidden leaves docked inspector geometry completely invariant.
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
            SetOverlayHidden(viewer, hidden: false, main);
            Rect panelFooterVisible = RectIn(panel, viewer);
            SetOverlayHidden(viewer, hidden: true, main);
            Rect panelFooterHidden = RectIn(panel, viewer);

            AssertNear(panelFooterVisible.Left, panelFooterHidden.Left, $"F1 panel left invariant at {width}");
            AssertNear(panelFooterVisible.Top, panelFooterHidden.Top, $"F1 panel top invariant at {width}");
            AssertNear(panelFooterVisible.Right, panelFooterHidden.Right, $"F1 panel right invariant at {width}");
            AssertNear(panelFooterVisible.Bottom, panelFooterHidden.Bottom, $"F1 panel bottom invariant at {width}");
        });

    private static void WithGalleryShell(int width, int height, Config initialConfig,
        Func<MainWindow, GalleryViewer, BottomDockHost, Task> exercise) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            using TempDirectory profile = new();
            initialConfig.DownloadPath = Path.Combine(profile.Path, "media");
            initialConfig.FirstRunSetupVersion = 1;
            initialConfig.Language = "en";
            initialConfig.WorkspaceMode = "Advanced";
            initialConfig.DownloadsPaused = true;
            initialConfig.SaveUrlsOnExit = false;
            initialConfig.SaveConfig(profile.Path);

            await SeedThreadAsync(profile.Path);

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow main = new(session)
            {
                Width = width,
                Height = height,
                Classes = { MotionPolicy.OffClass }
            };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask;
            Settle(main);

            await main.OpenGalleryAsync(ThreadId);
            ContentControl galleryHost = main.FindControl<ContentControl>("GalleryHost")!;
            await BooruTestSupport.WaitAsync(() => galleryHost.Content is GalleryViewer, "gallery viewer");
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count >= 2, "seeded gallery entries");
            Settle(main);

            BottomDockHost dock = Assert.Single(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            await exercise(main, viewer, dock);
        });

    private static async Task SeedThreadAsync(string profile)
    {
        string media = Path.Combine(profile, "GalleryBottomDockLayoutFixture");
        Directory.CreateDirectory(media);

        byte[] firstPng = CreatePng(640, 360, SKColors.SteelBlue);
        byte[] secondPng = CreatePng(640, 360, SKColors.SeaGreen);
        await File.WriteAllBytesAsync(Path.Combine(media, "first.png"), firstPng);
        await File.WriteAllBytesAsync(Path.Combine(media, "second.png"), secondPng);

        Dictionary<string, object> entries = new();
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();

        CapturedAttachment Attach(string postId, string id, string name, byte[] bytes)
        {
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string md5 = Convert.ToBase64String(MD5.HashData(bytes));
            MediaProviderMetadata provider = new(id, "original", "https://offline.invalid/" + name,
                name, bytes.Length, md5, sha256);
            MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
            string revision = MediaRevisionKeys.CreateAttachmentKey(ThreadId, postId, 0, provider);
            string assetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new[] { name, id, name, sha256 })))).ToLowerInvariant();
            object entry = new
            {
                MediaIdentifier = id, Variant = provider.Variant, SourceUrl = provider.Url,
                FileName = name, Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = name
            };
            entries[name] = entry;
            assets[assetId] = new { RequestedFileName = name, Entry = entry };
            bindings[revision] = new(new(ThreadId, postId, 0, revision),
                MediaRevisionKeys.CreateAcquisitionKey(ThreadId, provider), assetId, provider, actual,
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
            return new(0, id, provider.Variant, provider.Url, name, ExpectedSize: bytes.Length, ExpectedMd5: md5)
            {
                ExpectedSha256 = sha256, AttachmentRevisionKey = revision
            };
        }

        CapturedAttachment a1 = Attach("8100", "m1", "first.png", firstPng);
        CapturedAttachment a2 = Attach("8101", "m2", "second.png", secondPng);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        List<CapturedPost> posts =
        [
            new CapturedPost("8100", 0, PostFieldPresence.All, Author: "Anonymous", Subject: "Layout Thread",
                Html: "<p>First archived post with image.</p>", Attachments: [a1]),
            new CapturedPost("8101", 1, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Second archived post with image.</p>", Attachments: [a2]),
            new CapturedPost("8102", 2, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Third post excerpt.</p>"),
            new CapturedPost("8103", 3, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fourth post excerpt.</p>"),
            new CapturedPost("8104", 4, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fifth post excerpt.</p>"),
            new CapturedPost("8105", 5, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Sixth post excerpt.</p>"),
            new CapturedPost("8106", 6, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Seventh post excerpt.</p>"),
            new CapturedPost("8107", 7, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Eighth post excerpt.</p>")
        ];

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, "https://boards.4chan.org/g/thread/8100",
            "Layout Thread", ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void AssertDockInsideLeftColumn(GalleryViewer viewer, Border dockFrame, Border panel, string label)
    {
        Assert.True(dockFrame.IsEffectivelyVisible, $"{label}: dock frame not visible.");
        Rect dockRect = RectIn(dockFrame, viewer);
        Rect panelRect = RectIn(panel, viewer);
        Assert.True(dockRect.Right <= panelRect.Left + Tolerance,
            $"{label}: bottom dock right ({dockRect.Right:0.##}) overlaps inspector left ({panelRect.Left:0.##}).");
        Assert.True(dockRect.Left >= -Tolerance, $"{label}: bottom dock escaped left viewer edge ({dockRect.Left:0.##}).");
    }

    private static int CountFullyVisibleRows(Border dockBody)
    {
        if (!dockBody.IsEffectivelyVisible || dockBody.Bounds.Height <= 0) return 0;
        IEnumerable<Control> rows = dockBody.GetVisualDescendants().OfType<ListBoxItem>();
        if (!rows.Any())
            rows = dockBody.GetVisualDescendants().OfType<VirtualizingStackPanel>()
                .SelectMany(panel => panel.Children);
        int count = 0;
        foreach (Control item in rows)
        {
            if (!item.IsEffectivelyVisible || item.Bounds.Height <= 0) continue;
            if (item.TranslatePoint(default, dockBody) is not { } origin) continue;
            if (origin.Y >= -Tolerance && origin.Y + item.Bounds.Height <= dockBody.Bounds.Height + Tolerance)
                count++;
        }
        return count;
    }

    private static async Task SetInspectorOpenAsync(MainWindow main, GalleryViewer viewer, bool open)
    {
        Border panel = Find<Border>(viewer, "GalleryContext");
        if (panel.IsVisible == open) return;
        ToggleButton toggle = Find<ToggleButton>(viewer, "GalleryToggleContext");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => panel.IsVisible == open, $"inspector visible={open}");
        Settle(main);
    }

    private static void SetOverlayHidden(GalleryViewer viewer, bool hidden, Window host)
    {
        typeof(GalleryViewer).GetField("_overlayHidden", Private)!.SetValue(viewer, hidden);
        StackPanel footer = (StackPanel)typeof(GalleryViewer).GetField("_overlayFooter", Private)!.GetValue(viewer)!;
        footer.IsVisible = !hidden;
        footer.IsHitTestVisible = !hidden;
        typeof(GalleryViewer).GetMethod("UpdateEdgeIndicators", Private)!.Invoke(viewer, null);
        typeof(GalleryViewer).GetMethod("LayoutContextPlacement", Private)!.Invoke(viewer, null);
        Settle(host);
    }

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        Assert.Single(host.Tabs, tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static Rect RectIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void AssertNear(double expected, double actual, string label) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance,
            $"{label}: expected {expected:0.##}, actual {actual:0.##} (tolerance {Tolerance:0.##}).");

    private static void Resize(Window window, double width, double height)
    {
        window.PlatformImpl!.Resize(new Size(width, height), WindowResizeReason.User);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
