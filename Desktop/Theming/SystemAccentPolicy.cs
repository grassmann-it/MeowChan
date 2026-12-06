using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>Result of fitting an OS accent color to one base theme's 4.5:1 text contrast gate (UIX-16).</summary>
internal readonly record struct SystemAccentFitResult(Color? Accent, bool AdjustedForContrast, bool FallbackToBuiltIn);

/// <summary>
/// Pure contrast-safe policy for the opt-in system accent color (UIX-16). Every OS accent color (Windows accent,
/// macOS <c>controlAccentColor</c>, Linux portal <c>accent-color</c>) passes MeowChan's 4.5:1 WCAG text contrast
/// gate independently for Dark and Light themes, deriving all 7 related accent seeds through <see cref="ThemeCustomization"/>.
/// </summary>
internal static class SystemAccentPolicy
{
    private const int AdjustmentSteps = 24;

    /// <summary>
    /// Fits <paramref name="rawAccent"/> onto <paramref name="basePalette"/> on top of <paramref name="existingOverrides"/>
    /// (stripping any manual accent seeds so related accent tokens derive cleanly from the OS accent).
    /// </summary>
    internal static SystemAccentFitResult FitAccent(
        ThemePaletteBase basePalette,
        IReadOnlyDictionary<string, Color>? existingOverrides,
        Color rawAccent)
    {
        ArgumentNullException.ThrowIfNull(basePalette);
        if (rawAccent.A == 0) return new(null, AdjustedForContrast: false, FallbackToBuiltIn: true);

        Color opaque = Color.FromRgb(rawAccent.R, rawAccent.G, rawAccent.B);
        Dictionary<string, Color> seeds = StripAccentRole(existingOverrides);
        seeds["Workspace.Accent"] = opaque;
        ThemePreview initial = ThemeCustomization.Preview(basePalette, seeds);
        if (HasNoAccentErrors(initial, basePalette.Theme))
            return new(opaque, AdjustedForContrast: false, FallbackToBuiltIn: false);

        Color limit = basePalette.Theme == ThemeTokenTheme.Dark ? ThemeCustomization.White : ThemeCustomization.Black;
        for (int step = 1; step <= AdjustmentSteps; step++)
        {
            Color candidate = ThemePalette.Mix(limit, opaque, (double)step / AdjustmentSteps);
            seeds["Workspace.Accent"] = candidate;
            ThemePreview trial = ThemeCustomization.Preview(basePalette, seeds);
            if (HasNoAccentErrors(trial, basePalette.Theme))
                return new(candidate, AdjustedForContrast: true, FallbackToBuiltIn: false);
        }

        return new(null, AdjustedForContrast: false, FallbackToBuiltIn: true);
    }

    /// <summary>
    /// Returns the seed map with <paramref name="systemAccent"/> fitted onto <paramref name="basePalette"/>, or
    /// <paramref name="existingOverrides"/> unchanged when no system accent is active or fitting fell back to built-in.
    /// </summary>
    internal static IReadOnlyDictionary<string, Color> ApplySystemAccent(
        ThemePaletteBase basePalette,
        IReadOnlyDictionary<string, Color> existingOverrides,
        Color? systemAccent,
        out SystemAccentFitResult fit)
    {
        ArgumentNullException.ThrowIfNull(basePalette);
        ArgumentNullException.ThrowIfNull(existingOverrides);
        if (systemAccent is not { } raw)
        {
            fit = new(null, false, false);
            return existingOverrides;
        }
        fit = FitAccent(basePalette, existingOverrides, raw);
        if (fit.Accent is not { } fitted) return existingOverrides;

        Dictionary<string, Color> merged = StripAccentRole(existingOverrides);
        merged["Workspace.Accent"] = fitted;
        return merged;
    }

    private static Dictionary<string, Color> StripAccentRole(IReadOnlyDictionary<string, Color>? existingOverrides)
    {
        var result = existingOverrides == null
            ? new Dictionary<string, Color>(StringComparer.Ordinal)
            : new Dictionary<string, Color>(existingOverrides, StringComparer.Ordinal);
        foreach (string seed in ThemeUserColors.Require(ThemeUserColors.Accent).Seeds)
            result.Remove(seed);
        return result;
    }

    private static bool HasNoAccentErrors(ThemePreview preview, ThemeTokenTheme theme) =>
        !ThemeCustomization.ForRole(preview.Contrast, theme, ThemeUserColors.Accent)
            .Any(issue => issue.Severity == ThemeContrastSeverity.Error);
}
