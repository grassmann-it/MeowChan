using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Gallery viewer construction")]
public sealed class TaggingResponsiveSelectionBarTests
{
    [Fact]
    public void TopDockPrecedesTheTaggingToolbar() => WithConfiguredPage((page, window, _, _) =>
    {
        window.Height = 940;
        page.RestorePanelEnabled(true);
        page.ShownList.SelectedIndex = 0;
        ContextGestures.Settle(window);
        page.ApplyPanelPlacement(MediaSidebarPlacement.Top, save: false);
        ContextGestures.Settle(window);
        Control panel = Assert.IsAssignableFrom<Control>(page.PanelForTests);
        Control header = page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "TaggingHeader");
        Rect dock = new(panel.TranslatePoint(default, page)!.Value, panel.Bounds.Size);
        Rect tools = new(header.TranslatePoint(default, page)!.Value, header.Bounds.Size);
        Assert.True(panel.IsEffectivelyVisible && header.IsEffectivelyVisible && dock.Height > 0 && tools.Height > 0);
        Assert.InRange(dock.Top, 0, WorkspaceMetrics.Space12);
        Assert.True(dock.Bottom <= tools.Top, $"Tagging {dock} above {tools}");
    }, width: 1380);

    [Fact]
    public void ReturningToOneSelectionRemovesTheCombinedTaggingAccent() => WithConfiguredPage((page, window, _, _) =>
    {
        page.ShownList.Selection.Select(0);
        page.ShownList.Selection.Select(1);
        Settle(window);
        Assert.Equal(2, page.SelectedCount);
        Assert.Contains("primary", page.SelectionTagButton.Classes);

        page.ShownList.Selection.Deselect(1);
        Settle(window);
        Assert.Equal(1, page.SelectedCount);
        Assert.True(page.SelectionTagButton.IsEffectivelyEnabled && page.SelectionTagButton.IsEffectivelyVisible);
        Assert.Equal(CommandLabel("media.tags.edit"), Assert.IsAssignableFrom<IconLabel>(page.SelectionTagButton.Content).Text);
        Assert.DoesNotContain("primary", page.SelectionTagButton.Classes);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void CountAndTwoDirectActionsKeepTheirOrderInEveryWorkView(string language) => WithConfiguredPage((page, window, host, _) =>
    {
        Texts.SetLanguage(language);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Grid row = Assert.IsType<Grid>(page.SelectionBar.Child);
        Assert.Equal(2, row.Children.Count);
        StackPanel actions = Assert.IsType<StackPanel>(row.Children[0]);
        StackPanel selectionEnd = Assert.IsType<StackPanel>(row.Children[1]);
        Assert.Same(selectionEnd, row.Children[^1]);
        Assert.Equal(AutomationControlType.Group, AutomationProperties.GetControlTypeOverride(selectionEnd));
        Assert.Equal(Texts.T("media.selection.exportScope"), AutomationProperties.GetName(selectionEnd));
        Assert.Equal(new Control[] { page.SelectionText, page.SelectionClearButton }, selectionEnd.Children);
        Assert.Equal(new Control[] { page.SelectionTagButton, page.SelectionDoneButton, page.SelectionStampButton },
            actions.Children);
        Assert.DoesNotContain(actions.Children.OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) is "tagging.selection.suggestions" or "tagging.selection.similar");
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(page.SelectionText));
        Assert.False(page.SelectionBar.IsVisible);
        Assert.False(page.SelectionStampButton.IsVisible);
        Assert.Null(page.SelectionMenuModel());
        Assert.True(page.StartButton.Classes.Contains("primary"));

        // Single selection: editing is secondary and suggestions and similarity live in the selection/row menus.
        page.ShownList.Selection.Select(0);
        Assert.True(page.SelectionBar.IsVisible);
        Assert.False(page.StartButton.Classes.Contains("primary"));
        Assert.Contains("bar-button", page.SelectionTagButton.Classes);
        Assert.DoesNotContain("primary", page.SelectionTagButton.Classes);
        Assert.False(page.SelectionDoneButton.Classes.Contains("primary"));
        Assert.False(page.SelectionStampButton.IsVisible);
        Assert.Equal(CommandLabel("media.tags.edit"), Assert.IsAssignableFrom<IconLabel>(page.SelectionTagButton.Content).Text);
        Assert.Contains(page.SelectionMenuModel()!.Entries, entry => entry.Id == TaggingCommands.FindSimilar);
        Assert.DoesNotContain(page.SelectionMenuModel()!.Entries, entry => entry.Id == "tagging.suggestions");

        TagQueueItem first = page.Rows[0].Item;
        TagSuggestionStore store = new(host.ProfileLeaseForTests);
        store.CommitRuns([new(first.Sha256, first.Length, new("test-adapter", "test-tagger", "1.2", "test-model", "r1"),
            TagSuggestionStore.TaggedOutcome, [new("river", "General", 0.9)])]);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.SelectionMenuModel()!.Entries, entry => entry.Id == "tagging.suggestions");
        Assert.Contains(page.ListMenuModel()!.Entries, entry => entry.Id == "tagging.suggestions");
        Assert.DoesNotContain(actions.Children.OfType<Button>(),
            button => AutomationProperties.GetAutomationId(button) == "tagging.selection.suggestions");

        // Multi-selection: single-item menu extras drop out while direct order, primary handoff, and scoped accessible names stay stable across WorkViews.
        page.ShownList.Selection.Select(1);
        foreach (WorkView view in WorkViewSetting.All)
        {
            page.ApplyWorkView(view);
            Settle(window);
            Assert.Equal(Texts.T("media.selection.count", 2), page.SelectionText.Text);
            Assert.Equal(CommandLabel("tagging.tag-together"), Assert.IsAssignableFrom<IconLabel>(page.SelectionTagButton.Content).Text);
            Assert.Equal(CommandLabel("tagging.mark-done"), Assert.IsAssignableFrom<IconLabel>(page.SelectionDoneButton.Content).Text);
            Assert.True(page.SelectionTagButton.IsEffectivelyVisible);
            Assert.True(page.SelectionTagButton.Classes.Contains("primary"));
            Assert.True(page.SelectionDoneButton.IsEffectivelyVisible);
            Assert.False(page.SelectionDoneButton.Classes.Contains("primary"));
            Assert.False(page.StartButton.Classes.Contains("primary"));
            Assert.False(page.SelectionStampButton.IsVisible);
            Assert.True(page.SelectionMoreButton.IsEffectivelyVisible);
            Assert.Equal(Texts.T("tagging.page.selection.name") + " · " + MediaLibraryCatalog.SelectionCount(2),
                AutomationProperties.GetName(page.SelectionMoreButton));
            Assert.Equal(
                new[]
                {
                    TaggingCommands.ApplyStamp, TaggingCommands.MarkSkipped, TaggingCommands.MarkOpen,
                    TaggingCommands.ContinueHere, TaggingCommands.GroupNew, TaggingCommands.GroupRemove, TaggingCommands.Remove
                },
                page.SelectionMenuModel()!.Entries.Select(entry => entry.Id).ToArray());
            Assert.Single(page.Header.Children, control => ReferenceEquals(control, page.SelectionMoreButton));
            Assert.All(page.Actions.Children.OfType<Button>(), action =>
                Assert.NotEqual(action.IsEffectivelyVisible, page.IsQueueOverflowed(action)));

            Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);
            Assert.Equal(row.Bounds.Width, selectionEnd.Bounds.Right, precision: 1);
            Assert.True(page.SelectionText.Bounds.Right <= page.SelectionClearButton.Bounds.Left);
            Assert.Equal(selectionEnd.Bounds.Width, page.SelectionClearButton.Bounds.Right, precision: 1);
        }

        page.SelectionClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(page.SelectionBar.IsVisible);
        Assert.Equal(0, page.SelectedCount);
        Assert.True(page.StartButton.Classes.Contains("primary"));
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void NarrowWidthKeepsTheSelectionCountAndClearTogetherAndOffersActionsInMore(string language)
    {
        using IDisposable state = PreserveGlobalState();
        TaggingPageSelectionTests.WithPage((page, window, _) =>
        {
            Texts.SetLanguage(language);
            Dispatcher.UIThread.RunJobs();
            page.ShownList.Selection.Select(0);
            page.ShownList.Selection.Select(1);
            Grid row = Assert.IsType<Grid>(page.SelectionBar.Child);
            StackPanel actions = Assert.IsType<StackPanel>(row.Children[0]);
            StackPanel selectionEnd = Assert.IsType<StackPanel>(row.Children[1]);

            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(page.SelectionBar.IsVisible);
            Assert.All(actions.Children, action => Assert.False(action.IsEffectivelyVisible));
            Assert.Contains(page.HeaderMenuModel()!.Entries, entry => entry.Id == TaggingCommands.TagTogether);
            Assert.Contains(page.HeaderMenuModel()!.Entries, entry => entry.Id == TaggingCommands.MarkDone);
            Assert.True(page.SelectionMoreButton.IsEffectivelyVisible);
            Assert.Equal(row.Bounds.Width, selectionEnd.Bounds.Right, precision: 1);
            Assert.True(page.SelectionText.Bounds.Right <= page.SelectionClearButton.Bounds.Left);
            Assert.Equal(selectionEnd.Bounds.Width, page.SelectionClearButton.Bounds.Right, precision: 1);

            page.SelectionClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(page.SelectionBar.IsVisible);
            Assert.Equal(0, page.SelectedCount);
        }, width: 220);
    }

    [Fact]
    public void PopulatedStampCanBePinnedAndUnusableStampStaysOffSelectionBar() => WithConfiguredPage((page, window, host, items) =>
    {
        string? savedLayouts = null;
        ToolbarCustomization.Save = text => { savedLayouts = text; return Task.CompletedTask; };
        Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve(TaggingPage.SelectionStampPolicyId, WorkView.Advanced));

        // Add an untaggable Booru preview (allowed by a General content boundary, no local tag slot) and a group with an empty stamp.
        BooruContentProfileStore rules = new(host.ProfileLeaseForTests);
        using (ProfileAdmissionToken writer = host.ProfileLeaseForTests.Admission.EnterOrdinaryWriter())
            rules.SaveAdmitted(new BooruContentSettings(BooruPostClaimRating.General, string.Empty, []), rules.Load().Revision, writer);
        new BooruCatalogStore(host.ProfileDirectory, host.ProfileLeaseForTests).UpsertPost(
            new BooruPostClaim("danbooru", "42", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
            DateTimeOffset.UnixEpoch);
        TagQueueItem booruPreview = new(BooruMediaIdentity.Thread("42"), items[0].Directory, "asset-booru",
            "f" + new string('b', 63), 256, "booru-42", "preview", null, null, null, "42", false, null, "preview-42.png",
            SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch.AddSeconds(10));
        BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync([booruPreview]));
        BooruComponentDispatcher.Wait(host.CreateTagQueueGroupAsync("EmptyStampGroup", [items[1].Key]));
        page.Refresh();
        Settle(window);

        // Empty stamp: cannot pin, and even a forced Bar layout never puts an empty stamp onto the selection bar.
        page.Stamp = new QuickTagStamp([]);
        page.ShownList.Selection.Select(0);
        Assert.False(page.StampPinButton.IsEnabled);
        Assert.Equal(Texts.T("tagging.menu.reason.stampEmpty"), ToolTip.GetTip(page.StampPinButton));
        Assert.False(page.SelectionStampButton.IsVisible);

        ToolbarCustomization.Load(new ToolbarLayoutSetBuilder(TaggingPage.SelectionBarKey, TaggingPage.SelectionStampPolicyId).Format());
        Settle(window);
        Assert.True(page.IsSelectionStampPinned);
        Assert.False(page.SelectionStampButton.IsVisible);
        Assert.True(page.StampPinButton.IsEnabled); // Still unpinnable while pinned with an empty stamp.
        ToolbarCustomization.Load(string.Empty);
        Settle(window);

        // Populated stamp: still under Selection More by default until explicitly pinned.
        BooruComponentDispatcher.Wait(host.DefinePrivateTagAsync("river"));
        BooruComponentDispatcher.Wait(host.DefinePrivateTagAsync("forest"));
        page.Stamp = new QuickTagStamp(["river", "forest"]);
        Assert.True(page.StampPinButton.IsEnabled);
        Assert.False(page.StampPinButton.IsChecked == true);
        Assert.False(page.SelectionStampButton.IsVisible);
        Assert.True(page.SelectionMenuModel()!.Entries.Single(entry => entry.Id == TaggingCommands.ApplyStamp).Available);

        // Pin via the stamp popover toggle: persists through ToolbarCustomization and shows neutral direct action.
        page.StampPinButton.IsChecked = true;
        page.StampPinButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);

        Assert.True(page.IsSelectionStampPinned);
        Assert.False(string.IsNullOrEmpty(savedLayouts));
        ToolbarItemChoice? choice = ToolbarCustomization.Current.For(TaggingPage.SelectionBarKey).Choice(TaggingPage.SelectionStampPolicyId);
        Assert.NotNull(choice);
        Assert.Equal(ToolbarPlacement.Bar, choice!.Placement);
        Assert.True(choice.Pinned);
        Assert.True(page.SelectionStampButton.IsEffectivelyVisible);
        Assert.True(page.SelectionStampButton.IsEnabled);
        Assert.False(page.SelectionStampButton.Classes.Contains("primary"));
        Assert.Equal(Texts.T("media.selection.stampCount", "2"), Assert.IsAssignableFrom<IconLabel>(page.SelectionStampButton.Content).Text);
        Assert.Equal(CommandCatalog.Get(TaggingCommands.ApplyStamp).Icon, MenuIcons.KeyOf(Assert.IsAssignableFrom<IconLabel>(page.SelectionStampButton.Content).Icon));

        // Clicking the pinned stamp applies its tags only to the displayed selection.
        Assert.Equal(items[0].Key, Assert.IsType<TaggingQueueRow>(Assert.Single(page.ShownList.Selection.SelectedItems)).Key);
        Assert.All(items, item => Assert.Empty(TagNames(item)));
        ContextGestures.Click(page.SelectionStampButton);
        BooruComponentDispatcher.WaitUntil(() => TagNames(items[0]).Length == 2,
            "pinned stamp writes private tags to the selected row");
        Assert.Equal(new[] { "forest", "river" }, TagNames(items[0]));
        Assert.All(items.Skip(1), item => Assert.Empty(TagNames(item)));

        string[] TagNames(TagQueueItem item)
        {
            var subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(item.ToLibraryEntry()));
            var snapshot = Assert.IsType<PrivateTagStoreSnapshot>(host.GetPublishedPrivateTagSnapshot().Snapshot);
            return snapshot.TagsOf(subject).Select(tag => tag.Name.Display).Order(StringComparer.Ordinal).ToArray();
        }

        // Reload round-trip preserves the pin state.
        ToolbarCustomization.Load(string.Empty);
        Settle(window);
        Assert.False(page.SelectionStampButton.IsVisible);
        ToolbarCustomization.Load(savedLayouts);
        Settle(window);
        Assert.True(page.SelectionStampButton.IsEffectivelyVisible);

        // Untaggable Booru preview keeps the pinned stamp hidden and disables Tag without primary accent.
        int booruIndex = Enumerable.Range(0, page.Rows.Count).Single(i => page.Rows[i].Key == booruPreview.Key);
        page.ShownList.SelectedItems!.Clear();
        page.ShownList.SelectedIndex = booruIndex;
        Settle(window);
        Assert.Equal(1, page.SelectedCount);
        Assert.False(page.SelectionStampButton.IsVisible);
        Assert.False(page.SelectionTagButton.IsEnabled);
        Assert.False(page.SelectionTagButton.Classes.Contains("primary"));
        Assert.False(page.StartButton.Classes.Contains("primary"));

        // Switching to a group whose stamp is empty hides the pinned stamp even for a taggable member.
        TaggingGroupChoice emptyGroup = Assert.Single(page.GroupChoices, g => g.Label == "EmptyStampGroup");
        page.GroupBox.SelectedItem = emptyGroup;
        Settle(window);
        Assert.Single(page.Rows);
        page.ShownList.SelectedIndex = 0;
        Settle(window);
        Assert.False(page.SelectionStampButton.IsVisible);

        // Returning to All restores the populated shared stamp; unpinning removes it cleanly.
        page.GroupBox.SelectedItem = page.GroupChoices[0];
        Settle(window);
        page.ShownList.SelectedIndex = 0;
        Settle(window);
        Assert.True(page.SelectionStampButton.IsEffectivelyVisible);

        page.StampPinButton.IsChecked = false;
        page.StampPinButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(page.IsSelectionStampPinned);
        Assert.False(page.SelectionStampButton.IsVisible);
    }, width: 1920, savedEntries: true);

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void StampFlyoutAlignsItsFullWidthActionAndCentersIconAndLabel(string language) => WithConfiguredPage((page, _, host, _) =>
    {
        Texts.SetLanguage(language);
        BooruComponentDispatcher.Wait(host.DefinePrivateTagAsync("river"));
        page.Stamp = new QuickTagStamp(["river"]);
        Flyout flyout = Assert.IsType<Flyout>(page.StampButton.Flyout);
        flyout.ShowAt(page.StampButton);

        StackPanel body = Assert.IsType<StackPanel>(flyout.Content);
        Grid row = body.Children.OfType<Grid>().Single(control => control.Name == "TaggingStampEditor");
        ToggleButton pin = page.StampPinButton;
        BooruComponentDispatcher.WaitUntil(() => pin.Bounds.Width > 0 && pin.GetVisualDescendants().OfType<IconLabel>().Any(),
            "layout of the stamp flyout action");
        Button add = row.Children.OfType<Button>().Single();
        Rect pinBounds = BoundsIn(pin, body);
        Rect rowBounds = BoundsIn(row, body);
        Assert.Equal(body.Bounds.Width, pinBounds.Width, 0.5);
        Assert.Equal(rowBounds.Left, pinBounds.Left, 0.5);
        Assert.Equal(rowBounds.Right, pinBounds.Right, 0.5);
        Assert.Equal(rowBounds.Right, BoundsIn(add, body).Right, 0.5);
        Assert.Equal(WorkspaceMetrics.Space8, pinBounds.Top - rowBounds.Bottom, 0.5);
        Assert.Contains("primary", pin.Classes);
        Assert.DoesNotContain("primary", add.Classes);

        IconLabel content = Assert.Single(pin.GetVisualDescendants().OfType<IconLabel>());
        Rect slot = BoundsIn(content.Children[0], pin);
        Rect label = BoundsIn(content.Label, pin);
        Assert.Equal(pin.Bounds.Width / 2, BoundsIn(content, pin).Center.X, 1);
        Assert.True(slot.Right < label.Left);
        Assert.Equal(slot.Center.Y, label.Center.Y, 1);
        flyout.Hide();
    });

    [Fact]
    public void EmptyFilteredListGridAndGroupSwitchesKeepInvariantsAndCloseOpenMenus() => WithConfiguredPage((page, window, host, items) =>
    {
        // Filtered-empty state: Show all owns primary, Start loses primary.
        page.Filter = TaggingQueueFilter.Skipped;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TaggingEmptyKind.FilterNoHits, page.EmptyKind);
        Assert.False(page.SelectionBar.IsVisible);
        Assert.False(page.StartButton.Classes.Contains("primary"));
        Assert.True(page.EmptyShowAllButton.Classes.Contains("primary"));

        page.Filter = TaggingQueueFilter.All;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TaggingEmptyKind.None, page.EmptyKind);
        Assert.True(page.StartButton.Classes.Contains("primary"));

        // Create a group holding only item 1 so switching groups drops item 0 from selection.
        BooruComponentDispatcher.Wait(host.CreateTagQueueGroupAsync("FocusGroup", [items[1].Key]));
        page.Refresh();
        Dispatcher.UIThread.RunJobs();

        // Select two items, open Selection More, then switch List -> Grid: selection and primary accent survive, stale menu closes.
        page.ShownList.Selection.Select(0);
        page.ShownList.Selection.Select(1);
        window.UpdateLayout();
        Settle(window);
        page.ShowSelectionMenu();
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.OpenSelectionMenu?.IsOpen);

        page.RestoreViewMode(TaggingViewMode.Grid);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Null(page.OpenSelectionMenu);
        Assert.Equal(TaggingViewMode.Grid, page.ViewMode);
        Assert.Equal(2, page.SelectedCount);
        Assert.True(page.SelectionBar.IsVisible);
        Assert.True(page.SelectionTagButton.Classes.Contains("primary"));
        Assert.False(page.StartButton.Classes.Contains("primary"));

        // Open menu in Grid, then switch back to List: selection survives and stale menu closes.
        Settle(window);
        page.ShowSelectionMenu();
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.OpenSelectionMenu?.IsOpen);

        page.RestoreViewMode(TaggingViewMode.List);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Null(page.OpenSelectionMenu);
        Assert.Equal(2, page.SelectedCount);
        Assert.True(page.SelectionTagButton.Classes.Contains("primary"));

        // Select only item 0 (outside FocusGroup), open Selection More, switch to FocusGroup: menu closes, selection clears, Start regains primary.
        page.ShownList.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Settle(window);
        page.ShowSelectionMenu();
        Dispatcher.UIThread.RunJobs();
        Assert.True(page.OpenSelectionMenu?.IsOpen);

        TaggingGroupChoice group = Assert.Single(page.GroupChoices, choice => choice.Label == "FocusGroup");
        page.GroupBox.SelectedItem = group;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(page.OpenSelectionMenu);
        Assert.Equal(0, page.SelectedCount);
        Assert.False(page.SelectionBar.IsVisible);
        Assert.True(page.StartButton.Classes.Contains("primary"));

        // Clearing the queue preserves the selected named group and its way back to All.
        BooruComponentDispatcher.Wait(host.ClearTagQueueAsync());
        page.Refresh();
        BooruComponentDispatcher.WaitUntil(() => page.EmptyKind == TaggingEmptyKind.GroupEmpty, "the selected empty group");
        Settle(window);
        Assert.Equal(group, page.GroupBox.SelectedItem);
        Assert.Contains(group.Label, page.EmptyText.Text, StringComparison.Ordinal);
        Assert.True(page.EmptyShowAllButton.Classes.Contains("primary"));
        Assert.False(page.EmptyMediaButton.IsEffectivelyVisible);
        ContextGestures.Click(page.EmptyShowAllButton);
        Assert.Equal(TaggingEmptyKind.QueueEmpty, page.EmptyKind);
        Assert.False(page.StartButton.Classes.Contains("primary"));
        Assert.True(page.EmptyMediaButton.Classes.Contains("primary"));
        bool addRequested = false;
        page.AddRequested = () => addRequested = true;
        ContextGestures.Click(page.EmptyMediaButton);
        Assert.True(addRequested);
    });

    [Fact]
    public void DirectActionsUseDisplayedSelectionAndQueueRemovePreservesFiles() => WithConfiguredPage((page, window, host, items) =>
    {
        // Create actual files on disk backing the queued entries to verify queue removal never touches files.
        string[] paths = items.Select(item => Path.Combine(item.Directory, item.Name)).ToArray();
        Directory.CreateDirectory(items[0].Directory);
        foreach (string path in paths) File.WriteAllBytes(path, [1, 2, 3, 4]);

        // Direct "Mark as finished" acts only on the displayed selection (item 0), leaving item 1 open.
        page.ShownList.SelectedIndex = 0;
        window.UpdateLayout();
        page.SelectionDoneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BooruComponentDispatcher.WaitUntil(() => page.Queue.Items.Single(i => i.Key == items[0].Key).State == TagQueueState.Done,
            "SelectionDoneButton marks selected entry finished");
        Assert.Equal(TagQueueState.Open, page.Queue.Items.Single(i => i.Key == items[1].Key).State);

        // Key D in list focus marks the displayed selection (item 1) finished.
        page.ShownList.SelectedIndex = 1;
        window.UpdateLayout();
        ListBoxItem secondRow = Assert.IsType<ListBoxItem>(page.ShownList.ContainerFromIndex(1));
        secondRow.Focus();
        KeyEventArgs doneKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.D, Source = secondRow };
        secondRow.RaiseEvent(doneKey);
        Assert.True(doneKey.Handled);
        BooruComponentDispatcher.WaitUntil(() => page.Queue.Items.Single(i => i.Key == items[1].Key).State == TagQueueState.Done,
            "D key marks selected entry finished");

        // Selection menu "Remove from queue" removes only the displayed selection and preserves every file on disk.
        page.ShownList.SelectedIndex = 0;
        ContextMenuEntry removeEntry = page.SelectionMenuModel()!.Entries.Single(entry => entry.Id == TaggingCommands.Remove);
        Assert.True(removeEntry.Available);
        Assert.True(removeEntry.Dangerous);
        removeEntry.Invoke!();
        BooruComponentDispatcher.WaitUntil(() => !page.Queue.Contains(items[0].Key), "menu remove drops selected queue entry");
        Assert.True(page.Queue.Contains(items[1].Key));
        Assert.All(paths, path => Assert.True(File.Exists(path), path));

        // Delete key in list focus removes the remaining selected queue entry and still leaves every file untouched.
        page.ShownList.SelectedItems!.Clear();
        page.ShownList.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        ListBoxItem currentFirst = Assert.IsType<ListBoxItem>(page.ShownList.ContainerFromIndex(0));
        TagQueueKey removedByKey = page.Rows[0].Key;
        currentFirst.Focus();
        KeyEventArgs deleteKey = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, Source = currentFirst };
        currentFirst.RaiseEvent(deleteKey);
        Assert.True(deleteKey.Handled);
        BooruComponentDispatcher.WaitUntil(() => !page.Queue.Contains(removedByKey), "Delete key removes selected queue entry");
        Assert.All(paths, path => Assert.True(File.Exists(path), path));

        // macOS shortcut contract: Cmd+Backspace removes from queue in "tagging" context only, ignores TextBox, and stays distinct from Trash.
        EffectiveShortcutBindings mac = EffectiveShortcutBindings.Build(new ShortcutBindingsSection(), ShortcutPlatform.MacOS);
        KeyEventArgs cmdBackspaceOnList = new() { Key = Key.Back, KeyModifiers = KeyModifiers.Meta, Source = currentFirst };
        KeyEventArgs cmdBackspaceInText = new() { Key = Key.Back, KeyModifiers = KeyModifiers.Meta, Source = new TextBox() };
        Assert.True(mac.Matches(cmdBackspaceOnList, TaggingCommands.Remove, "tagging"));
        Assert.False(mac.Matches(cmdBackspaceInText, TaggingCommands.Remove, "tagging"));
        Assert.False(mac.Matches(cmdBackspaceOnList, TaggingCommands.Remove, "archive"));
        Assert.False(mac.Matches(cmdBackspaceOnList, CommandCatalog.MoveMediaToTrash, "tagging"));
    });

    [Theory]
    [InlineData("de")]
    [InlineData("ja")]
    public void AllGroupsLabelFitsAt1380(string language) => WithConfiguredPage((page, window, _, _) =>
    {
        Texts.SetLanguage(language);
        page.RestorePanelEnabled(false);
        BooruReviewTestPlatform.Resize(window, 1380);
        Settle(window);

        string expected = Texts.T("tagging.page.group.all");
        Assert.Equal(WorkspaceMetrics.InputHeight, page.PanelToggle.Bounds.Width);
        Assert.Equal(WorkspaceMetrics.InputHeight, page.PanelToggle.Bounds.Height);
        TrimTipTextBlock label = Assert.Single(page.GroupBox.GetVisualDescendants().OfType<TrimTipTextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == expected);
        Assert.False(label.IsTrimmed);
    });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Responsive800To1280To1920RoundTripKeepsHeaderAndSelectionBarStable(string language) => WithConfiguredPage((page, window, _, _) =>
    {
        Texts.SetLanguage(language);
        Dispatcher.UIThread.RunJobs();
        page.RestorePanelEnabled(true);

        page.ShownList.Selection.Select(0);
        page.ShownList.Selection.Select(1);
        Grid selectionRow = Assert.IsType<Grid>(page.SelectionBar.Child);
        StackPanel actions = Assert.IsType<StackPanel>(selectionRow.Children[0]);
        StackPanel selectionEnd = Assert.IsType<StackPanel>(selectionRow.Children[1]);

        // 800: Start + Progress stay together on one row; Group + Filter sit together below them while the sidebar docks at the bottom.
        BooruReviewTestPlatform.Resize(window, 800);
        Settle(window);
        Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
        AssertQueueActions();
        Rect start800 = BoundsIn(page.StartButton, page.Header);
        Rect progress800 = BoundsIn(page.ProgressText, page.Header);
        Rect group800 = BoundsIn(page.GroupBox, page.Header);
        Rect filter800 = BoundsIn(page.FilterBox, page.Header);
        double headerHeight800 = page.Header.Bounds.Height;
        Assert.True(Math.Abs(start800.Center.Y - progress800.Center.Y) <= 4, $"{language}/800 start={start800}, progress={progress800}");
        Assert.True(start800.Right < progress800.Left, $"{language}/800 start={start800}, progress={progress800}");
        Assert.True(group800.Top >= start800.Bottom - 1, $"{language}/800 start={start800}, group={group800}");
        Assert.True(filter800.Top >= start800.Bottom - 1, $"{language}/800 start={start800}, filter={filter800}");
        Assert.True(Math.Abs(group800.Center.Y - filter800.Center.Y) <= 4, $"{language}/800 group={group800}, filter={filter800}");
        Assert.True(group800.Right < filter800.Left, $"{language}/800 group={group800}, filter={filter800}");
        Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);

        // 1280: Both Group and Filter remain fully legible side-by-side with full minimum widths.
        BooruReviewTestPlatform.Resize(window, 1280);
        Settle(window);
        AssertSidebarSlot();
        AssertQueueActions();
        Rect group1280 = BoundsIn(page.GroupBox, page.Header);
        Rect filter1280 = BoundsIn(page.FilterBox, page.Header);
        Assert.True(page.GroupBox.IsEffectivelyVisible && page.FilterBox.IsEffectivelyVisible);
        Assert.True(Math.Abs(group1280.Center.Y - filter1280.Center.Y) <= 4);
        Assert.True(group1280.Right < filter1280.Left);
        Assert.True(group1280.Width >= TaggingHeaderSettings.GroupMinWidth - 1, $"{language}/1280 group={group1280}");
        Assert.True(filter1280.Width >= TaggingHeaderSettings.FilterMinWidth - 1, $"{language}/1280 filter={filter1280}");
        Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);

        // At 1920 the selection is the only group on the second line.
        BooruReviewTestPlatform.Resize(window, 1920);
        Settle(window);
        Rect start1920 = BoundsIn(page.StartButton, page.Header);
        Rect progress1920 = BoundsIn(page.ProgressText, page.Header);
        Rect group1920 = BoundsIn(page.GroupBox, page.Header);
        Rect filter1920 = BoundsIn(page.FilterBox, page.Header);
        Assert.True(Math.Abs(start1920.Center.Y - group1920.Center.Y) <= 6, $"{language}/1920 start={start1920}, group={group1920}");
        Assert.True(Math.Abs(start1920.Center.Y - filter1920.Center.Y) <= 6, $"{language}/1920 start={start1920}, filter={filter1920}");
        Assert.True(progress1920.Right < group1920.Left, $"{language}/1920 progress={progress1920}, group={group1920}");
        Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);
        AssertSidebarSlot();
        AssertQueueActions();
        Assert.Equal(TaggingHeaderKind.A, page.Header.Plan?.Kind);
        Assert.Equal(1, Assert.Single(page.Header.Plan!.Placements, slot => slot.Group == TaggingHeaderGroup.More).Row);
        double withSidebar = page.Header.Bounds.Width;
        ContextGestures.Click(page.PanelToggle);
        Assert.False(page.IsPanelShown);
        Assert.True(page.Header.Bounds.Width > withSidebar);
        Assert.Equal(7, page.Header.Plan?.QueueLabels);
        Assert.Equal(0, page.QueueOverflowCount);
        AssertQueueActions();
        ContextGestures.Click(page.PanelToggle);
        AssertSidebarSlot();
        Assert.Equal(withSidebar, page.Header.Bounds.Width, precision: 1);
        AssertQueueActions();

        // Return 1920 -> 800: reproduces the exact initial 800 arrangement with the sidebar docked at the bottom.
        BooruReviewTestPlatform.Resize(window, 800);
        Settle(window);
        Assert.True(page.IsPanelShown && page.IsPanelAtBottom);
        AssertQueueActions();
        Rect startReturn = BoundsIn(page.StartButton, page.Header);
        Rect groupReturn = BoundsIn(page.GroupBox, page.Header);
        Rect filterReturn = BoundsIn(page.FilterBox, page.Header);
        Assert.Equal(headerHeight800, page.Header.Bounds.Height, precision: 1);
        Assert.Equal(start800.Top, startReturn.Top, precision: 1);
        Assert.Equal(group800.Top, groupReturn.Top, precision: 1);
        Assert.Equal(filter800.Top, filterReturn.Top, precision: 1);
        Assert.True(actions.Bounds.Right <= selectionEnd.Bounds.Left);
        Assert.Equal(selectionRow.Bounds.Width, selectionEnd.Bounds.Right, precision: 1);

        void AssertSidebarSlot()
        {
            Assert.True(page.IsPanelShown);
            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.PanelForTests);
            Rect header = BoundsIn(page.Header, page);
            Assert.InRange(header.Right, 1, BoundsIn(sidebar, page).Left);
            Assert.True(header.Width + sidebar.Bounds.Width <= page.Bounds.Width);
        }

        void AssertQueueActions()
        {
            TaggingHeaderPlan plan = Assert.IsType<TaggingHeaderPlan>(page.Header.Plan);
            Assert.Equal(7, plan.QueueInline | plan.QueueMenu);
            Assert.Equal(0, plan.QueueInline & plan.QueueMenu);
            Assert.Equal(plan.QueueInline & 4, plan.QueueLabels & 4);
            Button[] buttons = [page.GroupManageButton, page.ClearDoneButton, page.ClearButton];
            string[] ids = ["tagging.toolbar.groups", "tagging.clear-done", "tagging.clear"];
            string[] entries = page.HeaderMenuModel()?.Entries.Select(entry => entry.Id).ToArray() ?? [];
            for (int i = 0; i < buttons.Length; i++)
            {
                bool inline = (plan.QueueInline & (1 << i)) != 0;
                Assert.Equal(inline, buttons[i].IsEffectivelyVisible);
                Assert.Equal(inline ? 0 : 1, entries.Count(id => id == ids[i]));
                if (inline)
                {
                    Rect button = BoundsIn(buttons[i], page.Header);
                    Assert.InRange(button.Left, 0, page.Header.Bounds.Width);
                    Assert.InRange(button.Right, button.Left, page.Header.Bounds.Width + 1);
                }
            }
        }
    }, width: 800);

    [Fact]
    public void OpenMoreMenuKeepsCommandsAndFocusUntilDismissedWhenListColumnShrinks() => WithConfiguredPage((page, window, _, _) =>
    {
        TransientPopupPolicy.Install();
        page.RestorePanelEnabled(false);

        // Find a width with a partially filled queue menu (Manage groups inline, other queue actions in More).
        int partialWidth = 0;
        for (int candidate = 1480; candidate >= 600; candidate -= 15)
        {
            BooruReviewTestPlatform.Resize(window, candidate);
            ContextGestures.Settle(window);
            if (page.GroupManageButton.IsEffectivelyVisible && page.QueueOverflowCount > 0 && page.SelectionMoreButton.IsEffectivelyVisible)
            {
                partialWidth = candidate;
                break;
            }
        }
        Assert.True(partialWidth > 0, "Expected a width where Manage groups stays inline while other queue actions overflow.");

        ContextGestures.Click(page.SelectionMoreButton);
        ContextMenu queueMenu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        Assert.True(queueMenu.IsOpen);
        Assert.DoesNotContain(queueMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.toolbar.groups"));
        MenuItem clearBefore = Assert.Single(queueMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tagging.clear"));
        MenuItem[] queueItems = queueMenu.Items.OfType<MenuItem>().ToArray();
        Assert.True(clearBefore.Focus(NavigationMethod.Directional));
        Assert.True(clearBefore.IsFocused);

        // Shrinking holds the original popup, entries, focus and placements until dismissal.
        BooruReviewTestPlatform.Resize(window, 420);
        ContextGestures.Settle(window);
        Assert.True(page.GroupManageButton.IsEffectivelyVisible);
        Assert.Same(queueMenu, page.OpenSelectionMenu);
        Assert.True(queueMenu.IsOpen);
        Popup queuePopup = Assert.Single(window.OpenedPopups, popup => ReferenceEquals(popup.Child, queueMenu));
        Assert.Same(page.SelectionMoreButton, queuePopup.PlacementTarget);
        Assert.Equal(queueItems, queueMenu.Items.OfType<MenuItem>());
        Assert.True(clearBefore.IsEffectivelyEnabled && clearBefore.IsFocused);
        queueMenu.Close();
        ContextGestures.Settle(window);
        Assert.False(page.GroupManageButton.IsEffectivelyVisible);
        Assert.False(page.ClearDoneButton.IsEffectivelyVisible);
        Assert.False(page.ClearButton.IsEffectivelyVisible);
        ContextGestures.Click(page.SelectionMoreButton);
        ContextMenu updatedQueue = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        MenuItem[] updatedQueueItems = updatedQueue.Items.OfType<MenuItem>().ToArray();
        Assert.Contains(updatedQueueItems, item => Equals(item.Tag, "tagging.toolbar.groups") && item.IsEffectivelyEnabled);
        Assert.Contains(updatedQueueItems, item => Equals(item.Tag, "tagging.clear-done") && item.IsEffectivelyEnabled);
        MenuItem clearAfter = Assert.Single(updatedQueueItems, item => Equals(item.Tag, "tagging.clear"));
        Assert.True(clearAfter.IsEffectivelyEnabled);
        updatedQueue.Close();
        ContextGestures.Settle(window);

        // Selection actions follow the same rule.
        BooruReviewTestPlatform.Resize(window, 900);
        page.ShownList.Selection.Select(0);
        page.ShownList.Selection.Select(1);
        ContextGestures.Settle(window);
        Assert.True(page.SelectionTagButton.IsEffectivelyVisible && page.SelectionDoneButton.IsEffectivelyVisible);

        ContextGestures.Click(page.SelectionMoreButton);
        ContextMenu selectionMenu = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        Assert.True(selectionMenu.IsOpen);
        Assert.DoesNotContain(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, TaggingCommands.TagTogether));
        Assert.DoesNotContain(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, TaggingCommands.MarkDone));
        MenuItem removeBefore = Assert.Single(selectionMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, TaggingCommands.Remove));
        MenuItem[] selectionItems = selectionMenu.Items.OfType<MenuItem>().ToArray();
        Assert.True(removeBefore.Focus(NavigationMethod.Directional));
        Assert.True(removeBefore.IsFocused);

        BooruReviewTestPlatform.Resize(window, 220);
        ContextGestures.Settle(window);
        Assert.True(page.SelectionTagButton.IsEffectivelyVisible && page.SelectionDoneButton.IsEffectivelyVisible);
        Assert.Same(selectionMenu, page.OpenSelectionMenu);
        Assert.True(selectionMenu.IsOpen);
        Assert.Equal(selectionItems, selectionMenu.Items.OfType<MenuItem>());
        Assert.True(removeBefore.IsFocused);
        selectionMenu.Close();
        ContextGestures.Settle(window);
        Assert.False(page.SelectionTagButton.IsEffectivelyVisible);
        Assert.False(page.SelectionDoneButton.IsEffectivelyVisible);
        ContextGestures.Click(page.SelectionMoreButton);
        ContextMenu updatedSelection = Assert.IsType<ContextMenu>(page.OpenSelectionMenu);
        MenuItem[] updatedSelectionItems = updatedSelection.Items.OfType<MenuItem>().ToArray();
        Assert.Contains(updatedSelectionItems, item => Equals(item.Tag, TaggingCommands.TagTogether));
        Assert.Contains(updatedSelectionItems, item => Equals(item.Tag, TaggingCommands.MarkDone));
        Assert.Single(updatedSelectionItems, item => Equals(item.Tag, TaggingCommands.Remove));
        updatedSelection.Close();
        ContextGestures.Settle(window);
    }, width: 1480);

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    [Fact]
    public void EveryUsedLocalizationKeyExistsInAllTwelveLanguages()
    {
        using IDisposable state = PreserveGlobalState();
        Texts.Initialize();
        string[] languages = ["en", "de", .. Texts.BundledPackCodes()];
        Assert.Equal(12, languages.Distinct(StringComparer.Ordinal).Count());
        string[] keys =
        [
            "queue.title", "command.table.choose-columns", "tagging.page.title", "tagging.page.selection.name", "tagging.page.selection.applyStamp",
            "tagging.page.selection.skip", "tagging.page.selection.reopen", "tagging.page.suggestions.open",
            "tagging.menu.reason.stampEmpty", "tagging.menu.reason.noTagging", "tagging.menu.reason.notReady",
            "media.selection.count", "media.selection.stampCount", "media.selection.clear", "media.selection.exportScope",
            "toolbar.customize.onBar", "toolbar.customize.pinnedTip", "workview.more", "workview.moreCount", "action.close"
        ];
        foreach (string language in languages)
        {
            Texts.SetLanguage(language);
            foreach (string key in keys)
                Assert.False(string.IsNullOrWhiteSpace(Texts.Own(key)), language + " · " + key);
        }
    }

    private static void WithConfiguredPage(Action<TaggingPage, Window, DesktopSessionHost, TagQueueItem[]> check,
        int itemCount = 3, int width = 1100, bool savedEntries = false) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable state = PreserveGlobalState();
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using TempDirectory media = new();
        string mediaDir = media.Path;
        new Config { AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = mediaDir }.SaveConfig(profile.Path);
        DesktopSessionHost? host = null;
        List<ArchiveAttachmentMatchingTests.Fixture> originals = [];
        TaggingPage? page = null;
        Window window = new() { Width = width, Height = 640 };
        try
        {
            TagQueueItem[] items = Enumerable.Range(1, itemCount).Select(index => savedEntries ? SavedItem(index) : new TagQueueItem(
                new ResourceId("4chan", "g", "123"), mediaDir, "asset-" + index,
                (index % 16).ToString("x") + new string('a', 63), 100 + index, "media-" + index, "original",
                null, null, null, null, false, $"file-{index}.png", $"file-{index}.png",
                SavedMediaKind.Image, TagQueueState.Open, DateTimeOffset.UnixEpoch.AddSeconds(index))).ToArray();
            host = new(profile.Path, []);
            BooruComponentDispatcher.Wait(host.StartAsync());
            BooruComponentDispatcher.Wait(host.EnqueueTagQueueAsync(items));
            if (itemCount >= 3)
                BooruComponentDispatcher.Wait(host.SetTagQueueStatesAsync([KeyValuePair.Create(items[2].Key, TagQueueState.Done)]));

            page = new TaggingPage(host)
            {
                TagServices = host.SelectionTagServices(),
                StartTagging = _ => Task.CompletedTask,
                AddRequested = () => { },
                FindSimilar = _ => Task.CompletedTask,
                ReadUserData = () => new(host.GetPublishedPrivateTagSnapshot().Snapshot, host.GetFavorites(), host.GetMediaRatings())
            };
            window.Content = page;
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            page.Filter = TaggingQueueFilter.All;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(itemCount, page.Rows.Count);
            check(page, window, host, items);
        }
        finally
        {
            window.Close();
            page?.End();
            if (host != null) BooruComponentDispatcher.Wait(host.DisposeAsync().AsTask());
            foreach (var original in originals) original.Dispose();
        }

        TagQueueItem SavedItem(int index)
        {
            var original = BooruComponentDispatcher.Wait(ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false,
                fileName: $"file-{index}.png", resource: new ResourceId("4chan", "g", (100 + index).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            originals.Add(original);
            ArchivedThreadView capture = RateAndTagWindowFixture.View(original);
            BooruComponentDispatcher.Wait(RateAndTagWindowFixture.SeedAsync(profile.Path, capture));
            GalleryEntry entry = Assert.Single(GallerySelection.Build(capture, [original.Snapshot]).Entries);
            return Assert.IsType<TagQueueItem>(TagQueueItem.From(entry, DateTimeOffset.UnixEpoch.AddSeconds(index)));
        }
    });

    private static IDisposable PreserveGlobalState()
    {
        string previousLanguage = Texts.Language;
        string previousLayouts = ToolbarCustomization.Current.Format();
        Func<string, Task>? previousSave = ToolbarCustomization.Save;
        ToolbarCustomization.Save = null;
        ToolbarCustomization.Load(string.Empty);
        return new StateScope(previousLanguage, previousLayouts, previousSave);
    }

    private sealed class StateScope(string language, string layouts, Func<string, Task>? save) : IDisposable
    {
        public void Dispose()
        {
            ToolbarCustomization.Save = null;
            ToolbarCustomization.Load(layouts);
            ToolbarCustomization.Save = save;
            Texts.SetLanguage(language);
        }
    }

    private sealed class ToolbarLayoutSetBuilder(string barKey, string itemId)
    {
        internal string Format() => ToolbarLayoutSet.Empty.With(barKey,
            new ToolbarLayout(ToolbarLabels.Text, [], [new ToolbarItemChoice(itemId, ToolbarPlacement.Bar, Pinned: true)])).Format();
    }

    private static Rect BoundsIn(Control control, Control ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static string CommandLabel(string id) => CommandCatalog.Label(id);
}
