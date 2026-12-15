using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Semantic elevation steps from the UIX-10 design direction (E0..E5).
/// In Dark mode depth is carried by surface luminance; shadows exist only on own overlay/modal surfaces (E4 and E5).
/// </summary>
public enum ElevationLevel
{
    /// <summary>Canvas behind images and viewer surfaces (no shadow, not material-capable).</summary>
    E0 = 0,
    /// <summary>Main content surface: lists, grids, pages (no shadow, not material-capable).</summary>
    E1 = 1,
    /// <summary>Chrome surface: title bar, docks, sidebars (material-capable; opaque fallback equals E2 fill).</summary>
    E2 = 2,
    /// <summary>Elevated in-page surface: cards, inputs, sticky headers (no shadow, not material-capable).</summary>
    E3 = 3,
    /// <summary>Overlay surface: menus, popups, tooltips (own shadow + 1-px contour; never on list rows or in-window scroll overlays).</summary>
    E4 = 4,
    /// <summary>Modal surface: dialog windows (own shadow + 45% scrim).</summary>
    E5 = 5,
}

/// <summary>Elevation shadow profile for own E4/E5 surfaces (Flat / Subtle 50% / Standard).</summary>
public enum ElevationProfile
{
    /// <summary>No drop shadows on any surface (also forced by system high-contrast mode).</summary>
    Flat = 0,
    /// <summary>Half blur, half vertical offset and half alpha on E4/E5 surfaces.</summary>
    Subtle = 1,
    /// <summary>Built-in design-direction shadows on E4 (0/8/24) and E5 (0/16/48).</summary>
    Standard = 2,
}

/// <summary>Typography roles of the UIX-10 type scale (Inter; regular 400 and strong 600; tabular figures).</summary>
public enum TypographyRole
{
    /// <summary>11 / 14 DIP, weight 400 (meters, badges; smallest size).</summary>
    Caption = 0,
    /// <summary>12 / 16 DIP, weight 400 (secondary text, metadata).</summary>
    Small = 1,
    /// <summary>13 / 18 DIP, weight 400 (default body text).</summary>
    Body = 2,
    /// <summary>13 / 18 DIP, weight 600 (active entry, emphasized values).</summary>
    BodyStrong = 3,
    /// <summary>15 / 20 DIP, weight 600 (panel, card and dialog titles).</summary>
    Subtitle = 4,
    /// <summary>18 / 24 DIP, weight 600 (page title in the toolbar).</summary>
    Title = 5,
    /// <summary>24 / 32 DIP, weight 600 (empty states and first-run only).</summary>
    Display = 6,
}

/// <summary>Named motion duration roles (absolute ceiling 300 ms; <c>MotionPolicy.IsOff</c> always wins).</summary>
public enum MotionRole
{
    /// <summary>0 ms: selection, list hover and recycled virtualized items.</summary>
    Instant = 0,
    /// <summary>80 ms: hover and press feedback on non-virtualized controls.</summary>
    Fast = 1,
    /// <summary>150 ms: reveals, popups and tab switches.</summary>
    Normal = 2,
    /// <summary>240 ms: dock, panel and toast entry (capped at 300 ms when scaled).</summary>
    Slow = 3,
}

/// <summary>Allowlisted non-spring motion easing presets (all control points stay inside [0, 1] without overshoot).</summary>
public enum MotionEasingPreset
{
    /// <summary>Design-direction entry curve: cubic-bezier(0.2, 0, 0, 1).</summary>
    Standard = 0,
    /// <summary>Decelerating cubic-out curve: cubic-bezier(0.33, 1, 0.68, 1).</summary>
    CubicOut = 1,
    /// <summary>Linear curve: cubic-bezier(0, 0, 1, 1).</summary>
    Linear = 2,
}

/// <summary>Density presets mapped to the 28 / 32 / 40 DIP row height ladder.</summary>
public enum DensityPreset
{
    Compact = 0,
    Normal = 1,
    Comfortable = 2,
}

/// <summary>
/// Version constants and immutable bounds for the UIX-10 versioned design token contract (format <c>meowchan-theme</c> v2,
/// token catalog v1). Format version, token catalog version, package version and local profile GUID are strictly separated.
/// </summary>
internal static class DesignTokenContract
{
    internal const string FormatName = "meowchan-theme";
    internal const int FormatVersionV1 = 1;
    internal const int FormatVersionV2 = 2;
    internal const int TokenCatalogVersion = 1;
    internal const int MinimumTokenCatalogVersion = 1;
    internal const string MinimumSupportedAppVersion = "1.2.0";

    /// <summary>Immutable outer window corner radius (DIP). Outer window shape, title bar and caption buttons belong to <see cref="WindowChrome"/>, never to themes.</summary>
    internal const double OuterWindowCornerRadiusDip = 0;

    /// <summary>Hairlines are always 1 physical pixel across DPI scales (100%, 125%, 150%, 200%).</summary>
    internal const double HairlinePhysicalPixels = 1;

    /// <summary>Computes the DIP thickness for a 1-physical-pixel hairline at the given display scaling factor.</summary>
    internal static double PhysicalHairlineDip(double renderScaling) =>
        double.IsFinite(renderScaling) && renderScaling > 0 ? HairlinePhysicalPixels / renderScaling : HairlinePhysicalPixels;

    /// <summary>Inner corner radius inside a padded container: outer minus inset, never negative.</summary>
    internal static double NestedRadius(double outerRadiusDip, double insetDip)
    {
        if (!double.IsFinite(outerRadiusDip) || !double.IsFinite(insetDip)) return 0;
        return Math.Max(0, outerRadiusDip - Math.Max(0, insetDip));
    }

    /// <summary>Clamps an inner corner radius to at most half the element height so circles/pills never distort.</summary>
    internal static double ClampToHalfHeight(double radiusDip, double elementHeightDip)
    {
        if (!double.IsFinite(radiusDip) || radiusDip <= 0) return 0;
        if (!double.IsFinite(elementHeightDip) || elementHeightDip <= 0) return radiusDip;
        return Math.Min(radiusDip, elementHeightDip / 2d);
    }

    /// <summary>Derives both halves of a split button from a single control radius.</summary>
    internal static (CornerRadius Start, CornerRadius End) SplitCorners(double radiusDip)
    {
        double r = double.IsFinite(radiusDip) && radiusDip > 0 ? radiusDip : 0;
        return (new CornerRadius(r, 0, 0, r), new CornerRadius(0, r, r, 0));
    }
}

/// <summary>
/// Product bounds (Default / Min / Max) for v2 theme token scaling and document loading, shared by schema validation,
/// resolver clamping, settings limits and tests.
/// </summary>
internal static class DesignTokenBounds
{
    internal const double ShapeScaleDefault = 1.0, ShapeScaleMin = 0.0, ShapeScaleMax = 1.5;
    internal const double DensityScaleDefault = 1.0, DensityScaleMin = 0.80, DensityScaleMax = 1.25;
    internal const double TypeThemeScaleDefault = 1.0, TypeThemeScaleMin = 0.9, TypeThemeScaleMax = 1.3;
    internal const double TypePersonalScaleDefault = 1.0, TypePersonalScaleMin = 0.9, TypePersonalScaleMax = 1.5;
    internal const double MotionScaleDefault = 1.0, MotionScaleMin = 0.0, MotionScaleMax = 1.5;
    internal const int MotionMaxDurationMs = 300;
    internal const double MotionExitFactorDefault = 0.7;
    // A theme's surface.tintHint is optional: absent means "no preference", 1.0 means "fully opaque".
    internal const double SurfaceTintHintMin = 0.72, SurfaceTintHintMax = 1.0;
    internal const double MinimumHitTargetDip = 28;
    internal const double LineSubtleOpacity = 0.08;
    internal const double LineStrongOpacity = 0.14;
    internal const double ScrimOpacity = 0.45;
    internal const double SelectionTintOpacityDefault = 0.18, SelectionTintOpacityMin = 0.16, SelectionTintOpacityMax = 0.20;
    internal const double SelectionBarWidthDip = 3;
    internal const double FocusRingWidthDip = 2;

