using System;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// TS-40: everything the theme studio edits besides the colours, as one immutable value: shape, density, text size, depth, motion, the reader
/// colour scheme and the mascot/icon choice. The values are the personal layer of the resolution order (built-in base → theme → personal →
/// system signals): they never change the colour overrides and a theme change never resets them. Every value is normalized into the bounds of
/// <see cref="DesignTokenBounds"/>, so a draft is valid by construction; only the colours can be refused by the contrast gate.
/// </summary>
internal sealed record ThemeStudioDimensions
{
    internal const int ShapeDefault = 100, ShapeMinimum = 0, ShapeMaximum = 150;
    internal const int DensityDefault = 100, DensityMinimum = 80, DensityMaximum = 125;

    /// <summary>Inner corner radius factor in percent (0 = square, 100 = standard, 150 = rounder). Window frames are never affected.</summary>
    internal int ShapePercent { get; init; } = ShapeDefault;
    /// <summary>Density factor in percent (80..125), applied by TS-21; the preset below is what the app persists today.</summary>
    internal int DensityPercent { get; init; } = DensityDefault;
    internal DensityPreset Density { get; init; } = DensityPreset.Normal;
    internal int UiTextPercent { get; init; } = Config.UiTextPercentDefault;
    internal int MotionPercent { get; init; } = Config.MotionDurationPercentDefault;
    internal int OverlayDepth { get; init; } = Config.OverlayDepthDefault;
    internal string ReaderScheme { get; init; } = ReaderPalette.AppTheme;
    /// <summary>The mascot slot id (null = the built-in cats), set by TS-30; kept here so Cancel restores it.</summary>
    internal string? Mascot { get; init; }
    /// <summary>The icon package id (null = the built-in set, which stays the default), set by TS-31.</summary>
    internal string? Icons { get; init; }

    internal static ThemeStudioDimensions Default { get; } = new();

    internal static ThemeStudioDimensions From(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new ThemeStudioDimensions
        {
            Density = config.CompactDensity ? DensityPreset.Compact : DensityPreset.Normal,
            UiTextPercent = config.UiTextPercent,
            MotionPercent = config.MotionDurationPercent,
            OverlayDepth = config.OverlayDepth,
            ReaderScheme = config.ReaderColorScheme
        };
    }

    /// <summary>Writes the values the profile stores today. Shape, density factor, mascot and icons are written by the packages that own them.</summary>
    internal void WriteTo(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.CompactDensity = Density == DensityPreset.Compact;
        config.UiTextPercent = UiTextPercent;
        config.MotionDurationPercent = MotionPercent;
        config.OverlayDepth = OverlayDepth;
        config.ReaderColorScheme = ReaderScheme;
    }

    /// <summary>The same values clamped into their bounds (a hand-edited or imported value never leaves them).</summary>
    internal ThemeStudioDimensions Normalized() => this with
    {
        ShapePercent = Math.Clamp(ShapePercent, ShapeMinimum, ShapeMaximum),
        DensityPercent = Math.Clamp(DensityPercent, DensityMinimum, DensityMaximum),
        UiTextPercent = Math.Clamp(UiTextPercent, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum),
        MotionPercent = Math.Clamp(MotionPercent, Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum),
        OverlayDepth = Math.Clamp(OverlayDepth, Config.OverlayDepthMinimum, Config.OverlayDepthMaximum),
        ReaderScheme = ReaderPalette.Normalize(ReaderScheme)
    };

    /// <summary>The personal layer these values give the token resolver (a value at its default stays unset, so the theme's own value wins).</summary>
    internal PersonalDesignOverrides ToPersonal() => new(
        ElevationProfile: OverlayDepth == Config.OverlayDepthDefault ? null : (ElevationProfile)OverlayDepth,
        TypePersonalScale: UiTextPercent == Config.UiTextPercentDefault ? null : UiTextPercent / 100d,
        MotionScale: MotionPercent == Config.MotionDurationPercentDefault ? null : MotionPercent / 100d,
        ShapeScale: ShapePercent == ShapeDefault ? null : ShapePercent / 100d,
        DensityPreset: Density == DensityPreset.Normal ? null : Density,
        DensityScale: DensityPercent == DensityDefault ? null : DensityPercent / 100d);
}

/// <summary>What the studio can persist today; a tab whose capability is off shows its control disabled with the reason (the owning package switches it on).</summary>
internal sealed record ThemeStudioCapabilities(bool Shape = false, bool DensityFactor = false, bool Mascot = false, bool Icons = false);

/// <summary>
/// TS-40: the live seam of the studio to windows it does not own. The studio publishes the reader colour scheme it shows; the main window
/// applies it to the reader (null = the saved scheme again). One writer (the studio), no polling.
/// </summary>
internal static class ThemeStudioLive
{
    internal static event Action<string?>? ReaderScheme;

    internal static void PublishReaderScheme(string? scheme) => ReaderScheme?.Invoke(scheme);
}
