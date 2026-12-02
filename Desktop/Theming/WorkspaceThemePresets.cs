using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

// Sepia uses the same seed expansion as the customizable Light and Dark palettes.
internal static class WorkspaceThemePresets
{
    internal static ThemePalette BuildSepia(ThemePaletteBase light) => ThemePalette.Build(light, Sepia);

    private static readonly IReadOnlyDictionary<string, Color> Sepia = ReadSepiaSeeds();

    private static IReadOnlyDictionary<string, Color> ReadSepiaSeeds()
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (role, hex) in ThemePresetColors.For(ThemePreference.Sepia))
            colors.Add("Workspace." + role, ThemeCustomization.ParseHex(hex));
        return colors;
    }
}
