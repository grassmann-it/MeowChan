using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Automation;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using static MeowChan.Desktop.WindowMaterialPreferences;

namespace MeowChan;

public partial class SettingsEditor
{
    private WindowMaterialChoice? _selectedWindowMaterial;
    private int _windowMaterialOpacity = OpacityDefault;
    private bool _windowMaterialGrain = GrainDefault;
    private bool _disableEffectsOnBatteryOrRdp = DisableOnBatteryOrRdpDefault;
    private WindowMaterialState _windowMaterialState = WindowMaterialState.Opaque;
    private WindowMaterialDemo? _windowMaterialDemo;
    private const string MaterialText = WindowMaterialTexts.Prefix;

    internal event Action? WindowMaterialDraftChanged;

    // Real containers also prevent closed-picker keyboard/wheel selection of disabled entries.
    public sealed class WindowMaterialChoice : ComboBoxItem
    {
        public string Value { get; }

        internal WindowMaterialChoice(WindowMaterialMode mode, WindowMaterialUnavailable unavailable)
        {
            Value = mode.ToString();
            string label = WindowMaterialTexts.Choice(mode);
            string? reason = unavailable == WindowMaterialUnavailable.None ? null : WindowMaterialTexts.Reason(unavailable);
            Content = reason == null ? label : $"{label} · {reason}";
            IsEnabled = reason == null;
            AutomationProperties.SetName(this, label);
            if (reason != null) AutomationProperties.SetHelpText(this, reason);
        }
    }

    public IReadOnlyList<WindowMaterialChoice> WindowMaterialChoices { get; private set; } = [];
    public WindowMaterialChoice? SelectedWindowMaterial
    {
        get => _selectedWindowMaterial;
        set
        {
            if (value is { IsEnabled: true } && !_refreshingLanguageLabels) SelectWindowMaterial(value);
        }
    }

    public double WindowMaterialOpacity
    {
        get => _windowMaterialOpacity;
        set
        {
            int next = SliderPercent(value, OpacityMinimum, OpacityMaximum, OpacityDefault);
            if (_windowMaterialOpacity == next) return;
            SetField(ref _windowMaterialOpacity, next, nameof(WindowMaterialOpacity));
            Raise([nameof(WindowMaterialOpacityHint)]);
            UpdateWindowMaterialPreview();
        }
    }

    public bool WindowMaterialGrain
    {
        get => _windowMaterialGrain;
        set
        {
            if (_windowMaterialGrain == value) return;
            SetField(ref _windowMaterialGrain, value, nameof(WindowMaterialGrain));
            UpdateWindowMaterialPreview();
        }
    }

    public bool DisableEffectsOnBatteryOrRdp
    {
        get => _disableEffectsOnBatteryOrRdp;
        set
        {
            if (_disableEffectsOnBatteryOrRdp == value) return;
            SetField(ref _disableEffectsOnBatteryOrRdp, value, nameof(DisableEffectsOnBatteryOrRdp));
            UpdateWindowMaterialPreview();
        }
    }

    private static int SliderPercent(double value, int minimum, int maximum, int fallback) =>
        double.IsFinite(value) ? (int)Math.Round(Math.Clamp(value, minimum, maximum)) : fallback;

    public static double WindowMaterialOpacityMinimum => OpacityMinimum;
    public static double WindowMaterialOpacityMaximum => OpacityMaximum;
    public string WindowMaterialEffectsLabel => Texts.T(MaterialText + "effects");
    public string WindowMaterialLabel => Texts.T(MaterialText + "label");
    public string WindowMaterialHint => Texts.T(MaterialText + "hint");
    public string WindowMaterialPlatformHint => WindowMaterialTexts.PlatformHint;
    public string WindowMaterialOpacityLabel => Texts.T(MaterialText + "tint");
    public string WindowMaterialOpacityHint => Texts.T(MaterialText + "percent", _windowMaterialOpacity, OpacityMinimum, OpacityMaximum, OpacityDefault)
        + " " + Texts.T(MaterialText + "contrast");
    public string WindowMaterialGrainLabel => Texts.T(MaterialText + "grain");
    public string WindowMaterialGrainHint => Texts.T(MaterialText + "grainHint");
    public string WindowMaterialPowerLabel => Texts.T(MaterialText + "power");
    public string WindowMaterialPowerHint => Texts.T(MaterialText + "powerHint");
    public string WindowMaterialStatus => WindowMaterialTexts.Status(WindowMaterialDraft, _windowMaterialState);
    public string WindowMaterialDemoLabel => Texts.T(MaterialText + "demo");

