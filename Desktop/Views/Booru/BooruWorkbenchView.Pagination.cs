using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.PluginHost.Sources.Booru;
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
    private readonly Button _refresh = new() { Name = "BooruRefresh", Classes = { "bar-flat" } };
    private readonly Border _refreshSlot = new();
    private readonly Border _navigationSlot = new() { Name = "BooruNavigationSlot" };
    private readonly Border _viewSlot = new() { Name = "BooruViewSlot" };
    private readonly StackPanel _resultSlots = new() { Name = "BooruResultSlots", Orientation = Orientation.Horizontal };
    private readonly StackPanel _pager = new()
    {
        Name = "BooruResultNavigation", Orientation = Orientation.Horizontal, Spacing = ToolbarGap,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly PageStepper _pageStepper = new("Booru", PreviousName, NextName);
    private readonly ItemStepper _itemStepper = new("BooruItemStepper", "BooruPreviousItem", "BooruNextItem");
    private ContextMenuHost? _previousPageMenu;
    private SearchMenuTarget? _previousPageMenuTarget;
    private PointerFocusReclaim? _inlineToolbarFocus;
    private bool _canPage;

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
        AutomationProperties.SetAutomationId(_pager, _pager.Name);
        AutomationProperties.SetControlTypeOverride(_pager, Avalonia.Automation.Peers.AutomationControlType.Group);
        AutomationProperties.SetAutomationId(_viewSlot, _viewSlot.Name);
        _pager.Children.AddRange([_itemStepper, _pageStepper]);
        _navigationSlot.Child = _pager;
        _viewBar.HorizontalAlignment = HorizontalAlignment.Right;
        _viewBar.VerticalAlignment = VerticalAlignment.Center;
        _viewSlot.Child = _viewBar;
        _refreshSlot.Child = _refresh;
        _resultSlots.Children.AddRange([_selectionSlot, _navigationSlot, _viewSlot]);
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
        SyncToolbarTrailingSlots();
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
            () => OpenActions.Start(() => DownloadSelectedOriginalsAsync(target), "booru.selection.download-originals"),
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
        bool allowFromSearchInput = searchInput && !_input.IsComposing;
        string context = e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Contains(_gallery)
            ? CommandCatalog.BooruInlineGallery : "booru";
        if ((!native || allowFromSearchInput) && CanRefreshSearch(_model.Search.View)
            && bindings.Matches(e, RefreshSearchCommand, context))
        {
            e.Handled = true;
            OpenActions.Start(RefreshSearchAsync, RefreshSearchCommand);
            return;
        }
        if (native && !allowFromSearchInput) return;
        if (MatchesSearchShortcut(e, WatchSearchCommand, bindings))
        {
            e.Handled = true;
            DismissLocalTags();
            OpenActions.Start(CreateCurrentWatcherAsync, WatchSearchCommand);
        }
        else if (MatchesSearchShortcut(e, DownloadAllCommand, bindings))
        {
            e.Handled = true;
            DismissLocalTags();
            if (!CancelCurrentBulk(pageOnly: false))
                OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: false), DownloadAllCommand);
        }
    }

    private bool CanRefreshSearch(BooruSearchView view) =>
        !view.NeedsLoad && _model.Search.CanRefresh(view) && !BooruText.SearchShowsRepair(view, _repair);

    private string RefreshSearchUnavailableReason(BooruSearchView view, string? pause) =>
        BooruText.SearchShowsRepair(view, _repair) ? BooruText.RepairStatus(_repair, view.ProviderName)
        : view.IsBusy || view.RequiresAccount ? BooruText.SearchStatus(view, paused: false)
        : pause ?? (_model.Search.IsBound(view) && _model.Search.PreviewContent?.HasChoice == false
            ? Texts.T("booru.content.prompt") : Texts.T("booru.ui.status.unavailable"));

    private Task RefreshSearchAsync()
    {
        BooruSearchView view = _model.Search.View;
        if (!IsCurrentSearchSurface() || !CanRefreshSearch(view)) return Task.CompletedTask;
        DismissLocalTags();
        return _model.Search.RefreshAsync(view.ResultRevision);
    }

    private string WatchSearchHint(BooruSearchView view) => Texts.T(_model.Watchers.View.Creating ? "booru.ui.watcher.creating"
        : _model.Search.WatchersWithheld(view) ? "booru.ui.watcher.createWithheld"
        : view.Mode == BooruInputMode.Post ? "booru.ui.watcher.createNeedsTags"
        : "booru.ui.watcher.createInvalidTags");

    private void InitializePager()
    {
        _pageStepper.Step += delta => OpenActions.Start(() => GoToPageAsync(_model.Search.View.Page + delta), "booru.page.step");
        _previousPageMenu = new ContextMenuHost(_pageStepper.Previous, ComposePreviousPageMenu, () =>
        {
            if (_pageStepper.Previous.IsEffectivelyVisible) _pageStepper.Previous.Focus();
        });
        _pageStepper.Jump += page => OpenActions.Start(() => GoToPageAsync(page), "booru.page.jump");
        _pageStepper.EvaluateJump = text =>
        {
            BooruSearchView view = _model.Search.View;
            if (view.IsBusy) return (null, null);
            if (!IsCurrentSearchSurface() || !CanPage(view) || _model.Search.PauseEnd(view) is not null)
                return (null, Texts.T("booru.pageJump.unavailable"));
            BooruPageJumpEvaluation result = EvaluateJump(text, view);
            return (result.TargetPage, JumpFeedbackText(result));
        };
        _itemStepper.Step += MoveItem;
        _refresh.Click += (_, _) => OpenActions.Start(RefreshSearchAsync, RefreshSearchCommand);
        string icon = CommandCatalog.Get(RefreshSearchCommand).Icon;
        _refresh.Content = CommandBindings.ButtonIcon(icon, 16, byKey: true);
        IconButtons.Record(_refresh, icon);
        AutomationProperties.SetAutomationId(_refresh, _refresh.Name);
        _refresh[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        _refresh.MinHeight = _refresh.MinWidth = 0;
        _refresh.Padding = default;
        _refresh.HorizontalContentAlignment = HorizontalAlignment.Center;
        _refresh.VerticalContentAlignment = VerticalAlignment.Center;
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnResultToolsKeyDown;
    }

    private ContextMenuBuilder? ComposePreviousPageMenu()
    {
        if (!IsCurrentSearchSurface() || !_canPage) return null;
        SearchMenuTarget target = CaptureSearchMenuTarget();
        _previousPageMenuTarget = target;
        BooruSearchView view = target.View;
        bool CanFirst() => ReferenceEquals(_previousPageMenuTarget, target) && IsCurrentSearchMenuTarget(target)
            && CanGoToPage(_model.Search.View, -1) && _model.Search.View.Page > 1;
        string? reason = CanFirst() ? null
            : _model.Search.IsPaused ? BooruText.SearchStatus(view, paused: true)
            : view.Page <= 1 ? Texts.T("booru.toolbar.firstPage") : null;
        return new ContextMenuBuilder()
            .Named(Texts.T("booru.nav.page"))
            .Item("booru.page.first", Texts.T("booru.toolbar.firstPage"),
                () => OpenActions.Start(() => GoToPageAsync(1), "booru.page.first"),
                availableWhen: CanFirst, reason: reason, icon: "corner-up-left");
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
        BooruPageJumpKind.AboveMaximum => Texts.T("booru.pageJump.aboveMaximum", eval.MaximumPage),
        BooruPageJumpKind.Unavailable => Texts.T("booru.pageJump.unavailable"),
        _ => null
    };

    private (BooruResultRevision Revision, int Page, bool FromEnd)? _sidebarPageEntry;

    private Task GoToPageAsync(int page, bool fromSidebar = false)
    {
        if (!IsCurrentSearchSurface()) return Task.CompletedTask;
        BooruSearchView view = _model.Search.View;
        int delta = page - view.Page;
        if (page < 1 || delta == 0 || !CanGoToPage(view, delta)) return Task.CompletedTask;
        if (_resultView == BooruResultView.Gallery) FocusGalleryStage();
        return ChangePageAsync(delta, fromPagerButton: !fromSidebar, expected: view.ResultRevision, fromSidebar: fromSidebar);
    }

    private static int? KnownLastPage(BooruSearchView view) =>
        view.LastResultPage ?? (view.IsEnd || view.PageLimitReached ? view.Page : null);

    private static bool AtLastPage(BooruSearchView view) => KnownLastPage(view) is { } last && view.Page >= last;

    private string PageLimitText(BooruSearchView view) =>
        _model.Search.ProfileFor(view) is { } profile && view.PagerLimits.Pages >= BooruEndpointPolicy.MaximumPage(profile)
        ? Texts.T("booru.ui.page.providerLimit", view.ProviderName, view.PagerLimits.Pages)
        : Texts.T("booru.ui.page.limit", view.PagerLimits.Pages, view.PagerLimits.PostsPerPage);

    private static bool CanPage(BooruSearchView view) => view.ExecutedQuery is not null && !view.IsPostResult
        && (view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty || view.HasPreviousPage);

    private bool CanGoToPage(BooruSearchView view, int delta) =>
        !_model.Search.IsPaused && (delta < 0 ? view.HasPreviousPage : view.HasNextPage);

    private bool GalleryResult(BooruSearchView view) =>
        _resultView == BooruResultView.Gallery && _gallery.CurrentPostId is not null && !view.VisibleRows.IsEmpty;

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _closed || ShortcutServiceCapturing() || !_pageStepper.IsEffectivelyVisible || !_canPage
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
        if (!_canPage && _pageStepper.Number.IsKeyboardFocusWithin)
        {
            if (GalleryResult(view)) FocusGalleryStage();
            else FocusSearchInput();
        }
        if (_previousPageMenuTarget is { } previousTarget && !IsCurrentSearchMenuTarget(previousTarget))
        {
            _previousPageMenuTarget = null;
            _previousPageMenu?.Close();
        }
        _pageStepper.IsVisible = _canPage;
        _refresh.IsVisible = !view.NeedsLoad && (view.ExecutedQuery is not null || view.ExecutedPostId is not null);
        _refresh.IsEnabled = CanRefreshSearch(view);
        string? pause = _model.Search.PauseEnd(view) is not null ? BooruText.SearchStatus(view, paused: true) : null;
        string refresh = CommandCatalog.Label(RefreshSearchCommand);
        string? refreshReason = _refresh.IsVisible && !_refresh.IsEnabled ? RefreshSearchUnavailableReason(view, pause) : null;
        string refreshTip = CommandBindings.Tooltip(RefreshSearchCommand, unavailableReason: refreshReason, keyContext: "booru");
        ToolTip.SetTip(_refresh, refreshTip);
        ToolTip.SetShowOnDisabled(_refresh, true);
        AutomationProperties.SetName(_refresh, refresh);
        AutomationProperties.SetAcceleratorKey(_refresh, CommandCatalog.ShortcutTooltipDisplay(RefreshSearchCommand, "booru") ?? string.Empty);
        AutomationProperties.SetHelpText(_refresh, refreshTip);

        _pageStepper.Reserve("999/999");
        int? knownLast = KnownLastPage(view);
        string? last = knownLast?.ToString(Texts.Culture);
        string? formattedLast = knownLast?.ToString("N0", Texts.Culture);
        string number = view.Page.ToString(Texts.Culture);
        string description = formattedLast is null
            ? Texts.T("booru.toolbar.page", number)
            : Texts.T("booru.toolbar.pageOf", number, formattedLast);
        string fieldName = Texts.T("booru.nav.pageField");
        if (_canPage) fieldName += " · " + description;
        _pageStepper.Present(number, last, fieldName, _canPage ? Texts.T("booru.toolbar.pageNumberHint") : null, description);
        bool previous = CanGoToPage(view, -1), next = CanGoToPage(view, 1);
        string first = Texts.T("booru.toolbar.firstPage");
        string? previousReason = previous ? null : pause ?? (view.Page == 1 ? first : null);
        string? nextReason = next ? null : view.PageLimitReached ? PageLimitText(view)
            : AtLastPage(view) ? Texts.T("booru.gallery.endCard.last") : pause;
        NavStepper.PresentArrow(_pageStepper.Previous, previous, "pagination.previous", "booru", previousReason);
        NavStepper.PresentArrow(_pageStepper.Next, next, "pagination.next", "booru", nextReason);
        RenderItemStepper(view);
    }

    private void RenderItemStepper(BooruSearchView view)
    {
        var rows = view.VisibleRows;
        int maximum = Config.BooruSearchPostsPerPageMaximum;
        _itemStepper.Reserve($"{maximum}/{maximum}");
        _itemStepper.IsVisible = !rows.IsEmpty;
        _pager.IsVisible = _pageStepper.IsVisible || _itemStepper.IsVisible;
        if (!_itemStepper.IsVisible) return;
        int index = CurrentItemIndex(rows);
        _itemStepper.Present(index + 1, rows.Length, Texts.T("detail.postImage", index + 1, rows.Length),
            _selectedResults.Contains(rows[index].Post.PostId));
        Button? focused = _itemStepper.Previous.IsFocused ? _itemStepper.Previous : _itemStepper.Next.IsFocused ? _itemStepper.Next : null;
        NavStepper.PresentArrow(_itemStepper.Previous, index > 0, "gallery.previous", CommandCatalog.BooruInlineGallery,
            index == 0 ? ItemPageEnd(view, -1) : null);
        NavStepper.PresentArrow(_itemStepper.Next, index < rows.Length - 1, "gallery.next", CommandCatalog.BooruInlineGallery,
            index == rows.Length - 1 ? ItemPageEnd(view, 1) : null);
        if (focused is { IsEnabled: false }) FocusGalleryStage();
    }

    private int CurrentItemIndex(ImmutableArray<BooruResultRowView> rows)
    {
        string? active = _resultView == BooruResultView.Gallery ? _gallery.CurrentPostId : _cursorPostId;
        // The first visible hit is the starting position until the user moves the cursor.
        return Math.Max(0, rows.IndexWhere(row => row.Post.PostId == active));
    }

    private string ItemPageEnd(BooruSearchView view, int delta)
    {
        if (delta > 0 && view.PageLimitReached) return PageLimitText(view);
        if (delta > 0 && AtLastPage(view)) return Texts.T("booru.gallery.endCard.last");
        if (!CanGoToPage(view, delta)) return _model.Search.IsPaused ? BooruText.SearchStatus(view, paused: true)
            : CommandCatalog.Label(delta < 0 ? "gallery.first" : "gallery.last");
        string command = delta < 0 ? "pagination.previous" : "pagination.next";
        string key = delta < 0 ? "booru.gallery.pageEnd.previous" : "booru.gallery.pageEnd.next";
        return CommandCatalog.ShortcutTooltipDisplay(command, "booru") is { } shortcut ? Texts.T(key, shortcut) : Texts.T(key + "NoKey");
    }

    private void MoveItem(int delta)
    {
        if (!IsCurrentSearchSurface() || !_itemStepper.IsEffectivelyVisible
            || !(delta < 0 ? _itemStepper.Previous : _itemStepper.Next).IsEnabled) return;
        if (_resultView == BooruResultView.Gallery)
        {
            _gallery.Move(delta);
            return;
        }
        var rows = _model.Search.View.VisibleRows;
        int next = CurrentItemIndex(rows) + delta;
        if (next < 0 || next >= rows.Length) return;
        string post = rows[next].Post.PostId;
        SetCursor(post, requestSidebarSample: true);
        ResultCards.FirstOrDefault(card => card.Name == "BooruResult:" + post)?.BringIntoView();
    }
}
