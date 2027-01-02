using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopSmoke;

// Root dispatch only: MEOWCHAN_TAGGING_PAGE_ONLY. PT2: the tagging page in the real main window over the real host and tag-queue.json
// (three synthetic queue entries without files): the footer button opens it, progress and start label, Delete and Alt+Down from
// the list, the context menu, the stamp editor, the state filter, the clear question, the three work views and Light/Dark/English/
// German captures. The explicit gallery command uses a separate pair of archived images.
internal static class TaggingPageChecks
{
    private static readonly ResourceId Thread = new("4chan", "g", "123");

    private static TagQueueItem Item(int n) => new(Thread, "/media/123", "asset-" + n, n.ToString("x64"), 100 + n, "media-" + n,
        "original", "p" + n, null, null, null, false, null, "file-" + n + ".png", SavedMediaKind.Image, TagQueueState.Open,
        new DateTimeOffset(2026, 11, 14, 8, 0, 0, TimeSpan.Zero).AddSeconds(n));

    internal static async Task RunAsync(MainWindow window)
    {
        string language = Texts.Language;
        string mode = window.SessionHost.Config.WorkspaceMode;
        try
        {
            await FooterNavigationChecks.PersistLanguageAsync(window, "en");
            await window.SessionHost.SaveViewPreferencesAsync(config => config.TaggingStampBlock = "Open");
            await window.SessionHost.EnqueueTagQueueAsync(new[] { Item(1), Item(2), Item(3) });

            // The page has a footer button behind Media (its digit follows the visible footer buttons: Ctrl+4 in the default footer) and an entry
            // in the footer's More menu. Since F1 the ⋯ menu lists no pages.
            Button footerButton = window.FindControl<Button>("TaggingNavigationButton") ?? throw new InvalidOperationException("The tagging page has no footer button.");
            Require(Avalonia.Automation.AutomationProperties.GetName(footerButton) == "Tagging" && ToolTip.GetTip(footerButton) is string footerTip
                && footerTip.StartsWith("Tagging", StringComparison.Ordinal), "The tagging footer button lost its accessible name or tooltip.");
            MenuItem? moreEntry = SmokeNavigation.MoreEntry(window, MainWindow.WorkspacePage.Tagging);
            Require(moreEntry != null && moreEntry.Tag as string == "nav.tagging" && Equals(moreEntry.Header, "Tagging"),
                "The More entry of the tagging page is missing.");
            Require(window.FindControl<MenuItem>("TaggingMenuItem") == null
                && window.FindControl<MenuItem>("WorkspaceMenuItem")!.Items.OfType<MenuItem>().All(item => item.Tag as string != "nav.tagging"),
                "The ⋯ menu still lists the tagging page.");
            Require(MeowChan.Desktop.Commands.MainPageOrder.Digit("navigation.tagging") == 4,
                "The tagging page is not the fourth footer button of the default footer.");
            Require(footerButton.IsEnabled, "The footer button of the tagging page is disabled.");
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Tagging);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Tagging && window.TaggingPage is { IsBusy: false } page
                && page.Rows.Count == 3, () => "page " + window.SelectedPage + ", rows " + window.TaggingPage?.Rows.Count);
            TaggingPage tagging = window.TaggingPage!;
            await SettleAsync(window);
            CheckProgress(tagging, open: 3, finished: 0);
            await Program.WaitUntilAsync(() => tagging.StartButton.IsEffectivelyEnabled
                && Avalonia.Automation.AutomationProperties.GetName(tagging.StartButton) == Texts.T("command.tagging.start"),
                () => "start enabled=" + tagging.StartButton.IsEffectivelyEnabled + ", name='"
                    + Avalonia.Automation.AutomationProperties.GetName(tagging.StartButton) + "', host=" + window.SessionHost.State);
            Require(tagging.StartButton.IsFocused && tagging.SelectedCount == 0, "First opening did not focus Start with an empty selection.");
            Require(AutomationProperties.GetHelpText(tagging.StartButton)?.Contains(Texts.T("tagging.page.start.space"), StringComparison.Ordinal) == true,
                "The focused Start button lost its Space hint.");
            var originalStart = tagging.StartTagging;
            TagQueueKey? started = null;
            tagging.StartTagging = scope => { started = scope.Start; return Task.CompletedTask; };
            try
            {
                PressSpace(tagging.StartButton, KeyModifiers.Meta);
                Require(started == null, "A system Space chord started tagging.");
                PressSpace(tagging.StartButton);
                await Program.WaitUntilAsync(() => started == tagging.Rows[0].Key && tagging.SelectedCount == 0);
            }
            finally { tagging.StartTagging = originalStart; }
            Program.CaptureWindow(window, "smoke-tagging-page-light-en.png");

            await CheckSelectionLifecycleAsync(window, tagging);

            // Delete from the list removes the selected entry; Alt+Down moves the lead entry one place down.
            SelectOnly(tagging, tagging.Rows[1]);
            await SettleAsync(window);
            Control row = (Control)tagging.List.ContainerFromIndex(1)!;
            row.Focus();
            await ReviewArtifacts.GestureAsync(window, "tagging-delete-row", () => Press(row, Key.Delete),
                () => tagging.StatusText.Text == "Removed from the queue: 1.",
                () => Program.WaitUntilAsync(() => window.SessionHost.GetTagQueue()!.Count == 2 && tagging.Rows.Count == 2 && !tagging.IsBusy));
            await SettleAsync(window);
            Require(tagging.StatusText.Text == "Removed from the queue: 1.", "Status after Delete: " + tagging.StatusText.Text);
            SelectOnly(tagging, tagging.Rows[0]);
            await SettleAsync(window);
            Control first = (Control)tagging.List.ContainerFromIndex(0)!;
            first.Focus();
            Press(first, Key.Down, KeyModifiers.Alt);
            await Program.WaitUntilAsync(() => window.SessionHost.GetTagQueue()!.Items[1].AssetId == "asset-1" && !tagging.IsBusy);
            // The move re-selects the moved entry once its command has finished (SelectOnly); let that land before the next selection.
            await SettleAsync(window);

            // The menu exposes the stored suggestions for a single queue entry alongside the existing tagging commands.
            const string suggestionsId = "tagging.suggestions";
            bool SelectionOffersSuggestions() => tagging.SelectionMenuModel()?.Entries.Any(entry => entry.Id == suggestionsId) == true;
            Require(!SelectionOffersSuggestions() && tagging.ListMenuModel() is { } emptyMenu && emptyMenu.Entries.All(entry => entry.Id != suggestionsId),
                "A queue item without stored proposals offered model suggestions.");
            TagQueueItem suggested = tagging.List.SelectedItems!.OfType<TaggingQueueRow>().Single().Item;
            TagSuggestionStore suggestions = new(window.SessionHost.ProfileLeaseForTests);
            await Task.Run(() => suggestions.CommitRuns([new(suggested.Sha256, suggested.Length,
                new("test-adapter", "test-tagger", "1.2", "test-model", "r1"), TagSuggestionStore.TaggedOutcome,
                [new("smoke-suggestion", "General", 1)])]));
            await Program.WaitUntilAsync(SelectionOffersSuggestions);
            MeowChan.Desktop.Controls.ContextMenuModel model = tagging.ListMenuModel() ?? throw new InvalidOperationException("No menu model for a selected entry.");
            bool expectsMd5Lookup = MainWindow.Md5LookupFor(tagging) != null;
            static (string Id, string Label) CommandLabel(string id) => (id, CommandCatalog.Label(id));
            List<(string Id, string Label)> expectedSingle =
            [
                CommandLabel("tagging.continue-here"),
                CommandLabel("media.tags.edit"),
                CommandLabel("tagging.tag-together"),
                CommandLabel("tags.quick.stamp-apply"),
                (suggestionsId, Texts.T("tagging.page.suggestions.open")),
                CommandLabel("tagging.mark-done"),
                CommandLabel("tagging.mark-open"),
                CommandLabel("tagging.mark-skipped"),
                // Fewer than three group choices stay inline, each naming its group command.
                (TaggingCommands.GroupNew, Texts.T("tagging.page.group.assign") + ": " + Texts.T("tagging.page.group.newMenu")),
                (TaggingCommands.GroupRemove, Texts.T("tagging.page.group.assign") + ": " + Texts.T("tagging.page.group.remove")),
                CommandLabel("gallery.open"),
                CommandLabel("media.similar.find"),
                CommandLabel("gallery.show-in-thread"),
                CommandLabel("tagging.show-in-media"),
                CommandLabel("media.show-in-folder"),
                CommandLabel("media.copy-path"),
                CommandLabel("media.copy-file-name"),
                CommandLabel("tagging.move-up"),
                CommandLabel("tagging.move-down"),
                CommandLabel("tagging.move-first"),
                CommandLabel("tagging.move-last"),
                (MediaSourceMenu.SearchId, Texts.T(MediaSourceMenu.SearchId)),
                (MediaSourceMenu.SearchId + ".saucenao", "SauceNAO"),
                (MediaSourceMenu.SearchId + ".iqdb", "IQDB"),
                (MediaSourceMenu.SearchId + ".lens", "Google Lens")
            ];
            // The digest entries are built at once and stay hidden until the saved original's digest is read.
            string[] md5Sources = MainWindow.Md5LookupFor(tagging)?.Sources("md5:" + new string('0', 32))
                .Select(source => $"{MediaSourceMenu.Md5Id}.{source.Search.ProviderId}.{source.Search.InstanceId}").ToArray() ?? [];
            expectedSingle.Add((MediaSourceMenu.CopyMd5Id, Texts.T(MediaSourceMenu.CopyMd5Id)));
            if (expectsMd5Lookup)
            {
                Require(md5Sources.Length > 0, "The MD5 lookup offers no source.");
                expectedSingle.Add((MediaSourceMenu.Md5Id, Texts.T(MediaSourceMenu.Md5Id)));
                expectedSingle.AddRange(MainWindow.Md5LookupFor(tagging)!.Sources("md5:" + new string('0', 32)).Select(source =>
                    ($"{MediaSourceMenu.Md5Id}.{source.Search.ProviderId}.{source.Search.InstanceId}",
                        Texts.T(MediaSourceMenu.Md5Id + ".source", source.Search.ProviderName))));
            }
            expectedSingle.Add(CommandLabel(MediaSourceMenu.CopyId));
            expectedSingle.Add(CommandLabel("tagging.remove"));
            var actualSingle = model.Entries.Select(item => (item.Id, item.Label)).ToArray();
            Require(actualSingle.SequenceEqual(expectedSingle), "Context menu: " + string.Join(" | ", actualSingle));
            string[] digestIds = [MediaSourceMenu.CopyMd5Id, MediaSourceMenu.Md5Id, .. md5Sources];
            Require(model.Entries.Where(item => digestIds.Contains(item.Id) && item.Kind != ContextMenuEntryKind.GroupHeading)
                .All(item => !(item.Availability?.Invoke() ?? item.Available)), "MD5 lookup should wait for a digest before offering a source.");
            Require(model.OversizedSections.Count == 0 && model.Entries.Where(item => !item.Available && !digestIds.Contains(item.Id)
                    && item.Kind != ContextMenuEntryKind.GroupHeading)
                .All(item => !string.IsNullOrEmpty(item.Reason)),
                "A disabled entry of the tagging menu has no reason, or a section is too long.");
            Require(!model.Entries.Single(item => item.Id == "tagging.tag-together").Available, "Tag together is on for a single entry.");
            await ReviewArtifacts.GestureAsync(window, "tagging-open-list-menu", () => tagging.ShowListMenu(),
                () => tagging.OpenListMenu is { IsOpen: true }, () => SettleAsync(window));
            Require(tagging.OpenListMenu is { IsOpen: true }, "The context menu did not open on the list.");
            // Copy and search commands sit in group submenus.
            MenuItem[] listItems = MeowChan.Desktop.MediaActions.MediaMenuBuilder.MenuItems(tagging.OpenListMenu!).ToArray();
            MenuItem[] digestRows = listItems.Where(item => digestIds.Contains(AutomationProperties.GetAutomationId(item))).ToArray();
            Require(digestRows.Length == model.Entries.Count(item => digestIds.Contains(item.Id))
                && digestRows.All(item => !item.IsVisible),
                "A queue entry without a saved original offered MD5 lookup.");
            MenuItem copyTags = listItems.Single(item => AutomationProperties.GetAutomationId(item) == MediaSourceMenu.CopyId);
            Require(!copyTags.IsEnabled && ToolTip.GetShowOnDisabled(copyTags), "The untagged fixture can copy tags or has no disabled tooltip.");
            await ReviewArtifacts.GestureAsync(window, "tagging-close-list-menu", () => tagging.OpenListMenu!.Close(),
                () => tagging.OpenListMenu is not { IsOpen: true }, () => SettleAsync(window));