    // Bounds available to callers of the v2 document reader.
    internal const int ThemeFileLimitKiBDefault = 64;
    internal const int ThemeFileLimitKiBMinimum = 16;
    internal const int ThemeFileLimitKiBMaximum = 256;

    internal const int ThemeTokenMaxEntriesDefault = 256;
    internal const int ThemeTokenMaxEntriesMinimum = 64;
    internal const int ThemeTokenMaxEntriesMaximum = 1024;

    // Structural parser guards (fixed technical ceilings).
    internal const int MaxJsonDepth = 8;
    internal const int MaxAliasDepth = 2;
    internal const int MaxMetadataLength = 128;
    internal const int MaxPackageIdLength = 80;
    internal const int MaxVersionLength = 32;
}

/// <summary>
/// Stable Avalonia resource keys of token catalog v1 (<c>tokens: 1</c>). Every key defined here exists in
/// <c>Desktop/Theming/DesignTokens.axaml</c> and is republished atomically by <see cref="ThemeRuntimeHost"/>.
/// Sibling UIX and theming packages read these constants instead of duplicating key strings.
/// </summary>
internal static class DesignTokenKeys
{
    internal const string CatalogVersion = "Workspace.Tokens.CatalogVersion";

    // Theme-variant elevation, shadow, scrim, text hierarchy and hairline keys.
    internal const string ElevationE0 = "Workspace.Elevation.E0";
    internal const string ElevationE1 = "Workspace.Elevation.E1";
    internal const string ElevationE2 = "Workspace.Elevation.E2";
    internal const string ElevationE2MaterialFallback = "Workspace.Elevation.E2.MaterialFallback";
    internal const string ElevationE3 = "Workspace.Elevation.E3";
    internal const string ElevationE4 = "Workspace.Elevation.E4";
    internal const string ElevationE5 = "Workspace.Elevation.E5";
    internal const string ElevationE4Shadow = "Workspace.Elevation.E4.Shadow";
    internal const string ElevationE5Shadow = "Workspace.Elevation.E5.Shadow";
    internal const string ElevationE5Scrim = "Workspace.Elevation.E5.Scrim";
    internal const string ElevationE4Contour = "Workspace.Elevation.E4.Contour";
    internal const string TextPrimary = "Workspace.TextRole.Primary";
    internal const string TextSecondary = "Workspace.TextRole.Secondary";
    internal const string TextTertiary = "Workspace.TextRole.Tertiary";
    internal const string LineSubtle = "Workspace.Line.Subtle";
    internal const string LineStrong = "Workspace.Line.Strong";

    // Theme-neutral elevation and hairline metrics.
    internal const string LineSubtleOpacity = "Workspace.Elevation.LineSubtleOpacity";
    internal const string LineStrongOpacity = "Workspace.Elevation.LineStrongOpacity";
    internal const string HairlinePhysicalPx = "Workspace.Elevation.HairlinePhysicalPx";

    // Theme-neutral typography role keys.
    internal const string TypeScale = "Workspace.Type.Scale";
    internal const string TypeCaptionSize = "Workspace.Type.Caption.Size";
    internal const string TypeCaptionLineHeight = "Workspace.Type.Caption.LineHeight";
    internal const string TypeCaptionWeight = "Workspace.Type.Caption.Weight";
    internal const string TypeSmallSize = "Workspace.Type.Small.Size";
    internal const string TypeSmallLineHeight = "Workspace.Type.Small.LineHeight";
    internal const string TypeSmallWeight = "Workspace.Type.Small.Weight";
    internal const string TypeBodySize = "Workspace.Type.Body.Size";
    internal const string TypeBodyLineHeight = "Workspace.Type.Body.LineHeight";
    internal const string TypeBodyWeight = "Workspace.Type.Body.Weight";
    internal const string TypeBodyStrongSize = "Workspace.Type.BodyStrong.Size";
    internal const string TypeBodyStrongLineHeight = "Workspace.Type.BodyStrong.LineHeight";
    internal const string TypeBodyStrongWeight = "Workspace.Type.BodyStrong.Weight";
    internal const string TypeSubtitleSize = "Workspace.Type.Subtitle.Size";
    internal const string TypeSubtitleLineHeight = "Workspace.Type.Subtitle.LineHeight";
    internal const string TypeSubtitleWeight = "Workspace.Type.Subtitle.Weight";
    internal const string TypeTitleSize = "Workspace.Type.Title.Size";
    internal const string TypeTitleLineHeight = "Workspace.Type.Title.LineHeight";
    internal const string TypeTitleWeight = "Workspace.Type.Title.Weight";
    internal const string TypeDisplaySize = "Workspace.Type.Display.Size";
    internal const string TypeDisplayLineHeight = "Workspace.Type.Display.LineHeight";
    internal const string TypeDisplayWeight = "Workspace.Type.Display.Weight";
    internal const string TypeTabularFeatures = "Workspace.Type.FontFeatures.Tabular";
    internal const string TypeTabularFontFeatures = "Workspace.Type.TabularFontFeatures";

    // Theme-neutral motion keys.
    internal const string MotionScale = "Workspace.Motion.Scale";
    internal const string MotionInstantMs = "Workspace.Motion.InstantMs";
    internal const string MotionFastMs = "Workspace.Motion.FastMs";
    internal const string MotionNormalMs = "Workspace.Motion.NormalMs";
    internal const string MotionSlowMs = "Workspace.Motion.SlowMs";
    internal const string MotionMaxMs = "Workspace.Motion.MaxMs";
    internal const string MotionExitFactor = "Workspace.Motion.ExitFactor";
    internal const string MotionDockShiftDip = "Workspace.Motion.DockShiftDip";
    internal const string MotionEasingEnter = "Workspace.Motion.Easing.Enter";
    internal const string MotionEnterEasing = "Workspace.Motion.EnterEasing";
    internal const string MotionFastDuration = "Workspace.Motion.FastDuration";
    internal const string MotionNormalDuration = "Workspace.Motion.NormalDuration";
    internal const string MotionSlowDuration = "Workspace.Motion.SlowDuration";
    internal const string MotionFastExitDuration = "Workspace.Motion.FastExitDuration";
    internal const string MotionNormalExitDuration = "Workspace.Motion.NormalExitDuration";
    internal const string MotionSlowExitDuration = "Workspace.Motion.SlowExitDuration";
    internal const string MotionBrushTransitions = "Workspace.Motion.BrushTransitions";
    internal const string MotionChipTransitions = "Workspace.Motion.ChipTransitions";
    internal const string MotionFastOpacity = "Workspace.Motion.FastOpacity";
    internal const string MotionNormalOpacity = "Workspace.Motion.NormalOpacity";

    // Theme-neutral inner shape radius keys (outer and bands are always 0 DIP).
    internal const string ShapeScale = "Workspace.Shape.Scale";
    internal const string ShapeRadiusOuter = "Workspace.Shape.Radius.Outer";
    internal const string ShapeRadiusBand = "Workspace.Shape.Radius.Band";
    internal const string ShapeRadiusMicro = "Workspace.Shape.Radius.Micro";
    internal const string ShapeRadiusControl = "Workspace.Shape.Radius.Control";
    internal const string ShapeRadiusCard = "Workspace.Shape.Radius.Card";
    internal const string ShapeRadiusOverlay = "Workspace.Shape.Radius.Overlay";
    internal const string ShapeRadiusPill = "Workspace.Shape.Radius.Pill";

