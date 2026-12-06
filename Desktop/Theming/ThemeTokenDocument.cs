using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;

namespace MeowChan.Desktop.Theming;

/// <summary>Severity of a v2 token document validation or resolution diagnostic.</summary>
public enum ThemeTokenDiagnosticSeverity { Warning, Error }

/// <summary>Machine-readable diagnostic codes for v2 theme parsing, validation and resolution.</summary>
public enum ThemeTokenDiagnosticCode
{
    InvalidFormat,
    UnsupportedFormatVersion,
    UnsupportedTokenCatalogVersion,
    TooLarge,
    TooManyEntries,
    DuplicateKey,
    InvalidType,
    InvalidValue,
    OutOfRange,
    UnknownField,
    MissingReference,
    AliasCycle,
    NonOpaqueColor,
    OuterChromeForbidden,
    ElevationShadowForbidden,
    InsufficientContrast,
    DeferredSection,
}

/// <summary>One structured diagnostic naming the exact token path that caused a warning or rejection.</summary>
public sealed record ThemeTokenDiagnostic(
    ThemeTokenDiagnosticSeverity Severity,
    string TokenPath,
    ThemeTokenDiagnosticCode Code,
    string Message)
{
    internal (double Value, double Minimum, double Maximum)? Range { get; init; }
}

/// <summary>Result of parsing and validating a v1/v2 theme document. Partially valid documents are never accepted.</summary>
internal sealed record ThemeTokenParseResult(
    ThemeTokenDocument? Document,
    IReadOnlyList<ThemeTokenDiagnostic> Diagnostics)
{
    internal bool Success => Document != null && !Diagnostics.Any(d => d.Severity == ThemeTokenDiagnosticSeverity.Error);
    internal IEnumerable<ThemeTokenDiagnostic> Errors => Diagnostics.Where(d => d.Severity == ThemeTokenDiagnosticSeverity.Error);
    internal IEnumerable<ThemeTokenDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == ThemeTokenDiagnosticSeverity.Warning);
}

/// <summary>
/// Bounded reader, strict validator and deterministic serializer for <c>meowchan-theme</c> v2 documents (and transparent v1 reader).
/// Duplicate keys, alias cycles, missing references, out-of-range values, non-opaque colors, outer-chrome overrides and E0..E3 shadows
/// fail atomically with token-path diagnostics; unknown optional fields in known v2 sections emit warnings for forward compatibility.
/// </summary>
internal static partial class ThemeTokenDocumentFile
{
    private static readonly FrozenSet<string> ForbiddenChromeFields = new[]
    {
        "window", "chrome", "windowchrome", "windowframe", "windowradius", "outerradius", "outercornerradius",
        "windowcornerradius", "outerwindowcornerradius", "titlebar",
        "captionbuttons", "windowdecorations", "styles", "xaml", "css", "include"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ForbiddenShadowElevationKeys = new[]
    {
        "e0", "e1", "e2", "e3", "e0.shadow", "e1.shadow", "e2.shadow", "e3.shadow"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static async Task<ThemeTokenParseResult> ReadAsync(
        Stream source,
        int maxBytes = DesignTokenBounds.ThemeFileLimitKiBDefault * 1024,
        int maxEntries = DesignTokenBounds.ThemeTokenMaxEntriesDefault,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        int boundedBytes = Math.Clamp(maxBytes, DesignTokenBounds.ThemeFileLimitKiBMinimum * 1024, DesignTokenBounds.ThemeFileLimitKiBMaximum * 1024);
        int boundedEntries = Math.Clamp(maxEntries, DesignTokenBounds.ThemeTokenMaxEntriesMinimum, DesignTokenBounds.ThemeTokenMaxEntriesMaximum);

        // Read one byte past the limit so non-seekable streams (such as document portals) obey the exact same ceiling.
        byte[] buffer = new byte[Math.Max(ThemeFile.MaximumBytes, boundedBytes) + 1];
        int length = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (length > 0 && source is FileStream)
            Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, length);
        if (length == buffer.Length)
            return Fail("$", ThemeTokenDiagnosticCode.TooLarge, $"Theme file exceeds the configured limit of {boundedBytes / 1024} KiB.");
        cancellationToken.ThrowIfCancellationRequested();
        return Parse(buffer.AsMemory(0, length), boundedEntries, boundedBytes);
    }

    internal static ThemeTokenParseResult Parse(
        ReadOnlyMemory<byte> bytes,
        int maxEntries = DesignTokenBounds.ThemeTokenMaxEntriesDefault,
        int maxBytes = DesignTokenBounds.ThemeFileLimitKiBDefault * 1024)
    {
        int boundedBytes = Math.Clamp(maxBytes, DesignTokenBounds.ThemeFileLimitKiBMinimum * 1024, DesignTokenBounds.ThemeFileLimitKiBMaximum * 1024);
        if (bytes.Length > Math.Max(ThemeFile.MaximumBytes, boundedBytes))
            return Fail("$", ThemeTokenDiagnosticCode.TooLarge, $"Theme file exceeds the configured limit of {boundedBytes / 1024} KiB.");
        int boundedEntries = Math.Clamp(maxEntries, DesignTokenBounds.ThemeTokenMaxEntriesMinimum, DesignTokenBounds.ThemeTokenMaxEntriesMaximum);
        ReadOnlyMemory<byte> json = bytes.Span.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes;
        var diagnostics = new List<ThemeTokenDiagnostic>();

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = DesignTokenBounds.MaxJsonDepth,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("$", ThemeTokenDiagnosticCode.InvalidType, "Theme document root must be a JSON object.");

            Dictionary<string, JsonElement> root = ReadObject(document.RootElement, "$", diagnostics);
            if (HasError(diagnostics)) return new(null, diagnostics.AsReadOnly());

            if (TryString(root, "format") != DesignTokenContract.FormatName)
                return Fail("format", ThemeTokenDiagnosticCode.InvalidFormat, $"Expected format \"{DesignTokenContract.FormatName}\".");

            if (!root.TryGetValue("version", out JsonElement versionEl) || versionEl.ValueKind != JsonValueKind.Number
                || !versionEl.TryGetInt32(out int version))
                return Fail("version", ThemeTokenDiagnosticCode.InvalidType, "Field \"version\" must be an integer.");

            if (version == DesignTokenContract.FormatVersionV1)
                return ParseV1Transparently(bytes, diagnostics);

            if (version != DesignTokenContract.FormatVersionV2)
                return Fail("version", ThemeTokenDiagnosticCode.UnsupportedFormatVersion,
                    $"Format version {version} is not supported (supported: 1 or {DesignTokenContract.FormatVersionV2}).");

            if (bytes.Length > boundedBytes)
                return Fail("$", ThemeTokenDiagnosticCode.TooLarge, $"Theme file exceeds the configured limit of {boundedBytes / 1024} KiB.");
            CheckNestedDuplicates(document.RootElement, "$", diagnostics);
            if (HasError(diagnostics)) return new(null, diagnostics.AsReadOnly());
            return ParseV2(root, boundedEntries, diagnostics);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return Fail("$", ThemeTokenDiagnosticCode.InvalidFormat, "Theme JSON could not be parsed.");
        }
    }

