using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// User-owned personal overrides that sit above a selected theme variant and are never reset when switching themes.
/// </summary>
internal sealed record PersonalDesignOverrides(
    ElevationProfile? ElevationProfile = null,
    double? TypePersonalScale = null,
    double? MotionScale = null,
    MotionEasingPreset? MotionEasing = null,
    double? ShapeScale = null,
    DensityPreset? DensityPreset = null,
    double? DensityScale = null,
    string? UiFontFamily = null,
    string? ReadingFontFamily = null,
    string? MonoFontFamily = null,
    double? ReaderFontDip = null,
    double? ReaderLineHeightScale = null,
    int SystemFontConfigKiB = SystemFontCatalog.ConfigKiBDefault)
{
    internal static PersonalDesignOverrides Empty { get; } = new();
}

/// <summary>
/// Operating-system accessibility and preference signals. These sit at the top of the resolution chain and ALWAYS win over any theme.
/// </summary>
internal sealed record SystemDesignSignals(
    bool ReducedMotion = false,
    bool ReducedTransparency = false,
    bool HighContrast = false)
{
    internal static SystemDesignSignals None { get; } = new();
}

/// <summary>Result of resolving a theme document, personal overrides and system signals into typed tokens.</summary>
internal sealed record ThemeTokenResolutionResult(
    bool Accepted,
    ResolvedDesignTokens? Tokens,
    ThemeColorOverrides ColorOverrides,
    IReadOnlyList<ThemeTokenDiagnostic> Diagnostics)
{
    internal IEnumerable<ThemeTokenDiagnostic> Errors => Diagnostics.Where(d => d.Severity == ThemeTokenDiagnosticSeverity.Error);
    internal IEnumerable<ThemeTokenDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == ThemeTokenDiagnosticSeverity.Warning);
}

/// <summary>
/// Single-pass v2 token resolver following the precedence chain:
/// <c>Built-in Catalog v1 -> Theme Variant -> Personal Overrides -> System Signals (always win)</c>.
/// Runs the WCAG 4.5:1 elevation text contrast gate and enforces D6 shadow, 300 ms motion ceiling, >= 28 DIP hit target
/// and 0 DIP outer window corner invariants before anything can be published to <see cref="ThemeRuntimeHost"/>.
/// </summary>
internal static class ThemeTokenResolver
{
    internal static ThemeTokenResolutionResult Resolve(
        ThemeTokenDocument? document,
        ThemeTokenTheme theme,
        PersonalDesignOverrides? personal = null,
        SystemDesignSignals? system = null,
        ThemeFontCollection? fonts = null)
    {
        ResolvedDesignTokens builtIn = DesignTokenCatalog.BuiltIn(theme);
        ThemeVariantLayer? layer = document?.VariantOrNull(theme);
        personal ??= PersonalDesignOverrides.Empty;
        system ??= SystemDesignSignals.None;
        var diagnostics = new List<ThemeTokenDiagnostic>();

        // 1. Elevation (surfaces E0..E5, text hierarchy, hairlines, own-surface shadows, material fallback & tint hint).
        ElevationTokens elevation = ResolveElevation(builtIn.Elevation, layer?.Elevation, layer?.Surface, personal, system);

        // 2. Typography (theme and personal factors multiply up to 150%).
        TypographyTokens typography = ResolveTypography(builtIn.Typography, layer?.Typography, personal, fonts, theme);

        // 3. Motion (scale [0.00..1.50], hard 300 ms ceiling, exit ~30% shorter; ReducedMotion forces 0 ms).
        MotionTokens motion = ResolveMotion(builtIn.Motion, layer?.Motion, personal, system);

        // 4. Inner shape radii (scale [0.00..1.50]; outer window and bands remain 0 DIP unconditionally).
        ShapeTokens shape = ResolveShape(builtIn.Shape, layer?.Shape, personal);

        // 5. Layout / density (80–125%; hit targets >= 28 DIP, band heights stay fixed).
        LayoutTokens layout = ResolveLayout(builtIn.Layout, layer?.Density, personal);

        // 6. Curated component accent-budget metrics.
        AccentRoleTokens accentRole = ResolveAccentRole(builtIn.AccentRole, layer?.Components);

        // 7. WCAG 4.5:1 text contrast gate across all elevation surfaces E0..E5.
        CheckElevationTextContrast(elevation, diagnostics, layer?.Elevation?.TextTertiary != null);

        // 8. Build color seed overrides for the matching variant (keeps compatibility with ThemePalette / ThemeCustomization).
        ThemeColorOverrides colorOverrides = BuildColorOverrides(theme, layer);

        if (diagnostics.Any(d => d.Severity == ThemeTokenDiagnosticSeverity.Error))
            return new ThemeTokenResolutionResult(Accepted: false, Tokens: null, ColorOverrides: ThemeColorOverrides.Empty, diagnostics.AsReadOnly());

        var resolved = new ResolvedDesignTokens(
            CatalogVersion: document?.TokenCatalogVersion ?? DesignTokenContract.TokenCatalogVersion,
            Theme: theme,
            Elevation: elevation,
            Typography: typography,
            Motion: motion,
            Shape: shape,
            Layout: layout,
            AccentRole: accentRole,
            Components: builtIn.Components);
        return new ThemeTokenResolutionResult(Accepted: true, Tokens: resolved, ColorOverrides: colorOverrides, diagnostics.AsReadOnly());
    }

