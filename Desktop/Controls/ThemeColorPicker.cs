using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>Sizes of the colour dialog and its picker, all on the 8 dip grid (TH3).</summary>
internal static class ThemeColorsMetrics
{
    /// <summary>The square swatch button of a row and of a preset (the input height).</summary>
    internal const double Swatch = 40;
    /// <summary>Height of the two-tone swatch of an accent preset (the width is <see cref="Swatch"/>).</summary>
    internal const double PresetSwatchHeight = 24;
    /// <summary>The hex field of a row.</summary>
    internal const double HexField = 104;
    /// <summary>The picker's width: fits the Semi-themed Avalonia ColorView and contrast banner without horizontal scrolling.</summary>
    internal const double PickerWidth = 320;
    /// <summary>The height of the embedded Avalonia ColorView (spectrum, palette, and Hex/RGB/HSV tabs).</summary>
    internal const double PickerViewHeight = 320;
    /// <summary>The sample of the chosen colour in the picker header.</summary>
    internal const double PickerSample = 36;
    /// <summary>The width of the live preview card beside the role list.</summary>
    internal const double PreviewWidth = 280;
    /// <summary>Space between the role list and the preview card.</summary>
    internal const double ColumnGap = 16;
}

// Text updates can remeasure the glyphs inside a slot without changing the desired size reported to the picker.
internal sealed class ThemeColorPickerText : TextBlock
{
    internal ThemeColorPickerText(string lineHeightResource, int lines = 1)
    {
        MaxLines = lines;
        TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap;
        TextTrimming = TextTrimming.CharacterEllipsis;
        this[!LineHeightProperty] = new DynamicResourceExtension(lineHeightResource);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        Size textSize = base.MeasureOverride(availableSize);
        double lineHeight = double.IsNaN(LineHeight) ? FontSize * 1.4 : LineHeight;
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : textSize.Width, lineHeight * MaxLines);
    }
}

/// <summary>
/// Avalonia 12.2 <see cref="ColorView"/>-backed colour picker (styled by Semi.Avalonia.ColorPicker): spectrum, curated Light/Dark
/// palette (<see cref="ThemeColorPalette"/>), Hex/RGB/HSV component editing (opaque only; alpha is disabled and hidden), a live
/// WCAG contrast card against the paired background/surface, and Reset/Done actions. <see cref="ColorChanged"/> follows every user
/// change; setting <see cref="Color"/> from code never raises it.
/// </summary>
internal sealed class ThemeColorPicker : StackPanel
{
    private sealed record ContrastContext(Color CounterpartColor, string CounterpartRoleId, double Minimum,
        bool IsTextPair, bool ColorIsBackground, double? ExplicitRatio);

