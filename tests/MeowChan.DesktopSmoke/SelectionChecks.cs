using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using Pointer = Avalonia.Input.Pointer;

namespace MeowChan.DesktopSmoke;

internal static class SelectionChecks
{
    private static KeyModifiers CommandModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    internal static async Task RunAsync(MainWindow window)
    {
        Require(window.SessionHost.IsPaused, "Selection fixture must never start network work.");
        window.Width = 1280; window.Height = 900;
        for (int i = 1000; i < 1005; i++) await window.SessionHost.AddAsync("https://boards.4chan.org/g/thread/" + i);
        // The fullscreen probe just resized the native window. A valid row hit
        // can precede the configure/activation events that affect the first popup.
        await Program.WaitUntilAsync(() => window.IsActive && PresentationChecks.MatchesRequestedSize(window, 1280, 900)
            && window.UrlList.Count == 5 && window.VisibleThreads.Count == 5 && !window.SessionRowsApplying);
        DataGrid grid = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        Button inspectorRemove = window.FindControl<Button>("InspectorRemoveButton")!;
        Require(AutomationProperties.GetName(inspectorRemove) == "Stop watching", "The inspector does not name the watch action.");
        ThreadRow[] rows = window.UrlList.OrderBy(row => row.ThreadId).ToArray();
        await WaitRow(grid, rows[4]);
        await PressAsync(window, Row(grid, rows[0]));
        await PressAsync(window, Row(grid, rows[2]), CommandModifier);
        Require(grid.SelectedItems.Count == 2, "Command-click did not extend the native watch selection.");
        await PressAsync(window, Row(grid, rows[2]), right: true);
        Require(grid.SelectedItems.Count == 2, "Right-click collapsed the existing multiple selection.");
        Require(grid.ContextMenu!.IsOpen, "Right-click on a selected watch did not open its context menu.");
        MenuItem read = grid.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => item.Tag as string == "thread.read");
        Require(!read.IsEnabled, "Read posts must be disabled for multiple selected watches.");
        grid.ContextMenu.Close();
        await CheckReadHelpAsync(window, grid, expected: false);
        PressKey(grid, Key.Enter);
        await Task.Delay(80);
        Require(!window.FindControl<ContentControl>("ReaderHost")!.IsVisible, "Enter opened an ambiguous multiple-watch reader.");
        grid.ContextMenu!.Close();
        await Task.Delay(80);
        await CheckKeyboardContextAsync(grid, grid.ContextMenu);
        await CheckProjectedContextMenuAsync(window, grid, rows[0], rows[2]);
        await PressAsync(window, Row(grid, rows[4]), right: true);
        Require(grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItem, rows[4]), "Right-click unselected watch did not replace selection.");
        Require(grid.ContextMenu.IsOpen, "Right-click on an unselected watch did not open its context menu.");
        grid.ContextMenu.Close();
        await CheckReadHelpAsync(window, grid, expected: true);
        await Task.Delay(80);
        await Program.WaitUntilAsync(() => !window.SessionRowsApplying);
        Point blank = grid.TranslatePoint(new Point(20, grid.Bounds.Height - 24), window)!.Value;
        Require(window.InputHitTest(blank) is Visual emptyHit && emptyHit.GetSelfAndVisualAncestors().Contains(grid)
            && !emptyHit.GetSelfAndVisualAncestors().Any(visual => visual is DataGridRow or DataGridColumnHeader or ScrollBar),
            "The blank-space fixture did not hit the empty area of the watch grid.");
        PressAt(window, blank, KeyModifiers.None, right: true);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Require(grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItem, rows[4]),
            "Blank-space right-click changed the watch selection.");
        Require(!grid.ContextMenu.IsOpen, "Blank-space right-click opened a menu for the previously selected watch.");
        await PressAsync(window, Row(grid, rows[0]));
        await PressAsync(window, Row(grid, rows[3]), KeyModifiers.Shift);
        Require(grid.SelectedItems.Count == 4, "Shift-click did not select a contiguous native row range.");
        await PressAsync(window, Row(grid, rows[0]));
        PressKey(grid, Key.Down, KeyModifiers.Shift);
        Require(grid.SelectedItems.Count == 2, "Native Shift+Down did not extend a watch range.");
        PressKey(grid, Key.Down);
        Require(grid.SelectedItems.Count == 1, "Native Down did not move to one row.");
        ThreadRow selectedBeforeFocusMove = grid.SelectedItems.Cast<ThreadRow>().Single();
        ThreadRow[] currentOrder = grid.CollectionView.Cast<ThreadRow>().ToArray();
        ThreadRow focusedAfterMove = currentOrder[Array.IndexOf(currentOrder, selectedBeforeFocusMove) + 1];
        await PressAsync(window, Row(grid, focusedAfterMove), CommandModifier);
        await PressAsync(window, Row(grid, focusedAfterMove), CommandModifier);
        await Task.Delay(50);
        PressKey(grid, Key.Enter);
        await Program.WaitUntilAsync(() => window.FindControl<ContentControl>("ReaderHost")!.IsVisible
            && !window.ArchivePage.IsBusy && window.ArchivePage.CurrentThread?.Summary.Id == selectedBeforeFocusMove.Snapshot.Id);
        Require(grid.SelectedItems.Count == 1 && ReferenceEquals(grid.SelectedItems[0], selectedBeforeFocusMove),
            "Command-toggle/Enter did not retain and open the one selected watch.");
        Click(window.ArchivePage.FindControl<Button>("ArchiveCloseReader")!);
        await Program.WaitUntilAsync(() => !window.FindControl<ContentControl>("ReaderHost")!.IsVisible);
        PressKey(grid, Key.A, CommandModifier);
        Require(grid.SelectedItems.Count == 5, "List Select All did not select all watches.");
        long[] selectedIds = grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order().ToArray();
        Texts.SetLanguage("de");
        await Program.WaitUntilAsync(() => AutomationProperties.GetName(inspectorRemove) == "Beobachtung beenden (5)");
        await PresentationChecks.SwitchModeAsync(window, "Barebones");
        Require(grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order().SequenceEqual(selectedIds), "Language or mode lost selected watch identities.");
        window.Width = 640; window.Height = 480;
        await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - 640) < 1);
        await CheckHeader(window, "smoke-selection-header-640.png");
        await PresentationChecks.SwitchModeAsync(window, "Simple");
        window.Width = 760; window.Height = 600;
        await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - 760) < 1);
        await CheckHeader(window, "smoke-selection-header-760.png");
        window.Width = 1280; window.Height = 900;
        Texts.SetLanguage("en");
        await Task.Delay(80);

        TextBox input = window.FindControl<TextBox>("UrlInput")!;
        input.Text = "keep native input";
        PressKey(input, Key.Delete); PressKey(input, Key.E, CommandModifier); PressKey(input, Key.A, CommandModifier);
        Require(window.UrlList.Count == 5 && window.SelectedPage == MainWindow.WorkspacePage.Downloads,
            "Text input shortcut escaped to a list command.");
        PressKey(grid, Key.E, CommandModifier);
        ArchivePage page = window.ArchivePage;
        await Program.WaitUntilAsync(() => page.FindControl<Border>("ArchiveExportDialog")?.IsVisible == true && page.FindControl<Button>("ArchiveExportClose")!.IsEnabled);
        Require(window.SelectedPage == MainWindow.WorkspacePage.Archive && !window.FindControl<ContentControl>("ReaderHost")!.IsVisible,
            "Batch export did not display Archive without loading a reader.");
        Require(page.FindControl<TextBlock>("ArchiveExportSummary")!.Text!.Split('\n').Length == 6,
            "Batch export did not freeze all five resource IDs.");
        Click(page.FindControl<Button>("ArchiveExportClose")!);
        await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads);
        Require(grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order().SequenceEqual(selectedIds), "Export close lost the original watch set.");
        await Program.WaitUntilAsync(() => ReferenceEquals(window.FocusManager!.GetFocusedElement(), grid));

        // Enter has no unambiguous reader target while multiple watches are selected.
        PressKey(grid, Key.Enter);
        await Task.Delay(80);
        Require(!window.FindControl<ContentControl>("ReaderHost")!.IsVisible
            && grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order().SequenceEqual(selectedIds),
            "Enter opened an ambiguous multiple-watch reader or changed the selection.");
        // Navigation back from the export dialog can leave a native row frame in
        // flight even though the old selection is still painted.  Delete is a
        // list command, so wait for that frame to become authoritative before
        // injecting the key; otherwise the shell correctly ignores the command
        // as a stale-control action and this check waits on an impossible state.
        await Program.WaitUntilAsync(() => !window.SessionRowsApplying
            && grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order().SequenceEqual(selectedIds),
            () => $"rowsApplying={window.SessionRowsApplying}, urls={window.UrlList.Count}, selected="
                + string.Join(",", grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order()));
        grid.Focus();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Input);
        PressKey(grid, Key.Delete);
        await Program.WaitUntilAsync(() => window.UrlList.Count == 0,
            () => $"rowsApplying={window.SessionRowsApplying}, urls={window.UrlList.Count}, selected="
                + string.Join(",", grid.SelectedItems.Cast<ThreadRow>().Select(row => row.WatchId).Order()));
        await using (ArchiveReader reader = await window.SessionHost.OpenArchiveReaderAsync(CancellationToken.None))
            Require((await reader.SelectThreadIdsAsync(new ArchiveThreadQuery(), CancellationToken.None)).Count == 52,
                "Removing watches deleted archived posts.");
        Require(rows.All(row => File.Exists(Path.Combine(window.SessionHost.ProfileDirectory, "Delete media " + row.ThreadId, "reader.png"))),
            "Removing watches deleted local files.");
        Console.WriteLine("SMOKE selection watches: native Ctrl/Shift range+arrow, selected/unselected/blank right-click, EN/DE/modes, narrow logo, input shielding, frozen batch-export return, single-watch Enter, ambiguous multi-watch Enter blocked and non-destructive batch Delete passed.");

        SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Archive);
        await Program.WaitUntilAsync(() => !page.IsBusy && page.FindControl<DataGrid>("ArchiveThreadTable")!.ItemsSource.Cast<object>().Count() == 50);
        Click(page.FindControl<Button>("ArchiveLayoutTable")!);
        DataGrid table = page.FindControl<DataGrid>("ArchiveThreadTable")!;
        ArchiveThreadRow[] archived = table.ItemsSource.Cast<ArchiveThreadRow>().ToArray();
        await ArchiveCommandChecks.RunAsync(page, table);
        archived = table.ItemsSource.Cast<ArchiveThreadRow>().ToArray();
        await WaitRow(table, archived[3]);
        await Task.Delay(80);
        await PressAsync(window, Row(table, archived[0]));
        await Task.Delay(80);
        Require(table.IsEffectivelyVisible && !page.FindControl<Grid>("ArchiveReaderPane")!.IsEffectivelyVisible,
            "Selecting a narrow archive table row hid the list before an explicit reader action.");
        await CheckKeyboardContextAsync(table, table.ContextMenu!, singleArchiveSelection: true);
        await PressAsync(window, Row(table, archived[3]), KeyModifiers.Shift);
        Require(table.IsEffectivelyVisible && !page.FindControl<Grid>("ArchiveReaderPane")!.IsEffectivelyVisible,
            "Selecting a narrow archive table range hid the list before an explicit reader action.");
        Program.CaptureWindow(window, "smoke-selection-archive-range.png");
        Require(table.SelectedItems.Count == 4, "Archive native Shift range did not work.");
        await PressAsync(window, Row(table, archived[3]), right: true);
        Require(table.SelectedItems.Count == 4, "Archive selected right-click collapsed the set.");
        Require(table.ContextMenu!.IsOpen, "Archive table right-click did not open its context menu.");
        RequireArchiveMenuOrder(table.ContextMenu, single: false);
        table.ContextMenu!.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await CheckKeyboardContextAsync(table, table.ContextMenu, singleArchiveSelection: false);
        ResourceId[] archiveIds = table.SelectedItems.Cast<ArchiveThreadRow>().Select(row => row.Summary.Id).ToArray();
        Texts.SetLanguage("de"); await Task.Delay(80);
        Require(table.SelectedItems.Count == 4, "Archive language refresh collapsed the set.");
        Click(page.FindControl<Button>("ArchiveLayoutList")!);
        ListBox cards = page.FindControl<ListBox>("ArchiveThreads")!;
        Require(cards.SelectedItems!.Cast<ArchiveThreadRow>().Select(row => row.Summary.Id).ToHashSet().SetEquals(archiveIds), "Table-to-card selection lost resource IDs.");
        ResourceId firstCardId = archived[0].Summary.Id;
        ResourceId thirdCardId = archived[2].Summary.Id;
        string CardSelection() => string.Join(",", cards.SelectedItems!.Cast<ArchiveThreadRow>().Select(row => row.Summary.Id.Thread));
        await PressAsync(window, await CardForAsync(window, cards, firstCardId));
        await PressAsync(window, await CardForAsync(window, cards, thirdCardId), CommandModifier);
        if (cards.SelectedItems!.Count != 2)
        {
            Program.CaptureWindow(window, "smoke-selection-archive-command-click-failed.png");
            throw new InvalidOperationException("Archive cards Command-click did not preserve native multiple selection: count=" +
                cards.SelectedItems.Count + "; selected=" + CardSelection() + "; row contexts=" +
                firstCardId.Thread + "," + thirdCardId.Thread);
        }
        ListBoxItem thirdCard = await CardForAsync(window, cards, thirdCardId);
        await PressAsync(window, thirdCard, right: true);
        ContextMenu cardMenu = thirdCard.GetVisualDescendants().OfType<Control>()
            .Select(control => control.ContextMenu).First(menu => menu != null)!;
        Require(cards.SelectedItems.Count == 2 && cardMenu.IsOpen,
            "Archive card right-click changed the selected set or failed to open its attached menu.");
        RequireArchiveMenuOrder(cardMenu, single: false);
        cardMenu.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await PressAsync(window, await CardForAsync(window, cards, firstCardId));
        await PressAsync(window, await CardForAsync(window, cards, thirdCardId), KeyModifiers.Shift);
        Require(cards.SelectedItems!.Count == 3 && table.SelectedItems.Count == 3, "Archive card Shift range or table synchronization failed.");
        Click(page.FindControl<Button>("ArchiveLayoutTable")!);
        PressKey(table, Key.A, CommandModifier);
        Require(table.SelectedItems.Count == 50, "Archive Select All escaped the current page.");
        Button nextPage = page.FindControl<Button>("NextThreadsButton")!;
        await Program.WaitUntilAsync(() => !page.IsBusy && nextPage.IsEffectivelyEnabled);
        Click(nextPage);
        await Program.WaitUntilAsync(() => !page.IsBusy && table.ItemsSource.Cast<object>().Count() == 2);
        Require(table.SelectedItems.Count == 0 && cards.SelectedItems!.Count == 0, "Archive retained invisible IDs across paging.");
        PressKey(table, Key.Delete);
        Require(window.UrlList.Count == 0, "Archive Delete invented a watch target.");
        Texts.SetLanguage("en");
        Program.CaptureWindow(window, "smoke-selection-archive.png");
        await ArchiveDeletionChecks.RunAsync(window, table);
        Console.WriteLine("SMOKE selection archive: native range/right-click, stable EN/DE IDs, table/cards preservation, page-boundary pruning and absent-watch Delete guard passed.");
    }

    private static async Task CheckProjectedContextMenuAsync(MainWindow window, DataGrid grid, ThreadRow retained, ThreadRow clicked)
    {
        TextBox search = window.FindControl<TextBox>("DownloadSearchInput")!;
        TextBox url = window.FindControl<TextBox>("UrlInput")!;
        ContextMenu menu = grid.ContextMenu!;
        // Use the window's normal input callback to place the release on a specific dispatcher turn.
        var root = typeof(TopLevel).GetProperty("InputRoot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(window) as IInputRoot
            ?? throw new InvalidOperationException("The selection window has no input root.");
        var input = window.PlatformImpl?.Input ?? throw new InvalidOperationException("The selection window has no platform input callback.");
        using MouseDevice mouse = new();
        string? previousSearch = search.Text;
        int opened = 0, rightReleases = 0;
        void OnOpened(object? sender, EventArgs args) => opened++;
        void OnReleased(object? sender, PointerReleasedEventArgs args)
        {
            if (args.InitialPressMouseButton == MouseButton.Right) rightReleases++;
        }
        menu.Opened += OnOpened;
        grid.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            await CheckAsync(moveFocus: false);
            await CheckAsync(moveFocus: true);
            await CheckAsync(moveFocus: true, returnFocus: true);

            Require(grid.Focus(), "The Downloads grid could not receive the keyboard context gesture.");
            RawKeyboardInput.Press(window, Key.F10, RawInputModifiers.Shift);
            await Program.WaitUntilAsync(() => menu.IsOpen);
            Require(ReadEnabled() && SelectionIs(retained), "Shift+F10 did not open the menu for the surviving single selection.");
            Console.WriteLine("SMOKE selection projected context: unchanged focus, URL focus, return to cell, and Shift+F10 passed.");
        }
        finally
        {
            grid.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
            menu.Opened -= OnOpened;
            menu.Close();
            search.Text = previousSearch;
        }
        await SmokeDispatcher.SettleAsync();

        async Task CheckAsync(bool moveFocus, bool returnFocus = false)
        {
            await Program.WaitUntilAsync(() => window.IsActive && !window.SessionRowsApplying);
            await PressAsync(window, Row(grid, retained));
            await PressAsync(window, Row(grid, clicked), CommandModifier);
            Require(SelectionIs(retained, clicked), "The projected context fixture did not select both watches.");

            DataGridRow row = Row(grid, clicked);
            DataGridCell cell = row.GetVisualDescendants().OfType<DataGridCell>().First(candidate => candidate.Bounds.Width > 10);
            Point point = HitPoint(cell);
            int beforePress = opened;
            Pointer(RawPointerEventType.Move, point);
            Pointer(RawPointerEventType.RightButtonDown, point, RawInputModifiers.RightMouseButton);
            InputElement origin = window.FocusManager?.GetFocusedElement() as InputElement
                ?? throw new InvalidOperationException("The context press did not establish focus.");
            Require(grid.IsKeyboardFocusWithin && !window.SessionRowsApplying && SelectionIs(retained, clicked),
                "The context press did not reach the ready Downloads grid with its multiple selection.");
            // Change the next frame's selection while keeping the clicked watch in the results.
            if (moveFocus) grid.SelectedItems.Remove(clicked);
            search.Text = "/g/thread/";

            // The search refresh starts at Normal priority. The menu callback and then this probe
            // run at Background before the later row slices can complete the frame.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Require(window.SessionRowsApplying && opened == beforePress && !menu.IsOpen,
                    "The right press did not wait for an in-flight Downloads projection.");
                int beforeRelease = rightReleases;
                Pointer(RawPointerEventType.RightButtonUp, point);
                Require(rightReleases == beforeRelease + 1, "The right release did not route through the Downloads grid.");
                Require(opened == beforePress && !menu.IsOpen, "Right release opened the automatic context menu during projection.");
                Require(ReferenceEquals(origin, window.FocusManager?.GetFocusedElement()), "Right release changed focus during projection.");

                if (!moveFocus) return;
                Point urlPoint = HitPoint(url);
                Pointer(RawPointerEventType.LeftButtonDown, urlPoint, RawInputModifiers.LeftMouseButton);
                Pointer(RawPointerEventType.LeftButtonUp, urlPoint);
                Require(url.IsKeyboardFocusWithin && !grid.IsKeyboardFocusWithin, "The URL click did not move focus out of the Downloads grid.");
                if (returnFocus)
                    Require(origin.Focus(NavigationMethod.Tab) && ReferenceEquals(origin, window.FocusManager?.GetFocusedElement()),
                        "Focus did not return to the original Downloads control during projection.");
            }, DispatcherPriority.Background);

            await Program.WaitUntilAsync(() => !window.SessionRowsApplying);
            await SmokeDispatcher.SettleAsync();
            Require(grid.IsEffectivelyVisible && grid.ItemsSource.Cast<ThreadRow>().Contains(clicked),
                "The projection removed the clicked watch from the context fixture.");
            if (moveFocus)
            {
                Require(opened == beforePress && !menu.IsOpen && SelectionIs(retained),
                    $"A stale context press opened the menu or reselected the clicked watch after focus moved (returned={returnFocus}).");
            }
            else
            {
                await Program.WaitUntilAsync(() => menu.IsOpen);
                Require(opened == beforePress + 1 && SelectionIs(retained, clicked) && !ReadEnabled(),
                    "The projected context menu did not preserve the multiple selection and disable Read posts.");
                menu.Close();
            }

            search.Text = "";
            await SmokeDispatcher.SettleAsync();
            await Program.WaitUntilAsync(() => !window.SessionRowsApplying);
        }

        Point HitPoint(Control target)
        {
            Point? point = target.TranslatePoint(new Point(Math.Min(20, target.Bounds.Width / 2), target.Bounds.Height / 2), window);
            if (point is not Point hitPoint || window.InputHitTest(hitPoint) is not Visual hit
                || !hit.GetSelfAndVisualAncestors().Contains(target))
                throw new InvalidOperationException("The projected context fixture could not hit " + target.GetType().Name + ".");
            return hitPoint;
        }

        void Pointer(RawPointerEventType type, Point point, RawInputModifiers modifiers = RawInputModifiers.None) =>
            input(new RawPointerEventArgs(mouse, (ulong)Environment.TickCount64, root, type, point, modifiers));
        bool SelectionIs(params ThreadRow[] expected) => grid.SelectedItems.Cast<ThreadRow>().ToHashSet().SetEquals(expected);
        bool ReadEnabled() => menu.Items.OfType<MenuItem>().Single(item => item.Tag as string == "thread.read").IsEnabled;
    }

    private static async Task CheckHeader(MainWindow window, string image)
    {
        await Task.Delay(80); window.UpdateLayout();
        Image logo = window.FindControl<Image>("WorkspaceLogo")!;
        Require(logo.Source is Bitmap && logo.IsEffectivelyVisible && logo.Bounds.Width == 30 && logo.Bounds.Height == 30,
            "The compact header lost its theme-specific cat asset.");
        foreach (Control item in new Control[] { logo, window.FindControl<TextBlock>("WorkspaceVersion")!, window.FindControl<ComboBox>("WorkspaceModeComboBox")!, window.FindControl<MenuItem>("WorkspaceMenuItem")! })
        {
            Point? position = item.TranslatePoint(default, window);
            Require(position.HasValue && position.Value.X >= 0 && position.Value.X + item.Bounds.Width <= window.Bounds.Width + 1,
                "A narrow header/footer item was clipped: " + item.Name);
        }
        Program.CaptureWindow(window, image);
    }
    internal static Task WaitRow(DataGrid grid, object item) => Program.WaitUntilAsync(() => grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, item)));
    internal static DataGridRow Row(DataGrid grid, object item) => grid.GetVisualDescendants().OfType<DataGridRow>().First(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, item));
    private static bool CardPointerReady(MainWindow window, ListBoxItem row)
    {
        if (row.Bounds.Width <= 0 || row.Bounds.Height <= 0) return false;
        Point? point = row.TranslatePoint(CardSelectionPoint(row), window);
        return point.HasValue && window.InputHitTest(point.Value) is Visual hit
            && hit.GetSelfAndVisualAncestors().Contains(row)
            && !hit.GetSelfAndVisualAncestors().OfType<Button>().Any();
    }
    internal static async Task<ListBoxItem> CardForAsync(MainWindow window, ListBox cards, ResourceId id)
    {
        await Program.WaitUntilAsync(() => cards.IsEffectivelyVisible && cards.Bounds.Height > 0);
        ArchiveThreadRow item = cards.ItemsSource!.Cast<ArchiveThreadRow>().Single(row => row.Summary.Id == id);
        ListBoxItem? container = null;
        await Program.WaitUntilAsync(() =>
        {
            // A small viewport may virtualize one of the range endpoints.
            // Bring this exact item into view before injecting its native click.
            cards.ScrollIntoView(item);
            container = cards.GetVisualDescendants().OfType<ListBoxItem>().FirstOrDefault(row =>
                row.IsEffectivelyVisible && (row.DataContext as ArchiveThreadRow)?.Summary.Id == id
                && CardPointerReady(window, row));
            return container != null;
        });
        return container!;
    }
    private static Point CardSelectionPoint(ListBoxItem row) => new(
        Math.Min(Math.Max(112, row.Bounds.Width / 2), Math.Max(8, row.Bounds.Width - 8)), row.Bounds.Height / 2);
    private static void RequireArchiveMenuOrder(ContextMenu menu, bool single)
    {
        // Keep the existing ArchiveCommandChecks batch contract exact. Page-URL
        // text export accepts one thread, not a batch; validate its single-target
        // slot too instead of silently ignoring extra commands or sorting tags.
        // Fable §1 Z2 adds the third-party action directly after the source for these /g/ threads.
        var expected = new List<string>
        {
            "thread.favorite-toggle", "thread.read", "gallery.open", "thread.details", "thread.show-in-media", "post-bookmarks.open-manager", "export.open-html-dialog",
            "selection.copy-links", "location.open-folder", "location.open-source", "location.open-third-party-archive", "watch.check", "watch.retry-media",
            "rules.edit-scope", "watch.remove", "archive.delete-permanently"
        };
        // One thread only: thread tags and whole-thread media commands follow Show in Media; URL-text export follows HTML export.
        if (single)
        {
            expected.InsertRange(expected.IndexOf("thread.show-in-media") + 1, ["thread.tags", "thread.tag-media", "thread.stamp-media"]);
            expected.Insert(expected.IndexOf("export.open-html-dialog") + 1, "export.open-urltext-dialog");
        }
        string[] actual = menu.Items.OfType<MenuItem>().Where(item => item.Tag is string)
            .Select(item => AutomationProperties.GetAutomationId(item) ?? string.Empty).ToArray();
        Require(actual.SequenceEqual(expected),
            $"Archive {(single ? "single" : "batch")} context menu action order differs from the shared contract: "
            + string.Join(", ", actual) + "; expected: " + string.Join(", ", expected));
    }

    private static async Task CheckKeyboardContextAsync(Control list, ContextMenu menu, bool? singleArchiveSelection = null)
    {
        // Avalonia translates ContextMenu/Shift+F10 into a positionless request.
        // Inject that native routed request, rather than bypassing it with menu.Open().
        list.Focus();
        list.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await Program.WaitUntilAsync(() => menu.IsOpen);
        if (singleArchiveSelection is bool single) RequireArchiveMenuOrder(menu, single);
        menu.Close();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
    internal static async Task PressAsync(MainWindow window, Control row, KeyModifiers modifiers = KeyModifiers.None, bool right = false,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        Control target = row is DataGridRow ? row.GetVisualDescendants().OfType<DataGridCell>().First(cell => cell.Bounds.Width > 10) : row;
        Point point = default;
        try
        {
            await Program.WaitUntilAsync(() =>
            {
                // Native selection is intentionally fenced while a source/search frame is partial.
                if (window.SessionRowsApplying || target.Bounds.Width <= 0 || target.Bounds.Height <= 0) return false;
                Point? translated = target.TranslatePoint(target is ListBoxItem card ? CardSelectionPoint(card)
                    : new Point(Math.Min(20, target.Bounds.Width / 2), target.Bounds.Height / 2), window);
                if (!translated.HasValue) return false;
                point = translated.Value;
                return window.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(row);
            });
        }
        catch
        {
            Console.WriteLine($"SMOKE selection pointer blocked: row={row.GetType().Name}, point={point}, hit={window.InputHitTest(point)?.GetType().Name}; open context owners="
                + string.Join(",", window.GetVisualDescendants().OfType<Control>().Where(control => control.ContextMenu?.IsOpen == true).Select(control => control.Name ?? control.GetType().Name))
                + "; open submenus=" + string.Join(",", window.GetVisualDescendants().OfType<MenuItem>().Where(item => item.IsSubMenuOpen).Select(item => item.Name)));
            Program.CaptureWindow(window, "smoke-selection-pointer-blocked.png");
            throw;
        }
        PressAt(window, point, modifiers, right);
        // ContextRequested is intentionally opened on the next input turn so the
        // DataGrid has committed the pointer selection first. Wait for that
        // native popup instead of sampling immediately after the synthetic
        // release; this keeps the contract about the real menu, not a timing race.
        if (right && row.GetSelfAndVisualAncestors().OfType<DataGrid>().FirstOrDefault() is { } owner)
            await Program.WaitUntilAsync(() => owner.ContextMenu?.IsOpen == true,
                () => $"Grid={owner.Name}, item={row.DataContext}, point={point}, selected={owner.SelectedItems.Count}, "
                    + $"rowsApplying={window.SessionRowsApplying}, menuItems={owner.ContextMenu?.ItemCount}",
                callerFile: callerFile, callerLine: callerLine);
        // Complete queued native context-menu processing before the fixture closes
        // a menu or injects the next pointer action.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
    private static void PressAt(MainWindow window, Point point, KeyModifiers modifiers, bool right)
    {
        InputElement hit = window.InputHitTest(point) as InputElement ?? throw new InvalidOperationException("No native pointer target.");
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, window, point, 0,
            new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed), modifiers));
        hit.RaiseEvent(new PointerReleasedEventArgs(hit, pointer, window, point, 1,
            new PointerPointProperties(RawInputModifiers.None, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased), modifiers,
            right ? MouseButton.Right : MouseButton.Left));
        pointer.Capture(null);
    }
    private static void PressKey(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None)
    { control.Focus(); control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers }); }
    private static async Task CheckReadHelpAsync(MainWindow window, DataGrid grid, bool expected)
    {
        await Program.WaitUntilAsync(() => !window.SessionRowsApplying);
        PressKey(grid, Key.F1);
        await Program.WaitUntilAsync(() => MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) is { IsVisible: true });
        var help = MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window)!;
        string text = help.PlainText;
        Require(text.Contains(CommandCatalog.Label("thread.read"), StringComparison.Ordinal) == expected,
            $"Shortcut help advertised Read posts for an unavailable selection or hid it for one thread: expected={expected}, selected={grid.SelectedItems.Count}, applying={window.SessionRowsApplying}, text={text}.");
        help.RequestClose();
        await Program.WaitUntilAsync(() => MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(window) == null);
    }

    private static void Click(Control control) => SmokeActionClick.Execute(control);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
