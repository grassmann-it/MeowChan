using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>Fits foreign foregrounds, borders and derived surfaces to MeowChan's contrast requirements.</summary>
internal static class ExternalThemeContrast
{
    private const int FitSteps = 24;

    private static readonly string[] AdjustableSurfaces =
    [
        "Workspace.Hover", "Workspace.ReaderSpoiler", "Workspace.ReaderCodeSurface",
        "Workspace.Raised", "Workspace.Card", "Workspace.Overlay", "Workspace.ChipSurface",
        "Workspace.AccentSurface", "Workspace.ErrorSurface", "Workspace.WarningSurface", "Workspace.SuccessSurface"
    ];

    private static readonly string[] AdjustableForegrounds =
    [
        "Workspace.Muted",
        "Workspace.Accent",
        "Workspace.AccentHover",
        "Workspace.AccentHoverText",
        "Workspace.Error",
        "Workspace.Warning",
        "Workspace.Success",
        "Workspace.ReaderGreentext",
        "Workspace.TagCategory.Artist",
        "Workspace.TagCategory.Copyright",
        "Workspace.TagCategory.Character",
        "Workspace.TagCategory.Meta",
        "Workspace.TagCategory.General"
    ];

    internal static ThemeFileData Fit(ThemeFileData file, ThemePaletteBase basePalette)
    {
        if (file.Origin == null) return file;
        var initialOverrides = file.Overrides.ColorsFor(file.BaseTheme);
        var colors = new Dictionary<string, Color>(initialOverrides, StringComparer.Ordinal);
        ThemePreview initialPreview = ThemeCustomization.Preview(basePalette, colors);
        ThemePreview preview = Fit(basePalette, colors, initialPreview);
        if (ReferenceEquals(preview, initialPreview)) return file;

        var netAdjustments = new Dictionary<string, (string OriginalHex, string FinalHex)>(StringComparer.Ordinal);
        foreach (string seed in initialOverrides.Keys.Union(colors.Keys, StringComparer.Ordinal))
        {
            Color before = initialPreview.Palette.Colors[seed];
            Color after = preview.Palette.Colors[seed];
            if (before != after)
                netAdjustments[seed] = (ThemeColorMath.Format(before), ThemeColorMath.Format(after));
        }

        var result = colors.ToDictionary(pair => pair.Key, pair => (string?)ThemeColorMath.Format(pair.Value), StringComparer.Ordinal);
        ThemeColorOverrides overrides = file.BaseTheme == ThemeTokenTheme.Light
            ? ThemeColorOverrides.Create(result, null)
            : ThemeColorOverrides.Create(null, result);
        ThemeImportReport? report = file.ImportReport?.WithContrastAdjustments(netAdjustments);
        return file with { Overrides = overrides, AdjustedForContrast = true, ImportReport = report };
    }

    /// <summary>Fits only the accent role over an already accepted palette. Null leaves the saved palette in use.</summary>
    internal static ThemePreview? Fit(ThemePaletteBase basePalette, ThemePreview saved, Color accent, out bool adjusted)
    {
        adjusted = false;
        if (accent.A != byte.MaxValue) return null;
        ThemeUserColor role = ThemeUserColors.Require(ThemeUserColors.Accent);
        var colors = new Dictionary<string, Color>(saved.Explicit, StringComparer.Ordinal);
        foreach (string seed in role.Seeds) colors.Remove(seed);
        colors[role.Seed] = accent;

        ThemePreview initial = ThemeCustomization.Preview(basePalette, colors);
        ThemePreview fitted = Fit(basePalette, colors, initial, role);
        if (fitted.Accepted)
        {
            adjusted = !ReferenceEquals(initial, fitted);
            return fitted;
        }

        // Moving the primary accent can resolve several coupled errors at once when separate seed adjustments stall.
        // Start from the original accent and let the whole role derive together as it moves toward the saved accent.
        foreach (ThemeRelatedSeed related in role.Related) colors.Remove(related.Seed);
        Color savedAccent = saved.Palette.Colors[role.Seed];
        for (int step = 1; step < FitSteps; step++)
        {
            colors[role.Seed] = ThemePalette.Mix(savedAccent, accent, (double)step / FitSteps);
            ThemePreview trial = ThemeCustomization.Preview(basePalette, colors);
            if (!trial.Accepted) continue;
            adjusted = true;
            return trial;
        }
        return null;
    }

