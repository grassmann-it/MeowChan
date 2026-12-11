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
    internal const int ShapeDefault = PersonalAppearance.ShapePercentDefault, ShapeMinimum = PersonalAppearance.ShapePercentMinimum,
        ShapeMaximum = PersonalAppearance.ShapePercentMaximum;
    internal const int DensityDefault = PersonalAppearance.DensityPercentDefault, DensityMinimum = PersonalAppearance.DensityPercentMinimum,
        DensityMaximum = PersonalAppearance.DensityPercentMaximum;

    /// <summary>Inner corner radius factor in percent. Null inherits the theme. Window frames are never affected.</summary>
    internal int? ShapePercent { get; init; }
    /// <summary>Explicit density factor in percent. It takes precedence over preset spacing and scales the preset row height.</summary>
    internal int? DensityPercent { get; init; }
    // The profile stores a compact flag. Normal represents the inherited preset when that flag is off.
    internal DensityPreset Density { get; init; } = DensityPreset.Normal;
    internal int UiTextPercent { get; init; } = Config.UiTextPercentDefault;
    internal int MotionPercent { get; init; } = Config.MotionDurationPercentDefault;
    internal int OverlayDepth { get; init; } = Config.OverlayDepthDefault;
    internal string ReaderScheme { get; init; } = ReaderPalette.AppTheme;
    /// <summary>The mascot mode (null = the built-in cats).</summary>
    internal string? Mascot { get; init; }
    /// <summary>The icon preference (null follows the selected theme).</summary>
    internal string? Icons { get; init; }

    internal static ThemeStudioDimensions Default { get; } = new();

    internal static ThemeStudioDimensions From(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new ThemeStudioDimensions
        {
            ShapePercent = config.PersonalAppearance.ShapePercent,
            DensityPercent = config.PersonalAppearance.DensityPercent,
            Density = config.CompactDensity ? DensityPreset.Compact : DensityPreset.Normal,
            UiTextPercent = config.UiTextPercent,
            MotionPercent = config.MotionDurationPercent,
            OverlayDepth = config.OverlayDepth,
            ReaderScheme = config.ReaderColorScheme,
            Mascot = config.MascotMode == Config.MascotModeBuiltin ? null : config.MascotMode,
            Icons = config.IconPreference == IconRuntime.UseTheme ? null : config.IconPreference
        };
    }

    /// <summary>Writes the studio's editable dimensions into the existing profile.</summary>
    internal void WriteTo(Config config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.PersonalAppearance = config.PersonalAppearance with { ShapePercent = ShapePercent, DensityPercent = DensityPercent };
        config.CompactDensity = Density == DensityPreset.Compact;
        config.UiTextPercent = UiTextPercent;
        config.MotionDurationPercent = MotionPercent;
        config.OverlayDepth = OverlayDepth;
        config.ReaderColorScheme = ReaderScheme;
        config.MascotMode = Config.NormalizeMascotMode(Mascot);
        config.IconPreference = Icons ?? IconRuntime.UseTheme;
    }

    /// <summary>The same values clamped into their bounds (a hand-edited or imported value never leaves them).</summary>
    internal ThemeStudioDimensions Normalized() => this with
    {
        ShapePercent = ShapePercent is int shape ? Math.Clamp(shape, ShapeMinimum, ShapeMaximum) : null,
        DensityPercent = DensityPercent is int density ? Math.Clamp(density, DensityMinimum, DensityMaximum) : null,
        UiTextPercent = Math.Clamp(UiTextPercent, Config.UiTextPercentMinimum, Config.UiTextPercentMaximum),
        MotionPercent = Math.Clamp(MotionPercent, Config.MotionDurationPercentMinimum, Config.MotionDurationPercentMaximum),
        OverlayDepth = Math.Clamp(OverlayDepth, Config.OverlayDepthMinimum, Config.OverlayDepthMaximum),
        ReaderScheme = ReaderPalette.Normalize(ReaderScheme)
    };

    internal PersonalDesignOverrides ToPersonal(PersonalDesignOverrides saved) => saved with
    {
        ElevationProfile = OverlayDepth == Config.OverlayDepthDefault ? null : (ElevationProfile)OverlayDepth,
        TypePersonalScale = UiTextPercent == Config.UiTextPercentDefault ? null : UiTextPercent / 100d,
        MotionScale = MotionPercent == Config.MotionDurationPercentDefault ? null : MotionPercent / 100d,
        ShapeScale = ShapePercent / 100d,
        DensityPreset = Density == DensityPreset.Compact ? DensityPreset.Compact : null,
        DensityScale = DensityPercent / 100d
    };
}

/// <summary>Applies only the changes made in the studio to the current profile or live preview.</summary>
internal sealed record ThemeStudioEdit(ThemeStudioDimensions Baseline, ThemeStudioDimensions Draft)
{
    internal ThemeStudioDimensions MergeInto(ThemeStudioDimensions current) => current with
    {
        ShapePercent = Draft.ShapePercent != Baseline.ShapePercent ? Draft.ShapePercent : current.ShapePercent,
        DensityPercent = Draft.DensityPercent != Baseline.DensityPercent ? Draft.DensityPercent : current.DensityPercent,
        Density = Draft.Density != Baseline.Density ? Draft.Density : current.Density,
        UiTextPercent = Draft.UiTextPercent != Baseline.UiTextPercent ? Draft.UiTextPercent : current.UiTextPercent,
        MotionPercent = Draft.MotionPercent != Baseline.MotionPercent ? Draft.MotionPercent : current.MotionPercent,
        OverlayDepth = Draft.OverlayDepth != Baseline.OverlayDepth ? Draft.OverlayDepth : current.OverlayDepth,
        ReaderScheme = Draft.ReaderScheme != Baseline.ReaderScheme ? Draft.ReaderScheme : current.ReaderScheme,
        Mascot = Draft.Mascot != Baseline.Mascot ? Draft.Mascot : current.Mascot,
        Icons = Draft.Icons != Baseline.Icons ? Draft.Icons : current.Icons
    };
}

internal sealed record ThemeStudioCapabilities(bool Shape = false, bool DensityFactor = false);

/// <summary>
/// TS-40: the live seam of the studio to windows it does not own. The studio publishes the reader colour scheme it shows; the main window
/// applies it to the reader (null = the saved scheme again). One writer (the studio), no polling.
/// </summary>
internal static class ThemeStudioLive
{
    internal static event Action<string?>? ReaderScheme;

    internal static void PublishReaderScheme(string? scheme) => ReaderScheme?.Invoke(scheme);
}
