using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    internal static bool IsNativeShortcutSource(object? source) => source is Visual visual && visual.GetSelfAndVisualAncestors()
        .Any(node => PointerFocusReclaim.IsTextInput(node) || node is SelectableTextBlock or Button or MenuItem or Slider or TabItem);

    // Keep row identities through the asynchronous batch; host admission still
    // checks the exact watch/generation rather than inferring it from a URL.
    partial void ApplyFrozenUserPriority(ThreadRow[] rows, bool high);
    partial void QueryUserPriorityAvailable(ref bool available);

    private bool UserPriorityAvailable()
    {
        bool available = false;
        QueryUserPriorityAvailable(ref available);
        return available;
    }

    private bool IsCurrentUserPriorityRow(ThreadRow row) =>
        _threadRows.TryGetValue(row.WatchId, out ThreadRow? current) && ReferenceEquals(row, current)
        && (_appliedThreadSearchReconciliation?.Includes(row) ?? false);

    private void AddUserPriorityMenus(ContextMenuBuilder menu, bool ready) =>
        AddUserPriorityMenus(menu, SelectedThreads(), ready,
            () => !RowCommandBusy && !_selectionCommandRunning && _restoreCompleted && UserPriorityAvailable(),
            IsCurrentUserPriorityRow, (rows, high) => ApplyFrozenUserPriority(rows, high));

    internal static bool IsUserPriorityTarget(ThreadRow row, bool high, Func<ThreadRow, bool> isCurrent)
        => isCurrent(row) && row.IsHighPriority != high;

    // The same menu composition is available without a native window or bitmap backend.
    internal static MenuItem[] CreateUserPriorityMenuItems(IEnumerable<ThreadRow> selection, bool ready,
        Func<bool> canExecute, Func<ThreadRow, bool> isCurrent, Action<ThreadRow[], bool> apply)
    {
        var menu = new ContextMenuBuilder();
        AddUserPriorityMenus(menu, selection, ready, canExecute, isCurrent, apply);
        return ContextMenuBuilder.BuildItems(menu.ToModel()).OfType<MenuItem>().ToArray();
    }

    private static void AddUserPriorityMenus(ContextMenuBuilder menu, IEnumerable<ThreadRow> selection, bool ready,
        Func<bool> canExecute, Func<ThreadRow, bool> isCurrent, Action<ThreadRow[], bool> apply)
    {
        ThreadRow[] frozen = selection.Where(isCurrent).DistinctBy(row => row.WatchId).ToArray();
        bool available = ready && canExecute();
        foreach (bool high in new[] { true, false })
        {
            ThreadRow[] affected = frozen.Where(row => row.IsHighPriority != high).ToArray();
            if (affected.Length == 0) continue;
            bool CanExecute() => available && canExecute() && affected.Any(row => IsUserPriorityTarget(row, high, isCurrent));
            string key = high ? "priority.menuHigh" : "priority.menuNormal";
            string label = Texts.T(key, affected.Length);
            menu.Item(key, label, () =>
            {
                if (!CanExecute()) return;
                // Never expand to a later selection, a newly eligible row, or a
                // replacement watch. State may have changed while the menu was open.
                ThreadRow[] targets = affected.Where(row => IsUserPriorityTarget(row, high, isCurrent)).ToArray();
                if (targets.Length > 0) apply(targets, high);
            }, availableWhen: CanExecute, icon: high ? "trending-up" : "trending-down");
        }
    }

    private long? _threadLeadId;
    private long? _boardLeadId;
    private bool _selectionCommandRunning;
    // Commands belong to the list itself. Editors, controls, popups and overlays
    // keep their native keys, including text selection and clipboard commands.
    internal static bool IsListCommandSource(object? source, Control list)
    {
        if (source is not Visual visual) return false;
        foreach (Visual node in visual.GetSelfAndVisualAncestors())
        {
            if (ReferenceEquals(node, list)) return true;
            if (PointerFocusReclaim.IsTextInput(node) || node is SelectableTextBlock or Button or MenuItem or Slider or TabItem
                or DataGridColumnHeader) return false;
        }
        return false;
    }

    private void InitializeSelectionCommands()
    {
        Deactivated += (_, _) => ++_downloadContextFocusRevision;
        foreach (string name in new[] { "ThreadsDataGrid", "BoardsDataGrid" })
        {
            DataGrid grid = this.FindControl<DataGrid>(name)!;
            grid.PropertyChanged += (_, args) =>
            {
                if (args.Property == IsKeyboardFocusWithinProperty && !grid.IsKeyboardFocusWithin)
                    ++_downloadContextFocusRevision;
            };
            grid.AddHandler(KeyDownEvent, OnDownloadListKeyDown, RoutingStrategies.Tunnel);
            grid.AddHandler(ContextRequestedEvent, OnDownloadContextRequested, RoutingStrategies.Tunnel);
            if (grid.ContextMenu is ContextMenu menu) menu.Opening += (_, args) =>
            {
                // Populate before the popup measures its first frame. Rebuilding in
                // Opened can leave the native host sized for an empty menu.
                BuildDownloadMenu(grid, menu);
                args.Cancel = menu.ItemCount == 0;
            };
            grid.CurrentCellChanged += (_, _) =>
            {
                if (grid.CollectionView?.CurrentItem is ThreadRow thread) _threadLeadId = thread.WatchId;
                if (grid.CollectionView?.CurrentItem is BoardRow board) _boardLeadId = board.WatchId;
            };
        }
        InitializeDownloadTypeAhead(); // audit V7 (MainWindow.MouseKeyboard.cs)
        InitializeDownloadMiddleClick(); // audit V5 (MainWindow.MouseKeyboard.cs)
        InitializeDownloadHeaderMenus(); // right-click on a column header (MainWindow.Columns.cs)
        if (_archivePage != null) AttachArchiveSelectionCommands();
    }

    private bool _archiveSelectionCommandsAttached;

    private void AttachArchiveSelectionCommands()
    {
        if (_archiveSelectionCommandsAttached || _archivePage == null) return;
        _archiveSelectionCommandsAttached = true;
        ArchivePage.RemoveSelectedWatches = RemoveArchiveWatchesAsync;
        ArchivePage.DeletePermanentlyRequested = DeleteArchivePermanentlyAsync;
        ArchivePage.CanRemoveWatch = id => !_sessionRowsApplying && _threadRows.Values.Any(row => row.Snapshot.Id == id);
        ArchivePage.CheckSelectedWatches = CheckArchiveWatchesAsync;
        // Which watches "Check now" / "Retry missing media" of the archive list (menu entries, F5 and Shift+F5) may act on: the Downloads page's own rules.
        // Without these two the list's check entries were disabled for every thread.
        ArchivePage.CanCheckWatch = id => ArchiveWatchRow(id) is { } row && _session.CanRequestCheck(new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId));
        ArchivePage.CanRetryWatch = id => ArchiveWatchRow(id)?.CanRetryMedia == true
            || !_sessionRowsApplying && FindCompletedTargetIntervention(ArchivePage.ArchiveUrlFor(id)) != null;
        ArchivePage.CopySelectedUrls = urls => CopyUrlsAsync(urls, ArchivePage.CaptureActionErrorReporter());
        ArchivePage.OpenThirdPartyArchive = target => OpenThirdPartyArchive(target, ArchivePage.CaptureActionErrorReporter());
        ArchivePage.SelectionLeadAction = (id, action) =>
        {
            if (_sessionRowsApplying) return;
            ThreadRow? row = _threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id);
            if (action == "browser") { OpenTarget(row?.Url ?? ArchivePage.ArchiveUrlFor(id), ArchivePage.CaptureActionErrorReporter()); return; }
            if (action == "folder") { OpenWatchFolders(id, row?.DownloadDirectory ?? ArchivePage.ArchiveDirectoryFor(id), ArchivePage.CaptureActionErrorReporter()); return; }
            if (action == "rules")
            {
                // From the large reader the page behind it is not reachable: leave it first, without going back to its origin.
                if (!_restoreCompleted || WorkspaceCommandBusy) return;
                if (_largeReaderOpen && _gallery == null) CloseLargeReader(restoreOrigin: false);
                if (NavigateWorkspace(WorkspacePage.Rules))
                    _rulesPage?.EditScope(Rules.MediaRuleScope.ForThread(id.Source, id.Board, id.Thread!));
            }
        };
        ArchivePage.ReadArtistOverview = token =>
        {
            EnsureMediaPage();
            return _mediaPage is { } page ? page.ReadArtistOverviewAsync(token)
                : Task.FromCanceled<IReadOnlyList<ArtistOverviewRow>>(new System.Threading.CancellationToken(true));
        };
        ArchivePage.ArtistFilterRequested = term =>
        {
            if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
            if (NavigateWorkspace(WorkspacePage.Media)) _mediaPage?.ShowArtistInMedia(term);
        };
        ArchivePage.ShowThreadInMediaRequested = ShowThreadInMedia; // QW-A #7: the archive list's and the reader's thread menus
        ArchivePage.ShowBoardInMediaRequested = ShowBoardInMedia;
        ArchivePage.BoardMediaMenu = BuildBoardMediaMenu;
        ArchivePage.ShowThreadsInMediaRequested = ShowThreadsInMedia; // several threads at once: a selection, or all results of the search
        ArchivePage.SelectionDetailsRequested = id =>
        {
            if (_sessionRowsApplying) return;
            ThreadRow? row = _threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id);
            if (row == null) return;
            // From the large reader (its "Thread" menu) the Downloads page behind it is not reachable: leave the reader first.
            if (_largeReaderOpen && _gallery == null && _restoreCompleted && !WorkspaceCommandBusy) CloseLargeReader(restoreOrigin: false);
            OpenDiagnosticWatch(new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId));
        };
    }

    private ThreadRow? ArchiveWatchRow(ResourceId id) =>
        _sessionRowsApplying ? null : _threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id);

    private DataGrid DownloadList(bool boards) => this.FindControl<DataGrid>(boards ? "BoardsDataGrid" : "ThreadsDataGrid")!;
    internal ThreadRow[] SelectedThreadsForTests() => SelectedThreads();
    private ThreadRow[] SelectedThreads() => _sessionRowsApplying ? Array.Empty<ThreadRow>() : DownloadList(false).SelectedItems.Cast<object>().OfType<ThreadRow>()
        .Where(row => _threadRows.TryGetValue(row.WatchId, out ThreadRow? current) && ReferenceEquals(row, current)
            && (_appliedThreadSearchReconciliation?.Includes(row) ?? false)).ToArray();
    private BoardRow[] SelectedBoards() => _sessionRowsApplying ? Array.Empty<BoardRow>() : DownloadList(true).SelectedItems.Cast<object>().OfType<BoardRow>()
        .Where(row => _boardRows.TryGetValue(row.WatchId, out BoardRow? current) && ReferenceEquals(row, current)
            && (_appliedBoardSearchReconciliation?.Includes(row) ?? false)).ToArray();
    private ThreadRow? LeadThread
    {
        get
        {
            ThreadRow[] selected = SelectedThreads();
            foreach (ThreadRow row in selected)
                if (row.WatchId == _threadLeadId) return row;
            return selected.FirstOrDefault();
        }
    }

    private BoardRow? LeadBoard
    {
        get
        {
            BoardRow[] selected = SelectedBoards();
            foreach (BoardRow row in selected)
                if (row.WatchId == _boardLeadId) return row;
            return selected.FirstOrDefault();
        }
    }

    /// <summary>The press landed on a column header of a downloads table (and on no row).</summary>
    internal static bool IsDownloadColumnHeaderSource(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().OfType<DataGridColumnHeader>().Any()
        && !visual.GetSelfAndVisualAncestors().OfType<DataGridRow>().Any();

    private long _downloadPointerGesture;
    private long _downloadContextFocusRevision;

    private void SelectDownloadContextRow(object? sender, PointerPressedEventArgs e)
    {
        long gesture = ++_downloadPointerGesture;
        if (_sessionRowsApplying) { e.Handled = true; return; }
        if (sender is not DataGrid grid) return;
        _downloadPointerContextHandled.Remove(grid);
        DataGridRow? hit = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
        object? item = hit?.DataContext;
        if (item is ThreadRow thread) _threadLeadId = thread.WatchId;
        if (item is BoardRow board) _boardLeadId = board.WatchId;
        if (!ContextClick.IsPress(e, grid) || MediaMenuPresenter.IsNativeTextSource(e.Source)) return;
        _downloadPointerContextHandled.Add(grid);
        if (IsDownloadColumnHeaderSource(e.Source))
        {
            // A column header is no empty area: its own menu (MainWindow.Columns.cs, registered after this handler) opens over the selection, which
            // stays. The release ContextRequested stays swallowed (the flag above), and the row menu of the table closes.
            grid.ContextMenu?.Close();
            return;
        }
        if (item == null)
        {
            grid.ContextMenu?.Close();
            e.Handled = true;
            return;
        }
        else
        {
            if (!grid.SelectedItems.Contains(item)) grid.SelectedItem = item;
            // DataGridRow itself is not focusable on every backend. Prefer the
            // clicked cell (or a visible cell for a row-sourced request), so the
            // handled press cannot strand keyboard input on the previous row.
            DataGridCell? cell = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<DataGridCell>().FirstOrDefault()
                ?? hit?.GetVisualDescendants().OfType<DataGridCell>().FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
            // Native DataGrid cells default to non-focusable too. Opt in only
            // the pointer target, not every cell through a shared style.
            if (cell != null) cell.Focusable = true;
            if (cell?.Focus(NavigationMethod.Pointer) != true && hit?.Focus() != true) grid.Focus();
            // The handler is registered in the tunnel phase. Avalonia's DataGrid applies the
            // selection in its later class/bubble handling, so composing the menu here reads
            // the previous selection and can disable the single-thread Read command. Open it
            // after the pointer route has finished, once SelectedItems and the
            // search reconciliation are authoritative. Background is deliberate:
            // DataGrid commits selection at Input and the row projection follows
            // it on the next UI turn.
            long focusRevision = _downloadContextFocusRevision;
            Dispatcher.UIThread.Post(async () => await OpenDownloadContextMenuAsync(grid, item, gesture, focusRevision),
                DispatcherPriority.Background);
        }
        e.Handled = true;
        RefreshWorkspace();
    }

    private async Task OpenDownloadContextMenuAsync(DataGrid grid, object contextItem, long gesture, long focusRevision)
    {
        // A projection may start after the press but before its deferred menu.
        // Leaving the grid or deactivating the window retires the request even if focus returns.
        bool IsCurrent() => gesture == _downloadPointerGesture && focusRevision == _downloadContextFocusRevision && !_isClosing;
        while (_sessionRowsApplying && IsCurrent())
            await AwaitSessionRowsAsync();
        if (!IsCurrent() || !grid.IsKeyboardFocusWithin || !grid.IsEffectivelyVisible || !grid.IsEffectivelyEnabled
            || grid.ItemsSource is not System.Collections.IEnumerable items || !items.Cast<object>().Contains(contextItem)) return;
        if (!grid.SelectedItems.Contains(contextItem))
        {
            // A right-click on an unselected row means “this row”; preserve an existing
            // multi-selection only when it already contains the pointer target.
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(contextItem);
        }
        if (grid.ContextMenu is not ContextMenu menu || grid.SelectedItems.Count == 0) return;
        // ContextMenu.Open(control) bypasses Opening in Avalonia 12.
        BuildDownloadMenu(grid, menu);
        if (menu.ItemCount > 0)
        {
            menu.Placement = PlacementMode.Pointer;
            menu.Open(grid);
        }
    }

    private readonly HashSet<Control> _downloadPointerContextHandled = new();

    private void OnDownloadContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is DataGrid emptyGrid && emptyGrid.SelectedItems.Count == 0)
        { e.Handled = true; return; }
        if (sender is Control list && e.TryGetPosition(list, out _)
            && _downloadPointerContextHandled.Remove(list))
            e.Handled = true;
        // Positionless keyboard requests keep Avalonia's native ContextMenu/Shift+F10 behavior.
    }

    /// <summary>
    /// <see cref="CommandBindings.Matches"/> in the Downloads context. The Downloads lists are no page with a <see cref="MeowChan.Desktop.Controls.KeyContextHost"/>:
    /// asked without a context, a default that a saved binding took away only in another context of the same command (a saved Archive command on F5 against
    /// "Check now", which also runs here) counts as yielded everywhere and went dead on these lists. The scope covers this one synchronous question, never an await.
    /// </summary>
    internal static bool DownloadsMatches(KeyEventArgs e, string id)
    {
        using var context = EffectiveShortcutBindings.EnterKeyContext("downloads");
        return CommandBindings.Matches(e, id);
    }

    private async void OnDownloadListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_sessionRowsApplying && sender is DataGrid sliceGrid && IsListCommandSource(e.Source, sliceGrid)
            && (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                || DownloadsMatches(e, "selection.select-all")))
        { e.Handled = true; return; }
        // Enter reads the selected thread. While rows or a row command are still at work it does nothing: left to the table, it would move
        // to the next row and drop a multiple selection.
        if (e.Key == Key.Enter && !e.Handled && (_sessionRowsApplying || RowCommandBusy || _selectionCommandRunning)
            && sender is DataGrid busyGrid && IsListCommandSource(e.Source, busyGrid))
        { e.Handled = true; return; }
        if (sender is not DataGrid grid || e.Handled || !IsListCommandSource(e.Source, grid)
            || _largeReaderOpen || (_gallery != null && !_gallerySuspended) || !IsEnabled
            || _selectedPage != WorkspacePage.Downloads || IsDownloadsWatcherTab || RowCommandBusy || _selectionCommandRunning) return;
        bool boards = ReferenceEquals(grid, DownloadList(true));
        bool contextKey;
        using (EffectiveShortcutBindings.EnterKeyContext("downloads")) contextKey = ContextClick.IsKey(e);
        if (contextKey)
        {
            e.Handled = true;
            object? target = ItemActivation.ContainerAt(e.Source, grid)?.DataContext;
            if (target is ThreadRow or BoardRow)
            {
                if (!grid.SelectedItems.Contains(target)) grid.SelectedItem = target;
                if (target is ThreadRow thread) _threadLeadId = thread.WatchId;
                else if (target is BoardRow board) _boardLeadId = board.WatchId;
            }
            if (grid.ContextMenu is ContextMenu menu && grid.SelectedItems.Count > 0)
            {
                BuildDownloadMenu(grid, menu);
                if (menu.ItemCount > 0)
                {
                    menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                    menu.Open(grid);
                }
                ContextClick.ConsumeOpeningKeyRelease(menu, e.Key);
            }
            return;
        }
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            // Native grid navigation handles range selection and moves CurrentItem.
            Dispatcher.UIThread.Post(() =>
            {
                if (grid.CollectionView?.CurrentItem is ThreadRow thread) _threadLeadId = thread.WatchId;
                if (grid.CollectionView?.CurrentItem is BoardRow board) _boardLeadId = board.WatchId;
                RefreshWorkspace();
            }, DispatcherPriority.Background);
            return;
        }
        KeyModifiers mods = e.KeyModifiers;
        if (DownloadsMatches(e, "selection.select-all"))
        {
            e.Handled = true; grid.SelectAll(); return;
        }
        if (DownloadsMatches(e, "selection.copy-links"))
        {
            if (HasVisibleShellDialog() || HasBlockingPageDecision()) return;
            string[] urls = boards ? SelectedBoards().Select(row => row.Url).ToArray() : SelectedThreads().Select(row => row.Url).ToArray();
            if (!urls.Any(url => !string.IsNullOrWhiteSpace(url))) return;
            e.Handled = true;
            await CopyUrlsAsync(urls);
            return;
        }
        if (DownloadsMatches(e, "export.open-html-dialog") && !boards)
        { e.Handled = true; await ExportDownloadSelectionAsync(grid); return; }
        if (DownloadsMatches(e, "watch.remove"))
        { e.Handled = true; await RemoveDownloadSelectionAsync(boards); return; }
        if (DownloadsMatches(e, "thread.details"))
        { e.Handled = true; if (GetWorkspaceSelection() != null) ToggleWorkspaceDetails(); return; }
        // Revision 19: "Show in Media" (Alt+M), like the thread menu entry: every selected thread (as one thread set when there are several);
        // boards have no media of their own.
        if (!boards && DownloadsMatches(e, "thread.show-in-media"))
        {
            e.Handled = true;
            if (LeadThread is ThreadRow row) ShowSelectedThreadsInMedia(SelectedThreads().Select(selected => selected.Snapshot.Id).ToArray(), row.Snapshot.Id, row.Title);
            return;
        }
        if (DownloadsMatches(e, "thread.read") || DownloadsMatches(e, "gallery.open"))
        {
            e.Handled = true;
            if (boards) OpenWorkspaceDetails();
            else if (LeadThread is ThreadRow row)
            {
                if (!DownloadsMatches(e, "thread.read") && DownloadsMatches(e, "gallery.open")) await OpenActions.RunAsync(() => OpenGalleryAsync(row.Snapshot.Id, origin: grid), "downloads.list.gallery");
                else if (SelectedThreads().Length == 1)
                    await OpenActions.RunAsync(() => OpenDownloadReaderAsync(row.Snapshot.Id, grid), "downloads.list.read");
            }
            return;
        }
        if (DownloadsMatches(e, "watch.check") || DownloadsMatches(e, "watch.retry-media"))
        { e.Handled = true; await CheckDownloadSelectionAsync(boards, DownloadsMatches(e, "watch.retry-media")); return; }
        if (boards && DownloadsMatches(e, "board.filters"))
        { e.Handled = true; if (LeadBoard is BoardRow row) await OpenBoardAdmissionAsync(row); return; }
        if (boards && DownloadsMatches(e, "board.browse-archive") && LeadBoard is { Url: var boardUrl }
            && _session.FindBoardArchive(boardUrl, fromBoard: true) is { } archive)
        { e.Handled = true; await OpenActions.RunAsync(() => OpenBoardArchiveAsync(archive, grid), "board.browse-archive"); return; }
        if (DownloadsMatches(e, "rules.edit-scope"))
        { e.Handled = true; OnEditSelectionRules(sender, new RoutedEventArgs()); return; }
        if (DownloadsMatches(e, "location.open-folder"))
        { e.Handled = true; if (boards) OnOpenBoardDirectoryClick(sender, new RoutedEventArgs()); else OnOpenThreadDirectoryClick(sender, new RoutedEventArgs()); return; }
        if (DownloadsMatches(e, "location.open-source"))
        { e.Handled = true; if (boards) OnOpenBoardInBrowserClick(sender, new RoutedEventArgs()); else OnOpenThreadInBrowserClick(sender, new RoutedEventArgs()); }
    }

    private async Task RunSelectionCommandAsync<T>(IReadOnlyList<T> frozen, Func<T, Task> command,
        Func<Exception, string>? describeFailure = null)
    {
        if (_selectionCommandRunning || _massRetryConfirming || !_restoreCompleted || RowCommandBusy || frozen.Count == 0) return;
        _selectionCommandRunning = true;
        var failures = new List<string>();
        try
        {
            foreach (T id in frozen)
            {
                // The next projection can start before the completed frame's waiter resumes.
                do
                {
                    await AwaitSessionRowsAsync();
                } while (_sessionRowsApplying && !_isClosing);
                if (_isClosing) return;
                try { await command(id); }
                catch (OperationCanceledException) when (describeFailure != null) { }
                catch (Exception error) { failures.Add(describeFailure?.Invoke(error) ?? error.Message); }
            }
            if (failures.Count > 0) ShowNotification(Texts.T("notification.error"),
                Texts.Count("selection.failed", frozen.Count, failures.Count, frozen.Count, string.Join("; ", failures.Distinct())), NotificationType.Error, context: string.Join(",", frozen), operation: "selection.command");
        }
        finally { _selectionCommandRunning = false; RefreshWorkspace(); }
    }

    private Task RemoveDownloadSelectionAsync(bool boards)
    {
        if (IsDownloadsWatcherTab) return Task.CompletedTask;
        long[] ids = boards ? SelectedBoards().Select(row => row.WatchId).ToArray() : SelectedThreads().Select(row => row.WatchId).ToArray();
        return RemoveWatchesWithUndoAsync(ids, boards, id => RemoveVisibleDownloadWatchAsync(id, boards));
    }

    // Removing a watch is deliberately light (no confirmation), so the way back is an undo toast. The
    // addresses are remembered before the removal; only watches that were really removed are offered.
    private async Task RemoveWatchesWithUndoAsync(IReadOnlyList<long> ids, bool boards, Func<long, Task<bool>> remove)
    {
        List<string> removed = new();
        int archiveRequestsStopped = 0;
        await RunSelectionCommandAsync(ids, async id =>
        {
            ThreadRow? thread = boards ? null : _threadRows.GetValueOrDefault(id);
            string? url = boards ? _boardRows.GetValueOrDefault(id)?.Url : thread?.Url;
            bool archiveOnce = thread?.Snapshot.Work?.ArchiveOnce == true;
            if (!await remove(id) || url == null) return;
            if (archiveOnce) archiveRequestsStopped++;
            else removed.Add(url);
        });
        if (_isClosing) return;
        if (removed.Count > 0) ShowWatchRemovedToast(new WatchRemovalUndo(removed, ReadmitRemovedWatchesAsync));
        if (archiveRequestsStopped > 0)
            ReportArchiveOnce("stopped", NotificationType.Success, archiveRequestsStopped);
    }

    // The undo is an action, not information (DL-03): it is offered whatever the popup settings say. Several watches removed at once
    // (selection, Ctrl+A, Delete) share one undo for all of them. The app has no key for it, so the toast button is the way.
    private void ShowWatchRemovedToast(WatchRemovalUndo undo) => ShowEssentialActionNotification(
        Texts.T("notification.session"), Texts.T("watch.removed", undo.Count), NotificationType.Information,
        new[] { new FeedbackToastAction(Texts.T("watch.undo"), () => UndoWatchRemovalAsync(undo), "rotate-ccw") }, operation: "watch.removed");

    private async Task UndoWatchRemovalAsync(WatchRemovalUndo undo)
    {
        WatchUndoOutcome outcome = await undo.RunAsync();
        if (_isClosing) return;
        switch (outcome)
        {
            case WatchUndoOutcome.Restored:
                ShowNotification(Texts.T("notification.session"), Texts.T("watch.undoDone", undo.Restored), NotificationType.Success, operation: "watch.undo");
                break;
            case WatchUndoOutcome.Partial:
                ShowNotification(Texts.T("notification.session"), Texts.T("watch.undoPartial", undo.Count - undo.Restored, undo.Count), NotificationType.Warning, operation: "watch.undo");
                break;
            default:
                ShowNotification(Texts.T("notification.session"), Texts.T("watch.undoUnavailable"), NotificationType.Warning, operation: "watch.undo");
                break;
        }
    }

    // The same admission as the Add row, so the result is the normal URL report. Null: it could not start.
    private async Task<int?> ReadmitRemovedWatchesAsync(string text)
    {
        if (!_restoreCompleted || _isClosing || _importing || WorkspaceCommandBusy) return null;
        _importing = true;
        _admissionIsUndo = true;
        try
        {
            UpdateInteractionState();
            await SubmitInputAsync(text);
            return _admissionResults.Count(item => item.Status is AdmissionStatus.Added or AdmissionStatus.AlreadyPresent);
        }
        finally { _admissionIsUndo = false; _importing = false; UpdateInteractionState(); }
    }

    private async Task<bool> RemoveVisibleDownloadWatchAsync(long id, bool boards)
    {
        if (_sessionRowsApplying) return false;
        // The caller freezes the selection before executing a batch. Do not re-check the live
        // selection here: removing the first row updates the grid and can clear/coerce the
        // remaining selected items while the frozen batch is still being processed.
        if (boards ? !_boardRows.ContainsKey(id) : !_threadRows.ContainsKey(id)) return false;
        await (boards ? _session.RemoveBoardAsync(id) : _session.RemoveThreadAsync(id));
        return true;
    }

    private bool IsCurrentDownloadTarget(DiagnosticTarget target) => target.Kind == DiagnosticTargetKind.Board
        ? SelectedBoards().Any(row => row.WatchId == target.WatchId)
        : SelectedThreads().Any(row => row.WatchId == target.WatchId);

    private Task CheckDownloadSelectionAsync(bool boards, bool retry)
    {
        if (IsDownloadsWatcherTab) return Task.CompletedTask;
        DiagnosticTarget[] targets = boards
            ? SelectedBoards().Where(row => _session.CanRequestCheck(new DiagnosticTarget(DiagnosticTargetKind.Board, row.WatchId)))
                .Select(row => new DiagnosticTarget(DiagnosticTargetKind.Board, row.WatchId)).ToArray()
            : SelectedThreads().Where(row => retry ? row.CanRetryMedia : _session.CanRequestCheck(new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId)))
                .Select(row => new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId)).ToArray();
        return RunCheckTargetsAsync(targets, retry, IsCurrentDownloadTarget);
    }

    private Task RunCheckTargetsAsync(DiagnosticTarget[] frozen, bool retry, Func<DiagnosticTarget, bool>? isCurrent = null) =>
        RunCheckTargetsCoreAsync(frozen, retry, isCurrent);

    private async Task<bool> RunCheckTargetsCoreAsync(DiagnosticTarget[] frozen, bool retry, Func<DiagnosticTarget, bool>? isCurrent = null)
    {
        if (_selectionCommandRunning || _massRetryConfirming || !_restoreCompleted || RowCommandBusy || frozen.Length == 0)
            return false;
        if (retry)
        {
            DiagnosticTarget[] eligible = frozen
                .Where(target => target.Kind == DiagnosticTargetKind.Thread && (isCurrent == null || isCurrent(target)))
                .ToArray();
            MassRetryPlan plan = MassRetryPlan.ForDownloads(
                eligible.Select(target => _threadRows.TryGetValue(target.WatchId, out ThreadRow? row) ? row.Snapshot.Work : null),
                _session.Projection.IsPaused, _config.BulkRetryConfirmTargets);
            if (plan.RequiresConfirmation)
            {
                _massRetryConfirming = true;
                bool confirmed;
                try { confirmed = await ConfirmMassRetryAsync(plan); }
                finally { _massRetryConfirming = false; }
                if (_isClosing) return false;
                if (!confirmed)
                {
                    ShowNotification(Texts.T("notification.session"), Texts.T("work.massRetry.canceled"),
                        NotificationType.Information, context: string.Join(",", eligible.Select(target => target.WatchId)),
                        operation: "selection.media-retry");
                    return false;
                }
                while (_sessionRowsApplying && !_isClosing) await AwaitSessionRowsAsync();
                if (_isClosing || _selectionCommandRunning || !_restoreCompleted || RowCommandBusy) return false;
            }
        }
        var responses = new List<(DiagnosticTarget Target, Interfaces.CheckRequestStatus Status)>();
        int acceptedMedia = 0;
        bool retried = false;
        // Taken before the retry so the numbers describe what the command was asked to touch, not what the queue looks like afterwards.
        DownloadScopeSummary scope = retry ? DownloadScopeSummary.Compute(frozen.Where(target => target.Kind == DiagnosticTargetKind.Thread)
            .Select(target => _threadRows.TryGetValue(target.WatchId, out ThreadRow? row) ? row.Snapshot.Work : null)) : default;
        await RunSelectionCommandAsync(frozen, async target =>
        {
            if (isCurrent != null && !isCurrent(target)) return;
            if (retry && target.Kind == DiagnosticTargetKind.Thread)
            { acceptedMedia += await RetryMissingMediaWithTargetConfirmationAsync(target.WatchId); retried = true; }
            else
            {
                Interfaces.CheckRequestStatus result = await _session.RequestCheckAsync(target);
                if (result is not (Interfaces.CheckRequestStatus.Scheduled or Interfaces.CheckRequestStatus.AlreadyScheduled))
                    throw new InvalidOperationException(CheckActionText.ForResult(result, target.Kind));
                responses.Add((target, result));
            }
        }, retry ? DescribeMediaRetryFailure : null);
        if (responses.Count > 0)
        {
            string text = CheckActionText.ForResult(responses[0].Status, responses[0].Target.Kind);
            if (frozen.Length > 1) text += " · " + responses.Count + "/" + frozen.Length;
            ShowNotification(Texts.T("notification.session"), text, NotificationType.Success, context: string.Join(",", frozen.Select(target => target.WatchId)), operation: "selection.check");
        }
        if (retried) ShowNotification(Texts.T("notification.session"), acceptedMedia == 0
            ? Texts.T(RetryNoneKey(frozen.Where(target => target.Kind == DiagnosticTargetKind.Thread).Select(target => target.WatchId)))
            : Texts.Count(_session.Projection.IsPaused ? "work.retryPaused" : "work.retryAccepted", acceptedMedia) + (frozen.Length > 1 ? " " + scope.Describe() : string.Empty),
            acceptedMedia == 0 ? NotificationType.Warning : NotificationType.Success,
            context: string.Join(",", frozen.Select(target => target.WatchId)), operation: "selection.media-retry");
        return true;
    }

    // The reason is read from the current row after the host declined, so the toast names what is true now.
    private string RetryNoneKey(IEnumerable<long> watchIds) => RetryNoneClassifier.KeyFor(RetryNoneClassifier.Combine(
        watchIds.Select(id => _threadRows.TryGetValue(id, out ThreadRow? row)
            ? RetryNoneClassifier.Classify(row.Snapshot.Work, watchExists: true)
            : RetryNoneReason.Removed)));

    private Task RemoveArchiveWatchesAsync(IReadOnlyList<ResourceId> ids)
    {
        long[] watchIds = ids.Select(id => _threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id)?.WatchId)
            .OfType<long>().Distinct().ToArray();
        return RemoveWatchesWithUndoAsync(watchIds, boards: false, async id => { await _session.RemoveThreadAsync(id); return true; });
    }
    private async Task CheckArchiveWatchesAsync(IReadOnlyList<ResourceId> ids, bool retry)
    {
        DiagnosticTarget[] targets = ids.Select(id => _threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id)?.WatchId)
            .OfType<long>().Distinct().Select(id => new DiagnosticTarget(DiagnosticTargetKind.Thread, id)).ToArray();
        string[] completed = retry ? ids.Where(id => ArchiveWatchRow(id) == null).Select(ArchivePage.ArchiveUrlFor)
            .Where(url => FindCompletedTargetIntervention(url) != null).Distinct().ToArray() : [];
        if (targets.Length > 0 && !await RunCheckTargetsCoreAsync(targets, retry)) return;
        foreach (string url in completed)
        {
            if (_isClosing || WorkspaceCommandBusy) return;
            await RetryCompletedTargetInterventionAsync(url);
        }
    }

    private async Task OpenDownloadReaderAsync(ResourceId id, Control? origin)
    {
        if (_sessionRowsApplying) return;
        // A row with nothing captured has no reader to open: Enter and a double click say why instead of showing an empty one (DL-01).
        if (ReportNothingCaptured(_threadRows.Values.FirstOrDefault(row => row.Snapshot.Id == id))) return;
        ResourceId[] scope = DownloadList(false).CollectionView.Cast<ThreadRow>().Where(row => !row.IsHistorical).Select(row => row.Snapshot.Id).ToArray();
        await ArchivePage.OpenReaderOnThreadAsync(id, () => OpenLargeReader(origin, scope));
    }

    private async Task ExportDownloadSelectionAsync(Control? origin)
    {
        ResourceId[] ids = SelectedThreads().Select(row => row.Snapshot.Id).Distinct().ToArray();
        if (ids.Length == 0 || RowCommandBusy) return;
        Action restore = CaptureDownloadSelectionOrigin(origin);
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        await ArchivePage.OpenExportForThreadsAsync(ids, origin, restore);
    }

    private Action CaptureDownloadSelectionOrigin(Control? origin)
    {
        long[] threads = SelectedThreads().Select(row => row.WatchId).ToArray();
        long[] boards = SelectedBoards().Select(row => row.WatchId).ToArray();
        long? threadLead = _threadLeadId, boardLead = _boardLeadId;
        int tab = DownloadsTabs.SelectedIndex;
        long filterRevision = _downloadFilterRevision;
        var scrolls = new[] { DownloadList(false), DownloadList(true) }.Select(grid => grid.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()).ToArray();
        Vector[] offsets = scrolls.Select(scroll => scroll?.Offset ?? default).ToArray();
        return () =>
        {
            if (_isClosing || !NavigateWorkspace(WorkspacePage.Downloads, activateArchive: false)) return;
            DownloadsTabs.SelectedIndex = tab;
            DownloadList(false).SelectedItems.Clear(); DownloadList(true).SelectedItems.Clear();
            foreach (long id in threads) if (_threadFilterExclusions.GetValueOrDefault(id) <= filterRevision && _threadRows.TryGetValue(id, out ThreadRow? row) && VisibleThreads.Contains(row)) DownloadList(false).SelectedItems.Add(row);
            foreach (long id in boards) if (_boardFilterExclusions.GetValueOrDefault(id) <= filterRevision && _boardRows.TryGetValue(id, out BoardRow? row) && VisibleBoards.Contains(row)) DownloadList(true).SelectedItems.Add(row);
            _threadLeadId = threadLead; _boardLeadId = boardLead;
            Dispatcher.UIThread.Post(() =>
            {
                for (int i = 0; i < scrolls.Length; ++i) if (scrolls[i] != null) scrolls[i]!.Offset = offsets[i];
                if (origin?.IsEffectivelyVisible == true) origin.Focus(); else DownloadList(tab == 1).Focus();
            }, DispatcherPriority.Loaded);
        };
    }
}
