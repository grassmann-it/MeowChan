using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia;
using Avalonia.Interactivity;
using MeowChan.Archive;
using Ursa.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Threading;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private bool _updatingPagination;
    private sealed record PaginationFocusOrigin(TopLevel Owner, Control Source);
    private PaginationFocusOrigin? _paginationInputOrigin;
    private PaginationButton? _paginationInputButton;
    private int _paginationNavigationRevision;

    private PaginationFocusOrigin? CapturePaginationFocusOrigin(PaginationButton button)
    {
        Pagination navigation = ArchiveResultsPagination;
        TopLevel? owner = TopLevel.GetTopLevel(navigation);
        return owner?.FocusManager?.GetFocusedElement() is Control focused
            && focused.GetSelfAndVisualAncestors().Contains(button) ? new(owner, focused) : null;
    }

    private void InitializePaginationFocus()
    {
        Pagination navigation = ArchiveResultsPagination;
        // Ursa updates/disables its next/previous button before raising
        // CurrentPageChanged. Capture the real focus before native activation.
        navigation.AddHandler(PointerPressedEvent, CapturePointer, RoutingStrategies.Tunnel);
        navigation.AddHandler(PointerReleasedEvent, CaptureInput, RoutingStrategies.Tunnel);
        navigation.AddHandler(KeyDownEvent, CaptureKey, RoutingStrategies.Tunnel);
        navigation.AddHandler(KeyUpEvent, CaptureKey, RoutingStrategies.Tunnel);
        void CapturePointer(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is Visual source
                && source.GetSelfAndVisualAncestors().OfType<PaginationButton>().FirstOrDefault() is { } button
                && button.IsEffectivelyEnabled && e.GetCurrentPoint(button).Properties.IsLeftButtonPressed
                && TopLevel.GetTopLevel(button) is { } owner)
                RememberPaginationInput(button, new PaginationFocusOrigin(owner, button));
        }
        void CaptureKey(object? sender, KeyEventArgs e)
        {
            if (e.Key is Key.Enter or Key.Space) CaptureInput(sender, e);
        }
        void CaptureInput(object? sender, RoutedEventArgs e)
        {
            if (e.Source is not Visual source
                || source.GetSelfAndVisualAncestors().OfType<PaginationButton>().FirstOrDefault() is not { } button) return;
            if (CapturePaginationFocusOrigin(button) is { } origin) RememberPaginationInput(button, origin);
        }
    }

    private void RememberPaginationInput(PaginationButton button, PaginationFocusOrigin origin)
    {
        ClearPaginationInput();
        _paginationInputOrigin = origin;
        _paginationInputButton = button;
        button.PropertyChanged += OnPaginationInputStateChanged;
        QueueClearInactivePaginationInput(button, origin);
    }
    private void OnPaginationInputStateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Button.IsPressedProperty && sender is PaginationButton button
            && !button.IsPressed && _paginationInputOrigin is { } origin)
            QueueClearInactivePaginationInput(button, origin);
    }
    private void QueueClearInactivePaginationInput(PaginationButton button, PaginationFocusOrigin origin)
    {
        // Native RepeatButton can activate after its hold timer, without a new
        // input event. Keep the origin while pressed; clear only after the input
        // stack has delivered any release/disable-triggered CurrentPageChanged.
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_paginationInputOrigin, origin) && ReferenceEquals(_paginationInputButton, button)
                && !button.IsPressed) ClearPaginationInput();
        }, DispatcherPriority.Background);
    }
    private void ClearPaginationInput()
    {
        if (_paginationInputButton != null) _paginationInputButton.PropertyChanged -= OnPaginationInputStateChanged;
        _paginationInputButton = null;
        _paginationInputOrigin = null;
    }
    internal static int ResultsPageCount(int total, int pageSize = DefaultPageSize) =>
        total <= 0 ? 0 : (total - 1) / Math.Max(1, pageSize) + 1;
    internal static bool TryResultsOffset(int page, int total, out int offset, int pageSize = DefaultPageSize)
    {
        offset = 0;
        int effective = Math.Max(1, pageSize);
        if (page <= 0 || page > ResultsPageCount(total, effective)) return false;
        long candidate = ((long)page - 1) * effective;
        if (candidate > int.MaxValue) return false;
        offset = (int)candidate; return true;
    }
    internal Task<bool> NavigateResultsPage(int page) => NavigateResultsPage(page, null);
    private async Task<bool> NavigateResultsPage(int page, PaginationFocusOrigin? origin)
    {
        if (_busy || _ended || !CanRead || _appliedSearch == null
            || !TryResultsOffset(page, _listTotal, out int offset, _archivePageSize) || offset == _listOffset) return false;
        int revision = ++_paginationNavigationRevision;
        bool focusChanged = false;
        void OnNewFocus(object? sender, FocusChangedEventArgs e) => focusChanged = true;
        origin?.Owner.AddHandler(GotFocusEvent, OnNewFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            // Paging changes the result list while the open reader keeps its current snapshot.
            Task<bool> loading = LoadListAsync(new ListLoad(_appliedSearch, offset, _appliedWork, ReloadShownThread: false));
            int request = _contentRequest;
            bool success = await loading;
            if (success && origin != null) await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Pagination navigation = ArchiveResultsPagination;
                if (_ended || _busy || revision != _paginationNavigationRevision || request != _contentRequest)
                    return;
                // The compact pager assigns page numbers and focusable slots during measure.
                // Reconcile the committed page before looking up its focus target.
                navigation.UpdateLayout();
                if (_ended || _busy || revision != _paginationNavigationRevision || request != _contentRequest
                    || focusChanged || !IsEffectivelyVisible || !IsEffectivelyEnabled
                    || !ReferenceEquals(TopLevel.GetTopLevel(navigation), origin.Owner)
                    || origin.Owner is Window { IsActive: false }) return;
                Control? focused = origin.Owner.FocusManager?.GetFocusedElement() as Control;
                // A newer focus owner always wins, including a field outside
                // this page. Null is expected when native paging disabled origin.
                if (focused != null && !ReferenceEquals(focused, origin.Source)) return;
                if (navigation.IsEffectivelyVisible)
                    navigation.GetVisualDescendants().OfType<PaginationButton>().FirstOrDefault(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Page == _listOffset / _archivePageSize + 1)?.Focus();
                else ArchiveScopedBox.Focus();
            }, DispatcherPriority.Loaded);
            return success;
        }
        finally { origin?.Owner.RemoveHandler(GotFocusEvent, OnNewFocus); }
    }
    private void UpdateSearchActions(bool ready)
    {
        ArchiveAppliedFilters.IsEnabled = ready;
        Button retry = ArchiveRetrySearch;
        retry.IsVisible = _retryList != null; retry.IsEnabled = ready && _retryList != null;
        SyncSearchPanelGaps();
        Pagination pagination = ArchiveResultsPagination;
        _updatingPagination = true;
        try
        {
            int pageSize = _archivePageSize;
            int pages = ResultsPageCount(_listTotal, pageSize);
            int currentPage = _listTotal > 0 ? Math.Clamp(_listOffset / pageSize + 1, 1, pages) : 0;
            pagination.TotalCount = _listTotal;
            pagination.PageSize = pageSize;
            pagination.CurrentPage = _listTotal > 0 ? currentPage : null;
            pagination.IsVisible = !_threadStripApplied && _listLoaded && pages > 1;
            pagination.IsEnabled = ready;
            pagination.GetVisualDescendants().OfType<ArchivePagerPanel>().FirstOrDefault()?.RefreshButtonNames();
            AutomationProperties.SetName(pagination, Texts.T("archive.pageAction", currentPage, pages));
        }
        finally { _updatingPagination = false; }
        UpdateStripPager(ready);
        UpdateArchiveResultsBar();
        // Ursa owns visible previous/next actions; keep old named buttons only as
        // hidden command adapters for existing command/smoke consumers.
        PreviousThreadsButton.IsVisible = false;
        NextThreadsButton.IsVisible = false;
        SearchStateChanged?.Invoke();
    }
    /// <summary>
    /// A5 (polish plan 04.12.2026, rule 2.6): the docked footer under the list only stands while it shows something (the pager of more
    /// than one page or the selection summary). An empty or one-page list ends without an empty bordered strip.
    /// </summary>
    private void UpdateArchiveResultsBar()
    {
        ArchiveResultsBar.IsVisible = _stripPager?.IsVisible == true || ShowsArchiveResultsBar(ArchiveResultsPagination.IsVisible, ArchiveSelectionSummary.IsVisible);
        InvalidateFilterResultsReserve();
    }

    internal static bool ShowsArchiveResultsBar(bool pagerShown, bool selectionSummaryShown) => pagerShown || selectionSummaryShown;

    private async void OnResultsPageChanged(object? sender, Ursa.Controls.ValueChangedEventArgs<int> e)
    {
        if (_updatingPagination) return;
        int? target = e.NewValue;
        PaginationFocusOrigin? origin = _paginationInputOrigin;
        ClearPaginationInput();
        UpdateSearchActions(CanRead && !_busy && !_ended); // revert speculative CurrentPage before await
        if (target.HasValue) await NavigateResultsPage(target.Value, origin);
    }
    internal Task<bool> RetrySearchAsync() => _busy || _retryList == null
        ? Task.FromResult(false) : LoadListAsync(_retryList);
    private async void OnRetrySearch(object? sender, RoutedEventArgs e) => await RetrySearchAsync();
}
