using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>FX-05/FX-07 viewer blurred/ambient backdrop, battery/RDP effects guard, and backdrop cache bound in SettingsEditor.</summary>
public partial class SettingsEditor
{
    private SettingsChoice? _selectedViewerBackdropMode;
    private double _viewerBackdropIntensityPercent = Config.ViewerBackdropIntensityPercentDefault;
    private bool _disableEffectsOnBatteryOrRdp = Config.DisableEffectsOnBatteryOrRdpDefault;
    private decimal? _viewerBackdropCacheEntries = Config.ViewerBackdropCacheEntriesDefault;

    public string EffectsHeadingLabel => Texts.T("settings.effects");
    public string ViewerBackdropModeLabel => Texts.T("settings.viewerBackdrop");
    public string ViewerBackdropModeHint => Texts.T("settings.viewerBackdrop.hint");
    public string ViewerBackdropIntensityPercentLabel => Texts.T("settings.viewerBackdropIntensity");
    public string ViewerBackdropIntensityPercentHint => Texts.T(
        "settings.viewerBackdropIntensity.hint",
        Config.ViewerBackdropIntensityPercentDefault,
        Config.ViewerBackdropIntensityPercentMinimum,
        Config.ViewerBackdropIntensityPercentMaximum);
    public string ViewerBackdropIntensityDisplay =>
        ((int)Math.Round(_viewerBackdropIntensityPercent)).ToString(CultureInfo.CurrentCulture) + " %";
    public string DisableEffectsOnBatteryOrRdpLabel => Texts.T("settings.effects.disableOnBatteryOrRdp");
    public string DisableEffectsOnBatteryOrRdpHint => Texts.T("settings.effects.disableOnBatteryOrRdp.hint");
    public string ViewerBackdropCacheEntriesLabel => Texts.T("budgets.viewerBackdropCacheEntries");
    public string ViewerBackdropCacheEntriesHint => Texts.T(
        "budgets.viewerBackdropCacheEntriesHint",
        Config.ViewerBackdropCacheEntriesDefault,
        Config.ViewerBackdropCacheEntriesMinimum,
        Config.ViewerBackdropCacheEntriesMaximum);
    public string ViewerBackdropCacheEntriesHelp => FieldHelp(
        nameof(ViewerBackdropCacheEntriesInput),
        Texts.T("settings.unitCount") + ". " + ViewerBackdropCacheEntriesHint);

    public IReadOnlyList<SettingsChoice> ViewerBackdropModeChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public SettingsChoice? SelectedViewerBackdropMode
    {
        get => _selectedViewerBackdropMode;
        set
        {
            // Replacing ItemsSource during a language refresh can temporarily clear the selection.
            if (value != null) SetField(ref _selectedViewerBackdropMode, value, nameof(SelectedViewerBackdropMode));
        }
    }

    public double ViewerBackdropIntensityPercent
    {
        get => _viewerBackdropIntensityPercent;
        set
        {
            double clamped = double.IsFinite(value)
                ? Math.Clamp(Math.Round(value), Config.ViewerBackdropIntensityPercentMinimum, Config.ViewerBackdropIntensityPercentMaximum)
                : Config.ViewerBackdropIntensityPercentDefault;
            if (Math.Abs(_viewerBackdropIntensityPercent - clamped) < 1e-9) return;
            SetField(ref _viewerBackdropIntensityPercent, clamped, nameof(ViewerBackdropIntensityPercent));
            if (!_isClosed) Raise(new[] { nameof(ViewerBackdropIntensityDisplay) });
        }
    }

    public bool DisableEffectsOnBatteryOrRdp
    {
        get => _disableEffectsOnBatteryOrRdp;
        set => SetField(ref _disableEffectsOnBatteryOrRdp, value, nameof(DisableEffectsOnBatteryOrRdp));
    }

    public decimal? ViewerBackdropCacheEntries
    {
        get => _viewerBackdropCacheEntries;
        set => SetField(ref _viewerBackdropCacheEntries, value, nameof(ViewerBackdropCacheEntries));
    }

