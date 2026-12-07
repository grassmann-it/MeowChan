using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal enum BooruPageJumpKind
{
    Empty,
    Valid,
    InvalidNumber,
    BelowMinimum,
    CurrentPage,
    AboveMaximum,
    Unavailable
}

internal readonly record struct BooruPageJumpEvaluation(
    BooruPageJumpKind Kind,
    int? TargetPage,
    int CurrentPage,
    int MaximumPage);

internal sealed partial class BooruWorkbenchView
{
    internal const string RefreshSearchCommand = "booru.search.refresh";
    private readonly Button _refresh = new() { Name = "BooruRefresh", Classes = { "icon-square" } };
    private readonly StackPanel _pagerRow = new() { Name = "BooruPagerRow", MinWidth = 216, Spacing = WorkspaceMetrics.Space4 };
    // The page menu button. List and grid: "⋯" after the inline page controls (results per page, the summary, compact: the first page).
    // Gallery: "Page 3/20 ⌄" apart from the post arrows; its menu holds the page controls.
    private readonly Button _position = new() { Name = "BooruResultPosition" };
    // Gallery: the arrows page through the posts and the counter between them names their range ("13/20"). List and grid: the arrows
    // turn pages, inline as "⏮ ‹ [3] of 20 › ⋯" (booru-design-final 3.2, r27 page controls).
    private readonly TextBlock _postCounter = new()
    {
        Name = "BooruGalleryPostCounter", Classes = { "workspace-meta", "tnum" }, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false
    };
    // Row 2 of the toolbar (booru-design-final 3.1): navigation, selection chip, view and Details keep fixed slots beside the search
    // on every search tab, so the search field, Search and Filter keep their bounds before and after the first result or mark.
    private readonly Border _navigationSlot = new() { Name = "BooruNavigationSlot" };
    private readonly Border _viewSlot = new() { Name = "BooruViewSlot" };
    private readonly StackPanel _resultSlots = new() { Name = "BooruResultSlots", Orientation = Orientation.Horizontal };
    private readonly TextBlock _singlePostPosition = new() { Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToolbarLabel _positionLabel = new(WorkspaceIcons.ChevronDown, iconAfterLabel: true);
    private readonly Control _positionMore = CommandBindings.IconFromKey("more-horizontal", 16, deferMask: true);
    // The inline page controls of list and grid. The number field shows the current page and jumps on Enter.
    private PageSteps _inlineSteps = null!;
    // The same controls in the gallery's page menu (the gallery's row-2 arrows belong to the posts).
    private PageSteps _menuSteps = null!;
    // Compact list and grid drop the inline ⏮; the page menu offers the first page instead.
    private readonly Button _firstPageChoice = new() { Name = "BooruFirstPageChoice" };
    // The first line of the page menu: the load-filter and content-rule summary that used to stand under the results.
    private readonly TextBlock _pageSummary = new()
    {
        Name = "BooruPageSummary", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, MaxWidth = 360
    };
    private Flyout _pageFlyout = null!;
    private PointerFocusReclaim? _inlineToolbarFocus;
    private string? _positionStatus;
    private SearchMenuTarget? _pageMenuTarget;
    private bool _canPage;
    private readonly TextBlock _pageSizeLabel = new()
    {
        Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly ComboBox _pageSize = new()
    {
        MinWidth = 60,
        [!MinHeightProperty] = new DynamicResourceExtension("Workspace.Layout.ControlHeight.Compact")
    };
    private bool _presentingPageSize;
    private bool _presentingPageField;
    // Page fields with text the user typed and has not sent: a render does not overwrite it while the field has the focus.
    private readonly HashSet<TextBox> _editedPageFields = new();
    private bool _savingPageSize;

    internal Func<int, Task>? SavePageSizeAsync { get; set; }

    /// <summary>⏮ First · ‹ Previous · [n] (Enter jumps) · of N (when known) · Next ›, as one set of controls.</summary>
    private sealed class PageSteps
    {
        internal readonly Button First;
        internal readonly Button Previous;
        internal readonly Button Next;
        internal readonly TextBox Number;
        internal readonly TextBlock Total = new()
        {
            Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };

        internal PageSteps(string prefix, Button previous, Button next)
        {
            First = new Button { Name = prefix + "FirstPage", Classes = { "icon-square" } };
            Previous = previous;
            Next = next;
            Number = new TextBox
            {
                Name = prefix + "PageNumber", Classes = { "tnum" }, TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 6, MinWidth = 0, Padding = new Thickness(4, 0)
            };
            Total.Name = prefix + "PageTotal";
            foreach (Control control in new Control[] { First, Number, Total })
                AutomationProperties.SetAutomationId(control, control.Name);
        }
    }

    private sealed record SearchMenuTarget(object? Tab, BooruSearchView View, BooruContentProfileSnapshot? Content);
    private SearchMenuTarget CaptureSearchMenuTarget() =>
        new(_tabs.SelectedItem, _model.Search.View, _model.Search.PreviewContent?.Snapshot);

    private bool IsCurrentSearchSurface() =>
        !_closed && IsEffectivelyVisible && Body.IsEffectivelyEnabled && IsSearchItem(_tabs.SelectedItem)
        && _tabs.SelectedItem is TabItem selected
        && (selected.Tag is int id ? SearchTabs.ActiveId == id : SearchTabs.ActiveId is null);

    private bool IsCurrentSearchMenuTarget(SearchMenuTarget target) => IsCurrentSearchSurface()
        && ReferenceEquals(target.Tab, _tabs.SelectedItem) && SameSearchResult(target.View, _model.Search.View)
        && ReferenceEquals(target.Content, _model.Search.PreviewContent?.Snapshot);

    /// <summary>
    /// Whether two snapshots show the same result to a menu. A row update (a preview or an original arrives, a download moves on, the
    /// gallery asks for a sample while the pointer travels into the menu) publishes a new snapshot of the same page; an open menu must stay
    /// open then. A new request, another page, source, mode, status or load filter retires the menu as before.
    /// </summary>
    internal static bool SameSearchResult(BooruSearchView menu, BooruSearchView current) => ReferenceEquals(menu, current)
        || (menu.ResultRevision == current.ResultRevision && menu.ResultId == current.ResultId && menu.Page == current.Page
            && menu.ProviderId == current.ProviderId && menu.InstanceId == current.InstanceId && menu.Status == current.Status
            && menu.Mode == current.Mode && menu.LoadFilter == current.LoadFilter && menu.IsEnd == current.IsEnd
            && menu.LastResultPage == current.LastResultPage && menu.ExecutedQuery == current.ExecutedQuery
            && menu.ExecutedPostId == current.ExecutedPostId && menu.PagerLimits == current.PagerLimits);

    // The selection chip of row 2 ([✓ n ⌄], booru-design-final 3.1): its slot is kept as soon as there are hits, so the search field,
    // Search and Filter do not move with the first mark; the chip itself shows while something is marked. Its menu gives the marks a
    // purpose: download the selected originals, or clear the selection.
    private readonly TextBlock _resultSelectionCount = new()
    {
        Name = "BooruSelectionCount", Classes = { "tnum" }, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _resultSelection = new() { Name = "BooruSelectionBar", IsVisible = false };
    private readonly Border _selectionSlot = new() { Name = "BooruSelectionSlot" };
    private ContextMenuHost _selectionMenu = null!;
    private SearchMenuTarget? _selectionMenuTarget;
    private (int? Tab, long Result, int Page, string Source, string Instance) _selectionPage;

    private static (int?, long, int, string, string) SelectionPage(BooruSearchView view) =>
        (view.ResultRevision.TabId, view.ResultId, view.Page, view.ProviderId, view.InstanceId);

    /// <summary>Fills the result slots of row 2 (the header lays them out); the results start right under the toolbar.</summary>
    private void BuildResultSlots()
    {
        BuildResultViewBar();
        BuildGalleryActions();
        BuildSelectionChip();
        AutomationProperties.SetAutomationId(_resultSlots, _resultSlots.Name);
        AutomationProperties.SetAutomationId(_navigationSlot, _navigationSlot.Name);
        AutomationProperties.SetAutomationId(_viewSlot, _viewSlot.Name);
        AutomationProperties.SetAutomationId(_postCounter, _postCounter.Name);
        _pager.HorizontalAlignment = HorizontalAlignment.Left;
        _pager.VerticalAlignment = VerticalAlignment.Center;
        _navigationSlot.Child = _pager;
        _viewBar.HorizontalAlignment = HorizontalAlignment.Right;
        _viewBar.VerticalAlignment = VerticalAlignment.Center;
        _viewSlot.Child = _viewBar;
        _resultSlots.Children.AddRange([_navigationSlot, _selectionSlot, _viewSlot]);
        _inlineToolbarFocus = PointerFocusReclaim.Attach(_resultSlots, FocusGalleryStage);
    }

    private void BuildSelectionChip()
    {
        AutomationProperties.SetAutomationId(_resultSelection, _resultSelection.Name);
        AutomationProperties.SetAutomationId(_resultSelectionCount, _resultSelectionCount.Name);
        AutomationProperties.SetAutomationId(_selectionSlot, _selectionSlot.Name);
        // The existing live region: a changed count is announced politely.
        AutomationProperties.SetLiveSetting(_resultSelectionCount, AutomationLiveSetting.Polite);
        _resultSelection[!HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(WorkspaceTokens.SizeControl);
        _resultSelection.MinHeight = _resultSelection.MinWidth = 0;
        _resultSelection.Padding = new Thickness(WorkspaceMetrics.Space8, 0);
        _resultSelection.HorizontalAlignment = HorizontalAlignment.Left;
        _resultSelection.HorizontalContentAlignment = HorizontalAlignment.Center;
        _resultSelection.VerticalContentAlignment = VerticalAlignment.Center;
        _resultSelection.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                CommandBindings.IconFromKey("check", 14, deferMask: true), _resultSelectionCount,
                CommandBindings.IconFromKey(WorkspaceIcons.ChevronDown, 14, deferMask: true)
            }
        };
        PopupToggle.Prepare(_resultSelection);
        _resultSelection.Focusable = true;
        _selectionMenu = new ContextMenuHost(_resultSelection, ComposeSelectionMenu, () =>
        {
            if (_resultSelection.IsEffectivelyVisible) _resultSelection.Focus();
        }, toggle: true);
        _resultSelection.Click += (_, _) => _selectionMenu.Activate();
        _selectionSlot.Child = _resultSelection;
    }

    private void RenderResultSelection(BooruSearchView view)
    {
        var page = SelectionPage(view);
        if (_selectionPage != page)
        {
            _selectionPage = page;
            _selectedResults.Clear();
        }
        // The local load filter can hide a marked hit. Only the current content-authorized page owns marks.
        _selectedResults.IntersectWith(view.Rows.Select(row => row.Post.PostId));
        if (_selectionMenuTarget is { } menuTarget && !IsCurrentSearchMenuTarget(menuTarget))
        {
            _selectionMenuTarget = null;
            _selectionMenu.Close();
        }
        int count = _selectedResults.Count;
        // The slot keeps its width on every search tab (the row lays it out); the chip shows only while something is marked.
        _resultSelection.IsVisible = count > 0;
        string name = MediaLibraryCatalog.SelectionCount(count);
        _resultSelectionCount.Text = count.ToString("N0", Texts.Culture);
        AutomationProperties.SetName(_resultSelectionCount, name);
        AutomationProperties.SetName(_resultSelection, name);
        ToolTip.SetTip(_resultSelection, name);
    }

    /// <summary>
    /// The chip's menu: download the marked originals of this page that can be loaded (each through the single download, with its guards;
    /// no new bulk download), say how many marks the load filter hides, and clear the selection.
    /// </summary>
    private ContextMenuBuilder? ComposeSelectionMenu()
    {
        if (!IsCurrentSearchSurface() || _selectedResults.Count == 0) return null;
        SearchMenuTarget target = CaptureSearchMenuTarget();
        _selectionMenuTarget = target;
        bool Current() => ReferenceEquals(_selectionMenuTarget, target) && IsCurrentSearchMenuTarget(target);
        BooruSearchView view = target.View;
        BooruResultRowView[] marked = SelectedRows(view);
        int loadable = marked.Count(CanLoadSelected);
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(MediaLibraryCatalog.SelectionCount(_selectedResults.Count));
        string? blocked = _model.Search.IsPaused ? BooruText.SearchStatus(view, paused: true)
            : loadable == 0 ? Texts.T("booru.selection.downloadNone") : null;
        menu.Item("booru.selection.download", Texts.Count("booru.selection.download", loadable),
            () => OpenActions.Start(() => DownloadSelectedOriginalsAsync(target), "booru.selection.download"),
            availableWhen: () => Current() && !_model.Search.IsPaused && SelectedRows(target.View).Any(CanLoadSelected),
            reason: blocked, icon: "download-cloud");
        int hidden = marked.Count(row => !view.VisibleRows.Any(visible => ReferenceEquals(visible.Post, row.Post)));
        if (hidden > 0) menu.Note(Texts.T("booru.selection.hidden", hidden));
        menu.Section().Item("booru.selection.clear", Texts.T("media.selection.clear"), ClearResultSelection,
            availableWhen: Current, icon: "x");
        return menu;
    }

    private BooruResultRowView[] SelectedRows(BooruSearchView view) =>
        view.Rows.Where(row => _selectedResults.Contains(row.Post.PostId)).ToArray();

    private static bool CanLoadSelected(BooruResultRowView row) => row.CanLoad && !row.CanRetry;

    /// <summary>One single-post download per loadable marked row; the target is checked again when the action runs.</summary>
    private async Task DownloadSelectedOriginalsAsync(SearchMenuTarget target)
    {
        if (!IsCurrentSearchMenuTarget(target) || _model.Search.IsPaused) return;
        BooruSearchView view = target.View;
        foreach (BooruResultRowView row in SelectedRows(view).Where(CanLoadSelected))
        {
            if (_closed || !IsCurrentSearchSurface() || _model.Search.IsPaused) return;
            BooruResultTarget result = BooruResultTarget.From(view, row);
            if (_model.Search.ResultRow(result) is not { } current || !CanLoadSelected(current)) continue;
            await _model.Search.LoadOriginalAsync(current.Post.PostId, result);
        }
    }

    private void ClearResultSelection()
    {
        if (!IsCurrentSearchSurface() || _selectionPage != SelectionPage(_model.Search.View)) return;
        _selectedResults.Clear();
        if (_tiles is { } tiles)
        {
            foreach (Control child in tiles.Children)
                if (child is ResultTile tile) tile.ShowSelection(false);
            RenderResultSelection(_model.Search.View);
            RenderMediaSidebar(_model.Search.View);
        }
        else Render(force: true);
        if (_cursorPostId is { } cursor) FocusHit(cursor);
        else FocusSearchInput();
    }

    private void ComposeSearchScopeActions(ContextMenuBuilder menu, SearchMenuTarget target)
    {
        BooruSearchView view = target.View;
        BooruSearchModel search = _model.Search;
        BooruBulkView bulk = search.Bulk;
        bool Current() => ReferenceEquals(target, _searchOptionsTarget) && IsCurrentSearchMenuTarget(target)
            && bulk.IsRunning == search.Bulk.IsRunning;

        if (search.SupportsWatchers(view))
        {
            bool CanWatch() => Current() && CanCreateCurrentWatcher();
            string watch = Texts.T("booru.toolbar.watchSearch");
            if (view.Parsed.Canonical is { Length: > 0 } query) watch += " · " + query;
            menu.Command(WatchSearchCommand, () => OpenActions.Start(CreateCurrentWatcherAsync, WatchSearchCommand),
                label: watch, reason: CanWatch() ? null : WatchSearchHint(view),
                availableWhen: CanWatch, keyContext: "booru");
        }

        if (view.ExecutedQuery is null || view.IsPostResult) return;

        string? blocked = !bulk.IsRunning ? search.IsPaused ? BooruText.SearchStatus(view, paused: true) : null
            : bulk.TabId != SearchTabs.ActiveId ? Texts.T("booru.bulk.otherTab", bulk.Query)
            : bulk.PageOnly ? Texts.T("booru.bulk.pageRunning", bulk.PageNumber ?? 1, bulk.Query, bulk.Found, bulk.Queued)
            : Texts.T("booru.bulk.running", bulk.Query, bulk.PagesRead, bulk.PagerLimits.Pages, bulk.Found, bulk.Queued);
        string page = Texts.T("booru.toolbar.downloadPage") + " · " + view.Rows.Length.ToString("N0", Texts.Culture);
        menu.Item("booru.search.download-page", page,
            () => OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: true), "booru.search.download-page"),
            availableWhen: () => Current() && search.CanDownloadPage,
            reason: blocked ?? (search.CanDownloadPage ? null : Texts.T("booru.bulk.needsSearch")),
            tooltip: Texts.T("booru.bulk.pageHint"), icon: "download");
        string all = Texts.T("booru.toolbar.downloadSearch");
        if (view.Page == 1 && view.IsEnd && view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty)
            all += " · " + view.Rows.Length.ToString("N0", Texts.Culture);
        menu.Command(DownloadAllCommand, () => OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: false), DownloadAllCommand),
            label: all, availableWhen: () => Current() && search.CanDownloadAll,
            reason: blocked ?? (search.CanDownloadAll ? null : Texts.T("booru.bulk.needsSearch")), keyContext: "booru");
    }

    private bool CanCreateCurrentWatcher() => IsCurrentSearchSurface() && _model.Search.CanCreateWatcher && !_model.Watchers.View.Creating;

    private async Task CreateCurrentWatcherAsync()
    {
        if (CanCreateCurrentWatcher()) await _model.CreateWatcherAsync();
    }

    private Task DownloadCurrentResultsAsync(bool pageOnly)
    {
        if (!IsCurrentSearchSurface()) return Task.CompletedTask;
        BooruSearchModel search = _model.Search;
        return pageOnly ? search.DownloadPageAsync() : search.DownloadAllAsync();
    }

    private void OnResultToolsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutServiceCapturing() || IsModeDropDownOpen || !IsCurrentSearchSurface()
            || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        EffectiveShortcutBindings bindings = ShortcutService.Current;
        bool native = CommandRouter.IsNativeInput(e.Source, e.Key);
        bool searchInput = e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(_input);
        string context = e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Contains(_gallery)
            ? CommandCatalog.BooruInlineGallery : "booru";
        if ((!native || searchInput && !_input.IsComposing) && CanRefreshSearch(_model.Search.View)
            && bindings.Matches(e, RefreshSearchCommand, context))
        {
            e.Handled = true;
            OpenActions.Start(RefreshSearchAsync, RefreshSearchCommand);
            return;
        }
        if (native) return;
        if (MatchesSearchShortcut(e, WatchSearchCommand, bindings))
        {
            e.Handled = true;
            OpenActions.Start(CreateCurrentWatcherAsync, WatchSearchCommand);
        }
        else if (MatchesSearchShortcut(e, DownloadAllCommand, bindings))
        {
            e.Handled = true;
            if (!CancelCurrentBulk(pageOnly: false))
                OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: false), DownloadAllCommand);
        }
    }

    private bool CanRefreshSearch(BooruSearchView view) =>
        _model.Search.CanRefresh(view) && !BooruText.SearchShowsRepair(view, _repair);

    private Task RefreshSearchAsync()
    {
        if (!IsCurrentSearchSurface() || !CanRefreshSearch(_model.Search.View)) return Task.CompletedTask;
        DismissLocalTags();
        return _model.Search.RefreshAsync();
    }

    private string WatchSearchHint(BooruSearchView view) => Texts.T(_model.Watchers.View.Creating ? "booru.ui.watcher.creating"
        : _model.Search.WatchersWithheld(view) ? "booru.ui.watcher.createWithheld"
        : view.Mode == BooruInputMode.Post ? "booru.ui.watcher.createNeedsTags"
        : "booru.ui.watcher.createInvalidTags");

    private void InitializePager()
    {
        _inlineSteps = new PageSteps("Booru", _previous, _next);
        _menuSteps = new PageSteps("BooruMenu",
            new Button { Name = "BooruMenuPreviousPage", Classes = { "icon-square" } },
            new Button { Name = "BooruMenuNextPage", Classes = { "icon-square" } });
        AutomationProperties.SetAutomationId(_pagerRow, _pagerRow.Name);
        AutomationProperties.SetAutomationId(_previous, PreviousName);
        AutomationProperties.SetAutomationId(_next, NextName);
        AutomationProperties.SetAutomationId(_menuSteps.Previous, _menuSteps.Previous.Name);
        AutomationProperties.SetAutomationId(_menuSteps.Next, _menuSteps.Next.Name);
        AutomationProperties.SetAutomationId(_firstPageChoice, _firstPageChoice.Name);
        AutomationProperties.SetAutomationId(_pageSummary, _pageSummary.Name);
        AutomationProperties.SetAutomationId(_pageSize, "BooruResultsPerPage");
        Grid pageSizeRow = new()
        {
            ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.Space4, 0), Children = { _pageSizeLabel, _pageSize }
        };
        Grid.SetColumn(_pageSize, 1);
        StackPanel menuSteps = new()
        {
            Name = "BooruMenuPageSteps", Orientation = Orientation.Horizontal, Spacing = ToolbarGap,
            Margin = new Thickness(WorkspaceMetrics.Space4, 0),
            Children = { _menuSteps.First, _menuSteps.Previous, _menuSteps.Number, _menuSteps.Total, _menuSteps.Next }
        };
        AutomationProperties.SetAutomationId(menuSteps, menuSteps.Name);
        _menuSteps.Number.Width = 56;
        _firstPageChoice[!ThemeProperty] = new DynamicResourceExtension("Workspace.ChoiceAction");
        _firstPageChoice.Click += (_, _) => OpenActions.Start(() => GoToPageAsync(1, fromMenu: true), "booru.page.first");
        _pagerRow.Children.AddRange([_pageSummary, menuSteps, _firstPageChoice, pageSizeRow]);
        // A click menu, never a hover one: it stays open while the pointer moves into it (row updates of the same result no longer retire
        // it, see SameSearchResult) and closes on a click outside, Escape or a choice. It opens towards the start of the row, away from
        // the Details panel's head on the right; the presenter is the opaque choice plate (popups carry no window material).
        _pageFlyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight, ShowMode = FlyoutShowMode.Standard, Content = _pagerRow,
            OverlayInputPassThroughElement = _position
        };
        _pageFlyout.Bind(Flyout.FlyoutPresenterThemeProperty, _position.GetResourceObservable("Workspace.ChoiceFlyout"));
        PopupToggle.BindFlyout(_position, _pageFlyout);
        _position.Focusable = true;
        _position.Content = _positionLabel;
        _pageFlyout.Opening += (_, _) =>
        {
            SearchMenuTarget target = CaptureSearchMenuTarget();
            _pageMenuTarget = target;
            PresentPageMenu(target);
        };
        _pageFlyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_pageFlyout.IsOpen) return;
            if (_menuSteps.Number.IsEffectivelyVisible) _menuSteps.Number.Focus(NavigationMethod.Tab);
            else if (_firstPageChoice.IsEffectivelyVisible && _firstPageChoice.IsEnabled) _firstPageChoice.Focus(NavigationMethod.Tab);
            else if (_pageSize.IsEffectivelyEnabled) _pageSize.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        _pageFlyout.Closed += (_, _) =>
        {
            var target = _pageMenuTarget;
            _pageMenuTarget = null;
            ResetPageField(_menuSteps.Number);
            Dispatcher.UIThread.Post(() =>
            {
                if (target is not null && IsCurrentSearchSurface() && ReferenceEquals(target.Tab, _tabs.SelectedItem)
                    && !_pageFlyout.IsOpen && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
                {
                    if (!_position.Focus()) FocusSearchInput();
                }
            }, DispatcherPriority.Input);
        };
        _previous.Click += async (_, _) => await MoveResultAsync(-1);
        _next.Click += async (_, _) => await MoveResultAsync(1);
        _refresh.Click += (_, _) => OpenActions.Start(RefreshSearchAsync, RefreshSearchCommand);
        string refreshIcon = CommandCatalog.Get(RefreshSearchCommand).Icon;
        _refresh.Content = CommandBindings.ButtonIcon(refreshIcon, 16, byKey: true);
        IconButtons.Record(_refresh, refreshIcon);
        AutomationProperties.SetAutomationId(_refresh, _refresh.Name);
        _inlineSteps.First.Click += (_, _) => OpenActions.Start(() => GoToPageAsync(1, fromMenu: false), "booru.page.first");
        _menuSteps.First.Click += (_, _) => OpenActions.Start(() => GoToPageAsync(1, fromMenu: true), "booru.page.first");
        _menuSteps.Previous.Click += (_, _) => OpenActions.Start(() => StepPageAsync(-1), "pagination.previous");
        _menuSteps.Next.Click += (_, _) => OpenActions.Start(() => StepPageAsync(1), "pagination.next");
        foreach (Button button in new[] { _refresh, _previous, _next, _position, _inlineSteps.First, _menuSteps.First, _menuSteps.Previous, _menuSteps.Next })
        {
            button[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            button.MinHeight = button.MinWidth = 0;
            button.Padding = default;
        }
        foreach (Control control in new Control[] { _inlineSteps.Number, _menuSteps.Number })
        {
            control[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            control.MinHeight = 0;
        }
        _inlineSteps.First.IsVisible = _inlineSteps.Number.IsVisible = _inlineSteps.Total.IsVisible = false;
        // One row in tab order: ⏮ ‹ [n] of N › ⋯ in list and grid, ‹ 13/20 › Page 3/20 ⌄ in the gallery (hidden parts take no gap).
        _pager.Children.AddRange([_refresh, _inlineSteps.First, _previous, _inlineSteps.Number, _postCounter, _singlePostPosition, _inlineSteps.Total,
            _next, _position]);

        WirePageField(_inlineSteps.Number, fromMenu: false);
        WirePageField(_menuSteps.Number, fromMenu: true);
        _pageSize.SelectionChanged += OnPageSizeChanged;
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnResultToolsKeyDown;
    }

    /// <summary>
    /// The page number field: it shows the current page, selects it on focus and jumps on Enter. A wrong number says why (outline, tooltip,
    /// help text) and requests nothing; Escape or leaving the field restores the current page. Typing stays in the field: it is native text
    /// input for the command router, so bare-key shortcuts do not fire while it has the focus.
    /// </summary>
    private void WirePageField(TextBox field, bool fromMenu)
    {
        field.TextChanging += (_, _) =>
        {
            if (!_presentingPageField) _editedPageFields.Add(field);
            SetJumpError(field, null);
        };
        field.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => { if (field.IsFocused) field.SelectAll(); }, DispatcherPriority.Input);
        field.LostFocus += (_, _) => ResetPageField(field);
        field.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OpenActions.Start(() => JumpAsync(field, fromMenu), "booru.page.jump");
            }
            else if (e.Key == Key.Escape && !fromMenu && (field.Text != CurrentPageText() || field.Classes.Contains("workspace-invalid")))
            {
                // The first Escape restores the page; a second one is the surface's again.
                e.Handled = true;
                ResetPageField(field);
                field.SelectAll();
            }
        }, RoutingStrategies.Tunnel);
    }

    // Without group separators: the field is parsed back as a plain whole number (EvaluateJump).
    private string CurrentPageText() => _model.Search.View.Page.ToString(CultureInfo.CurrentCulture);

    private void ResetPageField(TextBox field)
    {
        _editedPageFields.Remove(field);
        _presentingPageField = true;
        try { field.Text = CurrentPageText(); }
        finally { _presentingPageField = false; }
        SetJumpError(field, null);
    }

    internal static BooruPageJumpEvaluation EvaluateJump(string? text, BooruSearchView view)
    {
        int limitMax = Math.Max(1, view.LastResultPage ?? view.PagerLimits.Pages);
        int effectiveMax = Math.Max(1, !view.HasNextPage ? Math.Min(limitMax, view.Page) : limitMax);
        string raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0)
            return new(BooruPageJumpKind.Empty, null, view.Page, effectiveMax);

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.CurrentCulture, out int page))
        {
            bool negative = (int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out int signed)
                || int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out signed)) && signed <= 0;
            return new(negative ? BooruPageJumpKind.BelowMinimum : BooruPageJumpKind.InvalidNumber, null, view.Page, effectiveMax);
        }

        if (page < 1)
            return new(BooruPageJumpKind.BelowMinimum, null, view.Page, effectiveMax);
        if (page == view.Page)
            return new(BooruPageJumpKind.CurrentPage, null, view.Page, effectiveMax);
        if (page > effectiveMax)
            return new(BooruPageJumpKind.AboveMaximum, null, view.Page, effectiveMax);
        if ((page < view.Page && !view.HasPreviousPage) || (page > view.Page && !view.HasNextPage))
            return new(BooruPageJumpKind.Unavailable, null, view.Page, effectiveMax);

        return new(BooruPageJumpKind.Valid, page, view.Page, effectiveMax);
    }

    private static string? JumpFeedbackText(BooruPageJumpEvaluation eval) => eval.Kind switch
    {
        BooruPageJumpKind.BelowMinimum => Texts.T("booru.pageJump.belowMinimum"),
        BooruPageJumpKind.InvalidNumber => Texts.T("booru.pageJump.invalidNumber"),
        BooruPageJumpKind.CurrentPage => Texts.T("booru.pageJump.current", eval.CurrentPage),
        BooruPageJumpKind.AboveMaximum => Texts.T("booru.pageJump.aboveMaximum", eval.MaximumPage),
        BooruPageJumpKind.Unavailable => Texts.T("booru.pageJump.unavailable"),
        _ => null
    };

    private static void SetJumpError(TextBox field, string? error)
    {
        field.Classes.Set("workspace-invalid", error is not null);
        AutomationProperties.SetHelpText(field, error);
        ToolTip.SetTip(field, error ?? Texts.T("booru.toolbar.pageNumberHint"));
    }

    private Task JumpAsync(TextBox field, bool fromMenu)
    {
        if (!IsCurrentSearchSurface() || (fromMenu && (_pageMenuTarget is not { } target || !IsCurrentSearchMenuTarget(target))))
            return Task.CompletedTask;
        BooruPageJumpEvaluation eval = EvaluateJump(field.Text, _model.Search.View);
        if (eval.TargetPage is { } page)
        {
            // The jump is under way: the next render shows the new page in the field.
            _editedPageFields.Remove(field);
            return GoToPageAsync(page, fromMenu);
        }
        // The field shows the current page: Enter on it, or on an emptied field, is no mistake.
        if (eval.Kind is BooruPageJumpKind.Empty or BooruPageJumpKind.CurrentPage)
        {
            ResetPageField(field);
            field.SelectAll();
        }
        else SetJumpError(field, JumpFeedbackText(eval));
        return Task.CompletedTask;
    }

    /// <summary>The gallery menu's ‹ and ›: they turn pages (the row-2 arrows of the gallery turn posts).</summary>
    private Task StepPageAsync(int delta) => IsCurrentSearchSurface() ? GoToPageAsync(_model.Search.View.Page + delta, fromMenu: true)
        : Task.CompletedTask;

    /// <summary>Every page control ends here: first, previous, next, the number field and the menu. The page is checked again now.</summary>
    private Task GoToPageAsync(int page, bool fromMenu)
    {
        if (!IsCurrentSearchSurface()) return Task.CompletedTask;
        if (fromMenu && (_pageMenuTarget is not { } target || !IsCurrentSearchMenuTarget(target))) return Task.CompletedTask;
        BooruSearchView view = _model.Search.View;
        int delta = page - view.Page;
        if (page < 1 || delta == 0 || !CanGoToPage(view, delta)) return Task.CompletedTask;
        if (fromMenu) _pageFlyout.Hide();
        if (GalleryResult(view)) FocusGalleryStage();
        return ChangePageAsync(delta, fromPagerButton: true);
    }

    private void PresentPageMenu(SearchMenuTarget target)
    {
        BooruSearchView view = target.View;
        bool gallery = GalleryResult(view);
        // The gallery's page controls live here; list and grid have them inline, and compact rows keep only ⏮ for the menu.
        if (_menuSteps.Number.Parent is Control steps) steps.IsVisible = gallery;
        PresentPageSteps(_menuSteps, view, compact: false, menu: true);
        _firstPageChoice.IsVisible = !gallery && !_inlineSteps.First.IsVisible;
        string first = Texts.T("booru.toolbar.firstPage");
        _firstPageChoice.Content = first;
        AutomationProperties.SetName(_firstPageChoice, first);
        _firstPageChoice.IsEnabled = view.Page > 1 && CanGoToPage(view, -1);

        _pageSizeLabel.Text = Texts.T("booru.ui.page.resultsPerPage");
        AutomationProperties.SetName(_pageSize, _pageSizeLabel.Text);
        int minimum = Config.BooruSearchPostsPerPageMinimum;
        int maximum = _model.Search.MaximumPostsPerPage(view);
        _presentingPageSize = true;
        try
        {
            _pageSize.ItemsSource = Enumerable.Range(minimum, maximum - minimum + 1).ToArray();
            _pageSize.SelectedItem = view.PagerLimits.PostsPerPage;
            _pageSize.IsEnabled = CanChangePageSize(view);
        }
        finally { _presentingPageSize = false; }
    }

    /// <summary>The last page when the source has told it (a short or empty page, a known end); null while more may follow.</summary>
    private static int? KnownLastPage(BooruSearchView view) =>
        view.LastResultPage ?? (view.IsEnd && !view.Rows.IsEmpty ? view.Page : null);

    /// <summary>
    /// Fills one set of page controls. "of N" only when N is known; while it is not, › reads "Load more" instead. A focused number field
    /// keeps what the user is typing.
    /// </summary>
    private void PresentPageSteps(PageSteps steps, BooruSearchView view, bool compact, bool menu)
    {
        int? last = KnownLastPage(view);
        bool previous = CanGoToPage(view, -1), next = CanGoToPage(view, 1);
        steps.First.IsEnabled = view.Page > 1 && previous;
        string firstLabel = Texts.T("booru.toolbar.firstPage");
        IconButtons.Apply(steps.First, WorkspaceIcons.ChevronsLeft, firstLabel);
        PresentPageTotal(steps, view, compact, menu);
        string page = last is { } of ? Texts.T("booru.toolbar.pageOf", view.Page.ToString("N0", Texts.Culture), of.ToString("N0", Texts.Culture))
            : Texts.T("booru.toolbar.page", view.Page.ToString("N0", Texts.Culture));
        AutomationProperties.SetName(steps.Number, page);
        steps.Number.PlaceholderText = Texts.T("booru.ui.page.jump");
        // A page change from elsewhere (an arrow, the shortcut) shows in a focused field too, unless the user is typing in it.
        if (!_editedPageFields.Contains(steps.Number) || !steps.Number.IsKeyboardFocusWithin)
        {
            bool selected = steps.Number.IsFocused && steps.Number.SelectedText == steps.Number.Text;
            ResetPageField(steps.Number);
            if (selected) steps.Number.SelectAll();
        }
        if (!menu) return;
        steps.Previous.IsEnabled = previous;
        steps.Next.IsEnabled = next;
        string previousLabel = Texts.T("booru.ui.page.previous");
        string nextLabel = Texts.T(last is null && next ? "booru.toolbar.loadMorePage" : "booru.ui.page.next");
        IconButtons.Apply(steps.Previous, "chevron-left", previousLabel);
        IconButtons.Apply(steps.Next, "chevron-right", nextLabel);
        foreach (Button button in new[] { steps.First, steps.Previous, steps.Next }) ToolTip.SetShowOnDisabled(button, true);
    }

    /// <summary>"of N" (compact "/N") beside the number field, only when N is known. The layout calls this too: the tier decides the form.</summary>
    private static void PresentPageTotal(PageSteps steps, BooruSearchView view, bool compact, bool menu)
    {
        int? last = KnownLastPage(view);
        steps.Total.IsVisible = (menu || steps.Number.IsVisible) && last is not null;
        steps.Total.Text = last is { } total
            ? compact ? "/" + total.ToString("N0", Texts.Culture) : Texts.T("booru.toolbar.pageTotal", total.ToString("N0", Texts.Culture))
            : null;
        AutomationProperties.SetName(steps.Total, steps.Total.Text);
    }

    private bool CanChangePageSize(BooruSearchView view) => SavePageSizeAsync is not null && !_savingPageSize && CanPage(view)
        && !_model.Search.IsPaused && _model.Search.MaximumPostsPerPage(view) > Config.BooruSearchPostsPerPageMinimum;

    private void OnPageSizeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_presentingPageSize || _pageMenuTarget is not { } target || !IsCurrentSearchMenuTarget(target)
            || !CanChangePageSize(target.View) || SavePageSizeAsync is not { } save || _pageSize.SelectedItem is not int size
            || size == target.View.PagerLimits.PostsPerPage) return;
        _savingPageSize = true;
        // Let the ComboBox finish committing its selection and closing its own popup.
        Dispatcher.UIThread.Post(() => OpenActions.Start(ApplyAsync, "booru.page.size"), DispatcherPriority.Input);

        async Task ApplyAsync()
        {
            try
            {
                if (!ReferenceEquals(target, _pageMenuTarget) || !IsCurrentSearchMenuTarget(target)) return;
                _pageFlyout.Hide();
                await save(size);
                BooruSearchModel search = _model.Search;
                if (IsCurrentSearchSurface() && ReferenceEquals(target.Tab, _tabs.SelectedItem)
                    && ReferenceEquals(target.Content, search.PreviewContent?.Snapshot))
                    await search.ChangePageSizeAsync(target.View.ResultRevision, size);
            }
            finally
            {
                _savingPageSize = false;
                if (_pageMenuTarget is { } openTarget) _pageSize.IsEnabled = CanChangePageSize(openTarget.View);
            }
        }
    }

    private static bool CanPage(BooruSearchView view) => view.ExecutedQuery is not null && !view.IsPostResult
        && (view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty || view.HasPreviousPage);

    private bool CanGoToPage(BooruSearchView view, int delta) =>
        !_model.Search.IsPaused && (delta < 0 ? view.HasPreviousPage : view.HasNextPage);

    private bool GalleryResult(BooruSearchView view) =>
        _resultView == BooruResultView.Gallery && _gallery.CurrentPostId is not null && !view.VisibleRows.IsEmpty;

    private Task MoveResultAsync(int delta)
    {
        if (!IsCurrentSearchSurface()) return Task.CompletedTask;
        BooruSearchView view = _model.Search.View;
        if (!GalleryResult(view))
            return CanGoToPage(view, delta) ? ChangePageAsync(delta) : Task.CompletedTask;
        if ((delta < 0 ? _previous : _next).IsEnabled) _gallery.Move(delta);
        return Task.CompletedTask;
    }

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _closed || ShortcutServiceCapturing() || !_pager.IsEffectivelyVisible || !_canPage || _pageFlyout.IsOpen
            || !IsSearchItem(_tabs.SelectedItem) || _mode.IsDropDownOpen) return;
        if (!IsCurrentSearchSurface() || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        bool pageChord = e.KeyModifiers == KeyModifiers.Alt && (e.Key is Key.PageUp or Key.PageDown)
            || e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Alt) && (e.Key is Key.Left or Key.Right)
                && ShortcutService.Current.Platform == ShortcutPlatform.MacOS;
        bool searchOwnsChord = pageChord && e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(_input);
        if (CommandRouter.IsNativeInput(e.Source, e.Key) && !searchOwnsChord) return;
        bool previous = ShortcutService.Current.Matches(e, "pagination.previous", "booru");
        if (!previous && !ShortcutService.Current.Matches(e, "pagination.next", "booru")) return;
        if (!CanGoToPage(_model.Search.View, previous ? -1 : 1)) return;
        e.Handled = true;
        OpenActions.Start(() => ChangePageAsync(previous ? -1 : 1), previous ? "pagination.previous" : "pagination.next");
    }

    private void RenderPager(BooruSearchView view)
    {
        _canPage = CanPage(view);
        if (_pageMenuTarget is { } target && (!_canPage || !IsCurrentSearchMenuTarget(target))) _pageFlyout.Hide();
        bool gallery = GalleryResult(view);
        bool inline = _canPage && !gallery;
        _refresh.IsEnabled = CanRefreshSearch(view);
        string refresh = CommandCatalog.Label(RefreshSearchCommand);
        ToolTip.SetTip(_refresh, refresh);
        ToolTip.SetShowOnDisabled(_refresh, true);
        AutomationProperties.SetName(_refresh, refresh);
        AutomationProperties.SetAcceleratorKey(_refresh, CommandCatalog.ShortcutTooltipDisplay(RefreshSearchCommand, "booru") ?? string.Empty);
        _position.IsVisible = _canPage;
        _postCounter.IsVisible = _canPage && gallery;
        _singlePostPosition.IsVisible = !_canPage && gallery;
        _previous.IsVisible = _next.IsVisible = _canPage;
        // Compact rows keep ‹ [n]/N › ⋯; the first page moves into the menu.
        _inlineSteps.First.IsVisible = inline && !_compactResults;
        _inlineSteps.Number.IsVisible = inline;
        if (!inline && _inlineSteps.Number.IsKeyboardFocusWithin) FocusSearchInput();
        _position.Content = gallery ? _positionLabel : _positionMore;
        bool previousPage = CanGoToPage(view, -1), nextPage = CanGoToPage(view, 1);
        bool focusedPrevious = _previous.IsFocused, focusedNext = _next.IsFocused;
        _previous.IsEnabled = gallery ? _gallery.PreviousButton.IsEnabled : previousPage;
        _next.IsEnabled = gallery ? _gallery.NextButton.IsEnabled : nextPage;
        if (gallery && (focusedPrevious && !_previous.IsEnabled || focusedNext && !_next.IsEnabled)) FocusGalleryStage();
        PresentNavigation(_previous, _next, gallery, loadMore: !gallery && nextPage && KnownLastPage(view) is null);
        if (gallery) PresentPageEnds();
        PresentPageSteps(_inlineSteps, view, _compactResults, menu: false);
        if (_pageFlyout.IsOpen && _pageMenuTarget is not null) PresentPageSteps(_menuSteps, view, compact: false, menu: true);
        RenderResultPosition(view, _compactResults);
    }

    private void RenderResultPosition(BooruSearchView view, bool compact)
    {
        bool gallery = GalleryResult(view);
        int index = _gallery.CurrentIndex + 1, count = _gallery.VisiblePostCount;
        string pageNumber = view.Page.ToString("N0", Texts.Culture);
        int? last = KnownLastPage(view);
        string page = last is { } of ? Texts.T("booru.toolbar.pageOf", pageNumber, of.ToString("N0", Texts.Culture))
            : Texts.T("booru.toolbar.page", pageNumber);
        // Gallery: "Page 3/20 ⌄" ("P. 3/20 ⌄" compact); without a known end only the page.
        string shown = last is { } end ? Texts.T("booru.toolbar.postCounter", pageNumber, end.ToString("N0", Texts.Culture)) : pageNumber;
        _positionLabel.Text = Texts.T(compact ? "booru.toolbar.pageShort" : "booru.toolbar.page", shown);
        _postCounter.Text = Texts.T("booru.toolbar.postCounter", index, count);
        string postName = Texts.T("booru.gallery.position", index, count);
        AutomationProperties.SetName(_postCounter, postName);
        ToolTip.SetTip(_postCounter, postName);
        _singlePostPosition.Text = Texts.T("booru.toolbar.postCounter", index, count);
        AutomationProperties.SetName(_singlePostPosition, postName);
        string label = page + " · " + Texts.T(gallery ? "booru.toolbar.changePage" : "booru.toolbar.pageOptions");
        string tip = _positionStatus is null ? label : label + Environment.NewLine + _positionStatus;
        if (view.PageLimitReached)
        {
            string limit = view.PagerLimits.Pages == Config.BooruSearchPagesMaximum
                ? Texts.T("booru.ui.page.providerLimit", view.ProviderName, view.PagerLimits.Pages)
                : Texts.T("booru.ui.page.limit", view.PagerLimits.Pages, view.PagerLimits.PostsPerPage);
            tip += Environment.NewLine + limit;
        }
        ToolTip.SetTip(_position, tip);
        AutomationProperties.SetName(_position, label);
        AutomationProperties.SetHelpText(_position, tip);
        // In the gallery only the stage announces (one announcement per post); the page menu stays quiet there.
        if (gallery) AutomationProperties.SetLiveSetting(_position, AutomationLiveSetting.Off);
    }

    /// <summary>At the first or last post the disabled arrow says how to reach the other page (no arrow turns into a page change).</summary>
    private void PresentPageEnds()
    {
        foreach ((Button button, string command, string key) in new[]
                 { (_previous, "pagination.previous", "booru.gallery.pageEnd.previous"), (_next, "pagination.next", "booru.gallery.pageEnd.next") })
        {
            if (button.IsEnabled) continue;
            string? shortcut = CommandCatalog.ShortcutTooltipDisplay(command, "booru");
            string tip = shortcut is null ? Texts.T(key + "NoKey") : Texts.T(key, shortcut);
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetHelpText(button, tip);
        }
    }

    private static void PresentNavigation(Button previous, Button next, bool gallery, bool loadMore = false)
    {
        string context = gallery ? CommandCatalog.BooruInlineGallery : "booru";
        Present(previous, "chevron-left", gallery ? "gallery.previous" : "pagination.previous");
        // While the last page is unknown, › says "Load more" instead of naming a count.
        Present(next, "chevron-right", gallery ? "gallery.next" : "pagination.next", loadMore ? Texts.T("booru.toolbar.loadMorePage") : null);

        void Present(Button button, string icon, string command, string? name = null)
        {
            string label = name ?? CommandCatalog.Label(command);
            IconButtons.Apply(button, icon, label);
            string tip = CommandBindings.Tooltip(command, visibleLabel: label, keyContext: context);
            ToolTip.SetTip(button, tip);
            ToolTip.SetShowOnDisabled(button, true);
            AutomationProperties.SetHelpText(button, tip);
        }
    }
}