    private static ElevationTokens ResolveElevation(
        ElevationTokens builtIn,
        ThemeElevationSection? themeSection,
        ThemeSurfaceSection? surfaceSection,
        PersonalDesignOverrides personal,
        SystemDesignSignals system)
    {
        Color SurfaceColor(ElevationLevel level, Color fallback) =>
            themeSection != null && themeSection.Surfaces.TryGetValue(level, out string? hex)
                ? ThemeCustomization.ParseHex(hex)
                : fallback;

        Color e0 = SurfaceColor(ElevationLevel.E0, builtIn.E0);
        Color e1 = SurfaceColor(ElevationLevel.E1, builtIn.E1);
        Color e2 = SurfaceColor(ElevationLevel.E2, builtIn.E2);
        Color e3 = SurfaceColor(ElevationLevel.E3, builtIn.E3);
        Color e4 = SurfaceColor(ElevationLevel.E4, builtIn.E4);
        Color e5 = SurfaceColor(ElevationLevel.E5, themeSection?.Surfaces.ContainsKey(ElevationLevel.E4) == true ? e4 : builtIn.E5);

        Color textPrimary = themeSection?.TextPrimary is { } p ? ThemeCustomization.ParseHex(p) : builtIn.TextPrimary;
        Color textSecondary = themeSection?.TextSecondary is { } s ? ThemeCustomization.ParseHex(s) : builtIn.TextSecondary;
        Color textTertiary = themeSection?.TextTertiary is { } t ? ThemeCustomization.ParseHex(t) : builtIn.TextTertiary;
        var (lineSubtle, lineStrong) = ElevationTokens.DeriveHairlines(textPrimary);

        ElevationProfile profile = system.HighContrast
            ? ElevationProfile.Flat
            : personal.ElevationProfile ?? themeSection?.Profile ?? builtIn.Profile;

        // A theme states no tint preference when it omits surface.tintHint; an explicit 1.0 asks for a fully opaque surface.
        double? tintHint = system.ReducedTransparency || system.HighContrast
            ? DesignTokenBounds.SurfaceTintHintMax
            : surfaceSection?.TintHint;
        if (tintHint is { } requested)
            tintHint = Math.Clamp(requested, DesignTokenBounds.SurfaceTintHintMin, DesignTokenBounds.SurfaceTintHintMax);

        return new ElevationTokens(
            Theme: builtIn.Theme,
            Profile: profile,
            E0: e0, E1: e1, E2: e2, E3: e3, E4: e4, E5: e5,
            E4ShadowSpec: builtIn.E4ShadowSpec,
            E5ShadowSpec: builtIn.E5ShadowSpec,
            E4Shadow: builtIn.E4ShadowSpec.Resolve(profile),
            E5Shadow: builtIn.E5ShadowSpec.Resolve(profile),
            E5Scrim: builtIn.E5Scrim,
            E4Contour: builtIn.E4Contour.A == 0 ? builtIn.E4Contour : lineStrong,
            TextPrimary: textPrimary,
            TextSecondary: textSecondary,
            TextTertiary: textTertiary,
            LineSubtle: lineSubtle,
            LineStrong: lineStrong,
            SurfaceTintHint: tintHint);
    }

