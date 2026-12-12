using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The day calendar of the reader's thread-info popover ("Jump to day"): one month at a time, every day with posts shaded in four steps of
/// the accent (the busier the day, the stronger), the day of the post the reader shows outlined, and a cursor that the keys move.
/// Colours come only from the theme tokens. The grid is one focus stop (a cursor over date cells, like a date picker), not 42 buttons.
/// </summary>
internal sealed class ReaderDayCalendarView : StackPanel
{
    /// <summary>Opacity of the accent fill for intensity 1..4 (level 4 is opaque Accent so OnAccent keeps its tested contrast).</summary>
    internal static readonly double[] IntensityOpacity = [0.14, 0.28, 0.42, 1.0];

    private readonly ReaderDayCalendarModel _model;
    private readonly CultureInfo _culture = Texts.Culture;
    private readonly Border _host = new() { Focusable = true, IsTabStop = true };
    private readonly Grid _grid = new();
    private readonly TextBlock _title = new() { Classes = { "section-title" }, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _months = new() { HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    private readonly Dictionary<DateOnly, Border> _rings = new();
    private readonly Button _previousActive = new();
    private readonly Button _nextActive = new();
    private DateOnly _month;
    private DateOnly _cursor;
    private bool _syncingMonths;
    private bool _keyboardCursor;

    internal ReaderDayCalendarView(ReaderDayCalendarModel model)
    {
        _model = model;
        Spacing = WorkspaceMetrics.Space8;
        AutomationProperties.SetAutomationId(this, "ReaderDayCalendar");

        _cursor = model.StartDay ?? DateOnly.FromDateTime(DateTime.Today);
        _month = new DateOnly(_cursor.Year, _cursor.Month, 1);

        Children.Add(BuildMonthBar());
        if (_model.TotalDays > 1 || _model.ActiveDay != null) Children.Add(BuildQuickRow());

        _host.Child = _grid;
        _host.Padding = new Thickness(WorkspaceMetrics.Space8);
        _host.BorderThickness = new Thickness(1);
        _host[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Card");
        _host[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.CardEdge");
        _host[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        AutomationProperties.SetAutomationId(_host, "ReaderDayCalendarGrid");
        _host.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        _host.GotFocus += (_, e) =>
        {
            _keyboardCursor = WorkspaceFocusInput.IsKeyboard(e.NavigationMethod);
            RefreshCursor();
        };
        _host.LostFocus += (_, _) => RefreshCursor();
        Children.Add(_host);

        Children.Add(BuildLegendRow());
        if (_model.Undated is { } undated) Children.Add(BuildUndatedButton(undated));
        Rebuild();
    }

    /// <summary>The day or post the calendar asks the reader to show (the first post of the chosen day).</summary>
    internal event Action<string>? JumpRequested;

    /// <summary>The day the cursor stands on (test and smoke seam).</summary>
    internal DateOnly Cursor => _cursor;

    /// <summary>The month on show, as its first day (test and smoke seam).</summary>
    internal DateOnly Month => _month;

    internal void FocusGrid() => FocusGrid(WorkspaceFocusInput.Current);

    private void FocusGrid(NavigationMethod method)
    {
        _keyboardCursor = WorkspaceFocusInput.IsKeyboard(method);
        _host.Focus(method);
        RefreshCursor();
    }

    // ---- Month bar, quick row, legend, undated ----------------------------------------------------------------------------------------

    private Control BuildMonthBar()
    {
        Button previous = new();
        WorkspaceIcons.MakeSquare(previous, WorkspaceIcons.ChevronLeft, Texts.T("readerThreadInfo.cal.prevMonth"));
        AutomationProperties.SetAutomationId(previous, "ReaderDayCalendarPreviousMonth");
        previous.Click += (_, _) => Step(CalendarMove.PreviousMonth);

        Button next = new();
        WorkspaceIcons.MakeSquare(next, WorkspaceIcons.ChevronRight, Texts.T("readerThreadInfo.cal.nextMonth"));
        AutomationProperties.SetAutomationId(next, "ReaderDayCalendarNextMonth");
        next.Click += (_, _) => Step(CalendarMove.NextMonth);

        IReadOnlyList<DateOnly> available = _model.AvailableMonths;
        if (available.Count > 2)
        {
            _months.ItemsSource = available.Select(MonthName).ToArray();
            AutomationProperties.SetName(_months, Texts.T("readerThreadInfo.cal.month"));
            AutomationProperties.SetAutomationId(_months, "ReaderDayCalendarMonths");
            _months.IsVisible = true;
            _title.IsVisible = false;
            _months.SelectionChanged += (_, _) =>
            {
                if (_syncingMonths || _months.SelectedIndex < 0 || _months.SelectedIndex >= available.Count) return;
                DateOnly month = available[_months.SelectedIndex];
                _cursor = _model.FindAdjacentActiveDay(month.AddDays(-1), forward: true) ?? month;
                ShowMonthOf(_cursor);
            };
        }

        Grid bar = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8 };
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_months, 1);
        Grid.SetColumn(next, 2);
        bar.Children.Add(previous);
        bar.Children.Add(_title);
        bar.Children.Add(_months);
        bar.Children.Add(next);
        return bar;
    }

    private Control BuildQuickRow()
    {
        StackPanel quick = new() { Spacing = WorkspaceMetrics.Space4 };
        AutomationProperties.SetAutomationId(quick, "ReaderDayCalendarQuick");

        WrapPanel anchors = new() { ItemSpacing = WorkspaceMetrics.Space4, LineSpacing = WorkspaceMetrics.Space4 };

        void WireQuick(Button button, string id, Action run)
        {
            button.Classes.Add("subtle");
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) =>
            {
                run();
                FocusGrid();
            };
        }

        void AddAnchor(string id, string textKey, Action run)
        {
            Button button = new() { Content = Texts.T(textKey) };
            WireQuick(button, id, run);
            anchors.Children.Add(button);
        }

        void ConfigureStep(Button button, string id, string textKey, bool forward, Action run)
        {
            string label = Texts.T(textKey);
            var chevron = WorkspaceIcons.CreateChevron(forward ? WorkspaceIcons.ChevronRight : WorkspaceIcons.ChevronLeft);

            TextBlock text = new()
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = forward ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };

            Grid content = new()
            {
                ColumnDefinitions = new ColumnDefinitions(forward ? "*,Auto" : "Auto,*"),
                ColumnSpacing = WorkspaceMetrics.IconTextGap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(chevron, forward ? 1 : 0);
            Grid.SetColumn(text, forward ? 0 : 1);
            content.Children.Add(chevron);
            content.Children.Add(text);

            button.Content = content;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            ToolTip.SetShowOnDisabled(button, true);
            WireQuick(button, id, run);
        }

        if (_model.TotalDays > 1)
            AddAnchor("ReaderDayCalendarFirst", "readerThreadInfo.cal.first", () => MoveTo(_model.FirstActiveDay));
        if (_model.ActiveDay is { } active)
            AddAnchor("ReaderDayCalendarCurrent", "readerThreadInfo.cal.current", () => MoveTo(active));
        if (_model.TotalDays > 1)
            AddAnchor("ReaderDayCalendarLast", "readerThreadInfo.cal.last", () => MoveTo(_model.LastActiveDay));
        if (anchors.Children.Count > 0) quick.Children.Add(anchors);

        if (_model.TotalDays > 1)
        {
            Grid stepRow = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = WorkspaceMetrics.Space4 };
            ConfigureStep(_previousActive, "ReaderDayCalendarPreviousActive", "readerThreadInfo.cal.prevActive", forward: false,
                () => MoveTo(_model.FindAdjacentActiveDay(_cursor, forward: false)));
            ConfigureStep(_nextActive, "ReaderDayCalendarNextActive", "readerThreadInfo.cal.nextActive", forward: true,
                () => MoveTo(_model.FindAdjacentActiveDay(_cursor, forward: true)));
            Grid.SetColumn(_nextActive, 1);
            stepRow.Children.Add(_previousActive);
            stepRow.Children.Add(_nextActive);
            quick.Children.Add(stepRow);
        }
        return quick;
    }

    private Control BuildLegendRow()
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space12 };
        row.Children.Add(new TextBlock { Text = Texts.T("readerThreadInfo.cal.summary", _model.TotalDays, _model.TotalPosts),
            Classes = { "workspace-meta", "tnum" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });

        StackPanel legend = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(new TextBlock { Text = Texts.T("readerThreadInfo.cal.less"), Classes = { "workspace-meta" },
            VerticalAlignment = VerticalAlignment.Center });
        for (int level = 1; level <= 4; level++)
        {
            Border swatch = WorkspaceChips.MarkReadOnly(new Border
            {
                Width = WorkspaceMetrics.Space12, Height = WorkspaceMetrics.Space12,
                Opacity = IntensityOpacity[level - 1], IsHitTestVisible = false
            });
            swatch[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro");
            swatch[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Accent");
            legend.Children.Add(swatch);
        }
        legend.Children.Add(new TextBlock { Text = Texts.T("readerThreadInfo.cal.more"), Classes = { "workspace-meta" },
            VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(legend, 1);
        row.Children.Add(legend);
        return row;
    }

    private Control BuildUndatedButton(ReaderThreadDay undated)
    {
        Button button = new() { Content = Texts.T("readerThreadInfo.cal.undated", undated.Count), HorizontalAlignment = HorizontalAlignment.Left };
        button.Classes.Add("subtle");
        AutomationProperties.SetAutomationId(button, "ReaderDayCalendarUndated");
        button.Click += (_, _) => JumpRequested?.Invoke(undated.PostId);
        return button;
    }

    // ---- Month grid -------------------------------------------------------------------------------------------------------------------

    private string MonthName(DateOnly month) => month.ToString("Y", _culture);

    private void Rebuild()
    {
        _title.Text = MonthName(_month);
        SyncMonthList();
        ReaderCalendarMonth month = _model.BuildMonth(_month.Year, _month.Month);
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        _rings.Clear();
        for (int column = 0; column < 7; column++) _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int row = 0; row <= month.Weeks.Count; row++) _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        string[] names = _culture.DateTimeFormat.AbbreviatedDayNames;
        DayOfWeek[] weekdays = _model.Weekdays();
        for (int column = 0; column < 7; column++)
        {
            TextBlock head = new() { Text = names[(int)weekdays[column]], Classes = { "workspace-meta" },
                HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space4) };
            Grid.SetColumn(head, column);
            _grid.Children.Add(head);
        }

        for (int row = 0; row < month.Weeks.Count; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                Control cell = BuildCell(month.Weeks[row][column]);
                Grid.SetRow(cell, row + 1);
                Grid.SetColumn(cell, column);
                _grid.Children.Add(cell);
            }
        }
        RefreshCursor();
    }

    private Control BuildCell(ReaderCalendarCell cell)
    {
        double cellGap = WorkspaceTokens.Space(2);
        Grid root = new() { Margin = new Thickness(cellGap), RowDefinitions = new RowDefinitions("Auto,Auto") };
        bool active = cell.InMonth && cell.PostCount > 0;
        Border? highIntensityHover = null;

        Border? hover = null;
        if (cell.InMonth)
        {
            hover = new Border { IsHitTestVisible = false, IsVisible = false };
            hover[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Hover");
            hover[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            if (active && cell.Intensity <= 2)
            {
                hover.BorderThickness = new Thickness(1);
                hover[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Accent");
            }
            AddLayer(hover);
        }

        Border? fill = null;
        if (active)
        {
            if (cell.Intensity >= 3)
            {
                highIntensityHover = new Border
                {
                    BorderThickness = new Thickness(cell.IsActiveDay ? 2 : 1),
                    IsHitTestVisible = false,
                    IsVisible = false
                };
                highIntensityHover[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
                highIntensityHover[!Border.BorderBrushProperty] = new DynamicResourceExtension(
                    cell.IsActiveDay && cell.Intensity == 4 ? "Workspace.OnAccent" : "Workspace.Accent");
            }

            fill = new Border { Opacity = IntensityOpacity[cell.Intensity - 1], IsHitTestVisible = false };
            fill[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            fill[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Accent");
            AddLayer(fill);
        }

        TextBlock number = new() { Text = cell.Date.Day.ToString(_culture), TextAlignment = TextAlignment.Center,
            Margin = new Thickness(cellGap, WorkspaceMetrics.Space4, cellGap, 0), IsHitTestVisible = false };
        number.Classes.Add("tnum");
        TextBlock count = new() { Text = active ? cell.PostCount.ToString("N0", _culture) : "0", TextAlignment = TextAlignment.Center,
            Margin = new Thickness(cellGap, 0, cellGap, WorkspaceMetrics.Space4), Opacity = active ? 1 : 0, IsHitTestVisible = false };
        Grid.SetRow(count, 1);
        count.Classes.Add("workspace-meta");
        count.Classes.Add("tnum");
        if (!active) number.Classes.Add("workspace-meta");
        if (!cell.InMonth) number[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.TextRole.Tertiary");
        if (active && cell.Intensity == 4)
        {
            number[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnAccent");
            count[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.OnAccent");
        }
        else if (active)
        {
            count[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        }
        root.Children.Add(number);
        root.Children.Add(count);

        if (cell.InMonth && cell.IsActiveDay)
        {
            Border outline = new() { BorderThickness = new Thickness(2), IsHitTestVisible = false };
            outline[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            outline[!Border.BorderBrushProperty] = new DynamicResourceExtension(active && cell.Intensity == 4
                ? "Workspace.OnAccent" : "Workspace.Accent");
            AddLayer(outline);
        }

        if (highIntensityHover != null) AddLayer(highIntensityHover);

        if (cell.InMonth)
        {
            Border innerRing = new() { BorderThickness = new Thickness(1), IsHitTestVisible = false };
            innerRing[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro");
            innerRing[!Border.BorderBrushProperty] = new DynamicResourceExtension(cell.Intensity == 4 ? "Workspace.OnAccent" : "Workspace.Background");

            Border ring = new()
            {
                BorderThickness = new Thickness(2),
                Margin = innerRing.BorderThickness, // Leave one inner stroke width between the ring and the cell edge.
                IsHitTestVisible = false,
                IsVisible = false,
                Child = innerRing
            };
            ring[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            ring[!Border.BorderBrushProperty] = new DynamicResourceExtension(cell.IsActiveDay ? "Workspace.Text" : "Workspace.FocusRing");
            AddLayer(ring);
            _rings[cell.Date] = ring;

            string label = cell.Date.ToString("D", _culture);
            string name = cell.PostCount == 0 ? label
                : Texts.T(cell.PostCount == 1 ? "readerThreadInfo.onePostDay" : "readerThreadInfo.day", label, cell.PostCount);
            AutomationProperties.SetName(root, name);
            if (cell.PostCount > 0) ToolTip.SetTip(root, name);
            if (active) root.Cursor = PointerCursors.Hand;
            root.Background = Brushes.Transparent; // the whole cell takes the click, not only its text
            root.PointerEntered += (_, _) =>
            {
                if (hover != null) hover.IsVisible = true;
                if (highIntensityHover != null) highIntensityHover.IsVisible = true;
                if (active && cell.Intensity == 4 && fill != null)
                    fill[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.AccentHover");
            };
            root.PointerExited += (_, _) =>
            {
                if (hover != null) hover.IsVisible = false;
                if (highIntensityHover != null) highIntensityHover.IsVisible = false;
                if (active && cell.Intensity == 4 && fill != null)
                    fill[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Accent");
            };
            root.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                _cursor = cell.Date;
                FocusGrid(NavigationMethod.Pointer);
                Activate();
            };
        }
        return root;

        void AddLayer(Border layer)
        {
            Grid.SetRowSpan(layer, 2);
            root.Children.Add(layer);
        }
    }

    // ---- Cursor -----------------------------------------------------------------------------------------------------------------------

    private void RefreshCursor()
    {
        bool focused = _host.IsKeyboardFocusWithin && _keyboardCursor;
        foreach ((DateOnly date, Border ring) in _rings) ring.IsVisible = focused && date == _cursor;
        string label = _cursor.ToString("D", _culture);
        int posts = _model.PostCount(_cursor);
        AutomationProperties.SetName(_host, Texts.T("readerThreadInfo.cal.grid") + " · " + (posts == 0 ? label
            : Texts.T(posts == 1 ? "readerThreadInfo.onePostDay" : "readerThreadInfo.day", label, posts)));
        _previousActive.IsEnabled = _model.FindAdjacentActiveDay(_cursor, forward: false) != null;
        _nextActive.IsEnabled = _model.FindAdjacentActiveDay(_cursor, forward: true) != null;
    }

    private void SyncMonthList()
    {
        if (!_months.IsVisible) return;
        IReadOnlyList<DateOnly> available = _model.AvailableMonths;
        int index = -1;
        for (int position = 0; position < available.Count; position++)
            if (available[position] == _month) index = position;
        _syncingMonths = true;
        try { _months.SelectedIndex = index; }
        finally { _syncingMonths = false; }
    }

    private void ShowMonthOf(DateOnly day)
    {
        DateOnly month = new(day.Year, day.Month, 1);
        if (month != _month)
        {
            _month = month;
            Rebuild();
        }
        else RefreshCursor();
    }

    private void MoveTo(DateOnly? day)
    {
        if (day is not { } target) return;
        _cursor = target;
        ShowMonthOf(_cursor);
    }

    private void Step(CalendarMove move) => MoveTo(_model.MoveDate(_cursor, move));

    private void Activate()
    {
        if (_model.FirstPostId(_cursor) is { } postId) JumpRequested?.Invoke(postId);
    }

    // ---- Keys -------------------------------------------------------------------------------------------------------------------------

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Left when !shift: Step(CalendarMove.Left); break;
            case Key.Right when !shift: Step(CalendarMove.Right); break;
            case Key.Up when !shift: Step(CalendarMove.Up); break;
            case Key.Down when !shift: Step(CalendarMove.Down); break;
            case Key.Home when !shift: Step(CalendarMove.WeekStart); break;
            case Key.End when !shift: Step(CalendarMove.WeekEnd); break;
            case Key.PageUp: Step(shift ? CalendarMove.PreviousYear : CalendarMove.PreviousMonth); break;
            case Key.PageDown: Step(shift ? CalendarMove.NextYear : CalendarMove.NextMonth); break;
            case Key.P when !shift && ShortcutService.Current.SingleKeyShortcuts: MoveTo(_model.FindAdjacentActiveDay(_cursor, forward: false)); break;
            case Key.N when !shift && ShortcutService.Current.SingleKeyShortcuts: MoveTo(_model.FindAdjacentActiveDay(_cursor, forward: true)); break;
            case Key.Enter when !shift:
            case Key.Space when !shift:
                Activate();
                break;
            default: return;
        }
        _keyboardCursor = true;
        RefreshCursor();
        e.Handled = true;
    }
}
