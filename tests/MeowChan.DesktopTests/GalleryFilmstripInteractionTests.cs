using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryFilmstripInteractionTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "8200");

    [Fact]
    public void FilmstripKeepsTheSelectedMediumWhenMovedOrToggled() =>
        WithGalleryShell(1280, 800, async (main, _, viewer) =>
        {
            GalleryFilmstrip strip = viewer.Filmstrip;
            Assert.True(strip.IsEffectivelyVisible);
            Assert.True(strip.TranslatePoint(default, viewer)!.Value.Y > viewer.Bounds.Height / 2);
            Click(Find<Button>(viewer, "GalleryNext"));
            await BooruTestSupport.WaitAsync(() => strip.CurrentIndex == 1, "second medium selected");

            viewer.ChangeLayoutChoice(GalleryChromeMode.View,
                viewer.LayoutChoice(GalleryChromeMode.View) with { FilmstripDock = GalleryFilmstripDock.Top });
            Settle(main);
            Assert.True(strip.TranslatePoint(default, viewer)!.Value.Y < viewer.Bounds.Height / 2);

            viewer.FocusGallerySurface();
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.False(strip.IsEffectivelyVisible);
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.True(strip.IsEffectivelyVisible);
            Assert.Equal(1, strip.CurrentIndex);
            Assert.Same(strip, Assert.Single(viewer.GetGalleryVisualDescendants().OfType<GalleryFilmstrip>()));
            Assert.Empty(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
        });

    [Fact]
    public void FilmstripDimsItsNeighborsAndFocusStaysOnTheCurrentTile() =>
        WithGalleryShell(1280, 800, (main, _, viewer) =>
        {
            GalleryFilmstrip strip = viewer.Filmstrip;
            Panel[] neighbors = strip.GetVisualDescendants().OfType<Panel>()
                .Where(panel => panel.Classes.Contains("filmstrip-tile-dim")).ToArray();
            Assert.NotEmpty(neighbors);
            Assert.All(neighbors, panel => Assert.Equal(0.55d, panel.Opacity));

            Border Frame() => Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border =>
                border.Classes.Contains("tile-selection-ring") && border.Opacity == 1d);
            viewer.FocusGallerySurface();
            Settle(main);
            Assert.Equal(new Thickness(2), Frame().BorderThickness);
            Assert.Equal(new Thickness(1), Assert.IsType<Border>(Frame().Child).BorderThickness);
            Assert.True(strip.FocusCurrentTile(NavigationMethod.Tab));
            Settle(main);
            Assert.Contains("tile-keyboard-focus", Frame().Classes);
            Assert.Same(main.FindResource(main.ActualThemeVariant, "Workspace.FocusRing"), Frame().BorderBrush);
            Assert.Equal(Brushes.Transparent, strip.BorderBrush);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuickTagLoupeRoundTripAfterCollapsingThePanelTargetsTheNewMediumAndDisposesTheOldController(
        bool useKeyboard) => WithGalleryShell(800, 600, async (main, session, viewer) =>
    {
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry != null && viewer.TagsButton.IsEnabled,
            "first medium and its tags loaded");
        GalleryEntry first = viewer.CurrentEntry!;
        Assert.NotNull(first);

        // 1. Open the compact Tags sidebar for Medium 1.
        Click(viewer.ModeTagButton);
        await BooruTestSupport.WaitAsync(() => viewer.IsTagMode && viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "free Tag mode panel opened on first medium");
        Settle(main);

        GalleryTagPanelController oldController = viewer.TagPanelController!;
        Assert.Equal(first.EntryKey, oldController.Entry.EntryKey);
        QuickTagSurface oldSurface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.True(oldSurface.IsEffectivelyVisible && oldSurface.IsAttachedToVisualTree());
        Assert.True(viewer.Bounds.Width > 0 && viewer.Bounds.Width < GalleryViewer.CompactPostWidth);
        Assert.False(viewer.IsContextOverPicture);
        Assert.True(viewer.PanelSplitter.IsEffectivelyVisible);
        Assert.True(oldController.Session.Ready);
        CancellationToken oldWriteToken = oldController.WriteToken;
        RawInputModifiers primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        if (useKeyboard)
        {
            Press(main, Key.T, PhysicalKey.T, primary | RawInputModifiers.Shift);
            Assert.True(oldSurface.Input.IsKeyboardFocusWithin);
            Button close = Find<Button>(viewer, "GalleryReturnImage");
            Assert.True(close.Focus(NavigationMethod.Tab));
            Press(main, Key.Space, PhysicalKey.Space, RawInputModifiers.None);
        }
        else
        {
            Button close = Find<Button>(viewer, "GalleryReturnImage");
            Assert.True(close.IsEffectivelyVisible && close.IsEffectivelyEnabled);
            Click(close);
        }
        Settle(main);

        Assert.False(viewer.IsTagPanelOpen);
        Assert.Null(viewer.TagPanelController);
        Assert.False(oldSurface.IsAttachedToVisualTree());
        Assert.True(oldWriteToken.IsCancellationRequested);
        Assert.False(oldController.Session.Ready);
        Assert.True(viewer.IsTagMode, "Free Tag mode must survive collapsing its panel.");
        Assert.True(viewer.CanReopenTagInput, "Way back to tag input must remain available.");

        // Switch to the next medium while the tag panel is collapsed.
        Click(Find<Button>(viewer, "GalleryNext"));
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry != null && viewer.CurrentEntry.EntryKey != first.EntryKey,
            "switched to second medium");
        Settle(main);
        GalleryEntry second = viewer.CurrentEntry!;
        Assert.Null(viewer.TagPanelController);
        Assert.True(viewer.IsTagMode);
        await BooruTestSupport.WaitAsync(() => viewer.CanOpenTagInputNow, "tag input available on second medium");
        Settle(main);

        // Reopen Tag input via the platform's media.tags.edit shortcut or the tag-input button.
        if (useKeyboard)
        {
            Press(main, Key.T, PhysicalKey.T, primary | RawInputModifiers.Shift);
        }
        else
        {
            Assert.True(viewer.TagInputButton.IsEffectivelyVisible && viewer.TagInputButton.IsEffectivelyEnabled);
            Click(viewer.TagInputButton);
        }

        await BooruTestSupport.WaitAsync(() => viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "tag input reopened on second medium");
        Settle(main);

        Assert.Empty(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
        GalleryTagPanelController newController = Assert.IsType<GalleryTagPanelController>(viewer.TagPanelController);
        Assert.NotSame(oldController, newController);
        Assert.Equal(second.EntryKey, newController.Entry.EntryKey);
        CancellationToken newWriteToken = newController.WriteToken;
        Assert.False(newWriteToken.IsCancellationRequested);
        QuickTagSurface newSurface = Assert.IsType<QuickTagSurface>(viewer.TagSurface);
        Assert.True(newSurface.IsEffectivelyVisible && newSurface.IsAttachedToVisualTree());
        Assert.True(newSurface.Input.IsKeyboardFocusWithin,
            "Focus must move into the reopened tag input after placement.");

        // Writing a tag now targets ONLY Medium 2, never Medium 1, and does not advance any queue.
        await BooruTestSupport.WaitAsync(() => newSurface.Session.Ready && !newSurface.AwaitingFirstTarget
            && newSurface.CanEditTarget?.Invoke() == true,
            "the reopened tag input's target");
        string tagName = useKeyboard ? "quick_tag_key_second" : "quick_tag_mouse_second";
        newSurface.Input.Text = tagName;
        Assert.True(await newSurface.CommitTypedAsync());
        Settle(main);

        PrivateTagStoreSnapshot snapshot = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Empty(snapshot.TagsOf(MediaTagSubjects.Of(first)!));
        Assert.Equal(tagName, Assert.Single(snapshot.TagsOf(MediaTagSubjects.Of(second)!)).Name.Display);
        Assert.Equal(second.EntryKey, viewer.CurrentEntry!.EntryKey);
    });

    private static void WithGalleryShell(int width, int height,
        Func<MainWindow, DesktopSessionHost, GalleryViewer, Task> exercise) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"),
                FirstRunSetupVersion = 1,
                Language = "en",
                WorkspaceMode = "Advanced",
                WindowWidth = width,
                WindowHeight = height,
                DownloadsPaused = true,
                SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);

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
            await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count >= 2, "two gallery entries");
            Settle(main);

            await exercise(main, session, viewer);
        });

    private static async Task SeedThreadAsync(string profile)
    {
        string media = Path.Combine(profile, "GalleryFilmstripInteractionFixture");
        Directory.CreateDirectory(media);

        byte[] firstPng = CreatePng(640, 360, SKColors.CornflowerBlue);
        byte[] secondPng = CreatePng(640, 360, SKColors.DarkOrange);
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

        CapturedAttachment a1 = Attach("8200", "m1", "first.png", firstPng);
        CapturedAttachment a2 = Attach("8201", "m2", "second.png", secondPng);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        List<CapturedPost> posts =
        [
            new CapturedPost("8200", 0, PostFieldPresence.All, Author: "Anonymous", Subject: "Interaction Thread",
                Html: "<p>First interaction post.</p>", Attachments: [a1]),
            new CapturedPost("8201", 1, PostFieldPresence.All, Author: "Anonymous",
                Html: "<p>Second interaction post.</p>", Attachments: [a2]),
            new CapturedPost("8202", 2, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Third interaction post.</p>"),
            new CapturedPost("8203", 3, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fourth interaction post.</p>"),
            new CapturedPost("8204", 4, PostFieldPresence.All, Author: "Anonymous", Html: "<p>Fifth interaction post.</p>")
        ];

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, "https://boards.4chan.org/g/thread/8200",
            "Interaction Thread", ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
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
