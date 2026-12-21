using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveReaderPopupToggleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FindAndTagsCanBeClosedIndependentlyInBothReaderHosts(bool large) => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large);
        MainWindow window = fixture.Window;
        window.Width = 1920;
        page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
        fixture.Layout();
        var find = Find<ToggleButton>(window, "ReaderFindOpen");
        var threadMenu = Find<Button>(window, "ReaderThreadOpen");
        var tags = Assert.IsAssignableFrom<Control>(page.FindControl<Control>("ReaderTagBar"));
        var posts = Find<ListBox>(window, "ArchivePosts");
        Assert.True(find.Focusable && find.IsTabStop);
        Assert.True(threadMenu.Focusable && threadMenu.IsTabStop);

        Click(fixture, find);
        var query = Find<SearchBox>(window, "ReaderFindQuery");
        query.Text = "fixture";
        ToggleTagsFromThreadMenu();
        Assert.True(tags.IsEffectivelyVisible);
        Assert.True(find.IsChecked);
        ToggleTagsFromThreadMenu();
        Assert.False(tags.IsEffectivelyVisible);
        Assert.True(find.IsChecked);
        Click(fixture, find);
        Assert.False(find.IsChecked);
        Assert.True(posts.IsKeyboardFocusWithin);

        KeyGesture findKey = CommandBindings.Gesture("reader.find")!;
        Press(fixture, findKey);
        Assert.True(query.IsKeyboardFocusWithin);
        Press(fixture, findKey);
        Assert.False(find.IsChecked);
        Assert.True(posts.IsKeyboardFocusWithin);
        Press(fixture, findKey);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.False(find.IsChecked);
        Assert.Equal("fixture", query.Text);
        Assert.Equal(large, page.IsLargeReader);

        KeyGesture tagsKey = CommandBindings.Gesture("thread.tags")!;
        Press(fixture, tagsKey);
        Assert.True(tags.IsEffectivelyVisible);
        Press(fixture, tagsKey);
        Assert.False(tags.IsEffectivelyVisible);
        Assert.True(posts.IsKeyboardFocusWithin);

        void ToggleTagsFromThreadMenu()
        {
            Click(fixture, threadMenu);
            var menu = Assert.IsType<ContextMenu>(threadMenu.ContextMenu);
            var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "thread.tags"));
            Assert.True(action.IsEnabled);
            action.Command!.Execute(action.CommandParameter);
            fixture.Layout();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FindHistoryRendersRememberedQueryOnFirstOpen(bool large) => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large);
        MainWindow window = fixture.Window;
        await page.WaitForReaderViewAsync();
        fixture.Layout();
        Assert.Equal(large, page.IsLargeReader);
        var posts = Find<ListBox>(window, "ArchivePosts");
        // The shell routes Primary+F by its focused source. Enter the reader before sending the gesture.
        FocusPost(posts);
        Assert.True(page.IsReaderFindContext(window.FocusManager?.GetFocusedElement()), FocusState(window, posts));

        var bar = Find<Control>(window, "ReaderFindBar");
        var query = Find<SearchBox>(window, "ReaderFindQuery");
        KeyGesture find = Assert.IsType<KeyGesture>(CommandBindings.Gesture("reader.find"));
        Assert.False(bar.IsEffectivelyVisible);
        Press(fixture, find);
        Assert.True(bar.IsEffectivelyVisible, FocusState(window, query));
        Assert.Same(query, window.FocusManager?.GetFocusedElement());
        window.KeyTextInput("fixture");
        Assert.Equal("fixture", query.Text);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.False(bar.IsEffectivelyVisible);
        Assert.True(posts.IsKeyboardFocusWithin, FocusState(window, posts));
        Assert.Equal("fixture", Assert.Single(page.ReaderFindHistoryItems));

        Press(fixture, find);
        Button history = Find<Button>(window, "ReaderFindHistoryFlyout");
        Assert.Same(query, window.FocusManager?.GetFocusedElement());
        Assert.True(history.IsEffectivelyVisible);
        Click(fixture, history);
        Control presenter = PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, history);
        PopupContentAssertions.ContainsText(presenter, "fixture");
        string clearLabel = Texts.T("readerFind.historyClear");
        PopupContentAssertions.ContainsText(presenter, clearLabel);
        var clear = Assert.Single(presenter.GetVisualDescendants().OfType<MenuItem>(), item => Equals(item.Header, clearLabel));
        Click(fixture, clear);
        Assert.Empty(window.ArchivePage.ReaderFindHistoryItems);
        Assert.False(history.IsEffectivelyVisible);
        Assert.True(query.IsFocused);
    });

    [Fact]
    public void SavedSearchSplitButtonRendersBothActions()
    {
        ResourceId thread = new("fixture", "board", "100");
        const string title = "Saved search fixture";
        WithArchive(async fixture =>
        {
            MainWindow window = fixture.Window;
            ArchivePage page = window.ArchivePage;
            DesktopSessionHost host = window.SessionHost;
            CancellationToken token = BooruComponentDispatcher.Cancellation;
            Assert.Equal(DesktopSessionState.Ready, host.State);
            Assert.True(window.ReadStartupTimingGates().RestoreCompleted);
            Assert.True(host.CatalogReadable);
            Assert.False(page.IsFilenameSearchOpen);
            await BooruTestSupport.WaitAsync(() => !page.IsBusy && !page.IsSearchLoading, "Archive navigation settled");
            Assert.True(await page.ApplySearchSpecAsync(new ArchiveSearchSpec(title).WithScope(ArchiveSearchScope.Title), token));
            var results = Find<DataGrid>(window, "ArchiveThreadTable");
            Assert.Equal(thread, Assert.Single(results.ItemsSource!.Cast<ArchiveThreadRow>()).Summary.Id);
            Assert.True(page.CanSaveCurrentSearch);

            var toolbar = Find<ActionToolBar>(window, "ArchiveResultActions");
            var savedSearches = Assert.IsType<SplitButton>(page.FindControl<SplitButton>("ArchiveSavedSearches"));
            ToolbarLayoutSet original = ToolbarCustomization.Current;
            ToolbarLayout layout = ToolbarLayout.Default with
            {
                Items = [new("archive.results.saved-searches", ToolbarPlacement.Bar, Pinned: true)]
            };
            try
            {
                // Test the direct split action via the same placement preference as the toolbar customizer.
                ToolbarCustomization.Load(original.With("ArchiveResultActions", layout).Format());
                fixture.Layout();
                Assert.False(ActionToolBar.IsOmitted(savedSearches));
                Assert.False(toolbar.IsInOverflow(savedSearches));
                Assert.True(savedSearches.IsAttachedToVisualTree());
                Assert.True(toolbar.IsVisualAncestorOf(savedSearches));
                Assert.True(savedSearches.IsEffectivelyVisible);
                Assert.True(savedSearches.IsEffectivelyEnabled);
                Assert.True(savedSearches.Bounds.Width > 0 && savedSearches.Bounds.Height > 0);
                Assert.True(savedSearches.Focusable && savedSearches.IsTabStop);

                var search = Find<SearchBox>(window, "ArchiveSearchText");
                Assert.True(search.Focus(NavigationMethod.Tab));
                int tabStops = window.GetVisualDescendants().OfType<Control>().Count(control => control.IsTabStop && control.IsEffectivelyVisible);
                for (int i = 0; i < tabStops && !savedSearches.IsKeyboardFocusWithin; i++)
                    Press(fixture, new KeyGesture(Key.Tab));
                Assert.True(savedSearches.IsKeyboardFocusWithin, FocusState(window, savedSearches));
                Press(fixture, new KeyGesture(Key.F4));
                Control presenter = PopupContentAssertions.Opened<MenuFlyoutPresenter>(window, savedSearches);
                MenuItem save = page.SaveCurrentSearchMenuItem;
                MenuItem open = page.OpenSavedSearchesMenuItem;
                Assert.Equal(new[] { save, open }, presenter.GetVisualDescendants().OfType<MenuItem>().ToArray());
                Assert.True(save.IsEffectivelyEnabled);
                Assert.True(open.IsEffectivelyEnabled);
                PopupContentAssertions.ContainsText(presenter, CommandCatalog.Label("archive.saved-searches.save-current"));
                PopupContentAssertions.ContainsText(presenter, CommandCatalog.Label("archive.saved-searches.open-manager"));
                if (!save.IsFocused) Press(fixture, new KeyGesture(Key.Down));
                Assert.Same(save, window.FocusManager?.GetFocusedElement());
                Press(fixture, new KeyGesture(Key.Down));
                Assert.Same(open, window.FocusManager?.GetFocusedElement());
                Press(fixture, new KeyGesture(Key.Escape));
                Assert.False(savedSearches.Flyout!.IsOpen);
            }
            finally { ToolbarCustomization.Load(original.Format()); }
        }, async profile =>
        {
            CancellationToken token = BooruComponentDispatcher.Cancellation;
            using ProfileLease lease = ProfileLease.Acquire(profile);
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease, token);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(thread, "https://fixture.invalid/thread/100", title,
                ThreadSourceState.Archived, DateTimeOffset.UtcNow, Path.Combine(profile, "media"),
                [new CapturedPost("100", 0, PostFieldPresence.Html, Html: "<p>Saved search fixture post.</p>")]), token);
        });
    }

    [Fact]
    public void ArchiveFilterOpenerAndShortcutCloseTheSurfaceAndFocusTheResults() => WithArchive(fixture =>
    {
        MainWindow window = fixture.Window;
        window.ArchivePage.ArchiveLayoutPreference = "List";
        fixture.Layout();
        var opener = Find<ToggleButton>(window, "ArchiveFilters");
        var results = Find<ListBox>(window, "ArchiveThreads");
        Rect bounds = new(results.TranslatePoint(default, window)!.Value, results.Bounds.Size);
        Assert.False(opener.Focusable);
        Click(fixture, opener);
        Assert.True(opener.IsChecked);
        Assert.Equal(bounds, new Rect(results.TranslatePoint(default, window)!.Value, results.Bounds.Size));
        Click(fixture, opener);
        Assert.False(opener.IsChecked);
        Assert.Equal(bounds, new Rect(results.TranslatePoint(default, window)!.Value, results.Bounds.Size));
        Assert.True(results.IsKeyboardFocusWithin, FocusState(window, results));

        KeyGesture gesture = CommandBindings.Gesture("archive.filters-toggle")!;
        Press(fixture, gesture);
        Assert.True(opener.IsChecked);
        Press(fixture, gesture);
        Assert.False(opener.IsChecked);
        Press(fixture, gesture);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.False(opener.IsChecked);
        Assert.True(results.IsKeyboardFocusWithin);
        return Task.CompletedTask;
    });

    [Fact]
    public void ScopeChipClosesOnSecondClickShortcutAndEscape() => WithArchive(fixture =>
    {
        MainWindow window = fixture.Window;
        var chip = Find<SearchScopeChip>(window, "ArchiveSearchScope");
        var field = Find<SearchBox>(window, "ArchiveSearchText");
        VerifyClickAndEscape(fixture, chip, () => chip.OpenMenu?.IsOpen == true);
        Assert.True(field.Focus());
        foreach (KeyGesture gesture in new[] { new KeyGesture(Key.F4), new KeyGesture(Key.Down, KeyModifiers.Alt) })
        {
            Press(fixture, gesture);
            Assert.True(chip.OpenMenu?.IsOpen);
            Press(fixture, gesture);
            Assert.Null(chip.OpenMenu);
            Assert.True(field.IsKeyboardFocusWithin);
        }
        Assert.Equal(SearchScope.Text, chip.Scope);
        return Task.CompletedTask;
    });

    [Fact]
    public void RefusedTaggingNavigationKeepsTheLargeReaderAndItsSelection() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: true);
        MainWindow window = fixture.Window;
        var posts = Find<ListBox>(window, "ArchivePosts");
        posts.SelectedIndex = 0;
        var selected = posts.SelectedItem;
        Assert.NotNull(selected);
        Assert.True(page.IsLargeReader);
        Assert.False(window.ShowTaggingPage());
        window.FindControl<Button>("TaggingNavigationButton")!.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        fixture.Layout();
        Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
        Assert.True(page.IsLargeReader);
        Assert.Same(selected, posts.SelectedItem);
    });

    [Theory]
    [InlineData(920)]
    [InlineData(1920)]
    public void ReaderSidebarRemainsDirectWithoutOpeningView(int width) => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: true);
        BooruReviewTestPlatform.Resize(fixture.Window, width);
        fixture.Layout();
        var toggle = Assert.Single(fixture.Window.GetVisualDescendants().OfType<ToggleButton>(),
            button => button.Name == "ReaderMediaSidebarToggle");
        Assert.Equal("reader.toolbar.media-sidebar", WorkViewElement.GetId(toggle));
        Assert.True(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled);
        bool wide = width == 1920;
        bool original = page.IsMediaSidebarShown;
        bool narrowChoice = page.ReaderMedia.Sidebar;
        bool closedWide = page.ReaderMedia.SidebarClosedWide;
        Click(fixture, toggle);
        Assert.Equal(!original, page.IsMediaSidebarShown);
        Assert.Equal(wide ? narrowChoice : !narrowChoice, page.ReaderMedia.Sidebar);
        Assert.Equal(wide ? !closedWide : closedWide, page.ReaderMedia.SidebarClosedWide);
        Assert.False(page.IsQuickSettingsOpen);
        Click(fixture, toggle);
        Assert.Equal(original, page.IsMediaSidebarShown);
        Assert.Equal(narrowChoice, page.ReaderMedia.Sidebar);
        Assert.Equal(closedWide, page.ReaderMedia.SidebarClosedWide);
        Assert.False(page.IsQuickSettingsOpen);
    });

    [Fact]
    public void ReaderThreadMenuAndSettingsCloseOnSecondClickAndEscape() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: true);
        MainWindow window = fixture.Window;
        var thread = Find<Button>(window, "ReaderThreadOpen");
        var settings = Find<Button>(window, "ReaderSettingsOpen");
        VerifyClickAndEscape(fixture, thread, () => thread.ContextMenu?.IsOpen == true, focusable: true);
        Assert.True(page.IsLargeReader, "Escape in the thread menu closed the reader.");
        VerifyClickAndEscape(fixture, settings, () => page.IsQuickSettingsOpen, focusable: true);
        Assert.True(page.IsLargeReader, "Escape in quick settings closed the reader.");

        var posts = Find<ListBox>(window, "ArchivePosts");
        Assert.True(posts.IsKeyboardFocusWithin || posts.Focus(NavigationMethod.Tab), FocusState(window, posts));
        KeyGesture settingsKey = Assert.IsType<KeyGesture>(CommandBindings.Gesture("reader.quick-settings"));
        Press(fixture, settingsKey);
        Assert.True(page.IsQuickSettingsOpen);
        Press(fixture, settingsKey);
        Assert.False(page.IsQuickSettingsOpen);
        Assert.True(settings.IsKeyboardFocusWithin);
    });

    [Fact]
    public void ReaderMenusUseTheStableMoreAnchorInTheReducedToolbar() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: true);
        page.ArchiveColumnModePreference = WorkViewSetting.BarebonesName;
        fixture.Window.Width = 920;
        var toolbar = Find<ActionToolBar>(fixture.Window, "ReaderToolbar");
        toolbar.MaxWidth = 480;
        // Exercise the same popup anchors with an explicit menu placement, independent of how much text fits.
        Ursa.Controls.ToolBar.SetOverflowMode(Find<Button>(fixture.Window, "ReaderThreadOpen"), Ursa.Controls.OverflowMode.Always);
        fixture.Layout();
        var more = Find<ToggleButton>(fixture.Window, "ReaderToolbarMore");

        Click(fixture, more);
        MenuItem thread = Find<MenuItem>(TopLevel.GetTopLevel(toolbar.OverflowHost!)!, "ReaderThreadOpen");
        ContextGestures.Click(thread);
        Assert.True(thread.IsSubMenuOpen);
        Assert.True(more.IsChecked);
        Click(fixture, more);
        Assert.False(thread.IsSubMenuOpen);
        Assert.False(more.IsChecked);

        Button view = Find<Button>(fixture.Window, "ReaderSettingsOpen");
        Assert.False(toolbar.IsInOverflow(view));
        Click(fixture, view);
        Assert.True(page.IsQuickSettingsOpen);
        Assert.Same(view, page.ReaderQuickSettings!.Flyout.Target);
        Click(fixture, view);
        Assert.False(page.IsQuickSettingsOpen);
        Assert.False(more.IsChecked);
    });

    [Fact]
    public void ArchiveColumnsComposeFreshMenuAfterClickShortcutAndEscape() => WithArchive(fixture =>
    {
        MainWindow window = fixture.Window;
        window.ArchivePage.ArchiveLayoutPreference = "Table";
        window.ArchivePage.ArchiveSplitPreference = Config.ArchiveSplitWidthMaximum;
        fixture.Layout();
        var toolbar = Find<ActionToolBar>(window, "ArchiveResultActions");
        var columns = Assert.Single(toolbar.Items.OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "ArchiveThreadColumnsButton");
        Assert.False(columns.Focusable);
        if (TopLevel.GetTopLevel(columns) == window)
            VerifyClickAndEscape(fixture, columns, () => columns.ContextMenu?.IsOpen == true);
        else
        {
            var more = Find<ToggleButton>(window, "ArchiveResultActionsMore");
            Click(fixture, more);
            Click(fixture, columns);
            Assert.True(columns.ContextMenu?.IsOpen);
            Click(fixture, more);
            Assert.Null(columns.ContextMenu);
            Assert.False(more.IsChecked);
            Click(fixture, more);
            Click(fixture, columns);
            Assert.True(columns.ContextMenu?.IsOpen);
            Press(fixture, new KeyGesture(Key.Escape));
            Assert.Null(columns.ContextMenu);
            Assert.False(more.IsChecked);
        }
        var table = Find<DataGrid>(window, "ArchiveThreadTable");
        Assert.True(table.IsKeyboardFocusWithin || table.Focus(NavigationMethod.Tab), FocusState(window, table));
        KeyGesture gesture = Assert.IsType<KeyGesture>(CommandBindings.Gesture("table.choose-columns"));
        Press(fixture, gesture);
        ContextMenu first = Assert.IsType<ContextMenu>(columns.ContextMenu);
        Press(fixture, gesture);
        Assert.Null(columns.ContextMenu);
        Press(fixture, gesture);
        Assert.IsType<ContextMenu>(columns.ContextMenu);
        Assert.NotSame(first, columns.ContextMenu);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.Null(columns.ContextMenu);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ThreadMenuShortcutTogglesFromPostsWithOverflowClosed(bool large, bool rebind) => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large);
        var posts = Find<ListBox>(fixture.Window, "ArchivePosts");
        var toolbar = Find<ActionToolBar>(fixture.Window, "ReaderToolbar");
        var opener = Assert.Single(toolbar.Items.OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b) == "ReaderThreadOpen");
        page.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
        fixture.Window.Width = 1920;
        fixture.Layout();
        Assert.True(toolbar.IsVisualAncestorOf(opener) && opener.IsEffectivelyVisible);
        Assert.True(opener.Focusable && opener.IsTabStop && opener.Focus(NavigationMethod.Tab));
        Press(fixture, new KeyGesture(Key.Space));
        Assert.True(opener.ContextMenu?.IsOpen);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.Null(opener.ContextMenu);
        Assert.True(opener.IsKeyboardFocusWithin, FocusState(fixture.Window, opener));

        var bindings = ShortcutService.CurrentSection.Set("reader.quick-settings", []);
        if (rebind) bindings = bindings.Set("reader.thread-menu", [ShortcutGesture.Parse("Primary+F9")]);
        ShortcutService.Publish(bindings);
        KeyGesture key = Assert.IsType<KeyGesture>(CommandBindings.Gesture("reader.thread-menu"));
        FocusPost(posts);
        Press(fixture, key);
        Assert.True(opener.ContextMenu?.IsOpen);
        Press(fixture, key);
        Assert.Null(opener.ContextMenu);
        Assert.True(posts.IsKeyboardFocusWithin);

        page.ArchiveColumnModePreference = WorkViewSetting.BarebonesName;
        toolbar.Width = 160;
        Assert.Equal(Ursa.Controls.OverflowMode.AsNeeded, Ursa.Controls.ToolBar.GetOverflowMode(opener));
        fixture.Layout();
        var more = Find<ToggleButton>(fixture.Window, "ReaderToolbarMore");
        Assert.False(more.IsChecked);
        Assert.False(toolbar.IsVisualAncestorOf(opener));
        Assert.True(toolbar.IsInOverflow(opener));
        Assert.True(opener.Focusable && opener.IsTabStop);
        FocusPost(posts);
        Press(fixture, key);
        Assert.True(more.ContextMenu?.IsOpen);
        Assert.False(more.IsChecked);
        Assert.True(more.ContextMenu!.IsKeyboardFocusWithin);
        Press(fixture, key);
        Assert.Null(more.ContextMenu);
        Assert.False(more.IsChecked);
        Assert.True(posts.IsKeyboardFocusWithin);
        Press(fixture, key);
        Assert.True(more.ContextMenu?.IsOpen);
        Assert.False(more.IsChecked);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.Null(more.ContextMenu);
        Assert.False(more.IsChecked);
        Assert.True(posts.IsKeyboardFocusWithin);
    });

    [Theory]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void ThreadMenuDefaultIsAvailableAndUniqueAcrossTheCatalog(ShortcutPlatform platform)
    {
        var bindings = EffectiveShortcutBindings.Build(platform: platform);
        var gesture = Assert.Single(bindings.For("reader.thread-menu"));
        KeyGesture key = gesture.Resolve(platform);
        Assert.Equal(Key.J, key.Key);
        Assert.Equal(KeyModifiers.Shift | (platform == ShortcutPlatform.MacOS ? KeyModifiers.Meta : KeyModifiers.Control), key.KeyModifiers);
        Assert.Null(EffectiveShortcutBindings.InvalidReason(gesture, platform));
        var press = new KeyEventArgs { Key = key.Key, KeyModifiers = key.KeyModifiers };
        Assert.DoesNotContain(CommandCatalog.All, command => command.Id != "reader.thread-menu"
            && bindings.Matches(press, command.Id));

        var saved = new ShortcutBindingsSection().Set("reader.quick-settings", [gesture]);
        var rebound = EffectiveShortcutBindings.Build(saved, platform);
        Assert.True(rebound.Matches(press, "reader.quick-settings", "reader"));
        Assert.False(rebound.Matches(press, "reader.thread-menu", "reader"));
    }

    [Fact]
    public void EmbeddedFindShortcutDuringPreeditLeavesTheReaderEditorFocused() => WithArchive(async fixture =>
    {
        await OpenReader(fixture, large: false);
        Click(fixture, Find<Button>(fixture.Window, "ReaderFindOpen"));
        var query = Find<SearchBox>(fixture.Window, "ReaderFindQuery");
        var archive = Find<SearchBox>(fixture.Window, "ArchiveSearchText");
        Assert.True(query.IsFocused);
        var presenter = Assert.Single(query.GetVisualDescendants().OfType<TextPresenter>());
        presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
        Press(fixture, Assert.IsType<KeyGesture>(CommandBindings.Gesture("reader.find")));
        Assert.True(query.IsFocused);
        Assert.False(archive.IsKeyboardFocusWithin);
        Assert.Equal("candidate", presenter.PreeditText);
        Assert.True(query.IsEffectivelyVisible);
    });

    [Fact]
    public void SharedColumnsAndReaderGestureFollowsTheFocusedView() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: false);
        page.ArchiveLayoutPreference = "Table";
        ShortcutService.Publish(ShortcutService.CurrentSection.Set("table.choose-columns", [ShortcutGesture.Parse("Primary+Shift+J")]));
        fixture.Layout();
        var posts = Find<ListBox>(fixture.Window, "ArchivePosts");
        var table = Find<DataGrid>(fixture.Window, "ArchiveThreadTable");
        var toolbar = Find<ActionToolBar>(fixture.Window, "ArchiveResultActions");
        var columns = Assert.Single(toolbar.Items.OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "ArchiveThreadColumnsButton");
        Assert.True(table.IsEffectivelyVisible && posts.IsEffectivelyVisible);
        FocusPost(posts);
        var shared = new KeyGesture(Key.J, KeyModifiers.Shift | (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));
        Press(fixture, shared);
        Assert.True(page.IsQuickSettingsOpen);
        Assert.Null(columns.ContextMenu);
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.True(table.Focus());
        Press(fixture, shared);
        Assert.True(columns.ContextMenu?.IsOpen);
        Assert.False(page.IsQuickSettingsOpen);
        Press(fixture, new KeyGesture(Key.Escape));

        page.MediaTilesPreference = false;
        Find<TabItem>(fixture.Window, "ArchiveMediaTab").IsSelected = true;
        fixture.Layout();
        var media = Find<DataGrid>(fixture.Window, "ArchiveMediaGrid");
        var mediaTools = Find<ActionToolBar>(fixture.Window, "ReaderMediaTools");
        var mediaColumns = Assert.Single(mediaTools.Items.OfType<Button>(),
            b => AutomationProperties.GetAutomationId(b) == "ArchiveMediaColumnsButton");
        Assert.True(media.Focus());
        Press(fixture, shared);
        Assert.True(mediaColumns.ContextMenu?.IsOpen);
        Assert.Null(columns.ContextMenu);
        Assert.False(page.IsQuickSettingsOpen);
        Press(fixture, shared);
        Assert.Null(mediaColumns.ContextMenu);
    });

    [Fact]
    public void ColumnsShortcutFromPostsCannotOpenTheOtherPanesTable() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: false);
        page.ArchiveLayoutPreference = "Table";
        fixture.Layout();
        var toolbar = Find<ActionToolBar>(fixture.Window, "ArchiveResultActions");
        var columns = Assert.Single(toolbar.Items.OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "ArchiveThreadColumnsButton");
        var posts = Find<ListBox>(fixture.Window, "ArchivePosts");
        FocusPost(posts);
        Press(fixture, Assert.IsType<KeyGesture>(CommandBindings.Gesture("table.choose-columns")));
        Assert.Null(columns.ContextMenu);
        Assert.True(posts.IsKeyboardFocusWithin);
    });

    private static void FocusPost(ListBox posts)
    {
        posts.SelectedItem = Assert.Single(posts.Items);
        var post = Assert.IsAssignableFrom<Control>(posts.ContainerFromItem(posts.SelectedItem));
        Assert.True(post.Focus());
        Assert.True(posts.IsKeyboardFocusWithin);
    }

    [Fact]
    public void HiddenTagsOfTheSelectedThreadAreUncheckedAndReopenItsReader() => WithArchive(async fixture =>
    {
        ArchivePage page = await OpenReader(fixture, large: false);
        page.ArchiveLayoutPreference = "Table";
        fixture.Window.Width = 1000;
        fixture.Layout();
        var bar = Find<StackPanel>(fixture.Window, "ReaderTagBar");
        var table = Find<DataGrid>(fixture.Window, "ArchiveThreadTable");
        var row = new ArchiveThreadRow(page.CurrentThread!.Summary);
        table.ItemsSource = new[] { row };
        await page.OpenThreadTagsAsync(row.Summary.Id);
        Assert.True(bar.IsEffectivelyVisible);
        Click(fixture, Find<Button>(fixture.Window, "ArchiveBackButton"));
        Assert.False(bar.IsEffectivelyVisible);
        table.SelectedItem = row;
        Assert.True(table.Focus());
        table.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        fixture.Layout();
        var menu = Assert.IsType<ContextMenu>(table.ContextMenu);
        Assert.True(menu.IsOpen);
        var group = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "media.sections.tags"));
        Assert.Equal(new[] { "thread.tags", "thread.tag-media", "thread.stamp-media" },
            group.Items.OfType<MenuItem>().Take(3).Select(item => (string)item.Tag!));
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Tag is "thread.tags" or "thread.tag-media" or "thread.stamp-media");
        var tags = Assert.Single(group.Items.OfType<MenuItem>(), item => Equals(item.Tag, "thread.tags"));
        Assert.False(tags.IsChecked);
        tags.Command!.Execute(null);
        menu.Close();
        fixture.Layout();
        Assert.True(bar.IsEffectivelyVisible);
        Assert.Equal(row.Summary.Id, page.CurrentThread?.Summary.Id);
    });

    [Fact]
    public void FilterOffersOnlyItsHeaderCloseAndReturnsFocusToResults() => WithArchive(fixture =>
    {
        fixture.Window.ArchivePage.ArchiveLayoutPreference = "List";
        Click(fixture, Find<Button>(fixture.Window, "ArchiveFilters"));
        var surface = Find<Border>(fixture.Window, "ArchiveFilterSurface");
        var headerClose = Find<Button>(surface, "ArchiveFilterSurfaceClose");
        Assert.True(headerClose.IsEffectivelyVisible);
        Assert.DoesNotContain(surface.GetVisualDescendants().OfType<Button>(), b =>
            b.IsEffectivelyVisible && (Equals(b.Tag, "action.close") || AutomationProperties.GetName(b) == Texts.T("action.close"))
                && !ReferenceEquals(b, headerClose));
        Click(fixture, headerClose);
        Assert.False(surface.IsEffectivelyVisible);
        Assert.True(Find<ListBox>(fixture.Window, "ArchiveThreads").IsKeyboardFocusWithin);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("ArchiveSourceFilter")]
    [InlineData("ArchiveBoardFilter")]
    public void FilterKeepsSuggestionsAndFocusWhenEscapeEndsPreeditInTheEditor(string fieldName) => WithArchive(fixture =>
    {
        ArchivePage page = fixture.Window.ArchivePage;
        page.ArchiveLayoutPreference = "List";
        Click(fixture, Find<Button>(fixture.Window, "ArchiveFilters"));
        var field = Assert.IsType<IdentitySuggestionBox>(page.FindControl<IdentitySuggestionBox>(fieldName));
        var editor = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
        Assert.True(editor.Focus());
        field.Candidates = (_, _) => Task.FromResult<IdentitySuggestion[]>([new("draftable", null, "draftable")]);
        field.Text = "draft";
        fixture.Layout();
        Assert.True(field.IsDropDownOpen && editor.IsFocused);

        var presenter = Assert.Single(editor.GetVisualDescendants().OfType<TextPresenter>());
        presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "candidate");
        Assert.True(field.IsComposing);
        bool? escapeHandledAtEditor = null;
        editor.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !field.IsComposing) return;
            escapeHandledAtEditor = e.Handled;
            presenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        KeyGesture escape = new(Key.Escape);
        Press(fixture, escape);
        Assert.False(escapeHandledAtEditor);
        Assert.False(field.IsComposing);
        Assert.True(field.IsDropDownOpen && page.IsFilterSurfaceOpen && editor.IsFocused);
        Assert.Equal("draft", field.Text);
        Assert.Equal("draft", editor.Text);

        Press(fixture, escape);
        Assert.False(field.HasSuggestionList);
        Assert.True(page.IsFilterSurfaceOpen && editor.IsFocused);
        Assert.Equal("draft", field.Text);

        Press(fixture, escape);
        Assert.False(page.IsFilterSurfaceOpen);
        Assert.True(Find<ListBox>(fixture.Window, "ArchiveThreads").IsKeyboardFocusWithin);
        return Task.CompletedTask;
    });

    private static void WithArchive(Func<DownloadWindowFixture, Task> test, Func<string, Task>? seed = null) => DownloadWindowFixture.Run(async fixture =>
    {
        PopupEscape.Install();
        ShortcutBindingsSection before = ShortcutService.CurrentSection;
        var bindings = before
            .Set("navigation.archive", [ShortcutGesture.Parse("F8")])
            .Set("reader.quick-settings", [ShortcutGesture.Parse("Primary+Shift+J")])
            .Set("table.choose-columns", [ShortcutGesture.Parse("Primary+Shift+K")]);
        ShortcutService.Publish(bindings);
        try
        {
            fixture.Window.Width = 1960;
            fixture.Layout();
            Press(fixture, new KeyGesture(Key.F8));
            Assert.True(fixture.Window.ArchivePage.IsEffectivelyVisible);
            fixture.Window.ArchivePage.ArchiveColumnModePreference = WorkViewSetting.AdvancedName;
            fixture.Layout();
            await test(fixture);
        }
        finally { ShortcutService.Publish(before); }
    }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), seed: seed);

    private static async Task<ArchivePage> OpenReader(DownloadWindowFixture fixture, bool large)
    {
        ArchivePage page = fixture.Window.ArchivePage;
        page.IsReadable = true;
        ResourceId id = new("fixture", "board", "100");
        ArchivedThreadView thread = new(
            new(id, "https://fixture.invalid/thread/100", "Fixture", "", ThreadSourceState.NotFound,
                true, DateTimeOffset.UnixEpoch, null, 1, 1),
            [new CapturedPost("100", 1, PostFieldPresence.All, Html: "fixture post")], decimalPostOrder: false);
        await page.LoadThreadAsync(id, preparedThread: thread);
        if (large) page.OpenReaderRequested?.Invoke(null);
        fixture.Layout();
        return page;
    }

    private static void VerifyClickAndEscape(DownloadWindowFixture fixture, Button opener, Func<bool> isOpen, bool focusable = false)
    {
        Assert.Equal(focusable, opener.Focusable);
        Click(fixture, opener);
        Assert.True(isOpen());
        PopupContentAssertions.Opened<Control>(fixture.Window, opener);
        Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(opener));
        Click(fixture, opener);
        Assert.False(isOpen());
        Click(fixture, opener);
        Assert.True(isOpen());
        Press(fixture, new KeyGesture(Key.Escape));
        Assert.False(isOpen());
        Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(opener));
    }

    private static T Find<T>(Visual root, string id) where T : Control => Assert.Single(
        root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static string FocusState(Window window, Control target) =>
        $"Focused {window.FocusManager?.GetFocusedElement()}; target {target.Name}, visible {target.IsEffectivelyVisible}, "
        + $"enabled {target.IsEffectivelyEnabled}, focusable {target.Focusable}, attached {target.IsAttachedToVisualTree()}";

    private static void Click(DownloadWindowFixture fixture, Control control)
    {
        TopLevel root = TopLevel.GetTopLevel(control)!;
        Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        fixture.Layout();
    }

    private static void Press(DownloadWindowFixture fixture, KeyGesture gesture)
    {
        MainWindow window = fixture.Window;
        TopLevel root = window.FocusManager?.GetFocusedElement() is Visual focused
            ? TopLevel.GetTopLevel(focused) ?? window : window;
        root.KeyPress(gesture.Key, (RawInputModifiers)gesture.KeyModifiers, PhysicalKey.None, null);
        TopLevel receiver = root.PlatformImpl != null ? root : window;
        receiver.KeyRelease(gesture.Key, (RawInputModifiers)gesture.KeyModifiers, PhysicalKey.None, null);
        fixture.Layout();
    }
}
