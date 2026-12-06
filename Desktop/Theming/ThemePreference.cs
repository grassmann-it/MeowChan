using System;
using Avalonia.Styling;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// The stored theme preference (<c>Config.Theme</c>) and what the header theme button and its context
/// menu make of it. Pure: the window passes the stored preference and whether the effective variant is dark.
/// </summary>
internal static class ThemePreference
{
    internal const string System = "System", Light = "Light", Dark = "Dark", Sepia = "Sepia";
    /// <summary>"Klassisch": the look from before the 1.2.0 surface ladder, as one fixed dark and one fixed light theme.</summary>
    internal const string ClassicDark = "ClassicDark", ClassicLight = "ClassicLight";
    private const string UserPrefix = "User:";

    internal static readonly ThemeVariant SepiaVariant = new(Sepia, ThemeVariant.Light);
    internal static readonly ThemeVariant ClassicDarkVariant = new(ClassicDark, ThemeVariant.Dark);
    internal static readonly ThemeVariant ClassicLightVariant = new(ClassicLight, ThemeVariant.Light);

    /// <summary>The themes with a fixed palette of their own (no accent or colour editing): Sepia and both Klassisch themes.</summary>
    internal static bool IsFixedPalette(string? preference) => Normalize(preference) is Sepia or ClassicDark or ClassicLight;

    internal static string Normalize(string? preference)
    {
        string? text = preference?.Trim();
        return TryGetUserId(text, out Guid id) ? ForUser(id) : text?.ToUpperInvariant() switch
        {
            "LIGHT" => Light,
            "SYSTEM" => System,
            "DARK" or "OLED" => Dark,
            "SEPIA" => Sepia,
            "CLASSICDARK" => ClassicDark,
            "CLASSICLIGHT" => ClassicLight,
            _ => Dark
        };
    }

    internal static string ForUser(Guid id) => UserPrefix + id.ToString("N");

    internal static bool TryGetUserId(string? preference, out Guid id)
    {
        id = Guid.Empty;
        return preference?.StartsWith(UserPrefix, StringComparison.OrdinalIgnoreCase) == true &&
            Guid.TryParseExact(preference.AsSpan(UserPrefix.Length), "N", out id) && id != Guid.Empty;
    }

    internal static ThemeVariant Variant(string? preference) => Normalize(preference) switch
    {
        Light => ThemeVariant.Light,
        System => ThemeVariant.Default,
        Sepia => SepiaVariant,
        ClassicDark => ClassicDarkVariant,
        ClassicLight => ClassicLightVariant,
        _ => ThemeVariant.Dark
    };

    internal static ThemeVariant Variant(Config config) => config.ActiveUserTheme is { } theme
        ? theme.FollowsSystem ? ThemeVariant.Default : ThemeRuntime.Variant(theme.BaseTheme)
        : Variant(config.Theme);

    internal static bool IsDark(ThemeVariant? variant)
    {
        for (ThemeVariant? current = variant; current != null; current = current.InheritVariant)
            if (current == ThemeVariant.Dark) return true;
        return false;
    }

    internal static bool FollowsSystem(string? preference) => Normalize(preference) == System;

    /// <summary>
    /// A click on the theme button: the opposite of what is shown now, stored explicitly. From System this is the opposite
    /// of the system's current variant; "Follow system" in the context menu restores System.
    /// </summary>
    internal static string Toggled(string? preference, bool effectiveDark) => effectiveDark ? Light : Dark;

    /// <summary>
    /// The "Follow system" switch: from Light or Dark it restores System; from System it keeps the variant shown now as an
    /// explicit choice, so switching it off never changes the colours.
    /// </summary>
    internal static string FollowSystemToggled(string? preference, bool effectiveDark) =>
        FollowsSystem(preference) ? (effectiveDark ? Dark : Light) : System;
}
