using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Media;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// One deterministic rule for a documented state variation (<see cref="ThemeTokenVariation"/>): the seeds it reads and how the
/// colour follows from them. <paramref name="Description"/> is the rule in words, for the docs and test messages.
/// </summary>
internal sealed record ThemeVariationRule(ThemeTokenVariation Variation, IReadOnlyList<string> Sources,
    Func<Func<string, Color>, Color> Derive, string Description);

/// <summary>
/// The colours of one built-in theme dictionary as WorkspaceStyles.axaml defines them: every explicit brush key with its colour
/// and the overlay shadows. At runtime it is read from the loaded styles (<see cref="ThemeRuntime"/>), in tests from the XAML
/// file. The key set must be exactly the T1 inventory (<see cref="ThemeTokens"/>) of that theme, so a missing or unknown key
/// fails here instead of producing a partial palette.
/// </summary>
internal sealed class ThemePaletteBase
{
    internal ThemePaletteBase(ThemeTokenTheme theme, IReadOnlyDictionary<string, Color> colors, IReadOnlyDictionary<string, BoxShadows> shadows)
    {
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(shadows);
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        string[] expectedColors = ThemePalette.ColorKeys(theme).ToArray();
        string[] expectedShadows = ThemePalette.ShadowKeys.ToArray();
        string? missing = expectedColors.FirstOrDefault(key => !colors.ContainsKey(key)) ?? expectedShadows.FirstOrDefault(key => !shadows.ContainsKey(key));
        if (missing != null) throw new ArgumentException($"The {theme} base palette has no \"{missing}\".", nameof(colors));
        string? unknown = colors.Keys.FirstOrDefault(key => map.Classify(key) is not (ThemeTokenClassification.Seed or ThemeTokenClassification.Mirror or ThemeTokenClassification.Variation))
            ?? shadows.Keys.FirstOrDefault(key => map.Classify(key) != ThemeTokenClassification.Shadow);
        if (unknown != null) throw new ArgumentException($"The {theme} base palette has the unclassified key \"{unknown}\".", nameof(colors));
        Theme = theme;
        Colors = colors.ToFrozenDictionary(StringComparer.Ordinal);
        Shadows = shadows.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal ThemeTokenTheme Theme { get; }
    internal FrozenDictionary<string, Color> Colors { get; }
    internal FrozenDictionary<string, BoxShadows> Shadows { get; }
}

/// <summary>
/// TH1 runtime palette: a base theme (Light or Dark) plus seed overrides gives the complete theme dictionary, i.e. every key the
/// base dictionary of WorkspaceStyles.axaml defines. Seeds come from the overrides or the base; mirrors copy their seed
/// (<see cref="ThemeTokenMap.Mirrors"/>); the documented variations follow the explicit rules in <see cref="Rules"/>; the overlay
/// shadows are composite resources and are taken from the base unchanged.
/// <para>
/// Unchanged base, unchanged result: a variation whose source seeds are all unchanged keeps the base value. Where a rule
/// reproduces today's XAML value this is the same colour; where it does not (<see cref="Pinned"/>) the base value is a pinned
/// exception and the rule only applies once one of its seeds is overridden. The pinned cases are listed in
/// <see cref="Rules"/> and pinned in <c>ThemePaletteTests</c>.
/// </para>
/// Pure data: no resources are read or written here (<see cref="ThemeRuntime"/> applies a palette). Overrides are not
/// contrast-checked; a caller runs <see cref="ContrastRules.Check"/> on <see cref="ToContrastPalette"/>.
/// </summary>
internal sealed class ThemePalette
{
    /// <summary>The darker pressed accent step: every RGB channel times 0.8 (HSV value −20 %, hue and saturation kept).</summary>
    internal const double PressedStep = 0.8;
    /// <summary>The drag preview alpha: 0x66 = 102 of 255 = 40 %.</summary>
    internal const byte PreviewAlpha = 0x66;
    /// <summary>The Dark disabled outline: the interactive outline mixed half-way into the panel (sRGB).</summary>
    internal const double DisabledOutlineMix = 0.5;
    private const double SegmentPressedMix = 0.08;
    // Light/Dark chip fills keep crisp readability (AAA text, AA muted & tag-category marks) while remaining distinct from cards.
    private const double DarkChipFillMix = 0.08;
    private const double DarkChipHoverMix = 0.135;
    private const double LightChipFillMix = 0.06;
    private const double LightChipHoverMix = 0.13;
    private const double DarkTagChipMix = 0.14;
    private const double LightTagChipMix = 0.10;
    private const byte MediaBarAlpha = 0xE6;