    internal static byte[] SerializeV2(ThemeTokenDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartObject();
        writer.WriteString("format", DesignTokenContract.FormatName);
        writer.WriteNumber("version", DesignTokenContract.FormatVersionV2);
        writer.WriteNumber("tokens", document.TokenCatalogVersion);

        writer.WriteStartObject("meta");
        writer.WriteString("id", document.Meta.Id);
        writer.WriteString("name", document.Meta.Name);
        writer.WriteString("version", document.Meta.Version);
        if (!string.IsNullOrWhiteSpace(document.Meta.Author)) writer.WriteString("author", document.Meta.Author);
        if (!string.IsNullOrWhiteSpace(document.Meta.License)) writer.WriteString("license", document.Meta.License);
        if (!string.IsNullOrWhiteSpace(document.Meta.MinApp)) writer.WriteString("minApp", document.Meta.MinApp);
        writer.WriteEndObject();

        if (document.Variants.Count == 1 && document.Variants.TryGetValue(document.DefaultBase, out ThemeVariantLayer? single))
        {
            writer.WriteString("base", ThemeKey(document.DefaultBase));
            WriteVariantSections(writer, single);
        }
        else
        {
            writer.WriteStartObject("variants");
            foreach (ThemeTokenTheme theme in new[] { ThemeTokenTheme.Dark, ThemeTokenTheme.Light })
            {
                if (!document.Variants.TryGetValue(theme, out ThemeVariantLayer? layer)) continue;
                writer.WriteStartObject(ThemeKey(theme));
                WriteVariantSections(writer, layer);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }

        if (document.Assets is { } assets && (assets.Icons != null || assets.Mascot != null))
        {
            writer.WriteStartObject("assets");
            if (assets.Icons != null) writer.WriteString("icons", assets.Icons);
            if (assets.Mascot != null) writer.WriteString("mascot", assets.Mascot);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.Flush();
        return output.WrittenSpan.ToArray();
    }

    private static void WriteVariantSections(Utf8JsonWriter writer, ThemeVariantLayer layer)
    {
        if (layer.Palette.Count > 0)
        {
            writer.WriteStartObject("palette");
            foreach (var (key, value) in layer.Palette.OrderBy(p => p.Key, StringComparer.Ordinal))
                writer.WriteString(key, value);
            writer.WriteEndObject();
        }
        if (layer.Colors.Count > 0)
        {
            writer.WriteStartObject("colors");
            foreach (var (key, value) in layer.Colors.OrderBy(p => p.Key, StringComparer.Ordinal))
                writer.WriteString(key, value);
            writer.WriteEndObject();
        }
        if (layer.Elevation is { } elevation)
        {
            writer.WriteStartObject("elevation");
            if (elevation.Profile is { } profile) writer.WriteString("profile", ProfileName(profile));
            foreach (ElevationLevel level in Enum.GetValues<ElevationLevel>())
                if (elevation.Surfaces.TryGetValue(level, out string? hex))
                    writer.WriteString(ElevationKey(level), hex);
            if (elevation.TextPrimary != null) writer.WriteString("text.primary", elevation.TextPrimary);
            if (elevation.TextSecondary != null) writer.WriteString("text.secondary", elevation.TextSecondary);
            if (elevation.TextTertiary != null) writer.WriteString("text.tertiary", elevation.TextTertiary);
            writer.WriteEndObject();
        }
        if (layer.Typography is { } type)
        {
            writer.WriteStartObject("type");
            WriteFont(writer, "ui", type.Ui, type.UiFontFamily, type.UiScale);
            WriteFont(writer, "reading", type.Reading, type.ReadingFontFamily, null);
            WriteFont(writer, "mono", type.Mono, type.MonoFontFamily, null);
            writer.WriteEndObject();
        }
        if (layer.Motion is { } motion)
        {
            writer.WriteStartObject("motion");
            if (motion.Scale is { } motionScale) writer.WriteNumber("scale", motionScale);
            if (motion.Easing is { } easing) writer.WriteString("easing", MotionEasingCurve.For(easing).Name);
            writer.WriteEndObject();
        }
        if (layer.Shape is { } shape)
        {
            writer.WriteStartObject("shape");
            if (shape.Scale is { } shapeScale) writer.WriteNumber("scale", shapeScale);
            if (shape.KeepPill is { } keepPill)
            {
                writer.WriteStartObject("overrides");
                writer.WriteString("pill", keepPill ? "keep" : "scale");
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        if (layer.Density is { } density)
        {
            writer.WriteStartObject("density");
            if (density.Preset is { } preset) writer.WriteString("preset", DensityName(preset));
            if (density.Scale is { } densityScale) writer.WriteNumber("scale", densityScale);
            writer.WriteEndObject();
        }
        if (layer.Surface is { } surface && surface.TintHint is { } tintHint)
        {
            writer.WriteStartObject("surface");
            writer.WriteNumber("tintHint", tintHint);
            writer.WriteEndObject();
        }
        if (layer.Components is { } components)
        {
            writer.WriteStartObject("components");
            if (components.SelectionTintOpacity is { } opacity) writer.WriteNumber("selectionTintOpacity", opacity);
            if (components.SelectionBarWidthDip is { } bar) writer.WriteNumber("selectionBarWidth", bar);
            if (components.FocusRingWidthDip is { } ring) writer.WriteNumber("focusRingWidth", ring);
            if (components.CardBorderDip is { } border) writer.WriteNumber("cardBorder", border);
            if (components.TagPillShape is { } pill) writer.WriteString("tagPillShape", pill);
            writer.WriteEndObject();
        }
        if (layer.Reader is { } reader)
        {
            writer.WriteStartObject("reader");
            if (reader.Mode != null) writer.WriteString("mode", reader.Mode);
            if (reader.Colors.Count > 0)
            {
                // Canonical output preserves the resolved aliases as palette references.
                writer.WriteStartObject("colors");
                foreach (var (key, hex) in reader.Colors.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    string alias = layer.Palette.Where(pair => pair.Value == hex).Select(pair => pair.Key).Order(StringComparer.Ordinal).First();
                    writer.WriteString(key, "{palette." + alias + "}");
                }
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
    }

    private static ThemeTokenParseResult ParseV1Transparently(ReadOnlyMemory<byte> bytes, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (bytes.Length > ThemeFile.MaximumBytes)
            return Fail("$", ThemeTokenDiagnosticCode.TooLarge, $"v1 theme file exceeds the v1 limit of {ThemeFile.MaximumBytes / 1024} KiB.");
        try
        {
            return new ThemeTokenParseResult(ThemeTokenDocument.FromV1(ThemeFile.ParseV1(bytes)), diagnostics.AsReadOnly());
        }
        catch (ThemeFileException error)
        {
            ThemeTokenDiagnosticCode code = error.Reason switch
            {
                ThemeFileError.TooLarge => ThemeTokenDiagnosticCode.TooLarge,
                ThemeFileError.UnsupportedVersion => ThemeTokenDiagnosticCode.UnsupportedFormatVersion,
                _ => ThemeTokenDiagnosticCode.InvalidFormat
            };
            return Fail("$", code, "Invalid v1 theme document.");
        }
    }

    private static ThemeTokenParseResult ParseV2(Dictionary<string, JsonElement> root, int maxEntries, List<ThemeTokenDiagnostic> diagnostics)
    {
        // Reject forbidden outer-chrome/code-injection fields immediately at root.
        foreach (string key in root.Keys)
        {
            if (ForbiddenChromeFields.Contains(key))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, key, ThemeTokenDiagnosticCode.OuterChromeForbidden,
                    $"\"{key}\" cannot be set by a theme; outer window shape and chrome are owned by WindowChrome."));
        }

        if (!root.TryGetValue("tokens", out JsonElement tokensEl) || tokensEl.ValueKind != JsonValueKind.Number
            || !tokensEl.TryGetInt32(out int tokenCatalogVersion))
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "tokens", ThemeTokenDiagnosticCode.InvalidType,
                "Field \"tokens\" must be an integer catalog version."));
            return new(null, diagnostics.AsReadOnly());
        }
        if (tokenCatalogVersion < DesignTokenContract.MinimumTokenCatalogVersion || tokenCatalogVersion > DesignTokenContract.TokenCatalogVersion)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "tokens", ThemeTokenDiagnosticCode.UnsupportedTokenCatalogVersion,
                $"Token catalog version {tokenCatalogVersion} is not supported (supported: {DesignTokenContract.TokenCatalogVersion})."));
            return new(null, diagnostics.AsReadOnly());
        }

        ThemePackageMetadata? meta = ParseMeta(root, diagnostics);

        bool hasBase = root.ContainsKey("base");
        bool hasVariants = root.ContainsKey("variants");
        if (hasBase == hasVariants)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "$", ThemeTokenDiagnosticCode.InvalidValue,
                "Specify either \"base\" (single variant) or \"variants\" (Dark/Light map), but not both."));
            return new(null, diagnostics.AsReadOnly());
        }

        int entryCount = 0;
        var variants = new Dictionary<ThemeTokenTheme, ThemeVariantLayer>();
        ThemeTokenTheme defaultBase = ThemeTokenTheme.Dark;

        if (hasBase)
        {
            if (!TryParseThemeBase(TryString(root, "base"), out ThemeTokenTheme baseTheme))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "base", ThemeTokenDiagnosticCode.InvalidValue,
                    "Field \"base\" must be \"Dark\" or \"Light\"."));
            }
            else
            {
                defaultBase = baseTheme;
                ThemeVariantLayer layer = ParseVariantLayer(root, "$", ref entryCount, maxEntries, diagnostics, isRootSingleVariant: true);
                variants[baseTheme] = layer;
            }
        }
        else
        {
            JsonElement variantsEl = root["variants"];
            if (variantsEl.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "variants", ThemeTokenDiagnosticCode.InvalidType,
                    "Field \"variants\" must be an object with \"Dark\" and \"Light\"."));
            }
            else
            {
                Dictionary<string, JsonElement> variantMap = ReadObject(variantsEl, "variants", diagnostics);
                if (variantMap.Count != 2)
                {
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "variants", ThemeTokenDiagnosticCode.InvalidValue,
                        "\"variants\" must declare both \"Dark\" and \"Light\"."));
                }
                foreach (var (variantKey, value) in variantMap)
                {
                    if (!TryParseThemeBase(variantKey, out ThemeTokenTheme theme))
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "variants." + variantKey, ThemeTokenDiagnosticCode.InvalidValue,
                            $"Unknown variant \"{variantKey}\"; expected \"Dark\" or \"Light\"."));
                        continue;
                    }
                    if (value.ValueKind != JsonValueKind.Object)
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "variants." + variantKey, ThemeTokenDiagnosticCode.InvalidType,
                            $"Variant \"{variantKey}\" must be a JSON object."));
                        continue;
                    }
                    Dictionary<string, JsonElement> layerFields = ReadObject(value, "variants." + variantKey, diagnostics);
                    if (variants.ContainsKey(theme))
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "variants." + variantKey, ThemeTokenDiagnosticCode.DuplicateKey,
                            "The same variant was declared twice."));
                        continue;
                    }
                    variants.Add(theme, ParseVariantLayer(layerFields, "variants." + variantKey, ref entryCount, maxEntries, diagnostics, isRootSingleVariant: false));
                }
                defaultBase = variants.ContainsKey(ThemeTokenTheme.Dark) ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            }
        }

        ThemeAssetsSection? assets = ParseAssets(root, diagnostics);
        bool hasPackageAssets = assets?.Icons?.StartsWith("pack:", StringComparison.Ordinal) == true
            || assets?.Mascot?.StartsWith("pack:", StringComparison.Ordinal) == true
            || variants.Values.Any(layer => layer.Typography is { } type
                && (type.Ui?.Source == "bundled" || type.Reading?.Source == "bundled" || type.Mono?.Source == "bundled"));
        if (assets?.Icons is { } iconRef && iconRef != "builtin:feather") WarnDeferred("assets.icons", diagnostics);
        if (assets?.Mascot != null) WarnDeferred("assets.mascot", diagnostics);
        foreach (var (theme, layer) in variants)
        {
            string prefix = hasBase ? "" : "variants." + theme + ".";
            if (layer.Typography is { } type)
            {
                if (type.Ui != null || type.UiFontFamily != null) WarnDeferred(prefix + "type.ui.source", diagnostics);
                if (type.Reading != null || type.ReadingFontFamily != null) WarnDeferred(prefix + "type.reading", diagnostics);
                if (type.Mono != null || type.MonoFontFamily != null) WarnDeferred(prefix + "type.mono", diagnostics);
            }
            if (layer.Components?.CardBorderDip != null) WarnDeferred(prefix + "components.cardBorder", diagnostics);
            if (layer.Components?.TagPillShape != null) WarnDeferred(prefix + "components.tagPillShape", diagnostics);
        }
        if (hasPackageAssets && meta?.License == null)
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "meta.license", ThemeTokenDiagnosticCode.InvalidValue,
                "A theme referencing package assets must declare their license."));

        // Warn on unknown optional top-level fields (forward compatibility) unless already rejected as forbidden chrome.
        string[] knownRoot = hasBase
            ? ["format", "version", "tokens", "meta", "base", "palette", "colors", "elevation", "type", "typography", "motion", "shape", "density", "surface", "components", "reader", "assets"]
            : ["format", "version", "tokens", "meta", "variants", "assets"];
        foreach (string key in root.Keys)
        {
            if (ForbiddenChromeFields.Contains(key) || knownRoot.Contains(key, StringComparer.Ordinal)) continue;
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, key, ThemeTokenDiagnosticCode.UnknownField,
                $"Unknown optional field \"{key}\" was ignored."));
        }

        if (HasError(diagnostics) || meta == null || variants.Count == 0)
            return new(null, diagnostics.AsReadOnly());

        var parsed = new ThemeTokenDocument(
            SourceFormatVersion: DesignTokenContract.FormatVersionV2,
            TokenCatalogVersion: tokenCatalogVersion,
            Meta: meta,
            DefaultBase: defaultBase,
            Variants: variants.ToFrozenDictionary(),
            Assets: assets);
        return new(parsed, diagnostics.AsReadOnly());
    }

    private static void WarnDeferred(string path, List<ThemeTokenDiagnostic> diagnostics) =>
        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path, ThemeTokenDiagnosticCode.DeferredSection,
            "This version retains the field for export and uses the built-in appearance."));

    private static ThemePackageMetadata? ParseMeta(Dictionary<string, JsonElement> root, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!root.TryGetValue("meta", out JsonElement metaEl) || metaEl.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "meta", ThemeTokenDiagnosticCode.InvalidType,
                "Field \"meta\" is required and must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> meta = ReadObject(metaEl, "meta", diagnostics);
        string? id = ValidateBoundedString(meta, "id", "meta.id", required: true, DesignTokenBounds.MaxPackageIdLength, diagnostics);
        string? rawName = TryString(meta, "name");
        if (!UserThemeLibrary.TryNormalizeName(rawName, out string name))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "meta.name", ThemeTokenDiagnosticCode.InvalidValue,
                "Field \"meta.name\" must be 1..80 printable characters on a single line."));
        string? pkgVersion = ValidateBoundedString(meta, "version", "meta.version", required: true, DesignTokenBounds.MaxVersionLength, diagnostics);
        string? author = ValidateBoundedString(meta, "author", "meta.author", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? license = ValidateBoundedString(meta, "license", "meta.license", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? minApp = ValidateBoundedString(meta, "minApp", "meta.minApp", required: false, DesignTokenBounds.MaxVersionLength, diagnostics);

        if (id != null && !IsValidPackageId(id))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "meta.id", ThemeTokenDiagnosticCode.InvalidValue,
                "Field \"meta.id\" must use lowercase ASCII letters, digits, '.', '-' or '_' (no whitespace or path separators)."));

        string[] knownMeta = ["id", "name", "version", "author", "license", "minApp"];
        foreach (string key in meta.Keys)
        {
            if (knownMeta.Contains(key, StringComparer.Ordinal)) continue;
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, "meta." + key, ThemeTokenDiagnosticCode.UnknownField,
                $"Unknown optional metadata field \"meta.{key}\" was ignored."));
        }

        return id != null && pkgVersion != null && name.Length > 0
            ? new ThemePackageMetadata(id, name, pkgVersion, author, license, minApp)
            : null;
    }

    private static ThemeVariantLayer ParseVariantLayer(
        Dictionary<string, JsonElement> scope,
        string prefix,
        ref int entryCount,
        int maxEntries,
        List<ThemeTokenDiagnostic> diagnostics,
        bool isRootSingleVariant)
    {
        string PathOf(string field) => prefix == "$" ? field : prefix + "." + field;

        foreach (string key in scope.Keys)
        {
            if (!isRootSingleVariant && ForbiddenChromeFields.Contains(key))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf(key), ThemeTokenDiagnosticCode.OuterChromeForbidden,
                    $"\"{PathOf(key)}\" cannot be set by a theme; outer window chrome is immutable."));
        }

        // Layer 1: raw basis palette (may contain alias references resolved with cycle detection).
        var rawPalette = new Dictionary<string, string>(StringComparer.Ordinal);
        if (scope.TryGetValue("palette", out JsonElement paletteEl))
        {
            if (paletteEl.ValueKind != JsonValueKind.Object)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("palette"), ThemeTokenDiagnosticCode.InvalidType,
                    $"\"{PathOf("palette")}\" must be a JSON object."));
            else
            {
                foreach (var (key, value) in ReadObject(paletteEl, PathOf("palette"), diagnostics))
                {
                    if (!CountEntry(ref entryCount, maxEntries, PathOf("palette." + key), diagnostics)) break;
                    if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("palette." + key), ThemeTokenDiagnosticCode.InvalidType,
                            $"Palette entry \"{key}\" must be a hex color or alias string."));
                        continue;
                    }
                    if (key.Length is 0 or > 80 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("palette." + key), ThemeTokenDiagnosticCode.InvalidValue,
                            "Palette keys must use ASCII letters, digits, '.', '-' or '_'."));
                        continue;
                    }
                    rawPalette[key] = value.GetString()!.Trim();
                }
            }
        }

        Dictionary<string, string> resolvedPalette = ResolvePalette(rawPalette, PathOf("palette"), diagnostics);
        var referencePalette = resolvedPalette.Where(pair => !TryExtractAlias(rawPalette[pair.Key], out _))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        // Layer 2: Workspace.* semantic color seeds.
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (scope.TryGetValue("colors", out JsonElement colorsEl))
        {
            if (colorsEl.ValueKind != JsonValueKind.Object)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("colors"), ThemeTokenDiagnosticCode.InvalidType,
                    $"\"{PathOf("colors")}\" must be a JSON object."));
            else
            {
                foreach (var (key, value) in ReadObject(colorsEl, PathOf("colors"), diagnostics))
                {
                    if (!CountEntry(ref entryCount, maxEntries, PathOf("colors." + key), diagnostics)) break;
                    if (key == "Workspace.CaptionCloseEdge")
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("colors." + key), ThemeTokenDiagnosticCode.OuterChromeForbidden,
                            "Caption button colors are owned by WindowChrome."));
                        continue;
                    }
                    if (!ThemeTokens.Seeds.Contains(key))
                    {
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, PathOf("colors." + key), ThemeTokenDiagnosticCode.UnknownField,
                            $"Unknown color seed \"{key}\" was ignored."));
                        continue;
                    }
                    if (TryResolveOpaqueColor(value, referencePalette, PathOf("colors." + key), diagnostics, out string hex))
                        colors[key] = hex;
                }
            }
        }

        // Layer 2: Elevation E0..E5 + text hierarchy + shadow profile.
        ThemeElevationSection? elevation = ParseElevation(scope, PathOf("elevation"), referencePalette, ref entryCount, maxEntries, diagnostics);

        // Layer 2: Typography scale & optional families.
        ThemeTypographySection? typography = ParseTypography(scope, PathOf("typography"), diagnostics);
        if (scope.TryGetValue("type", out JsonElement typeEl))
        {
            if (typography != null)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, PathOf("type"), ThemeTokenDiagnosticCode.InvalidValue,
                    "Use a single typography section."));
            typography = ParseType(typeEl, PathOf("type"), diagnostics);
        }

        // Layer 2: Motion scale & easing preset.
        ThemeMotionSection? motion = ParseMotion(scope, PathOf("motion"), diagnostics);

        // Layer 2: Shape inner radius scale.
        ThemeShapeSection? shape = ParseShape(scope, PathOf("shape"), diagnostics);

        // Layer 2: Density preset & scale.
        ThemeDensitySection? density = ParseDensity(scope, PathOf("density"), diagnostics);

        // Layer 2: Surface tint hint.
        ThemeSurfaceSection? surface = ParseSurface(scope, PathOf("surface"), diagnostics);

        // Layer 3: Curated component whitelist.
        ThemeComponentSection? components = ParseComponents(scope, PathOf("components"), diagnostics);

        // Optional Reader mode hint (never overwrites an explicit user Reader preset at runtime).
        ThemeReaderSection? reader = ParseReader(scope, PathOf("reader"), referencePalette, ref entryCount, maxEntries, diagnostics);

        if (!isRootSingleVariant)
        {
            string[] knownVariant = ["palette", "colors", "elevation", "type", "typography", "motion", "shape", "density", "surface", "components", "reader"];
            foreach (string key in scope.Keys)
            {
                if (ForbiddenChromeFields.Contains(key) || knownVariant.Contains(key, StringComparer.Ordinal)) continue;
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, PathOf(key), ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{PathOf(key)}\" was ignored."));
            }
        }

        return new ThemeVariantLayer(
            Palette: resolvedPalette.ToFrozenDictionary(StringComparer.Ordinal),
            Colors: colors.ToFrozenDictionary(StringComparer.Ordinal),
            Elevation: elevation,
            Typography: typography,
            Motion: motion,
            Shape: shape,
            Density: density,
            Surface: surface,
            Components: components,
            Reader: reader);
    }

    private static Dictionary<string, string> ResolvePalette(
        Dictionary<string, string> rawPalette,
        string palettePath,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in rawPalette.Keys)
        {
            if (ResolvePaletteEntry(key, rawPalette, [], palettePath, diagnostics) is { } hex)
                resolved.Add(key, hex);
        }
        return resolved;
    }

    private static string? ResolvePaletteEntry(
        string key,
        Dictionary<string, string> rawPalette,
        List<string> chain,
        string palettePath,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (chain.Contains(key, StringComparer.Ordinal))
        {
            string cycle = string.Join(" -> ", chain.Append(key));
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, palettePath + "." + key, ThemeTokenDiagnosticCode.AliasCycle,
                $"Alias cycle detected in palette: {cycle}."));
            return null;
        }
        if (chain.Count >= DesignTokenBounds.MaxAliasDepth)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, palettePath + "." + key, ThemeTokenDiagnosticCode.AliasCycle,
                $"Alias nesting depth exceeds {DesignTokenBounds.MaxAliasDepth} at \"{palettePath}.{key}\"."));
            return null;
        }

        string raw = rawPalette[key];
        if (TryExtractAlias(raw, out string? target))
        {
            if (!target.StartsWith("palette.", StringComparison.Ordinal))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, palettePath + "." + key, ThemeTokenDiagnosticCode.MissingReference,
                    $"Palette alias \"{raw}\" must reference \"{{palette.<name>}}\"."));
                return null;
            }
            string refKey = target["palette.".Length..];
            if (!rawPalette.ContainsKey(refKey))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, palettePath + "." + key, ThemeTokenDiagnosticCode.MissingReference,
                    $"Palette entry \"{key}\" references missing palette key \"{refKey}\"."));
                return null;
            }
            chain.Add(key);
            return ResolvePaletteEntry(refKey, rawPalette, chain, palettePath, diagnostics);
        }

        if (!TryNormalizeOpaqueOrReport(raw, palettePath + "." + key, diagnostics, out string hex))
            return null;
        return hex;
    }

    private static ThemeElevationSection? ParseElevation(
        Dictionary<string, JsonElement> scope,
        string path,
        Dictionary<string, string> palette,
        ref int entryCount,
        int maxEntries,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("elevation", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        ElevationProfile? profile = null;
        var surfaces = new Dictionary<ElevationLevel, string>();
        string? textPrimary = null, textSecondary = null, textTertiary = null;

        foreach (var (key, value) in fields)
        {
            string entryPath = path + "." + key;
            if (key == "profile")
            {
                if (value.ValueKind != JsonValueKind.String || !TryParseProfile(value.GetString(), out ElevationProfile parsedProfile))
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, entryPath, ThemeTokenDiagnosticCode.InvalidValue,
                        $"\"{entryPath}\" must be \"flat\", \"subtle\" or \"standard\"."));
                else profile = parsedProfile;
                continue;
            }
            if (ForbiddenShadowElevationKeys.Contains(key) && key.Contains("shadow", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, entryPath, ThemeTokenDiagnosticCode.ElevationShadowForbidden,
                    $"\"{entryPath}\" is forbidden: shadows are allowed only on own E4/E5 overlay and modal surfaces."));
                continue;
            }
            if (key == "shadows")
            {
                if (value.ValueKind != JsonValueKind.Object)
                {
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, entryPath, ThemeTokenDiagnosticCode.InvalidType,
                        $"\"{entryPath}\" must be a JSON object."));
                    continue;
                }
                foreach (var (shadowKey, _) in ReadObject(value, entryPath, diagnostics))
                {
                    if (ForbiddenShadowElevationKeys.Contains(shadowKey))
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, entryPath + "." + shadowKey,
                            ThemeTokenDiagnosticCode.ElevationShadowForbidden,
                            $"Shadows on {shadowKey.ToUpperInvariant()} are forbidden; only own E4/E5 surfaces may carry a shadow."));
                    else
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, entryPath + "." + shadowKey,
                            ThemeTokenDiagnosticCode.UnknownField,
                            $"Custom shadow field \"{entryPath}.{shadowKey}\" is controlled by \"elevation.profile\" and was ignored."));
                }
                continue;
            }
            if (TryParseElevationLevel(key, out ElevationLevel level))
            {
                if (!CountEntry(ref entryCount, maxEntries, entryPath, diagnostics)) continue;
                if (TryResolveOpaqueColor(value, palette, entryPath, diagnostics, out string hex))
                    surfaces[level] = hex;
                continue;
            }
            if (key is "text.primary" or "text.secondary" or "text.tertiary")
            {
                if (!CountEntry(ref entryCount, maxEntries, entryPath, diagnostics)) continue;
                if (TryResolveOpaqueColor(value, palette, entryPath, diagnostics, out string hex))
                {
                    if (key == "text.primary") textPrimary = hex;
                    else if (key == "text.secondary") textSecondary = hex;
                    else textTertiary = hex;
                }
                continue;
            }
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, entryPath, ThemeTokenDiagnosticCode.UnknownField,
                $"Unknown optional field \"{entryPath}\" was ignored."));
        }
        return new ThemeElevationSection(profile, surfaces.ToFrozenDictionary(), textPrimary, textSecondary, textTertiary);
    }

    private static ThemeTypographySection? ParseTypography(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("typography", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        double? scale = ReadBoundedDouble(fields, "scale", path + ".scale",
            DesignTokenBounds.TypeThemeScaleMin, DesignTokenBounds.TypeThemeScaleMax, diagnostics);
        string? uiFamily = ValidateBoundedString(fields, "uiFamily", path + ".uiFamily", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? readingFamily = ValidateBoundedString(fields, "readingFamily", path + ".readingFamily", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? monoFamily = ValidateBoundedString(fields, "monoFamily", path + ".monoFamily", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);

        foreach (var (key, family) in new[] { ("uiFamily", uiFamily), ("readingFamily", readingFamily), ("monoFamily", monoFamily) })
            if (family != null && !IsFontFamily(family))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + "." + key, ThemeTokenDiagnosticCode.InvalidValue,
                    "Expected a printable font family name."));

        // Guard against bold (700) or chrome italics in typography overrides.
        if (fields.TryGetValue("italicInChrome", out JsonElement italicEl))
        {
            if (italicEl.ValueKind != JsonValueKind.False)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".italicInChrome", ThemeTokenDiagnosticCode.InvalidValue,
                    "Italic text in chrome is disallowed by the UIX-10 typography contract."));
        }

        string[] known = ["scale", "uiFamily", "readingFamily", "monoFamily", "italicInChrome"];
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
        return new ThemeTypographySection(scale, uiFamily, readingFamily, monoFamily);
    }

    private static ThemeMotionSection? ParseMotion(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("motion", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        double? scale = ReadBoundedDouble(fields, "scale", path + ".scale",
            DesignTokenBounds.MotionScaleMin, DesignTokenBounds.MotionScaleMax, diagnostics);
        MotionEasingPreset? easing = null;
        if (fields.TryGetValue("easing", out JsonElement easingEl))
        {
            if (easingEl.ValueKind != JsonValueKind.String || !MotionEasingCurve.TryParsePreset(easingEl.GetString(), out MotionEasingPreset parsed))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".easing", ThemeTokenDiagnosticCode.InvalidValue,
                    $"\"{path}.easing\" must be \"standard\", \"cubicOut\" or \"linear\" (spring curves are disallowed)."));
            else easing = parsed;
        }
        string[] known = ["scale", "easing"];
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
        return new ThemeMotionSection(scale, easing);
    }

    private static ThemeShapeSection? ParseShape(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("shape", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        foreach (string key in fields.Keys)
        {
            if (ForbiddenChromeFields.Contains(key))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + "." + key, ThemeTokenDiagnosticCode.OuterChromeForbidden,
                    $"\"{path}.{key}\" is forbidden; outer window corners stay 0 DIP."));
        }
        double? scale = ReadBoundedDouble(fields, "scale", path + ".scale",
            DesignTokenBounds.ShapeScaleMin, DesignTokenBounds.ShapeScaleMax, diagnostics);
        bool? keepPill = null;
        if (fields.TryGetValue("keepPill", out JsonElement pillEl))
        {
            if (pillEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".keepPill", ThemeTokenDiagnosticCode.InvalidType,
                    $"\"{path}.keepPill\" must be a boolean."));
            else keepPill = pillEl.GetBoolean();
        }
        if (fields.TryGetValue("overrides", out JsonElement overrides))
        {
            Dictionary<string, JsonElement> shapeOverrides = ReadSection(overrides, path + ".overrides", diagnostics);
            string? pill = ReadChoice(shapeOverrides, "pill", path + ".overrides", ["keep", "scale"], diagnostics);
            if (keepPill.HasValue)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".overrides.pill", ThemeTokenDiagnosticCode.InvalidValue,
                    "The pill override was specified twice."));
            if (pill != null) keepPill = pill == "keep";
            WarnUnknown(shapeOverrides, path + ".overrides", ["pill"], diagnostics);
        }
        string[] known = ["scale", "keepPill", "overrides"];
        foreach (string key in fields.Keys)
            if (!ForbiddenChromeFields.Contains(key) && !known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
        return new ThemeShapeSection(scale, keepPill);
    }

    private static ThemeDensitySection? ParseDensity(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("density", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        DensityPreset? preset = null;
        if (fields.TryGetValue("preset", out JsonElement presetEl))
        {
            if (presetEl.ValueKind != JsonValueKind.String || !TryParseDensityPreset(presetEl.GetString(), out DensityPreset parsed))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".preset", ThemeTokenDiagnosticCode.InvalidValue,
                    $"\"{path}.preset\" must be \"compact\", \"normal\" or \"comfortable\"."));
            else preset = parsed;
        }
        double? scale = ReadBoundedDouble(fields, "scale", path + ".scale",
            DesignTokenBounds.DensityScaleMin, DesignTokenBounds.DensityScaleMax, diagnostics);
        string[] known = ["preset", "scale"];
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
        return new ThemeDensitySection(preset, scale);
    }

    private static ThemeSurfaceSection? ParseSurface(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("surface", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        double? tintHint = ReadBoundedDouble(fields, "tintHint", path + ".tintHint",
            DesignTokenBounds.SurfaceTintHintMin, DesignTokenBounds.SurfaceTintHintMax, diagnostics);
        foreach (string key in fields.Keys)
            if (key != "tintHint")
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
        return new ThemeSurfaceSection(tintHint);
    }

    private static ThemeComponentSection? ParseComponents(
        Dictionary<string, JsonElement> scope,
        string path,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("components", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, path, diagnostics);
        double? tintOpacity = ReadBoundedDouble(fields, "selectionTintOpacity", path + ".selectionTintOpacity",
            DesignTokenBounds.SelectionTintOpacityMin, DesignTokenBounds.SelectionTintOpacityMax, diagnostics);
        double? barWidth = ReadBoundedDouble(fields, "selectionBarWidth", path + ".selectionBarWidth", 1.0, 4.0, diagnostics);
        double? focusWidth = ReadBoundedDouble(fields, "focusRingWidth", path + ".focusRingWidth", 1.0, 4.0, diagnostics);

        double? cardBorder = ReadBoundedDouble(fields, "cardBorder", path + ".cardBorder", 0, 4, diagnostics);
        string? tagPill = ReadChoice(fields, "tagPillShape", path, ["pill", "square"], diagnostics);

        string[] known = ["selectionTintOpacity", "selectionBarWidth", "focusRingWidth", "cardBorder", "tagPillShape"];
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional component field \"{path}.{key}\" was ignored."));
        return new ThemeComponentSection(tintOpacity, barWidth, focusWidth, cardBorder, tagPill);
    }

    private static ThemeReaderSection? ParseReader(Dictionary<string, JsonElement> scope, string path,
        Dictionary<string, string> palette, ref int entryCount, int maxEntries, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!scope.TryGetValue("reader", out JsonElement element)) return null;
        Dictionary<string, JsonElement> fields = ReadSection(element, path, diagnostics);
        string? mode = ReadChoice(fields, "mode", path, [ReaderPalette.AppTheme], diagnostics);
        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (fields.TryGetValue("colors", out JsonElement colorsEl))
        {
            foreach (var (key, value) in ReadSection(colorsEl, path + ".colors", diagnostics))
            {
                string colorPath = path + ".colors." + key;
                if (!CountEntry(ref entryCount, maxEntries, colorPath, diagnostics)) break;
                if (!key.StartsWith("Reader.", StringComparison.Ordinal) || !ThemeTokens.ForTheme(ThemeTokenTheme.Dark).Mirrors.ContainsKey(key))
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, colorPath, ThemeTokenDiagnosticCode.UnknownField,
                        $"Unknown Reader role \"{key}\" was ignored."));
                else if (value.ValueKind != JsonValueKind.String || !TryExtractAlias(value.GetString()!, out _))
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, colorPath, ThemeTokenDiagnosticCode.InvalidValue,
                        "Reader colors must reference palette roles."));
                else if (TryResolveOpaqueColor(value, palette, colorPath, diagnostics, out string hex))
                    colors.Add(key, hex);
            }
        }
        WarnUnknown(fields, path, ["mode", "colors"], diagnostics);
        return new ThemeReaderSection(mode, colors.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static ThemeAssetsSection? ParseAssets(Dictionary<string, JsonElement> root, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!root.TryGetValue("assets", out JsonElement element)) return null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "assets", ThemeTokenDiagnosticCode.InvalidType,
                "Field \"assets\" must be a JSON object."));
            return null;
        }
        Dictionary<string, JsonElement> fields = ReadObject(element, "assets", diagnostics);
        string? icons = ValidateBoundedString(fields, "icons", "assets.icons", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? mascot = ValidateBoundedString(fields, "mascot", "assets.mascot", required: false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        if (icons != null && icons != "builtin:feather" && !IsPackageReference(icons))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "assets.icons", ThemeTokenDiagnosticCode.InvalidValue, "Expected builtin:feather or a package-relative reference."));
        if (mascot != null && !IsPackageReference(mascot) && mascot is not ("builtin:mila" or "builtin:simba"))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, "assets.mascot", ThemeTokenDiagnosticCode.InvalidValue, "Expected a built-in mascot or a package-relative reference."));
        string[] known = ["icons", "mascot"];
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, "assets." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"assets.{key}\" was ignored."));
        return new ThemeAssetsSection(icons, mascot);
    }

    private static bool TryResolveOpaqueColor(
        JsonElement value,
        Dictionary<string, string> palette,
        string path,
        List<ThemeTokenDiagnostic> diagnostics,
        out string hex)
    {
        hex = string.Empty;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } raw)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be an opaque #RRGGBB color or \"{{palette.<name>}}\" reference."));
            return false;
        }
        string trimmed = raw.Trim();
        if (TryExtractAlias(trimmed, out string? target))
        {
            if (!target.StartsWith("palette.", StringComparison.Ordinal))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.MissingReference,
                    $"Alias \"{trimmed}\" at \"{path}\" must reference \"{{palette.<name>}}\"."));
                return false;
            }
            string paletteKey = target["palette.".Length..];
            if (!palette.TryGetValue(paletteKey, out string? resolved))
            {
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.MissingReference,
                    $"\"{path}\" references missing palette token \"{paletteKey}\"."));
                return false;
            }
            hex = resolved;
            return true;
        }
        return TryNormalizeOpaqueOrReport(trimmed, path, diagnostics, out hex);
    }

    private static bool TryNormalizeOpaqueOrReport(string raw, string path, List<ThemeTokenDiagnostic> diagnostics, out string hex)
    {
        if (raw.Length == 7 && ThemeColorOverrides.TryNormalizeOpaqueHex(raw, out hex)) return true;
        hex = string.Empty;
        if (ThemeColorOverrides.TryNormalizeHex(raw, out _))
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.NonOpaqueColor,
                $"\"{path}\" must be an opaque #RRGGBB color (alpha belongs in surface.tintHint, not color seeds)."));
            return false;
        }
        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidValue,
            $"\"{path}\" is not a valid #RRGGBB hex color."));
        return false;
    }

    private static double? ReadBoundedDouble(
        Dictionary<string, JsonElement> fields,
        string key,
        string path,
        double min,
        double max,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!fields.TryGetValue(key, out JsonElement value)) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number) || !double.IsFinite(number))
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"\"{path}\" must be a finite number."));
            return null;
        }
        if (number < min || number > max)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.OutOfRange,
                string.Create(CultureInfo.InvariantCulture, $"\"{path}\" value {number:0.###} is outside allowed range [{min:0.###}, {max:0.###}]."))
                { Range = (number, min, max) });
            return null;
        }
        return number;
    }

    private static string? ValidateBoundedString(
        Dictionary<string, JsonElement> fields,
        string key,
        string path,
        bool required,
        int maxLength,
        List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!fields.TryGetValue(key, out JsonElement element))
        {
            if (required)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidValue,
                    $"Field \"{path}\" is required."));
            return null;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType,
                $"Field \"{path}\" must be a string."));
            return null;
        }
        string trimmed = element.GetString()?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > maxLength || trimmed.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
        {
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidValue,
                $"Field \"{path}\" must be 1..{maxLength} single-line characters."));
            return null;
        }
        return trimmed;
    }

    private static void CheckNestedDuplicates(JsonElement element, string path, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string child = path == "$" ? property.Name : path + "." + property.Name;
                if (!names.Add(property.Name))
                    diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, child, ThemeTokenDiagnosticCode.DuplicateKey,
                        $"Duplicate key \"{child}\"."));
                CheckNestedDuplicates(property.Value, child, diagnostics);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                CheckNestedDuplicates(item, $"{path}[{index++}]", diagnostics);
        }
    }

    private static Dictionary<string, JsonElement> ReadObject(JsonElement element, string path, List<ThemeTokenDiagnostic> diagnostics)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!map.TryAdd(property.Name, property.Value))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path == "$" ? property.Name : path + "." + property.Name,
                    ThemeTokenDiagnosticCode.DuplicateKey, $"Duplicate key \"{property.Name}\" at \"{path}\"."));
        }
        return map;
    }

    private static bool CountEntry(ref int count, int maxEntries, string path, List<ThemeTokenDiagnostic> diagnostics)
    {
        count++;
        if (count <= maxEntries) return true;
        if (count == maxEntries + 1)
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.TooManyEntries,
                $"Theme exceeds the configured token entry limit of {maxEntries}."));
        return false;
    }

    private static bool TryExtractAlias(string raw, out string target)
    {
        if (raw.Length > 2 && raw[0] == '{' && raw[^1] == '}')
        {
            target = raw[1..^1].Trim();
            return target.Length > 0;
        }
        target = string.Empty;
        return false;
    }

    private static bool IsValidPackageId(string id)
    {
        if (id.Length is 0 or > DesignTokenBounds.MaxPackageIdLength) return false;
        if (!char.IsAsciiLetterLower(id[0]) && !char.IsAsciiDigit(id[0])) return false;
        foreach (char c in id)
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '-' or '_')) return false;
        return !id.Contains("..", StringComparison.Ordinal);
    }

    private static bool TryParseThemeBase(string? value, out ThemeTokenTheme theme)
    {
        switch (value)
        {
            case ThemeColorOverrides.DarkKey:
                theme = ThemeTokenTheme.Dark;
                return true;
            case ThemeColorOverrides.LightKey:
                theme = ThemeTokenTheme.Light;
                return true;
            default:
                theme = ThemeTokenTheme.Dark;
                return false;
        }
    }

    private static bool TryParseProfile(string? value, out ElevationProfile profile)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "flat":
                profile = ElevationProfile.Flat;
                return true;
            case "subtle":
                profile = ElevationProfile.Subtle;
                return true;
            case "standard":
                profile = ElevationProfile.Standard;
                return true;
            default:
                profile = ElevationProfile.Standard;
                return false;
        }
    }

    private static bool TryParseDensityPreset(string? value, out DensityPreset preset)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "compact":
                preset = DensityPreset.Compact;
                return true;
            case "normal":
                preset = DensityPreset.Normal;
                return true;
            case "comfortable":
                preset = DensityPreset.Comfortable;
                return true;
            default:
                preset = DensityPreset.Normal;
                return false;
        }
    }

    private static bool TryParseElevationLevel(string key, out ElevationLevel level)
    {
        switch (key)
        {
            case "e0": level = ElevationLevel.E0; return true;
            case "e1": level = ElevationLevel.E1; return true;
            case "e2": level = ElevationLevel.E2; return true;
            case "e3": level = ElevationLevel.E3; return true;
            case "e4": level = ElevationLevel.E4; return true;
            case "e5": level = ElevationLevel.E5; return true;
            default: level = ElevationLevel.E0; return false;
        }
    }

    private static string ThemeKey(ThemeTokenTheme theme) =>
        theme == ThemeTokenTheme.Light ? ThemeColorOverrides.LightKey : ThemeColorOverrides.DarkKey;

    private static string ProfileName(ElevationProfile profile) => profile switch
    {
        ElevationProfile.Flat => "flat",
        ElevationProfile.Subtle => "subtle",
        _ => "standard"
    };

    private static string DensityName(DensityPreset preset) => preset switch
    {
        DensityPreset.Compact => "compact",
        DensityPreset.Comfortable => "comfortable",
        _ => "normal"
    };

    private static string ElevationKey(ElevationLevel level) => level switch
    {
        ElevationLevel.E0 => "e0",
        ElevationLevel.E1 => "e1",
        ElevationLevel.E2 => "e2",
        ElevationLevel.E3 => "e3",
        ElevationLevel.E4 => "e4",
        ElevationLevel.E5 => "e5",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null)
    };

    private static string? TryString(Dictionary<string, JsonElement> fields, string key) =>
        fields.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool HasError(List<ThemeTokenDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == ThemeTokenDiagnosticSeverity.Error);

    private static ThemeTokenParseResult Fail(string path, ThemeTokenDiagnosticCode code, string message) =>
        new(null, [new ThemeTokenDiagnostic(ThemeTokenDiagnosticSeverity.Error, path, code, message)]);
}
