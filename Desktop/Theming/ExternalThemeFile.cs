using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MeowChan.Desktop.Theming;

internal enum ThemeImportOrigin { Kde, Base16, Base16Inferred }

internal static class ExternalThemeFile
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly (string Role, string KdeKey, string Base16Key)[] Roles =
    [
        ("Workspace.Background", "Colors:View/BackgroundNormal", "base00"),
        ("Workspace.Panel", "Colors:Window/BackgroundNormal", "base01"),
        ("Workspace.Text", "Colors:View/ForegroundNormal", "base05"),
        ("Workspace.Muted", "Colors:View/ForegroundInactive", "base04"),
        ("Workspace.Accent", "Colors:Selection/BackgroundNormal", "base0D")
    ];

    internal static ThemeFileData ReadKde(ReadOnlySpan<byte> bytes, string fileName)
    {
        using var reader = new StringReader(Decode(bytes));
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        string section = string.Empty;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                section = line[^1] == ']' ? line[1..^1] : string.Empty;
                continue;
            }

            int separator = line.IndexOf('=');
            if (separator <= 0) continue;
            string key = section + "/" + line[..separator].TrimEnd();
            if (((key is "General/Name" or "Colors:View/ForegroundLink") || Roles.Any(role => role.KdeKey == key))
                && !entries.TryAdd(key, line[(separator + 1)..].Trim()))
                throw Invalid();
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (role, key, _) in Roles)
        {
            if (!entries.TryGetValue(key, out string? value) || !TryKdeColor(value, out string color)) throw Invalid();
            values.Add(role, color);
        }

        // KDE selection fill and link ink are separate roles. MeowChan also uses Accent as link ink.
        bool adapted = false;
        string accent = values["Workspace.Accent"]!;
        if (entries.TryGetValue("Colors:View/ForegroundLink", out string? link) && TryKdeColor(link, out string linkColor)
            && BaseContrast(accent) < ContrastGate.TextMinimum && BaseContrast(linkColor) > BaseContrast(accent))
        {
            values["Workspace.Accent"] = linkColor;
            adapted = true;
        }

        string? name = entries.GetValueOrDefault("General/Name");
        if (!UserThemeLibrary.TryNormalizeName(name, out _))
            name = Path.GetFileNameWithoutExtension(fileName);
        return Create(name, values, InferBase(values), ThemeImportOrigin.Kde) with { AdjustedForContrast = adapted };

        double BaseContrast(string color) => Math.Min(ContrastRules.Contrast(color, values["Workspace.Background"]!),
            ContrastRules.Contrast(color, values["Workspace.Panel"]!));
    }

    private static bool TryKdeColor(string value, out string color)
    {
        color = string.Empty;
        string[] parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3 || !TryByte(parts[0], out byte red) || !TryByte(parts[1], out byte green)
            || !TryByte(parts[2], out byte blue)) return false;
        color = string.Create(CultureInfo.InvariantCulture, $"#{red:X2}{green:X2}{blue:X2}");
        return true;
    }

    private static bool TryByte(string value, out byte component) =>
        byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out component);

    // The Base16 profile reads one palette and single-line scalars. A block description is skipped.
    internal static ThemeFileData ReadBase16(ReadOnlySpan<byte> bytes)
    {
        using var reader = new StringReader(Decode(bytes));
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int paletteIndent = 0;
        bool inPalette = false, inDescription = false, started = false, ended = false;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (ended) throw Invalid();
            if (raw[0] == '-' && line == "---" && !started) { started = true; continue; }
            if (raw[0] == '.' && line == "..." && started) { ended = true; continue; }
            started = true;

            int indentation = raw.Length - raw.TrimStart(' ').Length;
            if (indentation > 0 && inDescription) continue;
            inDescription = false;
            if (raw[indentation] == '\t') throw Invalid();
            int colon = line.IndexOf(':');
            if (colon <= 0) throw Invalid();
            string key = line[..colon].TrimEnd();
            string scalar = line[(colon + 1)..].TrimStart();

            if (indentation > 0)
            {
                if (!inPalette || (paletteIndent != 0 && paletteIndent != indentation)) throw Invalid();
                paletteIndent = indentation;
                AddBase16Color(colors, key, ReadScalar(scalar));
                continue;
            }

            inPalette = key == "palette";
            inDescription = key == "description" && scalar is "|" or "|-" or "|+" or ">" or ">-" or ">+";
            if (inDescription)
            {
                if (!fields.TryAdd(key, string.Empty)) throw Invalid();
            }
            else if (inPalette)
            {
                if ((scalar.Length != 0 && scalar[0] != '#') || !fields.TryAdd(key, string.Empty) || colors.Count != 0)
                    throw Invalid();
            }
            else if (IsColorKey(key))
            {
                if (fields.ContainsKey("palette")) throw Invalid();
                AddBase16Color(colors, key, ReadScalar(scalar));
            }
            else
            {
                if (key is not ("system" or "name" or "scheme" or "author" or "description" or "slug" or "variant")
                    || !fields.TryAdd(key, ReadScalar(scalar))) throw Invalid();
            }
        }

        if (colors.Count != 16) throw Invalid();
        var values = Roles.ToDictionary(role => role.Role, role => (string?)colors[role.Base16Key], StringComparer.Ordinal);
        if (!fields.ContainsKey("palette"))
        {
            if (fields.ContainsKey("name") || fields.ContainsKey("system") || fields.ContainsKey("variant"))
                throw Invalid();
            return Create(fields.GetValueOrDefault("scheme"), values, InferBase(values), ThemeImportOrigin.Base16Inferred);
        }

        if (fields.ContainsKey("scheme")) throw Invalid();
        if (fields.GetValueOrDefault("system") != "base16")
            throw new ThemeFileException(ThemeFileError.UnsupportedVersion);
        string? name = fields.GetValueOrDefault("name");
        return fields.GetValueOrDefault("variant") switch
        {
            "dark" => Create(name, values, ThemeTokenTheme.Dark, ThemeImportOrigin.Base16),
            "light" => Create(name, values, ThemeTokenTheme.Light, ThemeImportOrigin.Base16),
            null => Create(name, values, InferBase(values), ThemeImportOrigin.Base16Inferred),
            _ => throw Invalid()
        };
    }

    private static bool IsColorKey(string key) => key.StartsWith("base", StringComparison.Ordinal) && key.Length == 6;

    private static void AddBase16Color(Dictionary<string, string> colors, string key, string value)
    {
        if (!IsColorKey(key) || key[4] != '0' || !Uri.IsHexDigit(key[5])
            || !ThemeColorMath.TryParse(value, out var color) || !colors.TryAdd(key, ThemeColorMath.Format(color)))
            throw Invalid();
    }

    private static string ReadScalar(string value)
    {
        if (value.Length == 0 || value[0] is '#' or '!' or '&' or '*' or '[' or '{' or '|' or '>')
            throw Invalid();
        if (value[0] is not ('"' or '\''))
        {
            for (int i = 1; i < value.Length; ++i)
                if (value[i] == '#' && char.IsWhiteSpace(value[i - 1])) return value[..i].TrimEnd();
            return value;
        }

        char quote = value[0];
        for (int i = 1; i < value.Length; ++i)
        {
            if (quote == '"' && value[i] == '\\') { ++i; continue; }
            if (value[i] != quote) continue;
            if (quote == '\'' && i + 1 < value.Length && value[i + 1] == quote) { ++i; continue; }

            string rest = value[(i + 1)..].TrimStart();
            if (rest.Length != 0 && (rest[0] != '#' || !char.IsWhiteSpace(value[i + 1]))) throw Invalid();
            if (quote == '\'') return value[1..i].Replace("''", "'", StringComparison.Ordinal);
            try
            {
                using JsonDocument document = JsonDocument.Parse(value[..(i + 1)]);
                return document.RootElement.GetString() ?? throw Invalid();
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { throw Invalid(); }
        }
        throw Invalid();
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw Invalid(); }
    }

    private static ThemeTokenTheme InferBase(Dictionary<string, string?> values) =>
        ContrastRules.Luminance(values["Workspace.Background"]!) < ContrastRules.Luminance(values["Workspace.Text"]!)
            ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

    private static ThemeFileData Create(string? name, Dictionary<string, string?> values, ThemeTokenTheme variant, ThemeImportOrigin origin)
    {
        if (!UserThemeLibrary.TryNormalizeName(name, out string normalized)) throw Invalid();
        ThemeColorOverrides overrides = variant == ThemeTokenTheme.Light
            ? ThemeColorOverrides.Create(values, null)
            : ThemeColorOverrides.Create(null, values);
        return new ThemeFileData(normalized, variant, overrides) { Origin = origin };
    }

    private static ThemeFileException Invalid() => new(ThemeFileError.Invalid);
}
