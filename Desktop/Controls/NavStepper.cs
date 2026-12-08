using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>A labelled pair of navigation buttons with a leading button-sized group icon and a centred value between them.</summary>
internal abstract class NavStepper : Border
{
    private readonly TextBlock _label = new()
    {
        Classes = { "nav-stepper-label" }, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false
    };
    private readonly Grid _segments = new() { ColumnDefinitions = new("Auto,Auto,*,Auto") };
    private readonly Border _iconHost;
    private readonly Border _iconDivider = new()
    {
        Classes = { "nav-stepper-divider" }, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false
    };
    protected readonly Border CenterHost;
    private bool _showGroupIcon = true;
    private double _centerWidth = double.NaN;

    protected NavStepper(string name, string icon, string previous, string next)
    {
        Name = name;
        this[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        AutomationProperties.SetAutomationId(this, name);
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.Group);
        AutomationProperties.SetAccessibilityView(_label, AccessibilityView.Raw);

        IconGlyph glyph = new() { Role = icon, SlotSize = WorkspaceMetrics.IconNormal, Classes = { "nav-stepper-glyph" } };
        _iconHost = new Border
        {
            Classes = { "nav-stepper-icon" },
            [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl),
            Child = new Panel { Children = { glyph, _iconDivider } }
        };
        AutomationProperties.SetAccessibilityView(_iconHost, AccessibilityView.Raw);

        Previous = Arrow(previous, WorkspaceIcons.ChevronLeft);
        Next = Arrow(next, WorkspaceIcons.ChevronRight);
        Next.Classes.Add("segment-last");

        CenterHost = new Border { Classes = { "nav-stepper-center" } };

        Grid.SetColumn(_iconHost, 0);
        Grid.SetColumn(Previous, 1);
        Grid.SetColumn(CenterHost, 2);
        Grid.SetColumn(Next, 3);
        _segments.Children.AddRange([_iconHost, Previous, CenterHost, Next]);

        Child = new Grid
        {
            Children =
            {
                new Border { Classes = { "nav-stepper" }, IsHitTestVisible = false },
                _segments,
                new Border { Classes = { "nav-stepper-frame" }, IsHitTestVisible = false }
            }
        };
        Previous.Click += (_, _) => Step?.Invoke(-1);
        Next.Click += (_, _) => Step?.Invoke(1);
    }

    internal Button Previous { get; }
    internal Button Next { get; }
    internal event Action<int>? Step;

    internal bool ShowGroupIcon
    {
        get => _showGroupIcon;
        set
        {
            if (_showGroupIcon == value) return;
            _showGroupIcon = value;
            _iconHost.IsVisible = value;
            Previous.Classes.Set("segment-first", !value);
        }
    }

    internal double CenterWidth
    {
        get => _centerWidth;
        set
        {
            if (_centerWidth == value || (double.IsNaN(_centerWidth) && double.IsNaN(value))) return;
            _centerWidth = value;
            _segments.ColumnDefinitions[2].Width = double.IsNaN(value) ? GridLength.Star : new GridLength(value);
        }
    }