    private readonly Border _sample = new()
    {
        Name = "ThemeColorPickerSample",
        Width = ThemeColorsMetrics.PickerSample,
        Height = ThemeColorsMetrics.PickerSample,
        BorderThickness = new Thickness(1)
    };
    private readonly TextBlock _hexText = new ThemeColorPickerText("Workspace.LineHeight.Body")
        { Name = "ThemeColorPickerHex", Classes = { "workspace-field-label", "tnum" } };
    private readonly TextBlock _componentsText = new ThemeColorPickerText("Workspace.LineHeight.Small")
        { Name = "ThemeColorPickerComponents", Classes = { "muted", "tnum" } };
    private readonly ColorView _colorView = new()
    {
        Name = "ThemeColorPickerView",
        Height = ThemeColorsMetrics.PickerViewHeight,
        IsAlphaEnabled = false,
        IsAlphaVisible = false,
        IsColorSpectrumVisible = true,
        IsColorPaletteVisible = true,
        IsColorComponentsVisible = true,
        IsColorModelVisible = true,
        IsHexInputVisible = true,
        IsComponentSliderVisible = true,
        IsComponentTextInputVisible = true,
        IsColorPreviewVisible = true,
        IsAccentColorsVisible = true,
        ColorModel = ColorModel.Hsva,
        SelectedIndex = (int)ColorViewTab.Spectrum,
        Palette = ThemeColorPalette.Light
    };
    private readonly Border _contrastCard = new()
    {
        Name = "ThemeColorPickerContrastCard",
        Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8),
        BorderThickness = new Thickness(1),
        IsVisible = false
    };
    private readonly Border _contrastSample = new()
    {
        Name = "ThemeColorPickerContrastSample",
        MinWidth = 40,
        Padding = new Thickness(WorkspaceMetrics.Space8, 0),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _contrastSampleText = new()
    {
        Name = "ThemeColorPickerContrastSampleText",
        Text = "Aa",
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _contrastText = new ThemeColorPickerText("Workspace.LineHeight.Body", lines: 2)
        { Name = "ThemeColorPickerContrast", Classes = { "tnum" } };
    private readonly TextBlock _contrastAgainst = new ThemeColorPickerText("Workspace.LineHeight.Small")
        { Name = "ThemeColorPickerContrastAgainst", Classes = { "muted" } };
    private readonly Button _reset = new() { Name = "ThemeColorPickerReset", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
    private readonly Button _done = new() { Name = "ThemeColorPickerDone", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Grid _actionsRow;

    private TabControl? _tabControl;
    private TextBox? _hexInput;
    private ContrastContext? _contrast;
    private bool _updating;
    private bool _canReset;
    private Color _color;

    internal ThemeColorPicker()
    {
        Spacing = WorkspaceMetrics.Space8;
        Width = ThemeColorsMetrics.PickerWidth;
        _colorView[!WidthProperty] = this[!WidthProperty];

        _sample[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        _sample[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder");
        _componentsText[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
        _contrastCard[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel");
        _contrastCard[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder");
        _contrastCard[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        _contrastSample[!Layoutable.MinHeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeControl);
        _contrastSample[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro");
        _contrastSample[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.ControlBorder");
        _contrastAgainst[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
        AutomationProperties.SetAccessibilityView(_contrastSample, AccessibilityView.Raw);
        AutomationProperties.SetLiveSetting(_contrastText, AutomationLiveSetting.Polite);

        Grid headerRow = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        headerRow.Children.Add(_sample);
        StackPanel readout = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _hexText, _componentsText } };
        Grid.SetColumn(readout, 1);
        headerRow.Children.Add(readout);

        _contrastSample.Child = _contrastSampleText;
        Grid contrastLayout = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
        contrastLayout.Children.Add(_contrastSample);
        StackPanel contrastTexts = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _contrastText, _contrastAgainst } };
        Grid.SetColumn(contrastTexts, 1);
        contrastLayout.Children.Add(contrastTexts);
        _contrastCard.Child = contrastLayout;

        IconButtons.WithText(_reset, "rotate-ccw");
        _actionsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        _actionsRow.Children.Add(_reset);
        Grid.SetColumn(_done, 2);
        _actionsRow.Children.Add(_done);

        Children.Add(headerRow);
        Children.Add(_colorView);
        Children.Add(_contrastCard);
        Children.Add(_actionsRow);

        _colorView.ColorChanged += OnColorViewColorChanged;
        _colorView.TemplateApplied += OnColorViewTemplateApplied;
        _reset.Click += (_, _) => ResetRequested?.Invoke(this, EventArgs.Empty);
        _done.Click += (_, _) => DoneRequested?.Invoke(this, EventArgs.Empty);

        ApplyTexts();
        Show(Opaque(default));
    }

    /// <summary>Raised after the user changed the colour through the spectrum, palette, hex, RGB, or HSV inputs.</summary>
    internal event EventHandler? ColorChanged;

    /// <summary>The user pressed Reset inside the picker.</summary>
    internal event EventHandler? ResetRequested;

    /// <summary>The user asked to close the picker (the Done button).</summary>
    internal event EventHandler? DoneRequested;

    internal ColorView ColorView => _colorView;
    internal Button ResetButton => _reset;
    internal Button DoneButton => _done;
    internal TextBlock HexText => _hexText;
    internal TextBlock ComponentsText => _componentsText;
    internal Border ContrastCard => _contrastCard;
    internal Border ContrastSample => _contrastSample;
    internal TextBlock ContrastSampleText => _contrastSampleText;
    internal TextBlock ContrastText => _contrastText;
    internal TextBlock ContrastAgainstText => _contrastAgainst;

    /// <summary>Whether the Done button is shown (hidden when an outer flyout provides Apply/Cancel actions).</summary>
    internal bool ShowDoneButton
    {
        get => _done.IsVisible;
        set => _done.IsVisible = value;
    }

    /// <summary>Whether the built-in Reset button can be invoked.</summary>
    internal bool CanReset
    {
        get => _canReset;
        set
        {
            _canReset = value;
            _reset.IsEnabled = value;
        }
    }

    /// <summary>The chosen colour (opaque). Setting it updates the view without raising <see cref="ColorChanged"/>.</summary>
    internal Color Color
    {
        get => _color;
        set => Show(Opaque(value));
    }

    /// <summary>Switches the palette tab between the curated Light and Dark palettes.</summary>
    internal void SetPalette(ThemeTokenTheme theme)
    {
        ThemeColorPalette palette = ThemeColorPalette.For(theme);
        if (ReferenceEquals(_colorView.Palette, palette)) return;
        _updating = true;
        try { _colorView.Palette = palette; }
        finally { _updating = false; }
    }

    /// <summary>Shows live WCAG contrast from a role view (reusing the exact contrast ratio measured by the configurator model).</summary>
    internal void SetContrast(ThemeRoleView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _contrast = new ContrastContext(Opaque(view.CounterpartColor), view.CounterpartRoleId, view.Minimum,
            view.IsTextPair, view.IsSurfaceRole, view.Ratio);
        RefreshContrast();
    }

    /// <summary>Shows live WCAG contrast of the picked colour against <paramref name="counterpartColor"/>.</summary>
    internal void SetContrast(Color counterpartColor, string counterpartRoleId, double minimum, bool colorIsBackground = false)
    {
        _contrast = new ContrastContext(Opaque(counterpartColor), counterpartRoleId, minimum,
            minimum >= ContrastGate.TextMinimum, colorIsBackground, ExplicitRatio: null);
        RefreshContrast();
    }

    /// <summary>Moves keyboard focus into the picker when its flyout opens.</summary>
    internal void FocusInitialControl()
    {
        if (_tabControl?.SelectedItem is Control selected && selected.Focusable && selected.Focus()) return;
        if (_colorView.Focusable && _colorView.Focus()) return;
        if (_done.IsVisible && _done.Focus()) return;
        _reset.Focus();
    }

    /// <summary>Sets the language-dependent texts; called again after a language change.</summary>
    internal void ApplyTexts()
    {
        string resetLabel = Texts.T("theme.colors.picker.reset");
        _reset.Content = resetLabel;
        AutomationProperties.SetName(_reset, resetLabel);
        ToolTip.SetTip(_reset, resetLabel);

        string doneLabel = Texts.T("theme.colors.picker.done");
        _done.Content = doneLabel;
        AutomationProperties.SetName(_done, doneLabel);

        RedrawReadouts();
        RefreshContrast();
        ApplyColorViewTemplateTexts();
    }

    private void Show(Color color)
    {
        _color = color;
        _updating = true;
        try
        {
            if (_colorView.Color != color) _colorView.Color = color;
            RedrawReadouts();
            if (_contrast != null)
            {
                _contrast = _contrast with { ExplicitRatio = null };
                RefreshContrast();
            }
        }
        finally { _updating = false; }
    }

    private void OnColorViewColorChanged(object? sender, ColorChangedEventArgs e)
    {
        if (_updating) return;
        Color opaque = Opaque(e.NewColor);
        if (opaque == _color) return;
        _updating = true;
        try
        {
            _color = opaque;
            RedrawReadouts();
            if (_contrast != null)
            {
                _contrast = _contrast with { ExplicitRatio = null };
                RefreshContrast();
            }
        }
        finally { _updating = false; }
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnColorViewTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        _tabControl = e.NameScope.Find<TabControl>("PART_TabControl");
        _hexInput = e.NameScope.Find<TextBox>("PART_HexTextBox");
        ApplyColorViewTemplateTexts();
    }

    private void ApplyColorViewTemplateTexts()
    {
        if (_tabControl != null)
        {
            TabItem[] tabs = _tabControl.Items.OfType<TabItem>().ToArray();
            string[] keys = ["theme.colors.picker.tabSpectrum", "theme.colors.picker.tabPalette", "theme.colors.picker.tabComponents"];
            for (int index = 0; index < tabs.Length && index < keys.Length; index++)
            {
                string label = Texts.T(keys[index]);
                AutomationProperties.SetName(tabs[index], label);
                ToolTip.SetTip(tabs[index], label);
            }
        }
        if (_hexInput != null)
        {
            string hexLabel = Texts.T("theme.colors.picker.hexInput");
            AutomationProperties.SetName(_hexInput, hexLabel);
            ToolTip.SetTip(_hexInput, hexLabel);
        }
    }

    private void RedrawReadouts()
    {
        string hex = ThemeColorMath.Format(_color);
        _sample.Background = new SolidColorBrush(_color);
        _hexText.Text = hex;
        _componentsText.Text = ThemeColorsText.PickerComponents(_color);
        ToolTip.SetTip(_componentsText, _componentsText.Text);
        AutomationProperties.SetName(_sample, Texts.T("theme.colors.picker.sample") + " " + hex);
    }

    private void RefreshContrast()
    {
        if (_contrast == null)
        {
            _contrastCard.IsVisible = false;
            return;
        }
        _contrastCard.IsVisible = true;
        double ratio = _contrast.ExplicitRatio
            ?? ContrastRules.Contrast(ThemeColorMath.Format(_color), ThemeColorMath.Format(_contrast.CounterpartColor));
        WcagContrastLevel level = ThemeColorMath.WcagLevel(ratio, _contrast.Minimum);
        bool passes = level != WcagContrastLevel.Fail;
        _contrastText.Text = ThemeColorsText.PickerContrast(ratio, _contrast.Minimum, _contrast.IsTextPair);
        ToolTip.SetTip(_contrastText, _contrastText.Text);
        SetClass(_contrastText, "workspace-error", !passes);
        string counterpartName = ThemeColorsText.RoleName(_contrast.CounterpartRoleId);
        string against = ThemeColorsText.PickerAgainst(counterpartName, _contrast.CounterpartColor);
        _contrastAgainst.Text = against;
        ToolTip.SetTip(_contrastAgainst, against);
        AutomationProperties.SetHelpText(_contrastText, against);
        Color background = _contrast.ColorIsBackground ? _color : _contrast.CounterpartColor;
        Color foreground = _contrast.ColorIsBackground ? _contrast.CounterpartColor : _color;
        _contrastSample.Background = new SolidColorBrush(background);
        _contrastSampleText.Foreground = new SolidColorBrush(foreground);
    }

    private static void SetClass(Control control, string name, bool on)
    {
        if (on && !control.Classes.Contains(name)) control.Classes.Add(name);
        else if (!on) control.Classes.Remove(name);
    }

    private static Color Opaque(Color color) => Color.FromRgb(color.R, color.G, color.B);
}