            Window? SuggestionsDialog() => window.OwnedWindows.FirstOrDefault(item => item.Title == Texts.T("tagging.page.suggestions.title"));
            var openSuggestions = model.Entries.Single(item => item.Id == suggestionsId).Invoke!;
            SelectOnly(tagging, tagging.Rows.First(other => other.Key != suggested.Key));
            openSuggestions();
            await SettleAsync(window);
            Require(!SelectionOffersSuggestions() && SuggestionsDialog() == null && tagging.ListMenuModel()!.Entries.All(entry => entry.Id != suggestionsId),
                "A stale action opened suggestions for the previous selection.");
            SelectOnly(tagging, tagging.Rows.Single(matching => matching.Key == suggested.Key));
            openSuggestions();
            await Program.WaitUntilAsync(() => SuggestionsDialog() is { IsVisible: true } dialog
                && dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "smoke-suggestion"));
            SuggestionsDialog()!.Close();
            await SettleAsync(window);

            // TG1: the selection bar above the list. Hidden without a selection; one entry offers "Tag…", two "Tag together…"; the state menu
            // lists the three marks; Esc clears. The grid then shows the same entries and keeps the selection (and the saved view follows).
            tagging.List.SelectedItems!.Clear();
            await SettleAsync(window);
            Require(!tagging.SelectionBar.IsVisible, "The selection bar shows without a selection.");
            tagging.List.SelectedItems.Add(tagging.Rows[0]);
            await SettleAsync(window);
            Require(tagging.SelectionBar.IsVisible && tagging.SelectionText.Text == "1 selected" && tagging.SelectionTagButton.Content is IconLabel { Text: "Edit tags…" }
                && tagging.SelectionTagButton.IsEnabled, "Selection bar for one entry: '" + tagging.SelectionText.Text + "' / " + tagging.SelectionTagButton.Content);
            tagging.List.SelectedItems.Add(tagging.Rows[1]);
            await SettleAsync(window);
            Require(tagging.SelectionText.Text == "2 selected" && tagging.SelectionTagButton.Content is IconLabel { Text: "Tag together…" },
                "Selection bar for two entries: '" + tagging.SelectionText.Text + "' / " + tagging.SelectionTagButton.Content);
            var selectionMenu = tagging.SelectionMenuModel() ?? throw new InvalidOperationException("No actions menu for a selection.");
            Require(selectionMenu.Entries.Select(entry => entry.Id).SequenceEqual(new[]
            {
                TaggingCommands.ApplyStamp, TaggingCommands.MarkSkipped, TaggingCommands.MarkOpen,
                // Fewer than three group choices stay inline instead of a group submenu.
                TaggingCommands.ContinueHere, TaggingCommands.GroupNew, TaggingCommands.GroupRemove, TaggingCommands.Remove
            }), "The selection menu has unexpected entries: " + string.Join(", ", selectionMenu.Entries.Select(entry => entry.Id)));
            tagging.ShowSelectionMenu();
            await SettleAsync(window);
            Require(tagging.OpenSelectionMenu is { IsOpen: true }, "The selection menu did not open under More.");
            tagging.OpenSelectionMenu!.Close();
            await SettleAsync(window);
            if (mode != "Advanced")
            {
                await PresentationChecks.SwitchModeAsync(window, mode);
                await SettleAsync(window);
            }
            tagging.SetViewMode(TaggingViewMode.Grid, save: true);
            await SettleAsync(window);
            Require(tagging.ViewMode == TaggingViewMode.Grid && tagging.TileGrid.IsVisible && !tagging.List.IsVisible
                && tagging.ColumnsButton.IsEffectivelyVisible && tagging.GridViewAction.IsChecked == true
                && tagging.TaggingView.Model.Find("tagging.preview-column")?.Enabled == false,
                "The grid view is not shown after the switch.");
            Require(tagging.TileGrid.SelectedItems!.Count == 2 && tagging.SelectionText.Text == "2 selected", "The grid lost the selection: " + tagging.TileGrid.SelectedItems.Count);
            Require(tagging.TileGrid.ContainerFromIndex(0) is ListBoxItem, "The grid built no tile.");
            // MB1b: the badges are the shared view over the picture: not focusable, not hit-testable, and their sentence is in the tile's name.
            TaggingQueueTileView? firstTile = ((Control)tagging.TileGrid.ContainerFromIndex(0)!).GetVisualDescendants().OfType<TaggingQueueTileView>().FirstOrDefault();
            Require(firstTile?.Row != null && !firstTile.Badges.View.Focusable && !firstTile.Badges.View.IsHitTestVisible
                && AutomationProperties.GetName(firstTile).StartsWith(firstTile.Row.AccessibleName, StringComparison.Ordinal)
                && (firstTile.Badges.Description.Length == 0 || AutomationProperties.GetName(firstTile).EndsWith(firstTile.Badges.Description, StringComparison.Ordinal)),
                "The tile's badges or its name: " + (firstTile == null ? "no tile" : AutomationProperties.GetName(firstTile)));
            // MB1b: the badges sit on the corners of the tile's slot (the preview's bounds), the same place on every tile of the grid; the selection check
            // shares the top right corner with them and never covers a badge.
            Rect SlotRect(Control control, Control root) => new(control.TranslatePoint(default, root) ?? default, control.Bounds.Size);
            foreach (TaggingQueueTileView gridTile in tagging.TileGrid.GetVisualDescendants().OfType<TaggingQueueTileView>().Where(tile => tile.Row != null && tile.Badges.View.IsVisible))
            {
                Rect slot = SlotRect(gridTile.Preview, gridTile), view = SlotRect(gridTile.Badges.View, gridTile);
                Require(gridTile.Badges.View.Options == MeowChan.Desktop.Controls.MediaBadgeOptions.TaggingGrid
                    && gridTile.Badges.View.FixedSlot
                    && Math.Abs(view.X - slot.X) < 1.5 && Math.Abs(view.Y - slot.Y) < 1.5 && Math.Abs(view.Width - slot.Width) < 1.5 && Math.Abs(view.Height - slot.Height) < 1.5,
                    "The tile's badge view " + view + " is not on the tile's slot " + slot + ".");
                Rect check = SlotRect(gridTile.SelectedMark, gridTile);
                foreach (MeowChan.Desktop.Controls.PlacedBadge placed in gridTile.Badges.View.Plan.Badges)
                {
                    Require(new Rect(default, slot.Size).Inflate(0.5).Contains(placed.Bounds), "Badge " + placed.Badge.Id + " " + placed.Bounds + " is outside the slot " + slot + ".");
                    if (placed.Badge.Id == MeowChan.Desktop.Controls.MediaBadgeId.PlayMark)
                        Require(MeowChan.Desktop.Controls.MediaBadgeLayout.PictureIn(slot.Size, gridTile.Preview.PictureSize)
                            .Inflate(0.5).Contains(placed.Bounds), "The play mark must stay on the fitted picture.");
                    Require(!gridTile.SelectedMark.IsVisible || placed.Badge.Id == MeowChan.Desktop.Controls.MediaBadgeId.PlayMark
                        || !check.Intersects(placed.Bounds.Translate(new Vector(view.X, view.Y))), "The selection check " + check + " covers badge " + placed.Badge.Id + " " + placed.Bounds + ".");
                }
                if (gridTile.SelectedMark.IsVisible) Require(slot.Inflate(0.5).Contains(check), "The selection check " + check + " is outside the slot " + slot + ".");
            }
            var expectedMultiple = expectedSingle.Where(item => item.Id != suggestionsId && !digestIds.Contains(item.Id));
            Require(tagging.ListMenuModel() is { } gridMenu
                && gridMenu.Entries.Select(item => (item.Id, item.Label)).SequenceEqual(expectedMultiple),
                "The two-item grid menu has an unexpected command roster.");
            await Program.WaitUntilAsync(() => Config.LoadConfig().TaggingPageView == "Grid", () => "saved view " + Config.LoadConfig().TaggingPageView);
            Program.CaptureWindow(window, "smoke-tagging-page-grid.png");
            Console.WriteLine("SMOKE tagging-page: grid captured, clearing the grid selection with Escape.");
            Control? firstGridTile = null;
            await Program.WaitUntilAsync(() => (firstGridTile = tagging.TileGrid.ContainerFromIndex(0) as Control)
                is { IsEffectivelyVisible: true, Bounds.Width: > 0 });
            Press(firstGridTile!, Key.Escape);
            await SettleAsync(window);
            Require(tagging.TileGrid.SelectedItems!.Count == 0 && !tagging.SelectionBar.IsVisible, "Esc did not clear the grid selection.");
            tagging.SetViewMode(TaggingViewMode.List, save: true);
            await SettleAsync(window);
            Require(tagging.List.IsVisible && !tagging.TileGrid.IsVisible && tagging.ColumnsButton.IsVisible, "Back to the list failed.");
            await Program.WaitUntilAsync(() => Config.LoadConfig().TaggingPageView == "List", () => "saved view " + Config.LoadConfig().TaggingPageView);

            Console.WriteLine("SMOKE tagging-page: list restored and persisted, checking result keys.");
            await CheckResultKeysAsync(window, tagging);
            await CheckStampAsync(window, tagging);

            // Mark one finished, filter by state, then the work views.
            SelectOnly(tagging, tagging.Rows[0]);
            await tagging.ExecuteRowCommandAsync("tagging.mark-done");
            CheckProgress(tagging, open: 1, finished: 1);
            tagging.Filter = TaggingQueueFilter.Skipped;
            await SettleAsync(window);
            Require(tagging.Rows.Count == 0, "The Skipped filter still lists entries.");
            tagging.Filter = TaggingQueueFilter.All;
            foreach (string view in new[] { "Barebones", "Simple", "Advanced" })
            {
                await PresentationChecks.SwitchModeAsync(window, view);
                await SettleAsync(window);
                Require(tagging.CurrentWorkView.ToString() == view, "The page did not follow the work view " + view + ".");
                Program.CaptureWindow(window, "smoke-tagging-page-" + view.ToLowerInvariant() + ".png");
            }
            await SetThemeAsync(window, "Dark");
            await FooterNavigationChecks.PersistLanguageAsync(window, "de");
            await ReopenAsync(window, tagging);
            CheckProgress(tagging, open: 1, finished: 1);
            Program.CaptureWindow(window, "smoke-tagging-page-dark-de.png");
            await CheckHeaderWidthAsync(window, tagging);
            await CheckFiltersAsync(window, tagging);
            await CheckResponsiveMatrixAsync(window, tagging);
            await SetThemeAsync(window, "Light");
            await FooterNavigationChecks.PersistLanguageAsync(window, "en");
            await ReopenAsync(window, tagging);
            CheckViewActions(tagging);
            Program.CaptureWindow(window, "smoke-tagging-page-wide-en.png");

            // Start: PT1's walk; the synthetic entries have no saved files, so the gallery does not open.
            await tagging.StartAsync(null);
            await SettleAsync(window);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Tagging, "Starting without saved files left the page: " + window.SelectedPage + ", gallery " + (window.GalleryTagging != null));

            // Clear asks first, then empties the queue.
            tagging.ClearButton.Command!.Execute(null);
            await SettleAsync(window);
            Require(tagging.ClearQuestionOpen, "Clear did not ask first.");
            tagging.ClearYesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => window.SessionHost.GetTagQueue()!.Count == 0 && tagging.Rows.Count == 0);
            Require(!tagging.StartButton.IsEnabled, "Start stays enabled on an empty queue.");
            CheckProgress(tagging, open: 0, finished: 0, visible: false);
            Program.CaptureWindow(window, "smoke-tagging-page-empty.png");
            await CheckQueueWalkProgressAsync(window, tagging);
            await CheckGalleryCommandAsync(window, tagging);
            await CheckPanelAsync(window, tagging);
            Console.WriteLine("SMOKE tagging-page: footer button and More entry, progress, Delete/Alt+Down, context menu, selection bar, grid view and switch, stamp, filter, work views, clear; Light/Dark EN/DE/RU/JA captures.");
        }
        finally
        {
            await PresentationChecks.SwitchModeAsync(window, mode);
            await FooterNavigationChecks.PersistLanguageAsync(window, language);
        }
    }

    private static async Task CheckResultKeysAsync(MainWindow window, TaggingPage tagging)
    {
        var original = ShortcutService.CurrentSection;
        TagQueueKey[] keys = tagging.Rows.Select(row => row.Key).ToArray();
        try
        {
            foreach (TaggingViewMode view in Enum.GetValues<TaggingViewMode>())
            {
                tagging.SetViewMode(view, save: false);
                tagging.ClearSelection();
                await SettleAsync(window);
                Control first = tagging.ShownList.ContainerFromIndex(0)!;
                first.Focus();
                Press(first, Key.Space);
                PressSpace(first);
                Require(tagging.SelectedCount == 1 && first.IsFocused, "Repeating Space changed the selection more than once.");
                await SettleAsync(window);
                Control second = tagging.ShownList.ContainerFromIndex(1)!;
                Require(second.Focus() && second.IsFocused, "The second result did not take focus in " + view);
                PressSpace(second, KeyModifiers.Meta);
                Require(tagging.SelectedCount == 1 && tagging.ShownList.Selection.IsSelected(0) && second.IsFocused,
                    "A system Space chord changed which row was selected or moved its focus.");
                PressSpace(second);
                Require(tagging.SelectedCount == 2 && second.IsFocused,
                    $"Space did not extend the selection in {view}: count {tagging.SelectedCount}, focused {second.IsFocused}.");
                PressSpace(second);
                Require(tagging.SelectedCount == 1 && second.IsFocused, "Space did not preserve the other row and focus.");
                Press(second, Key.D);
                await Program.WaitUntilAsync(() => !tagging.IsBusy && tagging.Queue.Items[0].State == TagQueueState.Done);
                await SettleAsync(window);
                Control active = tagging.ShownList.ContainerFromIndex(0)!;
                active.Focus();
                Press(active, Key.S);
                await Program.WaitUntilAsync(() => !tagging.IsBusy && tagging.Queue.Items[0].State == TagQueueState.Skipped);
                Require(tagging.SelectionTagButton.Focus(), "The selection bar has no keyboard target.");
                Press(tagging.SelectionTagButton, Key.Escape);
                Require(tagging.SelectedCount == 0 && tagging.ShownList.IsKeyboardFocusWithin, "Esc in the selection bar did not return to results.");
                await window.SessionHost.SetTagQueueStatesAsync(keys.Select(key => KeyValuePair.Create(key, TagQueueState.Open)).ToArray());
                tagging.Refresh();
            }

            tagging.SetViewMode(TaggingViewMode.List, save: false);
            tagging.ShownList.SelectedIndex = 0;
            await SettleAsync(window);
            Control row = tagging.ShownList.ContainerFromIndex(0)!;
            row.Focus();
            ShortcutService.Publish(original.Set(TaggingCommands.MarkDone, [ShortcutGesture.Parse("Space")]));
            Require(ToolTip.GetTip(tagging.SelectionDoneButton) is string tip && tip.Contains("Space", StringComparison.Ordinal),
                "A live rebinding did not refresh the decision hint.");
            PressSpace(row);
            await Program.WaitUntilAsync(() => !tagging.IsBusy && tagging.Queue.Items[0].State == TagQueueState.Done);
            Require(tagging.SelectedCount == 1, "Row Space overrode a rebound selection command.");
            tagging.Filter = TaggingQueueFilter.Open;
            await SettleAsync(window);
            Require(tagging.SelectedCount == 0 && tagging.ShownList.IsKeyboardFocusWithin, "Filtering away the focused row lost result focus.");
            tagging.Filter = TaggingQueueFilter.All;
            Require(tagging.SelectedCount == 0, "Resetting the filter restored a discarded selection.");
        }
        finally
        {
            ShortcutService.Publish(original);
            await window.SessionHost.SetTagQueueStatesAsync(keys.Select(key => KeyValuePair.Create(key, TagQueueState.Open)).ToArray());
            tagging.Refresh();
        }
    }

    private static async Task CheckStampAsync(MainWindow window, TaggingPage tagging)
    {
        Button trigger = tagging.StampButton;
        TextBox input = tagging.StampInput;
        Require(!tagging.StampOpen, "An old Open profile value opened the editor.");
        Require(!trigger.Focusable, "The stamp opener is a tab stop.");
        tagging.FocusContent();
        Control row = (Control)window.FocusManager!.GetFocusedElement()!;
        foreach (KeyModifiers modifiers in new[] { KeyModifiers.Meta, KeyModifiers.Control, KeyModifiers.Control | KeyModifiers.Alt })
            PressSpace(row, modifiers);
        Require(!tagging.StampOpen, "A system Space chord opened the stamp.");
        PressStampShortcut(tagging, window);
        await Program.WaitUntilAsync(() => tagging.StampOpen && input.IsFocused);

        if (!await ClipboardChecks.PasteFixtureTextAsync(input, "surface\nreview\nkeep"))
            input.Text = "surface, review, keep";
        await Program.WaitUntilAsync(() => input.Text == "surface, review, keep", () => "paste: '" + input.Text + "'");
        Press(input, Key.Enter);
        string[] expected = ["surface", "review", "keep"];
        await Program.WaitUntilAsync(() => window.QuickTagStampSet.ToNames().SequenceEqual(expected)
            && window.SessionHost.Config.TagStamp.SequenceEqual(expected) && tagging.StampChips.Children.Count == 3);
        Require(tagging.StampOpen && input.IsFocused && string.IsNullOrEmpty(input.Text), "The stamp did not stay ready for another input.");
        input.Text = "surface";
        Press(input, Key.Enter);
        TextBlock feedback = ((StackPanel)((Flyout)trigger.Flyout!).Content!).Children.OfType<TextBlock>()
            .Single(text => text.Name == "TaggingStampFeedback");
        await Program.WaitUntilAsync(() => feedback.Text == Texts.T("tagging.page.stamp.already", "surface"));
        Require(window.SessionHost.GetTagQueue()!.Stamp.Count == 0, "The shared stamp went into tag-queue.json.");
        Press(input, Key.Escape);
        await Program.WaitUntilAsync(() => !tagging.StampOpen && QueueRowHasFocus(window, tagging));
        Require(Config.LoadConfig().TaggingStampBlock == "Open", "Toggling the flyout wrote a legacy view preference.");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1")
        {
            using var native = new MediaNativeInput(window);
            await native.ClickAsync(trigger);
            await Program.WaitUntilAsync(() => tagging.StampOpen && input.IsFocused);
            await native.KeyAsync(MediaNativeInput.Space);
            await Program.WaitUntilAsync(() => input.Text == " ", () => "Stamp input after Space: '" + input.Text + "'");
            await native.ClickAsync(tagging.FilterBox, requireHitTest: false);
            await Program.WaitUntilAsync(() => !tagging.StampOpen && string.IsNullOrEmpty(input.Text)
                && (tagging.FilterBox.IsDropDownOpen || tagging.FilterBox.IsKeyboardFocusWithin));
            tagging.FilterBox.IsDropDownOpen = false;
        }

        string first = (await window.SessionHost.CreateTagQueueGroupAsync("Stamp A")).Groups[^1].Id;
        string second = (await window.SessionHost.CreateTagQueueGroupAsync("Stamp B")).Groups[^1].Id;
        await window.SessionHost.SetTagQueueGroupStampAsync(first, ["aaa"]);
        await window.SessionHost.SetTagQueueGroupStampAsync(second, ["bbb", "ccc"]);
        tagging.Refresh();
        tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == first);
        PressStampShortcut(tagging, window);
        await Program.WaitUntilAsync(() => tagging.StampOpen && input.IsFocused && tagging.StampChips.Children.Count == 1);
        input.Text = "uncommitted";
        tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == second);
        Require(!tagging.StampOpen && string.IsNullOrEmpty(input.Text) && tagging.StampChips.Children.Count == 2
            && AutomationProperties.GetName(trigger)?.Contains("Stamp B", StringComparison.Ordinal) == true,
            "Group A → B retained the old editor, draft or scope.");
        PressStampShortcut(tagging, window);
        await Program.WaitUntilAsync(() => tagging.StampOpen && input.IsFocused);
        input.Text = "BBB";
        Press(input, Key.Enter);
        await Program.WaitUntilAsync(() => feedback.Text == Texts.T("tagging.page.stamp.already", "BBB"), () => $"stamp feedback = {feedback.Text}, input = {input.Text}");
        Button remove = ((StackPanel)tagging.StampChips.Children[0]).Children.OfType<Button>().Single();
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => tagging.StampOpen && input.IsFocused && tagging.StampChips.Children.Count == 1);
        Require(tagging.Queue.Group(second)!.Stamp.SequenceEqual(new[] { "ccc" }), "Removing a group chip changed the wrong stamp tags.");
        tagging.GroupBox.SelectedIndex = 0;
        Require(tagging.StampChips.Children.Count == 3, "All groups did not restore the window stamp.");
        await window.SessionHost.DeleteTagQueueGroupAsync(first);
        await window.SessionHost.DeleteTagQueueGroupAsync(second);
        tagging.Refresh();
    }

    private static void CheckProgress(TaggingPage tagging, int open, int finished, int skipped = 0, bool visible = true)
    {
        int total = open + finished + skipped;
        int decided = finished + skipped;
        Require(tagging.ProgressText.IsEffectivelyVisible == visible,
            $"Progress visibility should be {visible} for {total} entries.");
        Require(tagging.ProgressText.Text == Texts.T("tagging.page.progress.compact", decided, total),
            "Progress: " + tagging.ProgressText.Text);
        Require(Equals(ToolTip.GetTip(tagging.ProgressText), Texts.T("tagging.page.progress", open, finished, skipped)), "Missing progress breakdown.");
        double expected = total == 0 ? 0 : (double)decided / total * 100;
        Require(Math.Abs(ProgressTrack(tagging).Value - expected) < 0.001, "The track did not match the decisions.");
    }

    private static async Task CheckHeaderWidthAsync(MainWindow window, TaggingPage tagging)
    {
        double originalWidth = window.Width;
        double originalMaxWidth = tagging.MaxWidth;
        TaggingViewMode mode = tagging.ViewMode;
        QuickTagStamp? originalStamp = tagging.Stamp;
        bool originalPanelEnabled = window.SessionHost.Config.TaggingPagePanel;
        ReaderMediaPreferences originalInfo = ReaderMediaPreferences.From(window.SessionHost.Config);
        Func<MediaPageLayout>? originalPanelLayout = tagging.ReadPanelLayout;
        ProgressBar bar = ProgressTrack(tagging);
        Exception? checkFailure = null;
        try
        {
            tagging.Stamp = null;
            // Measure the full header separately from the docked layouts below.
            // A wide window otherwise reopens the sidebar on its own.
            tagging.ConfigurePanelInfo(originalInfo with { WideSidebarAutoOpen = false });
            tagging.RestorePanelEnabled(false);
            await ResizeAsync(window, 1280);
            Program.CaptureWindow(window, "smoke-tagging-page-1280-de.png");
            CheckHeaderGeometry(tagging, 1, "1280 DIP");
            CheckViewActions(tagging);
            double trackAt1280 = CheckArrangedTrack(1280);

            await ResizeAsync(window, 1920);
            Require(!tagging.IsPanelShown, "The full-width track was measured with the sidebar open.");
            Program.CaptureWindow(window, "smoke-tagging-page-1920-de.png");
            CheckHeaderGeometry(tagging, 1, "1920 DIP");
            CheckViewActions(tagging);
            double trackAt1920 = CheckArrangedTrack(1920);
            Require(trackAt1920 > trackAt1280 + 1,
                $"The progress track did not grow at 1920 (rendered {trackAt1920} DIP, 1280 rendered {trackAt1280} DIP).");
            Require(InlineQueueActions(tagging).Count() == 3 && !tagging.SelectionMoreButton.IsEffectivelyVisible,
                "The wide header still puts queue actions in More.");
            Require(InlineQueueActions(tagging).All(button => button.Content is IconLabel { ShowLabel: true }),
                "The wide header lost a queue action label.");
            // The default German group and state choices reserve their localized
            // widths. Exercise the full track at the same width with the Add icon,
            // retaining all three queue labels, and with the default English row.
            ToolbarLayoutSet originalToolbar = ToolbarCustomization.Current;
            string originalLanguage = Texts.Language;
            try
            {
                ToolbarCustomization.Load(originalToolbar.With("TaggingAddAndHelp", new ToolbarLayout(ToolbarLabels.Icons, [], [])).Format());
                await SettleAsync(window);
                CheckFullTrack(addLabel: false);
                ToolbarCustomization.Load(originalToolbar.Format());
                Texts.SetLanguage("en");
                await SettleAsync(window);
                CheckFullTrack(addLabel: true);
            }
            finally
            {
                Texts.SetLanguage(originalLanguage);
                ToolbarCustomization.Load(originalToolbar.Format());
                await SettleAsync(window);
            }

            void CheckFullTrack(bool addLabel)
            {
                CheckHeaderGeometry(tagging, 1, Texts.Language + " 1920 DIP");
                CheckViewActions(tagging);
                Require(tagging.AddButton is { IsEffectivelyVisible: true, Content: IconLabel add } && add.ShowLabel == addLabel,
                    $"{Texts.Language}: unexpected Add button presentation at 1920 DIP.");
                double full = CheckArrangedTrack(1920);
                Require(Math.Abs(full - 360) <= 1 && full > trackAt1280 + 1,
                    $"The progress track did not grow to 360 DIP at 1920 ({Texts.Language}: {full} DIP).");
                Require(InlineQueueActions(tagging).Count() == 3 && !tagging.SelectionMoreButton.IsEffectivelyVisible
                    && InlineQueueActions(tagging).All(button => button.Content is IconLabel { ShowLabel: true }),
                    "The full progress track displaced a queue action or its label.");
            }

            int dockWidth = 360;
            tagging.ReadPanelLayout = () => MediaPageLayout.Standard with { PanelWidth = dockWidth, PanelSide = MediaPanelSide.Right };
            tagging.RestorePanelEnabled(true);
            foreach ((int width, int panelWidth, int lines) in new[] { (1920, 360, 1), (1920, 640, 1), (1600, 360, 1), (1280, 360, 2), (1280, 640, 2) })
            {
                dockWidth = panelWidth;
                tagging.ApplyPanelLayout();
                await ResizeAsync(window, width);
                CheckHeaderGeometry(tagging, lines, $"{width} DIP, panel {panelWidth} DIP");
                Require(tagging.IsPanelShown && !tagging.IsPanelAtBottom, $"Expected a side dock at {width} DIP, panel {panelWidth} DIP.");
                var panel = tagging.PanelForTests!;
                Point origin = panel.TranslatePoint(default, tagging)!.Value;
                double headerTop = tagging.Header.TranslatePoint(default, tagging)!.Value.Y;
                Require(Math.Abs(origin.Y - WorkspacePageGrid.TopInset) <= .5 && Math.Abs(origin.Y - headerTop) <= .5
                    && Math.Abs(tagging.Bounds.Height - origin.Y - panel.Bounds.Height - WorkspacePageGrid.TopInset) <= .5,
                    $"The side dock at {origin} ({panel.Bounds.Size}) must share the page inset and the toolbar top {headerTop}.");
                Require(Math.Abs(panel.HeaderRow.TranslatePoint(default, panel)!.Value.Y) <= .5
                    && Math.Abs(panel.HeaderRow.Bounds.Height - DockStageMetrics.HeaderHeight) <= .5,
                    "The stage header must start at the top of the sidebar and keep its full height.");
                Point alignment = panel.HeaderRow.TranslatePoint(new Point(0, WorkspaceMetrics.InputHeight / 2), tagging.PanelToggle)!.Value;
                Require(Math.Abs(alignment.Y - tagging.PanelToggle.Bounds.Height / 2) <= .5, "The sidebar and toolbar controls do not align.");
            }
            await ResizeAsync(window, 950);
            CheckHeaderGeometry(tagging, 2, "950 DIP, panel docked at bottom");
            Require(tagging.IsPanelShown && tagging.IsPanelAtBottom && bar.Bounds.Width >= 119,
                "950 DIP did not dock the panel at the bottom or lost space for the progress track.");
            tagging.RestorePanelEnabled(false);
            tagging.Stamp = originalStamp;
            await ResizeAsync(window, 1280);
            CheckHeaderGeometry(tagging, 1, "before resize");
            double tableTop = tagging.ColumnHeader.TranslatePoint(default, tagging)!.Value.Y;
            PressStampShortcut(tagging, window);
            await Program.WaitUntilAsync(() => tagging.StampOpen && tagging.StampInput.IsFocused);
            tagging.StampInput.Text = "resize draft";
            await ResizeAsync(window, 800);
            CheckHeaderGeometry(tagging, 2, "800 DIP, stamp open");
            double tableShift = tagging.ColumnHeader.TranslatePoint(default, tagging)!.Value.Y - tableTop;
            Require(Math.Abs(tableShift - WorkspaceMetrics.InputHeight - TaggingHeader.LineSpacing) <= 1,
                "The table did not move by one control row plus its gap.");
            await ResizeAsync(window, 1280);
            CheckHeaderGeometry(tagging, 1, "back at 1280 DIP");
            Require(tagging.StampOpen && tagging.StampInput.IsFocused && tagging.StampInput.Text == "resize draft",
                "Resizing closed the stamp or lost its input focus or draft.");
            Press(tagging.StampInput, Key.Escape);
            await Program.WaitUntilAsync(() => !tagging.StampOpen && QueueRowHasFocus(window, tagging));

            await ResizeAsync(window, 760);
            Program.CaptureWindow(window, "smoke-tagging-page-narrow-de.png");
            tagging.MaxWidth = 440;
            await SettleAsync(window);
            CheckViewActions(tagging);
            CheckHeaderGeometry(tagging, null, "440 DIP page");
            Require(tagging.ViewMode == mode && Config.LoadConfig().TaggingPageView == mode.ToString(), "Resizing changed the saved view.");
            Require(tagging.StampButton.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible
                && text.Text == tagging.StampChips.Children.Count.ToString("N0", Texts.Culture)), "The narrow stamp did not switch to a count.");
            tagging.Filter = TaggingQueueFilter.Skipped;
            await SettleAsync(window);
            Require(tagging.Rows.Count == 0 && Equals(ToolTip.GetTip(tagging.FilterBox), TaggingQueueView.FilterText(tagging.Filter)),
                "Compact Show lost its full filter value.");
            CheckProgress(tagging, open: 1, finished: 1);
        }
        catch (Exception error)
        {
            checkFailure = error;
            throw;
        }
        finally
        {
            await SmokeCleanup.RunAsync(checkFailure, async () =>
            {
                tagging.Stamp = originalStamp;
                tagging.ReadPanelLayout = originalPanelLayout;
                tagging.ConfigurePanelInfo(originalInfo);
                tagging.RestorePanelEnabled(originalPanelEnabled);
                tagging.Filter = TaggingQueueFilter.All;
                tagging.MaxWidth = originalMaxWidth;
                await ResizeAsync(window, originalWidth);
            }, error => Console.Error.WriteLine("SMOKE tagging header cleanup failed: " + error));
        }
        CheckViewActions(tagging);

        double CheckArrangedTrack(int width)
        {
            double planned = tagging.Header.Plan?.Track ?? throw new InvalidOperationException("Tagging header has no plan.");
            double arranged = bar.Bounds.Width;
            Console.WriteLine($"SMOKE tagging header at {width} DIP: header {tagging.Header.Bounds.Width} DIP, progress track planned {planned} DIP, arranged {arranged} DIP.");
            Require(Math.Abs(planned - arranged) <= 1,
                $"{Texts.Language} at {width} DIP: progress track planned {planned}, arranged {arranged}, "
                + $"start button {tagging.StartButton.Bounds.Width}, counter {tagging.ProgressText.Bounds.Width} DIP.");
            return arranged;
        }
    }

    private static async Task ResizeAsync(MainWindow window, double width)
    {
        window.Width = width;
        // ClientSize changes before the compositor has presented the new column widths.
        // Let the resize and its shared title-bar columns complete a frame before the
        // next screenshot or resize. Do not force two synchronous layout passes here.
        TextBlock read = window.FindControl<TextBlock>("TransferDiskReadLabel")!;
        TextBlock write = window.FindControl<TextBlock>("TransferDiskLabel")!;
        bool requested = false, presented = false;
        await Program.WaitUntilAsync(() =>
        {
            if (Math.Abs(window.ClientSize.Width - width) >= 0.5) return false;
            if (!requested)
            {
                requested = true;
                window.RequestAnimationFrame(_ => window.RequestAnimationFrame(_ => presented = true));
            }
            return presented && window.IsMeasureValid && window.IsArrangeValid
                && (!read.IsEffectivelyVisible || read.IsMeasureValid && read.IsArrangeValid && write.IsMeasureValid && write.IsArrangeValid);
        }, () => $"Waiting for the {width} DIP frame, actual size {window.ClientSize}.");
        if (read.IsEffectivelyVisible)
        {
            Require(read.Bounds.Width > 0 && read.Bounds.Height > 0 && Math.Abs(read.Bounds.Width - write.Bounds.Width) < 1,
                $"The disk rates did not share a measured width at {width} DIP: {read.Bounds} and {write.Bounds}.");
        }
    }

    private static ProgressBar ProgressTrack(TaggingPage tagging) =>
        tagging.Header.GetVisualDescendants().OfType<ProgressBar>().Single(control => control.Name == "TaggingProgressBar");

    private static IEnumerable<Button> InlineQueueActions(TaggingPage tagging) =>
        tagging.Actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible);

    private static void CheckHeaderGeometry(TaggingPage tagging, int? expectedLines, string stage)
    {
        TaggingHeader header = tagging.Header;
        Control[] groups = header.Children.Where(child => child.IsEffectivelyVisible).ToArray();
        Control[] stops = [tagging.StartButton, tagging.ProgressText, tagging.AddButton, tagging.HelpButton, tagging.StampButton,
            tagging.GroupBox, tagging.FilterBox, .. InlineQueueActions(tagging), tagging.ViewSwitch, tagging.ColumnsButton,
            tagging.PanelToggle, tagging.SelectionTagButton, tagging.SelectionDoneButton, tagging.SelectionStampButton,
            tagging.SelectionText, tagging.SelectionClearButton, tagging.SelectionMoreButton];
        Rect[] controls = stops.Where(control => control.IsEffectivelyVisible).Select(BoundsInHeader)
            .OrderBy(bounds => bounds.Top).ToArray();
        int lines = 0;
        double overlapEnd = double.NegativeInfinity;
        foreach (Rect bounds in controls)
        {
            if (bounds.Top >= overlapEnd - 1) { lines++; overlapEnd = bounds.Bottom; }
            else overlapEnd = Math.Min(overlapEnd, bounds.Bottom);
        }
        Require(expectedLines == null || lines == expectedLines,
            $"{stage}: expected {expectedLines} lines, got {lines} at {header.Bounds.Width} DIP. "
            + string.Join(", ", groups.Select(group => $"{group.Name}={group.Bounds}")));
        Rect BoundsInHeader(Control control) => new(control.TranslatePoint(default, header)!.Value, control.Bounds.Size);
        Rect area = new Rect(header.Bounds.Size).Inflate(1);
        for (int i = 0; i < groups.Length; i++)
        {
            Require(area.Contains(groups[i].Bounds), $"{stage}: {groups[i].Name} {groups[i].Bounds} falls outside {header.Bounds}.");
            for (int j = i + 1; j < groups.Length; j++)
                Require(!groups[i].Bounds.Intersects(groups[j].Bounds), $"{stage}: {groups[i].Name} overlaps {groups[j].Name}.");
        }

        ProgressBar track = ProgressTrack(tagging);
        Point count = tagging.ProgressText.TranslatePoint(default, track) ?? throw new InvalidOperationException("Progress number and track are detached.");
        Require(track.IsEffectivelyVisible && track.Bounds.Width >= 63 && Math.Abs(count.X - track.Bounds.Width - 4) <= 1,
            $"{stage}: the number does not follow a visible progress track.");
        Require(track.Bounds.Width <= TaggingHeaderSettings.ProgressTrackMax + 1, $"{stage}: track exceeds 360 DIP.");
        Require(area.Contains(BoundsInHeader(tagging.ProgressText)), $"{stage}: the progress count is outside the header.");
        Require(Math.Abs(BoundsInHeader(tagging.PanelToggle).Center.Y - BoundsInHeader(tagging.StartButton).Center.Y) <= 1
            || header.Plan?.Kind == TaggingHeaderKind.Wrapped, $"{stage}: the panel toggle left the first row.");
        Button more = tagging.SelectionMoreButton;
        Require(InlineQueueActions(tagging).Count() + tagging.QueueOverflowCount == 3, $"{stage}: a queue action was lost.");
        foreach (Rect bounds in controls) Require(area.Contains(bounds), $"{stage}: a control is outside the header at {bounds}.");
        Require(!string.IsNullOrEmpty(AutomationProperties.GetName(more))
            && ToolTip.GetTip(more) is string { Length: > 0 }, $"{stage}: More lost its accessible name or tooltip.");
        Point panelToggle = tagging.PanelToggle.TranslatePoint(default, header)!.Value;
        Require(tagging.PanelToggle.TabIndex > tagging.ColumnsButton.TabIndex,
            $"{stage}: the Inspector toggle is not after Columns in the tab order.");
        Require(Math.Abs(panelToggle.X + tagging.PanelToggle.Bounds.Width - header.Bounds.Width) <= 1,
            $"{stage}: the Inspector toggle at {panelToggle} ({tagging.PanelToggle.Bounds.Width} DIP wide) leaves a gap at the right edge of the {header.Bounds.Width}-DIP header.");
        foreach (ComboBox box in new[] { tagging.GroupBox, tagging.FilterBox })
        {
            IconGlyph chevron = box.GetVisualDescendants().OfType<IconGlyph>().Single(icon => icon.Name == "DropDownGlyph");
            Point origin = chevron.TranslatePoint(default, box) ?? throw new InvalidOperationException("Dropdown chevron is detached.");
            Require(chevron.IsEffectivelyVisible && new Rect(box.Bounds.Size).Inflate(1).Contains(new Rect(origin, chevron.Bounds.Size)),
                $"{stage}: {box.Name} clipped its dropdown chevron.");
        }
    }

    private static async Task CheckFiltersAsync(MainWindow window, TaggingPage tagging)
    {
        Require(AutomationProperties.GetName(tagging.GroupBox) == Texts.T("tagging.page.group")
            && AutomationProperties.GetName(tagging.FilterBox) == Texts.T("tagging.page.filter"), "Missing accessible filter names.");
        Require(((TaggingGroupChoice)tagging.GroupBox.SelectedItem!).Label == Texts.T("tagging.page.group.all"), "Missing All groups default.");
        Require(tagging.Actions.Children.Contains(tagging.GroupManageButton), "Group management is missing from the queue toolbar.");
        if (tagging.IsQueueOverflowed(tagging.GroupManageButton))
        {
            tagging.ShowSelectionMenu();
            ContextMenu menu = tagging.OpenSelectionMenu ?? throw new InvalidOperationException("The page has no More menu.");
            MenuItem groups = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "tagging.toolbar.groups"));
            Require(groups.IsAttachedToVisualTree() && groups.IsEffectivelyVisible, "Group management is missing from page More.");
            groups.Focus();
            Press(groups, Key.Right);
            await Program.WaitUntilAsync(() => groups.IsSubMenuOpen);
            menu.Close();
        }
        else
        {
            Require(tagging.GroupManageButton.IsAttachedToVisualTree() && tagging.GroupManageButton.IsEffectivelyVisible,
                "Group management is unreachable.");
            Press(tagging.GroupManageButton, Key.Enter);
            await Program.WaitUntilAsync(() => tagging.GroupManageButton.ContextMenu is { IsOpen: true });
            tagging.GroupManageButton.ContextMenu!.Close();
        }
        CheckGroupMenu(namedGroup: false);

        string longName = new('W', 48);
        TagQueueKey first = tagging.Rows[0].Key;
        string group = (await window.SessionHost.CreateTagQueueGroupAsync(longName, [first])).Groups[^1].Id;
        try
        {
            tagging.Refresh();
            tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == group);
            await SettleAsync(window);
            CheckFilterWidth(tagging.GroupBox, 120, 160, "long group name");
            Require(Equals(ToolTip.GetTip(tagging.GroupBox), longName)
                && tagging.GroupBox.GetVisualDescendants().OfType<TrimTipTextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == longName && label.IsTrimmed),
                "The long group name must be trimmed and the tooltip must keep the full name.");
            Require(tagging.Rows.Count == 1, "The named group did not narrow the results.");
            CheckProgress(tagging, open: 0, finished: 1);
            CheckGroupMenu(namedGroup: true);
            tagging.Filter = TaggingQueueFilter.Untagged;
            await SettleAsync(window);
            Require(tagging.Rows.Count == 0 && tagging.FilterBox.IsEffectivelyVisible && tagging.EmptyShowAllButton.IsEffectivelyVisible,
                "Without tags lost the zero-result controls.");
            CheckProgress(tagging, open: 0, finished: 1);
        }
        finally
        {
            tagging.Filter = TaggingQueueFilter.All;
            tagging.GroupBox.SelectedIndex = 0;
            await window.SessionHost.DeleteTagQueueGroupAsync(group);
            tagging.Refresh();
        }

        void CheckGroupMenu(bool namedGroup)
        {
            (string Id, bool Available)[] expected = [
                ("tagging.group.new", true), ("tagging.group.rename", namedGroup),
                ("tagging.group.delete", namedGroup), ("tagging.group.checklist", true)
            ];
            var actual = tagging.GroupManageMenuModel()?.Entries.Select(entry => (entry.Id, entry.Available)).ToArray();
            Require(actual?.SequenceEqual(expected) == true,
                $"Manage groups has wrong commands or availability (named group: {namedGroup}): {string.Join(", ", actual ?? [])}.");
        }
    }

    private static void CheckFilterWidth(ComboBox field, double minimum, double maximumWithoutIcon, string stage)
    {
        // The folder and filter symbols have a dedicated slot. Keep the original
        // width budget for the rest of the closed field, including its chevron.
        IconLabel face = field.GetVisualDescendants().OfType<IconLabel>()
            .Single(item => item.IsEffectivelyVisible && item.Label is TrimTipTextBlock);
        double slot = face.IconSlot.Bounds.Width;
        double gap = face.Label.Bounds.Left - face.IconSlot.Bounds.Right;
        Require(face.IconSlot.IsEffectivelyVisible && face.Label.IsEffectivelyVisible && slot > 0
            && Math.Abs(slot - face.SlotWidth) <= .5 && Math.Abs(gap - WorkspaceMetrics.IconTextGap) <= .5
            && field.MaxWidth == maximumWithoutIcon + WorkspaceMetrics.IconNormal + WorkspaceMetrics.IconTextGap
            && field.Bounds.Width >= minimum - 1 && field.Bounds.Width - slot - gap <= maximumWithoutIcon,
            $"{stage}: field {field.Bounds.Width} DIP, icon {slot}, gap {gap}, maximum without icon {maximumWithoutIcon}.");
    }

    private static async Task CheckResponsiveMatrixAsync(MainWindow window, TaggingPage tagging)
    {
        double originalWidth = window.Width;
        string originalView = tagging.CurrentWorkView.ToString();
        string originalTheme = Config.LoadConfig().Theme;
        string originalLanguage = Texts.Language;
        await window.SessionHost.EnqueueTagQueueAsync(Enumerable.Range(4, 201 - tagging.Queue.Count).Select(Item).ToArray());
        await window.SessionHost.SetTagQueueStatesAsync(tagging.Queue.Items.Select(item => KeyValuePair.Create(item.Key, TagQueueState.Open)).ToArray());
        TagQueueSnapshot queue = await window.SessionHost.SetTagQueueCursorAsync(25);
        string groupName = "Reise nach Kyoto · Путешествие в Киото · 京都への長い旅の記録";
        string group = (await window.SessionHost.CreateTagQueueGroupAsync(groupName, queue.Items.Select(item => item.Key).ToArray())).Groups[^1].Id;
        await window.SessionHost.SetTagQueueGroupStampAsync(group, ["Waldlichtung", "Morgennebel", "Wanderweg"]);
        tagging.Refresh();
        tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == group);
        tagging.List.SelectedItems!.Clear();
        foreach (TaggingQueueRow row in tagging.Rows.Take(2)) tagging.List.SelectedItems.Add(row);
        TagQueueKey[] selected = tagging.Rows.Take(2).Select(row => row.Key).ToArray();
        try
        {
            foreach (string language in new[] { "en", "de", "ru", "ja" })
            {
                await FooterNavigationChecks.PersistLanguageAsync(window, language);
                await ReopenAsync(window, tagging);
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    await SetThemeAsync(window, theme);
                    foreach (WorkView view in WorkViewSetting.All)
                    {
                        await PresentationChecks.SwitchModeAsync(window, view.ToString());
                        foreach (int width in new[] { 800, 950, 1280, 1600, 1920, 950 })
                        {
                            string stage = $"{view}/{language}/{theme}/{width}";
                            TagQueueKey focusKey = selected[1]; // A fallback to the first selected row must be observable.
                            TaggingQueueRow target = tagging.Rows.Single(row => row.Key == focusKey);
                            tagging.ShownList.ScrollIntoView(target);
                            await Program.WaitUntilAsync(() => tagging.ShownList.ContainerFromItem(target) is ListBoxItem { IsEffectivelyVisible: true },
                                () => $"{stage}: waiting for queue row {focusKey} before resizing.");
                            tagging.FocusContent(focusKey);
                            Require(FocusedQueueKey(window, tagging) == focusKey,
                                $"{stage}: could not establish focus on queue row {focusKey} before resizing (focus: {window.FocusManager?.GetFocusedElement()}).");
                            CheckSelection(tagging, selected, stage + " before resize");
                            await ResizeAsync(window, width);
                            CheckHeaderGeometry(tagging, 2, stage);
                            CheckProgress(tagging, open: 201, finished: 0);
                            Require(AutomationProperties.GetName(tagging.StartButton) == Texts.T("tagging.page.continue", 26),
                                stage + ": Start did not preserve queue position 26.");
                            CheckFilterWidth(tagging.GroupBox, 120, 160, stage + " group");
                            CheckFilterWidth(tagging.FilterBox, 112, 144, stage + " filter");
                            Require(Equals(ToolTip.GetTip(tagging.GroupBox), groupName)
                                && AutomationProperties.GetHelpText(tagging.GroupBox) == groupName,
                                stage + ": filters lost their bounded geometry or full value.");
                            Require(tagging.GroupBox.GetVisualDescendants().OfType<TrimTipTextBlock>()
                                .Any(label => label.IsEffectivelyVisible && label.Text == groupName && label.IsTrimmed),
                                stage + ": the selected group label did not show an ellipsis.");
                            CheckSelection(tagging, selected, stage);
                            CheckSelectionAction(tagging.SelectionTagButton, tagging.SelectionDoneButton);
                            CheckSelectionAction(tagging.SelectionDoneButton, tagging.SelectionClearButton);
                            Require(FocusedQueueKey(window, tagging) == focusKey,
                                $"{stage}: resizing lost queue row {focusKey} (focus: {window.FocusManager?.GetFocusedElement()}).");
                            TaggingQueueRowView focusedView = tagging.ShownList.GetVisualDescendants().OfType<TaggingQueueRowView>()
                                .Single(row => row.IsEffectivelyVisible && row.Row?.Key == focusKey);
                            Require(focusedView.ColumnDefinitions[3].MinWidth == tagging.ColumnHeader.ColumnDefinitions[3].MinWidth,
                                stage + ": the focused row did not adopt the header's file-column width.");
                            CheckSelectionAction(tagging.SelectionClearButton, tagging.SelectionMoreButton);
                            CheckViewActions(tagging);
                            Program.CaptureWindow(window, $"smoke-tagging-{view}-{language}-{theme}-{width}.png");
                            Console.WriteLine($"SMOKE tagging geometry: {stage}, track {ProgressTrack(tagging).Bounds.Width} DIP, " +
                                $"focus on queue row {target.Index + 1} before and after resize, {tagging.SelectedCount} selected.");
                        }
                    }
                }
                double pageMaxWidth = tagging.MaxWidth;
                try
                {
                    tagging.MaxWidth = 440;
                    await SettleAsync(window);
                    Program.CaptureWindow(window, $"smoke-tagging-header-{language}-440.png");
                    CheckHeaderGeometry(tagging, null, language + "/440");
                    CheckProgress(tagging, open: 201, finished: 0);
                    Require(AutomationProperties.GetName(tagging.StartButton) == Texts.T("tagging.page.continue", 26),
                        language + "/440: the resume action lost its full accessible name.");
                }
                finally { tagging.MaxWidth = pageMaxWidth; }
            }
            await FooterNavigationChecks.PersistLanguageAsync(window, "de");
            await ReopenAsync(window, tagging);
            await PresentationChecks.SwitchModeAsync(window, WorkView.Advanced.ToString());
            await ResizeAsync(window, 1100);
            double originalMaxWidth = tagging.MaxWidth;
            TaggingViewMode originalViewMode = tagging.ViewMode;
            try
            {
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    await SetThemeAsync(window, theme);
                    foreach (TaggingViewMode mode in new[] { TaggingViewMode.List, TaggingViewMode.Grid })
                    {
                        tagging.RestoreViewMode(mode);
                        tagging.MaxWidth = originalMaxWidth;
                        await SettleAsync(window);
                        await CheckHeaderTabOrderAsync(window, tagging, $"{theme}/{mode}", 1100);

                        tagging.MaxWidth = 440;
                        await SettleAsync(window);
                        CheckHeaderGeometry(tagging, null, $"{theme}/{mode}/440");
                        await CheckHeaderTabOrderAsync(window, tagging, $"{theme}/{mode}", 440);
                    }
                }
            }
            finally
            {
                tagging.MaxWidth = originalMaxWidth;
                tagging.RestoreViewMode(originalViewMode);
            }
        }
        finally
        {
            tagging.GroupBox.SelectedIndex = 0;
            await window.SessionHost.DeleteTagQueueGroupAsync(group);
            tagging.Refresh();
            await PresentationChecks.SwitchModeAsync(window, originalView);
            window.Width = originalWidth;
            await SetThemeAsync(window, originalTheme);
            await FooterNavigationChecks.PersistLanguageAsync(window, originalLanguage);
            await ReopenAsync(window, tagging);
        }

        void CheckSelectionAction(Control first, Control next)
        {
            Point a = first.TranslatePoint(default, tagging.Header) ?? new Point(-1, -1);
            Point b = next.TranslatePoint(default, tagging.Header) ?? new Point(-1, -1);
            Require(first.IsEffectivelyVisible && next.IsEffectivelyVisible && a.X >= 0 && a.X + first.Bounds.Width <= b.X
                && b.X + next.Bounds.Width <= tagging.Header.Bounds.Width + 1
                && Math.Abs(a.Y + first.Bounds.Height / 2 - b.Y - next.Bounds.Height / 2) <= 1,
                "The selection actions overlapped, wrapped, or ran outside the available width.");
        }
    }

    private static async Task CheckHeaderTabOrderAsync(MainWindow window, TaggingPage tagging, string stage, int width)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1") return;

        using MediaNativeInput native = new(window);
        ProgressBar track = ProgressTrack(tagging);
        Require(track.Background is ISolidColorBrush background && background.Color.A > 0
            && window.Background is ISolidColorBrush surface && background.Color != surface.Color,
            stage + ": the empty progress track does not stand out from the page.");
        Button more = tagging.SelectionMoreButton;
        Require(!tagging.HelpButton.Focusable && !tagging.StampButton.Focusable, "A popup opener is a tab stop.");
        ToggleButton activeView = tagging.ViewMode == TaggingViewMode.Grid ? tagging.GridViewAction : tagging.ListViewAction;
        ToggleButton inactiveView = tagging.ViewMode == TaggingViewMode.Grid ? tagging.ListViewAction : tagging.GridViewAction;
        Require(activeView.IsTabStop && !inactiveView.IsTabStop,
            $"{stage}/{width}: only the active view segment may be a tab stop.");
        Control[] candidates = [tagging.StartButton, tagging.AddButton, tagging.GroupBox, tagging.FilterBox,
            .. InlineQueueActions(tagging), activeView, tagging.ColumnsButton, tagging.PanelToggle,
            tagging.SelectionTagButton, tagging.SelectionDoneButton, tagging.SelectionStampButton,
            tagging.SelectionClearButton, more];
        Control[] stops = ReadingOrder(tagging.Header, candidates
            .Where(control => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable && control.IsTabStop));
        Require(stops.Length > 0, $"{stage}/{width}: header produced no tab stops.");

        // Step out of the header to its real predecessor via native Shift+Tab so Tab enters at the
        // geometrically first stop even when Start wraps to row 2 (FocusManager.TryMoveFocus walks
        // logical parents against visual children and skips into TaggingPage's own template content).
        Require(tagging.StartButton.Focus(NavigationMethod.Tab), $"{stage}/{width}: Start button could not take focus.");
        await SettleAsync(window);
        int backSteps = 0;
        while (tagging.Header.IsKeyboardFocusWithin && backSteps++ < stops.Length + 8)
        {
            await native.ShiftKeyAsync(MediaNativeInput.Tab);
            await SettleAsync(window);
        }
        Control? predecessor = window.FocusManager?.GetFocusedElement() as Control;
        Require(predecessor != null && !tagging.IsVisualAncestorOf(predecessor),
            $"{stage}/{width}: failed to establish a tab predecessor before the header (focus: {DescribeFocus(predecessor)}).");

        foreach (Control stop in stops)
        {
            await native.KeyAsync(MediaNativeInput.Tab);
            await SettleAsync(window);
            Control? actual = window.FocusManager?.GetFocusedElement() as Control;
            Require(stop.IsFocused || stop.IsKeyboardFocusWithin,
                $"{stage}/{width}: Tab expected {stop.Name} (enabled={stop.IsEffectivelyEnabled}, visible={stop.IsEffectivelyVisible}), found {DescribeFocus(actual)}.");
            if (ReferenceEquals(stop, tagging.StartButton))
                Require(tagging.StartButton.Classes.Contains(":focus-visible") && tagging.StartButton.FocusAdorner != null,
                    stage + ": the Start button lost its keyboard focus frame.");
            if (ReferenceEquals(stop, more))
            {
                await native.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => tagging.OpenSelectionMenu is { IsOpen: true });
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => tagging.OpenSelectionMenu == null && more.IsFocused);
            }
        }

        for (int i = stops.Length - 2; i >= 0; i--)
        {
            Control stop = stops[i];
            await native.ShiftKeyAsync(MediaNativeInput.Tab);
            await SettleAsync(window);
            Control? actual = window.FocusManager?.GetFocusedElement() as Control;
            Require(stop.IsFocused || stop.IsKeyboardFocusWithin,
                $"{stage}/{width}: Shift+Tab expected {stop.Name} (enabled={stop.IsEffectivelyEnabled}, visible={stop.IsEffectivelyVisible}), found {DescribeFocus(actual)}.");
        }
        await native.ShiftKeyAsync(MediaNativeInput.Tab);
        await SettleAsync(window);
        Control? returned = window.FocusManager?.GetFocusedElement() as Control;
        Require(ReferenceEquals(returned, predecessor) || predecessor!.IsKeyboardFocusWithin,
            $"{stage}/{width}: Shift+Tab from the first header stop expected predecessor {DescribeFocus(predecessor)}, found {DescribeFocus(returned)}.");

        static Control[] ReadingOrder(Control root, IEnumerable<Control> controls)
        {
            (Control Control, double CenterY, double Left)[] placed = controls
                .Select(control =>
                {
                    Point origin = control.TranslatePoint(default, root)!.Value;
                    return (Control: control, CenterY: origin.Y + control.Bounds.Height / 2, Left: origin.X);
                })
                .OrderBy(item => item.CenterY).ToArray();
            List<Control> ordered = new(placed.Length);
            int i = 0;
            while (i < placed.Length)
            {
                double rowY = placed[i].CenterY;
                int end = i + 1;
                while (end < placed.Length && Math.Abs(placed[end].CenterY - rowY) <= 4) end++;
                foreach (var item in placed[i..end].OrderBy(entry => entry.Left)) ordered.Add(item.Control);
                i = end;
            }
            return ordered.ToArray();
        }

        static string DescribeFocus(Control? control) => control == null ? "<none>" : string.Join(" > ",
            control.GetSelfAndVisualAncestors().OfType<Control>()
                .Select(node => $"{node.GetType().Name}#{node.Name}[{node.TabIndex}/{KeyboardNavigation.GetTabNavigation(node)}]"));
    }

    private static void CheckViewActions(TaggingPage tagging)
    {
        Require(tagging.ListViewAction.IsChecked != tagging.GridViewAction.IsChecked
            && tagging.ViewSwitch.IsEffectivelyVisible
            && !tagging.Actions.Children.Contains(tagging.ListViewAction)
            && !tagging.Actions.Children.Contains(tagging.GridViewAction), "The Tagging toolbar lost the exclusive view switch.");
        Require(AutomationProperties.GetName(tagging.ListViewAction) == Texts.T("tagging.page.view.list")
            && AutomationProperties.GetName(tagging.GridViewAction) == Texts.T("tagging.page.view.grid"),
            "Tagging view choices lost their localized names.");
    }

    private static async Task CheckQueueWalkProgressAsync(MainWindow window, TaggingPage tagging)
    {
        DesktopSessionHost session = window.SessionHost;
        MediaLibrarySnapshot library = await MediaLibraryIndexBuilder.BuildAsync(session.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        TagQueueItem a = TagQueueItem.From(library.Entries.Single(entry => entry.PostId == "100"), DateTimeOffset.UtcNow)!;
        TagQueueItem b = TagQueueItem.From(library.Entries.Single(entry => entry.PostId == "200"), DateTimeOffset.UtcNow)!;
        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Exception? primaryFailure = null;
        try
        {
            await session.EnqueueTagQueueAsync([Item(1), a, b, .. Enumerable.Range(4, 198).Select(Item)]);
            await session.SetTagQueueCursorAsync(1);
            await Program.WaitUntilAsync(() => tagging.Queue.Count == 201 && tagging.Queue.Cursor == 1 && tagging.StartButton.IsEffectivelyEnabled);
            CheckProgress(tagging, open: 201, finished: 0);
            tagging.ShownList.SelectedItem = tagging.Rows.Single(row => row.Key == a.Key);
            using MediaNativeInput? native = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1"
                ? new(window) : null;
            GalleryViewer viewer = await StartWalkAsync(native);
            CheckPosition(viewer, a, 2, 201);
            await CheckEntryFocusAsync(viewer);
            Program.CaptureWindow(window, "smoke-tagging-queue-position.png");
            if (native != null) await native.KeyAsync(MediaNativeInput.Right);
            else Press(viewer, Key.Right);
            await Program.WaitUntilAsync(() => viewer.TagPanelController?.Entry.Post?.PostId == b.PostId);
            CheckPosition(viewer, b, 3, 201);
            Require(State(a) == TagQueueState.Open && State(b) == TagQueueState.Open, "The first Right after queue start must only navigate.");
            string inputBackend = native == null ? "managed" : "X11";
            Console.WriteLine($"SMOKE tagging page queue start: {inputBackend} Space opens the focused stage on post {a.PostId}; first Right moves to post {b.PostId} without deciding.");
            await ReturnAsync(viewer, a.Key);
            await Program.WaitUntilAsync(() => tagging.Queue.Cursor == 2);
            CheckProgress(tagging, open: 201, finished: 0);
            Require(AutomationProperties.GetName(tagging.StartButton) == "Continue tagging (no. 3)", "Resume did not follow the browsed medium.");

            string groupId = (await session.CreateTagQueueGroupAsync("Progress regression", [a.Key, b.Key])).Groups.Single().Id;
            await Program.WaitUntilAsync(() => tagging.GroupChoices.Any(choice => choice.Id == groupId));
            tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == groupId);
            tagging.Filter = TaggingQueueFilter.Open;
            Require(AutomationProperties.GetHelpText(tagging.StartButton)?.Contains(Texts.T("tagging.page.lastShown", b.Name, 2, 2), StringComparison.Ordinal) == true,
                "The resume tooltip did not use the group ordinal.");
            CheckProgress(tagging, open: 2, finished: 0);

            tagging.ShownList.SelectedItem = tagging.Rows.Single(row => row.Key == a.Key);
            viewer = await StartWalkAsync();
            CheckPosition(viewer, b, 2, 2);
            // Resume rotates the walk: finishing its first medium advances to the earlier open group entry.
            viewer.Focus();
            Press(viewer, Key.Enter, primary);
            await Program.WaitUntilAsync(() => State(b) == TagQueueState.Done && viewer.TagPanelController?.Entry.Post?.PostId == a.PostId);
            CheckPosition(viewer, a, 1, 2);
            viewer.Focus();
            Press(viewer, Key.S);
            await Program.WaitUntilAsync(() => State(a) == TagQueueState.Skipped && window.GalleryTagging is { Busy: false, Steps: 2 });
            Require(window.GalleryTagging!.Progress() == (1, 1, 0), "The gallery did not report one finished and one skipped.");
            viewer.Focus();
            Press(viewer, Key.Back);
            await Program.WaitUntilAsync(() => State(a) == TagQueueState.Open && window.GalleryTagging is { Busy: false, Steps: 1 });
            await ReturnAsync(viewer, a.Key);
            Require(tagging.SelectedGroupId == groupId && tagging.Filter == TaggingQueueFilter.Open && tagging.Rows.Count == 1,
                "The group or status filter was lost on return.");
            CheckProgress(tagging, open: 1, finished: 1);

            viewer = await StartWalkAsync(native);
            CheckPosition(viewer, a, 1, 2);
            await CheckEntryFocusAsync(viewer);
            Require(!viewer.IsFilmstripVisible && ReferenceEquals(window.FocusManager?.GetFocusedElement(), viewer),
                "Starting the single remaining entry with Space must focus the gallery stage directly.");
            Press(viewer, Key.S);
            await Program.WaitUntilAsync(() => State(a) == TagQueueState.Skipped && window.GalleryTagging is { Busy: false, Steps: 1 });
            await ReturnAsync(viewer, null);
            tagging.Filter = TaggingQueueFilter.Open;
            Require(tagging.Rows.Count == 0 && !tagging.StartButton.IsEffectivelyEnabled, "No open entries should remain in the group.");
            CheckProgress(tagging, open: 0, finished: 1, skipped: 1);
            Texts.SetLanguage("de");
            await SettleAsync(window);
            CheckProgress(tagging, open: 0, finished: 1, skipped: 1);
            Program.CaptureWindow(window, "smoke-tagging-group-progress.png");
            Texts.SetLanguage("en");
            await SettleAsync(window);
            tagging.GroupBox.SelectedIndex = 0;
            CheckProgress(tagging, open: 199, finished: 1, skipped: 1);
            await session.DeleteTagQueueGroupAsync(groupId);
        }
        catch (Exception error)
        {
            primaryFailure = error;
            throw;
        }
        finally
        {
            await SmokeCleanup.RunAsync(primaryFailure, async () =>
            {
                Texts.SetLanguage("en");
                tagging.Filter = TaggingQueueFilter.All;
                await session.ClearTagQueueAsync();
                await Program.WaitUntilAsync(() => tagging.Queue.Count == 0);
            }, error => Console.Error.WriteLine("SMOKE tagging queue walk cleanup: " + error));
        }

        TagQueueState? State(TagQueueItem item) =>
            session.GetTagQueue()?.Items.FirstOrDefault(entry => entry.Key == item.Key)?.State;

        async Task CheckEntryFocusAsync(GalleryViewer gallery)
        {
            // Entry focus is queued at Loaded. A visible strip owns the keys
            // on its selected tile, a one-picture walk on the stage itself.
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            await Program.WaitUntilAsync(() =>
            {
                var focused = window.FocusManager?.GetFocusedElement();
                if (!gallery.IsFilmstripVisible) return ReferenceEquals(focused, gallery);
                int index = gallery.Filmstrip.CurrentIndex;
                return index >= 0 && gallery.Filmstrip.TileControl(index) is { IsEffectivelyVisible: true, Bounds.Width: > 0 } tile
                    && ReferenceEquals(focused, tile);
            }, () => $"Starting the queue with Space focused {window.FocusManager?.GetFocusedElement()}, "
                + $"filmstrip visible {gallery.IsFilmstripVisible}, selected tile {gallery.Filmstrip.CurrentIndex}.");
        }

        async Task<GalleryViewer> StartWalkAsync(MediaNativeInput? input = null)
        {
            Require(tagging.StartButton.Focus(NavigationMethod.Tab), "The Start button could not take focus.");
            if (input != null) await input.KeyAsync(MediaNativeInput.Space);
            else PressSpace(tagging.StartButton);
            await Program.WaitUntilAsync(() => host.IsVisible && window.GalleryTagging != null);
            await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
            return (GalleryViewer)host.Content!;
        }

        async Task ReturnAsync(GalleryViewer viewer, TagQueueKey? selected)
        {
            GalleryViewerChecksAccess.Click(viewer, "GalleryClose");
            await Program.WaitUntilAsync(() => !host.IsVisible && window.SelectedPage == MainWindow.WorkspacePage.Tagging
                && (selected is { } key
                    ? tagging.StartButton.IsFocused && tagging.SelectedCount == 1
                        && tagging.ShownList.SelectedItem is TaggingQueueRow row && row.Key == key
                    : tagging.SelectedCount == 0), () =>
                $"gallery visible={host.IsVisible}, page={window.SelectedPage}, focus={(window.FocusManager?.GetFocusedElement() as Control)?.Name}, "
                + $"Start enabled={tagging.StartButton.IsEffectivelyEnabled}, selection={tagging.SelectedCount}, "
                + $"return row visible={tagging.Rows.Any(row => row.Key == selected)}, filter={tagging.Filter}");
            await window.GalleryCleanupTask;
        }

        static void CheckPosition(GalleryViewer viewer, TagQueueItem item, int number, int total)
        {
            Require(viewer.TagPanelController?.Entry.Post?.PostId == item.PostId
                && viewer.SidePanel.Position.IsEffectivelyVisible
                && AutomationProperties.GetName(viewer.SidePanel.Position) == Texts.T("tagging.position", number, total),
                $"The gallery did not show {item.Name} at queue position {number} of {total}.");
        }
    }

    private static async Task CheckGalleryCommandAsync(MainWindow window, TaggingPage tagging)
    {
        TimeSpan deadline = TimeSpan.FromSeconds(15);
        DesktopSessionHost session = window.SessionHost;
        MediaLibrarySnapshot library = await MediaLibraryIndexBuilder.BuildAsync(session.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        MediaLibraryEntry a = library.Entries.Single(entry => entry.PostId == "100");
        MediaLibraryEntry b = library.Entries.Single(entry => entry.PostId == "200");
        TagQueueItem chosen = TagQueueItem.From(a, DateTimeOffset.UtcNow)!;
        // An older queue may omit the attachment revision while retaining the exact asset and post.
        await session.EnqueueTagQueueAsync([chosen with { AttachmentRevisionKey = null }, TagQueueItem.From(b, DateTimeOffset.UtcNow)!]);
        await ReopenAsync(window, tagging);
        await Program.WaitUntilAsync(() => tagging.Rows.Count == 2 && !tagging.IsBusy);
        SelectOnly(tagging, tagging.Rows.Single(row => row.Key == chosen.Key));

        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        SessionFeedbackStore feedback = (SessionFeedbackStore)typeof(MainWindow).GetField("_feedback", PrivateInstance)!.GetValue(window)!;
        int Warnings() => feedback.Entries.Where(entry => entry.Operation == "tagging.menu" && entry.Category == FeedbackCategory.Warning
            && entry.Summary == Texts.T("tagging.page.openGallery.missing")).Sum(entry => entry.Count);
        Task OpenAsync() => tagging.ExecuteRowCommandAsync(TaggingCommands.OpenGallery).WaitAsync(deadline);

        string file = Path.Combine(a.Directory!, "one.png");
        string manifest = Path.Combine(a.Directory!, MediaStore.ManifestFileName);
        foreach (string path in new[] { file, manifest })
        {
            int warnings = Warnings();
            File.Move(path, path + ".held");
            try
            {
                await OpenAsync();
                Require(!host.IsVisible && Warnings() == warnings + 1, "A missing start entry must warn without opening another medium: " + path);
            }
            finally { File.Move(path + ".held", path); }
        }

        int before = Warnings();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var openManifest = window.TaggingGalleryOpenManifest;
        window.TaggingGalleryOpenManifest = async (directory, token) =>
        {
            if (directory == a.Directory)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return await openManifest(directory, token);
        };
        Task opening = OpenAsync();
        try
        {
            await entered.Task.WaitAsync(deadline);
            Require(!opening.IsCompleted && !host.IsVisible, "The gallery command did not wait at resolution.");
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads);
            Require(window.SelectedPage == MainWindow.WorkspacePage.Downloads, "Could not leave the original Tagging visit.");
            await ReopenAsync(window, tagging);
        }
        finally
        {
            window.TaggingGalleryOpenManifest = openManifest;
            release.TrySetResult();
            await opening;
        }
        Require(!host.IsVisible && Warnings() == before, "A resolved request from a previous Tagging visit affected the current one.");

        SelectOnly(tagging, tagging.Rows.Single(row => row.Key == chosen.Key));
        await OpenAsync();
        Require(host.IsVisible && host.Content is GalleryViewer viewer && viewer.CaptureState().PostId == a.PostId,
            "A current gallery request must open the selected medium.");
        await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
        GalleryViewer opened = (GalleryViewer)host.Content!;
        WindowState beforeFullscreen = window.WindowState;
        GalleryViewerChecksAccess.Click(opened, "GalleryFullscreen");
        await Program.WaitUntilAsync(() => window.WindowState == WindowState.FullScreen);
        ShellPresentationChecks.RequireFooter(window, visible: false);
        opened.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        await Program.WaitUntilAsync(() => window.WindowState == beforeFullscreen);
        ShellPresentationChecks.RequireFooter(window, visible: true);
        Require(host.IsVisible && ReferenceEquals(host.Content, opened) && opened.CaptureState().PostId == a.PostId,
            "Leaving fullscreen changed the gallery opened from Tagging.");
        GalleryViewerChecksAccess.Click(opened, "GalleryClose");
        await window.GalleryCleanupTask.WaitAsync(deadline);

        SelectOnly(tagging, tagging.Rows.Single(row => row.Key == chosen.Key));
        await tagging.ExecuteRowCommandAsync(TaggingCommands.ShowInThread).WaitAsync(deadline);
        Require(window.TaggingReturnAvailableForTests, "The Tagging jump lost its original row.");
        await ReaderQuickSettingsChecks.CheckSettingsRoundTripAsync(window, chosen.PostId!);
        Button taggingReturn = window.ArchivePage.FindControl<Button>("ArchiveMediaReturn")!;
        Require(taggingReturn.IsEffectivelyVisible && window.TaggingReturnAvailableForTests,
            "The Tagging return is missing after Reader settings.");
        taggingReturn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Tagging && !window.TaggingReturnAvailableForTests
            && tagging.ShownList.SelectedItem is TaggingQueueRow row && row.Key == chosen.Key && QueueRowHasFocus(window, tagging));
        await tagging.ExecuteRowCommandAsync(TaggingCommands.ShowInThread).WaitAsync(deadline);
        Require(taggingReturn.IsEffectivelyVisible && AutomationProperties.GetName(taggingReturn) == Texts.T("nav.tagging"),
            "The reader must name Tagging as its origin before Escape.");
        Press((Control)window.FocusManager!.GetFocusedElement()!, Key.Escape);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Tagging && !window.TaggingReturnAvailableForTests
            && tagging.ShownList.SelectedItem is TaggingQueueRow row && row.Key == chosen.Key && FocusedQueueKey(window, tagging) == chosen.Key);
        Console.WriteLine("SMOKE tagging-page gallery: missing bytes and missing manifest warn, an old visit cannot open, and a current visit opens the chosen medium.");
    }

    internal static async Task SeedAsync(string profile)
    {
        await MediaPageChecks.SeedAsync(profile);
        const string relative = "tests/Fixtures/gallery-playback-vp8.webm";
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string fixture = Path.Combine(directory.FullName, relative);
            if (!File.Exists(fixture)) continue;
            await VideoGalleryChecks.SeedAsync(profile, fixture, includeSecondVideo: true);
            return;
        }
        throw new FileNotFoundException("The checked-in tagging sidebar video fixture is missing.", relative);
    }

    private static async Task CheckPanelAsync(MainWindow window, TaggingPage tagging)
    {
        double oldWidth = window.Width;
        TaggingViewMode oldView = tagging.ViewMode;
        string language = Texts.Language;
        DesktopSessionHost session = window.SessionHost;
        Config before = session.Config.Clone();
        MediaLibrarySnapshot library = await MediaLibraryIndexBuilder.BuildAsync(session.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync);
        MediaLibraryEntry video = library.Entries.Single(entry => entry.Thread == VideoGalleryChecks.Id && entry.PostId == "2000");
        MediaLibraryEntry[] images = [library.Entries.Single(entry => entry.PostId == "100"),
            library.Entries.Single(entry => entry.PostId == "200"), library.Entries.Single(entry => entry.PostId == "2001")];
        TagQueueItem[] items = images.Append(video).Select((entry, index) =>
            TagQueueItem.From(entry, DateTimeOffset.UnixEpoch.AddSeconds(index))!).ToArray();
        using MediaNativeInput input = new(window);

        try
        {
            await ReplaceQueueAsync(items);
            tagging.SetViewMode(TaggingViewMode.List, save: false);
            tagging.RestorePanelEnabled(true);
            await ResizeAsync(window, 1400);
            Control panel = PanelControl<Control>(tagging, "TaggingPanel");
            ToggleButton toggle = PanelControl<ToggleButton>(tagging, "TaggingPanelToggle");
            await ShowEntryAsync(1, images[0]);
            await input.ChordAsync('m', MediaNativeInput.ControlLeft, MediaNativeInput.ShiftLeft);
            await Program.WaitUntilAsync(() => !panel.IsEffectivelyVisible && !session.Config.TaggingPagePanel);
            await input.ChordAsync('m', MediaNativeInput.ControlLeft, MediaNativeInput.ShiftLeft);
            await Program.WaitUntilAsync(() => panel.IsEffectivelyVisible && session.Config.TaggingPagePanel);

            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Media);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Media && window.MediaPageForTests != null);
            MediaPage media = window.MediaPageForTests!;
            MediaPageLayout originalLayout = media.PageLayout;
            try
            {
                media.ApplyLayout(originalLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 360 }, save: false);
                await Program.WaitUntilAsync(() => PanelControlOrDefault<Control>(media, "MediaPanel") is { IsEffectivelyVisible: true });
                await input.ChordAsync('m', MediaNativeInput.ControlLeft, MediaNativeInput.ShiftLeft);
                await Program.WaitUntilAsync(() => PanelControl<Control>(media, "MediaPanel").IsEffectivelyVisible == false);
                Require(session.Config.TaggingPagePanel, "The Media shortcut changed the Tagging panel preference.");
                await ReopenAsync(window, tagging);
                await CheckSharedSidebarSettingsAsync(media);

                foreach (string variant in new[] { "Light", "Dark" })
                {
                    string folder = Path.Combine(Path.GetTempPath(), "W112-73-Abnahme", variant.ToLowerInvariant());
                    Directory.CreateDirectory(folder);
                    await SetThemeAsync(window, variant);
                    foreach (string locale in new[] { "en", "de" })
                    {
                        await FooterNavigationChecks.PersistLanguageAsync(window, locale);
                        await ReopenAsync(window, tagging);
                        await ShowEntryAsync(1, images[0]);
                        Program.CaptureWindow(window, $"list-1400-{locale}.png", folder);
                    }

                    await FooterNavigationChecks.PersistLanguageAsync(window, "en");
                    await ReopenAsync(window, tagging);
                    tagging.SetViewMode(TaggingViewMode.Grid, save: false);
                    await WaitForPictureAsync(images[0]);
                    Program.CaptureWindow(window, "grid-1400-en.png", folder);
                    tagging.SetViewMode(TaggingViewMode.List, save: false);
                    await ResizeAsync(window, 900);
                    Require(panel.IsEffectivelyVisible && tagging.IsPanelAtBottom && session.Config.TaggingPagePanel && toggle.IsEffectivelyEnabled,
                        "The narrow page did not dock the panel at the bottom while keeping the saved choice.");
                    Program.CaptureWindow(window, "list-900-bottom-dock.png", folder);
                    await ResizeAsync(window, 1400);

                    media.ApplyLayout(media.PageLayout with { PanelSide = MediaPanelSide.Left }, save: false);
                    tagging.ApplyPanelLayout();
                    await ShowEntryAsync(1, images[0]);
                    await Program.WaitUntilAsync(() => panel.TranslatePoint(default, tagging)!.Value.X
                        < PanelControl<Control>(tagging, "TaggingListArea").TranslatePoint(default, tagging)!.Value.X);
                    Program.CaptureWindow(window, "panel-left.png", folder);
                    media.ApplyLayout(media.PageLayout with { PanelSide = MediaPanelSide.Right }, save: false);
                    tagging.ApplyPanelLayout();

                    // A range is selected with the real list key while the panel follows the third result.
                    await ShowEntryAsync(1, images[0]);
                    await input.ChordAsync(MediaNativeInput.Down, MediaNativeInput.ShiftLeft);
                    await input.ChordAsync(MediaNativeInput.Down, MediaNativeInput.ShiftLeft);
                    var list = PanelControl<ListBox>(tagging, "tagging.list");
                    await Program.WaitUntilAsync(() => list.SelectedItems?.Count == 3);
                    await WaitForPictureAsync(images[2]);
                    Program.CaptureWindow(window, "multi-select-3.png", folder);
                    await input.KeyAsync('r');
                    await Program.WaitUntilAsync(() => tagging.TagPopover is { } popup && popup == QuickTagPopover.Current
                        && PanelControlOrDefault<Control>(window, "TaggingTagPopoverFrame") is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
                    Program.CaptureWindow(window, "tag-popover-selection.png", folder);
                    await input.KeyAsync(MediaNativeInput.Escape);
                    await Program.WaitUntilAsync(() => tagging.TagPopover == null && QuickTagPopover.Current == null);
                    Require(list.SelectedItems?.Count == 3, "Closing the tag popover lost the selected entries.");

                    await ShowEntryAsync(1, images[0]);
                    ReaderMediaPreferences preferences = ReaderMediaPreferences.From(session.Config);
                    foreach (string mode in new[] { "Auto", "Always", "Off" })
                    {
                        tagging.ConfigurePanelInfo(preferences with { MediaSidebarInfo = mode, MediaSidebarFacts = true });
                        await WaitForPictureAsync(images[0]);
                        ReaderMediaSidebar sidebar = tagging.PanelForTests!;
                        Require(!sidebar.FactsFlyout.IsOpen, $"The saved {mode} state opened the file details.");
                        ToggleButton file = PanelControl<ToggleButton>(sidebar, "MediaSectionFile");
                        // The saved post is read separately after the selection changes.
                        // Its heading moves the file button even after the picture and metadata arrive.
                        MediaInfoSection post = file.FindAncestorOfType<MediaInfoSections>()!.Sections
                            .Single(section => section.Kind == MediaInfoSectionKind.Post);
                        bool FileReady() => sidebar.CanExposeStageSections && !sidebar.IsReadingMetadata
                            && post.HasContent && AutomationProperties.GetName(post.Header)?.Contains("#" + images[0].PostId, StringComparison.Ordinal) == true
                            && file.FindAncestorOfType<MediaInfoSection>() is { HasContent: true }
                            && file is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsArrangeValid: true };
                        async Task ToggleFileAsync()
                        {
                            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                            await input.MoveAsync(file);
                            await Program.WaitUntilAsync(() => file.IsPointerOver && FileReady());
                            await input.ClickButtonAsync(file);
                        }
                        await Program.WaitUntilAsync(FileReady, () => $"File details for {images[0].Name} were not ready in {mode}, "
                            + $"post header '{AutomationProperties.GetName(post.Header)}', metadata pending={sidebar.IsReadingMetadata}.");
                        bool expanded = file.IsChecked == true;
                        if (expanded) await ToggleFileAsync();
                        await Program.WaitUntilAsync(() => file.IsChecked == false);
                        await ToggleFileAsync();
                        await Program.WaitUntilAsync(() => file.IsChecked == true && sidebar.GetVisualDescendants()
                            .OfType<MediaFactGrid>().Any(grid => grid.IsEffectivelyVisible && grid.Bounds.Height > 0));
                        Program.CaptureWindow(window, $"info-{mode.ToLowerInvariant()}.png", folder);
                        if (!expanded) await ToggleFileAsync();
                        await Program.WaitUntilAsync(() => (file.IsChecked == true) == expanded && !sidebar.FactsFlyout.IsOpen);
                    }

                    tagging.ConfigurePanelInfo(preferences with { MediaSidebarInfo = "Always", MediaSidebarFacts = true });
                    ReaderMediaSidebar stage = tagging.PanelForTests!;
                    await Program.WaitUntilAsync(() => stage.CanUseMediaActions && stage.OpenTagsAsync != null);
                    await input.ClickButtonAsync(stage.StageBar!.More!);
                    MenuItem? Edit() => stage.Frame.ContextMenu?.Items.OfType<MenuItem>()
                        .SingleOrDefault(item => Equals(item.Tag, "media.rating.edit") && item.Command?.CanExecute(null) == true);
                    await Program.WaitUntilAsync(() => Edit() is { IsEffectivelyVisible: true, Bounds.Height: > 0 });
                    await input.ClickAsync(Edit()!);
                    QuickTagSurface? Editor() => stage.GetVisualDescendants().OfType<QuickTagSurface>()
                        .SingleOrDefault(editor => editor.IsEffectivelyVisible);
                    await Program.WaitUntilAsync(() => Editor() is { Session.Ready: true, Input.IsKeyboardFocusWithin: true });
                    Require(Editor()!.Session.Target.Coverage().Total == 1 && QuickTagPopover.Current == null,
                        "The stage must focus the inline tag editor for exactly the selected file.");
                    Program.CaptureWindow(window, "tag-editor-from-panel.png", folder);
                    await input.KeyAsync(MediaNativeInput.Escape);
                    await Program.WaitUntilAsync(() => Editor() == null);

                    await ShowEntryAsync(1, images[0]);
                    ContentControl gallery = window.FindControl<ContentControl>("GalleryHost")!;
                    await input.ClickAsync(stage.Picture);
                    await CheckOpenedMediaAsync(images[0]);
                    await ShowEntryAsync(4, video);
                    Image poster = PanelControl<Image>(panel, "ReaderMediaSidebarPicture");
                    await Program.WaitUntilAsync(() => tagging.PanelVideo is { IsOffered: true, Activator.IsEffectivelyVisible: true });
                    Require(tagging.PanelVideo!.Player == null && !stage.VideoRow.IsEffectivelyVisible,
                        "The tagging sidebar must show a video poster without inline playback.");
                    Program.CaptureWindow(window, "video-poster.png", folder);
                    async Task CheckOpenedMediaAsync(MediaLibraryEntry entry)
                    {
                        await Program.WaitUntilAsync(() => gallery.IsVisible && gallery.Content is GalleryViewer viewer
                            && viewer.CaptureState().PostId == entry.PostId && window.GalleryTagging == null);
                        GalleryViewerChecksAccess.Click((GalleryViewer)gallery.Content!, "GalleryClose");
                        await window.GalleryCleanupTask.WaitAsync(TimeSpan.FromSeconds(15));
                    }
                    await input.KeyAsync(MediaNativeInput.F6);
                    await Program.WaitUntilAsync(() => stage.IsFocused);
                    Require(!gallery.IsVisible, "Moving keyboard focus to the stage opened the gallery.");
                    await input.KeyAsync(MediaNativeInput.Enter);
                    await CheckOpenedMediaAsync(video);

                    await ShowEntryAsync(4, video);
                    await Program.WaitUntilAsync(() => tagging.PanelVideo!.Activator.IsEffectivelyVisible);
                    await input.ClickButtonAsync(tagging.PanelVideo!.Activator);
                    await Program.WaitUntilAsync(() => tagging.PanelVideo?.Player is { CanSeekNow: true, IsPlayingNow: true });
                    Require(!gallery.IsVisible, "Clicking Play left the Tagging preview.");
                    GalleryVideoPlayer playing = tagging.PanelVideo!.Player!;
                    Require(playing.SeekRelative(TimeSpan.FromSeconds(6)), "The A3 video fixture could not seek.");
                    await Program.WaitUntilAsync(() => playing.PositionMs >= 5500 && !playing.IsSeekInteracting);
                    long position = playing.PositionMs;
                    await tagging.ExecuteRowCommandAsync(TaggingCommands.ShowInThread);
                    ContentControl reader = window.FindControl<ContentControl>("ReaderHost")!;
                    Require(reader.IsVisible && window.TaggingReturnAvailableForTests, "The video must open at its post in the reader.");
                    await input.KeyAsync(MediaNativeInput.Escape);
                    await Program.WaitUntilAsync(() => !reader.IsVisible && window.SelectedPage == MainWindow.WorkspacePage.Tagging
                        && tagging.PanelVideo?.Player is { CanSeekNow: true, IsPlayingNow: true });
                    GalleryVideoPlayer resumed = tagging.PanelVideo!.Player!;
                    await Program.WaitUntilAsync(() => !resumed.IsSeekInteracting && resumed.PositionMs >= position - 500
                        && resumed.PositionMs < position + 3000, () => "The Tagging sidebar restarted the video.")
                        .WaitAsync(TimeSpan.FromSeconds(2));

                    await ReplaceQueueAsync([]);
                    await Program.WaitUntilAsync(() => !poster.IsEffectivelyVisible && poster.Source == null
                        && !PanelControl<Button>(panel, "ReaderMediaSidebarOpen").IsEffectivelyEnabled);
                    Program.CaptureWindow(window, "empty-queue.png", folder);
                    await ReplaceQueueAsync(items);
                }

                await ShowEntryAsync(1, images[0]);
                await input.ClickButtonAsync(PanelControl<Button>(panel, "ReaderMediaSidebarClose"));
                await Program.WaitUntilAsync(() => !panel.IsEffectivelyVisible
                    && PanelControl<ListBox>(tagging, "tagging.list").IsKeyboardFocusWithin
                    && !Config.LoadConfig(session.ProfileDirectory).TaggingPagePanel);
            }
            finally
            {
                media.ApplyLayout(originalLayout, save: false);
                await session.SaveViewPreferencesAsync(config => config.MediaLayout = before.MediaLayout);
            }
        }
        finally
        {
            await session.SaveViewPreferencesAsync(config =>
            {
                config.TaggingPagePanel = before.TaggingPagePanel;
                config.MediaSidebarFacts = before.MediaSidebarFacts;
                config.MediaSidebarAutoHide = before.MediaSidebarAutoHide;
                config.ReaderSidebarVideoLoop = before.ReaderSidebarVideoLoop;
            });
            tagging.RestorePanelEnabled(before.TaggingPagePanel);
            tagging.ConfigurePanelInfo(ReaderMediaPreferences.From(before));
            tagging.SetViewMode(oldView, save: false);
            await SetThemeAsync(window, before.Theme);
            await FooterNavigationChecks.PersistLanguageAsync(window, language);
            await ReopenAsync(window, tagging);
            if (double.IsFinite(oldWidth)) await ResizeAsync(window, oldWidth);
        }

        async Task CheckSharedSidebarSettingsAsync(MediaPage media)
        {
            await ShowEntryAsync(1, images[0]);
            bool facts = session.Config.MediaSidebarFacts;
            bool autohide = !session.Config.MediaSidebarAutoHide;
            ReaderMediaSidebar sidebar = tagging.PanelForTests!;
            ToggleButton fileSection = PanelControl<ToggleButton>(sidebar, "MediaSectionFile");
            // A loading slot already has a title. Shift+I can only toggle the
            // actual file section after the selected picture has been verified.
            await Program.WaitUntilAsync(() => sidebar.CanExposeStageSections
                && fileSection.IsEffectivelyVisible && fileSection.Content != null
                && fileSection.GetVisualAncestors().OfType<MediaInfoSection>()
                    .Any(section => section.Header == fileSection && section.HasContent),
                () => $"The Tagging sidebar file section did not finish loading (exposed={sidebar.CanExposeStageSections}, visible={fileSection.IsEffectivelyVisible}).");
            bool fileWasOpen = fileSection.IsChecked == true;
            await input.ChordAsync('i', MediaNativeInput.ShiftLeft);
            await Program.WaitUntilAsync(() => !sidebar.FactsFlyout.IsOpen && (fileSection.IsChecked == true) != fileWasOpen,
                () => "Shift+I did not toggle the Tagging sidebar file section.");
            await input.ChordAsync('i', MediaNativeInput.ShiftLeft);
            await Program.WaitUntilAsync(() => !sidebar.FactsFlyout.IsOpen && (fileSection.IsChecked == true) == fileWasOpen,
                () => "Shift+I did not restore the Tagging sidebar file section.");
            // The Tagging header offers dock placement. Shared playback preferences live in the
            // stage's Video submenu, while Auto-hide belongs to the compact Media overlay.
            bool loop = !session.Config.ReaderSidebarVideoLoop;
            await Program.WaitUntilAsync(() => sidebar.CanUseMediaActions);
            await input.ClickAsync(await OpenLoopSettingAsync(sidebar, !loop));
            await Program.WaitUntilAsync(() => session.Config.ReaderSidebarVideoLoop == loop,
                () => "The Tagging video menu did not persist Loop.");

            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Media);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Media
                && media is { IsEffectivelyVisible: true, Snapshot.Complete: true, BuildTask.IsCompletedSuccessfully: true,
                    PresentTask.IsCompletedSuccessfully: true });
            media.ApplyLayout(media.PageLayout with { Panel = true }, save: false);
            bool IsPicture(MediaLibraryEntry entry) => entry.Thread == images[0].Thread && entry.AssetId == images[0].AssetId;
            int scrolled = -1;
            ListBoxItem? tile = null;
            Point point = default;
            await Program.WaitUntilAsync(() =>
            {
                // Reactivation can replace the grid after the previous build has completed.
                // Resolve the unique picture again in the published filter revision.
                if (media is not { IsEffectivelyVisible: true, Snapshot.Complete: true, BuildTask.IsCompletedSuccessfully: true,
                        PresentTask.IsCompletedSuccessfully: true, IsIndexBlockingActions: false }
                    || media.PublishedFilterRevision != media.FilterRevision) return false;
                int index = Enumerable.Range(0, media.Tiles.Count)
                    .SingleOrDefault(position => IsPicture(media.Tiles[position].Entry), -1);
                if (index < 0) return false;
                if (index != scrolled || media.Grid.ContainerFromIndex(index) == null)
                {
                    media.Grid.ScrollIntoView(index);
                    scrolled = index;
                }
                tile = media.Grid.ContainerFromIndex(index) as ListBoxItem;
                if (tile is not { IsArrangeValid: true, DataContext: MediaLibraryTileRow row } || !IsPicture(row.Entry))
                    return false;
                point = new Point(tile.Bounds.Width / 2, 55);
                return tile.TranslatePoint(point, window) is Point client && window.InputHitTest(client) is Visual hit
                    && hit.GetSelfAndVisualAncestors().Contains(tile);
            }, () => $"The saved sidebar picture {images[0].Name} was not reachable in the Media grid. " +
                $"Tiles={media.Tiles.Count}, complete={media.Snapshot?.Complete}, blocked={media.IsIndexBlockingActions}, " +
                $"filters={media.PublishedFilterRevision}/{media.FilterRevision}, index={scrolled}.");
            await input.ClickAsync(tile!, point);
            await Program.WaitUntilAsync(() => media.SelectedTiles.Count == 1
                && IsPicture(media.SelectedTiles.Single().Entry) && media.IsPanelShown
                && media.Panel is { IsEffectivelyVisible: true, CanUseMediaActions: true, Picture.Source: not null },
                () => $"Expected {images[0].Name} on the Media stage. Selected {media.Grid.Selection.Count}, header {media.Panel?.HeaderLine}.");
            ReaderMediaSidebar mediaPanel = media.Panel!;
            Require(!mediaPanel.FactsFlyout.IsOpen && mediaPanel.InfoToggle.IsChecked != true,
                "Toggling the Tagging file section opened the Media file details.");
            await OpenLoopSettingAsync(mediaPanel, loop);
            await input.KeyAsync(MediaNativeInput.Escape);
            await input.KeyAsync(MediaNativeInput.Escape);

            async Task<MenuItem> OpenAutoHideAsync(bool expected)
            {
                await input.ClickButtonAsync(mediaPanel.SettingsButton);
                var menu = (MenuFlyout)mediaPanel.SettingsButton.Flyout!;
                await Program.WaitUntilAsync(() => menu.IsOpen);
                var item = menu.Items.OfType<MenuItem>().Single(row => Equals(row.Tag, "autoHide"));
                await Program.WaitUntilAsync(() => item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Bounds.Height > 0);
                Require(item.IsChecked == expected, "Media's Auto-hide choice did not reflect the saved value.");
                return item;
            }
            await input.ClickAsync(await OpenAutoHideAsync(!autohide));
            await Program.WaitUntilAsync(() => session.Config.MediaSidebarAutoHide == autohide);
            await OpenAutoHideAsync(autohide);
            await input.KeyAsync(MediaNativeInput.Escape);

            Config reopened = Config.LoadConfig(session.ProfileDirectory);
            Require(reopened.MediaSidebarFacts == facts && reopened.MediaSidebarAutoHide == autohide
                && reopened.ReaderSidebarVideoLoop == loop,
                "The shared sidebar settings did not survive reopening the saved profile.");
            await ReopenAsync(window, tagging);
        }

        async Task<MenuItem> OpenLoopSettingAsync(ReaderMediaSidebar sidebar, bool expected)
        {
            // Media mounts the first selection's action templates over several input turns.
            await Program.WaitUntilAsync(() => sidebar.StageBar?.More is
                { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsArrangeValid: true, Bounds.Width: > 0 } more
                && TopLevel.GetTopLevel(more) == window, () => "No attached stage menu on " + sidebar.Name);
            await input.ClickButtonAsync(sidebar.StageBar!.More!);
            MenuItem? Video() => window.OpenedPopups.SelectMany(popup =>
                    popup.Child?.GetSelfAndVisualDescendants().OfType<MenuItem>() ?? [])
                .FirstOrDefault(row => Equals(row.Tag, "media.stage.video") && row.IsEffectivelyVisible && row.Bounds.Height > 0);
            await Program.WaitUntilAsync(() => Video() != null, () => "No Video submenu on " + sidebar.Name);
            MenuItem group = Video()!;
            group.IsSubMenuOpen = true;
            MenuItem loop = group.Items.OfType<MenuItem>().Single(row => Equals(row.Tag, SettingsFieldId.ReaderSidebarVideoLoop));
            await Program.WaitUntilAsync(() => loop.IsAttachedToVisualTree() && loop.IsEffectivelyVisible
                && loop.IsEffectivelyEnabled && loop.Bounds.Height > 0);
            Require(loop.ToggleType == MenuItemToggleType.CheckBox && loop.IsChecked == expected,
                "The Video submenu on " + sidebar.Name + " lost the shared Loop setting.");
            return loop;
        }

        async Task ReplaceQueueAsync(TagQueueItem[] entries)
        {
            await session.ClearTagQueueAsync();
            if (entries.Length != 0) await session.EnqueueTagQueueAsync(entries);
            await ReopenAsync(window, tagging);
            await Program.WaitUntilAsync(() => tagging.Rows.Count == entries.Length);
        }

        async Task ShowEntryAsync(int number, MediaLibraryEntry entry)
        {
            await Program.WaitUntilAsync(() => PanelControlOrDefault<ListBoxItem>(tagging, "TaggingListEntry" + number)
                is { IsEffectivelyVisible: true });
            await input.ClickAsync(PanelControl<ListBoxItem>(tagging, "TaggingListEntry" + number));
            await WaitForPictureAsync(entry);
        }

        Task WaitForPictureAsync(MediaLibraryEntry entry) => Program.WaitUntilAsync(() =>
        {
            Control? host = PanelControlOrDefault<Control>(tagging, "TaggingPanel");
            return entry.Name is { } name && host is { IsEffectivelyVisible: true }
                && PanelControlOrDefault<Image>(host, "ReaderMediaSidebarPicture") is { IsEffectivelyVisible: true, Source: not null }
                && host is ReaderMediaSidebar sidebar && sidebar.HeaderLine.Contains(name, StringComparison.Ordinal);
        });

    }

    private static T PanelControl<T>(Control root, string id) where T : Control =>
        PanelControlOrDefault<T>(root, id) ?? throw new InvalidOperationException("Missing sidebar automation target " + id);

    private static T? PanelControlOrDefault<T>(Control root, string id) where T : Control
    {
        IEnumerable<Control> controls = root.GetSelfAndVisualDescendants().OfType<Control>();
        if (root is TopLevel top)
            controls = controls.Concat(top.OpenedPopups.SelectMany(popup =>
                popup.Child?.GetSelfAndVisualDescendants().OfType<Control>() ?? []));
        return controls.OfType<T>().FirstOrDefault(control =>
            (AutomationProperties.GetAutomationId(control) is { Length: > 0 } automationId
                ? automationId : ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId()) == id);
    }

    // UX-LEDGER-08: exercise the real selection model and rendered containers. Source-text checks alone
    // cannot catch an ItemsSource reset retaining a row and then appending its replacement to SelectedItems.
    private static async Task CheckSelectionLifecycleAsync(MainWindow window, TaggingPage tagging)
    {
        foreach (TaggingViewMode view in Enum.GetValues<TaggingViewMode>())
        {
            tagging.SetViewMode(view, save: false);
            foreach (int count in new[] { 1, 2 })
            {
                tagging.ClearSelection();
                TagQueueKey[] expected = tagging.Rows.Skip(1).Take(count).Select(row => row.Key).ToArray();
                foreach (TaggingQueueRow row in tagging.Rows.Skip(1).Take(count)) tagging.ShownList.SelectedItems!.Add(row);
                for (int visit = 0; visit < 5; visit++)
                {
                    await ReviewArtifacts.GestureAsync(window, $"tagging-{view}-{count}-visit-{visit}-away",
                        () => SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Downloads),
                        () => window.SelectedPage == MainWindow.WorkspacePage.Downloads, () => SettleAsync(window));
                    await ReviewArtifacts.GestureAsync(window, $"tagging-{view}-{count}-visit-{visit}-back",
                        () => ReopenAsync(window, tagging),
                        () => tagging.IsEffectivelyVisible && tagging.SelectedCount == count, () => SettleAsync(window));
                    CheckSelection(tagging, expected, $"Revisit {visit} in {view}");
                }
                if (count == 2) Program.CaptureWindow(window, $"smoke-tagging-revisit-{view.ToString().ToLowerInvariant()}.png");
                TaggingViewMode other = view == TaggingViewMode.List ? TaggingViewMode.Grid : TaggingViewMode.List;
                tagging.SetViewMode(other, save: false);
                await SettleAsync(window);
                CheckSelection(tagging, expected, "Switch to " + other);
                ListBox hidden = view == TaggingViewMode.List ? tagging.List : tagging.TileGrid;
                Require(hidden.ItemsSource == null && hidden.SelectedItems!.Count == 0, "The hidden view retained rows or selection.");
                tagging.SetViewMode(view, save: false);
                foreach (WorkView workView in Enum.GetValues<WorkView>())
                {
                    tagging.ApplyWorkView(workView);
                    await SettleAsync(window);
                    CheckSelection(tagging, expected, "Work view " + workView);
                }
                tagging.ApplyWorkView(Enum.Parse<WorkView>(window.SessionHost.Config.WorkspaceMode));
            }

            TagQueueKey kept = tagging.Rows[1].Key;
            tagging.Scope = item => item.Key == kept;
            await tagging.ActivateAsync();
            await SettleAsync(window);
            CheckSelection(tagging, [kept], "Narrow scope");
            tagging.Scope = null;
            await tagging.ActivateAsync();
            await SettleAsync(window);
            CheckSelection(tagging, [kept], "Widen scope must not resurrect hidden selections");

            TagQueueSnapshot grouped = await window.SessionHost.CreateTagQueueGroupAsync("Selection regression", [kept]);
            string groupId = grouped.Groups.Single().Id;
            tagging.Refresh();
            tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Id == groupId);
            await SettleAsync(window);
            CheckSelection(tagging, [kept], "Named group");
            tagging.GroupBox.SelectedItem = tagging.GroupChoices.Single(choice => choice.Ungrouped);
            await SettleAsync(window);
            CheckSelection(tagging, [], "Ungrouped drops the hidden selected row");
            tagging.GroupBox.SelectedItem = tagging.GroupChoices[0];
            await SettleAsync(window);
            CheckSelection(tagging, [], "All groups must not resurrect selection");
            await window.SessionHost.DeleteTagQueueGroupAsync(groupId);
            tagging.Refresh();

            tagging.ShownList.SelectedItem = tagging.Rows[1];
            tagging.Filter = TaggingQueueFilter.Skipped;
            await SettleAsync(window);
            CheckSelection(tagging, [], "Empty state filter");
            tagging.Filter = TaggingQueueFilter.All;
            await SettleAsync(window);
            CheckSelection(tagging, [], "Reset filter must not resurrect selection");
            tagging.ShownList.SelectedItem = tagging.Rows[1];
            tagging.ClearSelection();
            await SettleAsync(window);
            CheckSelection(tagging, [], "Explicit clear");
        }
        tagging.SetViewMode(TaggingViewMode.List, save: false);
        Console.WriteLine("SMOKE tagging-selection-lifecycle: 20 revisit cycles; single/multi selection, lead, native model, current row identity, containers, list/grid, work views, scope, groups, filter and clear passed.");
    }

    private static void CheckSelection(TaggingPage tagging, TagQueueKey[] expected, string stage)
    {
        ListBox list = tagging.ShownList;
        TaggingQueueRow[] selected = list.SelectedItems!.Cast<TaggingQueueRow>().ToArray();
        string label = expected.Length == 0 ? string.Empty : Texts.T("media.selection.count", expected.Length.ToString("N0", Texts.Culture));
        Require(selected.Length == expected.Length && selected.Select(row => row.Key).ToHashSet().SetEquals(expected)
            && selected.All(row => tagging.Rows.Any(current => ReferenceEquals(current, row)))
            && list.Selection.SelectedIndexes.Count == expected.Length && tagging.SelectedCount == expected.Length
            && tagging.SelectionText.Text == label && tagging.SelectionBar.IsVisible == (expected.Length > 0)
            && (expected.Length == 0 ? list.SelectedItem == null : (list.SelectedItem as TaggingQueueRow)?.Key == expected[0]),
            $"{stage}: native={selected.Length}, model={list.Selection.SelectedIndexes.Count}, count={tagging.SelectedCount}, label='{tagging.SelectionText.Text}', expected={expected.Length}.");
        for (int index = 0; index < tagging.Rows.Count; index++)
            if (list.ContainerFromIndex(index) is ListBoxItem container)
                Require(container.IsSelected == expected.Contains(tagging.Rows[index].Key), stage + ": container selection disagrees at " + index);
    }

    // Saving the language goes through Settings and returns to Downloads (FooterNavigationChecks.PersistLanguageAsync); the page is
    // a footer destination, so the smoke opens it again the way the user does and expects the same page object with its queue.
    private static async Task ReopenAsync(MainWindow window, TaggingPage tagging)
    {
        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Tagging);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Tagging && ReferenceEquals(window.TaggingPage, tagging) && !tagging.IsBusy,
            () => "page " + window.SelectedPage);
        await SettleAsync(window);
    }

    // The list is multi-select and a finished command re-selects its entry (SelectOnly of the page), so a smoke selection replaces it.
    private static void SelectOnly(TaggingPage tagging, TaggingQueueRow row)
    {
        tagging.List.SelectedItems!.Clear();
        tagging.List.SelectedItem = row;
        Require(tagging.List.SelectedItems!.Count == 1, "Selecting one row left " + tagging.List.SelectedItems.Count + " selected.");
    }

    private static void Press(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static bool QueueRowHasFocus(MainWindow window, TaggingPage tagging) => FocusedQueueKey(window, tagging) != null;

    private static TagQueueKey? FocusedQueueKey(MainWindow window, TaggingPage tagging)
    {
        if (window.FocusManager?.GetFocusedElement() is not Visual focused ||
            focused.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item ||
            !ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), tagging.ShownList)) return null;
        return (tagging.ShownList.ItemFromContainer(item) as TaggingQueueRow)?.Key;
    }

    private static void PressStampShortcut(TaggingPage tagging, MainWindow window)
    {
        tagging.FocusContent();
        Control source = (Control)window.FocusManager!.GetFocusedElement()!;
        KeyGesture gesture = CommandBindings.Gesture(TaggingPage.StampCommandId)!;
        Press(source, gesture.Key, gesture.KeyModifiers);
    }

    private static void PressSpace(Control control, KeyModifiers modifiers = KeyModifiers.None)
    {
        Press(control, Key.Space, modifiers);
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space, KeyModifiers = modifiers });
    }

    private static async Task SetThemeAsync(MainWindow window, string theme)
    {
        if (Config.LoadConfig().Theme != theme)
            window.FindControl<Button>("ThemeToggleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Styling.ThemeVariant variant = theme == "Light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        await Program.WaitUntilAsync(() => Config.LoadConfig().Theme == theme && Application.Current?.RequestedThemeVariant == variant);
    }

    private static async Task SettleAsync(MainWindow window)
    {
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
