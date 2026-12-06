using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

/// <summary>
/// FX-06 accent &amp; design-effects settings on the Interface settings page: accent color source
/// (System / From medium / Custom), battery &amp; remote-desktop safeguard, transition duration, and cache size.
/// </summary>
public partial class SettingsEditor
{
    private SettingsChoice? _selectedAccentColorMode;
    private bool _disableEffectsOnBatteryOrRdp = true;
    private decimal? _mediaAccentTransitionMs = Config.MediaAccentTransitionMsDefault;
    private decimal? _mediaAccentCacheEntries = Config.MediaAccentCacheEntriesDefault;

    public string EffectsHeadingLabel => Texts.T("settings.effects.heading");
    public IReadOnlyList<SettingsChoice> AccentColorModeChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public SettingsChoice? SelectedAccentColorMode
    {
        get => _selectedAccentColorMode;
        set
        {
            if (_refreshingLanguageLabels && value is null) return;
            SetField(ref _selectedAccentColorMode, value, nameof(SelectedAccentColorMode));
        }
    }

    public string AccentColorModeLabel => Texts.T("settings.effects.accentMode.label");
    public string AccentColorModeHint => Texts.T("settings.effects.accentMode.hint");

    public bool DisableEffectsOnBatteryOrRdp
    {
        get => _disableEffectsOnBatteryOrRdp;
        set => SetField(ref _disableEffectsOnBatteryOrRdp, value, nameof(DisableEffectsOnBatteryOrRdp));
    }

    public string DisableEffectsOnBatteryOrRdpLabel => Texts.T("settings.effects.disableBatteryRdp.label");
    public string DisableEffectsOnBatteryOrRdpHint => Texts.T("settings.effects.disableBatteryRdp.hint");

    public decimal? MediaAccentTransitionMs
    {
        get => _mediaAccentTransitionMs;
        set => SetField(ref _mediaAccentTransitionMs, value, nameof(MediaAccentTransitionMs));
    }

    public decimal MediaAccentTransitionMsMinimum => Config.MediaAccentTransitionMsMinimum;
    public decimal MediaAccentTransitionMsMaximum => Config.MediaAccentTransitionMsMaximum;
    public string MediaAccentTransitionMsLabel => Texts.T("settings.effects.accentTransitionMs.label");
    public string MediaAccentTransitionMsHint => Texts.T("settings.effects.accentTransitionMs.hint",
        Config.MediaAccentTransitionMsDefault, Config.MediaAccentTransitionMsMinimum, Config.MediaAccentTransitionMsMaximum);
    public string MediaAccentTransitionMsHelp => FieldHelp(nameof(MediaAccentTransitionMsInput),
        Texts.T("settings.unitMilliseconds") + ". " + MediaAccentTransitionMsHint);

    public decimal? MediaAccentCacheEntries
    {
        get => _mediaAccentCacheEntries;
        set => SetField(ref _mediaAccentCacheEntries, value, nameof(MediaAccentCacheEntries));
    }

    public decimal MediaAccentCacheEntriesMinimum => Config.MediaAccentCacheEntriesMinimum;
    public decimal MediaAccentCacheEntriesMaximum => Config.MediaAccentCacheEntriesMaximum;
    public string MediaAccentCacheEntriesLabel => Texts.T("settings.effects.accentCacheEntries.label");
    public string MediaAccentCacheEntriesHint => Texts.T("settings.effects.accentCacheEntries.hint",
        Config.MediaAccentCacheEntriesDefault, Config.MediaAccentCacheEntriesMinimum, Config.MediaAccentCacheEntriesMaximum);
    public string MediaAccentCacheEntriesHelp => FieldHelp(nameof(MediaAccentCacheEntriesInput),
        Texts.T("settings.unitCount") + ". " + MediaAccentCacheEntriesHint);

    private void LoadAccentEffectsDraft(Config config)
    {
        if (AccentColorModeChoices.Count > 0)
            SelectedAccentColorMode = Choice(AccentColorModeChoices, config.AccentColorMode) ?? AccentColorModeChoices[0];
        DisableEffectsOnBatteryOrRdp = config.DisableEffectsOnBatteryOrRdp;
        MediaAccentTransitionMs = config.MediaAccentTransitionMs;
        ResetNumber(MediaAccentTransitionMsInput, config.MediaAccentTransitionMs);
        MediaAccentCacheEntries = config.MediaAccentCacheEntries;
        ResetNumber(MediaAccentCacheEntriesInput, config.MediaAccentCacheEntries);
    }

    private void RefreshAccentEffectsChoices(string mode)
    {
        AccentColorModeChoices =
        [
            new SettingsChoice(AccentColorMode.System, Texts.T("settings.effects.accentMode.system")),
            new SettingsChoice(AccentColorMode.Media, Texts.T("settings.effects.accentMode.media")),
            new SettingsChoice(AccentColorMode.Custom, Texts.T("settings.effects.accentMode.custom")),
        ];
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccentColorModeChoices)));
        string normalized = AccentColorMode.Normalize(mode);
        SelectedAccentColorMode = AccentColorModeChoices.First(item => item.Value == normalized);
    }

    private void ApplyAccentEffectsDraft(Config candidate)
    {
        candidate.AccentColorMode = SelectedAccentColorMode?.Value ?? _config.AccentColorMode;
        candidate.DisableEffectsOnBatteryOrRdp = DisableEffectsOnBatteryOrRdp;
        candidate.MediaAccentTransitionMs = GetInteger(MediaAccentTransitionMs, MediaAccentTransitionMsLabel,
            Config.MediaAccentTransitionMsMinimum, Config.MediaAccentTransitionMsMaximum);
        candidate.MediaAccentCacheEntries = GetInteger(MediaAccentCacheEntries, MediaAccentCacheEntriesLabel,
            Config.MediaAccentCacheEntriesMinimum, Config.MediaAccentCacheEntriesMaximum);
    }

    private IEnumerable<(NumericUpDown Input, decimal? Value, string Label, string Unit, decimal Min, decimal Max, bool Integer)> AccentEffectsNumericFields()
    {
        yield return (MediaAccentTransitionMsInput, MediaAccentTransitionMs, MediaAccentTransitionMsLabel,
            Texts.T("settings.unitMilliseconds"), Config.MediaAccentTransitionMsMinimum, Config.MediaAccentTransitionMsMaximum, true);
        yield return (MediaAccentCacheEntriesInput, MediaAccentCacheEntries, MediaAccentCacheEntriesLabel,
            Texts.T("settings.unitCount"), Config.MediaAccentCacheEntriesMinimum, Config.MediaAccentCacheEntriesMaximum, true);
    }

    private void RaiseAccentEffectsTextsChanged()
    {
        Raise([
            nameof(EffectsHeadingLabel),
            nameof(AccentColorModeLabel), nameof(AccentColorModeHint),
            nameof(DisableEffectsOnBatteryOrRdpLabel), nameof(DisableEffectsOnBatteryOrRdpHint),
            nameof(MediaAccentTransitionMsLabel), nameof(MediaAccentTransitionMsHint),
            nameof(MediaAccentCacheEntriesLabel), nameof(MediaAccentCacheEntriesHint),
        ]);
        NotifyAccentEffectsHelpChanged();
    }

    private void NotifyAccentEffectsHelpChanged() => Raise([
        nameof(MediaAccentTransitionMsHelp),
        nameof(MediaAccentCacheEntriesHelp),
    ]);
}
