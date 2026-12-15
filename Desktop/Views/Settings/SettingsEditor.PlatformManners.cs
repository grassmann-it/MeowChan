using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>UIX-16 platform manners in the settings editor: the opt-in system accent and system font switches (both off by default).</summary>
public partial class SettingsEditor
{
    private bool _useSystemAccent = Config.UseSystemAccentDefault;
    private bool _useSystemFont = Config.UseSystemFontDefault;

    public bool UseSystemAccent { get => _useSystemAccent; set => SetField(ref _useSystemAccent, value, nameof(UseSystemAccent)); }
    public bool UseSystemFont { get => _useSystemFont; set => SetField(ref _useSystemFont, value, nameof(UseSystemFont)); }

    public string UseSystemAccentLabel => Texts.T("settings.platform.systemAccent");
    public string UseSystemAccentHint => Texts.T("settings.platform.systemAccent.hint", SystemAccentSourceName(PlatformManners.Current.SystemAccent));
    public string UseSystemFontLabel => Texts.T("settings.platform.systemFont");
    public string UseSystemFontHint => Texts.T("settings.platform.systemFont.hint");

    internal static string SystemAccentSourceName(SystemAccentSource source) => Texts.T(source switch
    {
        SystemAccentSource.WindowsSystemAccent => "settings.platform.systemAccent.source.windows",
        SystemAccentSource.MacControlAccentColor => "settings.platform.systemAccent.source.macos",
        _ => "settings.platform.systemAccent.source.portal",
    });

    private void LoadPlatformMannersDraft(Config config)
    {
        UseSystemAccent = config.UseSystemAccent;
        UseSystemFont = config.UseSystemFont;
    }

    private void ApplyPlatformMannersDraft(Config candidate)
    {
        candidate.UseSystemAccent = UseSystemAccent;
        candidate.UseSystemFont = UseSystemFont;
    }

    private void RefreshPlatformMannersLabels() => Raise([nameof(UseSystemAccentLabel), nameof(UseSystemAccentHint), nameof(UseSystemFontLabel), nameof(UseSystemFontHint)]);
}
