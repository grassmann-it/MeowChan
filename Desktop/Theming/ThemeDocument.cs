using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MeowChan.Desktop.Theming;

/// <summary>Package metadata separated cleanly from format version, token catalog version and local profile GUID.</summary>
internal sealed record ThemePackageMetadata(
    string Id,
    string Name,
    string Version,
    string? Author = null,
    string? License = null,
    string? MinApp = null);

/// <summary>Elevation overrides for one theme variant (E0..E5 surfaces, text hierarchy and own-surface shadow profile).</summary>
internal sealed record ThemeElevationSection(
    ElevationProfile? Profile,
    IReadOnlyDictionary<ElevationLevel, string> Surfaces,
    string? TextPrimary = null,
    string? TextSecondary = null,
    string? TextTertiary = null);

/// <summary>Typography overrides for one theme variant (theme scale bounded to [0.90, 1.30]; optional font references).</summary>
internal sealed record ThemeTypographySection(
    double? UiScale = null,
    string? UiFontFamily = null,
    string? ReadingFontFamily = null,
    string? MonoFontFamily = null,
    ThemeFontReference? Ui = null,
    ThemeFontReference? Reading = null,
    ThemeFontReference? Mono = null);

internal sealed record ThemeFontFace(string Asset, string License);

internal sealed record ThemeFontReference(string Source, string? Family, IReadOnlyList<string> Fallback, string? Asset,
    string? License = null, IReadOnlyList<ThemeFontFace>? Faces = null);

internal sealed record ThemeReaderSection(string? Mode, IReadOnlyDictionary<string, string> Colors);

/// <summary>Motion overrides for one theme variant (scale bounded to [0.00, 1.50]; absolute 300 ms cap enforced at resolve time).</summary>
internal sealed record ThemeMotionSection(
    double? Scale = null,
    MotionEasingPreset? Easing = null);

/// <summary>Inner shape radius overrides (scale bounded to [0.00, 1.50]; outer window corners stay 0 DIP).</summary>
internal sealed record ThemeShapeSection(
    double? Scale = null,
    bool? KeepPill = null);

/// <summary>Density preset and scale overrides (bounded to [0.80, 1.25]; hit targets stay >= 28 DIP and bands stay fixed).</summary>
internal sealed record ThemeDensitySection(
    DensityPreset? Preset = null,
    double? Scale = null);

/// <summary>Optional surface tint hint (material itself remains a user/device setting; contrast gate always applies).</summary>
internal sealed record ThemeSurfaceSection(double? TintHint = null);

/// <summary>Small curated whitelist of component-level overrides (layer 3).</summary>
internal sealed record ThemeComponentSection(
    double? SelectionTintOpacity = null,
    double? SelectionBarWidthDip = null,
    double? FocusRingWidthDip = null,
    double? CardBorderDip = null,
    string? TagPillShape = null);

/// <summary>Declarative asset references (icons and mascot ids only; never executable code or external stylesheets).</summary>
internal sealed record ThemeAssetsSection(string? Icons = null, string? Mascot = null);

/// <summary>One theme variant layer (Dark or Light) inside a v2 theme document.</summary>
internal sealed record ThemeVariantLayer(
    IReadOnlyDictionary<string, string> Palette,
    IReadOnlyDictionary<string, string> Colors,
    ThemeElevationSection? Elevation = null,
    ThemeTypographySection? Typography = null,
    ThemeMotionSection? Motion = null,
    ThemeShapeSection? Shape = null,
    ThemeDensitySection? Density = null,
    ThemeSurfaceSection? Surface = null,
    ThemeComponentSection? Components = null,
    ThemeReaderSection? Reader = null);