    // Edge-flush and split radius roles derived from the shape scale (P6); written by DesignTokenRuntime, never by a theme file.
    internal const string ShapeRadiusControlTop = "Workspace.Shape.Radius.ControlTop";
    internal const string ShapeRadiusControlBottom = "Workspace.Shape.Radius.ControlBottom";
    internal const string ShapeRadiusControlStart = "Workspace.Shape.Radius.ControlStart";
    internal const string ShapeRadiusControlEnd = "Workspace.Shape.Radius.ControlEnd";
    internal const string ShapeRadiusPillStart = "Workspace.Shape.Radius.PillStart";
    internal const string ShapeRadiusPillEnd = "Workspace.Shape.Radius.PillEnd";

    // Theme-neutral layout, density, row height and fixed band keys.
    internal const string LayoutDensityScale = "Workspace.Layout.DensityScale";
    internal const string LayoutSpaceIconText = "Workspace.Layout.Space.IconText";
    internal const string LayoutSpaceControlGap = "Workspace.Layout.Space.ControlGap";
    internal const string LayoutSpaceToolbarGap = "Workspace.Layout.Space.ToolbarGap";
    internal const string LayoutSpaceGroupGap = "Workspace.Layout.Space.GroupGap";
    internal const string LayoutSpaceSectionGap = "Workspace.Layout.Space.SectionGap";
    internal const string LayoutSpacePageInset = "Workspace.Layout.Space.PageInset";
    internal const string LayoutControlHeightCompact = "Workspace.Layout.ControlHeight.Compact";
    internal const string LayoutControlHeightActive = "Workspace.Layout.ControlHeight.Active";
    internal const string LayoutRowHeightActive = "Workspace.Layout.RowHeight.Active";
    internal const string LayoutControlHeightNormal = "Workspace.Layout.ControlHeight.Normal";
    internal const string LayoutRowHeightCompact = "Workspace.Layout.RowHeight.Compact";
    internal const string LayoutRowHeightNormal = "Workspace.Layout.RowHeight.Normal";
    internal const string LayoutRowHeightComfortable = "Workspace.Layout.RowHeight.Comfortable";
    internal const string LayoutBandTitleBar = "Workspace.Layout.Band.TitleBar";
    internal const string LayoutBandFooter = "Workspace.Layout.Band.Footer";
    internal const string LayoutBandStatusBar = "Workspace.Layout.Band.StatusBar";
    internal const string LayoutMediaGridGap = "Workspace.Layout.MediaGrid.Gap";

    // Theme-neutral accent role metric keys.
    internal const string AccentSelectionTintOpacity = "Workspace.AccentRole.SelectionTintOpacity";
    internal const string AccentSelectionBarWidth = "Workspace.AccentRole.SelectionBarWidth";
    internal const string AccentSelectionBarLeft = "Workspace.Accent.SelectionBar.LeftThickness";
    internal const string AccentSelectionBarTop = "Workspace.Accent.SelectionBar.TopThickness";
    internal const string AccentSelectionBarRight = "Workspace.Accent.SelectionBar.RightThickness";
    internal const string AccentSelectionBarSegment = "Workspace.Accent.SelectionBar.SegmentThickness";
    internal const string AccentSelectionBarBottom = "Workspace.Accent.SelectionBar.BottomThickness";
    internal const string AccentSelectionBarCard = "Workspace.Accent.SelectionBar.CardThickness";
    internal const string AccentFocusRingWidth = "Workspace.AccentRole.FocusRingWidth";

    internal const string MediaTileHoverTint = "Workspace.Media.TileHoverTint";
    internal const string MediaBadgeSize = "Workspace.Media.BadgeSize";
    internal const string MediaBadgeInset = "Workspace.Media.BadgeInset";
    internal const string MediaBadgeIconSize = "Workspace.Media.BadgeIconSize";
    internal const string MediaFilmstripDimOpacity = "Workspace.Media.FilmstripDimOpacity";
    internal const string DropZoneIdleOpacity = "Workspace.DropZone.IdleOpacity";
    internal const string ViewerBackdropSmallStageFactor = "Workspace.ViewerBackdrop.SmallStageFactor";
    internal const string ViewerBackdropSmallStageMaxWidth = "Workspace.ViewerBackdrop.SmallStageMaxWidth";

    internal static string ForElevation(ElevationLevel level) => level switch
    {
        ElevationLevel.E0 => ElevationE0,
        ElevationLevel.E1 => ElevationE1,
        ElevationLevel.E2 => ElevationE2,
        ElevationLevel.E3 => ElevationE3,
        ElevationLevel.E4 => ElevationE4,
        ElevationLevel.E5 => ElevationE5,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };

    internal static (string Size, string LineHeight, string Weight) ForTypography(TypographyRole role) => role switch
    {
        TypographyRole.Caption => (TypeCaptionSize, TypeCaptionLineHeight, TypeCaptionWeight),
        TypographyRole.Small => (TypeSmallSize, TypeSmallLineHeight, TypeSmallWeight),
        TypographyRole.Body => (TypeBodySize, TypeBodyLineHeight, TypeBodyWeight),
        TypographyRole.BodyStrong => (TypeBodyStrongSize, TypeBodyStrongLineHeight, TypeBodyStrongWeight),
        TypographyRole.Subtitle => (TypeSubtitleSize, TypeSubtitleLineHeight, TypeSubtitleWeight),
        TypographyRole.Title => (TypeTitleSize, TypeTitleLineHeight, TypeTitleWeight),
        TypographyRole.Display => (TypeDisplaySize, TypeDisplayLineHeight, TypeDisplayWeight),
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null)
    };

    internal static FrozenSet<string> ThemeVariantKeys { get; } = new[]
    {
        ElevationE0, ElevationE1, ElevationE2, ElevationE2MaterialFallback, ElevationE3, ElevationE4, ElevationE5,
        ElevationE4Shadow, ElevationE5Shadow, ElevationE5Scrim, ElevationE4Contour,
        TextPrimary, TextSecondary, TextTertiary, LineSubtle, LineStrong
    }.ToFrozenSet(StringComparer.Ordinal);

    internal const string ReaderCardPadding = "Workspace.Reader.CardPadding";
    internal const string ReaderSelectedCardPadding = "Workspace.Reader.SelectedCardPadding";
    internal const string ReaderFocusedCardPadding = "Workspace.Reader.FocusedCardPadding";

    internal static FrozenSet<string> SharedKeys { get; } = new[]
    {
        CatalogVersion, ReaderCardPadding, ReaderSelectedCardPadding, ReaderFocusedCardPadding,
        LineSubtleOpacity, LineStrongOpacity, HairlinePhysicalPx,
        TypeScale,
        TypeCaptionSize, TypeCaptionLineHeight, TypeCaptionWeight,
        TypeSmallSize, TypeSmallLineHeight, TypeSmallWeight,
        TypeBodySize, TypeBodyLineHeight, TypeBodyWeight,
        TypeBodyStrongSize, TypeBodyStrongLineHeight, TypeBodyStrongWeight,
        TypeSubtitleSize, TypeSubtitleLineHeight, TypeSubtitleWeight,
        TypeTitleSize, TypeTitleLineHeight, TypeTitleWeight,
        TypeDisplaySize, TypeDisplayLineHeight, TypeDisplayWeight,
        TypeTabularFeatures,
        MotionScale, MotionInstantMs, MotionFastMs, MotionNormalMs, MotionSlowMs, MotionMaxMs,
        MotionExitFactor, MotionDockShiftDip, MotionEasingEnter,
        ShapeScale, ShapeRadiusOuter, ShapeRadiusBand, ShapeRadiusMicro, ShapeRadiusControl,
        ShapeRadiusCard, ShapeRadiusOverlay, ShapeRadiusPill,
        LayoutDensityScale, LayoutSpaceIconText, LayoutSpaceControlGap, LayoutSpaceToolbarGap,
        LayoutSpaceGroupGap, LayoutSpaceSectionGap, LayoutSpacePageInset,
        LayoutControlHeightCompact, LayoutControlHeightNormal, LayoutControlHeightActive, LayoutRowHeightActive,
        LayoutRowHeightCompact, LayoutRowHeightNormal, LayoutRowHeightComfortable,
        LayoutBandTitleBar, LayoutBandFooter, LayoutBandStatusBar, LayoutMediaGridGap,
        AccentSelectionTintOpacity, AccentSelectionBarWidth, AccentFocusRingWidth,
        AccentSelectionBarLeft, AccentSelectionBarTop, AccentSelectionBarRight, AccentSelectionBarBottom, AccentSelectionBarSegment, AccentSelectionBarCard,
        MediaTileHoverTint, MediaBadgeSize, MediaBadgeInset, MediaBadgeIconSize, MediaFilmstripDimOpacity, DropZoneIdleOpacity, ViewerBackdropSmallStageFactor, ViewerBackdropSmallStageMaxWidth
    }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>Parsed elevation shadow specification (pure data, scaled deterministically for Flat / Subtle / Standard profiles).</summary>
