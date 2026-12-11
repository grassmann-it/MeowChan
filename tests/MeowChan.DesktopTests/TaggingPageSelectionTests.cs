using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class TaggingPageSelectionTests
{
    [Fact]
    public void TheViewSwitchAndSelectionActionsStayOnTheSurface() => WithPage((page, window) =>
    {
        Control[] controls = [page.SelectionBar, page.SelectionText, page.SelectionTagButton, page.SelectionDoneButton,
            page.SelectionMoreButton, page.SelectionClearButton];
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            window.UpdateLayout();
            Assert.DoesNotContain(page.ListViewAction, page.Actions.Children);
            Assert.DoesNotContain(page.GridViewAction, page.Actions.Children);
            Assert.True(page.ListViewAction.IsEffectivelyVisible && page.GridViewAction.IsEffectivelyVisible);
            Assert.True(KeyboardNavigation.GetIsTabStop(page.ListViewAction));
            Assert.False(KeyboardNavigation.GetIsTabStop(page.GridViewAction));
            Assert.False(page.SelectionBar.IsEffectivelyVisible);

            page.ShownList.SelectedIndex = 0;
            ContextGestures.Settle(window);
            Assert.All(controls, control => Assert.True(control.IsEffectivelyVisible, control.Name));
            Assert.Equal(Texts.T("media.selection.count", "1"), page.SelectionText.Text);
            page.SelectionClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, page.SelectedCount);
        }
    });

    [Fact]
    public void OnlyOneSelectedFileWithStoredProposalsOffersTheRowAndSelectionMenuEntry() => WithPage((page, window, host) =>
    {
        TransientPopupPolicy.Install();
        page.ShownList.Selection.Select(0);
        const string suggestionsId = "tagging.suggestions";
        static bool OffersSuggestions(ContextMenuModel? model) => model?.Entries.Any(entry => entry.Id == suggestionsId) == true;
        Window? SuggestionsDialog() => window.OwnedWindows.FirstOrDefault(child => child.Title == Texts.T("tagging.page.suggestions.title"));
        Assert.False(OffersSuggestions(page.ListMenuModel()));
        Assert.False(OffersSuggestions(page.SelectionMenuModel()));

        TagQueueItem item = page.Rows[0].Item;
        TagSuggestionStore store = new(host.ProfileLeaseForTests);
        store.CommitRuns([new(item.Sha256, item.Length, new("test-adapter", "test-tagger", "1.2", "test-model", "r1"),
            TagSuggestionStore.TaggedOutcome, [new("river", "General", 0.9)])]);
        BooruComponentDispatcher.WaitUntil(() => OffersSuggestions(page.SelectionMenuModel()), "the selection menu offers stored suggestions");
        Action previousRowAction = Assert.Single(page.ListMenuModel()!.Entries, entry => entry.Id == suggestionsId).Invoke!;
        Action previousSelectionAction = Assert.Single(page.SelectionMenuModel()!.Entries, entry => entry.Id == suggestionsId).Invoke!;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        ContextGestures.Click(page.SelectionMoreButton);
        ContextMenu menu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        MenuItem suggestions = Find<MenuItem>(menu, suggestionsId);
        Assert.True(suggestions.IsEffectivelyEnabled);
        ContextGestures.Click(suggestions);
        BooruComponentDispatcher.WaitUntil(() => SuggestionsDialog() is { IsVisible: true }, "the stored model suggestion");
        Window dialog = Assert.IsType<Window>(SuggestionsDialog());
        dialog.Close();
        Dispatcher.UIThread.RunJobs();

        page.ShownList.Selection.Select(1);
        Assert.Equal(2, page.SelectedCount);
        Assert.False(OffersSuggestions(page.ListMenuModel()));
        Assert.False(OffersSuggestions(page.SelectionMenuModel()));
        previousRowAction();
        previousSelectionAction();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(SuggestionsDialog());
    });

    [Fact]
    public void BothViewsShareTheSelectionTheMenuTheKeysAndTheDoubleClick() => WithPage((page, window) =>
    {
        TagQueueKey? openedAt = null;
        page.OpenGallery = (items, start) => { openedAt = items[start].Key; return Task.CompletedTask; };
        string[]? menuItems = null;
        foreach (TaggingViewMode view in new[] { TaggingViewMode.List, TaggingViewMode.Grid })
        {
            page.RestoreViewMode(view);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBox list = page.ShownList;
            list.Selection.Select(0);
            list.Selection.Select(1);
            Assert.Equal(2, page.SelectedCount);
            Assert.Equal(Texts.T("media.selection.count", "2"), page.SelectionText.Text);

            ListBoxItem first = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
            first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F10, KeyModifiers = KeyModifiers.Shift });
            Assert.True(page.OpenListMenu?.IsOpen);
            string[] items = page.ListMenuModel()!.Entries.Select(entry => entry.Id).ToArray();
            Assert.Contains(TaggingCommands.ContinueHere, items);
            menuItems ??= items;
            Assert.Equal(menuItems, items);
            page.OpenListMenu!.Close();
            Dispatcher.UIThread.RunJobs();

            KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            first.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Empty(list.SelectedItems!);
            Assert.False(page.SelectionBar.IsEffectivelyVisible);

            list.SelectedIndex = 0;
            openedAt = null;
            using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
            {
                first.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                    new PointerEventArgs(InputElement.PointerReleasedEvent, first, pointer, first, default, 0,
                        PointerPointProperties.None, KeyModifiers.None)));
            }
            BooruComponentDispatcher.WaitUntil(() => openedAt.HasValue, "the double-clicked entry opens in the gallery");
            Assert.Equal(page.Rows[0].Key, openedAt);
            openedAt = null;
            first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            BooruComponentDispatcher.WaitUntil(() => openedAt.HasValue, "Enter opens the same entry in the gallery");
            Assert.Equal(page.Rows[0].Key, openedAt);
            page.ClearSelection();
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SelectionMoreOpensForOpenAndFinishedEntriesAndReturnsFocus(bool grid, bool finished) => WithPage((page, window) =>
    {
        TransientPopupPolicy.Install();
        page.StartTagging = _ => Task.CompletedTask;
        page.RestoreViewMode(grid ? TaggingViewMode.Grid : TaggingViewMode.List);
        ContextGestures.Settle(window);

        // Without a selection the shared anchor carries the queue overflow under tagging.actions.more.
        Button actionsMore = Find<Button>(window, "tagging.actions.more");
        Assert.Same(page.SelectionMoreButton, actionsMore);
        Assert.Equal("TaggingSelectionMore", actionsMore.Name);
        int clicks = 0;
        List<string?> states = [AutomationProperties.GetItemStatus(actionsMore)];
        actionsMore.Click += (_, _) => clicks++;
        actionsMore.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationProperties.ItemStatusProperty) states.Add(AutomationProperties.GetItemStatus(actionsMore));
        };
        BooruReviewTestPlatform.Resize(window, 420);
        ContextGestures.Settle(window);
        Assert.True(page.QueueOverflowCount > 0 && actionsMore.IsEffectivelyVisible);

        ContextMenu queueMenu = OpenByClick(actionsMore);
        Assert.True(Find<MenuItem>(queueMenu, "tagging.clear").IsEffectivelyEnabled);
        ContextGestures.Click(actionsMore);
        Assert.False(queueMenu.IsOpen);
        Assert.Null(OpenMenu(actionsMore));

        Assert.True(actionsMore.Focus(NavigationMethod.Tab));
        ContextGestures.KeyStroke(actionsMore, Key.Space, PhysicalKey.Space, RawInputModifiers.None);
        queueMenu = Assert.IsType<ContextMenu>(OpenMenu(actionsMore));
        Assert.True(queueMenu.IsOpen);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        ContextGestures.Settle(window);
        Assert.False(queueMenu.IsOpen);
        Assert.Null(OpenMenu(actionsMore));
        Assert.Same(actionsMore, window.FocusManager?.GetFocusedElement());

        BooruReviewTestPlatform.Resize(window, 1100);
        ContextGestures.Settle(window);

        string entryId = (grid ? "TaggingGridEntry" : "TaggingListEntry") + (finished ? "3" : "1");
        ListBoxItem entry = Find<ListBoxItem>(window, entryId);
        ContextGestures.Click(entry);
        Assert.True(entry.IsSelected);
        Assert.Equal(1, page.SelectedCount);
        if (finished)
        {
            ContextGestures.KeyStroke(entry, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.Equal(Texts.T("tagging.page.continue.notOpen"), Find<TextBlock>(window, "TaggingStatus").Text);
        }

        // With a selection the exact same button switches to tagging.selection.more.
        Button more = Find<Button>(window, "tagging.selection.more");
        Assert.Same(actionsMore, more);
        Assert.Equal("TaggingSelectionMore", more.Name);

        ContextMenu menu = OpenByClick(more);
        string action = finished ? TaggingCommands.MarkOpen : TaggingCommands.MarkSkipped;
        Assert.True(Find<MenuItem>(menu, action).IsEffectivelyEnabled);
        ContextGestures.Click(more);
        VerifyDismissed(menu, Find<ListBoxItem>(window, entryId));

        menu = OpenByClick(more);
        Assert.True(menu.IsKeyboardFocusWithin);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        ContextGestures.Settle(window);
        VerifyDismissed(menu, Find<ListBoxItem>(window, entryId));

        Assert.True(more.Focus(NavigationMethod.Tab));
        ContextGestures.KeyStroke(more, Key.Space, PhysicalKey.Space, RawInputModifiers.None);
        menu = Assert.IsType<ContextMenu>(OpenMenu(more));
        Assert.True(menu.IsOpen);
        Assert.True(Find<MenuItem>(menu, action).IsEffectivelyEnabled);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        ContextGestures.Settle(window);
        VerifyDismissed(menu, more);

        page.ClearSelection();
        ContextGestures.Settle(window);
        Assert.Equal("tagging.actions.more", AutomationProperties.GetAutomationId(more));

        ContextMenu OpenByClick(Button anchor)
        {
            ContextGestures.Click(anchor);
            ContextMenu? current = OpenMenu(anchor);
            Assert.True(current?.IsOpen == true, $"More received {clicks} click(s). Item status: {string.Join(" → ", states)}.");
            PopupContentAssertions.Rendered(current!, "Tagging selection menu");
            return current!;
        }

        void VerifyDismissed(ContextMenu previous, Control expectedFocus)
        {
            Assert.False(previous.IsOpen);
            Assert.Null(OpenMenu(more));
            Assert.Same(expectedFocus, window.FocusManager?.GetFocusedElement());
            Assert.Equal(1, page.SelectedCount);
        }

        ContextMenu? OpenMenu(Button anchor) => window.OpenedPopups.Where(popup => ReferenceEquals(popup.PlacementTarget, anchor))
            .Select(popup => popup.Child).OfType<ContextMenu>().SingleOrDefault();
    });

    [Fact]
    public void SwitchingViewsAndFilteringKeepsOnlyTheCurrentSelectedRows() => WithPage((page, window) =>
    {
        page.List.Selection.Select(0);
        page.List.Selection.Select(2);
        TagQueueKey first = page.Rows[0].Key;
        TagQueueKey finished = page.Rows[2].Key;
        page.RestoreViewMode(TaggingViewMode.Grid);
        CheckSelection(first, finished);
        page.Filter = TaggingQueueFilter.Open;
        CheckSelection(first);
        page.Filter = TaggingQueueFilter.All;
        page.RestoreViewMode(TaggingViewMode.List);
        CheckSelection(first);
        window.UpdateLayout();
        Assert.True(page.ListViewAction.Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Assert.Equal(TaggingViewMode.Grid, page.ViewMode);
        Assert.True(page.GridViewAction.IsFocused);
        Assert.True(KeyboardNavigation.GetIsTabStop(page.GridViewAction));
        Assert.False(KeyboardNavigation.GetIsTabStop(page.ListViewAction));
        CheckSelection(first);

        void CheckSelection(params TagQueueKey[] expected)
        {
            ListBox hidden = ReferenceEquals(page.ShownList, page.List) ? page.TileGrid : page.List;
            Assert.Null(hidden.ItemsSource);
            Assert.Empty(hidden.SelectedItems!);
            TaggingQueueRow[] selected = page.ShownList.SelectedItems!.Cast<TaggingQueueRow>().ToArray();
            Assert.Equal(expected, selected.Select(row => row.Key));
            Assert.All(selected, row => Assert.Same(page.Rows.Single(current => current.Key == row.Key), row));
        }
    });

    [Fact]
    public void TheViewChoiceIsSavedPerProfileAndRestoredWhenThePageIsBuilt() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, FirstRunSetupVersion = 1,
            DownloadPath = Path.Combine(profile.Path, "media"), TaggingPageView = "Grid", WorkspaceMode = "Advanced" }.SaveConfig(profile.Path);
        BooruComponentDispatcher.Wait(ExerciseAsync());

        async Task ExerciseAsync()
        {
            await using DesktopSessionHost host = new(profile.Path, []);
            await host.StartAsync();
            await using MainWindow window = new(host);
            window.Show();
            Button footer = window.FindControl<Button>("TaggingNavigationButton")!;
            await BooruTestSupport.WaitAsync(() => footer.IsEffectivelyEnabled, "Tagging navigation is enabled");
            Assert.True(window.ShowTaggingPage());
            await BooruTestSupport.WaitAsync(() => window.TaggingPage is not null, "the Tagging page is mounted");
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            Assert.True(page.GridViewAction.IsChecked);
            Assert.False(page.ListViewAction.IsChecked);
            Assert.Same(page.TileGrid, page.ShownList);
            Assert.Equal("Grid", Config.LoadConfig(profile.Path).TaggingPageView);

            page.ListViewAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(page.List, page.ShownList);
            await BooruTestSupport.WaitAsync(() => host.Config.TaggingPageView == "List", "the list preference is saved");
            Assert.Equal("List", Config.LoadConfig(profile.Path).TaggingPageView);
        }
    });

    [Fact]
    public void ColumnsTriggerUsesColumnsIconAndPreviewShortcutTogglesAndPersistsInListView() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, FirstRunSetupVersion = 1,
            DownloadPath = Path.Combine(profile.Path, "media"), TaggingPageView = "List", TaggingPreviewColumn = true,
            WorkspaceMode = "Advanced",
            ShortcutBindings = new ShortcutBindingsSection().Set("tagging.preview-column", [ShortcutGesture.Parse("F8")])
        }.SaveConfig(profile.Path);
        ShortcutBindingsSection originalShortcuts = ShortcutService.CurrentSection;
        try { BooruComponentDispatcher.Wait(ExerciseAsync()); }
        finally { ShortcutService.Publish(originalShortcuts); }

        async Task ExerciseAsync()
        {
            await using DesktopSessionHost host = new(profile.Path, []);
            await host.StartAsync();
            await host.EnqueueTagQueueAsync([TaggingLayoutRhythmTests.Item()]);
            await using MainWindow window = new(host);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Button footer = window.FindControl<Button>("TaggingNavigationButton")!;
            await BooruTestSupport.WaitAsync(() => footer.IsEffectivelyEnabled, "Tagging navigation is enabled");
            Assert.True(window.ShowTaggingPage());
            await BooruTestSupport.WaitAsync(() => window.TaggingPage is not null, "the Tagging page is mounted");
            TaggingPage page = Assert.IsType<TaggingPage>(window.TaggingPage);
            await BooruTestSupport.WaitAsync(() => !page.IsBusy && page.Rows.Count == 1 && page.ColumnsButton.IsEffectivelyVisible,
                "Tagging page is ready with a queue result");
            ContextGestures.Settle(window);
            Assert.True(ShortcutService.Current.Matches(new KeyEventArgs { Key = Key.F8 }, "tagging.preview-column", "tagging"));

            IconLabel triggerFace = Assert.IsAssignableFrom<IconLabel>(page.ColumnsButton.Content);
            Assert.Equal("columns", MenuIcons.KeyOf(triggerFace.Icon));
            IconGlyph chevron = Assert.IsType<IconGlyph>(triggerFace.Children[2]);
            Assert.Equal(WorkspaceIcons.ChevronDown, chevron.Role);
            Assert.True(page.ShowPreviewColumn);

            // Opening the columns menu shows the image icon, current checkmark, and rebound shortcut.
            ContextGestures.Click(page.ColumnsButton);
            ContextMenu menu = Assert.IsType<ContextMenu>(window.OpenedPopups
                .Where(popup => ReferenceEquals(popup.PlacementTarget, page.ColumnsButton))
                .Select(popup => popup.Child).OfType<ContextMenu>().Single());
            MenuItem previewItem = Assert.Single(menu.Items.OfType<MenuItem>());
            Assert.Equal("tagging.preview-column", previewItem.Tag);
            Assert.Equal("image", MenuIcons.KeyOf(previewItem));
            Assert.True(previewItem.IsChecked);
            Assert.Equal(CommandCatalog.ShortcutDisplay("tagging.preview-column"), MenuShortcutText.GetText(previewItem));

            // Clicking the menu entry toggles the column and persists the preference.
            ContextGestures.Click(previewItem);
            Assert.False(page.ShowPreviewColumn);
            await BooruTestSupport.WaitAsync(() => !host.Config.TaggingPreviewColumn, "hiding preview column is saved");
            Assert.False(Config.LoadConfig(profile.Path).TaggingPreviewColumn);

            // The rebound shortcut toggles through the same state path in list view and persists.
            PressPreviewShortcut();
            Assert.True(page.ShowPreviewColumn);
            Assert.True(Assert.Single(page.ColumnMenuModel()!.Entries).Checked);
            await BooruTestSupport.WaitAsync(() => host.Config.TaggingPreviewColumn, "shortcut restoring preview column is saved");
            Assert.True(Config.LoadConfig(profile.Path).TaggingPreviewColumn);

            // In grid view the list-only preview shortcut leaves the preference untouched.
            page.GridViewAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => host.Config.TaggingPageView == "Grid", "grid preference is saved");
            ContextGestures.Settle(window);
            Assert.Equal(TaggingViewMode.Grid, page.ViewMode);
            PressPreviewShortcut();
            Assert.True(page.ShowPreviewColumn);
            Assert.True(Config.LoadConfig(profile.Path).TaggingPreviewColumn);

            // Returning to list view restores the shortcut route.
            page.ListViewAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => host.Config.TaggingPageView == "List", "list preference is saved");
            ContextGestures.Settle(window);
            PressPreviewShortcut();
            Assert.False(page.ShowPreviewColumn);
            await BooruTestSupport.WaitAsync(() => !host.Config.TaggingPreviewColumn, "shortcut hiding preview column is saved");
            Assert.False(Config.LoadConfig(profile.Path).TaggingPreviewColumn);

            void PressPreviewShortcut()
            {
                page.FocusContent();
                Assert.True(page.ShownList.IsKeyboardFocusWithin);
                Control target = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
                ContextGestures.KeyStroke(target, Key.F8, PhysicalKey.F8, RawInputModifiers.None);
            }
        }
    });

    [Fact]
    public void TileBadgesCoverThePreviewWithoutBlockingFocusOrTheSelectionCheck() => WithPage((page, window) =>
    {
        page.RestoreViewMode(TaggingViewMode.Grid);
        page.ShownList.SelectedIndex = 2;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        ListBoxItem item = Assert.IsType<ListBoxItem>(page.ShownList.ContainerFromIndex(2));
        TaggingQueueTileView tile = Assert.Single(item.GetVisualDescendants().OfType<TaggingQueueTileView>());
        MediaBadgeView badges = Assert.Single(tile.GetVisualDescendants().OfType<MediaBadgeView>());

        Assert.True(item.Focus(NavigationMethod.Tab));
        Assert.False(badges.Focusable);
        Assert.False(badges.IsHitTestVisible);
        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(badges));
        Assert.Equal(BoundsIn(tile.Preview, tile), BoundsIn(badges, tile));
        PlacedBadge mark = Assert.Single(badges.Plan.Badges, placed => placed.Badge.Id == MediaBadgeId.Tagging);
        Assert.Equal("check", mark.Badge.Icon);
        Assert.True(tile.SelectedMark.IsEffectivelyVisible);
        Assert.False(BoundsIn(tile.SelectedMark, badges).Intersects(mark.Bounds));
        Assert.EndsWith(Texts.T("media.badge.tagging.done"), AutomationProperties.GetName(tile));
        Assert.Equal(AutomationProperties.GetName(tile), AutomationProperties.GetName(item));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FocusWalkReturnKeepsTheFilteredViewportAndOnlySurvivingSelections(bool decideFocusedRow) =>
        WithPage((page, window, host) =>
        {
            page.StartTagging = _ => Task.CompletedTask;
            page.Filter = TaggingQueueFilter.Open;
            ListBox list = page.ShownList;
            TaggingQueueRow origin = page.Rows[35];
            TaggingQueueRow other = page.Rows[36];
            list.SelectedItems!.Add(origin);
            list.SelectedItems!.Add(other);
            list.ScrollIntoView(origin);
            window.UpdateLayout();
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(list.Scroll);
            scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + 56);
            window.UpdateLayout();
            ListBoxItem focused = Assert.IsType<ListBoxItem>(list.ContainerFromItem(origin));
            Assert.True(focused.Focus(NavigationMethod.Tab));
            Vector offset = scroll.Offset;
            Assert.True(offset.Y > 0);
            Action restore = page.CaptureFocusWalkReturn(() => true);
            Assert.True(page.StartButton.Focus());

            TagQueueKey decided = decideFocusedRow ? origin.Key : other.Key;
            BooruComponentDispatcher.Wait(host.SetTagQueueStatesAsync([KeyValuePair.Create(decided, TagQueueState.Done)]));
            restore();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            TagQueueKey kept = decideFocusedRow ? other.Key : origin.Key;
            TaggingQueueRow survivor = Assert.IsType<TaggingQueueRow>(Assert.Single(list.SelectedItems!.Cast<object>()));
            Assert.Equal(kept, survivor.Key);
            Assert.Equal(TaggingQueueFilter.Open, page.Filter);
            Assert.Equal(offset.Y, scroll.Offset.Y, precision: 1);
            Assert.Same(Assert.IsType<ListBoxItem>(list.ContainerFromItem(survivor)), window.FocusManager!.GetFocusedElement());
        }, itemCount: 70, width: 760);

    [Fact]
    public void TheNewTextsExistInEveryLanguage() => BooruComponentDispatcher.Run(() =>
    {
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            foreach (string key in new[] { "tagging.page.view", "tagging.page.view.list", "tagging.page.view.list.hint", "tagging.page.view.grid",
                "tagging.page.view.grid.hint", "tagging.page.selection.name", "tagging.page.selection.state", "tagging.page.selection.state.hint",
                "tagging.page.selection.remove" })
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), language + " · " + key);
        }
    });

    private static Rect BoundsIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static T Find<T>(Control root, string automationId) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == automationId);

    private static void WithPage(Action<TaggingPage, Window> check) => WithPage((page, window, _) => check(page, window));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void GridArrowsFollowQueueOrderAcrossRows(int columns) => WithPage((page, window, _) =>
    {
        page.RestoreViewMode(TaggingViewMode.Grid);
        ListBox grid = page.ShownList;
        window.UpdateLayout();
        MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
        grid.Width = (columns + .5) * panel.ColumnWidth;
        window.UpdateLayout();
        Assert.Equal(columns, panel.Columns);
        grid.SelectedIndex = 0;
        Assert.True(grid.ContainerFromIndex(0)!.Focus());

        Press(PhysicalKey.ArrowLeft, 0);
        for (int i = 1; i < grid.ItemCount; i++) Press(PhysicalKey.ArrowRight, i);
        Press(PhysicalKey.ArrowRight, grid.ItemCount - 1);
        for (int i = grid.ItemCount - 2; i >= 0; i--) Press(PhysicalKey.ArrowLeft, i);
        Press(PhysicalKey.ArrowDown, columns);
        Press(PhysicalKey.ArrowUp, 0);

        void Press(PhysicalKey key, int index)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Same(page.Rows[index], Assert.Single(grid.Selection.SelectedItems));
            Assert.Same(grid.ContainerFromIndex(index), window.FocusManager!.GetFocusedElement());
        }
    }, itemCount: 5);

    internal static void WithPage(Action<TaggingPage, Window, DesktopSessionHost> check, int itemCount = 3, int width = 1100) =>
        BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false,
            DownloadPath = Path.Combine(profile.Path, "media") }.SaveConfig(profile.Path);
        DesktopSessionHost host = new(profile.Path, []);
        TaggingPage? page = null;
        Window window = new() { Width = width, Height = 640 };
        try
        {
            BooruComponentDispatcher.Wait(host.StartAsync());
            TagQueueItem[] items = Enumerable.Range(1, itemCount).Select(index => TaggingLayoutRhythmTests.Item() with
            {
                AssetId = "asset-" + index, MediaId = "media-" + index
            }).ToArray();
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync(items));
            BooruComponentDispatcher.Wait(host.SetTagQueueStatesAsync([KeyValuePair.Create(items[2].Key, TagQueueState.Done)]));
            page = new TaggingPage(host);
            window.Content = page;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.Filter = TaggingQueueFilter.All;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(itemCount, page.Rows.Count);
            check(page, window, host);
        }
        finally
        {
            window.Close();
            page?.End();
            BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
        }
    });
}
