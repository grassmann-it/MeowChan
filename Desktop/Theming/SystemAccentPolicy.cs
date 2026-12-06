using System;
using System.Collections.Generic;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>Result of fitting an OS accent to one base theme's text contrast gate.</summary>
internal readonly record struct SystemAccentFitResult(Color? Accent, bool AdjustedForContrast, bool FallbackToBuiltIn);

internal static class SystemAccentPolicy
{
    internal static ThemePreview? FitSavedAccent(ThemePaletteBase basis, ThemePreview saved, Color raw, out bool adjusted)
    {
        adjusted = false;
        return raw.A == 0 ? null : ExternalThemeContrast.Fit(basis, saved, Color.FromRgb(raw.R, raw.G, raw.B), out adjusted);
    }

    internal static SystemAccentFitResult FitAccent(ThemePaletteBase basis, IReadOnlyDictionary<string, Color>? overrides, Color raw)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ThemePreview saved = ThemeCustomization.Preview(basis, overrides);
        ThemePreview? fitted = FitSavedAccent(basis, saved, raw, out bool adjusted);
        return new(fitted?.Palette.Colors["Workspace.Accent"], adjusted, fitted == null);
    }

    internal static IReadOnlyDictionary<string, Color> ApplySystemAccent(ThemePaletteBase basis,
        IReadOnlyDictionary<string, Color> overrides, Color? raw, out SystemAccentFitResult fit)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(overrides);
        fit = default;
        if (raw is not { } accent) return overrides;
        ThemePreview saved = ThemeCustomization.Preview(basis, overrides);
        ThemePreview? fitted = FitSavedAccent(basis, saved, accent, out bool adjusted);
        fit = new(fitted?.Palette.Colors["Workspace.Accent"], adjusted, fitted == null);
        return fitted?.Explicit ?? overrides;
    }
}