internal sealed record ElevationShadowSpec(double OffsetX, double OffsetY, double Blur, double Spread, Color Color)
{
    internal static ElevationShadowSpec Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 5)
            throw new FormatException("Expected five shadow fields: offsetX offsetY blur spread #AARRGGBB.");
        return new(
            double.Parse(parts[0], CultureInfo.InvariantCulture),
            double.Parse(parts[1], CultureInfo.InvariantCulture),
            double.Parse(parts[2], CultureInfo.InvariantCulture),
            double.Parse(parts[3], CultureInfo.InvariantCulture),
            ThemeCustomization.ParseHex(parts[4]));
    }

    internal BoxShadows Resolve(ElevationProfile profile) => profile switch
    {
        ElevationProfile.Flat => default,
        ElevationProfile.Subtle => Scale(0.5).ToBoxShadows(),
        ElevationProfile.Standard => ToBoxShadows(),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null)
    };

    internal ElevationShadowSpec Scale(double factor)
    {
        byte alpha = (byte)Math.Clamp(Math.Round(Color.A * factor, MidpointRounding.AwayFromZero), 0, 255);
        return new(
            Math.Round(OffsetX * factor, 2),
            Math.Round(OffsetY * factor, 2),
            Math.Round(Blur * factor, 2),
            Math.Round(Spread * factor, 2),
            ThemePalette.WithAlpha(Color, alpha));
    }

    internal string Format() => string.Create(CultureInfo.InvariantCulture,
        $"{OffsetX:0.##} {OffsetY:0.##} {Blur:0.##} {Spread:0.##} {ThemePalette.Hex(Color)}");

    internal BoxShadows ToBoxShadows() => BoxShadows.Parse(Format());
}

/// <summary>Resolved tokens for one elevation level (E0..E5), including surface capability invariants.</summary>
internal sealed record ElevationSurfaceTokens(
    ElevationLevel Level,
    Color Fill,
    bool MaterialCapable,
    bool ShadowAllowed,
    BoxShadows Shadow,
    Color? Contour,
    Color? Scrim,
    Color MaterialFallback);

/// <summary>Resolved elevation ladder (E0..E5), text hierarchy, hairline colors and active shadow profile.</summary>
internal sealed record ElevationTokens(
    ThemeTokenTheme Theme,
    ElevationProfile Profile,
    Color E0,
    Color E1,
    Color E2,
    Color E3,
    Color E4,
    Color E5,
    ElevationShadowSpec E4ShadowSpec,
    ElevationShadowSpec E5ShadowSpec,
    BoxShadows E4Shadow,
    BoxShadows E5Shadow,
    Color E5Scrim,
    Color E4Contour,
    Color TextPrimary,
    Color TextSecondary,
    Color TextTertiary,
    Color LineSubtle,
    Color LineStrong,
    double? SurfaceTintHint)
{
    /// <summary>Opaque fallback of E2 is always identical to the E2 surface color so the hierarchy stays stable without OS material.</summary>
    internal Color E2MaterialFallback => E2;

    internal Color FillOf(ElevationLevel level) => level switch
    {
        ElevationLevel.E0 => E0,
        ElevationLevel.E1 => E1,
        ElevationLevel.E2 => E2,
        ElevationLevel.E3 => E3,
        ElevationLevel.E4 => E4,
        ElevationLevel.E5 => E5,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };

    /// <summary>Returns the resolved surface descriptor with D6 shadow and E2 material invariants enforced.</summary>
    internal ElevationSurfaceTokens Surface(ElevationLevel level) => level switch
    {
        ElevationLevel.E0 => new(level, E0, MaterialCapable: false, ShadowAllowed: false, default, null, null, E0),
        ElevationLevel.E1 => new(level, E1, MaterialCapable: false, ShadowAllowed: false, default, null, null, E1),
        ElevationLevel.E2 => new(level, E2, MaterialCapable: true, ShadowAllowed: false, default, null, null, E2MaterialFallback),
        ElevationLevel.E3 => new(level, E3, MaterialCapable: false, ShadowAllowed: false, default, null, null, E3),
        ElevationLevel.E4 => new(level, E4, MaterialCapable: false, ShadowAllowed: true, E4Shadow, E4Contour, null, E4),
        ElevationLevel.E5 => new(level, E5, MaterialCapable: false, ShadowAllowed: true, E5Shadow, E4Contour, E5Scrim, E5),
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };

    /// <summary>Derives subtle (8%) and strong (14%) hairline colors from the active primary text color.</summary>
    internal static (Color Subtle, Color Strong) DeriveHairlines(Color primaryText)
    {
        byte subtleAlpha = (byte)Math.Round(DesignTokenBounds.LineSubtleOpacity * byte.MaxValue, MidpointRounding.AwayFromZero);
        byte strongAlpha = (byte)Math.Round(DesignTokenBounds.LineStrongOpacity * byte.MaxValue, MidpointRounding.AwayFromZero);
        return (ThemePalette.WithAlpha(primaryText, subtleAlpha), ThemePalette.WithAlpha(primaryText, strongAlpha));
    }
}

/// <summary>Resolved metrics for one typography role.</summary>
internal sealed record TypographyRoleTokens(
    TypographyRole Role,
    double SizeDip,
    double LineHeightDip,
    FontWeight Weight,
    bool TabularFigures,
    bool ItalicAllowed)
{
    /// <summary>
    /// Maps a role's weight when a custom theme font only supplies Regular (400) and SemiBold (600):
    /// 400 stays 400, 600 stays 600, and a Medium (500) role falls back to 600 if strong weight is requested or 400 otherwise.
    /// Bold (700) is never produced by the contract.
    /// </summary>
    internal FontWeight ResolveWeight(bool fontSupportsMedium, bool preferStrongForMedium = true) => Weight switch
    {
        FontWeight.Normal => FontWeight.Normal,
        FontWeight.SemiBold => FontWeight.SemiBold,
        FontWeight.Medium => fontSupportsMedium ? FontWeight.Medium : (preferStrongForMedium ? FontWeight.SemiBold : FontWeight.Normal),
        _ => FontWeight.Normal
    };
}

