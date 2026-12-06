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

/// <summary>
/// BD-08 interaction, filmstrip transfer, shortcut routing, overlay coordination and Q1-L tests:
/// - Rail / half / full / hidden transitions and independent filmstrip toggle when hidden.
/// - Single GalleryFilmstrip instance transfer between Bottom/Top band and Media tab, preserving selection.
/// - Shift+L hidden filmstrip keeps Posts usable and offers a localized restore button in Media tab.
/// - Default and rebound dock.bottom.toggle (single-fire across tunnel/bubble), Ctrl+Tab only while focused
///   in dock, and Esc chain (Full -> Half -> Overlay -> Focus return, never closing the gallery).
/// - 800x600 single-overlay mutual exclusion and wide -> narrow resize focus priority.
/// - Critical Q1-L workflow: Tag input -> Dock -> switch medium -> Tag input (mouse and keyboard), verifying
///   controller disposal, free Tag mode retention, exact new-medium targeting and no stale write.
/// </summary>
[Collection("Avalonia global state")]
public sealed class GalleryBottomDockInteractionTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "8200");

    [Fact]
    public void DockStatesCycleRailHalfFullHiddenAndFilmstripWorksWhileDockHidden() =>
        WithGalleryShell(1280, 800, (main, _, viewer, dock) =>
        {
            Assert.True(dock.Plan.IsRail);

            // Rail -> Half via the Media tab.
            Click(Find<Button>(dock, "BottomDockTab_media"));
            Settle(main);
            Assert.True(dock.Plan.IsPinned);

            // Half -> Full via Full button.
            Click(Find<Button>(dock, "BottomDockFull"));
            Settle(main);
            Assert.True(dock.Plan.IsFull);

            // Full -> Half via Half button.
            Click(Find<Button>(dock, "BottomDockHalf"));
            Settle(main);
            Assert.True(dock.Plan.IsPinned);

            // Half -> Rail via the close button.
            Click(Find<Button>(dock, "BottomDockClose"));
            Settle(main);
            Assert.True(dock.Plan.IsRail);

            // The tab reopens it after closing, and the same close button can then hide the rail.
            Click(Find<Button>(dock, "BottomDockTab_media"));
            Settle(main);
            Assert.True(dock.Plan.IsPinned);
            Click(Find<Button>(dock, "BottomDockClose"));
            Settle(main);
            Assert.True(dock.Plan.IsRail);
            Click(Find<Button>(dock, "BottomDockClose"));
            Settle(main);
            Assert.Equal(DockMode.Hidden, dock.Plan.Placement.Mode);
            Assert.Equal(0, dock.Plan.ReservedHeight);

            // While dock is Hidden, independent filmstrip toggle (Shift+L) stays effective.
            bool wantedBefore = viewer.FilmstripWanted;
            viewer.FocusGallerySurface();
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.Equal(!wantedBefore, viewer.FilmstripWanted);
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.Equal(wantedBefore, viewer.FilmstripWanted);
            Assert.True(viewer.IsFilmstripVisible);
            return Task.CompletedTask;
        });

    [Fact]
    public void FilmstripMigratesAsOneInstanceAcrossBottomTopAndMediaTabAndShiftLOffersRestore() =>
        WithGalleryShell(1280, 800, async (main, _, viewer, dock) =>
        {
            GalleryFilmstrip original = viewer.Filmstrip;
            Border dockBody = Find<Border>(dock, "BottomDockBody");
            BottomDockTab mediaTab = FindTab(dock, "media");
            BottomDockTab postsTab = FindTab(dock, "post");

            // Default Bottom position on Rail: own band above rail (>= 48 + 8 = 56 DIP).
            Assert.True(dock.Plan.IsRail);
            Assert.True(original.IsEffectivelyVisible);
            Assert.False(dockBody.IsVisualAncestorOf(original));
            Assert.True(original.Bounds.Height >= GalleryFilmstripPlan.BandHeight(Config.GalleryFilmstripHeightMinimum) - 0.75,
                $"Filmstrip band height {original.Bounds.Height:0.##} below minimum band height.");

            // Move to second medium to ensure selection survives migration.
            Click(Find<Button>(viewer, "GalleryNext"));
            await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.CurrentIndex == 1, "second medium selected");
            Settle(main);

            // Open Media tab: exact same GalleryFilmstrip instance moves into BottomDockBody with selection preserved.
            dock.Open(mediaTab.Id, focusDock: false);
            Settle(main);
            Assert.Same(original, viewer.Filmstrip);
            Assert.True(dockBody.IsVisualAncestorOf(original), "Media tab must host the existing GalleryFilmstrip instance.");
            Assert.Equal(1, original.CurrentIndex);

            // Switch to Posts tab: bottom filmstrip band releases its space (not duplicated above Posts).
            dock.SelectTab(postsTab.Id);
            Settle(main);
            Assert.False(dockBody.IsVisualAncestorOf(original));
            Assert.False(original.IsEffectivelyVisible, "Bottom filmstrip band must release space while Posts tab is open.");

            // Collapse back to Rail: same instance returns to its band above the rail.
            dock.CollapseToRail();
            Settle(main);
            Assert.Same(original, viewer.Filmstrip);
            Assert.False(dockBody.IsVisualAncestorOf(original));
            Assert.True(original.IsEffectivelyVisible);
            Assert.Equal(1, original.CurrentIndex);

            // Top position: stays at Top on Rail and during Posts, moves into Media tab only while Media is open, then returns Top.
            viewer.ChangeLayoutChoice(GalleryChromeMode.View,
                viewer.LayoutChoice(GalleryChromeMode.View) with { FilmstripDock = GalleryFilmstripDock.Top });
            Settle(main);
            Assert.True(original.IsEffectivelyVisible);
            double topYOnRail = original.TranslatePoint(default, viewer)!.Value.Y;
            Assert.True(topYOnRail < viewer.Bounds.Height / 2, $"Expected Top filmstrip on rail, got Y={topYOnRail:0.#}.");

            dock.Open(postsTab.Id, focusDock: false);
            Settle(main);
            Assert.True(original.IsEffectivelyVisible, "Top filmstrip must stay visible while Posts tab is open.");
            Assert.False(dockBody.IsVisualAncestorOf(original));

            dock.SelectTab(mediaTab.Id);
            Settle(main);
            Assert.Same(original, viewer.Filmstrip);
            Assert.True(dockBody.IsVisualAncestorOf(original), "Top filmstrip must migrate into open Media tab.");

            dock.CollapseToRail();
            Settle(main);
            Assert.False(dockBody.IsVisualAncestorOf(original));
            Assert.True(original.IsEffectivelyVisible);
            double restoredTopY = original.TranslatePoint(default, viewer)!.Value.Y;
            Assert.True(restoredTopY < viewer.Bounds.Height / 2, $"Top filmstrip did not return to Top (Y={restoredTopY:0.#}).");

            // Shift+L turns filmstrip off: tab strip and Posts stay usable; explicit Media tab offers a restore button.
            viewer.FocusGallerySurface();
            Press(main, Key.L, PhysicalKey.L, RawInputModifiers.Shift);
            Assert.False(viewer.FilmstripWanted);
            Assert.False(original.IsEffectivelyVisible);

            dock.Open(postsTab.Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsBodyOpen);

            dock.SelectTab(mediaTab.Id);
            Settle(main);
            Button restoreButton = Assert.Single(dockBody.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Click(restoreButton);
            Settle(main);
            Assert.True(viewer.FilmstripWanted, "Localized restore switch in Media tab must re-enable filmstrip.");
            Assert.True(original.IsEffectivelyVisible);
        });

    [Fact]
    public void ReboundToggleShortcutControlTabAndEscapeChainFireOnceAndNeverCloseGallery() =>
        WithGalleryShell(1280, 800, async (main, _, viewer, dock) =>
        {
            ShortcutBindingsSection originalBindings = ShortcutService.CurrentSection;
            ContentControl galleryHost = main.FindControl<ContentControl>("GalleryHost")!;
            BottomDockTab mediaTab = FindTab(dock, "media");
            BottomDockTab postsTab = FindTab(dock, "post");
            try
            {
                // Rebind dock.bottom.toggle to Primary+Shift+Y.
                ShortcutService.Publish(originalBindings.Set("dock.bottom.toggle",
                    [ShortcutGesture.Parse("Primary+Shift+Y")]));
                Settle(main);

                viewer.FocusGallerySurface();
                Settle(main);
                Assert.True(dock.Plan.IsRail);

                // Old default Ctrl+Shift+B must no longer toggle the dock.
                Press(main, Key.B, PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.True(dock.Plan.IsRail);

                // Rebound Ctrl+Shift+Y opens and focuses dock ONCE (never double-toggled by tunnel + bubble).
                Press(main, Key.Y, PhysicalKey.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.True(dock.Plan.IsPinned, "Rebound dock.bottom.toggle did not open dock on single press.");
                Assert.True(dock.IsFocusWithinDock, "Rebound dock.bottom.toggle did not focus inside dock.");

                // Ctrl+Tab cycles tabs ONLY while focus is inside the dock.
                string firstTab = dock.ActiveTabId!;
                Press(main, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
                string secondTab = dock.ActiveTabId!;
                Assert.NotEqual(firstTab, secondTab);
                Assert.Contains(secondTab, new[] { mediaTab.Id, postsTab.Id });
                Press(main, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.Equal(firstTab, dock.ActiveTabId);

                // Escape chain: Full -> Half -> Focus back to viewer (never closes dock or gallery).
                dock.ToggleFull();
                Settle(main);
                Assert.True(dock.Plan.IsFull);

                Press(main, Key.Escape, PhysicalKey.Escape);
                Assert.True(dock.Plan.IsPinned, "First Esc from Full must return to Half.");
                Assert.True(galleryHost.IsVisible, "Esc from Full must not close gallery.");

                Press(main, Key.Escape, PhysicalKey.Escape);
                Assert.False(dock.IsFocusWithinDock, "Esc from Half must return focus to gallery.");
                Assert.True(dock.Plan.IsPinned, "Esc from pinned Half must not close the dock.");
                Assert.True(galleryHost.IsVisible, "Esc from pinned Half must not close gallery.");

                // With focus outside dock (on picture), Ctrl+Tab must NOT switch dock tabs.
                string tabBefore = dock.ActiveTabId!;
                Press(main, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Control);
                Assert.Equal(tabBefore, dock.ActiveTabId);

                // Rebound shortcut from picture focuses dock; pressing again while focused collapses to Rail once.
                Press(main, Key.Y, PhysicalKey.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.True(dock.IsFocusWithinDock);
                Press(main, Key.Y, PhysicalKey.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.True(dock.Plan.IsRail);
                Assert.False(dock.IsFocusWithinDock);
                Assert.True(galleryHost.IsVisible);

                // Compact overlay Esc at 800x600: dismisses overlay to rail and restores focus without closing gallery.
                Resize(main, 800, 600);
                Press(main, Key.Y, PhysicalKey.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.True(dock.Plan.IsOverlay);
                Assert.True(dock.IsFocusWithinDock);

                Press(main, Key.Escape, PhysicalKey.Escape);
                Assert.True(dock.Plan.IsRail, "Esc on transient overlay must return to rail.");
                Assert.False(dock.IsOverlayOpen);
                Assert.False(dock.IsFocusWithinDock);
                Assert.True(galleryHost.IsVisible, "Esc on transient overlay must not close gallery.");
            }
            finally
            {
                ShortcutService.Publish(originalBindings);
            }
        });

    [Fact]
    public void Compact800x600AllowsAtMostOneTransientOverlayAndResizeRespectsFocusedPanel() =>
        WithGalleryShell(800, 600, async (main, _, viewer, dock) =>
        {
            Border panel = Find<Border>(viewer, "GalleryContext");
            ToggleButton contextToggle = Find<ToggleButton>(viewer, "GalleryToggleContext");
            BottomDockTab postsTab = FindTab(dock, "post");

            // Right overlay open -> opening bottom dock overlay closes right overlay first.
            Click(contextToggle);
            await BooruTestSupport.WaitAsync(() => panel.IsEffectivelyVisible, "right overlay open");
            Assert.True(viewer.IsContextOverPicture);

            dock.Open(postsTab.Id, focusDock: true);
            Settle(main);
            Assert.True(dock.IsOverlayOpen);
            Assert.False(panel.IsEffectivelyVisible, "Right overlay must yield before bottom dock overlay opens.");

            // Opening right overlay while bottom dock overlay is open closes bottom overlay first.
            Click(contextToggle);
            await BooruTestSupport.WaitAsync(() => panel.IsEffectivelyVisible, "right overlay reopened");
            Settle(main);
            Assert.False(dock.IsOverlayOpen, "Bottom overlay must close before right overlay opens.");

            // Resize from wide (both pinned) to narrow (800x600):
            // 1) Without focus in either panel, bottom dock rests on rail.
            Resize(main, 1280, 800);
            if (!panel.IsEffectivelyVisible)
            {
                Click(contextToggle);
                await BooruTestSupport.WaitAsync(() => panel.IsEffectivelyVisible, "docked inspector open");
            }
            dock.Open(postsTab.Id, focusDock: false);
            Settle(main);
            Assert.True(dock.Plan.IsPinned && panel.IsEffectivelyVisible);

            viewer.FocusGallerySurface();
            Settle(main);
            Resize(main, 800, 600);
            Assert.False(dock.IsOverlayOpen, "Unfocused bottom dock must rest on rail when shrinking into narrow mode.");
            Assert.False(panel.IsEffectivelyVisible && dock.IsOverlayOpen, "Never two simultaneous overlays.");

            // 2) Focus inside bottom dock -> bottom dock keeps priority over right panel on shrink.
            Resize(main, 1280, 800);
            if (!panel.IsEffectivelyVisible)
            {
                Click(contextToggle);
                await BooruTestSupport.WaitAsync(() => panel.IsEffectivelyVisible, "docked inspector reopened");
            }
            dock.Open(postsTab.Id, focusDock: true);
            Settle(main);
            Assert.True(dock.IsFocusWithinDock);

            Resize(main, 800, 600);
            Assert.False(panel.IsEffectivelyVisible && dock.IsOverlayOpen, "Never two simultaneous overlays after dock-focused shrink.");
            Assert.True(dock.IsOverlayOpen, "Focused bottom dock must retain priority when shrinking into narrow mode.");
            Assert.False(panel.IsEffectivelyVisible, "Unfocused right panel must yield when focused dock shrinks into narrow mode.");

            // 3) Focus inside right inspector -> right panel keeps priority and bottom dock rests on rail on shrink.
            Resize(main, 1280, 800);
            if (!panel.IsEffectivelyVisible)
            {
                Click(contextToggle);
                await BooruTestSupport.WaitAsync(() => panel.IsEffectivelyVisible, "docked inspector reopened for focus priority");
            }
            dock.Open(postsTab.Id, focusDock: false);
            Settle(main);
            Control panelFocusable = panel.GetVisualDescendants().OfType<Control>()
                .First(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled);
            Assert.True(panelFocusable.Focus(NavigationMethod.Tab));
            Settle(main);

            Resize(main, 800, 600);
            Assert.False(panel.IsEffectivelyVisible && dock.IsOverlayOpen, "Never two simultaneous overlays after inspector-focused shrink.");
            Assert.True(panel.IsEffectivelyVisible, "Focused right panel must retain priority when shrinking into narrow mode.");
            Assert.False(dock.IsOverlayOpen, "Unfocused bottom dock must rest on rail when right panel has focus.");
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuickTagLoupeRoundTripTagInputToDockToNextMediumToTagInputTargetsNewMediumAndDisposesOldController(
        bool useKeyboard) => WithGalleryShell(800, 600, async (main, session, viewer, dock) =>
    {
        BottomDockTab mediaTab = FindTab(dock, "media");
        GalleryEntry first = viewer.CurrentEntry!;
        Assert.NotNull(first);

        // 1. Open free Tag mode input on Medium 1 (at 800x600 right tag panel is a transient overlay).
        Click(viewer.ModeTagButton);
        await BooruTestSupport.WaitAsync(() => viewer.IsTagMode && viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "free Tag mode panel opened on first medium");
        Settle(main);

        GalleryTagPanelController oldController = viewer.TagPanelController!;
        Assert.Equal(first.EntryKey, oldController.Entry.EntryKey);

        // 2. Open bottom dock overlay via mouse click or keyboard shortcut.
        if (useKeyboard)
        {
            Press(main, Key.B, PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
        }
        else
        {
            Click(Find<Button>(dock, "BottomDockTab_" + mediaTab.Id));
            Settle(main);
        }

        // Right tag overlay must close, release its controller, and keep free Tag mode alive (Q1-L).
        Assert.True(dock.IsOverlayOpen, "Bottom dock overlay did not open.");
        Assert.False(viewer.IsTagPanelOpen, "Right tag overlay stayed open alongside bottom dock overlay.");
        Assert.Null(viewer.TagPanelController);
        Assert.True(viewer.IsTagMode, "Free Tag mode must survive collapsing its overlay panel for the dock.");
        Assert.True(viewer.CanReopenTagInput, "Way back to tag input must remain available.");

        // 3. Switch to Medium 2 while bottom dock is open.
        Click(Find<Button>(viewer, "GalleryNext"));
        await BooruTestSupport.WaitAsync(() => viewer.CurrentEntry != null && viewer.CurrentEntry.EntryKey != first.EntryKey,
            "switched to second medium");
        Settle(main);
        GalleryEntry second = viewer.CurrentEntry!;
        Assert.Null(viewer.TagPanelController);
        Assert.True(viewer.IsTagMode);

        // 4. Reopen Tag input via keyboard (media.tags.edit = Ctrl+Shift+T) or mouse (TagInputButton).
        if (useKeyboard)
        {
            Press(main, Key.T, PhysicalKey.T, RawInputModifiers.Control | RawInputModifiers.Shift);
        }
        else
        {
            Assert.True(viewer.CanOpenTagInputNow, "CanOpenTagInputNow must be true on second medium.");
            if (viewer.TagInputButton.IsEffectivelyVisible)
                Click(viewer.TagInputButton);
            else
                Assert.True(viewer.ReopenTagInput());
            Settle(main);
        }

        await BooruTestSupport.WaitAsync(() => viewer.IsTagPanelOpen && viewer.TagPanelController != null,
            "tag input reopened on second medium");
        Settle(main);

        Assert.False(dock.IsOverlayOpen, "Reopening tag input must dismiss bottom dock overlay first.");
        Assert.NotSame(oldController, viewer.TagPanelController);
        Assert.Equal(second.EntryKey, viewer.TagPanelController!.Entry.EntryKey);
        Assert.NotNull(viewer.TagSurface);
        Assert.True(viewer.TagSurface!.Input.IsKeyboardFocusWithin,
            "Focus must move into the reopened tag input after placement.");

        // Writing a tag now targets ONLY Medium 2, never Medium 1, and does not advance any queue.
        string tagName = useKeyboard ? "bd08_key_second" : "bd08_mouse_second";
        await viewer.TagSurface.Session.AddAsync(tagName);
        Settle(main);

        PrivateTagStoreSnapshot snapshot = Assert.IsType<PrivateTagStoreSnapshot>(session.GetPrivateTagSnapshot().Snapshot);
        Assert.Empty(snapshot.TagsOf(MediaTagSubjects.Of(first)!));
        Assert.Equal(tagName, Assert.Single(snapshot.TagsOf(MediaTagSubjects.Of(second)!)).Name.Display);
        Assert.Equal(second.EntryKey, viewer.CurrentEntry!.EntryKey);
    });

    private static void WithGalleryShell(int width, int height,
        Func<MainWindow, DesktopSessionHost, GalleryViewer, BottomDockHost, Task> exercise) =>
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

            BottomDockHost dock = Assert.Single(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            await exercise(main, session, viewer, dock);
        });

    private static async Task SeedThreadAsync(string profile)
    {
        string media = Path.Combine(profile, "GalleryBottomDockInteractionFixture");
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

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        Assert.Single(host.Tabs, tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static T Find<T>(GalleryViewer viewer, string name) where T : Control =>
        Assert.Single(viewer.GetGalleryVisualDescendants().OfType<T>(), control => control.Name == name);

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Settle(window);
    }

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
