using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>Fits foreign foregrounds and derived surfaces to MeowChan's contrast requirements.</summary>
internal static class ExternalThemeContrast
{
    private static readonly string[] ImportedForegrounds = ["Workspace.Muted", "Workspace.Accent"];
    private static readonly string[] AdjustableSurfaces =
    [
        "Workspace.Hover", "Workspace.ReaderSpoiler", "Workspace.ReaderCodeSurface",
        "Workspace.Raised", "Workspace.Card", "Workspace.Overlay", "Workspace.ChipSurface", "Workspace.AccentSurface"
    ];

    internal static ThemeFileData Fit(ThemeFileData file, ThemePaletteBase basePalette)
    {
        if (file.Origin == null) return file;
        var colors = new Dictionary<string, Color>(file.Overrides.ColorsFor(file.BaseTheme), StringComparer.Ordinal);
        ThemePreview preview = ThemeCustomization.Preview(basePalette, colors);
        if (preview.Accepted) return file;

        bool changed = false;
        Color background = colors["Workspace.Background"];
        foreach (string surface in AdjustableSurfaces)
        {
            // Recover a readable text surface where the native derived shading moves it too far.
            if (preview.Contrast.Errors.Any(issue => issue.Foreground == "Workspace.Text" && issue.Background == surface))
                Improve(surface, preview.Palette.Colors[surface], background);
        }

        string foregroundHex = basePalette.Theme == ThemeTokenTheme.Dark ? "#FFFFFF" : "#000000";
        Color foregroundLimit = ThemeCustomization.ParseHex(foregroundHex);
        foreach (string foreground in ImportedForegrounds)
        {
            IReadOnlyList<ThemeContrastIssue> issues = ThemeCustomization.ForRole(preview.Contrast, file.BaseTheme,
                foreground == "Workspace.Muted" ? ThemeUserColors.Muted : ThemeUserColors.Accent);
            if (issues.Any(issue => issue.Severity == ThemeContrastSeverity.Error))
                Improve(foreground, colors[foreground], foregroundLimit);
        }

        if (!changed) return file;
        var result = colors.ToDictionary(pair => pair.Key, pair => (string?)ThemeColorMath.Format(pair.Value), StringComparer.Ordinal);
        ThemeColorOverrides overrides = file.BaseTheme == ThemeTokenTheme.Light
            ? ThemeColorOverrides.Create(result, null)
            : ThemeColorOverrides.Create(null, result);
        return file with { Overrides = overrides, AdjustedForContrast = true };

        void Improve(string seed, Color from, Color toward)
        {
            bool explicitColor = colors.TryGetValue(seed, out Color original);
            ThemePreview best = preview;
            Color bestColor = from;

            // Limit the work for the preview. Keep the closest visible change that removes the most errors.
            const int steps = 16;
            for (int step = 1; step <= steps; step++)
            {
                colors[seed] = ThemePalette.Mix(toward, from, (double)step / steps);
                ThemePreview trial = ThemeCustomization.Preview(basePalette, colors);
                if (trial.Contrast.Errors.Count >= best.Contrast.Errors.Count) continue;
                best = trial;
                bestColor = colors[seed];
                if (best.Accepted) break;
            }

            if (!ReferenceEquals(best, preview))
            {
                colors[seed] = bestColor;
                preview = best;
                changed = true;
            }
            else if (explicitColor)
                colors[seed] = original;
            else
                colors.Remove(seed);
        }
    }
}