    private void RefreshViewerBackdropChoices(string mode)
    {
        string normalized = Config.NormalizeViewerBackdropMode(mode);
        ViewerBackdropModeChoices =
        [
            new SettingsChoice(Config.ViewerBackdropModeSolid, Texts.T("settings.viewerBackdrop.solid")),
            new SettingsChoice(Config.ViewerBackdropModeBlurredMedia, Texts.T("settings.viewerBackdrop.blurredMedia")),
            new SettingsChoice(Config.ViewerBackdropModeAmbient, Texts.T("settings.viewerBackdrop.ambient")),
        ];
        Raise(new[] { nameof(ViewerBackdropModeChoices) });
        SettingsChoice selected = ViewerBackdropModeChoices.FirstOrDefault(item => item.Value == normalized) ?? ViewerBackdropModeChoices[0];
        if (_refreshingLanguageLabels)
        {
            _selectedViewerBackdropMode = selected;
            Raise(new[] { nameof(SelectedViewerBackdropMode) });
        }
        else SelectedViewerBackdropMode = selected;
    }

    private void LoadViewerBackdropInterfaceDraft(Config config)
    {
        ViewerBackdropIntensityPercent = config.ViewerBackdropIntensityPercent;
        ViewerBackdropIntensityPercentInput.Value = config.ViewerBackdropIntensityPercent;
        DisableEffectsOnBatteryOrRdp = config.DisableEffectsOnBatteryOrRdp;
        RefreshViewerBackdropChoices(config.ViewerBackdropMode);
    }

    private void LoadViewerBackdropCacheDraft(Config config)
    {
        ViewerBackdropCacheEntries = config.ViewerBackdropCacheEntries;
        ResetNumber(ViewerBackdropCacheEntriesInput, config.ViewerBackdropCacheEntries);
    }

    private void ApplyViewerBackdropDraft(Config candidate)
    {
        candidate.ViewerBackdropMode = Config.NormalizeViewerBackdropMode(SelectedViewerBackdropMode?.Value);
        candidate.ViewerBackdropIntensityPercent = Math.Clamp(
            (int)Math.Round(ViewerBackdropIntensityPercent),
            Config.ViewerBackdropIntensityPercentMinimum,
            Config.ViewerBackdropIntensityPercentMaximum);
        candidate.DisableEffectsOnBatteryOrRdp = DisableEffectsOnBatteryOrRdp;
        candidate.ViewerBackdropCacheEntries = GetInteger(
            ViewerBackdropCacheEntries,
            ViewerBackdropCacheEntriesLabel,
            Config.ViewerBackdropCacheEntriesMinimum,
            Config.ViewerBackdropCacheEntriesMaximum);
    }

    private void ResetViewerBackdropInterfaceDraft(Config defaults)
    {
        SelectedViewerBackdropMode = Choice(ViewerBackdropModeChoices, defaults.ViewerBackdropMode) ?? ViewerBackdropModeChoices.FirstOrDefault();
        ViewerBackdropIntensityPercent = defaults.ViewerBackdropIntensityPercent;
        ViewerBackdropIntensityPercentInput.Value = defaults.ViewerBackdropIntensityPercent;
        DisableEffectsOnBatteryOrRdp = defaults.DisableEffectsOnBatteryOrRdp;
    }

    private void ResetViewerBackdropCacheGroupDraft(Config defaults)
    {
        ViewerBackdropCacheEntries = defaults.ViewerBackdropCacheEntries;
        ResetGroupNumber(ViewerBackdropCacheEntriesInput, defaults.ViewerBackdropCacheEntries);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> ViewerBackdropNumericFields()
    {
        yield return (
            ViewerBackdropCacheEntriesInput,
            ViewerBackdropCacheEntries,
            ViewerBackdropCacheEntriesLabel,
            Texts.T("settings.unitCount"),
            Config.ViewerBackdropCacheEntriesMinimum,
            Config.ViewerBackdropCacheEntriesMaximum,
            true);
    }

    private void RaiseViewerBackdropTextsChanged() => Raise(
    [
        nameof(EffectsHeadingLabel),
        nameof(ViewerBackdropModeLabel),
        nameof(ViewerBackdropModeHint),
        nameof(ViewerBackdropIntensityPercentLabel),
        nameof(ViewerBackdropIntensityPercentHint),
        nameof(ViewerBackdropIntensityDisplay),
        nameof(DisableEffectsOnBatteryOrRdpLabel),
        nameof(DisableEffectsOnBatteryOrRdpHint),
        nameof(ViewerBackdropCacheEntriesLabel),
        nameof(ViewerBackdropCacheEntriesHint),
        nameof(ViewerBackdropCacheEntriesHelp),
    ]);

    private void NotifyViewerBackdropHelpChanged() => Raise(new[] { nameof(ViewerBackdropCacheEntriesHelp) });
}
