using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

// Sepia and the two Klassisch themes use the same seed expansion as the customizable Light and Dark palettes: a preset is a set of
// seeds laid over the built-in base of its theme (Sepia and ClassicLight over Light, ClassicDark over Dark). Klassisch lists every
// seed of the former Dark and Light dictionaries, so nothing of the new surface ladder shows through.
internal static class WorkspaceThemePresets
{
    internal const string HighContrastDark = "HighContrastDark";
    internal const string HighContrastLight = "HighContrastLight";

    internal static ThemePalette BuildSepia(ThemePaletteBase light) => ThemePalette.Build(light, Seeds(ThemePreference.Sepia));

    /// <summary>WCAG-AAA high-contrast palette laid over the Dark or Light base when the OS high-contrast signal is active.</summary>
    internal static ThemePalette BuildHighContrast(ThemePaletteBase basis)
    {
        ArgumentNullException.ThrowIfNull(basis);
        string preset = basis.Theme == ThemeTokenTheme.Dark ? HighContrastDark : HighContrastLight;
        return ThemePalette.Build(basis, Seeds(preset));
    }

    /// <summary>The Klassisch palette of <paramref name="preference"/> (<see cref="ThemePreference.ClassicDark"/> or <see cref="ThemePreference.ClassicLight"/>) over its base.</summary>
    internal static ThemePalette BuildClassic(ThemePaletteBase basis, string preference)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ThemeTokenTheme theme = ClassicBase(preference);
        if (basis.Theme != theme) throw new ArgumentException($"{preference} is built on the {theme} base, not {basis.Theme}.", nameof(basis));
        return ThemePalette.Build(basis, Seeds(preference));
    }

    /// <summary>The built-in base a Klassisch preference is laid over.</summary>
    internal static ThemeTokenTheme ClassicBase(string preference) => preference switch
    {
        ThemePreference.ClassicDark => ThemeTokenTheme.Dark,
        ThemePreference.ClassicLight => ThemeTokenTheme.Light,
        _ => throw new ArgumentOutOfRangeException(nameof(preference), preference, "Not a Klassisch theme.")
    };

    /// <summary>The fixed palette of a Sepia or Klassisch preference over the built-in base of its theme.</summary>
    internal static ThemePalette BuildFixed(ThemePaletteBase basis, string preference) =>
        preference == ThemePreference.Sepia ? BuildSepia(basis) : BuildClassic(basis, preference);

    internal static ThemePalette WithAccent(ThemePalette palette, ThemeColorOverrides overrides, Color? systemAccent)
    {
        bool custom = overrides.ColorsFor(palette.Theme).TryGetValue("Workspace.Accent", out Color ownAccent);
        if (!custom && systemAccent == null) return palette;
        ThemePaletteBase basis = new(palette.Theme, palette.Colors, palette.Shadows);
        ThemePreview saved = ThemeCustomization.Preview(basis, null);
        if (custom)
            saved = SystemAccentPolicy.FitSavedAccent(basis, saved, ownAccent, out _) ?? saved;
        if (systemAccent is { } system)
            saved = SystemAccentPolicy.FitSavedAccent(basis, saved, system, out _) ?? saved;
        return saved.Palette;
    }

    private static readonly FrozenDictionary<string, IReadOnlyDictionary<string, Color>> Presets = new Dictionary<string, IReadOnlyDictionary<string, Color>>(StringComparer.Ordinal)
    {
        [ThemePreference.Sepia] = ReadSeeds(ThemePreference.Sepia),
        [ThemePreference.ClassicDark] = ReadSeeds(ThemePreference.ClassicDark),
        [ThemePreference.ClassicLight] = ReadSeeds(ThemePreference.ClassicLight),
        [HighContrastDark] = ReadSeeds(HighContrastDark),
        [HighContrastLight] = ReadSeeds(HighContrastLight),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, Color> Seeds(string preference) => Presets[preference];

    private static IReadOnlyDictionary<string, Color> ReadSeeds(string preference)
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (role, hex) in ThemePresetColors.For(preference))
            colors.Add("Workspace." + role, ThemeCustomization.ParseHex(hex));
        return colors;
    }
}