/// <summary>
/// Declarative <c>meowchan-theme</c> v2 document with three explicit layers (basis palette, semantic roles and curated component whitelist),
/// independent format version (<c>version: 2</c>), token catalog version (<c>tokens: 1</c>) and package metadata (<c>meta</c>).
/// Supports both single-variant (<c>base</c>) and dual-variant (<c>variants.Dark/Light</c>) themes, plus lossless in-memory mapping from v1.
/// </summary>
internal sealed record ThemeTokenDocument(
    int SourceFormatVersion,
    int TokenCatalogVersion,
    ThemePackageMetadata Meta,
    ThemeTokenTheme DefaultBase,
    IReadOnlyDictionary<ThemeTokenTheme, ThemeVariantLayer> Variants,
    ThemeAssetsSection? Assets = null)
{
    internal bool HasVariant(ThemeTokenTheme theme) => Variants.ContainsKey(theme);
    internal ThemeVariantLayer? VariantOrNull(ThemeTokenTheme theme) => Variants.GetValueOrDefault(theme);

    internal IEnumerable<(string Path, bool DirectoryAllowed)> PackageAssetPaths()
    {
        if (Assets?.Icons is { } icons && IsPackReference(icons)) yield return (icons[5..], true);
        if (Assets?.Mascot is { } mascot && IsPackReference(mascot)) yield return (mascot[5..], true);
        foreach (ThemeVariantLayer layer in Variants.Values)
        {
            if (layer.Typography?.Ui?.Asset is { } ui) yield return (ui[5..], false);
            if (layer.Typography?.Reading?.Asset is { } reading) yield return (reading[5..], false);
            if (layer.Typography?.Mono?.Asset is { } mono) yield return (mono[5..], false);
        }
    }

    internal ThemeTokenDocument WithoutPackageAssets()
    {
        if (!PackageAssetPaths().Any()) return this;

        string? icons = IsPackReference(Assets?.Icons) ? null : Assets?.Icons;
        string? mascot = IsPackReference(Assets?.Mascot) ? null : Assets?.Mascot;
        return this with
        {
            Assets = icons == null && mascot == null ? null : new ThemeAssetsSection(icons, mascot),
            Variants = Variants.ToFrozenDictionary(pair => pair.Key, pair => WithoutBundledFonts(pair.Value)),
        };

        static ThemeVariantLayer WithoutBundledFonts(ThemeVariantLayer layer) => layer.Typography is { } type
            ? layer with { Typography = type with { Ui = LocalFont(type.Ui), Reading = LocalFont(type.Reading), Mono = LocalFont(type.Mono) } }
            : layer;

        static ThemeFontReference? LocalFont(ThemeFontReference? font) => font is { Source: "bundled" }
            ? font with { Source = "family", Asset = null }
            : font;
    }

    private static bool IsPackReference(string? value) => value?.StartsWith("pack:", StringComparison.Ordinal) == true;

    internal ThemeTokenDocument WithColors(ThemeTokenTheme theme, ThemeColorOverrides colors)
    {
        ThemeVariantLayer layer = Variants[theme];
        IReadOnlyDictionary<string, string> next = colors.For(theme);
        return ThemeColorOverrides.Same(layer.Colors, next) ? this : this with
        {
            Variants = Variants.ToDictionary(pair => pair.Key,
                pair => pair.Key == theme ? layer with { Colors = next } : pair.Value).ToFrozenDictionary()
        };
    }

    /// <summary>Maps an existing v1 theme file into a v2 document in memory without modifying or rewriting the source file.</summary>
    internal static ThemeTokenDocument FromV1(ThemeFileData v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var colors = v1.Overrides.For(v1.BaseTheme).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var layer = new ThemeVariantLayer(
            Palette: FrozenDictionary<string, string>.Empty,
            Colors: colors.ToFrozenDictionary(StringComparer.Ordinal));
        var variants = new Dictionary<ThemeTokenTheme, ThemeVariantLayer> { [v1.BaseTheme] = layer }.ToFrozenDictionary();
        string suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(v1.Name)).AsSpan(0, 6));
        string packageId = $"v1.{Slug(v1.Name)}.{suffix}";
        return new ThemeTokenDocument(
            SourceFormatVersion: DesignTokenContract.FormatVersionV1,
            TokenCatalogVersion: DesignTokenContract.TokenCatalogVersion,
            Meta: new ThemePackageMetadata(packageId, v1.Name, "1.0.0"),
            DefaultBase: v1.BaseTheme,
            Variants: variants);
    }

    private static string Slug(string name)
    {
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 48)];
        int written = 0;
        bool lastDash = true;
        foreach (char c in name)
        {
            if (written >= buffer.Length) break;
            if (char.IsAsciiLetterOrDigit(c))
            {
                buffer[written++] = char.ToLowerInvariant(c);
                lastDash = false;
            }
            else if (!lastDash)
            {
                buffer[written++] = '-';
                lastDash = true;
            }
        }
        while (written > 0 && buffer[written - 1] == '-') written--;
        return written == 0 ? "theme" : new string(buffer[..written]);
    }
}
