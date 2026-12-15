using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly HashSet<ResourceId> _archiveSelectionIds = new();
    private readonly HashSet<Control> _archivePointerContextHandled = new();
    private ResourceId? _archiveLeadId;
    internal Func<IReadOnlyList<ResourceId>, Task>? RemoveSelectedWatches { get; set; }
    // The existing shell wiring can still assign this callback while the old route is retired.
    internal Func<IReadOnlyList<ResourceId>, Control?, Task>? DeletePermanentlyRequested { get => null; set { } }
    internal Func<ResourceId, bool>? CanRemoveWatch { get; set; }
    internal Func<ResourceId, bool>? CanCheckWatch { get; set; }
    internal Func<ResourceId, bool>? CanRetryWatch { get; set; }
    private ArchiveThreadRow? _archiveCommandLead;
    internal Func<IReadOnlyList<ResourceId>, bool, Task>? CheckSelectedWatches { get; set; }
    internal Func<System.Collections.Generic.IEnumerable<string>, Task>? CopySelectedUrls { get; set; }
    internal Action<ResourceId>? SelectionDetailsRequested { get; set; }
    /// <summary>"Show in Media" of the archive list's and the reader's thread menus: the shell opens the Media page with the thread: chip (id, title).</summary>
    internal Action<ResourceId, string?>? ShowThreadInMediaRequested { get; set; }
    internal Action<ResourceId, string>? SelectionLeadAction { get; set; }

    private ArchiveThreadRow[] ArchiveVisibleRows => ArchiveThreadTable.ItemsSource?.Cast<ArchiveThreadRow>().ToArray() ?? Array.Empty<ArchiveThreadRow>();
    private Control ArchiveSelectionList => _threadTable ? ArchiveThreadTable : ArchiveThreads;
    private bool ThreadListAcceptsInput => !_largeReader || ArchiveListPane.IsEffectivelyVisible;
    private ArchiveThreadRow? ArchiveLead
    {
        get
        {
            ArchiveThreadRow[] rows = ArchiveVisibleRows;
            ResourceId? id = ResolveArchiveLeadId(rows.Select(row => row.Summary.Id), _archiveSelectionIds, _archiveLeadId);
            return id == null ? null : rows.FirstOrDefault(row => row.Summary.Id == id);
        }
    }
    internal static ResourceId? ResolveArchiveLeadId(IEnumerable<ResourceId> visible,
        IReadOnlySet<ResourceId> selected, ResourceId? preferred, ResourceId? current = null)
    {
        ResourceId[] rows = visible.ToArray();
        if (preferred != null && selected.Contains(preferred) && rows.Contains(preferred)) return preferred;
        if (current != null && selected.Contains(current) && rows.Contains(current)) return current;
        return rows.FirstOrDefault(selected.Contains);
    }
    internal string? ArchiveDirectoryFor(ResourceId id) => (_archiveCommandLead?.Summary.Id == id ? _archiveCommandLead : ArchiveVisibleRows.FirstOrDefault(row => row.Summary.Id == id))?.Summary.MediaDirectory;
    internal string ArchiveUrlFor(ResourceId id) => (_archiveCommandLead?.Summary.Id == id ? _archiveCommandLead : ArchiveVisibleRows.FirstOrDefault(row => row.Summary.Id == id))?.Summary.Url ?? string.Empty;
    private ResourceId[] FrozenArchiveSelection() => ArchiveVisibleRows.Where(row => _archiveSelectionIds.Contains(row.Summary.Id)).Select(row => row.Summary.Id).ToArray();

    private void InitializeArchiveSelection()
    {
        ArchiveSearchText.AddHandler(KeyDownEvent, OnArchiveSearchDown, RoutingStrategies.Tunnel);
        foreach (Control list in new Control[] { ArchiveThreads, ArchiveThreadTable })
        {
            list.AddHandler(KeyDownEvent, OnArchiveListKeyDown, RoutingStrategies.Tunnel);
            list.AddHandler(PointerPressedEvent, OnArchiveListPointerPressed, RoutingStrategies.Tunnel);
            list.AddHandler(ContextRequestedEvent, OnArchiveContextRequested, RoutingStrategies.Tunnel);
        }
        // A row button other than the media thumbnail opens the thread's context menu.
        ArchiveListPane.AddHandler(ContextRequestedEvent, OnThreadRowContextRequested, RoutingStrategies.Tunnel);
    }

    private void OnThreadRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _ended || e.Source is not Visual source) return;
        Visual[] path = source.GetSelfAndVisualAncestors().ToArray();
        Control? list = new Control[] { ArchiveThreads, ArchiveThreadTable }.FirstOrDefault(candidate => path.Contains(candidate));
        if (list == null || !IsRowButtonPath(path, list)) return;
        OnArchiveContextRequested(list, e);
    }

    /// <summary>
    /// Whether the source of a right-click is a button inside a thread row of <paramref name="list"/> (the row's thumbnail, its favourite star):
    /// such a click belongs to the row and opens the row's menu, as it does on the row's text. Text fields, selectors, the column headers and the
    /// scroll bars keep their own behaviour. <paramref name="selfAndAncestors"/> runs from the source up to the root.
    /// </summary>
    internal static bool IsRowButtonPath(IEnumerable<object?> selfAndAncestors, object list)
    {
        bool button = false, row = false;
        foreach (object? node in selfAndAncestors)
        {
            if (ReferenceEquals(node, list)) return button && row;
            if (node is Visual input && PointerFocusReclaim.IsTextInput(input) || node is SelectableTextBlock or Slider or MenuItem or TabItem
                or DataGridColumnHeader or Avalonia.Controls.Primitives.ScrollBar) return false;
            if (node is Button) button = true;
            if (node is DataGridRow or ListBoxItem) row = true;
        }
        return false;
    }

    /// <summary>Whether a request comes from a column header of a table (its own menu answers, not the rows' menu).</summary>
    internal static bool IsColumnHeaderPath(IEnumerable<object?> selfAndAncestors) => selfAndAncestors.Any(node => node is DataGridColumnHeader);

    // The identity set belongs to the current 50-row page. A refreshed/filter-
    // changed page prunes unavailable IDs rather than accumulating hidden targets.
    private void RestoreArchiveSelection(ArchiveThreadRow[] rows, ResourceId? preferred = null)
    {
        HashSet<ResourceId> visible = rows.Select(row => row.Summary.Id).ToHashSet();
        _archiveSelectionIds.IntersectWith(visible);
        if (_archiveSelectionIds.Count == 0 && preferred != null && visible.Contains(preferred)) _archiveSelectionIds.Add(preferred);
        _archiveLeadId = ResolveArchiveLeadId(rows.Select(row => row.Summary.Id), _archiveSelectionIds, _archiveLeadId);
        SynchronizeArchiveSelection(rows);
    }

    private void SynchronizeArchiveSelection(ArchiveThreadRow[] rows, object? source = null)
    {
        bool updating = _updatingList;
        _updatingList = true;
        try
        {
            ListBox cards = ArchiveThreads;
            DataGrid table = ArchiveThreadTable;
            if (!ReferenceEquals(source, cards)) cards.SelectedItems!.Clear();
            if (!ReferenceEquals(source, table))
            {
                // An unmeasured/hidden grid defers selection coercion. Clear the
                // cached item too, so adding that same row runs its setter again.
                table.SelectedItem = null;
                table.SelectedItems.Clear();
            }
            foreach (ArchiveThreadRow row in rows.Where(row => _archiveSelectionIds.Contains(row.Summary.Id)))
            {
                if (!ReferenceEquals(source, cards)) cards.SelectedItems!.Add(row);
                if (!ReferenceEquals(source, table)) table.SelectedItems.Add(row);
            }
        }
        finally { _updatingList = updating; }
        _contextThread = ArchiveLead;
        UpdateArchiveSelectionActions();
    }

    private async void ArchiveSelectionChanged(object? sender)
    {
        // Only the active view owns the selection. A hidden table can finish reconciling its
        // mirrored selection during layout, after the synchronous update guard has been released.
        if (!ReferenceEquals(sender, ArchiveSelectionList) || _updatingList || IsFilenameSearchOpen || _ended || !CanRead) return;
        IEnumerable<ArchiveThreadRow> selected = sender is DataGrid table ? table.SelectedItems.Cast<ArchiveThreadRow>()
            : (sender as ListBox ?? ArchiveThreads).SelectedItems!.Cast<ArchiveThreadRow>();
        _archiveSelectionIds.Clear();
        foreach (ArchiveThreadRow row in selected) _archiveSelectionIds.Add(row.Summary.Id);
        ArchiveThreadRow? current = sender is DataGrid grid ? grid.CollectionView?.CurrentItem as ArchiveThreadRow : (sender as ListBox ?? ArchiveThreads).SelectedItem as ArchiveThreadRow;
        _archiveLeadId = ResolveArchiveLeadId(ArchiveVisibleRows.Select(row => row.Summary.Id),
            _archiveSelectionIds, _archiveLeadId, current?.Summary.Id);
        ClearQuoteHistory();
        _selectedThread = ArchiveLead?.Summary.Id;
        _showReader = false;
        SynchronizeArchiveSelection(ArchiveVisibleRows, sender);
        if (_selectedThread == null)
        {
            ClearDeselectedArchiveThread();
            return;
        }
        UpdateLayoutMode(); UpdateActions();
        if (CanShowArchivePreviewBesideList && ArchiveLead is ArchiveThreadRow lead)
            await LoadThreadAsync(lead.Summary.Id);
    }

    private void ClearDeselectedArchiveThread()
    {
        ++_contentRequest;
        _contentCancellation?.Cancel();
        _busy = false;
        ClearArchiveThreadPresentation();
        UpdateActions();
    }

    // A successful saved-search commit clears the old reader without canceling
    // the list request that is publishing that commit.
    private void ClearArchiveThreadPresentation()
    {
        CancelMediaLoad();
        CancelPendingGalleryOpen();
        CancelReferences();
        ClosePreview();
        _mediaMenuPresenter.Invalidate();
        _ = ReleaseInlineVideos();
        CloseThreadFind();
        _thread = null;
        _selectedThread = null;
        _assets = Array.Empty<ArchiveAssetRow>();
        _retainedMediaPosition = null;
        _mediaReady.TrySetResult(_assets);
        _showReader = false;
        RenderThread();
        UpdateLayoutMode();
    }

    private void UpdateArchiveSelectionActions()
    {
        RefreshArchiveSelectionContext();
    }

    private void OnArchiveListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control list) return;
        bool rightButton = ContextClick.IsPress(e, list);
        if (rightButton && ReferenceEquals(list, ArchiveThreads) && e.Source is Visual preview
            && preview.FindAncestorOfType<ArchiveAttachmentView>(includeSelf: true) is { DataContext: ArchiveAttachmentRow { Compact: true } })
        {
            ContextClick.RequestOnMacControlPress(e, list);
            return;
        }
        if (!MainWindow.IsListCommandSource(e.Source, list)
            && !(rightButton && e.Source is Visual pressed && IsRowButtonPath(pressed.GetSelfAndVisualAncestors(), list))) return;
        _archivePointerContextHandled.Remove(list);
        Control? hit = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(control => control is DataGridRow or ListBoxItem);
        ArchiveThreadRow? row = hit?.DataContext as ArchiveThreadRow;
        if (row != null)
        {
            _archiveLeadId = row.Summary.Id;
            RefreshArchiveSelectionContext();
        }
        if (!rightButton)
        {
            if (row != null) Dispatcher.UIThread.Post(async () =>
            {
                if (!_ended && CanRead && CanShowArchivePreviewBesideList
                    && _archiveLeadId == row.Summary.Id && _archiveSelectionIds.Contains(row.Summary.Id)
                    && _selectedThread != row.Summary.Id)
                    await LoadThreadAsync(row.Summary.Id);
            }, DispatcherPriority.Background);
            return;
        }
        _archivePointerContextHandled.Add(list);
        if (row == null)
        {
            list.ContextMenu?.Close();
        }
        else
        {
            if (!_archiveSelectionIds.Contains(row.Summary.Id))
            { _archiveSelectionIds.Clear(); _archiveSelectionIds.Add(row.Summary.Id); }
            // A context request selects list targets while the Reader retains its loaded thread.
            SynchronizeArchiveSelection(ArchiveVisibleRows);
            // This press is handled here, so native ListBox/DataGrid focus will
            // not run. DataGridRow is not itself focusable: use its clicked cell.
            DataGridCell? cell = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridCell>().FirstOrDefault()
                ?? hit?.GetVisualDescendants().OfType<DataGridCell>().FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
            if (cell != null) cell.Focusable = true;
            if (cell?.Focus(NavigationMethod.Pointer) != true && hit?.Focus() != true) list.Focus();
            Control? owner = list.ContextMenu != null ? list : hit;
            if (owner != null) OpenArchiveSelectionMenu(owner, e.GetPosition(owner));
        }
        e.Handled = true;
    }

    private void OnArchiveContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control list) return;
        // A column header of the table has its own menu (fit, visibility, reset). Its handler is registered after this one on the same grid, and a
        // request this handler marks as handled never reaches it, so the header is answered here.
        if (sender is DataGrid grid && e.Source is Visual origin && IsColumnHeaderPath(origin.GetSelfAndVisualAncestors()))
        { OnArchiveHeaderContextRequested(grid, e); return; }
        if (e.TryGetPosition(list, out _))
        {
            // Pointer menus are opened explicitly only after resolving an actual row.
            _archivePointerContextHandled.Remove(list);
            e.Handled = true;
            return;
        }
        e.Handled = true;
        OpenArchiveKeyboardMenu(list);
    }

    private void OpenArchiveKeyboardMenu(Control list, Key? openingKey = null)
    {
        if (ArchiveLead is not ArchiveThreadRow lead) return;
        Control? leadRow = list.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control is DataGridRow or ListBoxItem
                && control.DataContext is ArchiveThreadRow row && row.Summary.Id == lead.Summary.Id);
        Control? owner = list.ContextMenu != null ? list : leadRow;
        if (owner == null) return;
        Point anchor = leadRow?.TranslatePoint(new Point(0, leadRow.Bounds.Height), owner) ?? default;
        OpenArchiveSelectionMenu(owner, anchor);
        if (openingKey is { } key) ContextClick.ConsumeOpeningKeyRelease(owner.ContextMenu, key);
    }

    private void OnArchiveSearchDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Down || e.KeyModifiers != KeyModifiers.None || ArchiveSearchText.IsComposing) return;
        e.Handled = SelectFirstArchiveResult();
    }

    private bool SelectFirstArchiveResult()
    {
        if (!ArchiveListAcceptsQuickInput() || !ArchiveSelectionList.IsEffectivelyVisible
            || ArchiveVisibleRows.FirstOrDefault() is not { } first) return false;
        if (_threadTable)
        {
            ArchiveThreadTable.SelectedItem = first;
            ArchiveThreadTable.ScrollIntoView(first, null);
            ArchiveThreadTable.Focus(NavigationMethod.Directional);
        }
        else
        {
            ArchiveThreads.SelectedIndex = 0;
            ArchiveThreads.ScrollIntoView(0);
            if (ArchiveThreads.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional) != true)
                ArchiveThreads.Focus(NavigationMethod.Directional);
        }
        return true;
    }

    private async void OnArchiveListKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control list || e.Handled || !MainWindow.IsListCommandSource(e.Source, list)
            || _ended || !_available || !ThreadListAcceptsInput || IsReaderDialogOpen) return;
        if (ContextClick.IsKey(e))
        {
            if (ItemActivation.ItemAt<ArchiveThreadRow>(e.Source, list) is { } row)
            {
                _archiveLeadId = row.Summary.Id;
                if (!_archiveSelectionIds.Contains(row.Summary.Id))
                {
                    _archiveSelectionIds.Clear();
                    _archiveSelectionIds.Add(row.Summary.Id);
                    SynchronizeArchiveSelection(ArchiveVisibleRows);
                }
                RefreshArchiveSelectionContext();
            }
            e.Handled = true;
            OpenArchiveKeyboardMenu(list, e.Key);
            return;
        }
        if (MatchesArchiveCommand(e, "input.focus-search"))
        { e.Handled = true; FocusArchiveTextSearch(); return; }
        // The list owns these navigation gestures. The generic command guard
        // deliberately leaves navigation keys to native lists, so resolve here
        // after the list-source/editor shielding above.
        bool previousPage = !ShortcutService.IsCapturing && ShortcutService.Current.Matches(e, "archive.previous-page");
        bool nextPage = !ShortcutService.IsCapturing && ShortcutService.Current.Matches(e, "archive.next-page");
        if (previousPage || nextPage)
        {
            e.Handled = true;
            Button pageButton = Control<Button>(previousPage ? "PreviousThreadsButton" : "NextThreadsButton");
            if (pageButton.IsEnabled)
            {
                if (previousPage) OnPreviousThreads(sender, e);
                else OnNextThreads(sender, e);
            }
            return;
        }
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && _archiveSelectionIds.Count == 0
            && SelectFirstArchiveResult())
        {
            e.Handled = true;
            return;
        }
        // In the strip the cards run sideways: Left and Right step like Up and Down in the list.
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
            || (_threadStripApplied && e.Key is Key.Left or Key.Right))
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (!IsThreadListVisible || IsFilenameSearchOpen) return;
                ArchiveThreadRow? row = list is DataGrid table ? table.CollectionView?.CurrentItem as ArchiveThreadRow
                    : (TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() as Control)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext as ArchiveThreadRow;
                if (row != null && _archiveSelectionIds.Contains(row.Summary.Id))
                {
                    _archiveLeadId = row.Summary.Id; _contextThread = row;
                    RefreshArchiveSelectionContext();
                    if (CanShowArchivePreviewBesideList &&
                        (_selectedThread != row.Summary.Id || (!_busy && _thread?.Summary.Id != row.Summary.Id)))
                        await LoadThreadAsync(row.Summary.Id);
                }
            }, DispatcherPriority.Background);
            return;
        }
        if (_busy) return;
        if (MatchesArchiveCommand(e, "archive.select-page"))
        {
            e.Handled = true;
            _archiveSelectionIds.Clear(); foreach (ArchiveThreadRow row in ArchiveVisibleRows) _archiveSelectionIds.Add(row.Summary.Id);
            _archiveLeadId ??= ArchiveVisibleRows.FirstOrDefault()?.Summary.Id;
            SynchronizeArchiveSelection(ArchiveVisibleRows); return;
        }
        if (MatchesArchiveCommand(e, "selection.copy-links"))
        { e.Handled = true; await CopyArchiveSelectionAsync(); return; }
        if (MatchesArchiveCommand(e, "export.open-html-dialog"))
        { e.Handled = true; ResourceId[] ids = FrozenArchiveSelection(); if (ids.Length > 0) await OpenExportForThreadsAsync(ids, list, offerResults: true); return; }
        if (MatchesArchiveCommand(e, "watch.remove"))
        { e.Handled = true; await RemoveArchiveSelectionAsync(); return; }
        if (MatchesArchiveCommand(e, "watch.check") || MatchesArchiveCommand(e, "watch.retry-media"))
        { e.Handled = true; if (CheckSelectedWatches != null) await CheckArchiveSelectionAsync(MatchesArchiveCommand(e, "watch.retry-media")); return; }
        if (MatchesArchiveCommand(e, "thread.details"))
        { e.Handled = true; if (ArchiveLead is ArchiveThreadRow row) await ShowArchiveDetailsAsync(row); return; }
        // Revision 19: "Show in Media" (Alt+M), like the menu entry: every selected thread (several open as one thread set on the Media page).
        if (MatchesArchiveCommand(e, "thread.show-in-media"))
        {
            e.Handled = true;
            if (ArchiveLead is ArchiveThreadRow row) ShowArchiveSelectionInMedia(FrozenArchiveSelection(), row);
            return;
        }
        if (MatchesArchiveCommand(e, "thread.read") || MatchesArchiveCommand(e, "gallery.open"))
        {
            e.Handled = true;
            if (ArchiveLead is not ArchiveThreadRow row) return;
            ResourceId id = row.Summary.Id;
            if (!MatchesArchiveCommand(e, "thread.read") && MatchesArchiveCommand(e, "gallery.open")) { if (OpenGallery is { } open) await OpenActions.RunAsync(() => open(id, null, list), "archive.list.gallery"); }
            else if (FrozenArchiveSelection().Length != 1) Message(Texts.T("archive.command.singleRead"));
            else await OpenActions.RunAsync(() => OpenReaderOnThreadAsync(id, () => OpenReaderRequested?.Invoke(list)), "archive.list.read");
            return;
        }
        string? action = MatchesArchiveCommand(e, "rules.edit-scope") ? "rules"
            : MatchesArchiveCommand(e, "location.open-folder") ? "folder"
            : MatchesArchiveCommand(e, "location.open-source") ? "browser" : null;
        if (action != null && ArchiveLead is ArchiveThreadRow lead)
        {
            e.Handled = true;
            if (action == "rules" && CanRemoveWatch?.Invoke(lead.Summary.Id) != true) Message(Texts.T("archive.command.noWatch"));
            else if (action == "folder" && string.IsNullOrWhiteSpace(lead.Summary.MediaDirectory)) Message(Texts.T("archive.command.noFolder"));
            else if (action == "browser" && string.IsNullOrWhiteSpace(lead.Summary.Url)) Message(Texts.T("archive.command.noSource"));
            else RunArchiveLeadAction(lead, action);
        }
    }

    private Task CopyArchiveSelectionAsync()
    {
        string[] urls = ArchiveVisibleRows.Where(row => _archiveSelectionIds.Contains(row.Summary.Id)).Select(row => row.Summary.Url).ToArray();
        return CopySelectedUrls?.Invoke(urls) ?? Task.CompletedTask;
    }
    private Task RemoveArchiveSelectionAsync()
    {
        ResourceId[] ids = FrozenArchiveSelection().Where(id => CanRemoveWatch?.Invoke(id) == true).ToArray();
        if (ids.Length > 0 && RemoveSelectedWatches != null) return RemoveSelectedWatches(ids);
        // The key says why nothing happened (the menu entry shows the same reason): an archived thread that is not on the watch list has nothing to remove.
        Message(Texts.T("archive.command.noWatch"));
        return Task.CompletedTask;
    }
}
