using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    // Pager in the middle column, jump to the right of the same-width side columns: the pager itself, not pager plus jump, sits on the footer centre.
    private readonly Grid _pagerRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _jumpPage = new() { Width = 64, MaxLength = 4 };
    private readonly Button _jump = new() { Focusable = false, IsTabStop = false };
    private BooruResultRevision? _jumpRevision;

    private void InitializePager()
    {
        AutomationProperties.SetAutomationId(_previous, PreviousName);
        AutomationProperties.SetAutomationId(_next, NextName);
        AutomationProperties.SetAutomationId(_pageInfo, "BooruPageInfo");
        AutomationProperties.SetAutomationId(_bottomBar, "BooruResultsFooter");
        AutomationProperties.SetAutomationId(_jumpPage, "BooruPageNumber");
        AutomationProperties.SetAutomationId(_jump, "BooruPageJump");
        Grid.SetColumn(_pager, 1);
        _pagerRow.Children.Add(_pager);
        StackPanel jumpGroup = new() { Classes = { "workspace-tool-group" }, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        jumpGroup.Children.Add(_jumpPage);
        jumpGroup.Children.Add(_jump);
        Grid.SetColumn(jumpGroup, 2);
        _pagerRow.Children.Add(jumpGroup);
        _jumpPage.TextChanged += (_, _) => _jump.IsEnabled = JumpTarget(_model.Search.View).HasValue;
        _jumpPage.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            await JumpAsync();
        }, RoutingStrategies.Tunnel);
        _jump.Click += async (_, _) => await JumpAsync();
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
    }

    private int? JumpTarget(BooruSearchView view) =>
        int.TryParse(_jumpPage.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int page)
        && page >= 1 && page <= (view.LastResultPage ?? view.PagerLimits.Pages)
        && (page < view.Page && view.HasPreviousPage || page > view.Page && view.HasNextPage) ? page : null;

    private Task JumpAsync() => JumpTarget(_model.Search.View) is { } page
        ? ChangePageAsync(page - _model.Search.View.Page) : Task.CompletedTask;

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _closed || ShortcutServiceCapturing() || !_pager.IsEffectivelyVisible
            || !IsSearchItem(_tabs.SelectedItem) || _mode.IsDropDownOpen) return;
        if (e.KeyModifiers == KeyModifiers.None && e.Source is TextBox) return;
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
        _jump.IsEnabled = JumpTarget(view).HasValue;
        string jump = Texts.T("booru.ui.page.jump");
        _jumpPage.PlaceholderText = Texts.T("workview.overview.page");
        AutomationProperties.SetName(_jumpPage, jump);
        ToolTip.SetTip(_jumpPage, jump);
        IconButtons.Apply(_jump, "arrow-right", jump);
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
