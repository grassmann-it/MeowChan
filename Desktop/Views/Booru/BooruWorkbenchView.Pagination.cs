using System;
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
    private readonly StackPanel _pagerRow = new() { Name = "BooruPagerRow", MinWidth = 216, Spacing = WorkspaceMetrics.Space4 };
    private readonly Button _position = new() { Name = "BooruResultPosition" };
    // Gallery: the arrows page through the posts and the counter between them names their range ("13/20"); the page menu stands
    // apart without arrows. List and grid: the arrows turn pages around the page menu (booru-design-final 3.2).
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
    private readonly StackPanel _pageChoices = new();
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
    private readonly TextBox _jumpPage = new() { Name = "BooruPageNumber" };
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
    private bool _savingPageSize;

    internal Func<int, Task>? SavePageSizeAsync { get; set; }

    private sealed record SearchMenuTarget(object? Tab, BooruSearchView View, BooruContentProfileSnapshot? Content);
    private SearchMenuTarget CaptureSearchMenuTarget() =>
        new(_tabs.SelectedItem, _model.Search.View, _model.Search.PreviewContent?.Snapshot);

    private bool IsCurrentSearchSurface() =>
        !_closed && IsEffectivelyVisible && Body.IsEffectivelyEnabled && IsSearchItem(_tabs.SelectedItem)
        && _tabs.SelectedItem is TabItem selected
        && (selected.Tag is int id ? SearchTabs.ActiveId == id : SearchTabs.ActiveId is null);

    private bool IsCurrentSearchMenuTarget(SearchMenuTarget target) => IsCurrentSearchSurface()
        && ReferenceEquals(target.Tab, _tabs.SelectedItem) && ReferenceEquals(target.View, _model.Search.View)
        && ReferenceEquals(target.Content, _model.Search.PreviewContent?.Snapshot);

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
            || CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        EffectiveShortcutBindings bindings = ShortcutService.Current;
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

    private string WatchSearchHint(BooruSearchView view) => Texts.T(_model.Watchers.View.Creating ? "booru.ui.watcher.creating"
        : _model.Search.WatchersWithheld(view) ? "booru.ui.watcher.createWithheld"
        : view.Mode == BooruInputMode.Post ? "booru.ui.watcher.createNeedsTags"
        : "booru.ui.watcher.createInvalidTags");

    private void InitializePager()
    {
        AutomationProperties.SetAutomationId(_pagerRow, _pagerRow.Name);
        AutomationProperties.SetAutomationId(_previous, PreviousName);
        AutomationProperties.SetAutomationId(_next, NextName);
        AutomationProperties.SetAutomationId(_pageSummary, _pageSummary.Name);
        AutomationProperties.SetAutomationId(_jumpPage, _jumpPage.Name);
        AutomationProperties.SetAutomationId(_pageSize, "BooruResultsPerPage");
        Grid pageSizeRow = new()
        {
            ColumnDefinitions = new("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Margin = new Thickness(WorkspaceMetrics.Space4, 0), Children = { _pageSizeLabel, _pageSize }
        };
        Grid.SetColumn(_pageSize, 1);
        _jumpPage.Margin = new Thickness(WorkspaceMetrics.Space4, 0);
        _pagerRow.Children.AddRange([_pageSummary, _pageChoices, _jumpPage, pageSizeRow]);
        _pageFlyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft, Content = _pagerRow,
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
            PresentPageChoices(target);
        };
        _pageFlyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_pageFlyout.IsOpen) _jumpPage.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        _pageFlyout.Closed += (_, _) =>
        {
            var target = _pageMenuTarget;
            _pageMenuTarget = null;
            _jumpPage.Text = string.Empty;
            SetJumpError(null);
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
        foreach (Button button in new[] { _previous, _next, _position })
        {
            button[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
            button.MinHeight = button.MinWidth = 0;
            button.Padding = default;
        }
        _pager.ColumnDefinitions = new("Auto,Auto,Auto,Auto");
        Grid.SetColumn(_position, 1);
        Grid.SetColumn(_postCounter, 1);
        Grid.SetColumn(_singlePostPosition, 1);
        Grid.SetColumn(_next, 2);
        _pager.Children.AddRange([_previous, _position, _postCounter, _singlePostPosition, _next]);

        _jumpPage.TextChanging += (_, _) => SetJumpError(null);
        _jumpPage.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            OpenActions.Start(JumpAsync, "booru.page.jump");
        }, RoutingStrategies.Tunnel);
        _pageSize.SelectionChanged += OnPageSizeChanged;
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnResultToolsKeyDown;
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

    private void SetJumpError(string? error)
    {
        _jumpPage.Classes.Set("workspace-invalid", error is not null);
        AutomationProperties.SetHelpText(_jumpPage, error);
        ToolTip.SetTip(_jumpPage, error);
    }

    private Task JumpAsync()
    {
        if (_pageMenuTarget is not { } target || !IsCurrentSearchMenuTarget(target)) return Task.CompletedTask;
        BooruPageJumpEvaluation eval = EvaluateJump(_jumpPage.Text, target.View);
        if (eval.TargetPage is { } page) return ChangePageFromFlyoutAsync(target, page);
        SetJumpError(JumpFeedbackText(eval));
        return Task.CompletedTask;
    }

    private Task ChangePageFromFlyoutAsync(SearchMenuTarget target, int page)
    {
        int delta = page - target.View.Page;
        if (!ReferenceEquals(target, _pageMenuTarget) || !IsCurrentSearchMenuTarget(target)
            || delta == 0 || !CanGoToPage(target.View, delta)) return Task.CompletedTask;
        _pageFlyout.Hide();
        if (GalleryResult(target.View)) FocusGalleryStage();
        return ChangePageAsync(delta, fromPagerButton: true);
    }

    private void PresentPageChoices(SearchMenuTarget target)
    {
        BooruSearchView view = target.View;
        _pageChoices.Children.Clear();
        int? lastPage = view.LastResultPage ?? (view.IsEnd && !view.Rows.IsEmpty ? view.Page : null);
        if (lastPage is { } last)
        {
            foreach (int page in new[] { 1, view.Page - 1, view.Page, view.Page + 1, last }
                         .Where(page => page >= 1 && page <= last).Distinct().Order())
            {
                AddChoice(page, Texts.T("booru.toolbar.page", page), "BooruPageChoice:" + page.ToString(CultureInfo.InvariantCulture));
            }
        }
        else if (CanGoToPage(view, 1))
            AddChoice(view.Page + 1, Texts.T("booru.ui.page.loadMore"), "BooruLoadMorePages");
        _pageChoices.IsVisible = _pageChoices.Children.Count > 0;

        string jump = Texts.T("booru.ui.page.jump");
        _jumpPage.PlaceholderText = jump;
        AutomationProperties.SetName(_jumpPage, jump);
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

        void AddChoice(int page, string label, string id)
        {
            bool current = page == view.Page;
            Button choice = new()
            {
                Content = label,
                IsEnabled = !current && CanGoToPage(view, page - view.Page),
                [!ThemeProperty] = new DynamicResourceExtension("Workspace.ChoiceAction")
            };
            choice.Classes.Set("current", current);
            AutomationProperties.SetAutomationId(choice, id);
            AutomationProperties.SetName(choice, label);
            if (current) AutomationProperties.SetItemStatus(choice, Texts.T("archive.currentPage"));
            choice.Click += (_, _) => OpenActions.Start(() => ChangePageFromFlyoutAsync(target, page), "booru.page.choose");
            _pageChoices.Children.Add(choice);
        }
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
        if (CommandRouter.IsNativeInput(e.Source, e.Key) || !IsCurrentSearchSurface()
            || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        bool previous = ShortcutService.Current.Matches(e, "pagination.previous", "booru");
        if (!previous && !ShortcutService.Current.Matches(e, "pagination.next", "booru")) return;
        if (!CanGoToPage(_model.Search.View, previous ? -1 : 1)) return;
        e.Handled = true;
        OpenActions.Start(() => ChangePageAsync(previous ? -1 : 1), previous ? "pagination.previous" : "pagination.next");
    }

    private void RenderPager(BooruSearchView view)
    {
        if (_pageMenuTarget is { } target && !IsCurrentSearchMenuTarget(target)) _pageFlyout.Hide();
        _canPage = CanPage(view);
        bool gallery = GalleryResult(view);
        // The slot stays reserved on a search tab without hits (the row lays it out); only its content comes and goes.
        _pager.IsVisible = _canPage || gallery;
        _position.IsVisible = _canPage;
        _postCounter.IsVisible = _canPage && gallery;
        _singlePostPosition.IsVisible = !_canPage && gallery;
        _previous.IsVisible = _next.IsVisible = _canPage;
        PlacePageMenu(gallery && _canPage);
        bool previousPage = CanGoToPage(view, -1), nextPage = CanGoToPage(view, 1);
        bool focusedPrevious = _previous.IsFocused, focusedNext = _next.IsFocused;
        _previous.IsEnabled = gallery ? _gallery.PreviousButton.IsEnabled : previousPage;
        _next.IsEnabled = gallery ? _gallery.NextButton.IsEnabled : nextPage;
        if (gallery && (focusedPrevious && !_previous.IsEnabled || focusedNext && !_next.IsEnabled)) FocusGalleryStage();
        PresentNavigation(_previous, _next, gallery);
        if (gallery) PresentPageEnds();
        RenderResultPosition(view, _compactResults);
    }

    private void RenderResultPosition(BooruSearchView view, bool compact)
    {
        bool gallery = GalleryResult(view);
        int index = _gallery.CurrentIndex + 1, count = _gallery.VisiblePostCount;
        string page = Texts.T("booru.toolbar.page", view.Page);
        _positionLabel.Text = compact ? Texts.T("booru.toolbar.pageShort", view.Page) : page;
        _postCounter.Text = Texts.T("booru.toolbar.postCounter", index, count);
        string postName = Texts.T("booru.gallery.position", index, count);
        AutomationProperties.SetName(_postCounter, postName);
        ToolTip.SetTip(_postCounter, postName);
        _singlePostPosition.Text = Texts.T("booru.toolbar.postCounter", index, count);
        AutomationProperties.SetName(_singlePostPosition, postName);
        string label = page + " · " + Texts.T("booru.toolbar.changePage");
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

    /// <summary>Gallery: the page menu stands after the post arrows (tab order ‹, counter, ›, page); else it sits between the page arrows.</summary>
    private void PlacePageMenu(bool apart)
    {
        Grid.SetColumn(_position, apart ? 3 : 1);
        int wanted = apart ? _pager.Children.Count - 1 : 1;
        int current = _pager.Children.IndexOf(_position);
        if (current >= 0 && current != wanted) _pager.Children.Move(current, wanted);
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

    private static void PresentNavigation(Button previous, Button next, bool gallery)
    {
        string context = gallery ? CommandCatalog.BooruInlineGallery : "booru";
        Present(previous, "chevron-left", gallery ? "gallery.previous" : "pagination.previous");
        Present(next, "chevron-right", gallery ? "gallery.next" : "pagination.next");

        void Present(Button button, string icon, string command)
        {
            string label = CommandCatalog.Label(command);
            IconButtons.Apply(button, icon, label);
            string tip = CommandBindings.Tooltip(command, visibleLabel: label, keyContext: context);
            ToolTip.SetTip(button, tip);
            ToolTip.SetShowOnDisabled(button, true);
            AutomationProperties.SetHelpText(button, tip);
        }
    }
}
