using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// TS-40: one labelled percent slider of the studio (label, slider, value, "Default 100 %, range 0–150 %"). It raises <see cref="ValueChanged"/> for
/// every change, and <see cref="DragStarted"/>/<see cref="DragCompleted"/> around a thumb drag, so density can wait for the release. Setting
/// <see cref="Value"/> from code never raises <see cref="ValueChanged"/>.
/// </summary>
internal sealed class ThemeStudioSlider : StackPanel
{
    private readonly TextBlock _label = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly TextBlock _value = new() { MinWidth = 56, TextAlignment = TextAlignment.End, VerticalAlignment = VerticalAlignment.Center, Classes = { "workspace-meta", "tnum" } };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly Slider _slider = new() { TickFrequency = 1, IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly int _default;
    private readonly string _labelKey, _hintKey;
    private bool _setting;

    internal ThemeStudioSlider(string name, string labelKey, string hintKey, int minimum, int maximum, int defaultValue)
    {
        Name = name;
        Spacing = WorkspaceMetrics.Space4;
        _labelKey = labelKey; _hintKey = hintKey; _default = defaultValue;
        _slider.Name = name + "Slider";
        _slider.Minimum = minimum; _slider.Maximum = maximum; _slider.Value = defaultValue;
        _slider.ValueChanged += (_, e) =>
        {
            if (_setting) return;
            UpdateValueText();
            ValueChanged?.Invoke((int)Math.Round(e.NewValue));
        };
        _slider.AddHandler(Thumb.DragStartedEvent, (_, _) => DragStarted?.Invoke(), handledEventsToo: true);
        _slider.AddHandler(Thumb.DragCompletedEvent, (_, _) => DragCompleted?.Invoke(), handledEventsToo: true);
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space12 };
        row.Children.Add(_slider);
        Grid.SetColumn(_value, 1); row.Children.Add(_value);
        Children.Add(_label); Children.Add(row); Children.Add(_hint);
        ApplyTexts();
    }

    internal event Action<int>? ValueChanged;
    internal event Action? DragStarted, DragCompleted;

    internal Slider Slider => _slider;
    internal TextBlock ValueText => _value;
    internal TextBlock HintText => _hint;

    internal int Value
    {
        get => (int)Math.Round(_slider.Value);
        set
        {
            _setting = true;
            try { _slider.Value = Math.Clamp(value, _slider.Minimum, _slider.Maximum); }
            finally { _setting = false; }
            UpdateValueText();
        }
    }

    internal bool Enabled { get => _slider.IsEnabled; set => _slider.IsEnabled = value; }

    /// <summary>Sets the language-dependent texts; <paramref name="note"/> is appended to the hint (why a control is disabled, when it applies).</summary>
    internal void ApplyTexts(string? note = null)
    {
        _label.Text = Texts.T(_labelKey);
        AutomationProperties.SetName(_slider, _label.Text);
        string range = Texts.T("budgets.themeRange", Texts.T("theme.colors.picker.percent", _default),
            Texts.T("theme.colors.picker.percent", (int)_slider.Minimum), Texts.T("theme.colors.picker.percent", (int)_slider.Maximum));
        _hint.Text = string.IsNullOrEmpty(note) ? Texts.T(_hintKey) + " " + range : Texts.T(_hintKey) + " " + range + " " + note;
        UpdateValueText();
    }

    private void UpdateValueText() => _value.Text = Texts.T("theme.colors.picker.percent", Value);
}