    private static TypographyTokens ResolveTypography(
        TypographyTokens builtIn,
        ThemeTypographySection? themeSection,
        PersonalDesignOverrides personal, ThemeFontCollection? fonts, ThemeTokenTheme theme)
    {
        double themeScale = Math.Clamp(themeSection?.UiScale ?? builtIn.ThemeScale,
            DesignTokenBounds.TypeThemeScaleMin, DesignTokenBounds.TypeThemeScaleMax);
        double personalScale = Math.Clamp(personal.TypePersonalScale ?? builtIn.PersonalScale,
            DesignTokenBounds.TypePersonalScaleMin, DesignTokenBounds.TypePersonalScaleMax);
        double effective = Math.Min(themeScale * personalScale, DesignTokenBounds.TypePersonalScaleMax);

        TypographyRoleTokens ScaleRole(TypographyRoleTokens role) => role with
        {
            SizeDip = TypographyTokens.ScaleDip(role.SizeDip, effective),
            LineHeightDip = TypographyTokens.ScaleDip(role.LineHeightDip, effective),
        };

        string? uiFont = PersonalAppearance.NormalizeFontFamily(personal.UiFontFamily)
            ?? ThemeFontName(themeSection?.Ui, themeSection?.UiFontFamily) ?? builtIn.UiFontFamily;
        string? readingFont = PersonalAppearance.NormalizeFontFamily(personal.ReadingFontFamily)
            ?? ThemeFontName(themeSection?.Reading, themeSection?.ReadingFontFamily) ?? builtIn.ReadingFontFamily;
        string? monoFont = PersonalAppearance.NormalizeFontFamily(personal.MonoFontFamily)
            ?? ThemeFontName(themeSection?.Mono, themeSection?.MonoFontFamily) ?? builtIn.MonoFontFamily;
        double readerFontDip = personal.ReaderFontDip is { } dip && double.IsFinite(dip)
            ? Math.Clamp(dip, PersonalAppearance.ReaderFontDipMinimum, PersonalAppearance.ReaderFontDipMaximum)
            : builtIn.ReaderFontDip;
        double readerLineHeightScale = personal.ReaderLineHeightScale is { } lh && double.IsFinite(lh)
            ? Math.Clamp(lh, PersonalAppearance.ReaderLineHeightPercentMinimum / 100d, PersonalAppearance.ReaderLineHeightPercentMaximum / 100d)
            : builtIn.ReaderLineHeightScale;

        return builtIn with
        {
            ThemeScale = themeScale,
            PersonalScale = personalScale,
            EffectiveScale = effective,
            Caption = ScaleRole(builtIn.Caption),
            Small = ScaleRole(builtIn.Small),
            Body = ScaleRole(builtIn.Body),
            BodyStrong = ScaleRole(builtIn.BodyStrong),
            Subtitle = ScaleRole(builtIn.Subtitle),
            Title = ScaleRole(builtIn.Title),
            Display = ScaleRole(builtIn.Display),
            UiFontFamily = uiFont,
            ReadingFontFamily = readingFont,
            MonoFontFamily = monoFont,
            ReaderFontDip = readerFontDip,
            ReaderLineHeightScale = readerLineHeightScale,
            UiFamilyHead = ReaderFonts.ResolveFamilyHead(personal.UiFontFamily, themeSection?.Ui, themeSection?.UiFontFamily,
                FontSlot.Ui, fonts?.Head(theme, FontSlot.Ui), personal.SystemFontConfigKiB),
            ReadingFamilyHead = ReaderFonts.ResolveFamilyHead(personal.ReadingFontFamily, themeSection?.Reading, themeSection?.ReadingFontFamily,
                FontSlot.Reading, fonts?.Head(theme, FontSlot.Reading), personal.SystemFontConfigKiB),
            MonoFamilyHead = ReaderFonts.ResolveFamilyHead(personal.MonoFontFamily, themeSection?.Mono, themeSection?.MonoFontFamily,
                FontSlot.Mono, fonts?.Head(theme, FontSlot.Mono), personal.SystemFontConfigKiB),
        };
    }