    private static readonly ThemeVariationRule PrimaryPressedRule =
        new(ThemeTokenVariation.PrimaryPressedAccent, ["Workspace.Accent"], seed => Scale(seed("Workspace.Accent"), PressedStep), "Accent × 0.8");

    private static readonly ThemeVariationRule SegmentPressedRule =
        new(ThemeTokenVariation.SegmentPressed, ["Workspace.Hover", "Workspace.ControlBorder"],
            seed => Mix(seed("Workspace.ControlBorder"), seed("Workspace.Hover"), SegmentPressedMix), "Hover mixed 8 % toward ControlBorder");

    private static Color ChipFill(Func<string, Color> seed, double amount) =>
        Mix(seed("Workspace.Text"), seed("Workspace.Panel"), amount);

    private static ThemeVariationRule ChipFillRule(ThemeTokenVariation variation, double amount) =>
        new(variation, ["Workspace.Panel", "Workspace.Text"], seed => ChipFill(seed, amount),
            "Panel mixed toward Text for a subtle readable chip fill");

    private static ThemeVariationRule DarkQuietChipFillRule(ThemeTokenVariation variation, double amount) =>
        new(variation, ["Workspace.Panel", "Workspace.Muted"],
            seed => Mix(seed("Workspace.Muted"), seed("Workspace.Panel"), amount),
            "Panel mixed toward Muted for a quiet source chip");

    private static ThemeVariationRule TagChipRule(ThemeTokenVariation variation, string categorySeed, string baseSurfaceSeed, double amount) =>
        new(variation, [categorySeed, baseSurfaceSeed], seed => Mix(seed(categorySeed), seed(baseSurfaceSeed), amount),
            $"{categorySeed} mixed into {baseSurfaceSeed} for a WCAG-AA tag chip surface");

    private static Color FixedColor(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);

