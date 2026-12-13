using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MeowChan.Desktop.Theming;

internal sealed record ResolvedThemeVariant(ThemePreview Preview, ThemePalette Palette, ResolvedDesignTokens Tokens);

internal sealed record ThemeResolution(ResolvedThemeVariant? Dark, ResolvedThemeVariant? Light,
    IReadOnlyList<ThemeTokenDiagnostic> Diagnostics)
{
    internal bool Accepted => Dark != null && Light != null;
}

/// <summary>Prepares both palettes and their typed tokens before the resource host changes anything.</summary>
internal static class ThemeResolver
{
    internal static ThemeResolution Resolve(ThemeTokenDocument document, Func<ThemeTokenTheme, ThemePaletteBase> builtIn,
        PersonalDesignOverrides? personal = null, SystemDesignSignals? system = null, ThemeFontCollection? fonts = null)
    {
        var diagnostics = new List<ThemeTokenDiagnostic>();
        ResolvedThemeVariant? dark = ResolveVariant(document, builtIn(ThemeTokenTheme.Dark), personal, system, fonts, diagnostics);
        ResolvedThemeVariant? light = ResolveVariant(document, builtIn(ThemeTokenTheme.Light), personal, system, fonts, diagnostics);
        return new ThemeResolution(dark, light, diagnostics.AsReadOnly());
    }

    private static ResolvedThemeVariant? ResolveVariant(ThemeTokenDocument document, ThemePaletteBase builtIn,
        PersonalDesignOverrides? personal, SystemDesignSignals? system, ThemeFontCollection? fonts, List<ThemeTokenDiagnostic> diagnostics)
    {
        ThemeTokenTheme theme = builtIn.Theme;
        ThemeTokenResolutionResult design = ThemeTokenResolver.Resolve(document, theme, personal, system, fonts);
        ThemePreview preview = ThemeCustomization.Preview(builtIn, design.ColorOverrides.ColorsFor(theme));
        ThemePalette palette = preview.Palette;
        var issues = new List<ThemeTokenDiagnostic>(design.Diagnostics);
        foreach (ThemeContrastIssue issue in preview.Contrast.All)
            issues.Add(new ThemeTokenDiagnostic(issue.Severity == ThemeContrastSeverity.Error
                ? ThemeTokenDiagnosticSeverity.Error : ThemeTokenDiagnosticSeverity.Warning,
                "colors." + issue.Foreground, ThemeTokenDiagnosticCode.InsufficientContrast,
                ContrastMessage(issue.Foreground, issue.Background, issue.Ratio)));
        if (document.VariantOrNull(theme)?.Reader is { Colors.Count: > 0 } reader)
        {
            palette = palette.WithReaderColors(reader.Colors);
            CheckReaderContrast(palette, reader.Colors, issues);
        }

        string prefix = document.Variants.Count == 2 ? "variants." + theme + "." : string.Empty;
        diagnostics.AddRange(issues.Select(issue => issue with { TokenPath = prefix + issue.TokenPath }));
        return design.Tokens is { } tokens && issues.All(issue => issue.Severity != ThemeTokenDiagnosticSeverity.Error)
            ? new ResolvedThemeVariant(preview, palette, tokens) : null;
    }

    internal static ThemePalette FitSystemAccent(ThemePaletteBase basis, ResolvedThemeVariant resolved, ThemeVariantLayer? layer,
        Color? systemAccent)
    {
        if (systemAccent is not { } accent || SystemAccentPolicy.FitSavedAccent(basis, resolved.Preview, accent, out _) is not { } fitted)
            return resolved.Palette;
        if (layer?.Reader is not { Colors.Count: > 0 } reader) return fitted.Palette;

        ThemePalette palette = fitted.Palette.WithReaderColors(reader.Colors);
        List<ThemeTokenDiagnostic> issues = [];
        CheckReaderContrast(palette, reader.Colors, issues);
        return issues.Any(issue => issue.Severity == ThemeTokenDiagnosticSeverity.Error) ? resolved.Palette : palette;
    }

    private static void CheckReaderContrast(ThemePalette palette, IReadOnlyDictionary<string, string> changed,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        foreach (string background in new[] { "Card", "HoverCard", "Selected" })
            foreach (string foreground in new[] { "Text", "Muted", "Author", "Link", "Greentext", "Error" })
                Check(foreground, background);
        Check("Text", "Canvas");
        Check("Text", "Code");
        Check("Text", "Spoiler");
        Check("OnLink", "Link");

        void Check(string foreground, string background)
        {
            string fg = "Reader." + foreground;
            string bg = "Reader." + background;
            if (!changed.ContainsKey(fg) && !changed.ContainsKey(bg)) return;
            double ratio = ContrastRules.Contrast(ThemePalette.Hex(palette.Colors[fg]), ThemePalette.Hex(palette.Colors[bg]));
            if (ratio < ContrastGate.TextMinimum)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "reader.colors." + fg,
                    ThemeTokenDiagnosticCode.InsufficientContrast, ContrastMessage(fg, bg, ratio)));
        }
    }

    private static string ContrastMessage(string foreground, string background, double? ratio) =>
        string.Create(CultureInfo.InvariantCulture, $"{foreground} / {background} ({ratio:0.00}:1)");
}
