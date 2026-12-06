using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using MeowChan.Http;

namespace MeowChan.Desktop.Theming;

/// <summary>Extracts palette declarations from GTK CSS without applying any stylesheet rules.</summary>
internal sealed class GtkCssColorExtractor(int limitKiB)
{
    internal const int DefaultKiB = 1024, MinimumKiB = 16, MaximumKiB = 1024;
    internal const int MaximumColors = 512;
    private const int MaximumImports = 32;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Ordered by preference. Each spelling is an allowlisted report key.
    private static readonly (string Seed, string[] Names)[] Roles =
    [
        ("Workspace.Background", ["--view-bg-color", "@view_bg_color", "@theme_base_color", "@content_view_bg", "--window-bg-color", "@window_bg_color", "@theme_bg_color"]),
        ("Workspace.Panel", ["--window-bg-color", "@window_bg_color", "@theme_bg_color"]),
        ("Workspace.Card", ["--card-bg-color", "@card_bg_color"]),
        ("Workspace.Overlay", ["--popover-bg-color", "@popover_bg_color", "--dialog-bg-color", "@dialog_bg_color", "@tooltip_background"]),
        ("Workspace.Text", ["--view-fg-color", "@view_fg_color", "@theme_text_color", "--window-fg-color", "@window_fg_color", "@theme_fg_color"]),
        ("Workspace.Muted", ["--insensitive-fg-color", "@insensitive_fg_color"]),
        ("Workspace.Accent", ["--accent-bg-color", "@accent_bg_color", "@theme_selected_bg_color", "--accent-color", "@accent_color", "@link_color"]),
        ("Workspace.OnAccent", ["--accent-fg-color", "@accent_fg_color", "@theme_selected_fg_color"]),
        ("Workspace.Border", ["--border-color", "@borders"]),
        ("Workspace.Error", ["--destructive-bg-color", "@destructive_bg_color", "--error-bg-color", "@error_bg_color", "--error-color", "@error_color"]),
        ("Workspace.Warning", ["--warning-bg-color", "@warning_bg_color", "--warning-color", "@warning_color"]),
        ("Workspace.Success", ["--success-bg-color", "@success_bg_color", "--success-color", "@success_color"]),
        ("Workspace.ReaderGreentext", ["--success-color", "@success_color", "--success-bg-color", "@success_bg_color"])
    ];

    private readonly Dictionary<string, string> _definitions = new(StringComparer.Ordinal);
    private int _remainingBytes = Math.Clamp(limitKiB, MinimumKiB, MaximumKiB) * 1024;
    private int _declarationCount;
    internal bool UsesResources { get; set; }
    internal bool SkippedImports { get; set; }

    internal readonly record struct Statement(string? Name, string Value);

    internal static async Task<ThemeFileData> ReadManualAsync(Stream stream, string? name, int limitKiB,
        CancellationToken cancellationToken)
    {
        var extractor = new GtkCssColorExtractor(limitKiB);
        foreach (Statement statement in await extractor.ScanAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            if (statement.Name != null) extractor.Define(statement);
            else extractor.SkipImport(statement.Value);
        }

        string? title = Path.GetFileNameWithoutExtension(name);
        return extractor.Build(title) ?? throw new ThemeFileException(extractor.UsesResources
            || IsAdwaita(title) ? ThemeFileError.GtkResources : ThemeFileError.Invalid);
    }

    internal static bool IsAdwaita(string? name) =>
        string.Equals(name, "Adwaita", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "Adwaita-dark", StringComparison.OrdinalIgnoreCase);

    internal void Define(Statement statement) => _definitions[statement.Name!] = statement.Value;

    internal bool HasPalette()
    {
        var evaluator = new GtkCssColorValue(_definitions);
        return Roles.Any(role => role.Names.Any(name => evaluator.Resolve(name) != null));
    }

    internal void SkipImport(string target)
    {
        UsesResources |= target.StartsWith("resource:", StringComparison.OrdinalIgnoreCase);
        SkippedImports = true;
    }