/// <summary>Resolved typography scale across all seven roles, with separate theme and personal scale factors, font families and reader typography.</summary>
internal sealed record TypographyTokens(
    double ThemeScale,
    double PersonalScale,
    double EffectiveScale,
    TypographyRoleTokens Caption,
    TypographyRoleTokens Small,
    TypographyRoleTokens Body,
    TypographyRoleTokens BodyStrong,
    TypographyRoleTokens Subtitle,
    TypographyRoleTokens Title,
    TypographyRoleTokens Display,
    string TabularFeatures,
    string? UiFontFamily = null,
    string? ReadingFontFamily = null,
    string? MonoFontFamily = null,
    double ReaderFontDip = ThemeCustomization.DefaultReaderFontDip,
    double ReaderLineHeightScale = PersonalAppearance.DefaultReaderLineHeightFactor)
{
    internal string? UiFamilyHead { get; init; }
    internal string? ReadingFamilyHead { get; init; }
    internal string? MonoFamilyHead { get; init; }

    // UIX-04 also uses two sizes between the catalog roles and compact lines in the fixed title band.
    internal double SectionDip => ScaleDip(14);
    internal double HeaderMetricTitleDip => ScaleDip(10);
    internal double HeaderCompactLineHeightDip => Small.SizeDip;

    internal double ScaleDip(double dip) => ScaleDip(dip, EffectiveScale);

    internal static double ScaleDip(double dip, double scale) => Math.Round(dip * scale, 1, MidpointRounding.AwayFromZero);

    internal TypographyRoleTokens For(TypographyRole role) => role switch
    {
        TypographyRole.Caption => Caption,
        TypographyRole.Small => Small,
        TypographyRole.Body => Body,
        TypographyRole.BodyStrong => BodyStrong,
        TypographyRole.Subtitle => Subtitle,
        TypographyRole.Title => Title,
        TypographyRole.Display => Display,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null)
    };

    internal IEnumerable<TypographyRoleTokens> AllRoles()
    {
        yield return Caption;
        yield return Small;
        yield return Body;
        yield return BodyStrong;
        yield return Subtitle;
        yield return Title;
        yield return Display;
    }
}

/// <summary>Non-spring cubic-bezier easing curve (all y-control points bounded to [0, 1]).</summary>
internal sealed record MotionEasingCurve(
    MotionEasingPreset Preset,
    string Name,
    string CssCubicBezier,
    string AvaloniaSpline,
    double X1,
    double Y1,
    double X2,
    double Y2)
{
    internal static MotionEasingCurve Standard { get; } = new(
        MotionEasingPreset.Standard, "standard", "cubic-bezier(0.2, 0, 0, 1)", "0.2, 0, 0, 1", 0.2, 0.0, 0.0, 1.0);

    internal static MotionEasingCurve CubicOut { get; } = new(
        MotionEasingPreset.CubicOut, "cubicOut", "cubic-bezier(0.33, 1, 0.68, 1)", "0.33, 1, 0.68, 1", 0.33, 1.0, 0.68, 1.0);

    internal static MotionEasingCurve Linear { get; } = new(
        MotionEasingPreset.Linear, "linear", "cubic-bezier(0, 0, 1, 1)", "0, 0, 1, 1", 0.0, 0.0, 1.0, 1.0);

    internal static MotionEasingCurve For(MotionEasingPreset preset) => preset switch
    {
        MotionEasingPreset.Standard => Standard,
        MotionEasingPreset.CubicOut => CubicOut,
        MotionEasingPreset.Linear => Linear,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null)
    };

    internal static bool TryParsePreset(string? value, out MotionEasingPreset preset)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "standard":
                preset = MotionEasingPreset.Standard;
                return true;
            case "cubicout" or "cubic-out":
                preset = MotionEasingPreset.CubicOut;
                return true;
            case "linear":
                preset = MotionEasingPreset.Linear;
                return true;
            default:
                preset = MotionEasingPreset.Standard;
                return false;
        }
    }
}

/// <summary>
/// Resolved motion durations and easing rules. Every duration obeys the 300 ms hard cap, exit transitions are ~30% shorter,
/// and <c>motionOff</c> (from <see cref="Motion.MotionPolicy"/>) always forces decorative durations to <see cref="TimeSpan.Zero"/>.
/// </summary>
internal sealed record MotionTokens(
    double Scale,
    MotionEasingCurve Easing,
    int InstantMs,
    int FastMs,
    int NormalMs,
    int SlowMs,
    int MaxMs,
    double ExitFactor,
    double DockShiftDip,
    bool ReducedByPolicy)
{
    internal TimeSpan Instant => TimeSpan.FromMilliseconds(InstantMs);
    internal TimeSpan Fast => TimeSpan.FromMilliseconds(FastMs);
    internal TimeSpan Normal => TimeSpan.FromMilliseconds(NormalMs);
    internal TimeSpan Slow => TimeSpan.FromMilliseconds(SlowMs);
    internal TimeSpan Max => TimeSpan.FromMilliseconds(MaxMs);

    internal int EnterMs(MotionRole role) => role switch
    {
        MotionRole.Instant => InstantMs,
        MotionRole.Fast => FastMs,
        MotionRole.Normal => NormalMs,
        MotionRole.Slow => SlowMs,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null)
    };

    internal int ExitMs(MotionRole role)
    {
        int enter = EnterMs(role);
        if (enter <= 0) return 0;
        return Math.Clamp((int)Math.Round(enter * ExitFactor, MidpointRounding.AwayFromZero), 0, MaxMs);
    }

    internal TimeSpan Enter(MotionRole role) => TimeSpan.FromMilliseconds(EnterMs(role));
    internal TimeSpan Exit(MotionRole role) => TimeSpan.FromMilliseconds(ExitMs(role));

    /// <summary>Effective duration honoring <paramref name="motionOff"/> (policy always beats theme scale).</summary>
    internal TimeSpan Effective(MotionRole role, bool motionOff, bool exit = false)
    {
        if (motionOff || ReducedByPolicy || role == MotionRole.Instant) return TimeSpan.Zero;
        return exit ? Exit(role) : Enter(role);
    }
}

/// <summary>Resolved inner shape radii; outer window and dock/band radii remain fixed at 0 DIP.</summary>
internal sealed record ShapeTokens(
    double Scale,
    double MicroDip,
    double ControlDip,
    double CardDip,
    double OverlayDip,
    double PillDip)
{
    internal double OuterDip => DesignTokenContract.OuterWindowCornerRadiusDip;
    internal double BandDip => DesignTokenContract.OuterWindowCornerRadiusDip;
    internal CornerRadius Outer => new(OuterDip);
    internal CornerRadius Band => new(BandDip);
    internal CornerRadius Micro => new(MicroDip);
    internal CornerRadius Control => new(ControlDip);
    internal CornerRadius Card => new(CardDip);
    internal CornerRadius Overlay => new(OverlayDip);
    internal CornerRadius Pill => new(PillDip);

    /// <summary>Applies half-height capping for an element of height <paramref name="elementHeightDip"/>.</summary>
    internal CornerRadius ForElement(double radiusDip, double elementHeightDip) =>
        new(DesignTokenContract.ClampToHalfHeight(radiusDip, elementHeightDip));

    internal (CornerRadius Start, CornerRadius End) SplitControl => DesignTokenContract.SplitCorners(ControlDip);
}

