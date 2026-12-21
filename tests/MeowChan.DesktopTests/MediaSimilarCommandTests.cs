using MeowChan.Tests.Shared;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Semi.Avalonia.DataGrid;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// Package S1 (dock-concept 1.2.0): generic rebindable command <c>media.similar.find</c> with default
/// platform shortcuts (Win/Linux Alt+S, macOS Ctrl+Cmd+S), generic labels across all 12 languages,
/// tool buttons, context menus, authorization gates, and keyboard reachability across Media, Gallery,
/// Tagging, Reader, Archive, and Booru.
/// </summary>
[Collection("Localization")]
public sealed class MediaSimilarCommandTests : IDisposable
{
    private const string CommandId = "media.similar.find";
    private static readonly ResourceId ArchiveThreadId = new("fixture", "g", "42");
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);

    private readonly string _language = Texts.Language;
    private readonly ShortcutBindingsSection _shortcuts = ShortcutService.CurrentSection.Clone();

    public MediaSimilarCommandTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        ShortcutService.Publish(_shortcuts);
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void CommandCatalogAndAllLanguagePacksUseGenericMediaNaming()
    {
        CommandDefinition command = CommandCatalog.Get(CommandId);
        Assert.Equal(CommandId, PhotoSimilarityMenu.CommandId);
        Assert.Equal(CommandId, PhotoSimilarityMenu.ActionId);
        Assert.Equal("command.media.similar.find", command.LabelKey);
        Assert.Equal("search", command.Icon);
        Assert.Equal(PhotoSimilarityMenu.Icon, command.Icon);
        Assert.True(command.IsImplemented);
        Assert.Equal(CommandAvailability.Contextual, command.Availability);

        foreach (string context in new[] { "media", "gallery", "reader", "archive", "tagging", "booru" })
        {
            Assert.Contains(context, command.ExecutionContexts);
            Assert.NotNull(ShortcutGroups.AreaOf(context));
        }

        string[] photoOnlyWords = ["photo", "foto", "写真", "사진", "照片"];
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(code);
            Assert.Equal(code, Texts.Language);
            Assert.Empty(Texts.Warnings);
            string? own = Texts.Own(command.LabelKey);
            Assert.False(string.IsNullOrWhiteSpace(own), $"{code}: missing {command.LabelKey}");
            Assert.Equal(own, CommandCatalog.Label(CommandId));
            Assert.EndsWith("…", own, StringComparison.Ordinal);
            Assert.DoesNotContain(" …", own, StringComparison.Ordinal);
            foreach (string forbidden in photoOnlyWords)
                Assert.DoesNotContain(forbidden, own, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(ShortcutPlatform.Windows, "Alt+S", Key.S, KeyModifiers.Alt)]
    [InlineData(ShortcutPlatform.Linux, "Alt+S", Key.S, KeyModifiers.Alt)]
    [InlineData(ShortcutPlatform.MacOS, "⌃⌘S", Key.S, KeyModifiers.Control | KeyModifiers.Meta)]
    public void DefaultShortcutsAreConflictFreeMacSafeYieldingAndRebindable(ShortcutPlatform platform, string expectedDisplay,
        Key expectedKey, KeyModifiers expectedModifiers)
    {
        Assert.True(EffectiveShortcutBindings.DefaultsRevision >= 38);
        EffectiveShortcutBindings defaults = EffectiveShortcutBindings.Build(null, platform);
        Assert.Empty(defaults.Issues);
        Assert.Equal(expectedDisplay, defaults.Display(CommandId));

        IReadOnlyList<ShortcutGesture> gestures = defaults.For(CommandId);
        ShortcutGesture gesture = Assert.Single(gestures);
        Assert.Null(EffectiveShortcutBindings.InvalidIssueReason(gesture, platform));
        Assert.False(EffectiveShortcutBindings.IsSingleCharacterKey(gesture));
        KeyGesture resolved = gesture.Resolve(platform);
        Assert.Equal(expectedKey, resolved.Key);
        Assert.Equal(expectedModifiers, resolved.KeyModifiers);
        if (platform == ShortcutPlatform.MacOS)
        {
            Assert.False(EffectiveShortcutBindings.IsMacSystemKey(resolved.Key, resolved.KeyModifiers));
            Assert.False(resolved.KeyModifiers.HasFlag(KeyModifiers.Alt));
        }

        KeyEventArgs press = new() { Key = expectedKey, KeyModifiers = expectedModifiers };
        foreach (string context in new[] { "media", "gallery", "reader", "archive", "tagging", "booru" })
            Assert.True(defaults.Matches(press, CommandId, context), context);

        // Non-single-character chord remains active when WCAG single-key shortcuts are disabled.
        EffectiveShortcutBindings noSingleKeys = EffectiveShortcutBindings.Build(
            new ShortcutBindingsSection().WithSingleKeyShortcuts(false), platform);
        Assert.Equal(expectedDisplay, noSingleKeys.Display(CommandId));

        // Yielding default: a pre-existing user binding on the default key keeps its key without blocking save.
        Assert.Contains(CommandId, EffectiveShortcutBindings.YieldingDefaultCommandIds);
        Assert.True(EffectiveShortcutBindings.YieldsOn(CommandId, platform));
        ShortcutBindingsSection saved = new ShortcutBindingsSection().Set("navigation.about", [gesture]);
        EffectiveShortcutBindings yielded = EffectiveShortcutBindings.Build(saved, platform);
        Assert.DoesNotContain(yielded.Issues, issue => issue.BlocksSave);
        Assert.Contains(yielded.Issues, issue => issue.CommandId == CommandId && issue.OtherCommandId == "navigation.about" && !issue.BlocksSave);
        Assert.Empty(yielded.For(CommandId));

        // Rebindable in ShortcutTableModel and EffectiveShortcutBindings.
        ShortcutTableModel table = ShortcutTableModel.Build(new ShortcutBindingsSection(), platform, ShortcutGroups.Gallery);
        ShortcutTableRow row = Assert.Single(table.Rows, candidate => candidate.CommandId == CommandId);
        Assert.True(row.IsEditable);
        Assert.True(row.IsBound);
        Assert.Equal(ShortcutGroups.Gallery, row.Group);

        ShortcutGesture customGesture = ShortcutGesture.Parse("F8");
        EffectiveShortcutBindings rebound = EffectiveShortcutBindings.Build(
            new ShortcutBindingsSection().Set(CommandId, [customGesture]), platform);
        Assert.Empty(rebound.Issues);
        Assert.True(rebound.Matches(new KeyEventArgs { Key = Key.F8 }, CommandId, "media"));
        Assert.False(rebound.Matches(press, CommandId, "media"));
    }

    [Fact]
    public void MediaPageRoutesDefaultAndReboundShortcutAcrossGridPanelAndSelectionButton() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        ShortcutService.Publish(new ShortcutBindingsSection());

        using MediaTileEnterTests.Fixture fixture = new();
        List<MediaLibraryEntry> found = [];
        fixture.Page.FindSimilarPhotosRequested = (entry, _) => found.Add(entry);

        KeyGesture defaultKey = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(CommandId)))
            .Resolve(EffectiveShortcutBindings.CurrentPlatform);

        // Grid: default shortcut invokes on single eligible tile.
        fixture.Grid.SelectedIndex = 1;
        fixture.Press(fixture.Container(1), defaultKey.Key, defaultKey.KeyModifiers);
        Assert.True(fixture.LastHandled);
        Assert.Same(fixture.Entries[1], Assert.Single(found));

        // Selection bar button is present, enabled for 1 eligible tile, carries shortcut tooltip and invokes.
        Button selSimilar = Assert.Single(fixture.Page.GetLogicalDescendants().OfType<Button>(),
            button => button.Name == "MediaSelectionFindSimilar");
        Assert.Equal("media.selection.similar", WorkViewElement.GetId(selSimilar));
        Assert.True(selSimilar.IsEnabled);
        Assert.Contains(EffectiveShortcutBindings.CurrentPlatform == ShortcutPlatform.MacOS ? "⌃⌘S" : "Alt+S",
            ToolTip.GetTip(selSimilar)?.ToString() ?? string.Empty, StringComparison.Ordinal);
        found.Clear();
        selSimilar.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Same(fixture.Entries[1], Assert.Single(found));

        // Grid multi-selection: refuses honestly with reason.
        found.Clear();
        fixture.Grid.Selection.SelectRange(0, 1);
        fixture.Press(fixture.Container(1), defaultKey.Key, defaultKey.KeyModifiers);
        Assert.True(fixture.LastHandled);
        Assert.Empty(found);
        Assert.Equal(MediaMenuReasons.SeveralSelected, fixture.SelectionNote);

        // Missing file: refuses honestly with NotSaved.
        fixture.Grid.Selection.Clear();
        fixture.Grid.SelectedIndex = MediaTileEnterTests.Fixture.MissingIndex;
        fixture.Press(fixture.Container(MediaTileEnterTests.Fixture.MissingIndex), defaultKey.Key, defaultKey.KeyModifiers);
        Assert.True(fixture.LastHandled);
        Assert.Empty(found);
        Assert.Equal(MediaMenuReasons.NotSaved, fixture.SelectionNote);

        // Media panel focus: routes to the panel's displayed medium.
        fixture.Grid.SelectedIndex = 0;
        fixture.ShowPanelOn(2);
        ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(fixture.PanelView);
        fixture.Press(panel.Frame, defaultKey.Key, defaultKey.KeyModifiers);
        Assert.True(fixture.LastHandled);
        Assert.Same(fixture.Entries[2], Assert.Single(found));

        // Rebinding updates both grid and panel routing immediately.
        found.Clear();
        ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandId, [ShortcutGesture.Parse("F8")]));
        fixture.Grid.SelectedIndex = 1;
        fixture.Press(fixture.Container(1), defaultKey.Key, defaultKey.KeyModifiers);
        Assert.Empty(found);
        fixture.Press(fixture.Container(1), Key.F8);
        Assert.True(fixture.LastHandled);
        Assert.Same(fixture.Entries[1], Assert.Single(found));

        found.Clear();
        // Selection updates the live panel too. Display a different row again to distinguish the two routes.
        fixture.ShowPanelOn(2);
        Assert.Same(panel, fixture.PanelView);
        Assert.Equal(1, fixture.Grid.SelectedIndex);
        fixture.Press(panel.Frame, Key.F8);
        Assert.True(fixture.LastHandled);
        Assert.Same(fixture.Entries[2], Assert.Single(found));
    });

    [Fact]
    public void GalleryViewerExposesOverflowButtonContextCommandGateAndRebindableShortcut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory directory = new();
        ShortcutService.Publish(new ShortcutBindingsSection());

        GalleryEntry photo = ImageEntry(directory.Path, "photo");
        GalleryEntry video = RawEntry(directory.Path, "clip.webm", [0x1A, 0x45, 0xDF, 0xA3]);
        bool allowed = true;
        GalleryViewer viewer = new() { AllowsMedia = _ => allowed };
        Window window = new() { Width = 1280, Height = 800, Content = viewer };
        List<GalleryEntry> requested = [];
        viewer.FindSimilarPhotosRequested += (entry, _) => requested.Add(entry);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            BooruComponentDispatcher.Wait(viewer.ShowAsync(photo, CancellationToken.None));
            Dispatcher.UIThread.RunJobs();

            // Overflow tool button registered in WorkViewPolicy with media.similar.find command.
            Assert.Same(viewer.FindSimilarButton, viewer.WorkViewControl("gallery.menu.find-similar"));
            Assert.Equal(CommandId, WorkViewPolicy.Get("gallery.menu.find-similar").CommandId);
            Assert.True(viewer.FindSimilarButton.IsEnabled);

            viewer.FindSimilarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(photo, Assert.Single(requested));

            // Context menu uses the unified catalog command ID rather than legacy phash.menu.findSimilar.
            viewer.Focus();
            Dispatcher.UIThread.RunJobs();
            viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = viewer });
            Dispatcher.UIThread.RunJobs();
            ContextMenu menu = Assert.IsType<ContextMenu>(viewer.MediaMenu);
            MenuItem similarItem = Assert.Single(MediaMenuBuilder.MenuItems(menu), item => Equals(item.Tag, CommandId));
            Assert.Equal(CommandId, AutomationProperties.GetAutomationId(similarItem));
            Assert.True(similarItem.IsEnabled);
            menu.Close();

            // Default shortcut routes on allowed photo and stops when content boundary revokes access.
            KeyGesture defaultKey = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(CommandId)))
                .Resolve(EffectiveShortcutBindings.CurrentPlatform);
            requested.Clear();
            KeyEventArgs press = new() { Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = viewer };
            viewer.RouteKeyForTests(press);
            Assert.True(press.Handled);
            Assert.Same(photo, Assert.Single(requested));

            requested.Clear();
            allowed = false;
            KeyEventArgs blockedPress = new() { Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = viewer };
            viewer.RouteKeyForTests(blockedPress);
            Assert.True(blockedPress.Handled);
            Assert.Empty(requested);
            allowed = true;

            // Rebinding applies to GalleryViewer immediately.
            ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandId, [ShortcutGesture.Parse("F8")]));
            KeyEventArgs oldPress = new() { Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = viewer };
            viewer.RouteKeyForTests(oldPress);
            Assert.Empty(requested);
            KeyEventArgs reboundPress = new() { Key = Key.F8, Source = viewer };
            viewer.RouteKeyForTests(reboundPress);
            Assert.True(reboundPress.Handled);
            Assert.Same(photo, Assert.Single(requested));

            // Video entry disables the button until video-poster similarity is merged.
            BooruComponentDispatcher.Wait(viewer.ShowAsync(video, CancellationToken.None));
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewer.FindSimilarButton.IsEnabled);
        }
        finally
        {
            window.Close();
            BooruComponentDispatcher.Wait(viewer.DisposeAsync().AsTask());
        }
    });

    [Fact]
    public void TaggingCommandsAndMenuUseSharedEligibilityAndCommandIdentity()
    {
        TagQueueItem photo = QueueItem(1, SavedMediaKind.Image);
        TagQueueItem photo2 = QueueItem(2, SavedMediaKind.Image);
        TagQueueItem video = QueueItem(3, SavedMediaKind.Video);
        TagQueueItem preview = QueueItem(4, SavedMediaKind.Image) with { Variant = ArchivePreviewMedia.Variant };
        TagQueueSnapshot queue = new(1, 0, Array.Empty<string>(), [photo, photo2, video, preview], TagQueueLoadState.Ready);
        IReadOnlyList<TaggingQueueRow> rows = TaggingQueueView.Rows(queue, TaggingQueueFilter.All);
        TaggingCapabilities wired = new(true, true, true, true, true, true, true, true, true, CanFindSimilar: true);
        TaggingCapabilities unwired = wired with { CanFindSimilar = false };

        Assert.True(TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, new(queue, TaggingQueueFilter.All, [rows[0]], rows[0], wired)).Available);
        Assert.Equal(MediaMenuReasons.Unavailable, TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, new(queue, TaggingQueueFilter.All, [rows[0]], rows[0], unwired)).Reason);
        Assert.Equal(MediaMenuReasons.SeveralSelected, TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, new(queue, TaggingQueueFilter.All, [rows[0], rows[1]], rows[0], wired)).Reason);
        Assert.Equal(Texts.T("phash.menu.reason.notPhoto"), TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, new(queue, TaggingQueueFilter.All, [rows[2]], rows[2], wired)).Reason);
        Assert.Equal(Texts.T("phash.menu.reason.notPhoto"), TaggingRowCommands.Evaluate(TaggingCommands.FindSimilar, new(queue, TaggingQueueFilter.All, [rows[3]], rows[3], wired)).Reason);

        bool ran = false;
        ContextMenuModel model = TaggingQueueMenu.Compose(new(queue, TaggingQueueFilter.All, [rows[0]], rows[0], wired),
            id => () => { if (id == CommandId) ran = true; }).ToModel();
        ContextMenuEntry entry = Assert.Single(model.Entries, candidate => candidate.Id == CommandId);
        Assert.Equal(CommandId, entry.CommandId);
        Assert.Equal("tagging", entry.KeyContext);
        Assert.True(entry.Available);
        entry.Invoke!();
        Assert.True(ran);
    }

    [Fact]
    public void TaggingPageExposesSelectionButtonAndRebindableListShortcut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        ShortcutService.Publish(new ShortcutBindingsSection());

        using TempDirectory profile = new();
        DesktopSessionHost session = new(profile.Path, []);
        TagQueueItem photo = QueueItem(1, SavedMediaKind.Image);
        TagQueueItem video = QueueItem(2, SavedMediaKind.Video);
        List<TagQueueItem> requested = [];
        TaggingPage page = new(session)
        {
            FindSimilar = item => { requested.Add(item); return Task.CompletedTask; }
        };
        Window window = new() { Content = page, Width = 1280, Height = 800 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            TaggingLayoutRhythmTests.RenderSnapshot(page, new TagQueueSnapshot(1, 0, Array.Empty<string>(), [photo, video], TagQueueLoadState.Ready));
            page.List.SelectedIndex = 0;
            Settle(window);

            // More exposes Find similar for the selected image under the catalog command.
            ContextMenu selection = OpenSelection();
            MenuItem similar = BooruResultActionsTests.Item(selection, CommandId);
            Assert.True(similar.IsEffectivelyEnabled);
            Assert.Equal(CommandCatalog.Label(CommandId), similar.Header);
            BooruResultActionsTests.Click(similar);
            Settle(window);
            Assert.Equal(photo.Key, Assert.Single(requested).Key);

            // List item routes default shortcut and follows rebinding.
            ListBoxItem first = Assert.IsType<ListBoxItem>(page.List.ContainerFromIndex(0));
            first.Focus();
            Settle(window);
            KeyGesture defaultKey = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(CommandId)))
                .Resolve(EffectiveShortcutBindings.CurrentPlatform);
            requested.Clear();
            KeyEventArgs defaultPress = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = first
            };
            first.RaiseEvent(defaultPress);
            Settle(window);
            Assert.True(defaultPress.Handled);
            Assert.Equal(photo.Key, Assert.Single(requested).Key);

            requested.Clear();
            ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandId, [ShortcutGesture.Parse("F8")]));
            Settle(window);
            KeyEventArgs oldPress = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = first
            };
            first.RaiseEvent(oldPress);
            Settle(window);
            Assert.Empty(requested);

            KeyEventArgs reboundPress = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F8, Source = first };
            first.RaiseEvent(reboundPress);
            Settle(window);
            Assert.True(reboundPress.Handled);
            Assert.Equal(photo.Key, Assert.Single(requested).Key);

            // The same menu disables the command for video and omits it for multi-selection.
            page.List.SelectedIndex = 1;
            Settle(window);
            selection = OpenSelection();
            Assert.False(BooruResultActionsTests.Item(selection, CommandId).IsEffectivelyEnabled);
            selection.Close();
            Settle(window);

            page.List.Selection.SelectRange(0, 1);
            Settle(window);
            Assert.Equal(2, page.SelectedCount);
            selection = OpenSelection();
            Assert.DoesNotContain(selection.Items.OfType<MenuItem>(), item => Equals(item.Tag, CommandId));
            selection.Close();

            ContextMenu OpenSelection()
            {
                Button more = page.SelectionMoreButton;
                Assert.True(more.IsEffectivelyVisible && more.IsEffectivelyEnabled);
                Assert.Equal("tagging.selection.more", AutomationProperties.GetAutomationId(more));
                ContextGestures.Click(more);
                ContextMenu menu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
                Assert.True(menu.IsOpen);
                return menu;
            }
        }
        finally
        {
            window.Close();
            page.End();
            BooruComponentDispatcher.Wait(session.DisposeAsync().AsTask());
        }
    });

    [Fact]
    public void ArchiveAndReaderExposeSelectionButtonContextMenuAndRebindableShortcut() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        if (!Application.Current!.Styles.OfType<DataGridSemiTheme>().Any())
            Application.Current.Styles.Insert(Math.Min(1, Application.Current.Styles.Count), new DataGridSemiTheme());
        ShortcutService.Publish(new ShortcutBindingsSection());

        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string mediaPath = Path.Combine(profile.Path, "media");
        Directory.CreateDirectory(mediaPath);
        string imagePath = Path.Combine(mediaPath, "0.png");
        byte[] imageBytes = BooruUiFixtures.Png(1);
        await File.WriteAllBytesAsync(imagePath, imageBytes);
        string sha = Convert.ToHexString(SHA256.HashData(imageBytes)).ToLowerInvariant();
        MediaAssetReference asset = new(new string('0', 64), "m0", "original", "0.png", imagePath, imageBytes.Length, sha,
            "https://fixture.invalid/0.png", "0.png", true);
        MediaAssetSnapshot manifest = new(mediaPath, MediaManifestStatus.Available, 1, "fixture", [asset]);
        CapturedPost post = new("42", 42, PostFieldPresence.All, Subject: "Thread", Html: "Post body",
            Attachments: [new CapturedAttachment(0, "m0", Url: "https://fixture.invalid/0.png")]);
        await using (MeowChan.Archive.ArchiveCatalog catalog = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease))
        {
            await catalog.CapturePreservingRevisionsAsync(new(ArchiveThreadId, "https://fixture.invalid/g/thread/42", "Thread",
                ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, mediaPath, [post]));
        }

        List<GalleryEntry> requested = [];
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask, _ => { },
            (path, _) => Task.FromResult(path == mediaPath ? manifest : new MediaAssetSnapshot(path, MediaManifestStatus.Missing, null, null, [])))
        {
            ArchiveLayoutPreference = "Table",
            MediaTilesPreference = true,
            FindSimilarMediaRequested = requested.Add,
            IsAvailable = true
        };
        // Keep the full-width action bar for the direct selection-button scenario.
        page.ApplyReaderMediaPreferences(page.ReaderMedia with { SidebarClosedWide = true });
        Window window = new() { Content = page, Width = 1920, Height = 900 };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await page.ActivateAsync();
            DataGrid threads = ById<DataGrid>(window, "ArchiveThreadTable");
            threads.SelectedItem = threads.ItemsSource!.Cast<ArchiveThreadRow>().Single(row => row.Summary.Id == ArchiveThreadId);
            await page.LoadThreadAsync(ArchiveThreadId);
            await page.MediaLoadTask;
            Settle(window);

            KeyGesture defaultKey = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(CommandId)))
                .Resolve(EffectiveShortcutBindings.CurrentPlatform);

            // Reader post card: shortcut reaches the post's saved medium with its full post/attachment identity.
            ListBox posts = ById<ListBox>(window, "ArchivePosts");
            posts.SelectedIndex = 0;
            Settle(window);
            Control postCard = Assert.IsAssignableFrom<Control>(posts.ContainerFromIndex(0));
            postCard.Focus();
            Settle(window);
            KeyEventArgs readerPress = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = postCard
            };
            postCard.RaiseEvent(readerPress);
            Settle(window);
            Assert.True(readerPress.Handled);
            GalleryEntry fromReader = Assert.Single(requested);
            Assert.Equal("42", fromReader.Post?.PostId);
            Assert.Equal(asset.AssetId, fromReader.Asset.AssetId);

            // Archive Media tab: selection button, context menu entry, and rebound shortcut.
            TabControl tabs = ById<TabControl>(window, "ArchiveContentTabs");
            tabs.SelectedItem = ById<TabItem>(window, "ArchiveMediaTab");
            Settle(window);
            ListBox tiles = ById<ListBox>(window, "ArchiveMediaTiles");
            tiles.SelectedIndex = 0;
            Settle(window);

            Button similarButton = ById<Button>(window, "ArchiveMediaSelectionSimilar");
            Assert.True(similarButton.IsEffectivelyVisible);
            Assert.True(similarButton.IsEnabled);
            requested.Clear();
            similarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Single(requested);

            // Context menu on the tile exposes media.similar.find.
            Control tile = Assert.IsAssignableFrom<Control>(tiles.ContainerFromIndex(0));
            tile.Focus();
            Settle(window);
            tile.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = tile });
            Settle(window);
            ContextMenu menu = Assert.IsType<ContextMenu>(page.ArchiveMediaMenu);
            MenuItem item = Assert.Single(MediaMenuBuilder.MenuItems(menu), candidate => Equals(candidate.Tag, CommandId));
            Assert.True(item.IsEnabled);
            menu.Close();

            // Rebind shortcut and verify Media tab tile routes the new gesture.
            requested.Clear();
            ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandId, [ShortcutGesture.Parse("F8")]));
            Settle(window);
            KeyEventArgs rebound = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F8, Source = tile };
            tile.RaiseEvent(rebound);
            Settle(window);
            Assert.True(rebound.Handled);
            Assert.Single(requested);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Fact]
    public void BooruWorkbenchExposesCardMenuSidebarButtonGateAndRebindableShortcut() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutService.Publish(new ShortcutBindingsSection());

        BooruUiHarness harness = new();
        harness.Previews.OnPreview = _ => BooruUiFixtures.Png(1);
        harness.Serve(pages: 1, perPage: 2);
        harness.Queue.States["101"] = BooruLocalState.Loaded;
        using BooruPage page = new(harness.Services);
        BooruWorkbenchView view = page.View;
        List<BooruPostKey> requested = [];
        bool allowed = true;
        view.CanFindSimilar = key => allowed ? (true, null) : (false, MediaMenuReasons.Unavailable);
        view.FindSimilar = (key, _) => { requested.Add(key); return Task.FromResult(true); };
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Large);
        view.RestoreMediaSidebar(true);

        Window window = new() { Content = page, Width = 1440, Height = 900, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Settle(window);

            TextBox input = ById<TextBox>(view, BooruWorkbenchView.InputName);
            input.Text = "cat";
            Settle(window);
            ById<Button>(view, BooruWorkbenchView.SubmitName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() =>
            {
                Settle(window);
                return view.Model.Search.View.Rows.Length == 2
                    && BooruMediaSidebarTests.Sidebar(view).IsVisible
                    && view.GetVisualDescendants().OfType<Border>().Any(border => AutomationProperties.GetAutomationId(border) == "BooruResult:101");
            }, "Booru search results"));

            Border savedHit = ById<Border>(view, "BooruResult:101");
            Border unsavedHit = ById<Border>(view, "BooruResult:102");

            // Context menu on saved hit enables media.similar.find; unsaved hit disables with NotSaved.
            ContextMenu savedMenu = BooruResultActionsTests.OpenContext(window, savedHit);
            MenuItem savedItem = Assert.Single(MediaMenuBuilder.MenuItems(savedMenu), item => Equals(item.Tag, CommandId));
            Assert.True(savedItem.IsEnabled);
            savedMenu.Close();
            Settle(window);

            ContextMenu unsavedMenu = BooruResultActionsTests.OpenContext(window, unsavedHit);
            MenuItem unsavedItem = Assert.Single(MediaMenuBuilder.MenuItems(unsavedMenu), item => Equals(item.Tag, CommandId));
            Assert.False(unsavedItem.IsEnabled);
            unsavedMenu.Close();
            Settle(window);

            // The stage menu offers Find similar for the displayed saved hit.
            savedHit.Focus();
            Settle(window);
            Button stageMenuAnchor = BooruMediaSidebarTests.ById<Button>(BooruMediaSidebarTests.Sidebar(view), "BooruPanelPostActions:101");
            Assert.Equal("BooruPanelPostActions:101", AutomationProperties.GetAutomationId(stageMenuAnchor));
            Assert.True(stageMenuAnchor.IsEffectivelyVisible && stageMenuAnchor.IsEffectivelyEnabled);
            ContextGestures.Click(stageMenuAnchor);
            ContextMenu stageMenu = Assert.IsType<ContextMenu>(stageMenuAnchor.ContextMenu);
            Assert.True(stageMenu.IsOpen);
            MenuItem stageAction = OpenSimilarMenuItem(stageMenu, window);
            Assert.True(stageAction.IsEffectivelyEnabled);
            ContextGestures.ClickMenuItem(stageAction, Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(stageAction)));
            Settle(window);
            Assert.Equal("101", Assert.Single(requested).PostId);
            requested.Clear();

            // The list uses the card menu for similarity and preserves the catalog command label.
            view.SetResultView(BooruResultView.List, save: false);
            Settle(window);
            Border listHit = ById<Border>(view, "BooruResult:101");
            ContextMenu listMenu = BooruResultActionsTests.OpenContext(window, listHit);
            MenuItem listItem = OpenSimilarMenuItem(listMenu, window);
            Assert.True(listItem.IsEffectivelyEnabled);
            Assert.Equal(CommandCatalog.Label(CommandId), listItem.Header);
            BooruResultActionsTests.Click(listItem);
            Settle(window);
            Assert.Equal("101", Assert.Single(requested).PostId);
            requested.Clear();

            view.SetResultView(BooruResultView.Grid, save: false);
            Settle(window);
            savedHit = ById<Border>(view, "BooruResult:101");
            savedHit.Focus();
            Settle(window);

            // Default shortcut on focused saved hit invokes FindSimilar.
            KeyGesture defaultKey = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get(CommandId)))
                .Resolve(EffectiveShortcutBindings.CurrentPlatform);
            KeyEventArgs press = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = savedHit
            };
            savedHit.RaiseEvent(press);
            Settle(window);
            Assert.True(press.Handled);
            Assert.Equal("101", Assert.Single(requested).PostId);

            // Content boundary denial blocks execution.
            requested.Clear();
            allowed = false;
            KeyEventArgs blocked = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = savedHit
            };
            savedHit.RaiseEvent(blocked);
            Settle(window);
            Assert.Empty(requested);
            allowed = true;

            // Rebinding updates hit shortcut routing.
            ShortcutService.Publish(new ShortcutBindingsSection().Set(CommandId, [ShortcutGesture.Parse("F8")]));
            Settle(window);
            KeyEventArgs oldPress = new()
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = defaultKey.Key, KeyModifiers = defaultKey.KeyModifiers, Source = savedHit
            };
            savedHit.RaiseEvent(oldPress);
            Settle(window);
            Assert.Empty(requested);
            KeyEventArgs rebound = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F8, Source = savedHit };
            savedHit.RaiseEvent(rebound);
            Settle(window);
            Assert.True(rebound.Handled);
            Assert.Equal("101", Assert.Single(requested).PostId);
        }
        finally
        {
            window.Close();
        }
    });

    internal static MenuItem OpenSimilarMenuItem(ContextMenu menu, Window window)
    {
        MenuItem action = Assert.Single(MediaMenuBuilder.MenuItems(menu), item => Equals(item.Tag, CommandId));
        if (!menu.Items.Contains(action))
        {
            MenuItem search = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.menu.group.search"));
            Assert.Contains(action, MediaMenuBuilder.MenuItems(search));
            search.IsSubMenuOpen = true;
            ContextGestures.CommitRender(window);
        }
        Assert.True(action.IsEffectivelyVisible);
        return action;
    }

    private static TagQueueItem QueueItem(int n, SavedMediaKind kind) => new(ArchiveThreadId, "/media/42", "asset-" + n,
        (n % 16).ToString("x", CultureInfo.InvariantCulture) + new string('a', 63), 100 + n, "media-" + n, "original",
        "p" + n, null, null, null, false, null, kind == SavedMediaKind.Video ? $"clip-{n}.webm" : $"file-{n}.png",
        kind, TagQueueState.Open, T0.AddSeconds(n));

    private static GalleryEntry ImageEntry(string directory, string name)
    {
        using SKBitmap picture = new(32, 24);
        picture.Erase(SKColors.CornflowerBlue);
        using SKData png = picture.Encode(SKEncodedImageFormat.Png, 100);
        return RawEntry(directory, name + ".png", png.ToArray());
    }

    private static GalleryEntry RawEntry(string directory, string file, byte[] bytes)
    {
        string path = Path.Combine(directory, file);
        File.WriteAllBytes(path, bytes);
        MediaAssetReference asset = new(file, file, "original", file, path, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), "", file, true);
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, 1, "fixture", [asset]);
        return new(new(new("fixture", "gallery", "1"), directory, asset.AssetId), snapshot, asset, null, null, false, false);
    }

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
