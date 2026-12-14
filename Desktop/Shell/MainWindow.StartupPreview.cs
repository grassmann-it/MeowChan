using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private bool _startupPreviewShown;
    private bool _startupPreviewRetired;
    private bool _liveDownloadsDisplayed;
    private StartupPreviewSnapshot? _historicSource;
    private DownloadsWarmstartSnapshot? _downloadsWarmstart;
    private readonly Dictionary<BoardRow, DownloadsWarmstartRow> _cachedBoardRows = new();
    private readonly List<ThreadRow> _cachedThreadRows = new();
    private readonly Dictionary<DownloadsWarmstartKey, ThreadRow> _cachedThreadsByKey = new();
    private bool _warmstartSelectionLost;
    private bool _warmstartViewApplied;
    private bool _warmstartPromotionCompleted;
    private DownloadsWarmstartSelection? _promotionAnchor;
    private IEnumerator<Action>? _downloadsPromotion;
    private bool _rememberDownloadsViewPosted;

    private bool DownloadsWarmstartShown => _downloadsWarmstart != null;

    private void BindDownloadsWarmstart(DownloadsWarmstartSnapshot snapshot)
    {
        _downloadsWarmstart = snapshot;
        foreach (DownloadsWarmstartRow saved in snapshot.Threads)
        {
            ThreadRow row = ThreadRow.CreateWarmstart(saved);
            row.StatusColumnVisible = _statusColumnVisible;
            _cachedThreadsByKey.Add(saved.Key, row);
            _cachedThreadRows.Add(row);
        }
        foreach (DownloadsWarmstartRow saved in snapshot.Boards)
        {
            BoardSnapshot board = new(saved.Key.Id, saved.Key.Url, saved.Title, "", null, null);
            _cachedBoardRows.Add(new BoardRow(new(0, board, saved.SourceName, saved.BoardName)), saved);
        }
        // An input that arrived before the cache won belongs to the current invocation.
        if (_downloadSearchQueryRevision != 0 || DownloadsTabs.SelectedIndex != 0) return;
        DownloadsTabs.SelectedIndex = snapshot.View.Segment;
        _downloadStatusFilter = snapshot.View.Status;
        DownloadSearchInput.Text = snapshot.View.Filter;
        DataGrid grid = DownloadList(snapshot.View.Segment == 1);
        grid.Columns.FirstOrDefault(column => column.SortMemberPath == snapshot.View.SortMember)
            ?.Sort(snapshot.View.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        _promotionAnchor = snapshot.View.Anchor;
        _warmstartViewApplied = true;
    }

    private void RestoreCachedDownloadsSelection()
    {
        if (!_warmstartViewApplied || _downloadsWarmstart == null) return;
        _warmstartViewApplied = false;
        HashSet<DownloadsWarmstartSelection> selected = _downloadsWarmstart.View.Selected.ToHashSet();
        foreach (ThreadRow row in VisibleThreads)
            if (row.Warmstart is { } saved && selected.Contains(new(saved.Key, saved.WorkGeneration)))
                ThreadsDataGrid.SelectedItems.Add(row);
        foreach (BoardRow row in VisibleBoards)
            if (_cachedBoardRows.TryGetValue(row, out DownloadsWarmstartRow? saved)
                && selected.Contains(new(saved.Key, saved.WorkGeneration)))
                BoardsDataGrid.SelectedItems.Add(row);
        RestoreDownloadsAnchor();
    }

    private void RestoreDownloadsAnchor()
    {
        if (_promotionAnchor is not { } anchor) return;
        _promotionAnchor = null;
        DataGrid grid = DownloadList(anchor.Key.IsBoard);
        object? row = anchor.Key.IsBoard
            ? VisibleBoards.FirstOrDefault(item => KeyForBoardRow(item) == anchor)
            : VisibleThreads.FirstOrDefault(item => KeyForThreadRow(item) == anchor);
        if (row != null) grid.ScrollIntoView(row, null);
    }

    private static DownloadsWarmstartSelection KeyForThreadRow(ThreadRow row) =>
        new(new(row.Snapshot.Id, row.Url), row.WorkGeneration);

    private DownloadsWarmstartSelection KeyForBoardRow(BoardRow row) =>
        new(new(row.Snapshot.Id, row.Url), _cachedBoardRows.TryGetValue(row, out DownloadsWarmstartRow? saved)
            ? saved.WorkGeneration : _session.Projection.View.Boards.FirstOrDefault(entry => entry.WatchId == row.WatchId)?.WorkGeneration ?? 0);

    private static string WarmstartStatus(DownloadsWarmstartRow row) => row.Status is { } status
        ? Texts.T("shell.lastKnownStatus") + " · " + DownloadStatusFilterLabel(status) : Texts.T("shell.lastKnownStatus");

    private void RefreshWarmstartInspector()
    {
        if (!DownloadsWarmstartShown || _isClosing || IsDownloadsWatcherTab || !DownloadsDetailsVisible
            || _selectedPage != WorkspacePage.Downloads || _session.State != DesktopSessionState.Starting) return;
        object? selection = DownloadList(DownloadsTabs.SelectedIndex == 1).SelectedItem;
        DownloadsWarmstartRow? saved = selection switch
        {
            ThreadRow thread => thread.Warmstart,
            BoardRow board => _cachedBoardRows.GetValueOrDefault(board),
            _ => null
        };
        InspectorSelection.IsVisible = false;
        InspectorEmptyState.IsVisible = true;
        if (saved == null)
        {
            LocalizeInspectorEmptyState();
            return;
        }
        string media = saved.Key.IsBoard ? string.Empty : Environment.NewLine
            + Texts.T("progress.mediaOf", saved.CompletedMedia, saved.KnownMedia);
        InspectorEmptyState.Show(saved.SourceName + " · " + saved.BoardName + Environment.NewLine
            + WarmstartStatus(saved) + media + Environment.NewLine
            + DownloadsEarlyCatalog.T("snapshotStatus", TimestampText.Detail(saved.ConfirmedAtUtc)), title: saved.Title);
    }

    private void FilterWarmstartDownloads()
    {
        DownloadSearch.Query query = new(DownloadSearchText, _downloadStatusFilter);
        for (int i = VisibleThreads.Count - 1; i >= 0; i--)
            if (!query.Matches(VisibleThreads[i])) VisibleThreads.RemoveAt(i);
        HashSet<ThreadRow> shownThreads = VisibleThreads.ToHashSet();
        foreach (ThreadRow row in _cachedThreadRows)
            if (!shownThreads.Contains(row) && query.Matches(row)) VisibleThreads.Add(row);

        bool MatchesBoard(BoardRow row) => _cachedBoardRows.TryGetValue(row, out DownloadsWarmstartRow? saved)
            && (_downloadStatusFilter == DownloadStatusFilter.All || saved.Status == _downloadStatusFilter)
            && DownloadSearch.Matches(DownloadSearchText, saved.Title, saved.SourceName, saved.BoardName,
                saved.Key.Id.Board, saved.Key.Url, WarmstartStatus(saved));
        for (int i = VisibleBoards.Count - 1; i >= 0; i--)
            if (!MatchesBoard(VisibleBoards[i])) VisibleBoards.RemoveAt(i);
        HashSet<BoardRow> shownBoards = VisibleBoards.ToHashSet();
        foreach (BoardRow row in _cachedBoardRows.Keys)
            if (!shownBoards.Contains(row) && MatchesBoard(row)) VisibleBoards.Add(row);
        _appliedDownloadSearchRevision = _downloadSearchQueryRevision;
    }

    private bool StepPromoteDownloadsWarmstart(DesktopSessionProjection projection)
    {
        _downloadsPromotion ??= PromoteDownloadsWarmstart(projection).GetEnumerator();
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int count = 0; count < 64; count++)
        {
            if (!_downloadsPromotion.MoveNext())
            {
                _downloadsPromotion.Dispose();
                _downloadsPromotion = null;
                _cachedThreadRows.Clear();
                _cachedThreadsByKey.Clear();
                _cachedBoardRows.Clear();
                _session.RetireStartupDownloadsWarmstart(_downloadsWarmstart);
                _downloadsWarmstart = null;
                _warmstartPromotionCompleted = projection.View.State == DesktopSessionState.Ready && !projection.IsStale;
                return true;
            }
            _downloadsPromotion.Current();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(4)) break;
        }
        return false;
    }

    private DownloadsWarmstartSelection? DownloadsAnchor(bool boards) =>
        DownloadList(boards).GetVisualDescendants().OfType<DataGridRow>()
            .Where(row => row.IsVisible && row.DataContext != null).OrderBy(row => row.Index)
            .Select(row => row.DataContext switch
            {
                ThreadRow thread => KeyForThreadRow(thread),
                BoardRow board => KeyForBoardRow(board),
                _ => null
            }).FirstOrDefault();

    private void PostRememberDownloadsView()
    {
        if (_rememberDownloadsViewPosted || !_session.CanRememberDownloadsWarmstart) return;
        _rememberDownloadsViewPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rememberDownloadsViewPosted = false;
            RememberDownloadsView();
        }, DispatcherPriority.Background);
    }

    private void RememberDownloadsView(bool pageChanged = false)
    {
        if (!_workspaceInitialized || _isClosing || !_restoreCompleted || _sessionRowsApplying
            || DownloadsWarmstartShown || !_session.CanRememberDownloadsWarmstart
            || DownloadsTabs.SelectedIndex is < 0 or > 1) return;
        bool boards = DownloadsTabs.SelectedIndex == 1;
        DataGrid grid = DownloadList(boards);
        var sort = grid.CollectionView?.SortDescriptions.FirstOrDefault();
        var selected = ThreadsDataGrid.SelectedItems.OfType<ThreadRow>().Select(KeyForThreadRow)
            .Concat(BoardsDataGrid.SelectedItems.OfType<BoardRow>().Select(KeyForBoardRow))
            .Where(key => key.WorkGeneration > 0).ToImmutableArray();
        _session.RememberDownloadsWarmstartView(new(boards ? 1 : 0, DownloadSearchText, _downloadStatusFilter,
            sort?.PropertyPath, sort?.Direction == ListSortDirection.Descending, selected, DownloadsAnchor(boards)), pageChanged);
    }

    private IEnumerable<Action> PromoteDownloadsWarmstart(DesktopSessionProjection projection)
    {
        _promotionAnchor = DownloadsAnchor(DownloadsTabs.SelectedIndex == 1);
        bool ready = projection.View.State == DesktopSessionState.Ready && !projection.IsStale;
        var threadIndexes = ready ? UrlList.Select((row, index) => (row, index))
            .ToLookup(item => KeyForThreadRow(item.row).Key, item => item.index) : null;
        foreach (ThreadRow row in _cachedThreadRows)
        {
            yield return () =>
            {
                var matching = threadIndexes?[KeyForThreadRow(row).Key];
                if (matching != null && matching.Count() == 1)
                {
                    int index = matching.First();
                    ThreadRow live = UrlList[index];
                    if (ReferenceEquals(row, live)) return;
                    if (row.PromoteFromWarmstart(live))
                    {
                        UrlList[index] = row;
                        _threadRows[row.WatchId] = row;
                        live.Dispose();
                        return;
                    }
                }
                if (ThreadsDataGrid.SelectedItems.Contains(row))
                {
                    ThreadsDataGrid.SelectedItems.Remove(row);
                    _warmstartSelectionLost |= ready;
                }
                row.Dispose();
            };
        }
        var liveBoards = ready ? projection.View.Boards.ToLookup(DownloadsWarmstartSection.Key) : null;
        foreach ((BoardRow row, DownloadsWarmstartRow saved) in _cachedBoardRows)
        {
            yield return () =>
            {
                bool selected = BoardsDataGrid.SelectedItems.Contains(row);
                if (selected) BoardsDataGrid.SelectedItems.Remove(row);
                var matching = liveBoards?[saved.Key];
                DesktopBoardEntry? live = matching?.Count() == 1 ? matching.First() : null;
                if (saved.WorkGeneration > 0 && live != null && live.WorkGeneration == saved.WorkGeneration
                    && _boardRows.TryGetValue(live.WatchId, out BoardRow? replacement))
                {
                    if (selected)
                        _retainedBoardSelection = _retainedBoardSelection.Append(replacement).ToArray();
                    int index = VisibleBoards.IndexOf(row);
                    if (index >= 0) VisibleBoards[index] = replacement;
                }
                else if (selected) _warmstartSelectionLost |= ready;
                row.Dispose();
            };
        }
        yield return () =>
        {
            _retainedThreadSelection = ThreadsDataGrid.SelectedItems.OfType<ThreadRow>().Where(row => !row.IsHistorical).ToArray();
            _retainedThreadSet = new(_retainedThreadSelection);
            _retainedBoardSet = new(_retainedBoardSelection);
        };
    }
    // Display rows for the normal Downloads table until the first authoritative frame replaces them.
    internal ObservableCollection<ThreadRow> HistoricThreads { get; } = new();
    private void OnStartupPreviewChanged() => _sessionRefresh.RequestImmediate();
    // Raised off the UI thread by the host; only the archive read gate depends on it.
    private void OnCatalogReadableChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isClosing) return;
        UpdateInteractionState();
        RefreshStartupVerificationIndicator();
    }, DispatcherPriority.Background);

    private void RefreshStartupPreview()
    {
        Dispatcher.UIThread.VerifyAccess();
        StartupPreviewSnapshot? preview = _session.StartupPreview;
        DesktopSessionState state = _session.Projection.View.State;
        // A frame can leave live rows on the surface even before an authoritative Ready capture.
        if (!_sessionRowsApplying && !DownloadsWarmstartShown && !_startupPreviewShown
            && (VisibleThreads.Count > 0 || VisibleBoards.Count > 0))
            _liveDownloadsDisplayed = true;
        // A hit can arrive before the first live frame, even in Ready. While a row/search plan
        // owns the collections, leave the snapshot with the host for the frame-end refresh.
        bool warmstartWindow = !_sessionRowsApplying && !_liveDownloadsDisplayed
            && state is (DesktopSessionState.Starting or DesktopSessionState.Ready);
        if (_workspaceInitialized && !_isClosing && !_startupPreviewRetired && !DownloadsWarmstartShown
            && warmstartWindow && _session.StartupDownloadsWarmstart is { } downloads)
        {
            BindDownloadsWarmstart(downloads);
            FilterWarmstartDownloads();
            MeasureThreadStatusColumn();
            RestoreCachedDownloadsSelection();
            RecordWarmstartBound(DownloadsWarmstartSection.Name);
            _session.RecordDownloadsWarmstartBound(downloads.Threads.Length + downloads.Boards.Length);
            // Force a fresh Ready frame so promotion cannot be skipped as unchanged.
            if (state == DesktopSessionState.Ready) _appliedSessionProjection = null;
        }
        // Once the live list owns the surface, permanently close the warmstart window.
        if (_liveDownloadsDisplayed)
        {
            _startupPreviewRetired = true;
            if (!DownloadsWarmstartShown) _session.RetireStartupDownloadsWarmstart();
        }
        bool show = !DownloadsWarmstartShown && !_startupPreviewRetired && !_isClosing && preview is { Rows.Count: > 0 }
            && (state == DesktopSessionState.Starting
                || (state == DesktopSessionState.Ready && (!_restoreCompleted || _sessionRowsApplying)));
        DataGrid grid = ThreadsDataGrid;
        Border panel = StartupPreviewPanel;
        panel.IsVisible = !_isClosing && _warmstartSelectionLost;
        if (_warmstartSelectionLost)
        {
            StartupPreviewTitle.Text = DownloadsEarlyCatalog.T("gone");
        }
        if (show)
        {
            if (!ReferenceEquals(_historicSource, preview))
            {
                _historicSource = preview;
                foreach (ThreadRow stale in HistoricThreads) stale.Dispose();
                HistoricThreads.Clear();
                int index = 0;
                foreach (StartupPreviewRow cached in preview!.Rows.Where(row => !row.IsBoard))
                    HistoricThreads.Add(ThreadRow.CreateHistorical(cached, index++, preview.CapturedAtUtc));
            }
            if (!ReferenceEquals(grid.ItemsSource, HistoricThreads)) grid.ItemsSource = HistoricThreads;
        }
        else if (_startupPreviewShown)
        {
            grid.ItemsSource = VisibleThreads;
            foreach (ThreadRow stale in HistoricThreads) stale.Dispose();
            HistoricThreads.Clear();
            _historicSource = null;
        }
        _startupPreviewShown = show;
    }
}