    internal async Task<List<Statement>> ScanAsync(Stream stream, CancellationToken cancellationToken)
    {
        var scanner = new Scanner(this);
        byte[] buffer = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(_remainingBytes + 1, buffer.Length)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (stream is FileStream) Interlocked.Add(ref TransferMeter.For(TransferMeter.LocalKey).DiskRead, read);
            if (read > _remainingBytes) throw new ThemeFileException(ThemeFileError.TooLarge);
            _remainingBytes -= read;
            for (int i = 0; i < read; i++) scanner.Push(buffer[i]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return scanner.Statements;
    }

    internal ThemeFileData? Build(string? name, bool? preferDark = null)
    {
        var selected = new Dictionary<string, (string Source, GtkCssColor Color)>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var evaluator = new GtkCssColorValue(_definitions);
        foreach (var (seed, names) in Roles)
        {
            foreach (string source in names)
            {
                if (evaluator.Resolve(source) is not { } color) continue;
                selected.Add(seed, (source, color));
                used.Add(source);
                break;
            }
        }

        if (selected.Count == 0) return null;
        bool dark = InferDark();
        ThemeTokenTheme variant = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
        Color backdrop = dark ? Colors.Black : Colors.White;
        Color background = Flatten("Workspace.Background", backdrop);
        Color panel = Flatten("Workspace.Panel", background);
        Color accent = Flatten("Workspace.Accent", panel);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var mapped = new List<ThemeImportEntry>();
        foreach (var (seed, (source, color)) in selected)
        {
            Color baseColor = seed switch
            {
                "Workspace.Background" => backdrop,
                "Workspace.Panel" or "Workspace.Text" or "Workspace.ReaderGreentext" => background,
                "Workspace.OnAccent" => accent,
                _ => panel
            };
            string hex = ThemeColorMath.Format(color.CompositeOver(baseColor));
            values.Add(seed, hex);
            mapped.Add(new ThemeImportEntry(color.A == 1 ? ThemeImportOutcome.Direct : ThemeImportOutcome.Derived,
                seed, source, color.A == 1 ? hex : null, hex));
        }

        var omitted = Roles.SelectMany(role => role.Names).Distinct(StringComparer.Ordinal)
            .Where(source => _definitions.ContainsKey(source) && !used.Contains(source))
            .Select(source => new ThemeImportEntry(ThemeImportOutcome.Omitted, null, source)).ToList();
        if (SkippedImports) omitted.Add(new ThemeImportEntry(ThemeImportOutcome.Omitted, null, "@import"));

        ThemeColorOverrides overrides = dark ? ThemeColorOverrides.Create(null, values) : ThemeColorOverrides.Create(values, null);
        return new ThemeFileData(UserThemeLibrary.TryNormalizeName(name, out string title) ? title : "GTK", variant, overrides)
        {
            Origin = ThemeImportOrigin.Gtk,
            ImportReport = ThemeImportReport.Create(ThemeImportOrigin.Gtk, mapped, omitted)
        };

        Color Flatten(string seed, Color under) =>
            selected.TryGetValue(seed, out var item) ? item.Color.CompositeOver(under) : under;

        bool InferDark()
        {
            bool hasBackground = selected.TryGetValue("Workspace.Background", out var bg);
            bool hasText = selected.TryGetValue("Workspace.Text", out var fg);
            if (hasBackground && hasText && bg.Color.A > 0 && fg.Color.A > 0)
                return Luminance(bg.Color) < Luminance(fg.Color);
            if (hasBackground && bg.Color.A == 1) return Luminance(bg.Color) < 0.179;
            return preferDark ?? (!hasText || Luminance(fg.Color) >= 0.179);
        }

        static double Luminance(GtkCssColor color) => ContrastRules.Luminance(ThemeColorMath.Format(color.Opaque));
    }

    // Only the current statement is buffered. Braces, strings and comments are tracked even in skipped rules.
    private sealed class Scanner(GtkCssColorExtractor owner)
    {
        private static ReadOnlySpan<byte> AdwaitaStub => "Adwaita is now part of GTK"u8;
        private readonly byte[] _statement = new byte[4096];
        private int _length, _braces, _parentheses, _imports, _adwaitaMatch;
        private byte _quote;
        private bool _root, _comment, _star, _slash, _escaped, _overflow;
        internal List<Statement> Statements { get; } = [];

        internal void Push(byte value)
        {
            if (_comment)
            {
                if (_star && value == '/') { _comment = false; _star = false; Append((byte)' '); }
                else _star = value == '*';
                if (!owner.UsesResources)
                {
                    if (value == AdwaitaStub[_adwaitaMatch])
                        owner.UsesResources = ++_adwaitaMatch == AdwaitaStub.Length;
                    else
                        _adwaitaMatch = value == AdwaitaStub[0] ? 1 : 0;
                }
                return;
            }

            if (_escaped) { _escaped = false; Append(value); return; }
            if (_quote != 0)
            {
                if (value == _quote) _quote = 0;
                else _escaped = value == '\\';
                Append(value);
                return;
            }

            if (_slash)
            {
                _slash = false;
                if (value == '*') { _comment = true; _adwaitaMatch = 0; return; }
                Append((byte)'/');
            }

            switch (value)
            {
                case (byte)'/': _slash = true; return;
                case (byte)'\\': _escaped = true; break;
                case (byte)'"' or (byte)'\'': _quote = value; break;
                case (byte)'(': _parentheses++; break;
                case (byte)')' when _parentheses > 0: _parentheses--; break;
                case (byte)'{' when _parentheses == 0:
                    if (_braces == 0) _root = Take().SequenceEqual(":root".AsSpan());
                    _braces++;
                    Reset();
                    return;
                case (byte)'}' when _parentheses == 0:
                    if (_root && _braces == 1) FinishStatement();
                    if (_braces > 0) _braces--;
                    if (_braces == 0) _root = false;
                    Reset();
                    return;
                case (byte)';' when _parentheses == 0:
                    FinishStatement();
                    Reset();
                    return;
            }

            Append(value);
        }

        private void FinishStatement()
        {
            ReadOnlySpan<char> statement = Take();
            if (_braces == 0 && EatDirective(ref statement, "@import"))
            {
                if (++_imports <= MaximumImports) Statements.Add(new Statement(null, ImportTarget(statement)));
                else owner.SkipImport(string.Empty);
                return;
            }

            if (_braces == 0 && EatDirective(ref statement, "@define-color"))
            {
                int length = 0;
                while (length < statement.Length && GtkCssColorValue.IsNameChar(statement[length])) length++;
                if (length > 0 && length < statement.Length && char.IsWhiteSpace(statement[length]))
                    AddDefinition("@" + statement[..length].ToString(), statement[length..]);
            }
            else if (_root && _braces == 1 && statement.StartsWith("--", StringComparison.Ordinal))
            {
                int colon = statement.IndexOf(':');
                if (colon < 3) return;
                ReadOnlySpan<char> name = statement[..colon].TrimEnd();
                if (GtkCssColorValue.IsName(name[2..])) AddDefinition(name.ToString(), statement[(colon + 1)..]);
            }
        }

        private void AddDefinition(string name, ReadOnlySpan<char> expression)
        {
            if (++owner._declarationCount > MaximumColors) throw new ThemeFileException(ThemeFileError.TooLarge);
            Statements.Add(new Statement(name, expression.Trim().ToString()));
        }

        private void Append(byte value)
        {
            if (_braces != 0 && !(_root && _braces == 1)) return;
            if (_length < _statement.Length) _statement[_length++] = value;
            else _overflow = true;
        }

        private void Reset() { _length = 0; _overflow = false; }

        private ReadOnlySpan<char> Take()
        {
            if (_overflow || _length == 0) return [];
            ReadOnlySpan<byte> bytes = _statement.AsSpan(0, _length);
            while (!bytes.IsEmpty && bytes[0] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f') bytes = bytes[1..];
            if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
            if (bytes.IsEmpty) return [];
            try { return Utf8.GetString(bytes).AsSpan().Trim(); }
            catch (DecoderFallbackException) { return []; }
        }

        private static bool EatDirective(ref ReadOnlySpan<char> statement, string directive)
        {
            if (statement.Length <= directive.Length || !statement.StartsWith(directive, StringComparison.OrdinalIgnoreCase)
                || !char.IsWhiteSpace(statement[directive.Length])) return false;
            statement = statement[directive.Length..].TrimStart();
            return true;
        }

        private static string ImportTarget(ReadOnlySpan<char> value)
        {
            bool url = value.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(")", StringComparison.Ordinal);
            if (url) value = value[4..^1].Trim();
            if (value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0])
                return value[1..^1].ToString();
            if (!url) return string.Empty;
            foreach (char character in value)
                if (char.IsWhiteSpace(character) || character is '\'' or '"' or '(' or ')') return string.Empty;
            return value.ToString();
        }
    }
}
