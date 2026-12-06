using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

// Root dispatch only: MEOWCHAN_GALLERY_BOTTOM_DOCK_GEOMETRY_ONLY.
// BD-08 Step 1 reference & candidate geometry smoke over a real archived two-image, multi-post thread
// in the disposable MainWindow shell.
// - Covers F1 reference widths (1380x800, 1000x800, 800x800) with 0.75 DIP tolerance and shared 8 DIP gap.
// - Covers BD-08 shell sizes (1920x1080, 1280x720, 800x600) with/without inspector and visible/hidden overlay footer.
// - Runs on baseline 5eba58365 (mode=baseline) and automatically exercises rail -> half/overlay -> rail,
//   Posts row count, Col 0 containment, 800x600 single-overlay mutual exclusion and wide -> narrow -> wide
//   wish preservation when GalleryViewer hosts a BottomDockHost (mode=candidate).
// - Set MEOWCHAN_GALLERY_BOTTOM_DOCK_REQUIRE_CANDIDATE=1 to fail if BottomDockHost is absent.
internal static class GalleryBottomDockGeometryChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Gap = WorkspaceMetrics.GalleryChromeGap;
    private const double Tolerance = 0.75;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(25);
    internal static readonly ResourceId ThreadId = new("4chan", "g", "8080");

    internal static async Task SeedAsync(string profile)
    {
        string media = Path.Combine(profile, "GalleryBottomDockGeometry");
        Directory.CreateDirectory(media);

        byte[] firstPng = CreateImage(0x2E, 0x6F, 0xD6, 0xF2, 0xA1, 0x3B);
        byte[] secondPng = CreateImage(0x2F, 0x9E, 0x6B, 0xD6, 0x4F, 0x7A);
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
                MediaIdentifier = id,
                Variant = provider.Variant,
                SourceUrl = provider.Url,
                FileName = name,
                Length = bytes.Length,
                Sha256 = sha256,
                Md5 = md5,
                OriginalFileName = name
            };
            entries[name] = entry;
            assets[assetId] = new { RequestedFileName = name, Entry = entry };
            bindings[revision] = new(new(ThreadId, postId, 0, revision),
                MediaRevisionKeys.CreateAcquisitionKey(ThreadId, provider), assetId, provider, actual,
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
            return new(0, id, provider.Variant, provider.Url, name,
                ExpectedSize: bytes.Length, ExpectedMd5: md5)
            {
                ExpectedSha256 = sha256,
                AttachmentRevisionKey = revision
            };
        }

        CapturedAttachment firstAttachment = Attach("8080", "img-1", "first.png", firstPng);
        CapturedAttachment secondAttachment = Attach("8081", "img-2", "second.png", secondPng);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3,
            Entries = entries,
            Assets = assets,
            AttachmentBindings = bindings
        }));

        List<CapturedPost> posts =
        [
            new CapturedPost("8080", 0, PostFieldPresence.All, Author: "Anonymous", Subject: "BD-08 Geometry Fixture",
                Html: "<p>Opening post with the first picture and enough text to fill the right inspector cleanly.</p>",
                Attachments: [firstAttachment]),
            new CapturedPost("8081", 1, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Second post carrying the companion image for filmstrip and bottom dock checks.</p>",
                Attachments: [secondAttachment]),
            new CapturedPost("8082", 2, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Third post providing compact excerpt text inside the Posts tab of the bottom dock.</p>"),
            new CapturedPost("8083", 3, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Fourth post ensuring at least four compact post rows fit visibly at 1280x720.</p>"),
            new CapturedPost("8084", 4, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Fifth post in the archived thread for virtualized dock scrolling verification.</p>"),
            new CapturedPost("8085", 5, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Sixth post verifying full text stays in the right Post inspector on selection.</p>"),
            new CapturedPost("8086", 6, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Seventh post in the archived fixture thread.</p>"),
            new CapturedPost("8087", 7, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Eighth post completing the archived fixture thread.</p>")
        ];

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, "https://boards.4chan.org/g/thread/8080",
            "BD-08 Geometry Fixture", ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    internal static async Task RunAsync(MainWindow window)
    {
        string output = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_BOTTOM_DOCK_OUTPUT") ?? AppContext.BaseDirectory;
        bool requireCandidate = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_BOTTOM_DOCK_REQUIRE_CANDIDATE") == "1";
        Directory.CreateDirectory(output);

        string artifactSha = ComputeAssemblySha256(typeof(GalleryViewer).Assembly.Location);
        string originalLanguage = Texts.Language;
        Size originalSize = window.ClientSize;

        try
        {
            Texts.SetLanguage("en");
            await window.OpenGalleryAsync(ThreadId);
            ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => galleryHost.Content is GalleryViewer);
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            await UntilAsync(() => Find<Image>(viewer, "GalleryImage").Source is Bitmap && viewer.Filmstrip.Count >= 2);
            viewer.ConfigureFilmstrip(enabled: true, height: 56, preload: 2);
            await LayoutAsync(window);

            BottomDockHost? bottomDock = FindOptional<BottomDockHost>(viewer);
            bool candidate = bottomDock != null;
            if (requireCandidate && !candidate)
                throw new InvalidOperationException("BD-08 candidate required: GalleryViewer does not host a BottomDockHost.");

            string mode = candidate ? "candidate" : "baseline";
            Console.WriteLine("SMOKE gallery bottom dock provenance: " + JsonSerializer.Serialize(new
            {
                mode,
                artifactSha,
                scale = window.RenderScaling,
                platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
                filmstripCount = viewer.Filmstrip.Count
            }));

            // 1. F1 reference geometry: 1380x800 and 1000x800 docked full-height inspector + 800x800 overlay panel.
            foreach (int width in new[] { 1380, 1000 })
                await CheckWideDockedReferenceAsync(window, viewer, bottomDock, width, 800, output, mode);

            await CheckNarrow800ReferenceAsync(window, viewer, bottomDock, 800, 800, output, mode);

            // 2. Shell sizes: 1920x1080, 1280x720, 800x600 with and without inspector, visible/hidden overlay footer.
            await CheckShellSizeAsync(window, viewer, bottomDock, 1920, 1080, output, mode);
            await CheckShellSizeAsync(window, viewer, bottomDock, 1280, 720, output, mode);
            await CheckShellSizeAsync(window, viewer, bottomDock, 800, 600, output, mode);

            // 3. Candidate-specific transitions when BottomDockHost is present.
            if (bottomDock != null)
                await CheckCandidateTransitionsAsync(window, viewer, bottomDock, output);

            Console.WriteLine($"SMOKE gallery bottom dock geometry PASS ({mode}): artifactSha={artifactSha}, sizes=1380x800/1000x800/800x800/1920x1080/1280x720/800x600, scale={window.RenderScaling:0.##}.");
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            window.WindowState = WindowState.Normal;
            window.Width = originalSize.Width;
            window.Height = originalSize.Height;
        }
    }

    private static async Task CheckWideDockedReferenceAsync(MainWindow window, GalleryViewer viewer,
        BottomDockHost? bottomDock, int width, int height, string output, string mode)
    {
        await ResizeWindowAsync(window, width, height);
        if (bottomDock != null)
        {
            bottomDock.CollapseToRail();
            await LayoutAsync(window);
        }

        Border panel = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        GalleryFilmstrip filmstrip = viewer.Filmstrip;

        // Open inspector via real button click.
        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        Require(!viewer.IsContextOverPicture, $"{width}x{height}: inspector must be docked, not overlay.");

        // 1a. Docked footer visible.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await LayoutAsync(window);

        Require(panel.IsEffectivelyVisible, $"{width}x{height}: docked panel not visible.");
        Require(viewport.IsEffectivelyVisible, $"{width}x{height}: viewport not visible.");
        Require(chrome.IsEffectivelyVisible, $"{width}x{height}: chrome not visible.");
        Require(info.IsEffectivelyVisible, $"{width}x{height}: info line not visible.");

        double viewerW = viewer.Bounds.Width;
        double viewerH = viewer.Bounds.Height;
        Rect panelRect = RectIn(panel, viewer);
        Rect viewportRect = RectIn(viewport, viewer);
        Rect chromeRect = RectIn(chrome, viewer);
        Rect infoRect = RectIn(info, viewer);

        AssertNear(viewerW - Gap, panelRect.Right, $"{width}x{height} docked panel right");
        AssertNear(viewerH - Gap, panelRect.Bottom, $"{width}x{height} docked panel bottom");
        AssertNear(Gap, panelRect.Top, $"{width}x{height} docked panel top");
        AssertNear(panelRect.Left - Gap, viewportRect.Right, $"{width}x{height} viewport right vs panel left");
        AssertNear(panelRect.Left - Gap, chromeRect.Right, $"{width}x{height} chrome right vs panel left");
        AssertNear(viewportRect.Right, chromeRect.Right, $"{width}x{height} chrome flush with picture");
        AssertNear(Gap, chromeRect.Left, $"{width}x{height} chrome left");
        AssertNear(panelRect.Left - Gap, infoRect.Right, $"{width}x{height} info right vs panel left");
        AssertNear(panelRect.Bottom, infoRect.Bottom, $"{width}x{height} info bottom flush with panel bottom");
        if (filmstrip.IsEffectivelyVisible)
            AssertNear(panelRect.Left - Gap, RectIn(filmstrip, viewer).Right, $"{width}x{height} filmstrip right vs panel left");
        AssertBottomDockInLeftColumn(viewer, bottomDock, panelRect, $"{width}x{height}-docked-footer");

        EmitMetrics($"{mode}-{width}x{height}-docked-open", window, viewer, panel, viewport, chrome, info, filmstrip, bottomDock);
        Program.CaptureWindow(window, $"smoke-bd08-geom-{mode}-{width}x{height}-docked-open.png", output);

        // 1b. Overlay footer visible.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetOverlayHidden(viewer, hidden: false);
        await LayoutAsync(window);
        StackPanel overlayFooter = Find<StackPanel>(viewer, "GalleryOverlayFooter");
        Rect overlayPanelVisible = RectIn(panel, viewer);
        Rect overlayChrome = RectIn(chrome, viewer);
        Rect overlayInfo = RectIn(info, viewer);
        Rect overlayFooterRect = RectIn(overlayFooter, viewer);

        Require(overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer not visible.");
        AssertNear(viewerW - Gap, overlayPanelVisible.Right, $"{width}x{height} overlay-visible panel right");
        AssertNear(viewerH - Gap, overlayPanelVisible.Bottom, $"{width}x{height} overlay-visible panel bottom");
        AssertNear(overlayPanelVisible.Left - Gap, overlayChrome.Right, $"{width}x{height} overlay chrome right vs panel left");
        AssertNear(overlayPanelVisible.Bottom, overlayInfo.Bottom, $"{width}x{height} overlay info bottom flush with panel bottom");
        Require(overlayFooterRect.Right <= overlayPanelVisible.Left + Tolerance,
            $"{width}x{height}: overlay footer ({overlayFooterRect.Right:0.##}) overlaps docked panel ({overlayPanelVisible.Left:0.##}).");

        // 1c. Overlay footer hidden: docked panel rect invariant.
        SetOverlayHidden(viewer, hidden: true);
        await LayoutAsync(window);
        Require(!overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer stayed visible when hidden.");
        Rect overlayPanelHidden = RectIn(panel, viewer);
        Rect hiddenViewport = RectIn(viewport, viewer);

        AssertNear(overlayPanelVisible.Left, overlayPanelHidden.Left, $"{width}x{height} panel left invariant on footer hide");
        AssertNear(overlayPanelVisible.Top, overlayPanelHidden.Top, $"{width}x{height} panel top invariant on footer hide");
        AssertNear(overlayPanelVisible.Right, overlayPanelHidden.Right, $"{width}x{height} panel right invariant on footer hide");
        AssertNear(overlayPanelVisible.Bottom, overlayPanelHidden.Bottom, $"{width}x{height} panel bottom invariant on footer hide");
        AssertNear(overlayPanelHidden.Left - Gap, hiddenViewport.Right, $"{width}x{height} viewport right on footer hide");

        // 1d. Close inspector via real button click: releases column and gap.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await LayoutAsync(window);
        await SetInspectorOpenByClickAsync(window, viewer, open: false);
        AssertNear(viewerW, RectIn(viewport, viewer).Right, $"{width}x{height} viewport full width after close");
        AssertNear(viewerW - Gap, RectIn(chrome, viewer).Right, $"{width}x{height} chrome right after close");
        AssertNear(viewerW - Gap, RectIn(info, viewer).Right, $"{width}x{height} info right after close");
    }

    private static async Task CheckNarrow800ReferenceAsync(MainWindow window, GalleryViewer viewer,
        BottomDockHost? bottomDock, int width, int height, string output, string mode)
    {
        await ResizeWindowAsync(window, width, height);
        if (bottomDock != null)
        {
            bottomDock.DismissOverlay();
            bottomDock.CollapseToRail();
            await LayoutAsync(window);
        }

        Border panel = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        StackPanel dock = Find<StackPanel>(viewer, "GalleryDock");

        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        Require(viewer.IsContextOverPicture, $"{width}x{height}: right panel must overlay below 900 DIP.");

        // 1. Docked footer visible.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await LayoutAsync(window);

        double viewerW = viewer.Bounds.Width;
        double viewerH = viewer.Bounds.Height;
        Rect dockedPanel = RectIn(panel, viewer);
        Rect dockedChrome = RectIn(chrome, viewer);
        Rect dockedInfo = RectIn(info, viewer);
        Rect dockRect = RectIn(dock, viewer);

        AssertNear(viewerW - Gap, dockedPanel.Right, $"{width}x{height} narrow panel right (docked footer)");
        AssertNear(viewerW - Gap, dockedChrome.Right, $"{width}x{height} narrow chrome right");
        AssertNear(viewerW - Gap, dockedInfo.Right, $"{width}x{height} narrow info right");
        AssertNear(dockedChrome.Right, dockedPanel.Right, $"{width}x{height} narrow panel flush with chrome");
        AssertNear(dockRect.Top - Gap, dockedPanel.Bottom, $"{width}x{height} narrow panel bottom clears docked footer by Gap");

        // 2. Overlay footer visible.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetOverlayHidden(viewer, hidden: false);
        await LayoutAsync(window);

        StackPanel overlayFooter = Find<StackPanel>(viewer, "GalleryOverlayFooter");
        Rect overPanelVisible = RectIn(panel, viewer);
        Rect overChrome = RectIn(chrome, viewer);
        Rect overFooter = RectIn(overlayFooter, viewer);

        Require(overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer not visible.");
        AssertNear(viewerW - Gap, overPanelVisible.Right, $"{width}x{height} narrow panel right (overlay footer visible)");
        AssertNear(overChrome.Right, overPanelVisible.Right, $"{width}x{height} narrow panel flush with overlay footer");
        AssertNear(overFooter.Top - Gap, overPanelVisible.Bottom, $"{width}x{height} narrow panel clears overlay footer by Gap");

        // 3. Overlay footer hidden.
        SetOverlayHidden(viewer, hidden: true);
        await LayoutAsync(window);
        Require(!overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer not hidden.");
        Rect overPanelHidden = RectIn(panel, viewer);
        AssertNear(viewerW - Gap, overPanelHidden.Right, $"{width}x{height} narrow panel right (overlay footer hidden)");
        AssertNear(viewerH - Gap, overPanelHidden.Bottom, $"{width}x{height} narrow panel bottom (overlay footer hidden)");

        EmitMetrics($"{mode}-{width}x{height}-narrow", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock);
        Program.CaptureWindow(window, $"smoke-bd08-geom-{mode}-{width}x{height}-narrow.png", output);

        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await SetInspectorOpenByClickAsync(window, viewer, open: false);
        await LayoutAsync(window);
    }

    private static async Task CheckShellSizeAsync(MainWindow window, GalleryViewer viewer,
        BottomDockHost? bottomDock, int width, int height, string output, string mode)
    {
        await ResizeWindowAsync(window, width, height);
        if (bottomDock != null)
        {
            bottomDock.DismissOverlay();
            bottomDock.CollapseToRail();
            await LayoutAsync(window);
        }

        Border panel = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        bool expectDockedInspector = width >= GalleryChromePlan.NarrowWidth;

        // Without inspector, docked footer.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await SetInspectorOpenByClickAsync(window, viewer, open: false);
        await LayoutAsync(window);
        AssertNear(viewer.Bounds.Width, RectIn(viewport, viewer).Right, $"{width}x{height} viewport full width without inspector");
        EmitMetrics($"{mode}-{width}x{height}-no-inspector", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock);
        Program.CaptureWindow(window, $"smoke-bd08-geom-{mode}-{width}x{height}-no-inspector.png", output);

        // With inspector, docked footer.
        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        Require(viewer.IsContextOverPicture == !expectDockedInspector,
            $"{width}x{height}: inspector overlay={viewer.IsContextOverPicture}, expected={!expectDockedInspector}.");
        Rect panelRect = RectIn(panel, viewer);
        if (expectDockedInspector)
        {
            AssertNear(viewer.Bounds.Width - Gap, panelRect.Right, $"{width}x{height} docked inspector right");
            AssertNear(viewer.Bounds.Height - Gap, panelRect.Bottom, $"{width}x{height} docked inspector bottom");
            AssertNear(panelRect.Bottom, RectIn(info, viewer).Bottom, $"{width}x{height} info bottom flush with docked inspector");
            AssertBottomDockInLeftColumn(viewer, bottomDock, panelRect, $"{width}x{height}-inspector-open");
        }
        else
        {
            AssertNear(viewer.Bounds.Width - Gap, panelRect.Right, $"{width}x{height} narrow inspector right");
        }
        EmitMetrics($"{mode}-{width}x{height}-inspector-open", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock);
        Program.CaptureWindow(window, $"smoke-bd08-geom-{mode}-{width}x{height}-inspector-open.png", output);

        // With inspector, overlay footer visible -> hidden.
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: true, AutoHideControls: true));
        SetOverlayHidden(viewer, hidden: false);
        await LayoutAsync(window);
        StackPanel overlayFooter = Find<StackPanel>(viewer, "GalleryOverlayFooter");
        Require(overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer not visible.");
        Rect panelOverlayVisible = RectIn(panel, viewer);
        if (!expectDockedInspector)
            AssertNear(RectIn(overlayFooter, viewer).Top - Gap, panelOverlayVisible.Bottom,
                $"{width}x{height} narrow panel clears overlay footer");

        SetOverlayHidden(viewer, hidden: true);
        await LayoutAsync(window);
        Require(!overlayFooter.IsEffectivelyVisible, $"{width}x{height}: overlay footer not hidden.");
        Rect panelOverlayHidden = RectIn(panel, viewer);
        if (expectDockedInspector)
        {
            AssertNear(panelOverlayVisible.Left, panelOverlayHidden.Left, $"{width}x{height} docked panel left invariant");
            AssertNear(panelOverlayVisible.Bottom, panelOverlayHidden.Bottom, $"{width}x{height} docked panel bottom invariant");
        }
        else
        {
            AssertNear(viewer.Bounds.Height - Gap, panelOverlayHidden.Bottom,
                $"{width}x{height} narrow panel reaches viewer bottom - Gap when footer hidden");
        }

        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        await SetInspectorOpenByClickAsync(window, viewer, open: false);
        await LayoutAsync(window);
    }

    private static async Task CheckCandidateTransitionsAsync(MainWindow window, GalleryViewer viewer,
        BottomDockHost bottomDock, string output)
    {
        viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
        Border panel = Find<Border>(viewer, "GalleryContext");
        Grid viewport = Find<Grid>(viewer, "GalleryViewport");
        Border chrome = Find<Border>(viewer, "GalleryOverlayControls");
        Border info = Find<Border>(viewer, "GalleryOverlayInfo");
        Border dockFrame = Find<Border>(bottomDock, "BottomDockFrame");
        Border dockBody = Find<Border>(bottomDock, "BottomDockBody");
        BottomDockTab postsTab = FindTab(bottomDock, "post");

        // A. 1920x1080: starts on rail (32 DIP), opens half pinned at 280 DIP alongside docked inspector, returns to rail.
        await ResizeWindowAsync(window, 1920, 1080);
        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        bottomDock.CollapseToRail();
        await LayoutAsync(window);
        Require(bottomDock.Plan.IsRail, "1920x1080: dock must rest on rail.");
        AssertNear(BottomDockPlan.RailHeight, dockFrame.Bounds.Height, "1920x1080 rail height");

        bottomDock.Open(postsTab.Id, focusDock: true);
        await LayoutAsync(window);
        Require(bottomDock.Plan.IsPinned, "1920x1080: gallery dock must pin half.");
        AssertNear(BottomDockLimits.DefaultHeightDefault, bottomDock.Plan.Placement.Extent, "1920x1080 half extent");
        AssertBottomDockInLeftColumn(viewer, bottomDock, RectIn(panel, viewer), "1920x1080-half");
        AssertNear(RectIn(panel, viewer).Bottom, RectIn(info, viewer).Bottom, "1920x1080 info bottom flush while dock half");
        EmitMetrics("candidate-1920x1080-dock-half", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock);
        Program.CaptureWindow(window, "smoke-bd08-geom-candidate-1920x1080-dock-half.png", output);

        bottomDock.CollapseToRail();
        await LayoutAsync(window);
        Require(bottomDock.Plan.IsRail, "1920x1080: dock did not return to rail.");

        // B. 1280x720 with default inspector (320 DIP): pins half in Col 0 (240..280 DIP) with >= 4 fully visible post rows.
        await ResizeWindowAsync(window, 1280, 720);
        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        bottomDock.Open(postsTab.Id, focusDock: true);
        await LayoutAsync(window);

        Require(bottomDock.Plan.IsPinned, $"1280x720: expected pinned half (gallery width >= 1000), got {bottomDock.Plan.Placement.Mode}.");
        double extent1280 = bottomDock.Plan.Placement.Extent;
        Require(extent1280 >= 240 - Tolerance && extent1280 <= 280 + Tolerance,
            $"1280x720: expected 240-280 DIP dock height, actual {extent1280:0.##} DIP.");
        AssertBottomDockInLeftColumn(viewer, bottomDock, RectIn(panel, viewer), "1280x720-half");
        Require(viewport.Bounds.Height >= 240 - Tolerance,
            $"1280x720: usable picture height dropped below 240 DIP ({viewport.Bounds.Height:0.##} DIP).");

        await UntilAsync(() => CountFullyVisibleRows(dockBody) >= 4);
        int visibleRows = CountFullyVisibleRows(dockBody);
        Require(visibleRows >= 4, $"1280x720: expected >= 4 fully visible compact post rows, found {visibleRows}.");
        EmitMetrics("candidate-1280x720-dock-half", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock, visibleRows);
        Program.CaptureWindow(window, "smoke-bd08-geom-candidate-1280x720-dock-half.png", output);

        // C. 800x600: single-overlay mutual exclusion (right overlay <-> bottom dock overlay) + wish height preservation.
        bottomDock.SetWish(new DockWish(DockMode.Pinned, 312));
        await LayoutAsync(window);
        await ResizeWindowAsync(window, 800, 600);
        Require(bottomDock.Wish.Extent == 312, $"800x600 resize mutated remembered wish height to {bottomDock.Wish.Extent}.");

        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        Require(viewer.IsContextOverPicture && panel.IsEffectivelyVisible, "800x600: right overlay did not open.");
        bottomDock.Open(postsTab.Id, focusDock: true);
        await LayoutAsync(window);
        Require(bottomDock.Plan.IsOverlay, $"800x600: bottom dock must open as overlay, got {bottomDock.Plan.Placement.Mode}.");
        Require(!panel.IsEffectivelyVisible, "800x600: right overlay stayed visible alongside bottom dock overlay.");
        EmitMetrics("candidate-800x600-dock-overlay", window, viewer, panel, viewport, chrome, info, viewer.Filmstrip, bottomDock);
        Program.CaptureWindow(window, "smoke-bd08-geom-candidate-800x600-dock-overlay.png", output);

        // Switching back to right inspector closes bottom overlay first.
        await SetInspectorOpenByClickAsync(window, viewer, open: true);
        Require(!bottomDock.IsOverlayOpen, "800x600: opening right overlay did not dismiss bottom dock overlay.");
        Require(panel.IsEffectivelyVisible, "800x600: right overlay did not open after dismissing bottom overlay.");

        // Wide -> narrow -> wide restores remembered wish height cleanly.
        await ResizeWindowAsync(window, 1280, 720);
        bottomDock.Open(postsTab.Id, focusDock: false);
        await LayoutAsync(window);
        Require(bottomDock.Wish.Extent == 312, $"Wide return lost remembered wish height ({bottomDock.Wish.Extent}).");
        Require(bottomDock.Plan.IsPinned, "Wide return at 1280x720 did not restore pinned half.");

        bottomDock.CollapseToRail();
        await SetInspectorOpenByClickAsync(window, viewer, open: false);
        await LayoutAsync(window);
    }

    private static void AssertBottomDockInLeftColumn(GalleryViewer viewer, BottomDockHost? bottomDock,
        Rect panelRect, string tag)
    {
        if (bottomDock == null) return;
        Border frame = Find<Border>(bottomDock, "BottomDockFrame");
        if (!frame.IsEffectivelyVisible) return;
        Rect dockRect = RectIn(frame, viewer);
        Require(dockRect.Right <= panelRect.Left + Tolerance,
            $"{tag}: bottom dock ({dockRect.Right:0.##}) overlaps docked inspector ({panelRect.Left:0.##}).");
        Require(dockRect.Left >= -Tolerance, $"{tag}: bottom dock escaped left viewer edge ({dockRect.Left:0.##}).");
    }

    private static int CountFullyVisibleRows(Border dockBody)
    {
        if (!dockBody.IsEffectivelyVisible || dockBody.Bounds.Height <= 0) return 0;
        Rect bodyRect = new(0, 0, dockBody.Bounds.Width, dockBody.Bounds.Height);
        IEnumerable<Control> rows = dockBody.GetVisualDescendants().OfType<ListBoxItem>();
        if (!rows.Any())
            rows = dockBody.GetVisualDescendants().OfType<VirtualizingStackPanel>()
                .SelectMany(panel => panel.Children);
        int count = 0;
        foreach (Control item in rows)
        {
            if (!item.IsEffectivelyVisible || item.Bounds.Height <= 0) continue;
            if (item.TranslatePoint(default, dockBody) is not { } origin) continue;
            if (origin.Y >= -Tolerance && origin.Y + item.Bounds.Height <= bodyRect.Height + Tolerance)
                count++;
        }
        return count;
    }

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        host.Tabs.Single(tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static async Task SetInspectorOpenByClickAsync(MainWindow window, GalleryViewer viewer, bool open)
    {
        Border panel = Find<Border>(viewer, "GalleryContext");
        if (panel.IsVisible == open) return;
        ToggleButton toggle = Find<ToggleButton>(viewer, "GalleryToggleContext");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(() => panel.IsVisible == open);
        await LayoutAsync(window);
    }

    private static void SetOverlayHidden(GalleryViewer viewer, bool hidden)
    {
        Field("_overlayHidden").SetValue(viewer, hidden);
        StackPanel footer = (StackPanel)Field("_overlayFooter").GetValue(viewer)!;
        footer.IsVisible = !hidden;
        footer.IsHitTestVisible = !hidden;
        Invoke(viewer, "UpdateEdgeIndicators");
        Invoke(viewer, "LayoutContextPlacement");
    }

    private static async Task ResizeWindowAsync(MainWindow window, int width, int height)
    {
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        await UntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
        await LayoutAsync(window);
    }

    private static void EmitMetrics(string tag, MainWindow window, GalleryViewer viewer, Border panel,
        Grid viewport, Border chrome, Border info, GalleryFilmstrip filmstrip, BottomDockHost? bottomDock,
        int? visiblePostRows = null)
    {
        Border? dockFrame = bottomDock == null ? null : FindOptional<Border>(bottomDock, "BottomDockFrame");
        Console.WriteLine("SMOKE gallery bottom dock geometry: " + JsonSerializer.Serialize(new
        {
            tag,
            window = new { width = window.Bounds.Width, height = window.Bounds.Height },
            viewer = new { width = viewer.Bounds.Width, height = viewer.Bounds.Height },
            panel = FormatRect(panel, viewer),
            viewport = FormatRect(viewport, viewer),
            chrome = FormatRect(chrome, viewer),
            info = FormatRect(info, viewer),
            filmstrip = FormatRect(filmstrip, viewer),
            bottomDockMode = bottomDock?.Plan.Placement.Mode.ToString() ?? "none",
            bottomDockExtent = bottomDock?.Plan.Placement.Extent ?? 0,
            bottomDockFrame = dockFrame == null ? null : FormatRect(dockFrame, viewer),
            visiblePostRows
        }));
    }

    private static object FormatRect(Control control, Control viewer)
    {
        if (!control.IsEffectivelyVisible || control.TranslatePoint(default, viewer) is not { } origin)
            return new { visible = false };
        return new
        {
            visible = true,
            left = Math.Round(origin.X, 2),
            top = Math.Round(origin.Y, 2),
            right = Math.Round(origin.X + control.Bounds.Width, 2),
            bottom = Math.Round(origin.Y + control.Bounds.Height, 2),
            width = Math.Round(control.Bounds.Width, 2),
            height = Math.Round(control.Bounds.Height, 2)
        };
    }

    private static string ComputeAssemblySha256(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "unavailable";
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static byte[] CreateImage(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
    {
        using SKBitmap bitmap = new(1600, 1000);
        using (SKCanvas canvas = new(bitmap))
        {
            using SKShader shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(1600, 1000),
                [new SKColor(r1, g1, b1), new SKColor(r2, g2, b2)],
                SKShaderTileMode.Clamp);
            using SKPaint fill = new() { Shader = shader };
            canvas.DrawRect(0, 0, 1600, 1000, fill);
            using SKPaint border = new() { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
            canvas.DrawRect(3, 3, 1594, 994, border);
            canvas.DrawCircle(800, 500, 260, border);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static Rect RectIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void AssertNear(double expected, double actual, string label) =>
        Require(Math.Abs(expected - actual) <= Tolerance,
            $"{label}: expected {expected:0.##}, actual {actual:0.##} (tolerance {Tolerance:0.##}).");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static T? FindOptional<T>(GalleryViewer viewer) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().SingleOrDefault();

    private static T? FindOptional<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);

    private static FieldInfo Field(string name) => typeof(GalleryViewer).GetField(name, Private)!;

    private static void Invoke(GalleryViewer viewer, string method, params object[] args) =>
        typeof(GalleryViewer).GetMethod(method, Private)!.Invoke(viewer, args);

    private static async Task LayoutAsync(Window window)
    {
        for (int pass = 0; pass < 3; pass++)
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Gallery bottom dock geometry smoke deadline.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }
}