    private static string? ThemeFontName(ThemeFontReference? reference, string? legacy) =>
        PersonalAppearance.NormalizeFontFamily(reference != null
            ? (reference.Source is "family" or "bundled" ? reference.Family : null)
            : legacy);

    private static MotionTokens ResolveMotion(
        MotionTokens builtIn,
        ThemeMotionSection? themeSection,
        PersonalDesignOverrides personal,
        SystemDesignSignals system)
    {
        if (system.ReducedMotion)
        {
            return builtIn with
            {
                Scale = 0.0,
                InstantMs = 0,
                FastMs = 0,
                NormalMs = 0,
                SlowMs = 0,
                ReducedByPolicy = true,
            };
        }

        double scale = Math.Clamp(personal.MotionScale ?? themeSection?.Scale ?? builtIn.Scale,
            DesignTokenBounds.MotionScaleMin, DesignTokenBounds.MotionScaleMax);
        MotionEasingPreset preset = personal.MotionEasing ?? themeSection?.Easing ?? builtIn.Easing.Preset;

        int ScaleMs(int baseMs) =>
            Math.Clamp((int)Math.Round(baseMs * scale, MidpointRounding.AwayFromZero), 0, DesignTokenBounds.MotionMaxDurationMs);

        return builtIn with
        {
            Scale = scale,
            Easing = MotionEasingCurve.For(preset),
            InstantMs = 0,
            FastMs = ScaleMs(builtIn.FastMs),
            NormalMs = ScaleMs(builtIn.NormalMs),
            SlowMs = ScaleMs(builtIn.SlowMs),
            MaxMs = DesignTokenBounds.MotionMaxDurationMs,
            ReducedByPolicy = false,
        };
    }

    private static ShapeTokens ResolveShape(
        ShapeTokens builtIn,
        ThemeShapeSection? themeSection,
        PersonalDesignOverrides personal)
    {
        double scale = Math.Clamp(personal.ShapeScale ?? themeSection?.Scale ?? builtIn.Scale,
            DesignTokenBounds.ShapeScaleMin, DesignTokenBounds.ShapeScaleMax);
        bool keepPill = themeSection?.KeepPill ?? true;
        double ScaleRadius(double baseDip) => Math.Round(baseDip * scale, 1, MidpointRounding.AwayFromZero);

        return new ShapeTokens(
            Scale: scale,
            MicroDip: ScaleRadius(builtIn.MicroDip),
            ControlDip: ScaleRadius(builtIn.ControlDip),
            CardDip: ScaleRadius(builtIn.CardDip),
            OverlayDip: ScaleRadius(builtIn.OverlayDip),
            PillDip: keepPill ? builtIn.PillDip : ScaleRadius(builtIn.ControlDip));
    }

    private static LayoutTokens ResolveLayout(
        LayoutTokens builtIn,
        ThemeDensitySection? themeSection,
        PersonalDesignOverrides personal)
    {
        DensityPreset preset = personal.DensityPreset ?? themeSection?.Preset ?? builtIn.Preset;
        double? explicitScale = personal.DensityScale ?? (personal.DensityPreset == null ? themeSection?.Scale : null);
        double scale = Clamp(explicitScale ?? PresetScale(preset));
        // The preset already selects the row height. Only an explicit scale adjusts that height again.
        double heightScale = Clamp(explicitScale ?? builtIn.DensityScale);
        double ScaleSpace(double value) => LayoutTokens.ScaleSpace(value, scale);
        double ScaleTarget(double value) => LayoutTokens.ScaleTarget(value, heightScale);
        static double Clamp(double value) => Math.Clamp(value, DesignTokenBounds.DensityScaleMin, DesignTokenBounds.DensityScaleMax);

        // Fixed band heights (title bar 40, footer 40, status bar 24) are never density-scaled.
        return builtIn with
        {
            DensityScale = scale,
            HeightScale = heightScale,
            Preset = preset,
            SpaceIconText = ScaleSpace(builtIn.SpaceIconText),
            SpaceControlGap = ScaleSpace(builtIn.SpaceControlGap),
            SpaceToolbarGap = ScaleSpace(builtIn.SpaceToolbarGap),
            SpaceGroupGap = ScaleSpace(builtIn.SpaceGroupGap),
            SpaceSectionGap = ScaleSpace(builtIn.SpaceSectionGap),
            SpacePageInset = ScaleSpace(builtIn.SpacePageInset),
            ControlHeightCompact = ScaleTarget(builtIn.ControlHeightCompact),
            ControlHeightNormal = ScaleTarget(builtIn.ControlHeightNormal),
            RowHeightCompact = ScaleTarget(builtIn.RowHeightCompact),
            RowHeightNormal = ScaleTarget(builtIn.RowHeightNormal),
            RowHeightComfortable = ScaleTarget(builtIn.RowHeightComfortable),
            MediaGridGap = ScaleSpace(builtIn.MediaGridGap),
        };
    }

