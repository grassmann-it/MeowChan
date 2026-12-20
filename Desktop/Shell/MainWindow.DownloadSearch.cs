using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    public ObservableCollection<ThreadRow> VisibleThreads { get; } = new();
    public ObservableCollection<BoardRow> VisibleBoards { get; } = new();
    private bool _refreshingDownloadSearch;
    private bool _steppingDownloadSearch;
    private bool _downloadSearchOpen;
    private DownloadStatusFilter _downloadStatusFilter = DownloadStatusFilter.All;
    private long _downloadSearchQueryRevision;
    private long _appliedDownloadSearchRevision = -1;
    private long _applyingDownloadSearchRevision;
    private DownloadSearch.Query? _applyingDownloadQuery;
    private DownloadSearchReconciliation<ThreadRow>? _threadSearchReconciliation;
    private DownloadSearchReconciliation<BoardRow>? _boardSearchReconciliation;
    private DownloadSearchReconciliation<ThreadRow>? _appliedThreadSearchReconciliation;
    private DownloadSearchReconciliation<BoardRow>? _appliedBoardSearchReconciliation;
    private HashSet<ThreadRow> _retainedThreadSet = new();
    private HashSet<BoardRow> _retainedBoardSet = new();
    private ThreadRow[] _retainedThreadSelection = Array.Empty<ThreadRow>();
    private BoardRow[] _retainedBoardSelection = Array.Empty<BoardRow>();
    private IEnumerator<Action>? _restoreDownloadSelection;
    private bool DownloadSearchNeedsReconciliation => _appliedDownloadSearchRevision != _downloadSearchQueryRevision;
    private long _downloadFilterRevision;
    private readonly Dictionary<long, long> _threadFilterExclusions = new();
    private readonly Dictionary<long, long> _boardFilterExclusions = new();
    public string DownloadSearchText => this.FindControl<TextBox>("DownloadSearchInput")?.Text ?? string.Empty;
    internal DownloadStatusFilter DownloadStatusFilter => _downloadStatusFilter;
    internal bool HasActiveDownloadFilter => !string.IsNullOrWhiteSpace(DownloadSearchText) || _downloadStatusFilter != DownloadStatusFilter.All;
    // This is the cardinality of the live filtered collections, never the historical cache.
    // Only publish it after an authoritative frame AND the current query have finished applying.
    private bool DownloadResultsCurrent => _restoreCompleted && !_isClosing && !_startupPreviewShown && !DownloadsWarmstartShown
        && !_sessionRowsApplying && !DownloadSearchNeedsReconciliation
        && _appliedSessionProjection?.View.State == DesktopSessionState.Ready
        && _session.Projection.View.State == DesktopSessionState.Ready;
    private string DownloadResultsPendingText => _isClosing ? Texts.T("shell.stopping")
        : _session.Projection.View.State switch
        {
            DesktopSessionState.RecoveryFailed => Texts.T("shell.recoveryFailed"),
            DesktopSessionState.Stopping or DesktopSessionState.Stopped => Texts.T("shell.stopping"),
            // A stored warmstart is still being read for an existing profile. Claiming a new
            // session here would be false; the rows appear as soon as the read resolves.
            _ when _session.StartupDownloadsWarmstartPending || DownloadsWarmstartShown || _startupPreviewShown => string.Empty,
            _ when _restoreCompleted => Texts.T("menu.unavailable.restoring"),
            _ => Texts.T("shell.starting")
        };
    public int VisibleResultCount => _workspaceInitialized && IsDownloadsWatcherTab ? _downloadsWatcherRows.Length
        : this.FindControl<TabControl>("DownloadsTabs")?.SelectedIndex == 1 ? VisibleBoards.Count : VisibleThreads.Count;
    public bool CanFocusDownloadSearch => _workspaceInitialized && _selectedPage == WorkspacePage.Downloads
        && !IsDownloadsWatcherTab && !_isClosing && IsEnabled && !_largeReaderOpen && (_gallery == null || _gallerySuspended);

    public void FocusDownloadSearch()
    {
        if (!CanFocusDownloadSearch) return;
        _downloadSearchOpen = true;
        RefreshDownloadSearchPresentation();
        TextBox input = DownloadSearchInput;
        input.Focus();
        input.SelectAll();
    }

    private void OnDownloadSearchClick(object? sender, RoutedEventArgs e) => ToggleDownloadSearch();

    private void ToggleDownloadSearch()
    {
        if (_downloadSearchOpen) CloseDownloadSearch();
        else FocusDownloadSearch();
    }

    private bool IsDownloadSearchSource(object? source) => CanFocusDownloadSearch && _downloadSearchOpen
        && source is Avalonia.Visual visual && visual.GetSelfAndVisualAncestors().Contains(DownloadSearchBar);

    private bool DownloadSearchIsComposing() => DownloadSearchInput is SearchBox { IsComposing: true };

    private void CloseDownloadSearch()
    {
        DownloadList(DownloadsTabs.SelectedIndex == 1).Focus();
        _downloadSearchOpen = false;
        RefreshDownloadSearchPresentation();
    }
    private void OnDownloadSearchClear(object? sender, RoutedEventArgs e)
    {
        // The clear button of a folded search disappears with the text it clears; the keyboard goes back to the search toggle.
        bool fromFoldedButton = !_downloadSearchOpen && DownloadSearchClear.IsKeyboardFocusWithin;
        DownloadSearchInput.Text = string.Empty;
        if (_downloadSearchOpen) DownloadSearchInput.Focus();
        else if (fromFoldedButton) DownloadSearchButton.Focus();
    }

    private void OnDownloadStatusFilterClick(object? sender, RoutedEventArgs e)
    {
        if (!_workspaceInitialized || sender is not RadioButton { Tag: DownloadStatusFilter selected }) return;
        if (_downloadStatusFilter != selected)
        {
            _downloadStatusFilter = selected;
            _downloadFilterRevision++;
            _downloadSearchQueryRevision++;
            if (DownloadsWarmstartShown && _session.State == DesktopSessionState.Starting) FilterWarmstartDownloads();
            RefreshDownloadSearchPresentation();
            RememberDownloadsView();
            _sessionRefresh.RequestImmediate();
        }
        DownloadFilterButton.Flyout?.Hide();
    }

    private static string DownloadStatusFilterLabel(DownloadStatusFilter filter) =>
        Texts.T("downloads.statusFilter." + filter.ToString().ToLowerInvariant());

    private void OnDownloadSearchEmptyAction(object? sender, RoutedEventArgs e)
    {
        if (!CanFocusDownloadSearch || !DownloadResultsCurrent || VisibleResultCount != 0
            || !HasActiveDownloadFilter) return;

        bool boards = DownloadsTabs.SelectedIndex == 1;
        if ((boards ? VisibleThreads.Count : VisibleBoards.Count) > 0)
        {
            DownloadsTabs.SelectedIndex = boards ? 0 : 1;
            if (!DownloadList(!boards).Focus() && (!string.IsNullOrWhiteSpace(DownloadSearchText) || _downloadSearchOpen))
                FocusDownloadSearch();
        }
        else
        {
            bool hadText = !string.IsNullOrWhiteSpace(DownloadSearchText);
            if (_downloadStatusFilter != DownloadStatusFilter.All)
            {
                _downloadStatusFilter = DownloadStatusFilter.All;
                _downloadFilterRevision++;
                _downloadSearchQueryRevision++;
            }
            if (hadText)
            {
                FocusDownloadSearch();
                OnDownloadSearchClear(sender, e);
            }
            else
            {
                RefreshDownloadSearchPresentation();
                _sessionRefresh.RequestImmediate();
                if (!DownloadList(boards).Focus()) DownloadFilterButton.Focus();
            }
        }
    }

    private void OnDownloadSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_workspaceInitialized) return;
        _downloadFilterRevision++;
        _downloadSearchQueryRevision++;
        if (DownloadsWarmstartShown && _session.State == DesktopSessionState.Starting) FilterWarmstartDownloads();
        RefreshDownloadSearchPresentation();
        RememberDownloadsView();
        _sessionRefresh.RequestImmediate();
    }

    private void CaptureDownloadSearchInput()
    {
        _applyingDownloadSearchRevision = _downloadSearchQueryRevision;
        _applyingDownloadQuery = new DownloadSearch.Query(DownloadSearchText, _downloadStatusFilter);
        _retainedThreadSelection = DownloadList(false).SelectedItems.OfType<ThreadRow>().Where(row => !row.IsHistorical).ToArray();
        _retainedBoardSelection = DownloadList(true).SelectedItems.OfType<BoardRow>()
            .Where(row => !_cachedBoardRows.ContainsKey(row)).ToArray();
        _retainedThreadSet = new(_retainedThreadSelection);
        _retainedBoardSet = new(_retainedBoardSelection);
        _threadSearchReconciliation = null; _boardSearchReconciliation = null;
        _restoreDownloadSelection?.Dispose(); _restoreDownloadSelection = null;
        _refreshingDownloadSearch = true;
        if (_appliedSessionProjection?.View.State != DesktopSessionState.Ready)
            RefreshDownloadSearchPresentation();
    }

    private void BeginDownloadSearch(DesktopSessionProjection projection)
    {
        if (_threadSearchReconciliation != null) return;
        DownloadSearch.Query literal = _applyingDownloadQuery!.Value;
        _threadSearchReconciliation = new(UrlList, VisibleThreads, row => literal.Matches(row), row =>
        {
            DownloadList(false).SelectedItems.Remove(row);
            if (_threadRows.ContainsKey(row.WatchId)) _threadFilterExclusions[row.WatchId] = ++_downloadFilterRevision;
            else _threadFilterExclusions.Remove(row.WatchId);
        }, projection.Epoch, _applyingDownloadSearchRevision);
        _boardSearchReconciliation = new(BoardsList, VisibleBoards, row => literal.Matches(row), row =>
        {
            DownloadList(true).SelectedItems.Remove(row);
            if (_boardRows.ContainsKey(row.WatchId)) _boardFilterExclusions[row.WatchId] = ++_downloadFilterRevision;
            else _boardFilterExclusions.Remove(row.WatchId);
        }, projection.Epoch, _applyingDownloadSearchRevision);
    }

    // Source rows stay frozen until filtering, reorder and selection repair all complete. Each dispatcher
    // callback advances only one plan. The current literal query never changes under an in-flight plan.
    private bool StepDownloadSearch(DesktopSessionProjection projection)
    {
        _steppingDownloadSearch = true;
        try { return StepDownloadSearchCore(projection); }
        finally { _steppingDownloadSearch = false; }
    }

    private bool StepDownloadSearchCore(DesktopSessionProjection projection)
    {
        if (DownloadsWarmstartShown && (projection.View.State == DesktopSessionState.Starting
            || projection.View.State == DesktopSessionState.Ready && projection.IsStale))
        {
            _appliedDownloadSearchRevision = _applyingDownloadSearchRevision;
            _refreshingDownloadSearch = false;
            return true;
        }
        BeginDownloadSearch(projection);
        if (!_threadSearchReconciliation!.IsCompleted)
        {
            _threadSearchReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); return false;
        }
        if (!_boardSearchReconciliation!.IsCompleted)
        {
            _boardSearchReconciliation.Step(64, TimeSpan.FromMilliseconds(4)); return false;
        }
        _restoreDownloadSelection ??= RestoreDownloadSelection().GetEnumerator();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int count = 0; count < 64; count++)
        {
            if (!_restoreDownloadSelection.MoveNext())
            {
                _restoreDownloadSelection.Dispose(); _restoreDownloadSelection = null;
                _appliedDownloadSearchRevision = _applyingDownloadSearchRevision;
                _refreshingDownloadSearch = false;
                _retainedThreadSelection = Array.Empty<ThreadRow>(); _retainedBoardSelection = Array.Empty<BoardRow>();
                _applyingDownloadQuery = null;
                _appliedThreadSearchReconciliation = _threadSearchReconciliation;
                _appliedBoardSearchReconciliation = _boardSearchReconciliation;
                _threadSearchReconciliation = null; _boardSearchReconciliation = null;
                RestoreDownloadsAnchor();
                return true;
            }
            _restoreDownloadSelection.Current();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(4)) break;
        }
        return false;
    }

    private IEnumerable<Action> RestoreDownloadSelection()
    {
        DataGrid threads = DownloadList(false), boards = DownloadList(true);
        // Visit even no-op selections through the slice budget. The helpers already own O(1) inclusion sets.
        foreach (ThreadRow row in threads.SelectedItems.OfType<ThreadRow>().ToArray())
            yield return () => { if (!_retainedThreadSet.Contains(row) || !_threadSearchReconciliation!.Includes(row)) threads.SelectedItems.Remove(row); };
        foreach (BoardRow row in boards.SelectedItems.OfType<BoardRow>().ToArray())
            yield return () => { if (!_retainedBoardSet.Contains(row) || !_boardSearchReconciliation!.Includes(row)) boards.SelectedItems.Remove(row); };
        foreach (ThreadRow row in _retainedThreadSelection)
            yield return () => { if (_threadSearchReconciliation!.Includes(row) && !threads.SelectedItems.Contains(row)) threads.SelectedItems.Add(row); };
        foreach (BoardRow row in _retainedBoardSelection)
            yield return () => { if (_boardSearchReconciliation!.Includes(row) && !boards.SelectedItems.Contains(row)) boards.SelectedItems.Add(row); };
    }

    private void OnWorkspaceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DownloadsWarmstartShown && _session.State == DesktopSessionState.Starting)
        {
            RefreshWarmstartInspector();
            return;
        }
        if (!_refreshingDownloadSearch)
        {
            if (e.AddedItems.Count > 0) _warmstartSelectionLost = false;
            RememberDownloadsView();
            RefreshWorkspace();
            return;
        }
        if (!_sessionRowsApplying || _steppingDownloadSearch || !ReferenceEquals(e.Source, sender)) return;

        // A selection can arrive after a slice inserts visible rows and before selection repair runs.
        // Keep those changes, while discarding selection churn from the collection changes within a slice.
        if (ReferenceEquals(sender, ThreadsDataGrid))
        {
            _retainedThreadSelection = _retainedThreadSelection.Except(e.RemovedItems.OfType<ThreadRow>())
                .Union(e.AddedItems.OfType<ThreadRow>().Where(row => !row.IsHistorical)).ToArray();
            _retainedThreadSet = new(_retainedThreadSelection);
        }
        else if (ReferenceEquals(sender, BoardsDataGrid))
        {
            _retainedBoardSelection = _retainedBoardSelection.Except(e.RemovedItems.OfType<BoardRow>())
                .Union(e.AddedItems.OfType<BoardRow>()).ToArray();
            _retainedBoardSet = new(_retainedBoardSelection);
        }
        _restoreDownloadSelection?.Dispose();
        _restoreDownloadSelection = null;
    }

    private void RefreshDownloadSearchPresentation()
    {
        if (!_workspaceInitialized) return;
        RefreshEarlyDownloadsControls();
        bool textActive = !string.IsNullOrWhiteSpace(DownloadSearchText);
        bool statusActive = _downloadStatusFilter != DownloadStatusFilter.All;
        bool active = textActive || statusActive;
        bool watchers = IsDownloadsWatcherTab;
        DownloadSearchBar.IsVisible = !watchers && (_downloadSearchOpen || textActive || DownloadsWarmstartShown);
        DownloadSearchInput.IsVisible = _downloadSearchOpen;
        DownloadSearchButton.IsChecked = _downloadSearchOpen;
        // While the field is shown its own clear button is the way to empty it; the bar button covers the folded bar.
        DownloadSearchClear.IsVisible = textActive && !_downloadSearchOpen;
        TextBlock summary = DownloadSearchSummary;
        Grid.SetColumn(summary, _downloadSearchOpen ? 1 : 0);
        Grid.SetColumnSpan(summary, _downloadSearchOpen ? 1 : 2);
        summary.MaxWidth = _downloadSearchOpen ? 220 : double.PositiveInfinity;
        summary.Margin = _downloadSearchOpen ? new Thickness(WorkspaceMetrics.Space8, 0, 0, 0) : default;
        bool current = DownloadResultsCurrent;
        bool boards = DownloadsTabs.SelectedIndex == 1;
        string pending = current ? string.Empty : DownloadsWarmstartShown && !watchers
            ? DownloadsEarlyCatalog.T("scope", boards ? _cachedBoardRows.Count : _cachedThreadRows.Count)
            : DownloadResultsPendingText;
        string? foldedQuery = textActive && !_downloadSearchOpen ? DownloadSearchText : null;
        summary.Text = current ? foldedQuery : foldedQuery == null ? pending : pending + " · " + foldedQuery;
        summary.IsVisible = !string.IsNullOrEmpty(summary.Text);
        AutomationProperties.SetName(summary, summary.Text);
        RefreshDownloadStatusFilterBar(watchers, boards, current);
        RefreshDownloadsFilterButton();
        ThreadsResultPanel.IsVisible = !watchers && !boards;
        BoardsResultPanel.IsVisible = !watchers && boards;
        DownloadsWatcherPanel.IsVisible = watchers;
        // The cache is capped/truncated and has no historical board grid. Neither its membership
        // nor an absent/broken cache can establish a session count or a failed literal search.
        ThreadsTab.Header = current ? Texts.T("downloads.threadsCount", VisibleThreads.Count) : Texts.T("downloads.threads");
        BoardsTab.Header = current ? Texts.T("downloads.boardsCount", VisibleBoards.Count) : Texts.T("downloads.boards");
        ToolTip.SetTip(ThreadsTab, current ? null : pending);
        ToolTip.SetTip(BoardsTab, current ? null : pending);
        AutomationProperties.SetHelpText(ThreadsTab, pending);
        AutomationProperties.SetHelpText(BoardsTab, pending);
        bool threadsEmpty = _startupPreviewShown ? HistoricThreads.Count == 0 : VisibleThreads.Count == 0;
        bool boardsEmpty = VisibleBoards.Count == 0;
        BoardsDataGrid.HeadersVisibility = boardsEmpty && !_startupPreviewShown
            ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;
        StartupCapabilities capabilities = CurrentStartupCapabilities;
        bool starting = !current && !watchers && !_startupPreviewShown
            && (_session.State == DesktopSessionState.Starting || capabilities.RecoveryFailed);
        string emptyPending = starting ? StartupPagePlaceholder.PhaseText(capabilities) : pending;
        if (starting && (boards ? boardsEmpty : threadsEmpty) && foldedQuery == null) summary.IsVisible = false;
        UpdateDownloadsEmptyStartup(ThreadsEmptyPanel, ThreadsEmptyStatusButton, starting && !boards && threadsEmpty, capabilities.RecoveryFailed, "eye");
        UpdateDownloadsEmptyStartup(BoardsEmptyPanel, BoardsEmptyStatusButton, starting && boards && boardsEmpty, capabilities.RecoveryFailed, "archive");
        ThreadsEmptyPanel.Title = current && threadsEmpty && !watchers && !boards
            ? Texts.T(active ? "emptyState.downloads.searchTitle" : "emptyState.downloads.noWatchedThreads") : null;
        BoardsEmptyPanel.Title = current && boardsEmpty && !watchers && boards
            ? Texts.T(active ? "emptyState.downloads.searchTitle" : UrlList.Count == 0 ? "emptyState.downloads.title" : "downloads.boards") : null;
        ThreadsEmptyState.Text = current ? Texts.T(active ? "emptyState.downloads.searchDescription" : "emptyState.downloads.description") : emptyPending;
        BoardsEmptyState.Text = current ? Texts.T(active ? "emptyState.downloads.searchDescription" : "downloads.boardsEmpty") : emptyPending;
        ThreadsEmptyPanel.RefreshAutomation();
        BoardsEmptyPanel.RefreshAutomation();
        ThreadsEmptyState.IsVisible = threadsEmpty;
        ThreadsEmptyPanel.IsVisible = threadsEmpty;
        ThreadsEmptyImportButton.IsVisible = threadsEmpty && current && !active;
        BoardsEmptyState.IsVisible = boardsEmpty;
        BoardsEmptyPanel.IsVisible = boardsEmpty;
        BoardsEmptyImportButton.IsVisible = boardsEmpty && current && !active;
        string? actionLabel = null;
        if (!watchers && current && active && VisibleResultCount == 0)
        {
            int matches = boards ? VisibleThreads.Count : VisibleBoards.Count;
            actionLabel = matches == 0
                ? Texts.T(textActive ? "downloads.searchClearQuery" : "downloads.statusFilter.reset")
                : boards ? Texts.Count("downloads.searchShowThreads", matches)
                : Texts.Count("downloads.searchShowBoards", matches);
        }
        UpdateDownloadSearchEmptyAction(ThreadsEmptySearchButton, boards ? null : actionLabel);
        UpdateDownloadSearchEmptyAction(BoardsEmptySearchButton, boards ? actionLabel : null);
        DownloadsThreadsEmptyLayer.IsHitTestVisible = threadsEmpty
            && (ThreadsEmptyStatusButton.IsVisible || ThreadsEmptyImportButton.IsVisible || ThreadsEmptySearchButton.IsVisible);
        DownloadsBoardsEmptyLayer.IsHitTestVisible = boardsEmpty
            && (BoardsEmptyStatusButton.IsVisible || BoardsEmptyImportButton.IsVisible || BoardsEmptySearchButton.IsVisible);
        RefreshDownloadsToolbarEmptiness(active);
        RefreshCopyListUrlsButton();
        TextBox input = DownloadSearchInput;
        input.PlaceholderText = Texts.T("downloads.searchPlaceholder");
        AutomationProperties.SetName(input, Texts.T("downloads.searchPlaceholder"));
        if (DownloadsWarmstartShown)
            Dispatcher.UIThread.Post(RefreshWarmstartInspector, DispatcherPriority.Background);
    }

    private static void UpdateDownloadsEmptyStartup(WorkspaceEmptyState state, Button button, bool show, bool failed, string emptyIcon)
    {
        state.IconRole = show ? "clock" : emptyIcon;
        state.IsError = show && failed;
        button.IsVisible = show;
        if (show) StartupPagePlaceholder.ApplyStatusButtonText(button);
    }

    private void OnDownloadsEmptyStatusClick(object? sender, RoutedEventArgs args) => OpenStartupStatus();

    private void RefreshDownloadStatusFilterBar(bool watchers, bool boards, bool current)
    {
        bool showBar = !watchers && !_startupPreviewShown
            && (DownloadsWarmstartShown || UrlList.Count > 0 || BoardsList.Count > 0 || _downloadStatusFilter != DownloadStatusFilter.All);
        DownloadFilterButton.IsVisible = showBar;
        if (!showBar) DownloadFilterButton.Flyout?.Hide();
        (int all, int active, int waiting, int problems) = boards
            ? DownloadSearch.CountByStatus(BoardsList)
            : DownloadSearch.CountByStatus(UrlList);
        UpdateDownloadStatusFilterRow(DownloadStatusFilterAll, DownloadStatusFilter.All, all, current);
        UpdateDownloadStatusFilterRow(DownloadStatusFilterActive, DownloadStatusFilter.Active, active, current);
        UpdateDownloadStatusFilterRow(DownloadStatusFilterWaiting, DownloadStatusFilter.Waiting, waiting, current);
        UpdateDownloadStatusFilterRow(DownloadStatusFilterProblems, DownloadStatusFilter.Problems, problems, current);
    }

    private void UpdateDownloadStatusFilterRow(RadioButton row, DownloadStatusFilter filter, int count, bool current)
    {
        if (row.Content is not CountedPopupOption option) row.Content = option = new CountedPopupOption();
        string label = DownloadStatusFilterLabel(filter);
        option.Update(label, current ? count : null);
        string name = current ? Texts.T("downloads.statusFilter.chip", label, option.Count) : label;
        if (AutomationProperties.GetName(row) != name) AutomationProperties.SetName(row, name);
        bool selected = _downloadStatusFilter == filter;
        if (row.IsChecked != selected) row.IsChecked = selected;
    }

    private static void UpdateDownloadSearchEmptyAction(Button button, string? label)
    {
        if (label != null)
        {
            button.Content = label;
            AutomationProperties.SetName(button, label);
        }
        button.IsVisible = label != null;
    }
}