/// <summary>Resolved spacing, row height, control height and fixed band dimensions.</summary>
internal sealed record LayoutTokens(
    double DensityScale,
    DensityPreset Preset,
    double SpaceIconText,
    double SpaceControlGap,
    double SpaceToolbarGap,
    double SpaceGroupGap,
    double SpaceSectionGap,
    double SpacePageInset,
    double ControlHeightCompact,
    double ControlHeightNormal,
    double RowHeightCompact,
    double RowHeightNormal,
    double RowHeightComfortable,
    double BandTitleBar,
    double BandFooter,
    double BandStatusBar,
    double MediaGridGap)
{
    internal double HeightScale { get; init; } = DesignTokenBounds.DensityScaleDefault;

    internal double ActiveControlHeight => Preset == DensityPreset.Compact ? ControlHeightCompact : ControlHeightNormal;

    internal double ActiveRowHeight => Preset switch
    {
        DensityPreset.Compact => RowHeightCompact,
        DensityPreset.Comfortable => RowHeightComfortable,
        _ => RowHeightNormal
    };

    internal Thickness PageInset => new(SpacePageInset);
    internal Thickness PageHeaderInset => new(SpacePageInset, SpacePageInset, SpacePageInset, 0);
    internal Thickness PageHeadingInset => new(SpacePageInset, SpacePageInset, SpacePageInset, SpaceControlGap);
    internal Thickness SectionInset => new(SpaceGroupGap);
    internal Thickness DialogBodyInset => new(SpaceGroupGap, 0, SpaceGroupGap, SpaceGroupGap);
    internal Thickness DialogHeaderInset => new(SpaceGroupGap, SpaceGroupGap, SpaceGroupGap, SpaceControlGap);
    internal Thickness DialogTopInset => new(0, SpaceGroupGap, 0, 0);
    internal Thickness DialogErrorInset => new(SpaceGroupGap, 0, SpaceGroupGap, SpaceControlGap);
    internal Thickness DialogFooterInset => new(SpaceGroupGap, SpacePageInset);

    internal double TableHeaderHeight(TypographyTokens type) =>
        Math.Max(ActiveControlHeight, Math.Ceiling(type.Small.LineHeightDip + 2 * Inset(4) + 1));

    internal Thickness TableHeadingInset(TypographyTokens type)
    {
        double room = (TableHeaderHeight(type) - type.Small.LineHeightDip - 1) / 2;
        return new Thickness(SpacePageInset, Math.Min(Inset(7), room));
    }

    internal double TableRowHeight(double height, TypographyTokens type) =>
        Math.Max(height, Math.Ceiling(type.Body.LineHeightDip + 1));

    internal double Inset(double dip) => ScaleSpace(dip, DensityScale);
    internal double Target(double dip) => ScaleTarget(dip, HeightScale);

    internal static double ScaleSpace(double dip, double scale) => Math.Round(dip * scale, 1, MidpointRounding.AwayFromZero);
    internal static double ScaleTarget(double dip, double scale) =>
        Math.Max(DesignTokenBounds.MinimumHitTargetDip, Math.Round(dip * scale, MidpointRounding.AwayFromZero));
}

/// <summary>Resolved accent-budget geometry metrics (selection tint opacity, 3-px indicator bar, 2-px focus ring).</summary>
internal sealed record AccentRoleTokens(
    double SelectionTintOpacity,
    double SelectionBarWidthDip,
    double FocusRingWidthDip);

internal sealed record WorkspaceComponentTokens(
    double TileHoverTint,
    double BadgeSize,
    double BadgeInset,
    double BadgeIconSize,
    double FilmstripDimOpacity,
    double DropZoneIdleOpacity,
    double SmallStageFactor,
    double SmallStageMaxWidth);

/// <summary>
/// Complete resolved token snapshot for one theme variant (Light or Dark), resolved once by <see cref="ThemeTokenResolver"/>
/// and shared identically between XAML (<see cref="WriteThemeResources"/> / <see cref="WriteSharedResources"/>) and C# callers.
/// </summary>
internal sealed record ResolvedDesignTokens(
    int CatalogVersion,
    ThemeTokenTheme Theme,
    ElevationTokens Elevation,
    TypographyTokens Typography,
    MotionTokens Motion,
    ShapeTokens Shape,
    LayoutTokens Layout,
    AccentRoleTokens AccentRole,
    WorkspaceComponentTokens Components)
{
    /// <summary>Writes theme-variant resources (E0..E5, shadows, scrim, text roles, hairlines) into a theme ResourceDictionary.</summary>
    internal void WriteThemeResources(ResourceDictionary target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target[DesignTokenKeys.ElevationE0] = new SolidColorBrush(Elevation.E0);
        target[DesignTokenKeys.ElevationE1] = new SolidColorBrush(Elevation.E1);
        target[DesignTokenKeys.ElevationE2] = new SolidColorBrush(Elevation.E2);
        target[DesignTokenKeys.ElevationE2MaterialFallback] = new SolidColorBrush(Elevation.E2MaterialFallback);
        target[DesignTokenKeys.ElevationE3] = new SolidColorBrush(Elevation.E3);
        target[DesignTokenKeys.ElevationE4] = new SolidColorBrush(Elevation.E4);
        target[DesignTokenKeys.ElevationE5] = new SolidColorBrush(Elevation.E5);
        target[DesignTokenKeys.ElevationE4Shadow] = Elevation.E4Shadow;
        target[DesignTokenKeys.ElevationE5Shadow] = Elevation.E5Shadow;
        target[DesignTokenKeys.ElevationE5Scrim] = new SolidColorBrush(Elevation.E5Scrim);
        target[DesignTokenKeys.ElevationE4Contour] = new SolidColorBrush(Elevation.E4Contour);
        target[DesignTokenKeys.TextPrimary] = new SolidColorBrush(Elevation.TextPrimary);
        target[DesignTokenKeys.TextSecondary] = new SolidColorBrush(Elevation.TextSecondary);
        target[DesignTokenKeys.TextTertiary] = new SolidColorBrush(Elevation.TextTertiary);
        target[DesignTokenKeys.LineSubtle] = new SolidColorBrush(Elevation.LineSubtle);
        target[DesignTokenKeys.LineStrong] = new SolidColorBrush(Elevation.LineStrong);
    }

    /// <summary>Writes theme-neutral resources (catalog version, typography, motion, shape, layout, accent metrics) into a shared ResourceDictionary.</summary>
    internal void WriteSharedResources(ResourceDictionary target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target[DesignTokenKeys.CatalogVersion] = (double)CatalogVersion;

        target[DesignTokenKeys.LineSubtleOpacity] = DesignTokenBounds.LineSubtleOpacity;
        target[DesignTokenKeys.LineStrongOpacity] = DesignTokenBounds.LineStrongOpacity;
        target[DesignTokenKeys.HairlinePhysicalPx] = DesignTokenContract.HairlinePhysicalPixels;

        target[DesignTokenKeys.TypeScale] = Typography.EffectiveScale;
        WriteTypeRole(target, Typography.Caption);
        WriteTypeRole(target, Typography.Small);
        WriteTypeRole(target, Typography.Body);
        WriteTypeRole(target, Typography.BodyStrong);
        WriteTypeRole(target, Typography.Subtitle);
        WriteTypeRole(target, Typography.Title);
        WriteTypeRole(target, Typography.Display);
        target[DesignTokenKeys.TypeTabularFeatures] = Typography.TabularFeatures;

        target[DesignTokenKeys.MotionScale] = Motion.Scale;
        target[DesignTokenKeys.MotionInstantMs] = (double)Motion.InstantMs;
        target[DesignTokenKeys.MotionFastMs] = (double)Motion.FastMs;
        target[DesignTokenKeys.MotionNormalMs] = (double)Motion.NormalMs;
        target[DesignTokenKeys.MotionSlowMs] = (double)Motion.SlowMs;
        target[DesignTokenKeys.MotionMaxMs] = (double)Motion.MaxMs;
        target[DesignTokenKeys.MotionExitFactor] = Motion.ExitFactor;
        target[DesignTokenKeys.MotionDockShiftDip] = Motion.DockShiftDip;
        target[DesignTokenKeys.MotionEasingEnter] = Motion.Easing.AvaloniaSpline;

        target[DesignTokenKeys.ShapeScale] = Shape.Scale;
        target[DesignTokenKeys.ShapeRadiusOuter] = Shape.Outer;
        target[DesignTokenKeys.ShapeRadiusBand] = Shape.Band;
        target[DesignTokenKeys.ShapeRadiusMicro] = Shape.Micro;
        target[DesignTokenKeys.ShapeRadiusControl] = Shape.Control;
        target[DesignTokenKeys.ShapeRadiusCard] = Shape.Card;
        target[DesignTokenKeys.ShapeRadiusOverlay] = Shape.Overlay;
        target[DesignTokenKeys.ShapeRadiusPill] = Shape.Pill;

        target[DesignTokenKeys.LayoutDensityScale] = Layout.DensityScale;
        target[DesignTokenKeys.LayoutSpaceIconText] = Layout.SpaceIconText;
        target[DesignTokenKeys.LayoutSpaceControlGap] = Layout.SpaceControlGap;
        target[DesignTokenKeys.LayoutSpaceToolbarGap] = Layout.SpaceToolbarGap;
        target[DesignTokenKeys.LayoutSpaceGroupGap] = Layout.SpaceGroupGap;
        target[DesignTokenKeys.LayoutSpaceSectionGap] = Layout.SpaceSectionGap;
        target[DesignTokenKeys.LayoutSpacePageInset] = Layout.SpacePageInset;
        target[DesignTokenKeys.LayoutControlHeightCompact] = Layout.ControlHeightCompact;
        target[DesignTokenKeys.LayoutControlHeightNormal] = Layout.ControlHeightNormal;
        target[DesignTokenKeys.LayoutControlHeightActive] = Layout.ActiveControlHeight;
        target[DesignTokenKeys.LayoutRowHeightActive] = Layout.ActiveRowHeight;
        target[DesignTokenKeys.LayoutRowHeightCompact] = Layout.RowHeightCompact;
        target[DesignTokenKeys.LayoutRowHeightNormal] = Layout.RowHeightNormal;
        target[DesignTokenKeys.LayoutRowHeightComfortable] = Layout.RowHeightComfortable;
        target[DesignTokenKeys.LayoutBandTitleBar] = Layout.BandTitleBar;
        target[DesignTokenKeys.LayoutBandFooter] = Layout.BandFooter;
        target[DesignTokenKeys.LayoutBandStatusBar] = Layout.BandStatusBar;
        target[DesignTokenKeys.LayoutMediaGridGap] = Layout.MediaGridGap;

        target[DesignTokenKeys.AccentSelectionTintOpacity] = AccentRole.SelectionTintOpacity;
        target[DesignTokenKeys.AccentSelectionBarWidth] = AccentRole.SelectionBarWidthDip;
        target[DesignTokenKeys.AccentFocusRingWidth] = AccentRole.FocusRingWidthDip;
        double bar = AccentRole.SelectionBarWidthDip;
        target[DesignTokenKeys.AccentSelectionBarLeft] = new Thickness(bar, 0, 0, 0);
        target[DesignTokenKeys.AccentSelectionBarTop] = new Thickness(0, bar, 0, 0);
        target[DesignTokenKeys.AccentSelectionBarRight] = new Thickness(0, 0, bar, 0);
        target[DesignTokenKeys.AccentSelectionBarBottom] = new Thickness(0, 0, 0, AccentRole.FocusRingWidthDip);
        double edge = DesignTokenContract.HairlinePhysicalPixels;
        target[DesignTokenKeys.AccentSelectionBarSegment] = new Thickness(edge, edge, edge, bar);
        target[DesignTokenKeys.AccentSelectionBarCard] = new Thickness(bar, edge, edge, edge);

        target[DesignTokenKeys.MediaTileHoverTint] = Components.TileHoverTint;
        target[DesignTokenKeys.MediaBadgeSize] = Components.BadgeSize;
        target[DesignTokenKeys.MediaBadgeInset] = Components.BadgeInset;
        target[DesignTokenKeys.MediaBadgeIconSize] = Components.BadgeIconSize;
        target[DesignTokenKeys.MediaFilmstripDimOpacity] = Components.FilmstripDimOpacity;
        target[DesignTokenKeys.DropZoneIdleOpacity] = Components.DropZoneIdleOpacity;
        target[DesignTokenKeys.ViewerBackdropSmallStageFactor] = Components.SmallStageFactor;
        target[DesignTokenKeys.ViewerBackdropSmallStageMaxWidth] = Components.SmallStageMaxWidth;
    }

    private static void WriteTypeRole(ResourceDictionary target, TypographyRoleTokens role)
    {
        var (sizeKey, lineHeightKey, weightKey) = DesignTokenKeys.ForTypography(role.Role);
        target[sizeKey] = role.SizeDip;
        target[lineHeightKey] = role.LineHeightDip;
        target[weightKey] = role.Weight;
    }
}