    private static readonly FrozenDictionary<ThemeTokenVariation, ThemeVariationRule> DarkRules = new ThemeVariationRule[]
    {
        new(ThemeTokenVariation.DisabledOutline, ["Workspace.ControlBorder", "Workspace.Panel"],
            seed => Mix(seed("Workspace.ControlBorder"), seed("Workspace.Panel"), DisabledOutlineMix), "ControlBorder mixed 50 % into Panel"),
        // Dark selection controls press back to the accent itself.
        new(ThemeTokenVariation.PressedAccent, ["Workspace.Accent"], seed => seed("Workspace.Accent"), "Accent"),
        PrimaryPressedRule,
        SegmentPressedRule,
        ChipFillRule(ThemeTokenVariation.ChipFill, DarkChipFillMix),
        ChipFillRule(ThemeTokenVariation.ChipHoverFill, DarkChipHoverMix),
        DarkQuietChipFillRule(ThemeTokenVariation.QuietChipFill, 0.365),
        DarkQuietChipFillRule(ThemeTokenVariation.QuietChipHoverFill, 0.455),
        TagChipRule(ThemeTokenVariation.TagChipArtistBackground, "Workspace.TagCategory.Artist", "Workspace.Panel", DarkTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipCopyrightBackground, "Workspace.TagCategory.Copyright", "Workspace.Panel", DarkTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipCharacterBackground, "Workspace.TagCategory.Character", "Workspace.Panel", DarkTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipMetaBackground, "Workspace.TagCategory.Meta", "Workspace.Panel", DarkTagChipMix),
        ChipFillRule(ThemeTokenVariation.LoadingShimmerHighlight, DarkChipHoverMix),
        new(ThemeTokenVariation.MediaOverlayScrim, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xF2, 0x00, 0x00, 0x00) : FixedColor(0xD6, 0x16, 0x18, 0x1D),
            "Dark scrim over arbitrary media for readable white overlay text"),
        new(ThemeTokenVariation.MediaOverlayScrimHover, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0x00, 0x00, 0x00) : FixedColor(0xEB, 0x22, 0x25, 0x2D),
            "Hovered media overlay scrim"),
        new(ThemeTokenVariation.MediaOverlayScrimPressed, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0x00, 0x00, 0x00) : FixedColor(0xF2, 0x2C, 0x30, 0x3A),
            "Pressed media overlay scrim"),
        new(ThemeTokenVariation.OnMediaOverlayScrim, ["Workspace.Scrim"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "High-contrast white foreground over dark media scrims"),
        new(ThemeTokenVariation.MediaOverlayBorder, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0xFF, 0xFF, 0xFF) : FixedColor(0xA6, 0xEC, 0xEC, 0xEE),
            "Crisp light edge separating dark media scrims from dark imagery"),
        new(ThemeTokenVariation.PressedAccentBorder, ["Workspace.AccentHover"], seed => seed("Workspace.AccentHover"), "AccentHover"),
        new(ThemeTokenVariation.PressedAccentText, ["Workspace.AccentHover"], seed => seed("Workspace.AccentHover"), "AccentHover"),
        new(ThemeTokenVariation.AccentPreview, ["Workspace.Accent"], seed => WithAlpha(seed("Workspace.Accent"), PreviewAlpha), "Accent at 40 % alpha"),
        new(ThemeTokenVariation.ToolbarToggleSurface, ["Workspace.AccentSurface"],
            seed => ToolbarToggleSurface(seed("Workspace.AccentSurface")), "AccentSurface darkened for white text"),
        new(ThemeTokenVariation.ToolbarToggleForeground, ["Workspace.AccentSurface"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "White foreground paired with ToolbarToggleSurface"),
        new(ThemeTokenVariation.CaptionCloseBackground, ["Workspace.CaptionCloseEdge"], _ => FixedColor(0xFF, 0xC4, 0x2B, 0x1C),
            "Platform red close hover fill"),
        new(ThemeTokenVariation.OnCaptionClose, ["Workspace.CaptionCloseEdge"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "White glyph paired with CaptionCloseBackground"),
        new(ThemeTokenVariation.MediaBarScrim, ["Workspace.Card"],
            seed => DarkMediaBar(seed("Workspace.Card")), "Card darkened with 90% alpha"),
    }.ToFrozenDictionary(rule => rule.Variation);

    private static readonly FrozenDictionary<ThemeTokenVariation, ThemeVariationRule> LightRules = new ThemeVariationRule[]
    {
        new(ThemeTokenVariation.DisabledOutline, ["Workspace.Border"], seed => seed("Workspace.Border"), "Border"),
        // #803B06 × 0.8 = #662F05 exactly.
        new(ThemeTokenVariation.PressedAccent, ["Workspace.Accent"], seed => Scale(seed("Workspace.Accent"), PressedStep), "Accent × 0.8"),
        PrimaryPressedRule,
        SegmentPressedRule,
        ChipFillRule(ThemeTokenVariation.ChipFill, LightChipFillMix),
        ChipFillRule(ThemeTokenVariation.ChipHoverFill, LightChipHoverMix),
        ChipFillRule(ThemeTokenVariation.QuietChipFill, 0.22),
        ChipFillRule(ThemeTokenVariation.QuietChipHoverFill, 0.24),
        TagChipRule(ThemeTokenVariation.TagChipArtistBackground, "Workspace.TagCategory.Artist", "Workspace.Card", LightTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipCopyrightBackground, "Workspace.TagCategory.Copyright", "Workspace.Card", LightTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipCharacterBackground, "Workspace.TagCategory.Character", "Workspace.Card", LightTagChipMix),
        TagChipRule(ThemeTokenVariation.TagChipMetaBackground, "Workspace.TagCategory.Meta", "Workspace.Card", LightTagChipMix),
        new(ThemeTokenVariation.LoadingShimmerHighlight, ["Workspace.Card"], seed => seed("Workspace.Card"),
            "Brightest card surface for subtle Light-mode loading shimmer"),
        new(ThemeTokenVariation.MediaOverlayScrim, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xF2, 0x00, 0x00, 0x00) : FixedColor(0xDE, 0x18, 0x1A, 0x1F),
            "Dark scrim over arbitrary media for readable white overlay text"),
        new(ThemeTokenVariation.MediaOverlayScrimHover, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0x00, 0x00, 0x00) : FixedColor(0xF0, 0x18, 0x1A, 0x1F),
            "Hovered media overlay scrim"),
        new(ThemeTokenVariation.MediaOverlayScrimPressed, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0x00, 0x00, 0x00) : FixedColor(0xF5, 0x26, 0x2A, 0x33),
            "Pressed media overlay scrim"),
        new(ThemeTokenVariation.OnMediaOverlayScrim, ["Workspace.Scrim"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "High-contrast white foreground over dark media scrims"),
        new(ThemeTokenVariation.MediaOverlayBorder, ["Workspace.Scrim"],
            seed => seed("Workspace.Scrim").A >= 0xC0 ? FixedColor(0xFF, 0xFF, 0xFF, 0xFF) : FixedColor(0xA6, 0xFF, 0xFF, 0xFF),
            "Crisp light edge separating dark media scrims from dark imagery"),
        new(ThemeTokenVariation.PressedAccentBorder, ["Workspace.Accent"], seed => Scale(seed("Workspace.Accent"), PressedStep), "Accent × 0.8 (pressed accent)"),
        new(ThemeTokenVariation.PressedAccentText, ["Workspace.Accent"], seed => Scale(seed("Workspace.Accent"), PressedStep), "Accent × 0.8 (pressed accent)"),
        new(ThemeTokenVariation.AccentPreview, ["Workspace.Accent"], seed => WithAlpha(seed("Workspace.Accent"), PreviewAlpha), "Accent at 40 % alpha"),
        new(ThemeTokenVariation.ToolbarToggleSurface, ["Workspace.AccentSurface"],
            seed => ToolbarToggleSurface(seed("Workspace.AccentSurface")), "AccentSurface darkened for white text"),
        new(ThemeTokenVariation.ToolbarToggleForeground, ["Workspace.AccentSurface"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "White foreground paired with ToolbarToggleSurface"),
        new(ThemeTokenVariation.CaptionCloseBackground, ["Workspace.CaptionCloseEdge"], _ => FixedColor(0xFF, 0xC4, 0x2B, 0x1C),
            "Platform red close hover fill"),
        new(ThemeTokenVariation.OnCaptionClose, ["Workspace.CaptionCloseEdge"], _ => FixedColor(0xFF, 0xFF, 0xFF, 0xFF),
            "White glyph paired with CaptionCloseBackground"),
        new(ThemeTokenVariation.MediaBarScrim, ["Workspace.Card"],
            seed => WithAlpha(seed("Workspace.Card"), MediaBarAlpha), "Card with 90% alpha"),
        // Pinned exception: the hovered scroll thumb is one pressed step darker than the thumb (ControlBorder). The rule gives
        // #5B5346 for the base; today's value is #575148, which only happens to equal Muted (not a text role).
        new(ThemeTokenVariation.ScrollBarHover, ["Workspace.ControlBorder"],
            seed => Scale(seed("Workspace.ControlBorder"), PressedStep), "ControlBorder × 0.8"),
    }.ToFrozenDictionary(rule => rule.Variation);

    private static Color DarkMediaBar(Color card) => Color.FromArgb(MediaBarAlpha,
        Channel(card.R - 8), Channel(card.G - 10), Channel(card.B - 11));

    private readonly FrozenDictionary<string, Color> _colors;

    private ThemePalette(ThemeTokenTheme theme, FrozenDictionary<string, Color> colors, FrozenDictionary<string, BoxShadows> shadows,
        FrozenSet<string> pinned, FrozenDictionary<string, Color> overrides)
    {
        Theme = theme;
        _colors = colors;
        Shadows = shadows;
        Pinned = pinned;
        Overrides = overrides;
    }

    internal ThemeTokenTheme Theme { get; }

    /// <summary>Every brush key of the base theme dictionary with its colour.</summary>
    internal IReadOnlyDictionary<string, Color> Colors => _colors;

    /// <summary>The overlay shadows, unchanged from the base (composite resources, not colour seeds).</summary>
    internal FrozenDictionary<string, BoxShadows> Shadows { get; }

    /// <summary>Variation keys that kept the base value because their rule does not reproduce it and no source seed changed.</summary>
    internal FrozenSet<string> Pinned { get; }

    /// <summary>The effective overrides: only seeds whose colour differs from the base.</summary>
    internal FrozenDictionary<string, Color> Overrides { get; }

    /// <summary>The variation rules of a base theme, one per documented variation that theme has.</summary>
    internal static IReadOnlyDictionary<ThemeTokenVariation, ThemeVariationRule> Rules(ThemeTokenTheme theme) => theme switch
    {
        ThemeTokenTheme.Dark => DarkRules,
        ThemeTokenTheme.Light => LightRules,
        _ => throw new ArgumentOutOfRangeException(nameof(theme))
    };

    /// <summary>The brush keys of a base theme dictionary: seeds, mirrors and variations (Light has its own extra overrides).</summary>
    internal static IEnumerable<string> ColorKeys(ThemeTokenTheme theme)
    {
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        return ThemeTokens.Seeds.Concat(map.Mirrors.Keys).Concat(map.Variations.Keys);
    }

    /// <summary>The own-surface popup/overlay shadow keys driven by the E4 elevation profile.</summary>
    internal static IEnumerable<string> PopupShadowKeys =>
        ThemeTokens.ShadowMirrors.Keys
            .Prepend(ThemeTokens.ShadowSeed)
            .Append("Workspace.Shadow.Popup");

    /// <summary>All shadow keys (identical in both themes).</summary>
    internal static IEnumerable<string> ShadowKeys =>
        ThemeTokens.ShadowMirrors.Keys
            .Prepend(ThemeTokens.ShadowSeed)
            .Concat(ThemeTokens.ElevationShadowKeys)
            .Concat(ThemeTokens.AccentGlowShadowKeys);

    /// <summary>
    /// Builds the complete palette. <paramref name="overrides"/> may only name colour seeds (<see cref="ThemeTokens.Seeds"/>);
    /// a mirror, variation, shadow or unknown key is an error, not silently ignored. An override equal to the base value is
    /// no change.
    /// </summary>
    internal static ThemePalette Build(ThemePaletteBase basePalette, IReadOnlyDictionary<string, Color>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(basePalette);
        ThemeTokenTheme theme = basePalette.Theme;
        ThemeTokenMap map = ThemeTokens.ForTheme(theme);
        var effective = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var (key, color) in overrides ?? FrozenDictionary<string, Color>.Empty)
        {
            if (!ThemeTokens.Seeds.Contains(key))
                throw new ArgumentException($"\"{key}\" is not a colour seed; only Workspace.* seeds can be overridden.", nameof(overrides));
            if (basePalette.Colors[key] != color) effective[key] = color;
        }

        Color Seed(string key) => effective.TryGetValue(key, out Color color) ? color : basePalette.Colors[key];

        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (string seed in ThemeTokens.Seeds) colors[seed] = Seed(seed);
        foreach (var (mirror, seed) in map.Mirrors) colors[mirror] = Seed(seed);

        IReadOnlyDictionary<ThemeTokenVariation, ThemeVariationRule> rules = Rules(theme);
        var pinned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, variation) in map.Variations)
        {
            ThemeVariationRule rule = rules.TryGetValue(variation, out ThemeVariationRule? found) ? found
                : throw new InvalidOperationException($"{theme} has no rule for the variation {variation} of \"{key}\".");
            Color derived = rule.Derive(Seed);
            bool sourcesUnchanged = rule.Sources.All(source => !effective.ContainsKey(source));
            Color baseValue = basePalette.Colors[key];
            if (sourcesUnchanged && derived != baseValue)
            {
                colors[key] = baseValue;
                pinned.Add(key);
            }
            else colors[key] = derived;
        }

        var shadows = new Dictionary<string, BoxShadows>(StringComparer.Ordinal);
        bool accentOverridden = effective.ContainsKey("Workspace.Accent");
        Color accent = Seed("Workspace.Accent");
        foreach (string key in ShadowKeys)
        {
            BoxShadows baseShadow = basePalette.Shadows[key];
            shadows[key] = accentOverridden && ThemeTokens.AccentGlowShadowKeys.Contains(key)
                ? ReTintShadow(baseShadow, accent)
                : baseShadow;
        }
        return new ThemePalette(theme, colors.ToFrozenDictionary(StringComparer.Ordinal), shadows.ToFrozenDictionary(StringComparer.Ordinal),
            pinned.ToFrozenSet(StringComparer.Ordinal), effective.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static BoxShadows ReTintShadow(BoxShadows source, Color accent)
    {
        if (source.Count == 0) return source;
        BoxShadow first = WithShadowColor(source[0], accent);
        if (source.Count == 1) return new BoxShadows(first);
        var rest = new BoxShadow[source.Count - 1];
        for (int i = 1; i < source.Count; i++) rest[i - 1] = WithShadowColor(source[i], accent);
        return new BoxShadows(first, rest);
    }

    private static BoxShadow WithShadowColor(BoxShadow shadow, Color accent) => new()
    {
        OffsetX = shadow.OffsetX,
        OffsetY = shadow.OffsetY,
        Blur = shadow.Blur,
        Spread = shadow.Spread,
        Color = WithAlpha(accent, shadow.Color.A),
        IsInset = shadow.IsInset,
    };

    internal ThemePalette WithReaderColors(IReadOnlyDictionary<string, string> readerColors)
    {
        if (readerColors.Count == 0) return this;
        var colors = _colors.ToDictionary(StringComparer.Ordinal);
        foreach (var (key, hex) in readerColors) colors[key] = ThemeCustomization.ParseHex(hex);
        return new ThemePalette(Theme, colors.ToFrozenDictionary(StringComparer.Ordinal), Shadows, Pinned, Overrides);
    }

    /// <summary>The palette as the contrast checker reads it: <c>#RRGGBB</c>, or <c>#AARRGGBB</c> when not opaque.</summary>
    internal ContrastPalette ToContrastPalette() =>
        new(Theme == ThemeTokenTheme.Dark ? ContrastTheme.Dark : ContrastTheme.Light,
            _colors.ToDictionary(pair => pair.Key, pair => Hex(pair.Value), StringComparer.Ordinal));

    /// <summary>Upper-case hex as WorkspaceStyles.axaml writes it: <c>#RRGGBB</c>, or <c>#AARRGGBB</c> when not opaque.</summary>
    internal static string Hex(Color color) => color.A == byte.MaxValue
        ? string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}")
        : string.Create(CultureInfo.InvariantCulture, $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}");

    /// <summary>Every RGB channel times <paramref name="factor"/>, rounded half away from zero; alpha is kept.</summary>
    internal static Color Scale(Color color, double factor) =>
        Color.FromArgb(color.A, Channel(color.R * factor), Channel(color.G * factor), Channel(color.B * factor));

    /// <summary>
    /// <paramref name="top"/> mixed over <paramref name="under"/> with weight <paramref name="amount"/> per sRGB channel, rounded
    /// half away from zero (the arithmetic of a design mix, not the compositor's to-even rounding in <see cref="ContrastRules.Blend"/>).
    /// The alpha of <paramref name="top"/> is kept.
    /// </summary>
    internal static Color Mix(Color top, Color under, double amount) =>
        Color.FromArgb(top.A, Channel(top.R * amount + under.R * (1 - amount)), Channel(top.G * amount + under.G * (1 - amount)),
            Channel(top.B * amount + under.B * (1 - amount)));

    // The base colours are pinned in XAML. Overriding AccentSurface derives a tinted fill that keeps white text readable.
    private static Color ToolbarToggleSurface(Color surface)
    {
        // Keep invalid input available to the preview's contrast gate, which reports the seed that must be opaque.
        if (surface.A != byte.MaxValue) return surface;

        // White has a relative luminance of 1. Convert the contrast target to a luminance limit for the fill.
        const double maximumLuminance = (1 + 0.05) / 4.6 - 0.05;
        if (ContrastRules.Luminance(Hex(surface)) <= maximumLuminance) return surface;

        // Keep the accent tint while finding the brightest fill that supports white text.
        double low = 0, high = 1;
        for (int i = 0; i < 8; i++)
        {
            double mid = (low + high) / 2;
            if (ContrastRules.Luminance(Hex(Scale(surface, mid))) <= maximumLuminance) low = mid;
            else high = mid;
        }
        return Scale(surface, low);
    }

    internal static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static byte Channel(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
}
