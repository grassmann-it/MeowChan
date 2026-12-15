using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MeowChan.Desktop.Theming;

internal static partial class ThemeTokenDocumentFile
{
    private static ThemeTypographySection ParseType(JsonElement element, string path, List<ThemeTokenDiagnostic> diagnostics, bool savedTheme)
    {
        Dictionary<string, JsonElement> slots = ReadSection(element, path, diagnostics);
        WarnUnknown(slots, path, ["ui", "reading", "mono"], diagnostics);
        ThemeFontReference? ui = ReadFont(slots, "ui", path, out double? scale, diagnostics, savedTheme);
        ThemeFontReference? reading = ReadFont(slots, "reading", path, out _, diagnostics, savedTheme);
        ThemeFontReference? mono = ReadFont(slots, "mono", path, out _, diagnostics, savedTheme);
        return new ThemeTypographySection(scale, Ui: ui, Reading: reading, Mono: mono);
    }

    private static ThemeFontReference? ReadFont(Dictionary<string, JsonElement> slots, string slot, string typePath,
        out double? scale, List<ThemeTokenDiagnostic> diagnostics, bool savedTheme)
    {
        scale = null;
        if (!slots.TryGetValue(slot, out JsonElement element)) return null;
        string path = typePath + "." + slot;
        Dictionary<string, JsonElement> fields = ReadSection(element, path, diagnostics);
        if (slot == "ui")
            scale = ReadBoundedDouble(fields, "scale", path + ".scale",
                DesignTokenBounds.TypeThemeScaleMin, DesignTokenBounds.TypeThemeScaleMax, diagnostics);

        string? source = ReadChoice(fields, "source", path, ["builtin", "system", "family", "bundled"], diagnostics);
        string? family = ValidateBoundedString(fields, "family", path + ".family", false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? asset = ValidateBoundedString(fields, "asset", path + ".asset", false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        string? license = ValidateBoundedString(fields, "license", path + ".license", false, DesignTokenBounds.MaxMetadataLength, diagnostics);
        List<ThemeFontFace>? faces = null;
        if (fields.TryGetValue("faces", out JsonElement extraFaces))
        {
            if (source != "bundled" || extraFaces.ValueKind != JsonValueKind.Array ||
                extraFaces.GetArrayLength() >= ThemePackageLimits.FontFilesMaximum)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".faces", ThemeTokenDiagnosticCode.InvalidValue,
                    "Expected up to eleven additional bundled font faces."));
            else
            {
                faces = new List<ThemeFontFace>(extraFaces.GetArrayLength());
                var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (asset != null) assets.Add(asset);
                int index = 0;
                foreach (JsonElement face in extraFaces.EnumerateArray())
                {
                    string facePath = path + ".faces[" + index++ + "]";
                    Dictionary<string, JsonElement> faceFields = ReadSection(face, facePath, diagnostics);
                    WarnUnknown(faceFields, facePath, ["asset", "license"], diagnostics);
                    string? faceAsset = ValidateBoundedString(faceFields, "asset", facePath + ".asset", true,
                        DesignTokenBounds.MaxMetadataLength, diagnostics);
                    string? faceLicense = ValidateBoundedString(faceFields, "license", facePath + ".license", true,
                        DesignTokenBounds.MaxMetadataLength, diagnostics);
                    if (!ThemeFontValidator.IsFontAsset(faceAsset) || !assets.Add(faceAsset))
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, facePath + ".asset", ThemeTokenDiagnosticCode.FontFormat,
                            "Expected a distinct TTF or OTF asset under fonts/."));
                    else if (!ThemeFontValidator.IsLicenseReference(faceLicense))
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, facePath + ".license", ThemeTokenDiagnosticCode.FontLicense,
                            "A bundled font requires a license identifier or a local license file."));
                    else faces.Add(new(faceAsset, faceLicense));
                }
            }
        }
        var fallback = new List<string>();
        if (fields.TryGetValue("fallback", out JsonElement entries))
        {
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 8)
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".fallback", ThemeTokenDiagnosticCode.InvalidValue,
                    "Expected an array of up to eight fallback family names."));
            else
                foreach (JsonElement entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String || !IsFontFamily(entry.GetString()))
                        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".fallback", ThemeTokenDiagnosticCode.InvalidValue,
                            "Expected a printable font family name."));
                    else fallback.Add(entry.GetString()!);
                }
        }

        if (source == null && (slot != "ui" || family != null || asset != null || license != null || fields.ContainsKey("fallback")))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".source", ThemeTokenDiagnosticCode.InvalidValue,
                "A font reference requires a source."));
        if ((family != null && !IsFontFamily(family)) || (source is "family" or "bundled") != (family != null))
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".family", ThemeTokenDiagnosticCode.InvalidValue,
                "Family and bundled sources require a printable font family name."));
        // Previously saved documents could name a deferred font asset without a per-file license.
        // Preserve the library entry and its colors. The runtime still requires a license to load it.
        bool deferredFont = savedTheme && source == "bundled" && !fields.ContainsKey("license") && !fields.ContainsKey("faces")
            && asset != null && IsPackageReference(asset) && ThemeFontValidator.IsFontFile(asset);
        if (source == "bundled" ? !deferredFont && !ThemeFontValidator.IsFontAsset(asset) : asset != null)
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".asset", ThemeTokenDiagnosticCode.FontFormat,
                "Bundled fonts require a TTF or OTF asset under fonts/."));
        if (source == "bundled" ? !deferredFont && !ThemeFontValidator.IsLicenseReference(license) : license != null)
            diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + ".license", ThemeTokenDiagnosticCode.FontLicense,
                "A bundled font requires a license identifier or a local license file."));

        WarnUnknown(fields, path, slot == "ui" ? ["source", "family", "asset", "license", "faces", "fallback", "scale"] :
            ["source", "family", "asset", "license", "faces", "fallback"], diagnostics);
        return source == null ? null : new ThemeFontReference(source, family, fallback.AsReadOnly(), asset, license,
            faces is { Count: > 0 } ? faces.AsReadOnly() : null);
    }

    internal static bool IsFontFamily(string? family) => family is { Length: > 0 and <= DesignTokenBounds.MaxMetadataLength }
        && !string.IsNullOrWhiteSpace(family) && !family.Any(char.IsControl)
        && family.IndexOfAny(['/', '\\', ':', '#', ',', '\u2028', '\u2029']) < 0;

    private static bool IsPackageReference(string value) => value.StartsWith("pack:", StringComparison.Ordinal)
        && value[5..].Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..")
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));

    private static void WriteFont(Utf8JsonWriter writer, string slot, ThemeFontReference? font, string? legacyFamily, double? scale)
    {
        if (font == null && legacyFamily == null && scale == null) return;
        writer.WriteStartObject(slot);
        if (font != null)
        {
            writer.WriteString("source", font.Source);
            if (font.Family != null) writer.WriteString("family", font.Family);
            if (font.Asset != null) writer.WriteString("asset", font.Asset);
            if (font.License != null) writer.WriteString("license", font.License);
            if (font.Faces is { Count: > 0 } faces)
            {
                writer.WriteStartArray("faces");
                foreach (ThemeFontFace face in faces)
                {
                    writer.WriteStartObject();
                    writer.WriteString("asset", face.Asset);
                    writer.WriteString("license", face.License);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            if (font.Fallback.Count > 0)
            {
                writer.WriteStartArray("fallback");
                foreach (string family in font.Fallback) writer.WriteStringValue(family);
                writer.WriteEndArray();
            }
        }
        else if (legacyFamily != null)
        {
            writer.WriteString("source", "family");
            writer.WriteString("family", legacyFamily);
        }
        if (scale is { } value) writer.WriteNumber("scale", value);
        writer.WriteEndObject();
    }

    private static Dictionary<string, JsonElement> ReadSection(JsonElement element, string path, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (element.ValueKind == JsonValueKind.Object) return ReadObject(element, path, diagnostics);
        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path, ThemeTokenDiagnosticCode.InvalidType, "Expected an object."));
        return new(StringComparer.Ordinal);
    }

    private static string? ReadChoice(Dictionary<string, JsonElement> fields, string key, string path,
        string[] choices, List<ThemeTokenDiagnostic> diagnostics)
    {
        if (!fields.TryGetValue(key, out JsonElement element)) return null;
        if (element.ValueKind == JsonValueKind.String && element.GetString() is { } value && choices.Contains(value, StringComparer.Ordinal))
            return value;
        diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Error, path + "." + key, ThemeTokenDiagnosticCode.InvalidValue,
            "Expected one of: " + string.Join(", ", choices) + "."));
        return null;
    }

    private static void WarnUnknown(Dictionary<string, JsonElement> fields, string path, string[] known, List<ThemeTokenDiagnostic> diagnostics)
    {
        foreach (string key in fields.Keys)
            if (!known.Contains(key, StringComparer.Ordinal))
                diagnostics.Add(new(ThemeTokenDiagnosticSeverity.Warning, path + "." + key, ThemeTokenDiagnosticCode.UnknownField,
                    $"Unknown optional field \"{path}.{key}\" was ignored."));
    }
}
