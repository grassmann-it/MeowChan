using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>Result of contrast-clamping a raw media accent seed against a theme base palette.</summary>
internal sealed record MediaAccentClampResult(Color ClampedAccent, ThemePalette Palette);

/// <summary>
/// FX-06 contrast clamp: preserves the media seed's hue while adjusting lightness (and saturation only if needed)
/// until every WCAG text (≥ 4.5:1) and graphic (≥ 3.0:1) contrast rule touching the accent role passes against the
/// active theme palette (including any non-accent user overrides). Never produces an unaccepted palette.
/// </summary>
internal static class MediaAccentContrastClamp
{
    private static readonly FrozenSet<string> AccentRoleSeeds =
        ThemeUserColors.Require(ThemeUserColors.Accent).Seeds.ToFrozenSet(StringComparer.Ordinal);

    private static readonly IReadOnlyList<ContrastRule> DarkAccentRules = BuildAccentRules(ThemeTokenTheme.Dark);
    private static readonly IReadOnlyList<ContrastRule> LightAccentRules = BuildAccentRules(ThemeTokenTheme.Light);

    private static readonly double[] SaturationFactors = [1.0, 0.85, 0.65, 0.45, 0.25];

    /// <summary>
    /// Clamps <paramref name="seed"/> against <paramref name="basePalette"/> (plus optional non-accent user overrides)
    /// and returns a complete, contrast-verified <see cref="ThemePalette"/>, or <c>null</c> if the base cannot accept any accent.
    /// </summary>
    internal static MediaAccentClampResult? Clamp(
        ThemePaletteBase basePalette,
        IReadOnlyDictionary<string, Color>? baseOverrides,
        Color seed)
    {
        ArgumentNullException.ThrowIfNull(basePalette);
        Color opaqueSeed = Color.FromArgb(255, seed.R, seed.G, seed.B);

        // Preserve non-accent overrides (Background, Panel, Text, etc.) while letting the Accent role derive fresh related seeds.
        var stripped = new Dictionary<string, Color>(StringComparer.Ordinal);
        if (baseOverrides != null)
        {
            foreach (var (key, value) in baseOverrides)
            {
                if (!AccentRoleSeeds.Contains(key) && ThemeTokens.Seeds.Contains(key))
                    stripped[key] = value;
            }
        }

        IReadOnlyList<ContrastRule> accentRules = basePalette.Theme == ThemeTokenTheme.Dark ? DarkAccentRules : LightAccentRules;

        // 1. Try the natural seed directly when it already has sensible saturation and passes all accent rules.
        HslColor hsl = opaqueSeed.ToHsl();
        double hue = ((hsl.H % 360.0) + 360.0) % 360.0;
        if (hsl.S >= 0.12 && TryAccept(basePalette, stripped, opaqueSeed, accentRules) is { } direct)
            return direct;

        // 2. Search along the exact hue, ordered by closest lightness to the image's natural color.
        double minL = basePalette.Theme == ThemeTokenTheme.Dark ? 0.46 : 0.14;
        double maxL = basePalette.Theme == ThemeTokenTheme.Dark ? 0.92 : 0.52;
        double baseSat = Math.Clamp(hsl.S, 0.25, 0.90);

        List<double> lightnessCandidates = BuildLightnessCandidates(minL, maxL, hsl.L);
        foreach (double satFactor in SaturationFactors)
        {
            double saturation = Math.Clamp(baseSat * satFactor, 0.10, 0.92);
            foreach (double lightness in lightnessCandidates)
            {
                Color rgb = new HslColor(1.0, hue, saturation, lightness).ToRgb();
                Color candidate = Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
                if (TryAccept(basePalette, stripped, candidate, accentRules) is { } accepted)
                    return accepted;
            }
        }

        return null;
    }

    private static MediaAccentClampResult? TryAccept(
        ThemePaletteBase basePalette,
        Dictionary<string, Color> stripped,
        Color candidate,
        IReadOnlyList<ContrastRule> accentRules)
    {
        stripped["Workspace.Accent"] = candidate;
        var (seeds, _) = ThemeCustomization.Expand(basePalette, stripped);
        ThemePalette palette = ThemePalette.Build(basePalette, seeds);
        ContrastPalette contrastPalette = palette.ToContrastPalette();

        foreach (ContrastFailure failure in ContrastRules.Check(contrastPalette, accentRules))
        {
            ContrastRule rule = failure.Rule;
            if (failure.Kind != ContrastFailureKind.InsufficientContrast) return null;
            bool isTextError = !rule.Graphic && rule.Minimum >= ContrastGate.TextMinimum && failure.Ratio < ContrastGate.TextMinimum;
            if (isTextError) return null;
            // Also enforce visible ≥ 3.0:1 graphic contrast on primary accent / focus ring / progress indicators.
            if (rule.Minimum >= ContrastGate.GraphicMinimum && failure.Ratio < ContrastGate.GraphicMinimum)
                return null;
        }

        // Final verification against the complete TH2 contrast gate (zero errors).
        ThemePreview full = ThemeCustomization.Preview(basePalette, stripped);
        return full.Accepted ? new MediaAccentClampResult(candidate, full.Palette) : null;
    }

    private static List<double> BuildLightnessCandidates(double minL, double maxL, double targetL)
    {
        var values = new List<double>();
        for (int step = 0; ; step++)
        {
            double l = minL + step * 0.02;
            if (l > maxL + 1e-6) break;
            values.Add(Math.Min(l, maxL));
        }
        values.Sort((a, b) => Math.Abs(a - targetL).CompareTo(Math.Abs(b - targetL)));
        return values;
    }

    private static IReadOnlyList<ContrastRule> BuildAccentRules(ThemeTokenTheme theme)
    {
        ContrastTheme contrastTheme = theme == ThemeTokenTheme.Dark ? ContrastTheme.Dark : ContrastTheme.Light;
        bool TouchesAccent(string? key) => key != null && ThemeCustomization.SeedsOf(theme, key).Any(AccentRoleSeeds.Contains);
        return ContrastRules.For(contrastTheme)
            .Where(rule => TouchesAccent(rule.Foreground) || TouchesAccent(rule.Background) || TouchesAccent(rule.Backdrop))
            .ToArray();
    }
}
