using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

// Fixed variants use the same seed expansion as the customizable Light and Dark palettes.
internal static class WorkspaceThemePresets
{
    internal static ThemePalette Build(ThemePaletteBase basePalette) =>
        ThemePalette.Build(basePalette, basePalette.Theme == ThemeTokenTheme.Dark ? Oled : Sepia);

    private static readonly IReadOnlyDictionary<string, Color> Oled = Seeds(
        ("Background", "#000000"), ("Panel", "#101014"), ("Raised", "#161619"),
        ("Card", "#101013"), ("Overlay", "#17171B"), ("Border", "#303037"),
        ("CardEdge", "#666676"), ("ControlBorder", "#858596"),
        ("Text", "#F2F1F6"), ("Muted", "#AAA9B7"),
        ("Hover", "#272730"), ("AccentSurface", "#202B41"),
        ("Accent", "#82B3FF"), ("AccentHover", "#A2C7FF"), ("AccentHoverText", "#A2C7FF"),
        ("OnAccent", "#07070A"),
        ("Error", "#F39B90"), ("ErrorSurface", "#32191A"),
        ("Warning", "#F3C77A"), ("WarningSurface", "#2B2112"),
        ("SuccessSurface", "#13291F"),
        ("Progress", "#82B3FF"), ("ProgressTrack", "#474754"),
        ("ChipSurface", "#161619"), ("ChipBorder", "#858596"), ("ChipSourceBorder", "#858596"),
        ("ChipExcludeBorder", "#F39B90"), ("ChipSelectedSurface", "#202B41"), ("ChipSelectedBorder", "#82B3FF"),
        ("ReaderCodeSurface", "#19191F"), ("ReaderSpoiler", "#32323E"));

    private static readonly IReadOnlyDictionary<string, Color> Sepia = Seeds(
        ("Background", "#EBD8AE"), ("Panel", "#F5E5C3"), ("Raised", "#E9D4A9"),
        ("Card", "#FFF1D2"), ("Overlay", "#F9E8C6"), ("Border", "#948268"),
        ("CardEdge", "#746249"), ("ControlBorder", "#69553E"),
        ("Text", "#332313"), ("Muted", "#564331"),
        ("Hover", "#DFC69A"), ("AccentSurface", "#E7CDA0"),
        ("Accent", "#713810"), ("AccentHover", "#824415"), ("AccentHoverText", "#613009"),
        ("OnAccent", "#FFF6E3"),
        ("Error", "#8D2232"), ("ErrorSurface", "#F4D6CF"),
        ("Warning", "#694500"), ("WarningSurface", "#F1DDA3"),
        ("Success", "#235934"), ("SuccessSurface", "#E5E5BE"),
        ("Progress", "#3B210D"), ("ProgressTrack", "#81735D"),
        ("ChipSurface", "#E9D4A9"), ("ChipBorder", "#69553E"), ("ChipSourceBorder", "#69553E"),
        ("ChipExcludeBorder", "#8D2232"), ("ChipSelectedSurface", "#E7CDA0"), ("ChipSelectedBorder", "#713810"),
        ("ReaderGreentext", "#335616"), ("ReaderCodeSurface", "#EDDCB9"),
        ("ReaderSpoiler", "#E3CC9F"));

    private static IReadOnlyDictionary<string, Color> Seeds(params (string Role, string Value)[] seeds)
    {
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (role, value) in seeds) colors.Add("Workspace." + role, Color.Parse(value));
        return colors;
    }
}