/// <summary>
/// Loads the built-in Catalog v1 defaults once from the embedded <c>MeowChan.DesignTokens.axaml</c> resource so XAML and C#
/// share one source of truth with zero duplicated hex literals or startup allocations per read.
/// </summary>
internal static class DesignTokenCatalog
{
    private const string EmbeddedResourceName = "MeowChan.DesignTokens.axaml";
    private static readonly XNamespace AvaloniaNs = "https://github.com/avaloniaui";
    private static readonly XName XKey = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");

    private static readonly Lazy<FrozenDictionary<ThemeTokenTheme, ResolvedDesignTokens>> BuiltInCache = new(LoadBuiltIn);

    /// <summary>Immutable built-in resolved token defaults for Dark or Light.</summary>
    internal static ResolvedDesignTokens BuiltIn(ThemeTokenTheme theme) => theme switch
    {
        ThemeTokenTheme.Dark or ThemeTokenTheme.Light => BuiltInCache.Value[theme],
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, null)
    };

    private static FrozenDictionary<ThemeTokenTheme, ResolvedDesignTokens> LoadBuiltIn()
    {
        using var stream = typeof(DesignTokenCatalog).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException("The embedded UIX-10 design token catalog (MeowChan.DesignTokens.axaml) is missing.");
        XElement root = XDocument.Load(stream).Root
            ?? throw new InvalidOperationException("DesignTokens.axaml has no root element.");

        Dictionary<string, string> shared = ReadEntries(root);
        int catalogVersion = (int)Math.Round(Double(shared, DesignTokenKeys.CatalogVersion), MidpointRounding.AwayFromZero);
        if (catalogVersion != DesignTokenContract.TokenCatalogVersion)
            throw new InvalidOperationException($"DesignTokens.axaml catalog version {catalogVersion} does not match contract {DesignTokenContract.TokenCatalogVersion}.");

        TypographyTokens typography = new(
            ThemeScale: Double(shared, DesignTokenKeys.TypeScale),
            PersonalScale: DesignTokenBounds.TypePersonalScaleDefault,
            EffectiveScale: Double(shared, DesignTokenKeys.TypeScale),
            Caption: ReadTypeRole(shared, TypographyRole.Caption, tabular: true),
            Small: ReadTypeRole(shared, TypographyRole.Small, tabular: false),
            Body: ReadTypeRole(shared, TypographyRole.Body, tabular: false),
            BodyStrong: ReadTypeRole(shared, TypographyRole.BodyStrong, tabular: true),
            Subtitle: ReadTypeRole(shared, TypographyRole.Subtitle, tabular: false),
            Title: ReadTypeRole(shared, TypographyRole.Title, tabular: false),
            Display: ReadTypeRole(shared, TypographyRole.Display, tabular: false),
            TabularFeatures: String(shared, DesignTokenKeys.TypeTabularFeatures),
            UiFontFamily: null,
            ReadingFontFamily: null,
            MonoFontFamily: null,
            ReaderFontDip: ThemeCustomization.DefaultReaderFontDip,
            ReaderLineHeightScale: PersonalAppearance.DefaultReaderLineHeightFactor);

        MotionTokens motion = new(
            Scale: Double(shared, DesignTokenKeys.MotionScale),
            Easing: MotionEasingCurve.Standard,
            InstantMs: Int(shared, DesignTokenKeys.MotionInstantMs),
            FastMs: Int(shared, DesignTokenKeys.MotionFastMs),
            NormalMs: Int(shared, DesignTokenKeys.MotionNormalMs),
            SlowMs: Int(shared, DesignTokenKeys.MotionSlowMs),
            MaxMs: Int(shared, DesignTokenKeys.MotionMaxMs),
            ExitFactor: Double(shared, DesignTokenKeys.MotionExitFactor),
            DockShiftDip: Double(shared, DesignTokenKeys.MotionDockShiftDip),
            ReducedByPolicy: false);

        ShapeTokens shape = new(
            Scale: Double(shared, DesignTokenKeys.ShapeScale),
            MicroDip: Double(shared, DesignTokenKeys.ShapeRadiusMicro),
            ControlDip: Double(shared, DesignTokenKeys.ShapeRadiusControl),
            CardDip: Double(shared, DesignTokenKeys.ShapeRadiusCard),
            OverlayDip: Double(shared, DesignTokenKeys.ShapeRadiusOverlay),
            PillDip: Double(shared, DesignTokenKeys.ShapeRadiusPill));

        LayoutTokens layout = new(
            DensityScale: Double(shared, DesignTokenKeys.LayoutDensityScale),
            Preset: DensityPreset.Normal,
            SpaceIconText: Double(shared, DesignTokenKeys.LayoutSpaceIconText),
            SpaceControlGap: Double(shared, DesignTokenKeys.LayoutSpaceControlGap),
            SpaceToolbarGap: Double(shared, DesignTokenKeys.LayoutSpaceToolbarGap),
            SpaceGroupGap: Double(shared, DesignTokenKeys.LayoutSpaceGroupGap),
            SpaceSectionGap: Double(shared, DesignTokenKeys.LayoutSpaceSectionGap),
            SpacePageInset: Double(shared, DesignTokenKeys.LayoutSpacePageInset),
            ControlHeightCompact: Double(shared, DesignTokenKeys.LayoutControlHeightCompact),
            ControlHeightNormal: Double(shared, DesignTokenKeys.LayoutControlHeightNormal),
            RowHeightCompact: Double(shared, DesignTokenKeys.LayoutRowHeightCompact),
            RowHeightNormal: Double(shared, DesignTokenKeys.LayoutRowHeightNormal),
            RowHeightComfortable: Double(shared, DesignTokenKeys.LayoutRowHeightComfortable),
            BandTitleBar: Double(shared, DesignTokenKeys.LayoutBandTitleBar),
            BandFooter: Double(shared, DesignTokenKeys.LayoutBandFooter),
            BandStatusBar: Double(shared, DesignTokenKeys.LayoutBandStatusBar),
            MediaGridGap: Double(shared, DesignTokenKeys.LayoutMediaGridGap));

        AccentRoleTokens accentRole = new(
            SelectionTintOpacity: Double(shared, DesignTokenKeys.AccentSelectionTintOpacity),
            SelectionBarWidthDip: Double(shared, DesignTokenKeys.AccentSelectionBarWidth),
            FocusRingWidthDip: Double(shared, DesignTokenKeys.AccentFocusRingWidth));

        WorkspaceComponentTokens components = new(
            TileHoverTint: Double(shared, DesignTokenKeys.MediaTileHoverTint),
            BadgeSize: Double(shared, DesignTokenKeys.MediaBadgeSize),
            BadgeInset: Double(shared, DesignTokenKeys.MediaBadgeInset),
            BadgeIconSize: Double(shared, DesignTokenKeys.MediaBadgeIconSize),
            FilmstripDimOpacity: Double(shared, DesignTokenKeys.MediaFilmstripDimOpacity),
            DropZoneIdleOpacity: Double(shared, DesignTokenKeys.DropZoneIdleOpacity),
            SmallStageFactor: Double(shared, DesignTokenKeys.ViewerBackdropSmallStageFactor),
            SmallStageMaxWidth: Double(shared, DesignTokenKeys.ViewerBackdropSmallStageMaxWidth));

        XElement themeDicts = root.Element(AvaloniaNs + "ResourceDictionary.ThemeDictionaries")
            ?? throw new InvalidOperationException("DesignTokens.axaml is missing ThemeDictionaries.");

        var result = new Dictionary<ThemeTokenTheme, ResolvedDesignTokens>(2);
        foreach (ThemeTokenTheme theme in new[] { ThemeTokenTheme.Dark, ThemeTokenTheme.Light })
        {
            XElement dict = themeDicts.Elements(AvaloniaNs + "ResourceDictionary")
                .Single(element => (string?)element.Attribute(XKey) == theme.ToString());
            Dictionary<string, string> entries = ReadEntries(dict);
            ElevationShadowSpec e4Spec = ElevationShadowSpec.Parse(String(entries, DesignTokenKeys.ElevationE4Shadow));
            ElevationShadowSpec e5Spec = ElevationShadowSpec.Parse(String(entries, DesignTokenKeys.ElevationE5Shadow));
            ElevationTokens elevation = new(
                Theme: theme,
                Profile: ElevationProfile.Standard,
                E0: Color(entries, DesignTokenKeys.ElevationE0),
                E1: Color(entries, DesignTokenKeys.ElevationE1),
                E2: Color(entries, DesignTokenKeys.ElevationE2),
                E3: Color(entries, DesignTokenKeys.ElevationE3),
                E4: Color(entries, DesignTokenKeys.ElevationE4),
                E5: Color(entries, DesignTokenKeys.ElevationE5),
                E4ShadowSpec: e4Spec,
                E5ShadowSpec: e5Spec,
                E4Shadow: e4Spec.Resolve(ElevationProfile.Standard),
                E5Shadow: e5Spec.Resolve(ElevationProfile.Standard),
                E5Scrim: Color(entries, DesignTokenKeys.ElevationE5Scrim),
                E4Contour: Color(entries, DesignTokenKeys.ElevationE4Contour),
                TextPrimary: Color(entries, DesignTokenKeys.TextPrimary),
                TextSecondary: Color(entries, DesignTokenKeys.TextSecondary),
                TextTertiary: Color(entries, DesignTokenKeys.TextTertiary),
                LineSubtle: Color(entries, DesignTokenKeys.LineSubtle),
                LineStrong: Color(entries, DesignTokenKeys.LineStrong),
                SurfaceTintHint: null); // the built-in catalog states no tint preference
            result[theme] = new ResolvedDesignTokens(catalogVersion, theme, elevation, typography, motion, shape, layout, accentRole, components);
        }
        return result.ToFrozenDictionary();
    }

    private static Dictionary<string, string> ReadEntries(XElement container)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement child in container.Elements())
        {
            if (child.Attribute(XKey)?.Value is not { Length: > 0 } key) continue;
            if (!entries.TryAdd(key, child.Value.Trim()))
                throw new InvalidOperationException($"Duplicate design token resource key \"{key}\" in DesignTokens.axaml.");
        }
        return entries;
    }

    private static TypographyRoleTokens ReadTypeRole(Dictionary<string, string> shared, TypographyRole role, bool tabular)
    {
        var (sizeKey, lineHeightKey, weightKey) = DesignTokenKeys.ForTypography(role);
        FontWeight weight = Enum.Parse<FontWeight>(String(shared, weightKey), ignoreCase: false);
        if ((int)weight >= 700)
            throw new InvalidOperationException($"Typography role {role} may not use a bold weight ({(int)weight}).");
        return new TypographyRoleTokens(role, Double(shared, sizeKey), Double(shared, lineHeightKey), weight, tabular, ItalicAllowed: false);
    }

    private static string String(Dictionary<string, string> entries, string key) =>
        entries.TryGetValue(key, out string? value) ? value : throw new InvalidOperationException($"DesignTokens.axaml is missing \"{key}\".");

    private static double Double(Dictionary<string, string> entries, string key) =>
        double.Parse(String(entries, key), CultureInfo.InvariantCulture);

    private static int Int(Dictionary<string, string> entries, string key) =>
        (int)Math.Round(Double(entries, key), MidpointRounding.AwayFromZero);

    private static Color Color(Dictionary<string, string> entries, string key) =>
        ThemeCustomization.ParseHex(String(entries, key));
}
