using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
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

    // Pager in the middle column, jump to the right of the same-width side columns: the pager itself, not pager plus jump, sits on the footer centre.
    private readonly Grid _pagerRow = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _jumpPage = new() { Width = 64, MaxLength = 4 };
    private readonly Button _jump = new() { Focusable = false, IsTabStop = false };
    private readonly TextBlock _jumpHint = new()
    {
        Name = JumpHintName,
        Classes = { "workspace-error" },
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        IsVisible = false
    };
    private BooruResultRevision? _jumpRevision;

    private void InitializePager()
    {
        AutomationProperties.SetAutomationId(_previous, PreviousName);
        AutomationProperties.SetAutomationId(_next, NextName);
        AutomationProperties.SetAutomationId(_pageInfo, "BooruPageInfo");
        AutomationProperties.SetAutomationId(_bottomBar, "BooruResultsFooter");
        AutomationProperties.SetAutomationId(_jumpPage, "BooruPageNumber");
        AutomationProperties.SetAutomationId(_jump, "BooruPageJump");
        AutomationProperties.SetAutomationId(_jumpHint, JumpHintName);
        AutomationProperties.SetLiveSetting(_jumpHint, AutomationLiveSetting.Polite);
        ToolTip.SetShowOnDisabled(_jump, true);
        Grid.SetColumn(_pager, 1);
        _pagerRow.Children.Add(_pager);
        StackPanel jumpGroup = new() { Classes = { "workspace-tool-group" }, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        jumpGroup.Children.Add(_jumpPage);
        jumpGroup.Children.Add(_jump);
        Grid.SetColumn(jumpGroup, 2);
        _pagerRow.Children.Add(jumpGroup);
        Grid.SetRow(_jumpHint, 1);
        Grid.SetColumnSpan(_jumpHint, 3);
        _pagerRow.Children.Add(_jumpHint);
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
