using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MeowChan.Desktop.Theming;

internal enum ThemeImportOrigin { Kde, Base16, Base16Inferred, Base24, Base24Inferred, VsCode, VsCodeInferred, WindowsTerminal }

internal static class ExternalThemeFile
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static readonly (string Role, string KdeKey)[] RequiredKdeRoles =
    [
        ("Workspace.Background", "Colors:View/BackgroundNormal"),
        ("Workspace.Panel", "Colors:Window/BackgroundNormal"),
        ("Workspace.Text", "Colors:View/ForegroundNormal"),
        ("Workspace.Muted", "Colors:View/ForegroundInactive"),
        ("Workspace.Accent", "Colors:Selection/BackgroundNormal")
    ];

    // Optional KDE semantic roles beyond the five required core entries (total ~14 mapped KDE color roles).
    private static readonly (string KdeKey, string[] TargetSeeds)[] OptionalKdeRoles =
    [
        ("Colors:Button/BackgroundNormal", ["Workspace.Raised"]),
        ("Colors:View/BackgroundAlternate", ["Workspace.Card"]),
        ("Colors:Tooltip/BackgroundNormal", ["Workspace.Overlay"]),
        ("Colors:Selection/ForegroundNormal", ["Workspace.OnAccent"]),
        ("Colors:View/ForegroundNegative", ["Workspace.Error"]),
        ("Colors:View/ForegroundNeutral", ["Workspace.Warning"]),
        ("Colors:View/ForegroundPositive", ["Workspace.Success", "Workspace.ReaderGreentext"]),
        ("Colors:View/ForegroundVisited", ["Workspace.TagCategory.Copyright", "Workspace.Stats.Read"]),
        ("Colors:View/ForegroundActive", ["Workspace.Stats.Disk"]),
    ];

    private static readonly HashSet<string> RecognizedKdeKeys = BuildRecognizedKdeKeys();

    private static readonly string[] Base16Slots =
    [
        "base00", "base01", "base02", "base03", "base04", "base05", "base06", "base07",
        "base08", "base09", "base0A", "base0B", "base0C", "base0D", "base0E", "base0F"
    ];

    private static readonly string[] Base24Slots =
    [
        "base00", "base01", "base02", "base03", "base04", "base05", "base06", "base07",
        "base08", "base09", "base0A", "base0B", "base0C", "base0D", "base0E", "base0F",
        "base10", "base11", "base12", "base13", "base14", "base15", "base16", "base17"
    ];

    private static readonly (string Seed, string Slot)[] Base16Mappings =
    [
        ("Workspace.Background", "base00"),
        ("Workspace.Panel", "base01"),
        ("Workspace.Raised", "base02"),
        ("Workspace.Hover", "base02"),
        ("Workspace.Border", "base03"),
        ("Workspace.Muted", "base04"),
        ("Workspace.Text", "base05"),
        ("Workspace.Error", "base08"),
        ("Workspace.Favorite", "base08"),
        ("Workspace.Warning", "base09"),
        ("Workspace.TagCategory.Meta", "base09"),
        ("Workspace.Rating", "base0A"),
        ("Workspace.Success", "base0B"),
        ("Workspace.ReaderGreentext", "base0B"),
        ("Workspace.TagCategory.Character", "base0B"),
        ("Workspace.Stats.Disk", "base0C"),
        ("Workspace.Accent", "base0D"),
        ("Workspace.Stats.Read", "base0E"),
        ("Workspace.TagCategory.Copyright", "base0E"),
        ("Workspace.TagCategory.Artist", "base0F"),
    ];

    private static readonly (string Seed, string Slot)[] Base24DarkMappings =
    [
        ("Workspace.Background", "base00"),
        ("Workspace.Panel", "base01"),
        ("Workspace.Raised", "base02"),
        ("Workspace.Hover", "base02"),
        ("Workspace.Border", "base03"),
        ("Workspace.Muted", "base04"),
        ("Workspace.Text", "base05"),
        ("Workspace.Error", "base08"),
        ("Workspace.Warning", "base09"),
        ("Workspace.TagCategory.Meta", "base0A"),
        ("Workspace.Success", "base0B"),
        ("Workspace.TagCategory.Character", "base0B"),
        ("Workspace.Accent", "base0D"),
        ("Workspace.TagCategory.Copyright", "base0E"),
        ("Workspace.TagCategory.Artist", "base0F"),
        ("Workspace.Card", "base10"),
        ("Workspace.Overlay", "base11"),
        ("Workspace.Favorite", "base12"),
        ("Workspace.Rating", "base13"),
        ("Workspace.ReaderGreentext", "base14"),
        ("Workspace.Stats.Disk", "base15"),
        ("Workspace.AccentHover", "base16"),
        ("Workspace.AccentHoverText", "base16"),
        ("Workspace.Stats.Read", "base17"),
    ];

    private static readonly (string Seed, string Slot)[] Base24LightMappings =
    [
        ("Workspace.Background", "base00"),
        ("Workspace.Panel", "base01"),
        ("Workspace.Raised", "base02"),
        ("Workspace.Hover", "base02"),
        ("Workspace.Border", "base03"),
        ("Workspace.Muted", "base04"),
        ("Workspace.Text", "base05"),
        ("Workspace.Error", "base08"),
        ("Workspace.Warning", "base09"),
        ("Workspace.TagCategory.Meta", "base0A"),
        ("Workspace.Success", "base0B"),
        ("Workspace.TagCategory.Character", "base0B"),
        ("Workspace.Stats.Disk", "base0C"),
        ("Workspace.Accent", "base0D"),
        ("Workspace.TagCategory.Copyright", "base0E"),
        ("Workspace.TagCategory.Artist", "base0F"),
        ("Workspace.Card", "base10"),
        ("Workspace.Overlay", "base11"),
        ("Workspace.Favorite", "base12"),
        ("Workspace.Rating", "base13"),
        ("Workspace.ReaderGreentext", "base14"),
        ("Workspace.Stats.Read", "base17"),
    ];

    private static HashSet<string> BuildRecognizedKdeKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal)
        {
            "General/Name",
            "General/AccentColor",
            "Colors:View/ForegroundLink",
            "Colors:View/DecorationFocus",
        };
        foreach (var (_, kdeKey) in RequiredKdeRoles) keys.Add(kdeKey);
        foreach (var (kdeKey, _) in OptionalKdeRoles) keys.Add(kdeKey);
        return keys;
    }

    internal static ThemeFileData ReadKde(ReadOnlySpan<byte> bytes, string fileName)
    {
        using var reader = new StringReader(Decode(bytes));
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        string section = string.Empty;
        bool hasWm = false, hasColorEffects = false;
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                // Truncated headers and nested KConfig subgroups like [Colors:Header][Inactive] never match parent sections.
                section = line[^1] == ']' && line.IndexOf(']', 1) == line.Length - 1 ? line[1..^1] : string.Empty;
                continue;
            }

            int separator = line.IndexOf('=');
            if (separator <= 0) continue;
            if (section == "WM") hasWm = true;
            else if (section == "ColorEffects" || section.StartsWith("ColorEffects:", StringComparison.Ordinal)) hasColorEffects = true;
            if (section.Length == 0) continue;

            string key = section + "/" + line[..separator].TrimEnd();
            if (RecognizedKdeKeys.Contains(key) && !entries.TryAdd(key, line[(separator + 1)..].Trim()))
                throw Invalid();
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var mapped = new List<ThemeImportEntry>();
        var omitted = new List<ThemeImportEntry>();

        foreach (var (role, key) in RequiredKdeRoles)
        {
            if (!entries.TryGetValue(key, out string? value) || !TryKdeColor(value, out string color)) throw Invalid();
            values.Add(role, color);
            if (role != "Workspace.Accent")
                mapped.Add(new ThemeImportEntry(ThemeImportOutcome.Direct, role, key, color, color));
        }

        // Accent resolution: Plasma 6 General/AccentColor takes precedence over Selection/BackgroundNormal when set.
        // Because MeowChan also uses Accent as link ink, prefer a contrast-safer link or focus color when needed.
        string selectionAccent = values["Workspace.Accent"]!;
        string primaryAccent = selectionAccent;
        string primaryAccentKey = "Colors:Selection/BackgroundNormal";
        bool selectionSuperseded = false;
        if (entries.TryGetValue("General/AccentColor", out string? customAccentRaw) && customAccentRaw.Length > 0)
        {
            if (!TryKdeColor(customAccentRaw, out string customAccent)) throw Invalid();
            primaryAccent = customAccent;
            primaryAccentKey = "General/AccentColor";
            selectionSuperseded = true;
        }

        var fallbackCandidates = new List<(string Key, string Color)>();
        if (entries.TryGetValue("Colors:View/ForegroundLink", out string? linkRaw) && linkRaw.Length > 0)
        {
            if (!TryKdeColor(linkRaw, out string linkColor)) throw Invalid();
            fallbackCandidates.Add(("Colors:View/ForegroundLink", linkColor));
        }
        if (entries.TryGetValue("Colors:View/DecorationFocus", out string? focusRaw) && focusRaw.Length > 0)
        {
            if (!TryKdeColor(focusRaw, out string focusColor)) throw Invalid();
            fallbackCandidates.Add(("Colors:View/DecorationFocus", focusColor));
        }
        if (selectionSuperseded)
            fallbackCandidates.Add(("Colors:Selection/BackgroundNormal", selectionAccent));

        bool adapted = false;
        string chosenAccent = primaryAccent;
        string chosenAccentKey = primaryAccentKey;
        double bestContrast = BaseContrast(primaryAccent);
        if (bestContrast < ContrastGate.TextMinimum)
        {
            foreach (var (candidateKey, candidateColor) in fallbackCandidates)
            {
                double candidateContrast = BaseContrast(candidateColor);
                if (candidateContrast > bestContrast)
                {
                    bestContrast = candidateContrast;
                    chosenAccent = candidateColor;
                    chosenAccentKey = candidateKey;
                    adapted = true;
                }
            }
        }

        values["Workspace.Accent"] = chosenAccent;
        mapped.Add(adapted
            ? new ThemeImportEntry(ThemeImportOutcome.AdjustedForContrast, "Workspace.Accent", chosenAccentKey, primaryAccent, chosenAccent)
            : new ThemeImportEntry(ThemeImportOutcome.Direct, "Workspace.Accent", chosenAccentKey, chosenAccent, chosenAccent));

        foreach (var (candidateKey, candidateColor) in fallbackCandidates)
        {
            if (candidateKey != chosenAccentKey)
                omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, SourceKey: candidateKey, OriginalHex: candidateColor));
        }

        // Optional semantic KDE roles (~9 additional roles covering Raised, Card, Overlay, OnAccent, Status, Greentext, Tags & Stats).
        foreach (var (kdeKey, targetSeeds) in OptionalKdeRoles)
        {
            if (!entries.TryGetValue(kdeKey, out string? rawValue) || rawValue.Length == 0) continue;
            if (!TryKdeColor(rawValue, out string color)) throw Invalid();
            foreach (string seed in targetSeeds)
            {
                values[seed] = color;
                mapped.Add(new ThemeImportEntry(ThemeImportOutcome.Direct, seed, kdeKey, color, color));
            }
        }

        if (hasWm)
            omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, SourceKey: "WM"));
        if (hasColorEffects)
            omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, SourceKey: "ColorEffects"));

        string? name = entries.GetValueOrDefault("General/Name");
        if (!UserThemeLibrary.TryNormalizeName(name, out _))
            name = Path.GetFileNameWithoutExtension(fileName);

        ThemeImportReport report = ThemeImportReport.Create(ThemeImportOrigin.Kde, mapped, omitted);
        return Create(name, values, InferBase(values), ThemeImportOrigin.Kde, report) with { AdjustedForContrast = adapted };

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

    // The Base16/Base24 profile reads one palette and single-line scalars. A block description is skipped.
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
                AddBaseColor(colors, key, ReadScalar(scalar), allowBase24: true);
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
                AddBaseColor(colors, key, ReadScalar(scalar), allowBase24: false);
            }
            else
            {
                if (key is not ("system" or "name" or "scheme" or "author" or "description" or "slug" or "variant")
                    || !fields.TryAdd(key, ReadScalar(scalar))) throw Invalid();
            }
        }

        if (!fields.ContainsKey("palette"))
        {
            if (fields.ContainsKey("name") || fields.ContainsKey("system") || fields.ContainsKey("variant")
                || colors.Count != Base16Slots.Length)
                throw Invalid();
            ThemeTokenTheme inferredVariant = InferBase(colors["base00"], colors["base05"]);
            return CreateBaseTheme(fields.GetValueOrDefault("scheme"), colors, inferredVariant, ThemeImportOrigin.Base16Inferred, isBase24: false);
        }

        if (fields.ContainsKey("scheme")) throw Invalid();
        string? system = fields.GetValueOrDefault("system");
        bool isBase24 = system switch
        {
            "base16" => false,
            "base24" => true,
            _ => throw new ThemeFileException(ThemeFileError.UnsupportedVersion)
        };

        string[] expectedSlots = isBase24 ? Base24Slots : Base16Slots;
        if (colors.Count != expectedSlots.Length) throw Invalid();
        foreach (string slot in expectedSlots)
            if (!colors.ContainsKey(slot)) throw Invalid();

        string? name = fields.GetValueOrDefault("name");
        return fields.GetValueOrDefault("variant") switch
        {
            "dark" => CreateBaseTheme(name, colors, ThemeTokenTheme.Dark, isBase24 ? ThemeImportOrigin.Base24 : ThemeImportOrigin.Base16, isBase24),
            "light" => CreateBaseTheme(name, colors, ThemeTokenTheme.Light, isBase24 ? ThemeImportOrigin.Base24 : ThemeImportOrigin.Base16, isBase24),
            null => CreateBaseTheme(name, colors, InferBase(colors["base00"], colors["base05"]),
                isBase24 ? ThemeImportOrigin.Base24Inferred : ThemeImportOrigin.Base16Inferred, isBase24),
            _ => throw Invalid()
        };
    }

    private static ThemeFileData CreateBaseTheme(
        string? name,
        Dictionary<string, string> colors,
        ThemeTokenTheme variant,
        ThemeImportOrigin origin,
        bool isBase24)
    {
        (string Seed, string Slot)[] mappings = isBase24
            ? (variant == ThemeTokenTheme.Dark ? Base24DarkMappings : Base24LightMappings)
            : Base16Mappings;

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var mapped = new List<ThemeImportEntry>(mappings.Length);
        var usedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (seed, slot) in mappings)
        {
            string hex = colors[slot];
            values[seed] = hex;
            usedSlots.Add(slot);
            mapped.Add(new ThemeImportEntry(ThemeImportOutcome.Direct, seed, slot, hex, hex));
        }

        string[] allSlots = isBase24 ? Base24Slots : Base16Slots;
        var omitted = new List<ThemeImportEntry>();
        foreach (string slot in allSlots)
        {
            if (!usedSlots.Contains(slot))
                omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, SourceKey: slot, OriginalHex: colors[slot]));
        }

        ThemeImportReport report = ThemeImportReport.Create(origin, mapped, omitted);
        return Create(name, values, variant, origin, report);
    }

    private static bool IsColorKey(string key) => key.StartsWith("base", StringComparison.Ordinal) && key.Length == 6;

    private static void AddBaseColor(Dictionary<string, string> colors, string key, string value, bool allowBase24)
    {
        bool validSlot = IsColorKey(key) && (
            (key[4] == '0' && Uri.IsHexDigit(key[5])) ||
            (allowBase24 && key[4] == '1' && key[5] is >= '0' and <= '7'));
        if (!validSlot || !ThemeColorMath.TryParse(value, out var color) || !colors.TryAdd(key, ThemeColorMath.Format(color)))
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
        InferBase(values["Workspace.Background"]!, values["Workspace.Text"]!);

    internal static ThemeTokenTheme InferBase(string backgroundHex, string textHex) =>
        ContrastRules.Luminance(backgroundHex) < ContrastRules.Luminance(textHex)
            ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;

    internal static ThemeFileData Create(
        string? name,
        Dictionary<string, string?> values,
        ThemeTokenTheme variant,
        ThemeImportOrigin origin,
        ThemeImportReport report)
    {
        if (!UserThemeLibrary.TryNormalizeName(name, out string normalized)) throw Invalid();
        ThemeColorOverrides overrides = variant == ThemeTokenTheme.Light
            ? ThemeColorOverrides.Create(values, null)
            : ThemeColorOverrides.Create(null, values);
        return new ThemeFileData(normalized, variant, overrides) { Origin = origin, ImportReport = report };
    }

    private static ThemeFileException Invalid() => new(ThemeFileError.Invalid);
}
