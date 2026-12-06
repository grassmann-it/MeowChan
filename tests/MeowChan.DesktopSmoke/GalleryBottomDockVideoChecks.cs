using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Avalonia;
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

// Root dispatch only: MEOWCHAN_GALLERY_BOTTOM_DOCK_VIDEO_ONLY.
// BD-08 Windows-Airspace & video continuity smoke over a real playable video fixture + archived posts.
// - Verifies same GalleryVideoPlayer instance, Play/Pause state, mute/audio state and advancing/frozen clock
//   across Rail <-> Half/Overlay <-> Full <-> Rail and resize across the 1000 DIP pinning threshold (1280x720 <-> 800x600).
// - Measures video surface, owned transparent companion window (when active on Windows) and BottomDockFrame in
//   shared screen-pixel coordinates and asserts zero positive intersection area and >= 100 DIP native video height.
// - On Windows, runs both transparent companion overlay mode and the productive transparency-fallback layout,
//   checking Full hide/restore synchronization of VideoView + companion window and honoring optional scale checks
//   (MEOWCHAN_GALLERY_BOTTOM_DOCK_EXPECT_SCALE=1 or 1.5).
// - Sends real OS clicks via MediaNativeInput when authorized (Windows --allow-native-desktop or private Linux Xvfb)
//   to dock rows, tag input and video transport; never claims Windows acceptance on Linux.
internal static class GalleryBottomDockVideoChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double MinNativeVideoHeightDip = 100.0;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    internal static readonly ResourceId ThreadId = new("4chan", "g", "8500");

    internal static async Task SeedAsync(string profile)
    {
        string fixture = Environment.GetEnvironmentVariable("MEOWCHAN_VIDEO_FIXTURE")
            ?? throw new InvalidOperationException("MEOWCHAN_VIDEO_FIXTURE is required for gallery-bottom-dock-video.");
        if (!File.Exists(fixture))
            throw new FileNotFoundException("Video fixture does not exist for gallery-bottom-dock-video.", fixture);

        string media = Path.Combine(profile, "GalleryBottomDockVideo");
        Directory.CreateDirectory(media);

        byte[] video = await File.ReadAllBytesAsync(fixture);
        byte[] image = CreateImage();
        await File.WriteAllBytesAsync(Path.Combine(media, "clip.webm"), video);
        await File.WriteAllBytesAsync(Path.Combine(media, "companion.png"), image);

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

        CapturedAttachment videoAttachment = Attach("8500", "video-1", "clip.webm", video);
        CapturedAttachment imageAttachment = Attach("8501", "image-1", "companion.png", image);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        List<CapturedPost> posts =
        [
            new CapturedPost("8500", 0, PostFieldPresence.All, Author: "Anonymous", Subject: "BD-08 Video Airspace",
                Html: "<p>Opening video post for BD-08 bottom dock and Windows airspace checks.</p>",
                Attachments: [videoAttachment]),
            new CapturedPost("8501", 1, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Companion still image post in the same archived thread.</p>",
                Attachments: [imageAttachment]),
            new CapturedPost("8502", 2, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Third post for clickable dock row proof.</p>"),
            new CapturedPost("8503", 3, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fourth post in video fixture thread.</p>"),
            new CapturedPost("8504", 4, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fifth post in video fixture thread.</p>"),
            new CapturedPost("8505", 5, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Sixth post in video fixture thread.</p>")
        ];

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, "https://boards.4chan.org/g/thread/8500",
            "BD-08 Video Airspace", ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    internal static async Task RunAsync(MainWindow window)
    {
        string output = Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_BOTTOM_DOCK_OUTPUT") ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(output);

        if (Environment.GetEnvironmentVariable("MEOWCHAN_GALLERY_BOTTOM_DOCK_EXPECT_SCALE") is { Length: > 0 } scaleSpec)
        {
            Require(double.TryParse(scaleSpec, NumberStyles.Float, CultureInfo.InvariantCulture, out double expectedScale)
                && double.IsFinite(expectedScale) && expectedScale > 0, $"Invalid expected scale: {scaleSpec}.");
            Require(Math.Abs(window.RenderScaling - expectedScale) <= 0.05,
                $"Expected display scale {expectedScale:0.##}, actual {window.RenderScaling:0.##}.");
        }

        string originalLanguage = Texts.Language;
        Size originalSize = window.ClientSize;
        using MediaNativeInput native = new(window);

        try
        {
            Texts.SetLanguage("en");
            await ResizeWindowAsync(window, 1280, 720);
            await window.OpenGalleryAsync(ThreadId);

            ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => galleryHost.Content is GalleryViewer);
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;

            BottomDockHost dock = viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>().SingleOrDefault()
                ?? throw new InvalidOperationException("GalleryViewer does not host a BottomDockHost (BD-08 candidate required).");

            await UntilAsync(() =>
                viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Any(p => p.IsVisible)
                && viewer.GetGalleryVisualDescendants().OfType<Button>().Any(b => b.Name == "GalleryVideoPlayPause" && b.IsEnabled));

            GalleryVideoPlayer player = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
            await WaitForDecodedFramesAsync(player);

            GalleryVideoPlayer.PlaybackEvidence baselineEvidence = await InspectAsync(player);
            Require(baselineEvidence.State == "Playing", $"Expected initial Playing state, got {baselineEvidence.State}.");

            // Pass 1: primary platform presentation (transparent companion overlay on Windows, software surface on Linux/macOS).
            string primaryPass = OperatingSystem.IsWindows() ? "windows-transparent" : "software-video";
            Window? companion = null;
            if (OperatingSystem.IsWindows())
            {
                await UntilAsync(() => CompanionWindow(viewer) is { IsVisible: true } windowOverlay
                    && windowOverlay.ActualTransparencyLevel == WindowTransparencyLevel.Transparent);
                companion = CompanionWindow(viewer)!;
            }
            await ExercisePresentationPassAsync(window, viewer, dock, player, native, primaryPass, output, companion, expectFallback: false);

            // Withdraw transparency and let the production check move the controls.
            if (companion != null)
            {
                companion.TransparencyLevelHint = [WindowTransparencyLevel.None];
                await UntilAsync(() => companion.ActualTransparencyLevel != WindowTransparencyLevel.Transparent);
                typeof(GalleryViewer).GetMethod("CheckNativeOverlayTransparency", Private)!.Invoke(viewer, null);
                await UntilAsync(() => !companion.IsVisible && !viewer.OwnsOverlayWindow(companion));
                await ExercisePresentationPassAsync(window, viewer, dock, player, native,
                    "windows-fallback", output, companion, expectFallback: true);
            }

            string claimScope = OperatingSystem.IsWindows()
                ? $"real Windows LibVLC (transparent + fallback), scale={window.RenderScaling:0.##}, input={native.Backend}"
                : $"software video, scale={window.RenderScaling:0.##}, input={native.Backend}";
            Console.WriteLine($"SMOKE gallery bottom dock video PASS: {claimScope}.");
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            window.WindowState = WindowState.Normal;
            window.Width = originalSize.Width;
            window.Height = originalSize.Height;
        }
    }

    private static async Task ExercisePresentationPassAsync(MainWindow window, GalleryViewer viewer, BottomDockHost dock,
        GalleryVideoPlayer initialPlayer, MediaNativeInput native, string passTag, string output, Window? companion, bool expectFallback)
    {
        BottomDockTab postsTab = FindTab(dock, "post");
        Border dockFrame = Find<Border>(dock, "BottomDockFrame");
        Border dockBody = Find<Border>(dock, "BottomDockBody");

        // Ensure video is Playing at start of pass.
        GalleryVideoPlayer.PlaybackEvidence start = await InspectAsync(initialPlayer);
        if (start.State != "Playing")
        {
            await ClickControlAsync(native, viewer, Find<Button>(viewer, "GalleryVideoPlayPause"));
            await UntilAsync(async () => (await InspectAsync(initialPlayer)).State == "Playing");
            start = await InspectAsync(initialPlayer);
        }
        // The fixture is finite. Rewind between passes, outside the measured dock transitions.
        if (start.Time > 1000)
        {
            Require(initialPlayer.SeekRelative(TimeSpan.FromMilliseconds(-start.Length)),
                $"{passTag}: unable to rewind the video before the dock checks.");
            await UntilAsync(async () => (await InspectAsync(initialPlayer)) is { State: "Playing", Time: >= 0 and < 1000 });
            start = await InspectAsync(initialPlayer);
        }
        long? playbackGeneration = initialPlayer.InspectPlaybackLifecycle().PlaybackGeneration;
        Require(playbackGeneration.HasValue, $"{passTag}: no active playback generation.");

        // ---- 1. Running video: 1280x720 Half, 800x600 Overlay, Resize across 1000 DIP, Full and Return ----
        await ResizeWindowAsync(window, 1280, 720);
        dock.CollapseToRail();
        await LayoutAsync(window);

        // Open half pinned at 1280x720 while Playing.
        await ClickControlAsync(native, viewer, Find<Button>(dock, "BottomDockTab_" + postsTab.Id));
        await LayoutAsync(window);
        Require(dock.Plan.IsPinned, $"{passTag}: expected pinned half at 1280x720 while playing, got {dock.Plan.Placement.Mode}.");
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/playing-1280-half");
        AssertNoAirspaceOverlap(window, viewer, initialPlayer, dockFrame, $"{passTag}-playing-1280-half", expectFallback);
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Playing", $"{passTag} 1280x720 half");
        Program.CaptureWindow(window, $"smoke-bd08-video-{passTag}-playing-1280-half.png", output);

        // Click a compact post row in the dock and verify click reaches dock without breaking playback.
        await UntilAsync(() => dockBody.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.IsEffectivelyVisible));
        ListBoxItem targetRow = dockBody.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(item => item.IsEffectivelyVisible && item.Bounds.Height > 0)
            .Skip(1).FirstOrDefault()
            ?? dockBody.GetVisualDescendants().OfType<ListBoxItem>().First(item => item.IsEffectivelyVisible);
        long contextBuilds = viewer.ContextBuildCount;
        await ClickControlAsync(native, viewer, targetRow);
        await UntilAsync(() => viewer.ContextBuildCount > contextBuilds);
        await LayoutAsync(window);
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/playing-dock-row-click");

        // Resize across pinning threshold to 800x600 while Playing -> transient overlay with non-overlapping video row.
        await ResizeWindowAsync(window, 800, 600);
        dock.Open(postsTab.Id, focusDock: true);
        await LayoutAsync(window);
        Require(dock.Plan.IsOverlay, $"{passTag}: expected overlay at 800x600, got {dock.Plan.Placement.Mode}.");
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/playing-800-overlay");
        AssertNoAirspaceOverlap(window, viewer, initialPlayer, dockFrame, $"{passTag}-playing-800-overlay", expectFallback);
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Playing", $"{passTag} 800x600 overlay");
        Program.CaptureWindow(window, $"smoke-bd08-video-{passTag}-playing-800-overlay.png", output);

        // Full mode while Playing: native surface and companion overlay window must both hide, then restore together.
        dock.ToggleFull();
        await LayoutAsync(window);
        Require(dock.Plan.IsFull, $"{passTag}: expected Full state.");
        AssertFullHidesNativeVideo(initialPlayer, companion, $"{passTag}-playing-full");
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/playing-full");
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Playing", $"{passTag} playing full");

        dock.ToggleFull();
        await LayoutAsync(window);
        Require(!dock.Plan.IsFull, $"{passTag}: failed to exit Full state.");
        AssertNativeVideoRestored(initialPlayer, companion, $"{passTag}-playing-return", expectFallback);
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/playing-return");
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Playing", $"{passTag} return from full");

        // Resize back across threshold to 1280x720 while Playing.
        await ResizeWindowAsync(window, 1280, 720);
        dock.Open(postsTab.Id, focusDock: false);
        await LayoutAsync(window);
        Require(dock.Plan.IsPinned, $"{passTag}: expected pinned half after returning to 1280x720.");
        AssertNoAirspaceOverlap(window, viewer, initialPlayer, dockFrame, $"{passTag}-playing-return-1280", expectFallback);

        // ---- 2. Paused video + real click reachability to transport and tag input ----
        Button playPause = Find<Button>(viewer, "GalleryVideoPlayPause");
        await ClickControlAsync(native, viewer, playPause);
        await UntilAsync(async () => (await InspectAsync(initialPlayer)).State == "Paused");
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Paused", $"{passTag} paused at 1280x720 half");

        // Paused across 800x600 overlay -> Full -> return -> Rail.
        await ResizeWindowAsync(window, 800, 600);
        dock.Open(postsTab.Id, focusDock: true);
        await LayoutAsync(window);
        Require(dock.Plan.IsOverlay, $"{passTag}: expected overlay at 800x600 while paused.");
        AssertNoAirspaceOverlap(window, viewer, initialPlayer, dockFrame, $"{passTag}-paused-800-overlay", expectFallback);
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Paused", $"{passTag} paused 800x600 overlay");

        dock.ToggleFull();
        await LayoutAsync(window);
        Require(dock.Plan.IsFull, $"{passTag}: expected Full state while paused.");
        AssertFullHidesNativeVideo(initialPlayer, companion, $"{passTag}-paused-full");
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Paused", $"{passTag} paused full");
        dock.ToggleFull();
        await LayoutAsync(window);
        Require(!dock.Plan.IsFull, $"{passTag}: failed to exit Full state while paused.");
        AssertNativeVideoRestored(initialPlayer, companion, $"{passTag}-paused-return", expectFallback);
        await MediaInteractionSmokeHelpers.HoldStateAsync(initialPlayer, "Paused", $"{passTag} paused return from full");

        // Verify real click reaches Tag input (dismissing narrow bottom overlay first) and Video transport.
        await ClickControlAsync(native, viewer, viewer.ModeTagButton);
        await UntilAsync(() => viewer.IsTagPanelOpen && viewer.TagSurface != null);
        Require(!dock.IsOverlayOpen, $"{passTag}: opening Tag panel at 800x600 did not dismiss bottom dock overlay.");
        await ClickControlAsync(native, viewer, viewer.TagSurface!.Input);
        await LayoutAsync(window);
        Require(viewer.TagSurface.Input.IsKeyboardFocusWithin, $"{passTag}: click did not focus tag input.");
        viewer.EndFreeTagMode();
        await LayoutAsync(window);

        // Click transport Play/Pause again and verify playback resumes with unchanged audio/mute intent.
        await ResizeWindowAsync(window, 1280, 720);
        dock.CollapseToRail();
        await LayoutAsync(window);
        await ClickControlAsync(native, viewer, Find<Button>(viewer, "GalleryVideoPlayPause"));
        await UntilAsync(async () => (await InspectAsync(initialPlayer)).State == "Playing");
        GalleryVideoPlayer.PlaybackEvidence resumed = await InspectAsync(initialPlayer);
        Require((resumed.Muted, resumed.Volume, resumed.AudioAvailable, resumed.AudioTracks)
            == (start.Muted, start.Volume, start.AudioAvailable, start.AudioTracks), $"{passTag}: audio state changed during dock transitions.");
        Require(initialPlayer.InspectPlaybackLifecycle().PlaybackGeneration == playbackGeneration,
            $"{passTag}: dock transitions replaced the active native playback.");
        AssertSamePlayer(viewer, initialPlayer, $"{passTag}/end");
    }

    private static void AssertNoAirspaceOverlap(MainWindow window, GalleryViewer viewer, GalleryVideoPlayer player,
        Border dockFrame, string tag, bool expectFallback)
    {
        Require(dockFrame.IsEffectivelyVisible, $"{tag}: bottom dock frame is not visible.");
        Control surface = VideoSurface(player);
        Require(surface.IsEffectivelyVisible, $"{tag}: video surface is not visible.");
        Require(surface.Bounds.Height >= MinNativeVideoHeightDip - 0.75,
            $"{tag}: video surface height {surface.Bounds.Height:0.##} DIP fell below {MinNativeVideoHeightDip} DIP minimum.");

        PixelRect dockScreen = ScreenPixelRect(dockFrame);
        PixelRect videoScreen = ScreenPixelRect(surface);
        PixelRect videoIntersection = dockScreen.Intersect(videoScreen);
        Window? companionWindow = CompanionWindow(viewer);
        PixelRect? companionScreen = companionWindow is { IsVisible: true } ? ScreenPixelRect(companionWindow) : null;
        PixelRect? companionIntersection = companionScreen is { } cs ? dockScreen.Intersect(cs) : null;

        Console.WriteLine("SMOKE gallery bottom dock video geometry: " + JsonSerializer.Serialize(new
        {
            tag,
            scale = window.RenderScaling,
            expectFallback,
            videoDipHeight = Math.Round(surface.Bounds.Height, 2),
            dockScreen = dockScreen.ToString(),
            videoScreen = videoScreen.ToString(),
            videoIntersection = videoIntersection.ToString(),
            companionScreen = companionScreen?.ToString(),
            companionIntersection = companionIntersection?.ToString()
        }));

        if (OperatingSystem.IsWindows())
        {
            Require(companionScreen.HasValue == !expectFallback, $"{tag}: unexpected companion visibility.");
            Require(videoIntersection.Width == 0 || videoIntersection.Height == 0,
                $"{tag}: Windows airspace violation — dock ({dockScreen}) overlaps native video ({videoScreen}) by {videoIntersection}.");
            if (companionIntersection is { } ci)
                Require(ci.Width == 0 || ci.Height == 0,
                    $"{tag}: Windows airspace violation — dock ({dockScreen}) overlaps companion overlay ({companionScreen}) by {ci}.");
        }
    }

    private static void AssertFullHidesNativeVideo(GalleryVideoPlayer player, Window? companion, string tag)
    {
        if (!OperatingSystem.IsWindows()) return;
        Control surface = VideoSurface(player);
        Require(!surface.IsVisible, $"{tag}: VideoView.IsVisible stayed true in Full mode.");
        Require(companion is { IsVisible: false }, $"{tag}: companion native overlay window stayed visible in Full mode.");
    }

    private static void AssertNativeVideoRestored(GalleryVideoPlayer player, Window? companion, string tag, bool expectFallback)
    {
        Control surface = VideoSurface(player);
        Require(surface.IsVisible && surface.IsEffectivelyVisible, $"{tag}: video surface was not restored after Full.");
        if (!OperatingSystem.IsWindows()) return;
        Require(companion != null && companion.IsVisible == !expectFallback,
            $"{tag}: unexpected companion visibility after leaving Full.");
    }

    private static Window? CompanionWindow(GalleryViewer viewer) =>
        TopLevel.GetTopLevel((Grid)typeof(GalleryViewer).GetField("_nativeVideoOverlay", Private)!.GetValue(viewer)!) is Window window
            && viewer.OwnsOverlayWindow(window) ? window : null;

    private static Control VideoSurface(GalleryVideoPlayer player) =>
        OperatingSystem.IsWindows()
            ? (Control)player.GetVisualDescendants().OfType<VideoView>().Single(v => v.Name == "GalleryNativeVideo")
            : player.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "GallerySoftwareVideo");

    private static PixelRect ScreenPixelRect(Control control)
    {
        PixelPoint topLeft = control.PointToScreen(default);
        PixelPoint bottomRight = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return new PixelRect(topLeft, new PixelSize(
            Math.Max(0, bottomRight.X - topLeft.X),
            Math.Max(0, bottomRight.Y - topLeft.Y)));
    }

    private static void AssertSamePlayer(GalleryViewer viewer, GalleryVideoPlayer expected, string tag)
    {
        GalleryVideoPlayer current = viewer.GetGalleryVisualDescendants().OfType<GalleryVideoPlayer>().Single();
        Require(ReferenceEquals(expected, current), $"{tag}: GalleryVideoPlayer instance was replaced during dock transition.");
    }

    private static async Task ClickControlAsync(MediaNativeInput native, GalleryViewer viewer, Control target)
    {
        await MediaInteractionSmokeHelpers.WaitForNativeTargetAsync(native, viewer, target,
            "Gallery bottom dock click target is unavailable: " + target.Name);
        if (target is Button button) await native.ClickButtonAsync(button);
        else await native.ClickAsync(target);
    }

    private static async Task WaitForDecodedFramesAsync(GalleryVideoPlayer player)
    {
        await UntilAsync(async () =>
        {
            GalleryVideoPlayer.PlaybackEvidence evidence = await InspectAsync(player);
            return evidence.HasPlayback && MediaInteractionSmokeHelpers.HasDecodedFrames(evidence);
        });
    }

    private static Task<GalleryVideoPlayer.PlaybackEvidence> InspectAsync(GalleryVideoPlayer player) =>
        player.InspectPlaybackAsync().WaitAsync(TimeSpan.FromSeconds(4));

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        host.Tabs.Single(tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static byte[] CreateImage()
    {
        using SKBitmap bitmap = new(640, 360);
        using (SKCanvas canvas = new(bitmap))
        {
            canvas.Clear(SKColors.DarkSlateBlue);
            using SKPaint paint = new() { Color = SKColors.Gold };
            canvas.DrawRect(40, 30, 180, 110, paint);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task ResizeWindowAsync(MainWindow window, int width, int height)
    {
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        await UntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
        await LayoutAsync(window);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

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
                throw new TimeoutException("Gallery bottom dock video smoke deadline.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Gallery bottom dock video smoke deadline.");
            await Task.Delay(50);
        }
    }
}
