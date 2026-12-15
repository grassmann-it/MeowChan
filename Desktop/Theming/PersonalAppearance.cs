using System;
using System.Text.Json.Serialization;

namespace MeowChan.Desktop.Theming;

/// <summary>The four areas of <see cref="PersonalAppearance"/> that can be reset independently of each other and of the theme.</summary>
public enum PersonalAppearanceArea { Shape, Density, Font, Reader }

/// <summary>
/// TS-11: the user's own choices for shape, density, font and reader, stored in the profile and never inside a theme. A theme switch
/// does not read or write them; they sit above the selected theme variant in the resolution order. <c>null</c> means "no personal
/// choice, the theme (or the built-in default) decides", so an explicit 100 % still wins over a theme that asks for something else.
/// Values are whole percents (shape 0-150, density 80-125, reader line height 115-185) or DIP (reader size 11-24); out-of-range numbers
/// are clamped and unusable font names dropped by <see cref="Normalize"/>, which <c>Config</c> applies on every assignment.
/// </summary>
public sealed record PersonalAppearance
{
    public const int ShapePercentDefault = 100, ShapePercentMinimum = 0, ShapePercentMaximum = 150;
    public const int DensityPercentDefault = 100, DensityPercentMinimum = 80, DensityPercentMaximum = 125;
    public const int ReaderFontDipDefault = 15, ReaderFontDipMinimum = 11, ReaderFontDipMaximum = 24;
    public const int ReaderLineHeightPercentDefault = 145, ReaderLineHeightPercentMinimum = 115, ReaderLineHeightPercentMaximum = 185;
    public const double DefaultReaderLineHeightFactor = 1.45;
    public const int FontFamilyMaxLength = 128;

    public static PersonalAppearance Default { get; } = new();

    /// <summary>Inner corner radius scale in percent (<c>shape.scale</c> x 100); 0 gives square controls. The outer window is never affected.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ShapePercent { get; init; }

    /// <summary>Spacing and row-height scale in percent (<c>density.scale</c> x 100); wins over the legacy compact flag and a theme's preset.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DensityPercent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UiFontFamily { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReadingFontFamily { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MonoFontFamily { get; init; }

    /// <summary>Reader text size in DIP. When null the legacy <c>ReadingFontSize</c> (Small/Normal/Large) decides.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReaderFontDip { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReaderLineHeightPercent { get; init; }

    [JsonIgnore]
    public bool IsDefault => this == Default;

    /// <summary>The same values inside their bounds; font names that are empty, too long or not printable become null.</summary>
    public PersonalAppearance Normalize() => this with
    {
        ShapePercent = Clamp(ShapePercent, ShapePercentMinimum, ShapePercentMaximum),
        DensityPercent = Clamp(DensityPercent, DensityPercentMinimum, DensityPercentMaximum),
        ReaderFontDip = Clamp(ReaderFontDip, ReaderFontDipMinimum, ReaderFontDipMaximum),
        ReaderLineHeightPercent = Clamp(ReaderLineHeightPercent, ReaderLineHeightPercentMinimum, ReaderLineHeightPercentMaximum),
        UiFontFamily = NormalizeFontChoice(UiFontFamily),
        ReadingFontFamily = NormalizeFontChoice(ReadingFontFamily),
        MonoFontFamily = NormalizeFontChoice(MonoFontFamily),
    };

    /// <summary>Whether an area holds any personal choice.</summary>
    public bool Has(PersonalAppearanceArea area) => area switch
    {
        PersonalAppearanceArea.Shape => ShapePercent != null,
        PersonalAppearanceArea.Density => DensityPercent != null,
        PersonalAppearanceArea.Font => UiFontFamily != null || ReadingFontFamily != null || MonoFontFamily != null,
        PersonalAppearanceArea.Reader => ReaderFontDip != null || ReaderLineHeightPercent != null,
        _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown area."),
    };

    /// <summary>One area back to "no personal choice"; the other areas stay as they are.</summary>
    public PersonalAppearance Reset(PersonalAppearanceArea area) => area switch
    {
        PersonalAppearanceArea.Shape => this with { ShapePercent = null },
        PersonalAppearanceArea.Density => this with { DensityPercent = null },
        PersonalAppearanceArea.Font => this with { UiFontFamily = null, ReadingFontFamily = null, MonoFontFamily = null },
        PersonalAppearanceArea.Reader => this with { ReaderFontDip = null, ReaderLineHeightPercent = null },
        _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown area."),
    };

    private static int? Clamp(int? value, int minimum, int maximum) => value is { } number ? Math.Clamp(number, minimum, maximum) : null;

    private static string? NormalizeFontChoice(string? name) =>
        SystemFontCatalog.IsSystemChoice(name) ? SystemFontCatalog.SystemChoice : NormalizeFontFamily(name);

    internal static string? NormalizeFontFamily(string? name)
    {
        string? trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > FontFamilyMaxLength) return null;
        foreach (char c in trimmed)
            if (char.IsControl(c)) return null;
        if (trimmed.IndexOfAny(['/', '\\', ':', '#', ',', '\u2028', '\u2029']) >= 0) return null;
        return trimmed;
    }
}