    internal void SyncCompact(double height) =>
        _segments.Classes.Set("nav-stepper-compact", !double.IsNaN(height) && height <= 28);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HeightProperty) SyncCompact(Height);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _iconDivider.Width = DesignTokenContract.PhysicalHairlineDip(LayoutHelper.GetLayoutScale(this));
        return base.MeasureOverride(availableSize);
    }

    internal void PresentLabel(string label)
    {
        if (_label.Text != label)
        {
            _label.Text = label;
            InvalidateMeasure();
        }
        AutomationProperties.SetName(this, label);
    }

    protected abstract double MeasureReserveWidth();

    internal double NaturalCenter()
    {
        _label.Measure(Size.Infinity);
        return Math.Ceiling(Math.Max(_label.DesiredSize.Width, MeasureReserveWidth()) + 2 * WorkspaceMetrics.Space4);
    }

    internal double NaturalWidth(double height) =>
        NaturalWidth(height, double.IsNaN(_centerWidth) ? NaturalCenter() : _centerWidth, _showGroupIcon);

    internal double NaturalWidth(double height, double centerWidth, bool showGroupIcon) =>
        (showGroupIcon ? 3 : 2) * height + centerWidth;

    private static Button Arrow(string name, string icon)
    {
        Button button = new()
        {
            Name = name, Classes = { "icon-square", "subtle", "nav-stepper-arrow" },
            [!WidthProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl)
        };
        button.Content = new IconGlyph { Role = icon, SlotSize = WorkspaceMetrics.IconNormal };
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
        Name = name, Classes = { "nav-stepper-value", "tnum" },
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    protected static TextBlock ReserveText()
    {
        TextBlock reserve = ValueText();
        reserve.Opacity = 0;
        reserve.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(reserve, AccessibilityView.Raw);
        return reserve;
    }

    protected void SetValueContent(TextBlock reserve, TextBlock value, TextBox? editor = null) =>
        CenterHost.Child = new TextStack(_label, reserve, value, editor);

    private sealed class TextStack : Panel
    {
        private readonly TextBlock _caption;
        private readonly TextBlock _value;
        private readonly Border _readout;
        private readonly TextBox? _editor;

        internal TextStack(TextBlock caption, TextBlock reserve, TextBlock value, TextBox? editor)
        {
            _caption = caption;
            _value = value;
            _editor = editor;
            _readout = new Border
            {
                // Reserve the same vertical space as the Page editor's focus border.
                Padding = new Thickness(0, 1), Child = new Grid { Children = { reserve, value } }
            };
            Children.AddRange([caption, _readout]);
            if (editor is not null) Children.Add(editor);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            Size lineSpace = availableSize.WithHeight(double.PositiveInfinity);
            _caption.Measure(lineSpace);
            _readout.Measure(lineSpace);
            _editor?.Measure(availableSize.WithHeight(_readout.DesiredSize.Height));
            return new Size(Math.Max(_caption.DesiredSize.Width, _readout.DesiredSize.Width),
                _caption.DesiredSize.Height + _readout.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double captionHeight = _caption.DesiredSize.Height;
            double readoutHeight = _readout.DesiredSize.Height;
            var typeface = new Typeface(_caption.FontFamily, _caption.FontStyle, _caption.FontWeight, _caption.FontStretch);
            double captionCapTop = _caption.TextLayout.Baseline - TitleBarMonitorPanel.CapHeight(typeface, _caption.FontSize);
            double valueBaseline = captionHeight + (readoutHeight - _value.DesiredSize.Height) / 2 + _value.TextLayout.Baseline;
            // Align the cap-to-baseline span and keep the full caption line available for descenders.
            double top = finalSize.Height / 2 - (captionCapTop + valueBaseline) / 2;
            if (UseLayoutRounding) top = LayoutHelper.RoundLayoutValue(top, LayoutHelper.GetLayoutScale(this));
            top = Math.Clamp(top, 0, Math.Max(0, finalSize.Height - captionHeight - readoutHeight));

            _caption.Arrange(new Rect(0, top, finalSize.Width, captionHeight));
            Rect valueSlot = new(0, top + captionHeight, finalSize.Width, readoutHeight);
            _readout.Arrange(valueSlot);
            _editor?.Arrange(valueSlot);
            return finalSize;
        }
    }
}

internal sealed class PageStepper : NavStepper
{
    internal const int MaximumDisplayLength = 7;

    private readonly TextBlock _reserve = ReserveText();
    private readonly TextBlock _display;
    private bool _editing;
    private bool _writing;
    private string? _number;
    private string? _description;
    private string? _hint;
    private string? _error;
    private string? _summary;

    internal PageStepper(string prefix, string previous, string next)
        : base(prefix + "PageStepper", "file-text", previous, next)
    {
        CenterHost.Classes.Add("nav-stepper-editable");
        _display = ValueText(prefix + "PageValue");
        _display.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(_display, AccessibilityView.Raw);

        Number = new TextBox
        {
            Name = prefix + "PageNumber", Classes = { "nav-stepper-field", "tnum" }, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 6, Opacity = 0
        };
        AutomationProperties.SetAutomationId(Number, Number.Name);

        SetValueContent(_reserve, _display, Number);

        CenterHost.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(CenterHost).Properties.IsLeftButtonPressed || Number.IsFocused) return;
            if (e.Source is Visual source && source.GetSelfAndVisualAncestors().Contains(Number)) return;
            Number.Focus(NavigationMethod.Pointer);
            e.Handled = true;
        };

        Number.TextChanging += (_, _) =>
        {
            if (!_writing) _editing = true;
            SetError(null);
        };
        Number.GotFocus += (_, _) =>
        {
            UpdateEditVisuals();
            Dispatcher.UIThread.Post(() => { if (Number.IsFocused) Number.SelectAll(); }, DispatcherPriority.Input);
        };
        Number.LostFocus += (_, _) =>
        {
            RestoreNumber();
            UpdateEditVisuals();
        };
        Number.AddHandler(KeyDownEvent, OnNumberKeyDown, RoutingStrategies.Tunnel);
    }

    internal TextBox Number { get; }
    internal string DisplayText => _display.Text ?? string.Empty;
    internal event Action<int>? Jump;
    internal Func<string?, (int? Target, string? Error)>? EvaluateJump { get; set; }

    internal static string FormatDisplay(string number, string? total) =>
        total is { Length: > 0 } && number.Length + 1 + total.Length <= MaximumDisplayLength
            ? number + "/" + total
            : number;

    internal void Reserve(string maximum) => _reserve.Text = maximum;

    protected override double MeasureReserveWidth()
    {
        _reserve.Measure(Size.Infinity);
        return _reserve.DesiredSize.Width;
    }

    internal void Present(string number, string? total, string numberName, string? hint, string? description = null)
    {
        if (_number != number || !_editing || !Number.IsKeyboardFocusWithin)
        {
            bool selected = Number.IsFocused && Number.SelectedText == Number.Text;
            _number = number;
            RestoreNumber();
            if (selected) Number.SelectAll();
        }
        _display.Text = FormatDisplay(number, total);
        _hint = hint;
        _description = description ?? (total is { Length: > 0 } ? number + "/" + total : null);
        AutomationProperties.SetName(Number, numberName);
        UpdateHelp();
    }

    internal void PresentSummary(string? summary)
    {
        _summary = summary;
        UpdateHelp();
    }

    private void UpdateEditVisuals()
    {
        bool editing = Number.IsFocused || _error is not null;
        Number.Opacity = editing ? 1 : 0;
        _display.Opacity = editing ? 0 : 1;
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
        UpdateEditVisuals();
        UpdateHelp();
    }

    private void UpdateHelp()
    {
        if (_hint is null)
        {
            ToolTip.SetTip(Number, null);
            ToolTip.SetTip(CenterHost, null);
            AutomationProperties.SetHelpText(Number, null);
            return;
        }
        string? help = _error ?? _summary;
        string tip;
        if (_error is not null)
        {
            tip = _error;
        }
        else
        {
            string? lead = _description is { Length: > 0 }
                && (_summary is null || !_summary.Contains(_description, StringComparison.Ordinal))
                ? _description : null;
            tip = string.Join(Environment.NewLine, new[] { lead, _summary, _hint }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
        ToolTip.SetTip(Number, tip);
        ToolTip.SetTip(CenterHost, tip);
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
        SetValueContent(_reserve, _value);
    }

    internal void Reserve(string maximum) => _reserve.Text = maximum;

    protected override double MeasureReserveWidth()
    {
        _reserve.Measure(Size.Infinity);
        return _reserve.DesiredSize.Width;
    }

    internal void Present(int index, int count, string description, bool marked, bool more = false)
    {
        _value.Text = FormattableString.CurrentCulture($"{index}/{count}") + (more ? "+" : string.Empty);
        _value.Classes.Set("nav-stepper-marked", marked);
        AutomationProperties.SetName(_value, description);
        ToolTip.SetTip(_value, description);
        ToolTip.SetTip(CenterHost, description);
    }
}
