using System;
using System.Collections.Generic;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private SettingsChoice? _selectedWindowBorderColor;
    private bool _disableEffectsOnBatteryOrRemoteDesktop = true;

    public string AppearanceLabel => Texts.T("settings.appearance");
    public string EffectsLabel => Texts.T("settings.effects.title");
    public string WindowBorderColorLabel => Texts.T("settings.effects.borderColor");
    public string WindowBorderColorHint => Texts.T(WindowBorderColorAvailable
        ? "settings.effects.borderHint" : "settings.effects.borderUnavailable");
    public bool WindowBorderColorAvailable => WindowsShellBorderColor.IsSupported;
    public string DisableEffectsOnBatteryOrRemoteDesktopLabel => Texts.T("settings.effects.suppress");
    public string DisableEffectsOnBatteryOrRemoteDesktopHint => Texts.T("settings.effects.suppressHint");

    public IReadOnlyList<SettingsChoice> WindowBorderColorChoices { get; private set; } = Array.Empty<SettingsChoice>();

    public SettingsChoice? SelectedWindowBorderColor
    {
        get => _selectedWindowBorderColor;
        set => SetField(ref _selectedWindowBorderColor, value, nameof(SelectedWindowBorderColor));
    }

    public bool DisableEffectsOnBatteryOrRemoteDesktop
    {
        get => _disableEffectsOnBatteryOrRemoteDesktop;
        set => SetField(ref _disableEffectsOnBatteryOrRemoteDesktop, value, nameof(DisableEffectsOnBatteryOrRemoteDesktop));
    }

    private void LoadEffectsDraft(Config config, bool captureBaseline = true)
    {
        LoadDesignTokenDraft(config, captureBaseline);
        LoadFontPickerDraft(config);
        if (WindowBorderColorChoices.Count == 0) RefreshWindowBorderColorChoices(config.WindowBorderColor);
        else SelectedWindowBorderColor = Choice(WindowBorderColorChoices, config.WindowBorderColor);
        DisableEffectsOnBatteryOrRemoteDesktop = config.DisableEffectsOnBatteryOrRemoteDesktop;
    }

    private void RefreshEffectsTexts()
    {
        RefreshDesignTokenLabels();
        RefreshFontPickerTexts();
        RefreshWindowBorderColorChoices(SelectedWindowBorderColor?.Value ?? _config.WindowBorderColor);
        Raise([nameof(AppearanceLabel), nameof(EffectsLabel), nameof(WindowBorderColorLabel), nameof(WindowBorderColorHint),
            nameof(DisableEffectsOnBatteryOrRemoteDesktopLabel), nameof(DisableEffectsOnBatteryOrRemoteDesktopHint)]);
    }

    private void RefreshWindowBorderColorChoices(string selected)
    {
        WindowBorderColorChoices =
        [
            new(WindowBorderColorPreference.Standard, Texts.T("settings.effects.borderStandard")),
            new(WindowBorderColorPreference.Accent, Texts.T("settings.effects.borderAccent")),
            new(WindowBorderColorPreference.None, Texts.T("settings.effects.borderNone")),
        ];
        Raise([nameof(WindowBorderColorChoices)]);
        SelectedWindowBorderColor = Choice(WindowBorderColorChoices, selected);
    }
}