    private static double PresetScale(DensityPreset preset) => preset switch
    {
        DensityPreset.Compact => 0.85,
        DensityPreset.Comfortable => 1.15,
        _ => 1.0,
    };

    private static AccentRoleTokens ResolveAccentRole(AccentRoleTokens builtIn, ThemeComponentSection? components)
    {
        if (components == null) return builtIn;
        return new AccentRoleTokens(
            SelectionTintOpacity: Math.Clamp(components.SelectionTintOpacity ?? builtIn.SelectionTintOpacity,
                DesignTokenBounds.SelectionTintOpacityMin, DesignTokenBounds.SelectionTintOpacityMax),
            SelectionBarWidthDip: Math.Clamp(components.SelectionBarWidthDip ?? builtIn.SelectionBarWidthDip, 1.0, 4.0),
            FocusRingWidthDip: Math.Clamp(components.FocusRingWidthDip ?? builtIn.FocusRingWidthDip, 1.0, 4.0));
    }

    internal static void CheckElevationTextContrast(ElevationTokens elevation, ICollection<ThemeTokenDiagnostic> diagnostics,
        bool checkTertiary = false)
    {
        string primaryHex = ThemePalette.Hex(elevation.TextPrimary);
        string secondaryHex = ThemePalette.Hex(elevation.TextSecondary);
        foreach (ElevationLevel level in Enum.GetValues<ElevationLevel>())
        {
            string surfaceHex = ThemePalette.Hex(elevation.FillOf(level));
            string surfacePath = "elevation." + level.ToString().ToLowerInvariant();
            VerifyPair("elevation.text.primary", primaryHex, surfacePath, surfaceHex, diagnostics);
            VerifyPair("elevation.text.secondary", secondaryHex, surfacePath, surfaceHex, diagnostics);
            if (checkTertiary)
                VerifyPair("elevation.text.tertiary", ThemePalette.Hex(elevation.TextTertiary), surfacePath, surfaceHex, diagnostics);
        }
    }

    private static void VerifyPair(
        string fgPath,
        string fgHex,
        string bgPath,
        string bgHex,
        ICollection<ThemeTokenDiagnostic> diagnostics)
    {
        double ratio = ContrastRules.Contrast(fgHex, bgHex);
        if (ratio >= ContrastGate.TextMinimum) return;
        diagnostics.Add(new ThemeTokenDiagnostic(
            ThemeTokenDiagnosticSeverity.Error,
            fgPath,
            ThemeTokenDiagnosticCode.InsufficientContrast,
            string.Create(CultureInfo.InvariantCulture,
                $"{fgPath} on {bgPath} has contrast {ratio:0.00}:1 (minimum {ContrastGate.TextMinimum:0.0}:1).")));
    }

    internal static ThemeColorOverrides ColorOverrides(ThemeTokenDocument document)
    {
        static IEnumerable<KeyValuePair<string, string?>>? Seeds(ThemeVariantLayer? layer) =>
            layer?.Colors.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value));
        return ThemeColorOverrides.Create(Seeds(document.VariantOrNull(ThemeTokenTheme.Light)),
            Seeds(document.VariantOrNull(ThemeTokenTheme.Dark)));
    }

    private static ThemeColorOverrides BuildColorOverrides(ThemeTokenTheme theme, ThemeVariantLayer? layer)
    {
        if (layer == null || layer.Colors.Count == 0) return ThemeColorOverrides.Empty;
        var pairs = layer.Colors.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value));
        return theme == ThemeTokenTheme.Light
            ? ThemeColorOverrides.Create(light: pairs, dark: null)
            : ThemeColorOverrides.Create(light: null, dark: pairs);
    }
}
