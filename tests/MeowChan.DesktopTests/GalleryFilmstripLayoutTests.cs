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

[Collection("Avalonia global state")]
public sealed class GalleryFilmstripLayoutTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Gap = WorkspaceMetrics.GalleryChromeGap;
    private const double Tolerance = 0.75;
    private static readonly ResourceId ThreadId = new("4chan", "g", "8100");

    [Theory]
    [InlineData(1380)]
    [InlineData(1000)]
    public void F1FullHeightInspectorAndFlushFooterSurviveWithFilmstripAndFooterHidden(int width) =>
        WithGalleryShell(width, 800, new Config(), async (main, viewer) =>
        {
            await SetInspectorOpenAsync(main, viewer, open: true);
            viewer.ConfigurePlayback(new GalleryPlaybackPreferences(OverlayControls: false, AutoHideControls: false));
            Settle(main);

            Border panel = Find<Border>(viewer, "GalleryContext");
            Border info = Find<Border>(viewer, "GalleryOverlayInfo");
            Assert.Empty(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            Assert.True(viewer.Filmstrip.IsEffectivelyVisible);

            Rect panelDocked = RectIn(panel, viewer);
            AssertNear(Gap, panelDocked.Top, $"F1 panel top at {width}");
            AssertNear(viewer.Bounds.Width - Gap, panelDocked.Right, $"F1 panel right at {width}");
            AssertNear(viewer.Bounds.Height - Gap, panelDocked.Bottom, $"F1 panel bottom at {width}");
            AssertNear(panelDocked.Bottom, RectIn(info, viewer).Bottom, $"F1 info bottom flush at {width}");
            Assert.True(RectIn(viewer.Filmstrip, viewer).Right <= panelDocked.Left + Tolerance);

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
        Func<MainWindow, GalleryViewer, Task> exercise) =>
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

            await exercise(main, viewer);
        });

    private static async Task SeedThreadAsync(string profile)
    {
        string media = Path.Combine(profile, "GalleryFilmstripLayoutFixture");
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

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);

    private static Rect RectIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void AssertNear(double expected, double actual, string label) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance,
            $"{label}: expected {expected:0.##}, actual {actual:0.##} (tolerance {Tolerance:0.##}).");

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
