using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;

namespace MeowChan.Desktop.Controls;

/// <summary>A labelled pair of navigation buttons with a static or editable value between them.</summary>
internal abstract class NavStepper : Border
{
    private readonly TextBlock _label = new()
    {
        Classes = { "nav-stepper-label" }, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false
    };
    private readonly Grid _segments = new() { ColumnDefinitions = new("Auto,*,Auto"), RowDefinitions = new("Auto,*") };
    private readonly IconGlyph _icon;
    private readonly DockPanel _layout = new();
    protected readonly StackPanel ValueRow = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Spacing = WorkspaceMetrics.IconTextGapCompact
    };

    protected NavStepper(string name, string icon, string previous, string next)
    {
        Name = name;
        this[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        AutomationProperties.SetAutomationId(this, name);
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.Group);
        AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);
        Previous = Arrow(previous, WorkspaceIcons.ChevronLeft, "segment-first");
        Next = Arrow(next, WorkspaceIcons.ChevronRight, "segment-last");
        _icon = new IconGlyph { Role = icon, SlotSize = WorkspaceMetrics.IconCompact };
        ValueRow.Children.Add(_icon);
        Grid.SetColumnSpan(_label, 3);
        Grid.SetRow(ValueRow, 1);
        Grid.SetColumn(ValueRow, 1);
        Grid.SetColumn(Next, 2);
        Grid.SetRowSpan(Previous, 2);
        Grid.SetRowSpan(Next, 2);
        _segments.Children.AddRange([Previous, ValueRow, Next, _label]);
        _layout.Children.Add(new Border { Classes = { "nav-stepper" }, Child = _segments });
        Child = _layout;
        Previous.Click += (_, _) => Step?.Invoke(-1);
        Next.Click += (_, _) => Step?.Invoke(1);
    }

    internal Button Previous { get; }
    internal Button Next { get; }
    internal event Action<int>? Step;

    protected void AddLeadingButton(Button button)
    {
        DockPanel.SetDock(button, Dock.Left);
        _layout.Children.Insert(0, button);
    }

    internal void PresentLabel(string label)
    {
        _label.Text = label;
        AutomationProperties.SetName(this, label);
    }

    protected double NaturalWidth(double height, double valueWidth)
    {
        _label.Measure(Size.Infinity);
        double value = _icon.SlotSize + ValueRow.Spacing + valueWidth;
        return Math.Ceiling(Math.Max(_label.DesiredSize.Width, 2 * height + value) + 2);
    }

    private static Button Arrow(string name, string icon, string segment)
    {
        Button button = new()
        {
            Name = name, Classes = { "icon-square", "subtle", "nav-stepper-arrow", segment },
            [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
        };
        button.Content = WorkspaceIcons.CreateChevron(icon);
        IconButtons.Record(button, icon);
        AutomationProperties.SetAutomationId(button, name);
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    internal static void PresentArrow(Button button, bool enabled, string command, string context, string? reason = null)
    {
        button.IsEnabled = enabled;
        string tip = CommandBindings.Tooltip(command, unavailableReason: reason, keyContext: context);
        AutomationProperties.SetName(button, CommandCatalog.Label(command));
        AutomationProperties.SetAcceleratorKey(button, CommandCatalog.ShortcutTooltipDisplay(command, context) ?? string.Empty);
        AutomationProperties.SetHelpText(button, tip);
        ToolTip.SetTip(button, tip);
    }

    protected static TextBlock ValueText(string? name = null) => new()
    {
        Name = name, Classes = { "nav-stepper-value", "tnum" }, VerticalAlignment = VerticalAlignment.Center
    };

    protected static TextBlock ReserveText()
    {
        TextBlock reserve = ValueText();
        reserve.Opacity = 0;
        reserve.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(reserve, AccessibilityView.Raw);
        return reserve;
    }
}

internal sealed class PageStepper : NavStepper
{
    private readonly TextBlock _numberReserve = ReserveText();
    private readonly TextBlock _totalReserve = ReserveText();
    private readonly TextBlock _shortTotalReserve = ReserveText();
    private readonly TextBlock _measureTotal = ValueText();
    private readonly TextBlock _total;
    private bool _compact;
    private bool _editing;
    private bool _writing;
    private string? _number;
    private string? _longTotal;
    private string? _shortTotal;
    private string? _hint;
    private string? _error;
    private string? _summary;

    internal PageStepper(string prefix, string previous, string next)
        : base(prefix + "PageStepper", "file-text", previous, next)
    {
        First = new Button
        {
            Name = prefix + "FirstPage", [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl), Classes = { "icon-square", "subtle" }, Margin = new Thickness(0, 0, WorkspaceMetrics.Space4, 0)
        };
        First.Content = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronsLeft);
        IconButtons.Record(First, WorkspaceIcons.ChevronsLeft);
        ToolTip.SetShowOnDisabled(First, true);
        AddLeadingButton(First);
        First.Click += (_, _) => FirstRequested?.Invoke();

        Number = new TextBox
        {
            Name = prefix + "PageNumber", Classes = { "nav-stepper-field", "tnum" }, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 6
        };
        _total = ValueText(prefix + "PageTotal");
        _shortTotalReserve.IsVisible = false;
        AutomationProperties.SetAccessibilityView(_total, AccessibilityView.Raw);
        foreach (Control control in new Control[] { First, Number, _total })
            AutomationProperties.SetAutomationId(control, control.Name);

        ValueRow.Children.Add(new Grid { Children = { _numberReserve, Number } });
        ValueRow.Children.Add(new Grid { Children = { _totalReserve, _shortTotalReserve, _total } });

        Number.TextChanging += (_, _) =>
        {
            if (!_writing) _editing = true;
            SetError(null);
        };
        Number.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => { if (Number.IsFocused) Number.SelectAll(); }, DispatcherPriority.Input);
        Number.LostFocus += (_, _) => RestoreNumber();
        Number.AddHandler(KeyDownEvent, OnNumberKeyDown, RoutingStrategies.Tunnel);
    }

    internal Button First { get; }
    internal TextBox Number { get; }
    internal event Action? FirstRequested;
    internal event Action<int>? Jump;
    internal Func<string?, (int? Target, string? Error)>? EvaluateJump { get; set; }
    internal bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            First.IsVisible = _totalReserve.IsVisible = !value;
            _shortTotalReserve.IsVisible = value;
            PresentTotal();
        }
    }

    internal void Present(string number, string? total, string? shortTotal, string numberName, string hint)
    {
        if (_number != number || !_editing || !Number.IsKeyboardFocusWithin)
        {
            bool selected = Number.IsFocused && Number.SelectedText == Number.Text;
            _number = number;
            RestoreNumber();
            if (selected) Number.SelectAll();
        }
        (_longTotal, _shortTotal, _hint) = (total, shortTotal, hint);
        PresentTotal();
        AutomationProperties.SetName(Number, numberName);
        UpdateHelp();
    }

    internal void Reserve(string number, string total, string shortTotal)
    {
        _numberReserve.Text = number;
        _totalReserve.Text = total;
        _shortTotalReserve.Text = shortTotal;
    }

    internal double NaturalWidth(double height, bool compact)
    {
        _numberReserve.Measure(Size.Infinity);
        TextBlock total = compact ? _shortTotalReserve : _totalReserve;
        // The two sample strings are measured independently of the currently displayed tier.
        _measureTotal.FontFamily = total.FontFamily;
        _measureTotal.FontSize = total.FontSize;
        _measureTotal.Text = total.Text;
        _measureTotal.Measure(Size.Infinity);
        double field = Math.Max(WorkspaceMetrics.IconTitle * 2, _numberReserve.DesiredSize.Width);
        double value = field + ValueRow.Spacing + _measureTotal.DesiredSize.Width;
        return NaturalWidth(height, value) + (compact ? 0 : height + WorkspaceMetrics.Space4);
    }

    internal void PresentSummary(string? summary)
    {
        _summary = summary;
        UpdateHelp();
    }

    private void PresentTotal()
    {
        _total.Text = Compact ? _shortTotal : _longTotal;
        _total.IsVisible = _total.Text is not null;
    }

    private void RestoreNumber()
    {
        _editing = false;
        _writing = true;
        try { Number.Text = _number; }
        finally { _writing = false; }
        SetError(null);
    }

    private void SetError(string? error)
    {
        _error = error;
        Number.Classes.Set("workspace-invalid", error is not null);
        UpdateHelp();
    }

    private void UpdateHelp()
    {
        string? help = _error ?? _summary;
        string? tip = _error ?? (_summary is null ? _hint : _summary + Environment.NewLine + _hint);
        ToolTip.SetTip(Number, tip);
        ToolTip.SetTip(ValueRow, _summary);
        AutomationProperties.SetHelpText(Number, help);
    }

    private void OnNumberKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Enter && EvaluateJump is { } evaluate)
        {
            e.Handled = true;
            (int? target, string? error) = evaluate(Number.Text);
            if (error is null)
            {
                RestoreNumber();
                Number.SelectAll();
                if (target is { } page) Jump?.Invoke(page);
            }
            else SetError(error);
        }
        else if (e.Key == Key.Escape && (Number.Text != _number || _error is not null))
        {
            e.Handled = true;
            RestoreNumber();
            Number.SelectAll();
        }
    }
}

internal sealed class ItemStepper : NavStepper
{
    private readonly TextBlock _reserve = ReserveText();
    private readonly TextBlock _value;

    internal ItemStepper(string name, string previous, string next) : base(name, "image", previous, next)
    {
        _value = ValueText(name + "Value");
        AutomationProperties.SetAutomationId(_value, _value.Name);
        AutomationProperties.SetLiveSetting(_value, AutomationLiveSetting.Off);
        ValueRow.Children.Add(new Grid { Children = { _reserve, _value } });
    }

    internal void Reserve(string maximum) => _reserve.Text = maximum;

    internal double NaturalWidth(double height)
    {
        _reserve.Measure(Size.Infinity);
        return NaturalWidth(height, _reserve.DesiredSize.Width);
    }

    internal void Present(int index, int count, string description, bool marked, bool more = false)
    {
        _value.Text = FormattableString.CurrentCulture($"{index}/{count}") + (more ? "+" : string.Empty);
        _value.Classes.Set("nav-stepper-marked", marked);
        AutomationProperties.SetName(_value, description);
        ToolTip.SetTip(_value, description);
    }
}
