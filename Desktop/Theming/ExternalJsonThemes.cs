using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop.Theming;

/// <summary>
/// Asks the person which color scheme of a file that holds several (a Windows Terminal <c>settings.json</c>) to import.
/// Returns the index into <paramref name="names"/>, or null when the person cancels.
/// </summary>
internal delegate Task<int?> ThemeSchemeSelector(IReadOnlyList<string> names, CancellationToken cancellationToken);

/// <summary>
/// TS-02: content dispatcher and importers for the two foreign JSON theme formats, VS Code color themes (JSON with comments) and
/// Windows Terminal color schemes. The kind is decided from the content, never from the file name: a document that carries a
/// <c>format</c> member is MeowChan's own strict <c>.theme.json</c> and is never read here, and a foreign document is never handed to the
/// strict native reader. Only colors are read. A VS Code <c>include</c> is never followed (only reported), semi-transparent colors
/// (<c>#RRGGBBAA</c>) are composited over the background, and the file is bounded by the foreign-file limit setting.
/// </summary>
internal static class ExternalJsonThemes
{
    internal const int MaximumDepth = 16;

    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = MaximumDepth
    };

    private sealed record Role(string Seed, string[] Keys);

    private static Role R(string seed, params string[] keys) => new(seed, keys);

    // VS Code workbench color ids, in priority order. Background and Text are resolved first and are required.
    private static readonly string[] VsCodeBackgroundKeys = ["editor.background"];
    private static readonly string[] VsCodeTextKeys = ["editor.foreground", "foreground"];
    private static readonly string[] VsCodeAccentKeys =
    [
        "button.background", "focusBorder", "textLink.foreground", "activityBarBadge.background",
        "progressBar.background", "terminal.ansiBlue"
    ];

    private static readonly Role[] VsCodeRoles =
    [
        R("Workspace.Panel", "sideBar.background", "activityBar.background", "panel.background", "editorGroupHeader.tabsBackground"),
        R("Workspace.Raised", "button.secondaryBackground", "input.background", "dropdown.background"),
        R("Workspace.Hover", "list.hoverBackground", "toolbar.hoverBackground"),
        R("Workspace.Card", "editorWidget.background", "sideBarSectionHeader.background"),
        R("Workspace.Overlay", "menu.background", "quickInput.background", "dropdown.background", "editorHoverWidget.background"),
        R("Workspace.Border", "panel.border", "contrastBorder", "sideBar.border", "editorGroup.border", "input.border"),
        R("Workspace.Muted", "descriptionForeground", "editorLineNumber.foreground", "disabledForeground"),
        R("Workspace.Error", "errorForeground", "editorError.foreground", "terminal.ansiRed"),
        R("Workspace.Warning", "editorWarning.foreground", "list.warningForeground", "terminal.ansiYellow"),
        R("Workspace.Success", "testing.iconPassed", "gitDecoration.addedResourceForeground", "terminal.ansiGreen"),
        R("Workspace.Favorite", "terminal.ansiRed"),
        R("Workspace.Rating", "terminal.ansiYellow"),
        R("Workspace.ReaderGreentext", "terminal.ansiGreen"),
        R("Workspace.TagCategory.Character", "terminal.ansiGreen"),
        R("Workspace.TagCategory.Copyright", "terminal.ansiMagenta"),
        R("Workspace.TagCategory.Meta", "terminal.ansiYellow"),
        R("Workspace.TagCategory.Artist", "terminal.ansiRed"),
        R("Workspace.Stats.Disk", "terminal.ansiCyan"),
        R("Workspace.Stats.Read", "terminal.ansiMagenta"),
    ];

    private static readonly string[] WindowsTerminalBackgroundKeys = ["background"];
    private static readonly string[] WindowsTerminalTextKeys = ["foreground"];
    private static readonly string[] WindowsTerminalAccentKeys = ["blue", "brightBlue", "cursorColor", "cyan"];

    private static readonly Role[] WindowsTerminalRoles =
    [
        R("Workspace.Muted", "brightBlack"),
        R("Workspace.Error", "red"),
        R("Workspace.Warning", "yellow"),
        R("Workspace.Success", "green"),
        R("Workspace.Favorite", "red"),
        R("Workspace.Rating", "yellow"),
        R("Workspace.ReaderGreentext", "green"),
        R("Workspace.TagCategory.Character", "green"),
        R("Workspace.TagCategory.Copyright", "purple"),
        R("Workspace.TagCategory.Meta", "yellow"),
        R("Workspace.TagCategory.Artist", "brightRed"),
        R("Workspace.Stats.Disk", "cyan"),
        R("Workspace.Stats.Read", "purple"),
    ];

    private static readonly string[] WindowsTerminalKnownColorKeys =
    [
        "background", "foreground", "cursorColor", "selectionBackground",
        "black", "red", "green", "yellow", "blue", "purple", "cyan", "white",
        "brightBlack", "brightRed", "brightGreen", "brightYellow", "brightBlue", "brightPurple", "brightCyan", "brightWhite"
    ];

    // VS Code sections that carry no color roles for MeowChan. They are named in the report when present.
    private static readonly string[] VsCodeIgnoredSections = ["include", "tokenColors", "semanticTokenColors"];

    /// <summary>
    /// Reads <paramref name="bytes"/> as a foreign JSON theme. Returns null when the document is MeowChan's own format (the caller then applies
    /// the strict native reader). Throws <see cref="ThemeFileException"/> for anything that is neither.
    /// </summary>
    internal static async Task<ThemeFileData?> ReadAsync(ReadOnlyMemory<byte> bytes, string? fileName,
        ThemeSchemeSelector? selectScheme, CancellationToken cancellationToken)
    {
        if (bytes.Span.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, Options);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            if (root.TryGetProperty("format", out _)) return null;

            if (root.TryGetProperty("schemes", out JsonElement schemes) && schemes.ValueKind == JsonValueKind.Array)
                return await ReadWindowsTerminalSchemesAsync(schemes, selectScheme, cancellationToken).ConfigureAwait(false);
            if (IsString(root, "background") && IsString(root, "foreground"))
                return ReadWindowsTerminalScheme(root);
            if (root.TryGetProperty("colors", out JsonElement colors) && colors.ValueKind == JsonValueKind.Object)
                return ReadVsCode(root, colors, fileName);
            throw Invalid();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // JSON decoding can fail while reading a property or string, after the document was built.
            throw Invalid();
        }
    }

    private static async Task<ThemeFileData> ReadWindowsTerminalSchemesAsync(JsonElement schemes, ThemeSchemeSelector? select,
        CancellationToken cancellationToken)
    {
        var candidates = new List<JsonElement>();
        var names = new List<string>();
        foreach (JsonElement scheme in schemes.EnumerateArray())
        {
            if (scheme.ValueKind != JsonValueKind.Object || !IsString(scheme, "background") || !IsString(scheme, "foreground")
                || !UserThemeLibrary.TryNormalizeName(StringOf(scheme, "name"), out string name)) continue;
            // Every valid scheme in the byte budget is offered: the foreign-file limit already bounds the list,
            // and a count cap would silently make later schemes unreachable.
            candidates.Add(scheme);
            names.Add(name);
        }

        if (candidates.Count == 0) throw Invalid();
        if (candidates.Count == 1) return ReadWindowsTerminalScheme(candidates[0]);
        if (select == null) throw new ThemeFileException(ThemeFileError.SchemeChoiceRequired);
        int? index = await select(names, cancellationToken).ConfigureAwait(false);
        if (index is not { } chosen) throw new OperationCanceledException(cancellationToken);
        if ((uint)chosen >= (uint)candidates.Count) throw Invalid();
        return ReadWindowsTerminalScheme(candidates[chosen]);
    }

    private static ThemeFileData ReadWindowsTerminalScheme(JsonElement scheme)
    {
        Dictionary<string, string> raw = StringMembers(scheme);
        string? name = raw.GetValueOrDefault("name");
        return Build(ThemeImportOrigin.WindowsTerminal, declared: null, name, fileName: null, raw,
            WindowsTerminalBackgroundKeys, WindowsTerminalTextKeys, WindowsTerminalAccentKeys, WindowsTerminalRoles,
            onAccentKey: null, reportUnusedKeys: WindowsTerminalKnownColorKeys, ignoredSections: []);
    }

    private static ThemeFileData ReadVsCode(JsonElement root, JsonElement colors, string? fileName)
    {
        Dictionary<string, string> raw = StringMembers(colors);
        ThemeTokenTheme? declared = StringOf(root, "type") switch
        {
            "dark" or "hc" or "hc-black" => ThemeTokenTheme.Dark,
            "light" or "hc-light" => ThemeTokenTheme.Light,
            _ => null
        };
        string[] present = VsCodeIgnoredSections.Where(section => root.TryGetProperty(section, out _)).ToArray();
        return Build(declared == null ? ThemeImportOrigin.VsCodeInferred : ThemeImportOrigin.VsCode, declared,
            StringOf(root, "name"), fileName, raw, VsCodeBackgroundKeys, VsCodeTextKeys, VsCodeAccentKeys, VsCodeRoles,
            onAccentKey: ("button.background", "button.foreground"), reportUnusedKeys: null, ignoredSections: present);
    }

    private static ThemeFileData Build(
        ThemeImportOrigin origin, ThemeTokenTheme? declared, string? name, string? fileName,
        Dictionary<string, string> raw, string[] backgroundKeys, string[] textKeys, string[] accentKeys, Role[] roles,
        (string Accent, string OnAccent)? onAccentKey, string[]? reportUnusedKeys, string[] ignoredSections)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var mapped = new List<ThemeImportEntry>();
        var omitted = new List<ThemeImportEntry>();
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);

        // Background first: an opaque result is needed to composite everything else. A translucent background falls back on the declared base.
        (string Key, Rgba Color)? background = FirstColor(raw, backgroundKeys, omitted);
        (string Key, Rgba Color)? text = FirstColor(raw, textKeys, omitted);
        if (background == null || text == null) throw Invalid();
        Rgba backdrop = declared == ThemeTokenTheme.Light ? Rgba.White : Rgba.Black;
        string backgroundHex = background.Value.Color.CompositeOver(backdrop);
        string textHex = text.Value.Color.CompositeOver(Rgba.FromHex(backgroundHex));
        Record("Workspace.Background", background.Value.Key, background.Value.Color, backgroundHex);
        Record("Workspace.Text", text.Value.Key, text.Value.Color, textHex);
        Rgba surface = Rgba.FromHex(backgroundHex);

        foreach (Role role in roles)
            if (FirstColor(raw, role.Keys, omitted) is { } found)
                Record(role.Seed, found.Key, found.Color, found.Color.CompositeOver(surface));

        // Accent doubles as link ink, so a candidate with too little contrast on background and panel yields to a better one.
        var candidates = new List<(string Key, Rgba Color, string Hex)>();
        foreach (string key in accentKeys)
            if (raw.TryGetValue(key, out string? value) && Rgba.TryParse(value, out Rgba color))
                candidates.Add((key, color, color.CompositeOver(surface)));
        string panelHex = values.GetValueOrDefault("Workspace.Panel") ?? backgroundHex;
        bool adapted = false;
        if (candidates.Count > 0)
        {
            (string Key, Rgba Color, string Hex) chosen = candidates[0];
            double best = AccentContrast(chosen.Hex);
            if (best < ContrastGate.TextMinimum)
                foreach (var candidate in candidates.Skip(1))
                {
                    double contrast = AccentContrast(candidate.Hex);
                    if (contrast <= best) continue;
                    best = contrast;
                    chosen = candidate;
                    adapted = true;
                }
            values["Workspace.Accent"] = chosen.Hex;
            used.Add(chosen.Key);
            mapped.Add(adapted
                ? new ThemeImportEntry(ThemeImportOutcome.AdjustedForContrast, "Workspace.Accent", chosen.Key, candidates[0].Hex, chosen.Hex)
                : EntryFor("Workspace.Accent", chosen.Key, chosen.Color, chosen.Hex));
            // The text on the accent belongs to the button color only, so it is taken over only when that color was kept.
            if (onAccentKey is { } pair && chosen.Key == pair.Accent
                && raw.TryGetValue(pair.OnAccent, out string? onValue) && Rgba.TryParse(onValue, out Rgba onColor))
            {
                string onHex = onColor.CompositeOver(Rgba.FromHex(chosen.Hex));
                values["Workspace.OnAccent"] = onHex;
                used.Add(pair.OnAccent);
                mapped.Add(EntryFor("Workspace.OnAccent", pair.OnAccent, onColor, onHex));
            }
        }

        // Every known color of a scheme that no role took is named, so nothing disappears without a word.
        if (reportUnusedKeys != null)
            foreach (string key in reportUnusedKeys)
                if (!used.Contains(key) && raw.TryGetValue(key, out string? unused) && !omitted.Any(entry => entry.SourceKey == key))
                    omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, key, OriginalHex: HexOrNull(unused)));
        foreach (string section in ignoredSections)
            omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, section));

        ThemeTokenTheme variant = declared ?? ExternalThemeFile.InferBase(backgroundHex, textHex);
        if (!UserThemeLibrary.TryNormalizeName(name, out _))
            name = string.IsNullOrWhiteSpace(fileName) ? null : Path.GetFileNameWithoutExtension(fileName);
        ThemeImportReport report = ThemeImportReport.Create(origin, mapped, omitted);
        return ExternalThemeFile.Create(name, values, variant, origin, report);

        void Record(string seed, string key, Rgba color, string hex)
        {
            values[seed] = hex;
            used.Add(key);
            mapped.Add(EntryFor(seed, key, color, hex));
        }

        double AccentContrast(string hex) => Math.Min(ContrastRules.Contrast(hex, backgroundHex), ContrastRules.Contrast(hex, panelHex));
    }

    // A color that needed compositing is reported as derived, with the value from the file and the one that results.
    private static ThemeImportEntry EntryFor(string seed, string key, Rgba color, string hex) => color.A == 255
        ? new ThemeImportEntry(ThemeImportOutcome.Direct, seed, key, hex, hex)
        : new ThemeImportEntry(ThemeImportOutcome.Derived, seed, key, color.ToString(), hex);

    private static (string Key, Rgba Color)? FirstColor(Dictionary<string, string> raw, string[] keys, List<ThemeImportEntry> omitted)
    {
        foreach (string key in keys)
        {
            if (!raw.TryGetValue(key, out string? value)) continue;
            if (Rgba.TryParse(value, out Rgba color)) return (key, color);
            // A present but malformed value is skipped in favor of the next candidate and named in the report.
            if (!omitted.Any(entry => entry.SourceKey == key))
                omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, TargetSeed: null, key));
        }
        return null;
    }

    private static string? HexOrNull(string value) => Rgba.TryParse(value, out Rgba color) ? color.ToString() : null;

    private static Dictionary<string, string> StringMembers(JsonElement element)
    {
        // The last duplicate wins, like the JSON parsers VS Code and Windows Terminal use. A null value unsets the
        // member and removes any earlier value, so a revoked color stays revoked; other non-strings are skipped.
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } value)
                result[property.Name] = value;
            else if (property.Value.ValueKind == JsonValueKind.Null)
                result.Remove(property.Name);
        }
        return result;
    }

    private static bool IsString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String;

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static ThemeFileException Invalid() => new(ThemeFileError.Invalid);

    /// <summary>A color of a foreign file with alpha: <c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    internal readonly record struct Rgba(byte R, byte G, byte B, byte A)
    {
        internal static Rgba Black { get; } = new(0, 0, 0, 255);
        internal static Rgba White { get; } = new(255, 255, 255, 255);

        internal static bool TryParse(string? text, out Rgba color)
        {
            color = default;
            string? value = text?.Trim();
            if (value is not { Length: > 1 } || value[0] != '#') return false;
            ReadOnlySpan<char> digits = value.AsSpan(1);
            if (digits.IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0) return false;
            switch (digits.Length)
            {
                case 3 or 4:
                    color = new Rgba(Nibble(digits[0]), Nibble(digits[1]), Nibble(digits[2]), digits.Length == 4 ? Nibble(digits[3]) : (byte)255);
                    return true;
                case 6 or 8:
                    color = new Rgba(Pair(digits[..2]), Pair(digits[2..4]), Pair(digits[4..6]), digits.Length == 8 ? Pair(digits[6..8]) : (byte)255);
                    return true;
                default:
                    return false;
            }
        }

        internal static Rgba FromHex(string hex) => TryParse(hex, out Rgba color) ? color : throw new ArgumentException("Not a color.", nameof(hex));

        /// <summary>Source-over compositing onto an opaque backdrop, as an upper-case <c>#RRGGBB</c>.</summary>
        internal string CompositeOver(Rgba backdrop)
        {
            static int Mix(byte top, byte below, int alpha) => (top * alpha + below * (255 - alpha) + 127) / 255;
            return string.Create(CultureInfo.InvariantCulture,
                $"#{Mix(R, backdrop.R, A):X2}{Mix(G, backdrop.G, A):X2}{Mix(B, backdrop.B, A):X2}");
        }

        public override string ToString() => A == 255
            ? string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}")
            : string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{A:X2}");

        private static byte Nibble(char digit) => (byte)((digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10) * 17);

        private static byte Pair(ReadOnlySpan<char> digits) => byte.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }
}
