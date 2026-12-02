using System.Text.Json.Serialization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class Config
{
    private UserThemeLibrary _userThemes = UserThemeLibrary.Empty;

    [JsonConverter(typeof(UserThemeLibrary.Converter))]
    public UserThemeLibrary UserThemes
    {
        get => _userThemes;
        set => _userThemes = value ?? UserThemeLibrary.Empty;
    }

    [JsonIgnore]
    internal UserTheme? ActiveUserTheme => UserThemes.Find(_theme);

    [JsonIgnore]
    internal ThemeColorOverrides EffectiveThemeOverrides => ActiveUserTheme?.Overrides ?? ThemeOverrides;
}
