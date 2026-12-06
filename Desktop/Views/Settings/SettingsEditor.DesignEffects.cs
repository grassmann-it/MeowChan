using System.ComponentModel;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _elevationAndFocusGlow;
    private bool _disableEffectsOnBatteryOrRdp = true;

    public string ElevationAndFocusGlowLabel => Texts.T("settings.elevationFocusGlow");
    public string ElevationAndFocusGlowHint => Texts.T("settings.elevationFocusGlow.hint");
    public string DisableEffectsOnBatteryOrRdpLabel => Texts.T("settings.effectsBatteryRdp");
    public string DisableEffectsOnBatteryOrRdpHint => Texts.T("settings.effectsBatteryRdp.hint");

    public bool ElevationAndFocusGlow
    {
        get => _elevationAndFocusGlow;
        set => SetField(ref _elevationAndFocusGlow, value, nameof(ElevationAndFocusGlow));
    }

    public bool DisableEffectsOnBatteryOrRdp
    {
        get => _disableEffectsOnBatteryOrRdp;
        set => SetField(ref _disableEffectsOnBatteryOrRdp, value, nameof(DisableEffectsOnBatteryOrRdp));
    }

    private void LoadDesignEffectsDraft(Config config)
    {
        ElevationAndFocusGlow = config.ElevationAndFocusGlow;
        DisableEffectsOnBatteryOrRdp = config.DisableEffectsOnBatteryOrRdp;
    }

    private void ApplyDesignEffectsDraft(Config candidate)
    {
        candidate.ElevationAndFocusGlow = ElevationAndFocusGlow;
        candidate.DisableEffectsOnBatteryOrRdp = DisableEffectsOnBatteryOrRdp;
    }

    private void RaiseDesignEffectsTextsChanged()
    {
        if (_isClosed) return;
        foreach (string property in new[]
        {
            nameof(ElevationAndFocusGlowLabel),
            nameof(ElevationAndFocusGlowHint),
            nameof(DisableEffectsOnBatteryOrRdpLabel),
            nameof(DisableEffectsOnBatteryOrRdpHint),
        })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
