using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;

namespace MeowChan;

public partial class MainWindow
{
    internal Action<Uri>? ThirdPartyArchiveLauncherForTests { get; set; }

    /// <summary>The thread menu's entry that confirms the storage location for the selection (not a catalog command).</summary>
    internal const string StorageConfirmationMenuId = "storage.confirm";

    private void OpenThirdPartyArchive(Uri target, Action<string>? localError = null)
    {
        if (ThirdPartyArchiveLauncherForTests is { } launcher) launcher(target);
        else OpenTarget(target.AbsoluteUri, localError);
    }

    // A menu holds immutable identities and values, never the current mutable selection.
    private sealed record DownloadMenuTarget(bool Boards, ResourceId Lead, long LeadWatch, string Folder, string Url,
        long[] WatchIds, string[] Urls, ResourceId[] Threads, ResourceId[] Scope,
        DiagnosticTarget[] Checkable, DiagnosticTarget[] Retriable, BoardRow? Board);

    private DownloadMenuTarget? CaptureDownloadMenu(bool boards)
    {
        if (IsDownloadsWatcherTab) return null;
        DesktopSessionProjection projection = _session.Projection;
        bool CanCheck(DiagnosticTarget target) => DesktopSessionHost.CanRequestCheck(projection, target);
        if (boards)
        {
            BoardRow? lead = LeadBoard;
            if (lead == null) return null;
            BoardRow[] rows = SelectedBoards();
            return new(true, lead.Snapshot.Id, lead.WatchId, lead.DownloadDirectory, lead.Url,
                rows.Select(row => row.WatchId).ToArray(),
                rows.Select(row => row.Url).Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).ToArray(),
                Array.Empty<ResourceId>(), Array.Empty<ResourceId>(),
                rows.Select(row => new DiagnosticTarget(DiagnosticTargetKind.Board, row.WatchId)).Where(CanCheck).ToArray(),
                Array.Empty<DiagnosticTarget>(), lead);
        }
        else
        {
            ThreadRow? lead = LeadThread;
            if (lead == null) return null;
            ThreadRow[] rows = SelectedThreads();
            return new(false, lead.Snapshot.Id, lead.WatchId, lead.DownloadDirectory, lead.Url,
                rows.Select(row => row.WatchId).ToArray(),
                rows.Select(row => row.Url).Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).ToArray(),
                rows.Select(row => row.Snapshot.Id).ToArray(),
                DownloadList(false).CollectionView.Cast<ThreadRow>().Where(row => !row.IsHistorical).Select(row => row.Snapshot.Id).ToArray(),
                rows.Select(row => new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId)).Where(CanCheck).ToArray(),
                projection.IsStale || projection.View.State != DesktopSessionState.Ready
                    ? [] : rows.Where(row => DesktopSessionHost.HasRetriableMedia(row.Snapshot.Work))
                    .Select(row => new DiagnosticTarget(DiagnosticTargetKind.Thread, row.WatchId)).ToArray(), null);
        }
    }

    private void BuildDownloadMenu(DataGrid grid, ContextMenu menu)
    {
        DownloadMenuTarget? frozen = CaptureDownloadMenu(ReferenceEquals(grid, DownloadList(true)));
        if (frozen == null) { ContextMenuBuilder.Clear(menu); menu.Close(); return; }
        bool ready = _restoreCompleted && !RowCommandBusy && !_selectionCommandRunning;
        string Unavailable(string id) => Texts.T(!ready
            ? RowCommandBusy || _selectionCommandRunning ? "menu.unavailable.busy"
              : !_restoreCompleted ? "menu.unavailable.restoring" : "menu.unavailable.selection"
            : id switch
            {
                "thread.read" => frozen.Threads.Length == 1 ? "menu.unavailable.nothingCaptured" : "menu.unavailable.singleThread",
                "watch.check" => _session.Projection.IsPaused ? "check.paused" : "menu.unavailable.nothingToCheck",
                "watch.retry-media" => "menu.unavailable.nothingToRetry",
                _ => "menu.unavailable.selection"
            });
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("nav.downloads"));
        void Add(string id, Action action, bool available = true, int? count = null)
        {
            bool CanExecute() => ready && available && !RowCommandBusy && !_selectionCommandRunning;
            string label = count is { } number && number != 1 ? CommandCatalog.Label(id) + " (" + number + ")" : CommandCatalog.Label(id);
            string? Reason() => CanExecute() ? null : Unavailable(id);
            builder.Command(id, () =>
            {
                DownloadMenuTarget? current = RevalidateDownloadMenu(frozen);
                if (current == null) return;
                frozen = current;
                action();
            }, CanExecute(), Reason(), label, availableWhen: CanExecute, reasonWhen: Reason, keyContext: "downloads");
        }
        void AddCheck(string id, DiagnosticTarget[] targets, bool retry)
        {
            int selectionCount = frozen.WatchIds.Length;
            string Label() => selectionCount == 1 ? CommandCatalog.Label(id)
                : Texts.T("selection.actionSubset", CommandCatalog.Label(id), targets.Length, selectionCount);
            bool CanExecute() => ready && targets.Length > 0 && !RowCommandBusy && !_selectionCommandRunning && !_massRetryConfirming;
            string? Reason() => CanExecute() ? null : Unavailable(id);
            // The original eligible subset bounds the command. Recheck each member after the
            // projection settles, since an earlier request can change the later targets.
            bool IsExecutable(DiagnosticTarget target) => grid.IsEffectivelyVisible && IsCurrentDownloadTarget(target)
                && (retry ? _session.CanRetryMissingMedia(target.WatchId) : _session.CanRequestCheck(target));
            builder.Command(id, () => OpenActions.Start(() => RunCheckTargetsAsync(targets, retry, IsExecutable), id),
                CanExecute(), Reason(), availableWhen: CanExecute, reasonWhen: Reason, labelWhen: Label);
        }
        // Offered only while threads of the selection still wait for a confirmed download folder (a leftover of a moved or
        // migrated profile, not an everyday action); the "⋯" menu beside Add holds the entry for all waiting threads.
        void AddStorageConfirmation()
        {
            var waiting = StorageCandidates();
            int unconfirmed = frozen.Urls.Count(waiting.ContainsKey);
            if (unconfirmed == 0) return;
            int selectionCount = frozen.WatchIds.Length;
            string label = selectionCount == 1 ? Texts.T("work.confirmLocation")
                : Texts.T("selection.actionSubset", Texts.T("work.confirmLocation"), unconfirmed, selectionCount);
            bool CanExecute() => ready && !RowCommandBusy && !_selectionCommandRunning && !_confirmingStorage;
            string? Reason() => CanExecute() ? null : ready ? Texts.T("menu.unavailable.busy") : Unavailable(StorageConfirmationMenuId);
            builder.Item(StorageConfirmationMenuId, label, () =>
            {
                DownloadMenuTarget? current = RevalidateDownloadMenu(frozen);
                if (current == null) return;
                frozen = current;
                string[] urls = current.Urls;
                OpenActions.Start(() => ConfirmStorageAsync(urls), "downloads.confirmLocation");
            }, CanExecute(), Reason(), availableWhen: CanExecute, reasonWhen: Reason, icon: ConfirmStorageIcon,
                tooltip: Texts.T("work.adoptStorage"));
        }
        if (!frozen.Boards)
        {
            Add("thread.read", () => OpenActions.Start(() => OpenFrozenReaderAsync(frozen, grid), "downloads.menu.read"),
                frozen.Threads.Length == 1 && !NothingCaptured(LeadRowOf(frozen)));
            Add("gallery.open", () => OpenActions.Start(() => OpenGalleryAsync(frozen.Lead, origin: grid), "downloads.menu.gallery"));
        }
        Add("thread.details", () => OpenFrozenDetails(frozen));
        if (!frozen.Boards)
        {
            // A selection of several threads shows them all, as one thread set (QW-A #7 follow-up); one thread keeps its thread: chip.
            Add("thread.show-in-media", () => ShowSelectedThreadsInMedia(frozen.Threads, frozen.Lead,
                _threadRows.TryGetValue(frozen.LeadWatch, out ThreadRow? leadRow) ? leadRow.Title : null), count: frozen.Threads.Length);
        }
        if (frozen.Boards) Add("board.filters", async () => { if (frozen.Board != null) await OpenBoardAdmissionAsync(frozen.Board); });
        if (frozen.Boards && _session.FindBoardArchive(frozen.Url, fromBoard: true) is { } archive)
            Add("board.browse-archive", () => OpenActions.Start(() => OpenBoardArchiveAsync(archive, grid), "board.browse-archive"));
        builder.Section();
        if (!frozen.Boards) Add("export.open-html-dialog", async () => await ExportFrozenThreadsAsync(frozen.Threads, grid), count: frozen.Threads.Length);
        Add("selection.copy-links", async () => await CopyUrlsAsync(frozen.Urls), available: frozen.Urls.Length > 0, count: frozen.Urls.Length);
        Add("location.open-folder", () => OpenWatchFolders(frozen.Lead, frozen.Folder));
        Add("location.open-source", () => OpenTarget(frozen.Url));
        Uri? thirdPartyArchive = frozen.Boards ? null : ThirdPartyThreadArchiveMenu.Add(builder, frozen.Lead,
            target =>
            {
                if (RevalidateDownloadMenu(frozen) != null) OpenThirdPartyArchive(target);
            },
            () => ready && !RowCommandBusy && !_selectionCommandRunning);
        builder.Section();
        AddCheck("watch.check", frozen.Checkable, retry: false);
        if (!frozen.Boards)
        {
            AddCheck("watch.retry-media", frozen.Retriable, retry: true);
            AddStorageConfirmation();
        }
        if (!frozen.Boards) AddUserPriorityMenus(builder, ready);
        Add("rules.edit-scope", () => EditFrozenRules(frozen.Lead));
        builder.Section();
        Add("watch.remove", async () => await RemoveWatchesWithUndoAsync(frozen.WatchIds,
            frozen.Boards, id => RemoveVisibleDownloadWatchAsync(id, frozen.Boards)), count: frozen.WatchIds.Length);
        builder.Populate(menu);
        ThirdPartyThreadArchiveMenu.Present(menu, thirdPartyArchive);
        if (menu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "thread.details")) is { } details)
        {
            details.ToggleType = MenuItemToggleType.CheckBox;
            details.IsChecked = ShowsDownloadDetails(frozen);
            details.Classes.Add("menu-choice-icon");
        }
        foreach (MenuItem item in menu.Items.OfType<MenuItem>().Where(item => item.Tag is "priority.menuHigh" or "priority.menuNormal"))
            item.Icon = CommandBindings.Icon(Equals(item.Tag, "priority.menuHigh") ? "reader.previous-post" : "reader.next-post");
        Control[] rows = menu.Items.OfType<Control>().ToArray();
        ContextMenuBuilder.Clear(menu);
        menu.ItemsSource = MediaMenuBuilder.GroupRows(rows);
    }

    private DownloadMenuTarget? RevalidateDownloadMenu(DownloadMenuTarget frozen)
    {
        if (RowCommandBusy || IsDownloadsWatcherTab) return null;
        long[] selected = frozen.Boards ? SelectedBoards().Select(row => row.WatchId).ToArray()
            : SelectedThreads().Select(row => row.WatchId).ToArray();
        if (!selected.Contains(frozen.LeadWatch)) return null;
        long[] ids = frozen.WatchIds.Where(selected.Contains).ToArray();
        ResourceId[] threads = frozen.Threads.Where(id => SelectedThreads().Any(row => row.Snapshot.Id == id)).ToArray();
        string[] urls = (frozen.Boards
            ? SelectedBoards().Where(row => ids.Contains(row.WatchId)).Select(row => row.Url)
            : SelectedThreads().Where(row => ids.Contains(row.WatchId)).Select(row => row.Url))
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct(StringComparer.Ordinal)
            .Where(frozen.Urls.Contains)
            .ToArray();
        return frozen with { WatchIds = ids, Threads = threads, Urls = urls,
            Scope = frozen.Scope.Where(id => VisibleThreads.Any(row => row.Snapshot.Id == id)).ToArray() };
    }

    private async Task OpenFrozenReaderAsync(DownloadMenuTarget frozen, Control origin)
    {
        if (ReportNothingCaptured(LeadRowOf(frozen))) return;
        await ArchivePage.OpenReaderOnThreadAsync(frozen.Lead, () => OpenLargeReader(origin, frozen.Scope));
    }

    private bool ShowsDownloadDetails(DownloadMenuTarget target) =>
        InspectorSelection.IsEffectivelyVisible && (GetWorkspaceSelection() switch
        {
            BoardRow selected => target.Boards && selected.WatchId == target.LeadWatch,
            ThreadRow selected => !target.Boards && selected.WatchId == target.LeadWatch,
            _ => false
        });

    private void OpenFrozenDetails(DownloadMenuTarget frozen)
    {
        DataGrid grid = DownloadList(frozen.Boards);
        bool sameTarget = ShowsDownloadDetails(frozen);
        if (frozen.Boards && _boardRows.TryGetValue(frozen.LeadWatch, out BoardRow? board) && VisibleBoards.Contains(board))
        { _boardLeadId = board.WatchId; if (!grid.SelectedItems.Contains(board)) grid.SelectedItem = board; }
        else if (!frozen.Boards && _threadRows.TryGetValue(frozen.LeadWatch, out ThreadRow? thread) && VisibleThreads.Contains(thread))
        { _threadLeadId = thread.WatchId; if (!grid.SelectedItems.Contains(thread)) grid.SelectedItem = thread; }
        else return;
        if (sameTarget) ToggleWorkspaceDetails();
        else OpenWorkspaceDetails();
    }

    private void EditFrozenRules(ResourceId id)
    {
        if (!NavigateWorkspace(WorkspacePage.Rules)) return;
        _rulesPage?.EditScope(id.Thread == null ? Rules.MediaRuleScope.ForBoard(id.Source, id.Board)
            : Rules.MediaRuleScope.ForThread(id.Source, id.Board, id.Thread));
    }

    private async Task ExportFrozenThreadsAsync(ResourceId[] ids, Control? origin)
    {
        if (ids.Length == 0 || RowCommandBusy) return;
        Action restore = CaptureDownloadSelectionOrigin(origin);
        if (!NavigateWorkspace(WorkspacePage.Archive, activateArchive: false)) return;
        await ArchivePage.OpenExportForThreadsAsync(ids, origin, restore);
    }
}