    private static ThemePreview Fit(ThemePaletteBase basePalette, Dictionary<string, Color> colors,
        ThemePreview initial, ThemeUserColor? allowedRole = null)
    {
        if (initial.Accepted) return initial;
        ThemePreview preview = initial;
        ThemeTokenTheme theme = basePalette.Theme;
        bool changed = false;
        Color background = preview.Palette.Colors["Workspace.Background"];
        Color foregroundLimit = basePalette.Theme == ThemeTokenTheme.Dark ? ThemeCustomization.White : ThemeCustomization.Black;

        // If an imported explicit OnAccent causes contrast errors, temporarily release it so Accent fitting
        // is not fought by a wrong-polarity OnAccent. We try restoring it once Accent has been fitted.
        Color? droppedOnAccent = null;
        if (colors.TryGetValue("Workspace.OnAccent", out Color explicitOnAccent)
            && preview.Contrast.Errors.Any(issue => Touches("Workspace.OnAccent", issue)))
        {
            droppedOnAccent = explicitOnAccent;
            colors.Remove("Workspace.OnAccent");
            preview = ThemeCustomization.Preview(basePalette, colors);
        }

        // 1. Recover surfaces where body text itself fails contrast.
        foreach (string surface in AdjustableSurfaces)
        {
            if (preview.Accepted) break;
            if (preview.Contrast.Errors.Any(issue => ForegroundUses("Workspace.Text", issue) && BackgroundUses(surface, issue)))
                Improve(surface, preview.Palette.Colors[surface], background);
        }

        // 1b. When primary Text passes on Background (>= 4.5:1) but misses on Panel by a small margin
        // (e.g. Solarized Light: #586E75 on #EEE8D5 is 4.39:1 while on #FDF6E3 it is 5.05:1),
        // nudge Panel minimally toward Background. Truly unreadable Text-on-Background themes stay refused.
        if (!preview.Accepted
            && !preview.Contrast.Errors.Any(issue => ForegroundUses("Workspace.Text", issue) && BackgroundUses("Workspace.Background", issue))
            && preview.Contrast.Errors.Any(issue => ForegroundUses("Workspace.Text", issue) && BackgroundUses("Workspace.Panel", issue)))
        {
            Improve("Workspace.Panel", preview.Palette.Colors["Workspace.Panel"], background);
        }

        // 2. Fit imported and derived foreground roles toward the high-contrast text limit.
        foreach (string foreground in AdjustableForegrounds)
        {
            if (preview.Accepted) break;
            bool isAccentBackground = foreground is "Workspace.Accent" or "Workspace.AccentHover";
            if (preview.Contrast.Errors.Any(issue => ForegroundUses(foreground, issue)
                || (isAccentBackground && Touches(foreground, issue))))
            {
                Color start = colors.TryGetValue(foreground, out Color explicitColor)
                    ? explicitColor
                    : preview.Palette.Colors[foreground];
                Improve(foreground, start, foregroundLimit);
                // If a mid-tone Accent or AccentHover still fails an OnAccent contrast pair, try nudging toward the opposite polarity.
                if (isAccentBackground
                    && preview.Contrast.Errors.Any(issue => Touches(foreground, issue) || Touches("Workspace.OnAccent", issue)))
                {
                    Color oppositeLimit = basePalette.Theme == ThemeTokenTheme.Dark ? ThemeCustomization.Black : ThemeCustomization.White;
                    Color currentColor = colors.TryGetValue(foreground, out Color fittedColor)
                        ? fittedColor
                        : preview.Palette.Colors[foreground];
                    Improve(foreground, currentColor, oppositeLimit);
                }
            }
        }

        // 3. Re-try the imported OnAccent once Accent has been fitted; keep it if it adds no errors.
        if (droppedOnAccent is { } originalOnAccent)
        {
            colors["Workspace.OnAccent"] = originalOnAccent;
            ThemePreview restored = ThemeCustomization.Preview(basePalette, colors);
            if (restored.Contrast.Errors.Count <= preview.Contrast.Errors.Count)
            {
                preview = restored;
            }
            else
            {
                colors.Remove("Workspace.OnAccent");
                changed = true;
            }
        }

        // 4. Fit ControlBorder when ToggleSwitch (OnAccent vs ControlBorder) or Light outline rules fail.
        if (!preview.Accepted && preview.Contrast.Errors.Any(issue => Touches("Workspace.ControlBorder", issue)))
        {
            Color onAccent = preview.Palette.Colors["Workspace.OnAccent"];
            Color awayFromOnAccent = ContrastRules.Luminance(ThemeColorMath.Format(onAccent)) < 0.5
                ? ThemeCustomization.White
                : ThemeCustomization.Black;
            Improve("Workspace.ControlBorder", preview.Palette.Colors["Workspace.ControlBorder"], awayFromOnAccent);
            if (!preview.Accepted && preview.Contrast.Errors.Any(issue => Touches("Workspace.ControlBorder", issue)))
                Improve("Workspace.ControlBorder", preview.Palette.Colors["Workspace.ControlBorder"], foregroundLimit);
        }

        // 5. Final pass on any remaining failing surfaces toward Background.
        if (!preview.Accepted)
        {
            foreach (string surface in AdjustableSurfaces)
            {
                if (preview.Accepted) break;
                if (preview.Contrast.Errors.Any(issue => BackgroundUses(surface, issue)))
                    Improve(surface, preview.Palette.Colors[surface], background);
            }
        }

        // 6. Final pass on any remaining failing foregrounds after surface recovery.
        if (!preview.Accepted)
        {
            foreach (string foreground in AdjustableForegrounds)
            {
                if (preview.Accepted) break;
                if (preview.Contrast.Errors.Any(issue => ForegroundUses(foreground, issue)))
                {
                    Color start = colors.TryGetValue(foreground, out Color explicitColor)
                        ? explicitColor
                        : preview.Palette.Colors[foreground];
                    Improve(foreground, start, foregroundLimit);
                }
            }
        }

        return changed ? preview : initial;

        bool ForegroundUses(string seed, ThemeContrastIssue issue) =>
            ThemeCustomization.SeedsOf(theme, issue.Foreground).Contains(seed, StringComparer.Ordinal);

        bool BackgroundUses(string seed, ThemeContrastIssue issue) =>
            ThemeCustomization.SeedsOf(theme, issue.Background).Contains(seed, StringComparer.Ordinal);

        bool Touches(string seed, ThemeContrastIssue issue) =>
            ForegroundUses(seed, issue) || BackgroundUses(seed, issue);

        void Improve(string seed, Color from, Color toward)
        {
            if (allowedRole != null && !allowedRole.Seeds.Contains(seed, StringComparer.Ordinal)) return;
            bool explicitColor = colors.TryGetValue(seed, out Color original);
            ThemePreview best = preview;
            Color bestColor = from;

            // Keep the closest visible change that removes the most contrast errors.
            for (int step = 1; step <= FitSteps; step++)
            {
                colors[seed] = ThemePalette.Mix(toward, from, (double)step / FitSteps);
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
