using MeowChan.Desktop;

namespace MeowChan;

public partial class Config
{
    private string _windowBorderColor = WindowBorderColorPreference.Standard;

    public string WindowBorderColor
    {
        get => _windowBorderColor;
        set => _windowBorderColor = WindowBorderColorPreference.Normalize(value);
    }

    public bool DisableEffectsOnBatteryOrRemoteDesktop { get; set; } = true;
}
