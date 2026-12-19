using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class GalleryScrubSlideshowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StationaryPointerKeepsThePreviewAndTransportInPlace(bool overlay) =>
        WithVideo(overlay, (viewer, host, seek, slideshow) =>
        {
            var before = Positions(viewer, host, seek);
            Point pointer = seek.TranslatePoint(new Point(seek.Bounds.Width * HoverFraction, seek.Bounds.Height / 2), host)!.Value;
            // Enter the track, move within the warmed slot, then leave the mouse stationary.
            host.MouseMove(pointer - new Vector(2, 0));
            host.MouseMove(pointer);
            Assert.True(seek.IsPointerOver);
            BooruComponentDispatcher.WaitUntil(() => host.OpenedPopups.Any(p => p.Name == "GalleryVideoScrubPreview"), "scrub preview");
            Popup preview = Assert.Single(host.OpenedPopups, p => p.Name == "GalleryVideoScrubPreview");
            int closes = 0;
            preview.Closed += (_, _) => ++closes;
            for (int tick = 0; tick < 4; tick++)
            {
                Tick(viewer, host);
                Assert.Equal(before, Positions(viewer, host, seek));
                Assert.True(seek.IsPointerOver);
                Assert.True(preview.IsOpen);
                Assert.Equal(0, closes);
                Assert.False(slideshow.IsAdvanceHeld);
                Assert.True(slideshow.IsRunning);
            }
            host.MouseMove(new Point(120, 120));
            Assert.False(preview.IsOpen);
            Assert.Equal(1, closes);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MenuAndOwnedDialogHoldAdvanceWithoutMovingTheTransport(bool overlay, bool dialog) =>
        WithVideo(overlay, (viewer, host, seek, slideshow) =>
        {
            var before = Positions(viewer, host, seek);
            void Check(bool held)
            {
                ContextGestures.Settle(host);
                Tick(viewer, host);
                Assert.True(slideshow.IsRunning);
                Assert.Equal(held, slideshow.IsAdvanceHeld);
                Assert.Equal(held, viewer.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == GalleryPlaybackCatalog.Get("viewer.playback.status.menu")));
                Assert.Equal(before, Positions(viewer, host, seek));
            }

            if (dialog)
            {
                Window child = new() { Width = 180, Height = 100 };
                child.Show(host);
                try { Check(true); }
                finally { child.Close(); }
            }
            else
            {
                Assert.True(viewer.SetSlideshowMenuOpen(true));
                Check(true);
                Assert.True(viewer.SetSlideshowMenuOpen(false));
            }
            Check(false);
        });

    private static (Point Seek, Point Toolbar) Positions(GalleryViewer viewer, Window host, Slider seek) =>
        (seek.TranslatePoint(default, host)!.Value, viewer.SlideshowMenuButton.TranslatePoint(default, host)!.Value);

    private static void Tick(GalleryViewer viewer, Window host)
    {
        Invoke(viewer, "OnViewerInteractionTick");
        ContextGestures.Settle(host);
        ContextGestures.CommitRender(host);
    }

    private const double HoverFraction = 0.52;
    private const long DurationMs = 12_000;

    private static void WithVideo(bool overlay, Action<GalleryViewer, Window, Slider, GallerySlideshowController> test) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            const string file = "gallery-playback-vp8.webm";
            string path = Path.Combine(profile.Path, file);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), path);
            byte[] bytes = File.ReadAllBytes(path);
            MediaAssetReference asset = new(file, file, "original", file, path, bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)), "", file, true);
            MediaAssetSnapshot manifest = new(profile.Path, MediaManifestStatus.Available, 1, "fixture", [asset]);
            GalleryEntry entry = new(new(new("fixture", "gallery", "1"), profile.Path, file), manifest, asset, null, null, false, false);

            GalleryViewer viewer = new();
            Window host = new() { Width = 1280, Height = 720, Content = viewer, Classes = { MotionPolicy.OffClass } };
            try
            {
                host.Show();
                host.PlatformImpl!.Activated?.Invoke();
                viewer.SetLayoutChoice(GalleryChromeMode.View, new(Filmstrip: false, Info: false, Hints: false));
                viewer.SetPosition("1 / 2", false, true);

                // Stand in for LibVLC's admission and readiness. Use the actual player, verified video,
                // warm scrub session, pointer routing, popup, slideshow controller and footer layout.
                GalleryVideoPlayer player = new(0, forceSoftwareVideo: true);
                Set(viewer, "_video", player);
                Set(viewer, "_entry", entry);
                Get<Grid>(viewer, "_viewport").Children.Add(player);
                viewer.ConfigurePlayback(new(GalleryPlaybackMode.Slideshow, OverlayControls: overlay));
                Invoke(viewer, "BeginSlideshowMedia", entry);
                var lifetime = Get<VideoPlaybackLifetime>(player, "_lifetime");
                var request = lifetime.AcceptShow(CancellationToken.None)!;
                lifetime.FinishShow(request);
                using SKBitmap frame = new(160, 90);
                frame.Erase(SKColors.SteelBlue);
                using SKData png = frame.Encode(SKEncodedImageFormat.Png, 100);
                viewer.ConfigureScrubPreview(new(Path.Combine(profile.Path, "scrub"), VideoScrubPreviewOptions.Default,
                    readOverride: (_, _) => Task.FromResult<byte[]?>(png.ToArray())));
                Invoke(player, "BeginScrubSession", entry, request.Generation);
                var session = Get<VideoScrubPreviewSession>(player, "_scrubSession");
                Assert.NotNull(BooruComponentDispatcher.Wait(session.GetAsync(HoverFraction, TimeSpan.FromMilliseconds(DurationMs), CancellationToken.None)));
                Set(player, "_length", DurationMs);
                Set(player, "_canSeek", true);
                Set(player, "_isPlaying", true);
                Invoke(player, "EnableTransport", true);
                Set(viewer, "_videoReadyRequest", viewer.MediaRequestGeneration);
                var slideshow = Get<GallerySlideshowController>(viewer, "_slideshow");
                slideshow.VideoReady(Get<long>(viewer, "_slideshowGeneration"));
                BooruComponentDispatcher.Wait(viewer.ExecutePlaybackActionAsync("gallery.slideshow-toggle"));
                Tick(viewer, host);
                Slider seek = Get<Slider>(player, "_seek");
                Assert.True(seek.IsEffectivelyVisible && seek.IsEffectivelyEnabled && seek.Bounds.Width > 0);
                Assert.True(viewer.SlideshowMenuButton.IsEffectivelyVisible);
                Assert.True(slideshow.IsRunning && !slideshow.IsAdvanceHeld);
                test(viewer, host, seek, slideshow);
            }
            finally
            {
                try { BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask()); }
                finally { host.Close(); }
            }
        });

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Private)!.GetValue(target)!;
    private static void Set(object target, string field, object value) => target.GetType().GetField(field, Private)!.SetValue(target, value);
    private static void Invoke(object target, string method, params object[] args) =>
        target.GetType().GetMethod(method, Private)!.Invoke(target, args);
}
