using System.ComponentModel;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class SettingsEditor
{
    private bool _elevationAndFocusGlow;

    public string ElevationAndFocusGlowLabel => Texts.T("settings.elevationFocusGlow");
    public string ElevationAndFocusGlowHint => Texts.T("settings.elevationFocusGlow.hint");

    public bool ElevationAndFocusGlow
    {
        get => _elevationAndFocusGlow;
        set => SetField(ref _elevationAndFocusGlow, value, nameof(ElevationAndFocusGlow));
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
        })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
