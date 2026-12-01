using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

// Fixed variants use the same seed expansion as the customizable Light and Dark palettes.
internal static class WorkspaceThemePresets
{
    internal static ThemePalette Build(ThemePaletteBase basePalette) =>
        ThemePalette.Build(basePalette, basePalette.Theme == ThemeTokenTheme.Dark ? Oled : Sepia);

    private static readonly IReadOnlyDictionary<string, Color> Oled = Seeds(ThemePreference.Oled);
    private static readonly IReadOnlyDictionary<string, Color> Sepia = Seeds(ThemePreference.Sepia);

    private static IReadOnlyDictionary<string, Color> Seeds(string preset)
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (role, hex) in ThemePresetColors.For(preset))
            colors.Add("Workspace." + role, ThemeCustomization.ParseHex(hex));
        return colors;
    }
}
