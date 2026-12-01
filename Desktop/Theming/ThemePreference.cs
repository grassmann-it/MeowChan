using System;
using Avalonia.Styling;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// The stored theme preference (<c>Config.Theme</c>) and what the header theme button and its context
/// menu make of it. Pure: the window passes the stored preference and whether the effective variant is dark.
/// </summary>
internal static class ThemePreference
{
    internal const string System = "System", Light = "Light", Dark = "Dark", Oled = "Oled", Sepia = "Sepia";

    internal static readonly ThemeVariant OledVariant = new(Oled, ThemeVariant.Dark);
    internal static readonly ThemeVariant SepiaVariant = new(Sepia, ThemeVariant.Light);

    internal static string Normalize(string? preference) => preference?.Trim().ToUpperInvariant() switch
    {
        "LIGHT" => Light,
        "SYSTEM" => System,
        "OLED" => Oled,
        "SEPIA" => Sepia,
        _ => Dark
    };

    internal static ThemeVariant Variant(string? preference) => Normalize(preference) switch
    {
        Light => ThemeVariant.Light,
        System => ThemeVariant.Default,
        Oled => OledVariant,
        Sepia => SepiaVariant,
        _ => ThemeVariant.Dark
    };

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
