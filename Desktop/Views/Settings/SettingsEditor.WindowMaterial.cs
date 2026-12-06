using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using static MeowChan.Desktop.WindowMaterialPreferences;

namespace MeowChan;

public partial class SettingsEditor
{
    private SettingsChoice? _selectedWindowMaterial;
    private int _windowMaterialOpacity = OpacityDefault;
    private int _windowMaterialTint = TintDefault;
    private WindowTransparencyLevel _windowMaterialLevel = WindowTransparencyLevel.None;
    private bool _windowMaterialHasVideo;
    private WindowMaterialDemo? _windowMaterialDemo;
    private const string MaterialText = WindowMaterialTexts.Prefix;

    internal event Action? WindowMaterialDraftChanged;

    public IReadOnlyList<SettingsChoice> WindowMaterialChoices { get; private set; } = [];
    public SettingsChoice? SelectedWindowMaterial
    {
        get => _selectedWindowMaterial;
        set
        {
            if (value is null || value == _selectedWindowMaterial || _refreshingLanguageLabels) return;
            SetField(ref _selectedWindowMaterial, value, nameof(SelectedWindowMaterial));
            UpdateWindowMaterialPreview();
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

    public double WindowMaterialTint
    {
        get => _windowMaterialTint;
        set
        {
            int next = SliderPercent(value, TintMinimum, TintMaximum, TintDefault);
            if (_windowMaterialTint == next) return;
            SetField(ref _windowMaterialTint, next, nameof(WindowMaterialTint));
            Raise([nameof(WindowMaterialTintHint)]);
            UpdateWindowMaterialPreview();
        }
    }

    private static int SliderPercent(double value, int minimum, int maximum, int fallback) =>
        double.IsFinite(value) ? (int)Math.Round(Math.Clamp(value, minimum, maximum)) : fallback;

    public static double WindowMaterialOpacityMinimum => OpacityMinimum;
    public static double WindowMaterialOpacityMaximum => OpacityMaximum;
    public static double WindowMaterialTintMinimum => TintMinimum;
    public static double WindowMaterialTintMaximum => TintMaximum;

    public string WindowMaterialLabel => Texts.T(MaterialText + "label");
    public string WindowMaterialHint => Texts.T(MaterialText + "hint");
    public string WindowMaterialPlatformHint => WindowMaterialTexts.PlatformHint;
    public string WindowMaterialOpacityLabel => Texts.T(MaterialText + "opacity");
    public string WindowMaterialTintLabel => Texts.T(MaterialText + "tint");
    public string WindowMaterialOpacityHint => Texts.T(MaterialText + "percent", _windowMaterialOpacity, OpacityMinimum, OpacityMaximum, OpacityDefault);
    public string WindowMaterialTintHint => Texts.T(MaterialText + "percent", _windowMaterialTint, TintMinimum, TintMaximum, TintDefault);
    public string WindowMaterialStatus => WindowMaterialTexts.Status(WindowMaterialDraft.Mode, _windowMaterialLevel, _windowMaterialHasVideo);
    public string WindowMaterialDemoLabel => Texts.T(MaterialText + "demo");

    internal WindowMaterialPreferences WindowMaterialDraft =>
        new(Parse(SelectedWindowMaterial?.Value ?? _config.WindowMaterial), _windowMaterialOpacity, _windowMaterialTint);

    private void LoadWindowMaterialDraft(Config config)
    {
        if (WindowMaterialChoices.Count == 0) RefreshWindowMaterialChoices(config.WindowMaterial);
        else SelectedWindowMaterial = WindowMaterialChoices.First(item => item.Value == config.WindowMaterial);
        WindowMaterialOpacity = config.WindowMaterialOpacity;
        WindowMaterialTint = config.WindowMaterialTint;
    }

    private void RefreshWindowMaterialChoices(string selected)
    {
        WindowMaterialChoices = WindowMaterialPolicy.Modes.Select(mode => new SettingsChoice(mode.ToString(), WindowMaterialTexts.Choice(mode))).ToArray();
        Raise([nameof(WindowMaterialChoices)]);
        SettingsChoice choice = WindowMaterialChoices.First(item => item.Value == selected);
        if (_refreshingLanguageLabels)
        {
            _selectedWindowMaterial = choice;
            Raise([nameof(SelectedWindowMaterial)]);
        }
        else SelectedWindowMaterial = choice;
    }

    private void RefreshWindowMaterialLabels()
    {
        RefreshWindowMaterialChoices(SelectedWindowMaterial?.Value ?? _config.WindowMaterial);
        Raise([nameof(WindowMaterialLabel), nameof(WindowMaterialHint), nameof(WindowMaterialPlatformHint),
            nameof(WindowMaterialOpacityLabel), nameof(WindowMaterialTintLabel), nameof(WindowMaterialOpacityHint),
            nameof(WindowMaterialTintHint), nameof(WindowMaterialStatus), nameof(WindowMaterialDemoLabel)]);
        _windowMaterialDemo?.RefreshLabels();
    }

    internal void ShowWindowMaterialLevel(WindowTransparencyLevel actual, bool hasVideo)
    {
        if (_windowMaterialLevel == actual && _windowMaterialHasVideo == hasVideo) return;
        _windowMaterialLevel = actual;
        _windowMaterialHasVideo = hasVideo;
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
