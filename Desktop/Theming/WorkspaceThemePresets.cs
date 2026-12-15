using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

// The workspace presets use the same seed expansion as the customizable Light and Dark palettes.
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

    internal static Color DarkSoftCanvas { get; } =
        ThemeCustomization.ParseHex(ThemePresetColors.For(ThemePreference.DarkSoft)["Canvas"]);

    internal static ThemePalette BuildDarkSoft(ThemePaletteBase dark)
    {
        ThemePalette palette = ThemePalette.Build(dark, Seeds(ThemePreference.DarkSoft));
        // This r225 brush is pinned on the default accent and derived when its accent seeds change.
        var colors = new Dictionary<string, Color>(palette.Colors, StringComparer.Ordinal)
        {
            ["Workspace.ToolbarToggleSurface"] = ThemeCustomization.ParseHex(
                ThemePresetColors.For(ThemePreference.DarkSoft)["ToolbarToggleSurface"])
        };
        return ThemePalette.Build(new ThemePaletteBase(dark.Theme, colors, palette.Shadows));
    }

    internal static ThemePalette BuildFixed(ThemePaletteBase basis, string preference) => preference switch
    {
        ThemePreference.Sepia => BuildSepia(basis),
        ThemePreference.DarkSoft => BuildDarkSoft(basis),
        _ => throw new ArgumentOutOfRangeException(nameof(preference), preference, "Expected a fixed workspace palette.")
    };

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
        [ThemePreference.DarkSoft] = ReadSeeds(ThemePreference.DarkSoft),
        [HighContrastDark] = ReadSeeds(HighContrastDark),
        [HighContrastLight] = ReadSeeds(HighContrastLight),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, Color> Seeds(string preference) => Presets[preference];

    private static IReadOnlyDictionary<string, Color> ReadSeeds(string preference)
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (role, hex) in ThemePresetColors.For(preference))
            if (preference != ThemePreference.DarkSoft || role is not ("ToolbarToggleSurface" or "Canvas"))
                colors.Add("Workspace." + role, ThemeCustomization.ParseHex(hex));
        return colors;
    }
}
