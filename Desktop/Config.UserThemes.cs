using System;
using System.Linq;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

internal sealed record SettingsThemeBaseline(string Preference, UserThemeLibrary Library, ThemeColorOverrides Overrides, bool FollowSystemAccent)
{
    internal string IconPreference { get; init; } = IconRuntime.UseTheme;
}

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

    [JsonIgnore]
    internal SettingsThemeBaseline? SettingsBaselineTheme { get; set; }

    [JsonIgnore]
    internal PendingThemePack? PendingThemePack { get; set; }

    /// <summary>Reconciles edited theme fields with settings saved since the draft was made.</summary>
    internal void MergeThemeSettings(Config live, SettingsThemeBaseline? baseline)
    {
        if (baseline == null) return;
        UserThemeLibrary merged = live.UserThemes.MergeDraft(baseline.Library, UserThemes);
        string requested = Theme;
        bool selectionChanged = requested != baseline.Preference;
        string selection = selectionChanged ? requested : live.Theme;
        if (ThemePreference.TryGetUserId(selection, out _) && merged.Find(selection) == null)
        {
            if (selectionChanged) throw new InvalidOperationException("The selected theme was removed since the settings were opened.");
            selection = live.ActiveUserTheme?.BaseTheme == ThemeTokenTheme.Light ? ThemePreference.Light : ThemePreference.Dark;
        }
        if (ThemeOverrides.Equals(baseline.Overrides)) ThemeOverrides = live.ThemeOverrides;
        else if (!live.ThemeOverrides.Equals(baseline.Overrides) && !live.ThemeOverrides.Equals(ThemeOverrides))
            throw new InvalidOperationException("The built-in theme colors have changed since the settings were opened.");
        if (FollowSystemAccent == baseline.FollowSystemAccent) FollowSystemAccent = live.FollowSystemAccent;
        if (IconPreference == baseline.IconPreference) IconPreference = live.IconPreference;
        if (Guid.TryParseExact(IconPreference, "N", out Guid packId)
            && !merged.Themes.Any(theme => theme.PackageId == packId))
            IconPreference = IconRuntime.UseTheme;
        UserThemes = merged;
        Theme = selection;
    }
}
