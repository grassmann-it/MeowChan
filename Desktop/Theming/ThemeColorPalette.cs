using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Curated opaque color palettes for the Avalonia <see cref="ColorView"/> palette tab, tuned separately for Light and Dark.
/// Each palette includes every built-in accent preset of its variant alongside lighter and darker shades plus core role tones.
/// </summary>
internal sealed class ThemeColorPalette : IColorPalette
{
    private readonly Color[][] _columns;
    private readonly int _shadeCount;
    private readonly IReadOnlyList<Color> _allColors;

    internal static ThemeColorPalette Light { get; } = Create(
        // Simba orange (built-in Light accent: #803B06)
        ["#FDE6D2", "#E59A54", "#B85D0E", "#803B06", "#592804"],
        // Mila slate (#344257)
        ["#DCE3EC", "#8FA0B5", "#516278", "#344257", "#1F2938"],
        // Blue (#074E85)
        ["#D4E8FA", "#5B9BD5", "#1A6FB3", "#074E85", "#043359"],
        // Green (#1C5C36)
        ["#D3EDE0", "#63B389", "#2C7D50", "#1C5C36", "#113B22"],
        // Violet (#56317A)
        ["#E8DCF7", "#A580D1", "#744BA3", "#56317A", "#381E52"],
        // Pink (#752948)
        ["#F7DAE6", "#D4749C", "#A1426B", "#752948", "#4F1930"],
        // Red / Favorite / Error (#C62838, #A52736)
        ["#FADCD9", "#E06B66", "#C62838", "#A52736", "#6E1621"],
        // Gold / Light surfaces & text (#EFECE6, #E3DFD8, #8A5F00, #575148, #1A1A1A)
        ["#EFECE6", "#E3DFD8", "#8A5F00", "#575148", "#1A1A1A"]);

    internal static ThemeColorPalette Dark { get; } = Create(
        // Simba orange (#FA963E)
        ["#FFE0C2", "#FFB673", "#FA963E", "#C96F20", "#7A3E0A"],
        // Mila slate (#8FA8CC)
        ["#DCE6F5", "#B3C6E0", "#8FA8CC", "#5E7599", "#33435C"],
        // Blue (built-in Dark accent: #82B3FF)
        ["#D1E5FF", "#A3C9FF", "#82B3FF", "#4C82D6", "#244B8A"],
        // Green (#6DC793)
        ["#CCF2DD", "#9AE0B8", "#6DC793", "#3D9462", "#1E5736"],
        // Violet (#BB96FA)
        ["#EAE0FF", "#D3BCFC", "#BB96FA", "#8962CC", "#4F3385"],
        // Pink (#FA89B6)
        ["#FFE0EC", "#FCB6D2", "#FA89B6", "#CC5685", "#7D2B4C"],
        // Red / Coral / Favorite / Error (#F39B90, #FF5C6C)
        ["#FFD6D2", "#F39B90", "#FF5C6C", "#C93646", "#7A1C27"],
        // Gold / Dark surfaces & text (#F2F1F6, #FFD700, #AAA9B7, #303037, #101014)
        ["#F2F1F6", "#FFD700", "#AAA9B7", "#303037", "#101014"]);

    private ThemeColorPalette(Color[][] columns, int shadeCount)
    {
        _columns = columns;
        _shadeCount = shadeCount;
        List<Color> flat = new(columns.Length * shadeCount);
        for (int shade = 0; shade < shadeCount; shade++)
            for (int color = 0; color < columns.Length; color++)
                flat.Add(columns[color][shade]);
        _allColors = flat.AsReadOnly();
    }

    internal static ThemeColorPalette For(ThemeTokenTheme theme) => theme == ThemeTokenTheme.Dark ? Dark : Light;

    public int ColorCount => _columns.Length;

    public int ShadeCount => _shadeCount;

    internal IReadOnlyList<Color> AllColors => _allColors;

    public Color GetColor(int colorIndex, int shadeIndex)
    {
        if ((uint)colorIndex >= (uint)_columns.Length)
            throw new ArgumentOutOfRangeException(nameof(colorIndex));
        if ((uint)shadeIndex >= (uint)_shadeCount)
            throw new ArgumentOutOfRangeException(nameof(shadeIndex));
        return _columns[colorIndex][shadeIndex];
    }

    private static ThemeColorPalette Create(params string[][] hexColumns)
    {
        int shadeCount = hexColumns[0].Length;
        Color[][] columns = new Color[hexColumns.Length][];
        for (int col = 0; col < hexColumns.Length; col++)
        {
            if (hexColumns[col].Length != shadeCount)
                throw new ArgumentException("Every palette column must have the same shade count.", nameof(hexColumns));
            columns[col] = new Color[shadeCount];
            for (int shade = 0; shade < shadeCount; shade++)
                columns[col][shade] = ThemeCustomization.ParseHex(hexColumns[col][shade]);
        }
        return new ThemeColorPalette(columns, shadeCount);
    }
}