    internal WindowMaterialPreferences WindowMaterialDraft =>
        new(Parse(SelectedWindowMaterial?.Value ?? _config.WindowMaterial), _windowMaterialOpacity, _windowMaterialGrain, _disableEffectsOnBatteryOrRdp);

    private void LoadWindowMaterialDraft(Config config)
    {
        if (WindowMaterialChoices.Count == 0) RefreshWindowMaterialChoices(config.WindowMaterial);
        else SelectWindowMaterial(WindowMaterialChoices.First(item => item.Value == config.WindowMaterial));
        WindowMaterialOpacity = config.WindowMaterialOpacity;
        WindowMaterialGrain = config.WindowMaterialGrain;
        DisableEffectsOnBatteryOrRdp = config.DisableEffectsOnBatteryOrRdp;
    }

    private void SelectWindowMaterial(WindowMaterialChoice choice)
    {
        if (ReferenceEquals(choice, _selectedWindowMaterial)) return;
        SetField(ref _selectedWindowMaterial, choice, nameof(SelectedWindowMaterial));
        UpdateWindowMaterialPreview();
    }

    private void RefreshWindowMaterialChoices(string selected)
    {
        var capabilities = WindowMaterialSystem.Capabilities();
        WindowMaterialChoices = WindowMaterialPolicy.Modes.Select(mode => new WindowMaterialChoice(mode, capabilities.Unavailable(mode))).ToArray();
        _selectedWindowMaterial = WindowMaterialChoices.First(item => item.Value == selected);
        Raise([nameof(WindowMaterialChoices)]);
        Raise([nameof(SelectedWindowMaterial)]);
    }

    private void RefreshWindowMaterialLabels()
    {
        RefreshWindowMaterialChoices(SelectedWindowMaterial?.Value ?? _config.WindowMaterial);
        Raise([nameof(WindowMaterialEffectsLabel), nameof(WindowMaterialLabel), nameof(WindowMaterialHint), nameof(WindowMaterialPlatformHint),
            nameof(WindowMaterialOpacityLabel), nameof(WindowMaterialOpacityHint), nameof(WindowMaterialGrainLabel),
            nameof(WindowMaterialGrainHint), nameof(WindowMaterialPowerLabel), nameof(WindowMaterialPowerHint),
            nameof(WindowMaterialStatus), nameof(WindowMaterialDemoLabel)]);
        _windowMaterialDemo?.RefreshLabels();
    }

    internal void ShowWindowMaterialState(WindowMaterialState state)
    {
        if (_windowMaterialState == state) return;
        _windowMaterialState = state;
        Raise([nameof(WindowMaterialStatus)]);
    }

    private void UpdateWindowMaterialPreview()
    {
        if (_isClosed) return;
        WindowMaterialDraftChanged?.Invoke();
        Raise([nameof(WindowMaterialStatus)]);
        _windowMaterialDemo?.Apply(WindowMaterialDraft);
    }

    private void OnWindowMaterialDemoClick(object? sender, RoutedEventArgs e)
    {
        if (_isClosed || !IsEditable || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (_windowMaterialDemo is { } open) { open.Activate(); return; }
        var demo = new WindowMaterialDemo(WindowMaterialDraft);
        demo.Closed += (_, _) => { if (ReferenceEquals(_windowMaterialDemo, demo)) _windowMaterialDemo = null; };
        _windowMaterialDemo = demo;
        demo.Show(owner);
    }

    internal void CloseWindowMaterialDemo() => _windowMaterialDemo?.Close();
}
