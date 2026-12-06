using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
    internal const string JumpHintName = "BooruPageJumpHint";

    private readonly StackPanel _pagerRow = new() { Name = "BooruPagerRow", HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false };
    private readonly TextBox _jumpPage = new() { Width = 64, MaxLength = 4 };
    private readonly Button _jump = new();
    private readonly TextBlock _jumpHint = new()
    {
        Name = JumpHintName,
        Classes = { "workspace-error" },
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        IsVisible = false
    };
    private BooruResultRevision? _jumpRevision;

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

    private readonly Button _resultMenuButton = new() { Name = "BooruResultToolsMenu" };
    private ContextMenuHost _resultMenu = null!;
    private SearchMenuTarget? _resultMenuTarget;
    private bool _resultMenuBulkRunning;
    private readonly Button _clearResultSelection = new() { Name = "BooruClearSelection" };
    private readonly TextBlock _resultSelectionCount = new()
    {
        Name = "BooruSelectionCount", Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _resultSelection = new()
    {
        Name = "BooruSelectionBar", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
        HorizontalAlignment = HorizontalAlignment.Right, IsVisible = false
    };
    private (int? Tab, long Result, int Page, string Source, string Instance) _selectionPage;

    private static (int?, long, int, string, string) SelectionPage(BooruSearchView view) =>
        (view.ResultRevision.TabId, view.ResultId, view.Page, view.ProviderId, view.InstanceId);

    private Control BuildResultTools()
    {
        WrapPanel views = BuildResultViewBar();
        views.Children.Remove(_loadFilter);
        views.Children.Remove(_downloadPage);

        PopupToggle.Prepare(_resultMenuButton);
        _resultMenuButton.Focusable = true;
        _resultMenu = new ContextMenuHost(_resultMenuButton, ComposeResultToolsMenu, FocusSearchInput, toggle: true);
        _resultMenuButton.Click += (_, _) => _resultMenu.Activate();
        WrapPanel filters = new()
        {
            ItemSpacing = WorkspaceTokens.Space(8), LineSpacing = WorkspaceTokens.Space(4),
            VerticalAlignment = VerticalAlignment.Center, Children = { _loadFilter, _resultMenuButton }
        };

        AutomationProperties.SetAutomationId(_resultSelection, _resultSelection.Name);
        AutomationProperties.SetAutomationId(_resultSelectionCount, _resultSelectionCount.Name);
        AutomationProperties.SetAutomationId(_clearResultSelection, _clearResultSelection.Name);
        AutomationProperties.SetLiveSetting(_resultSelectionCount, AutomationLiveSetting.Polite);
        _clearResultSelection.Click += (_, _) =>
        {
            if (!IsCurrentSearchSurface() || _selectionPage != SelectionPage(_model.Search.View)) return;
            _selectedResults.Clear();
            Render(force: true);
            if (_cursorPostId is { } cursor) FocusHit(cursor);
            else FocusSearchInput();
        };
        _resultSelection.Children.AddRange([_resultSelectionCount, _clearResultSelection]);
        WrapPanel resultScopes = new()
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            ItemSpacing = WorkspaceTokens.Space(8), LineSpacing = WorkspaceTokens.Space(4),
            Children = { _pagerRow, _resultSelection }
        };
        _pagerRow.Margin = _resultSelection.Margin = new Thickness(0, WorkspaceTokens.Space(8), 0, 0);

        Grid.SetColumn(views, 1);
        Grid.SetRow(resultScopes, 1);
        Grid.SetColumnSpan(resultScopes, 2);
        return new Grid
        {
            Name = "BooruResultTools",
            ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto"),
            ColumnSpacing = WorkspaceTokens.Space(8), Children = { filters, views, resultScopes }
        };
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
        _resultSelection.IsVisible = _selectedResults.Count > 0;
        _resultSelectionCount.Text = MediaLibraryCatalog.SelectionCount(_selectedResults.Count);
        IconButtons.Apply(_clearResultSelection, "x", Texts.T("media.selection.clear"));
    }

    private void RenderResultTools(BooruSearchView view)
    {
        if (_resultMenuTarget is { } target && !IsCurrentResultMenuTarget(target)) _resultMenu.Close();
        bool showWatch = _model.Search.SupportsWatchers(view);
        bool showDownloads = view.ExecutedQuery is not null && !view.IsPostResult;
        _resultMenuButton.IsVisible = showWatch || showDownloads;
        string label = Texts.T("viewer.favorites.searchApplied") + " · " + Texts.T("plugins.actions");
        _resultMenuButton.Content = label;
        AutomationProperties.SetName(_resultMenuButton, label);
        ToolTip.SetTip(_resultMenuButton, label);
        if (IconButtons.KeyOf(_resultMenuButton) != "more-horizontal")
            CommandBindings.ShowIconBeforeText(_resultMenuButton, "more-horizontal", wrapLabel: true);
    }

    private bool IsCurrentResultMenuTarget(SearchMenuTarget target) =>
        ReferenceEquals(target, _resultMenuTarget) && IsCurrentSearchMenuTarget(target)
        && _resultMenuBulkRunning == _model.Search.Bulk.IsRunning;

    private ContextMenuBuilder? ComposeResultToolsMenu()
    {
        if (!IsCurrentSearchSurface()) return null;
        SearchMenuTarget target = CaptureSearchMenuTarget();
        _resultMenuTarget = target;
        _resultMenuBulkRunning = _model.Search.Bulk.IsRunning;
        BooruSearchView view = target.View;
        BooruSearchModel search = _model.Search;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(_resultMenuButton) ?? string.Empty);

        if (search.SupportsWatchers(view))
        {
            bool CanWatch() => IsCurrentResultMenuTarget(target) && CanCreateCurrentWatcher();
            string watch = Texts.T("booru.tabs.watchShort");
            if (view.Parsed.Canonical is { Length: > 0 } query) watch += " · " + query;
            menu.Command(WatchSearchCommand, () => OpenActions.Start(CreateCurrentWatcherAsync, WatchSearchCommand),
                label: watch, reason: CanWatch() ? null : WatchSearchHint(view),
                availableWhen: CanWatch, keyContext: "booru");
        }

        if (view.ExecutedQuery is null || view.IsPostResult) return menu;

        BooruBulkView bulk = search.Bulk;
        string? blocked = !bulk.IsRunning ? search.IsPaused ? BooruText.SearchStatus(view, paused: true) : null
            : bulk.TabId != SearchTabs.ActiveId ? Texts.T("booru.bulk.otherTab", bulk.Query)
            : bulk.PageOnly ? Texts.T("booru.bulk.pageRunning", bulk.PageNumber ?? 1, bulk.Query, bulk.Found, bulk.Queued)
            : Texts.T("booru.bulk.running", bulk.Query, bulk.PagesRead, bulk.PagerLimits.Pages, bulk.Found, bulk.Queued);
        string page = Texts.T("booru.bulk.pageButton") + " · " + view.Rows.Length.ToString("N0", Texts.Culture);
        menu.Section().Item("booru.search.download-page", page,
            () => OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: true), "booru.search.download-page"),
            availableWhen: () => IsCurrentResultMenuTarget(target) && search.CanDownloadPage,
            reason: blocked ?? (search.CanDownloadPage ? null : Texts.T("booru.bulk.needsSearch")),
            tooltip: Texts.T("booru.bulk.pageHint"), icon: "download");
        string all = Texts.T("booru.bulk.button");
        if (view.Page == 1 && view.IsEnd && view.Status is BooruSearchStatus.Results or BooruSearchStatus.Empty)
            all += " · " + view.Rows.Length.ToString("N0", Texts.Culture);
        menu.Command(DownloadAllCommand, () => OpenActions.Start(() => DownloadCurrentResultsAsync(pageOnly: false), DownloadAllCommand),
            label: all, availableWhen: () => IsCurrentResultMenuTarget(target) && search.CanDownloadAll,
            reason: blocked ?? (search.CanDownloadAll ? null : Texts.T("booru.bulk.needsSearch")), keyContext: "booru");
        return menu;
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
        AutomationProperties.SetAutomationId(_pageInfo, "BooruPageInfo");
        AutomationProperties.SetAutomationId(_bottomBar, "BooruResultsFooter");
        AutomationProperties.SetAutomationId(_jumpPage, "BooruPageNumber");
        AutomationProperties.SetAutomationId(_jump, "BooruPageJump");
        AutomationProperties.SetAutomationId(_jumpHint, JumpHintName);
        AutomationProperties.SetLiveSetting(_jumpHint, AutomationLiveSetting.Polite);
        ToolTip.SetShowOnDisabled(_jump, true);
        StackPanel jumpGroup = new() { Classes = { "workspace-tool-group" }, VerticalAlignment = VerticalAlignment.Center };
        jumpGroup.Children.Add(_jumpPage);
        jumpGroup.Children.Add(_jump);
        _pagerRow.Children.Add(new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = WorkspaceTokens.Space(8),
            LineSpacing = WorkspaceTokens.Space(4), Children = { _pager, jumpGroup }
        });
        _pagerRow.Children.Add(_jumpHint);
        _pagerRow.Children.Add(_pageLimit);
        _jumpPage.TextChanged += (_, _) =>
        {
            if (!_closed) RenderJumpFeedback(_model.Search.View);
        };
        _jumpPage.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            await JumpAsync();
        }, RoutingStrategies.Tunnel);
        _jump.Click += async (_, _) => await JumpAsync();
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

    internal static string? JumpFeedbackText(BooruPageJumpEvaluation eval) => eval.Kind switch
    {
        BooruPageJumpKind.BelowMinimum => Texts.T("booru.pageJump.belowMinimum", eval.MaximumPage),
        BooruPageJumpKind.InvalidNumber => Texts.T("booru.pageJump.range", eval.MaximumPage),
        BooruPageJumpKind.CurrentPage => Texts.T("booru.pageJump.current", eval.CurrentPage),
        BooruPageJumpKind.AboveMaximum => Texts.T("booru.pageJump.aboveMaximum", eval.MaximumPage),
        BooruPageJumpKind.Unavailable => Texts.T("booru.pageJump.unavailable"),
        _ => null
    };

    private int? JumpTarget(BooruSearchView view) => EvaluateJump(_jumpPage.Text, view).TargetPage;

    private void RenderJumpFeedback(BooruSearchView view)
    {
        BooruPageJumpEvaluation eval = EvaluateJump(_jumpPage.Text, view);
        _jump.IsEnabled = eval.Kind == BooruPageJumpKind.Valid;
        string? feedback = JumpFeedbackText(eval);
        if (feedback is not null)
        {
            _jumpHint.Text = feedback;
            _jumpHint.IsVisible = true;
            _jumpPage.Classes.Set("workspace-invalid", true);
            AutomationProperties.SetHelpText(_jumpPage, feedback);
            ToolTip.SetTip(_jumpPage, feedback);
            AutomationProperties.SetHelpText(_jump, feedback);
            ToolTip.SetTip(_jump, feedback);
            return;
        }

        _jumpHint.Text = string.Empty;
        _jumpHint.IsVisible = false;
        _jumpPage.Classes.Set("workspace-invalid", false);
        string jump = Texts.T("booru.ui.page.jump");
        string rangeHelp = Texts.T("booru.pageJump.range", eval.MaximumPage);
        AutomationProperties.SetHelpText(_jumpPage, rangeHelp);
        ToolTip.SetTip(_jumpPage, jump + " · " + rangeHelp);
        AutomationProperties.SetHelpText(_jump, jump);
        ToolTip.SetTip(_jump, jump);
    }

    private Task JumpAsync()
    {
        if (!IsCurrentSearchSurface()) return Task.CompletedTask;
        BooruSearchView view = _model.Search.View;
        if (JumpTarget(view) is { } page)
            return ChangePageAsync(page - view.Page);
        RenderJumpFeedback(view);
        return Task.CompletedTask;
    }

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _closed || ShortcutServiceCapturing() || !_pager.IsEffectivelyVisible
            || !IsSearchItem(_tabs.SelectedItem) || _mode.IsDropDownOpen) return;
        if (CommandRouter.IsNativeInput(e.Source, e.Key) || !IsCurrentSearchSurface()
            || !CommandRouter.IsRoutingContextActive(this, e.Source)) return;
        bool previous = ShortcutService.Current.Matches(e, "pagination.previous", "booru");
        if (!previous && !ShortcutService.Current.Matches(e, "pagination.next", "booru")) return;
        if (!(previous ? _previous : _next).IsEnabled) return;
        e.Handled = true;
        OpenActions.Start(() => ChangePageAsync(previous ? -1 : 1), previous ? "pagination.previous" : "pagination.next");
    }

    private void RenderPager(BooruSearchView view)
    {
        if (_jumpRevision != view.ResultRevision)
        {
            _jumpRevision = view.ResultRevision;
            _jumpPage.Text = string.Empty;
        }
        string jump = Texts.T("booru.ui.page.jump");
        _jumpPage.PlaceholderText = Texts.T("workview.overview.page");
        AutomationProperties.SetName(_jumpPage, jump);
        IconButtons.Apply(_jump, "arrow-right", jump);
        RenderJumpFeedback(view);
        SetPagerTooltip(_previous, "pagination.previous");
        SetPagerTooltip(_next, "pagination.next");

        int? last = view.LastResultPage ?? (view.IsEnd && !view.Rows.IsEmpty ? view.Page : null);
        _pageInfo.Text = last is { } total
            ? Texts.T("booru.ui.page.info", view.Page, total, view.PagerLimits.PostsPerPage)
            : Texts.T("booru.ui.page.current", view.Page, view.PagerLimits.PostsPerPage);
        _pageLimit.IsVisible = view.PageLimitReached;
        _pageLimit.Text = view.PagerLimits.Pages == Config.BooruSearchPagesMaximum
            ? Texts.T("booru.ui.page.providerLimit", view.ProviderName, view.PagerLimits.Pages)
            : Texts.T("booru.ui.page.limit", view.PagerLimits.Pages, view.PagerLimits.PostsPerPage);
    }

    private static void SetPagerTooltip(Button button, string command)
    {
        if (CommandCatalog.ShortcutTooltipDisplay(command, "booru") is { } shortcut)
            ToolTip.SetTip(button, AutomationProperties.GetName(button) + " · " + shortcut);
    }
}
