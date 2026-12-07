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
    private WindowMaterialZones _windowMaterialZones = DefaultZones;
    private bool _windowMaterialGrain = GrainDefault;
    private bool _windowMaterialPauseDuringActivity = true;
    private int _windowMaterialRestoreDelayMs = RestoreDelayDefault;
    private bool _disableEffectsOnBatteryOrRdp = DisableOnBatteryOrRdpDefault;
    private WindowMaterialState _windowMaterialState = WindowMaterialState.Opaque;
    private WindowMaterialTint _windowMaterialTint;
    private WindowMaterialDemo? _windowMaterialDemo;
    private const string MaterialText = WindowMaterialTexts.Prefix;

    internal event Action? WindowMaterialDraftChanged;

    // Real containers also prevent closed-picker keyboard/wheel selection of disabled entries.
    public sealed class WindowMaterialChoice : ComboBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ComboBoxItem);

        public string Value { get; }

        internal WindowMaterialChoice(WindowMaterialMode mode, WindowMaterialUnavailable unavailable)
        {
            Value = mode.ToString();
            string label = WindowMaterialTexts.Choice(mode);
            string? reason = unavailable == WindowMaterialUnavailable.None ? null : WindowMaterialTexts.Reason(unavailable);
            Content = label;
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
            int next = SliderInteger(value, OpacityMinimum, OpacityMaximum, OpacityDefault);
            if (_windowMaterialOpacity == next) return;
            SetField(ref _windowMaterialOpacity, next, nameof(WindowMaterialOpacity));
            Raise([nameof(WindowMaterialOpacityHint), nameof(WindowMaterialOpacityDisplayText)]);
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

    public bool WindowMaterialPauseDuringActivity
    {
        get => _windowMaterialPauseDuringActivity;
        set
        {
            if (_windowMaterialPauseDuringActivity == value) return;
            SetField(ref _windowMaterialPauseDuringActivity, value, nameof(WindowMaterialPauseDuringActivity));
            UpdateWindowMaterialPreview();
        }
    }

    public double WindowMaterialRestoreDelayMs
    {
        get => _windowMaterialRestoreDelayMs;
        set
        {
            int next = SliderInteger(value, RestoreDelayMinimum, RestoreDelayMaximum, RestoreDelayDefault);
            if (_windowMaterialRestoreDelayMs == next) return;
            SetField(ref _windowMaterialRestoreDelayMs, next, nameof(WindowMaterialRestoreDelayMs));
            Raise([nameof(WindowMaterialRestoreDelayDisplayText)]);
            UpdateWindowMaterialPreview();
        }
    }

    public bool WindowMaterialTitleBar
    {
        get => HasWindowMaterialZone(WindowMaterialZones.TitleBar);
        set => SetWindowMaterialZone(WindowMaterialZones.TitleBar, value);
    }

    public bool WindowMaterialNavigation
    {
        get => HasWindowMaterialZone(WindowMaterialZones.Navigation);
        set => SetWindowMaterialZone(WindowMaterialZones.Navigation, value);
    }

    public bool WindowMaterialDocks
    {
        get => HasWindowMaterialZone(WindowMaterialZones.Docks);
        set => SetWindowMaterialZone(WindowMaterialZones.Docks, value);
    }

    public bool WindowMaterialPopups
    {
        get => HasWindowMaterialZone(WindowMaterialZones.Popups);
        set => SetWindowMaterialZone(WindowMaterialZones.Popups, value);
    }

    public bool WindowMaterialSettingsAndAbout
    {
        get => HasWindowMaterialZone(WindowMaterialZones.SettingsAndAbout);
        set => SetWindowMaterialZone(WindowMaterialZones.SettingsAndAbout, value);
    }

    private bool HasWindowMaterialZone(WindowMaterialZones zone) => (_windowMaterialZones & zone) != 0;

    private void SetWindowMaterialZone(WindowMaterialZones zone, bool enabled) =>
        SetWindowMaterialZones(enabled ? _windowMaterialZones | zone : _windowMaterialZones & ~zone);

    private void SetWindowMaterialZones(WindowMaterialZones zones)
    {
        if (_windowMaterialZones == zones) return;
        _windowMaterialZones = zones;
        Raise([nameof(WindowMaterialTitleBar), nameof(WindowMaterialNavigation), nameof(WindowMaterialDocks),
            nameof(WindowMaterialPopups), nameof(WindowMaterialSettingsAndAbout)]);
        UpdateWindowMaterialPreview();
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

    private static int SliderInteger(double value, int minimum, int maximum, int fallback) =>
        double.IsFinite(value) ? (int)Math.Round(Math.Clamp(value, minimum, maximum)) : fallback;

    public static double WindowMaterialOpacityMinimum => OpacityMinimum;
    public static double WindowMaterialOpacityMaximum => OpacityMaximum;
    public string WindowMaterialEffectsLabel => Texts.T(MaterialText + "effects");
    public string WindowMaterialLabel => Texts.T(MaterialText + "label");
    public string WindowMaterialHint => Texts.T(MaterialText + "hint");
    public string WindowMaterialZonesLabel => Texts.T(MaterialText + "zones");
    public string WindowMaterialZonesHint => Texts.T(MaterialText + "zonesHint");
    public string WindowMaterialTitleBarLabel => WindowMaterialTexts.Zone(WindowMaterialZones.TitleBar);
    public string WindowMaterialNavigationLabel => WindowMaterialTexts.Zone(WindowMaterialZones.Navigation);
    public string WindowMaterialDocksLabel => WindowMaterialTexts.Zone(WindowMaterialZones.Docks);
    public string WindowMaterialPopupsLabel => WindowMaterialTexts.Zone(WindowMaterialZones.Popups);
    public string WindowMaterialSettingsAndAboutLabel => WindowMaterialTexts.Zone(WindowMaterialZones.SettingsAndAbout);
    public string WindowMaterialPlatformHint => WindowMaterialTexts.PlatformHint;
    public string WindowMaterialOpacityLabel => Texts.T(MaterialText + "tint");
    public string WindowMaterialOpacityHint => Texts.T(MaterialText + "percent", _windowMaterialOpacity, OpacityMinimum, OpacityMaximum, OpacityDefault)
        + " " + Texts.T(MaterialText + "contrast");
    public string WindowMaterialOpacityDisplayText => Texts.T("theme.colors.picker.percent", _windowMaterialOpacity);
    public string WindowMaterialGrainLabel => Texts.T(MaterialText + "grain");
    public string WindowMaterialGrainHint => Texts.T(MaterialText + "grainHint");
    public static double WindowMaterialRestoreDelayMinimum => RestoreDelayMinimum;
    public static double WindowMaterialRestoreDelayMaximum => RestoreDelayMaximum;
    public string WindowMaterialPauseDuringActivityLabel => Texts.T(MaterialText + "pauseDuringActivity");
    public string WindowMaterialRestoreDelayLabel => Texts.T(MaterialText + "restoreDelay");
    public string WindowMaterialRestoreDelayDisplayText => Texts.T(MaterialText + "milliseconds", _windowMaterialRestoreDelayMs);
    public string WindowMaterialStatus => WindowMaterialTexts.Status(WindowMaterialDraft, _windowMaterialState, _windowMaterialTint);
    public string WindowMaterialDemoLabel => Texts.T(MaterialText + "demo");

    internal WindowMaterialPreferences WindowMaterialDraft =>
        new(Parse(SelectedWindowMaterial?.Value ?? _config.WindowMaterial), _windowMaterialOpacity, _windowMaterialGrain,
            _disableEffectsOnBatteryOrRdp, _windowMaterialZones, _windowMaterialPauseDuringActivity, _windowMaterialRestoreDelayMs);

    private void LoadWindowMaterialDraft(Config config)
    {
        if (WindowMaterialChoices.Count == 0) RefreshWindowMaterialChoices(config.WindowMaterial);
        else SelectWindowMaterial(WindowMaterialChoices.First(item => item.Value == config.WindowMaterial));
        SetWindowMaterialZones(config.WindowMaterialZoneMask);
        WindowMaterialOpacity = config.WindowMaterialOpacity;
        WindowMaterialGrain = config.WindowMaterialGrain;
        WindowMaterialPauseDuringActivity = config.WindowMaterialPauseDuringActivity;
        WindowMaterialRestoreDelayMs = config.WindowMaterialRestoreDelayMs;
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
            nameof(WindowMaterialZonesLabel), nameof(WindowMaterialZonesHint), nameof(WindowMaterialTitleBarLabel), nameof(WindowMaterialNavigationLabel),
            nameof(WindowMaterialDocksLabel), nameof(WindowMaterialPopupsLabel), nameof(WindowMaterialSettingsAndAboutLabel),
            nameof(WindowMaterialOpacityLabel), nameof(WindowMaterialOpacityHint), nameof(WindowMaterialOpacityDisplayText), nameof(WindowMaterialGrainLabel),
            nameof(WindowMaterialGrainHint), nameof(WindowMaterialPauseDuringActivityLabel), nameof(WindowMaterialRestoreDelayLabel),
            nameof(WindowMaterialRestoreDelayDisplayText),
            nameof(WindowMaterialStatus), nameof(WindowMaterialDemoLabel)]);
        _windowMaterialDemo?.RefreshLabels();
    }

    internal void ShowWindowMaterialState(WindowMaterialState state, WindowMaterialTint tint = default)
    {
        if (_windowMaterialState == state && _windowMaterialTint == tint) return;
        _windowMaterialState = state;
        _windowMaterialTint = tint;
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
