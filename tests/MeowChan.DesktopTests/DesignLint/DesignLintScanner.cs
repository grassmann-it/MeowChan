using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MeowChan.DesktopTests.DesignLint;

/// <summary>One design-system regression found in a Desktop source file. The line number is for the report only; the
/// baseline is keyed on (rule, file, snippet) so edits that merely move code do not disturb it.</summary>
internal sealed record DesignViolation(string Rule, string File, int Line, string Snippet);

/// <summary>Identifiers of the lint rules. The strings are stored in the baseline file.</summary>
internal static class DesignRules
{
    /// <summary>A numeric FontSize literal whose value is on the type scale: should be a Workspace.Text token or a class.</summary>
    public const string FontSizeLiteral = "font-size-literal";
    /// <summary>A numeric FontSize literal whose value is not on the type scale at all.</summary>
    public const string FontSizeOffScale = "font-size-off-scale";
    /// <summary>A hex colour (#RGB, #RRGGBB, #AARRGGBB) outside WorkspaceStyles.axaml.</summary>
    public const string ColorHex = "color-hex";
    /// <summary>Named colours and raw colour construction outside theme data and colour processing.</summary>
    public const string ColorCode = "color-code";
    /// <summary>Spacing, ItemSpacing, LineSpacing, RowSpacing, ColumnSpacing, Margin, Padding with a literal off the 0/2/4/8/12/16/24/32 grid.</summary>
    public const string SpacingOffGrid = "spacing-off-grid";
    /// <summary>A symbol or arrow character used as the icon of a button or label instead of a catalog path.</summary>
    public const string GlyphIcon = "glyph-icon";
    /// <summary>A hand-drawn chevron outside IconCatalog.</summary>
    public const string ChevronGeometry = "chevron-geometry";
    /// <summary>RowHeight as a literal instead of WorkspaceMetrics.</summary>
    public const string RowHeightLiteral = "row-height-literal";
    /// <summary>Height/MinHeight literal on a button or input control instead of a Workspace.Size token.</summary>
    public const string ControlHeightLiteral = "control-height-literal";
    /// <summary>The page root does not take its inset from Workspace.Inset.Page.</summary>
    public const string PageInset = "page-inset";
    public const string PanelTextStyle = "panel-text-style";
    /// <summary>A non-zero numeric CornerRadius literal (XAML attribute/setter or <c>new CornerRadius(4)</c>) instead of a Workspace.Shape.Radius.* role (TS-20 / P6).</summary>
    public const string RadiusLiteral = "radius-literal";
    /// <summary>A retired <c>Workspace.Radius.*</c> key instead of the single <c>Workspace.Shape.Radius.*</c> family (Fable P6).</summary>
    public const string LegacyRadiusKey = "legacy-radius-key";
    /// <summary><c>{StaticResource}</c> on a structural token the runtime publishes live (radius roles, control/table sizes, insets, text sizes): the value freezes at startup and ignores shape/density/text changes (TS-70).</summary>
    public const string StaticStructuralToken = "static-structural-token";

    public static readonly string[] All =
    {
        FontSizeLiteral, FontSizeOffScale, ColorHex, ColorCode, SpacingOffGrid, GlyphIcon, ChevronGeometry, RowHeightLiteral, ControlHeightLiteral, PageInset, PanelTextStyle, RadiusLiteral, LegacyRadiusKey, StaticStructuralToken
    };
}

/// <summary>A documented, permanent exception (not a debt): the violation is allowed because the design spec names it.</summary>
internal sealed record DesignException(string Rule, string File, string SnippetContains, string Reason);

/// <summary>A documented layout contract that the general rules would flag: one exact statement inside one exactly
/// declared method of one file. Unlike <see cref="DesignException"/> it is never file-wide: it only matches when the method
/// signature is as declared and the whole source line is <c>Statement</c>, and it consumes at most one violation
/// per contract, so a second or changed statement stays reported.</summary>
internal sealed record DesignLayoutContract(string Rule, string File, string Signature, string Statement, string Snippet, string Reason);

/// <summary>
/// Text-level lint of Desktop/**/*.axaml and Desktop/**/*.cs against the design system (UX-DESIGNSYSTEM-2026-11-13 P9).
/// Needs no Avalonia application: it reads the sources, strips comments and runs regular expressions (XAML: XDocument for the
/// element-aware rules). WorkspaceStyles.axaml is scanned for rules that apply to the token definitions themselves.
/// </summary>
internal static class DesignLintScanner
{
    public const string StylesFile = "Desktop/WorkspaceStyles.axaml";

    /// <summary>Space scale (Workspace.Space.*) plus zero. Everything else in Spacing/Margin/Padding is off grid.</summary>
    public static readonly double[] SpaceGrid = { 0, 2, 4, 8, 12, 16, 24, 32 };

    /// <summary>Fallback when WorkspaceStyles.axaml cannot be parsed. Normally read from the Workspace.Text.* tokens.</summary>
    private static readonly double[] FallbackTypeScale = { 10, 11, 12, 13, 14, 15, 18, 24 };

    /// <summary>Documented exceptions from section 1 of the spec. Keep this list short; everything else is baseline debt.</summary>
    public static readonly DesignException[] Exceptions =
    {
        // Media overlays lie on arbitrary image content and stay theme-independent (palette review 2026-11-13, items 4, 5, 6, 8).
        new(DesignRules.ColorCode, "Desktop/VideoPlayMark.cs", "Color.FromArgb", "Video play badge on arbitrary media (palette item 4)."),
        new(DesignRules.ColorCode, "Desktop/VideoPlayMark.cs", "Brushes.White", "Play triangle of the video badge (palette item 4)."),
        new(DesignRules.ColorCode, "Desktop/GalleryViewer.Favorites.cs", "Brushes.White", "Favourite badge star (palette item 5; GalleryFavoriteStateTests pins it)."),
        new(DesignRules.ColorCode, "Desktop/GalleryViewer.Overlay.cs", "Color.FromArgb", "Edge hint over media (palette item 6) and overlay tone alpha."),
        new(DesignRules.ColorCode, "Desktop/GalleryViewer.Overlay.cs", "Color.FromRgb", "Edge hint and fallback tone when the Workspace.Overlay resource is missing."),
        new(DesignRules.ColorCode, "Desktop/GalleryViewer.cs", "Brushes.Black", "Letterbox behind media (palette item 8)."),
        new(DesignRules.ColorCode, "Desktop/ReaderBodyTextBlock.cs", "Colors.Black", "Opacity-mask gradient, not a visible colour."),
        // TH1 runtime palette: the documented variation rules compute colours from the WorkspaceStyles seeds; no literal colour.
        new(DesignRules.ColorCode, "Desktop/Theming/ThemePalette.cs", "Color.FromArgb", "Variation rules derived from theme seeds (scale, mix, alpha)."),
        // TH2 colour overrides: related seeds derived from the user's colour, black/white text on the accent, parsing stored hex.
        new(DesignRules.ColorCode, "Desktop/Theming/ThemeCustomization.cs", "Color.FromArgb", "Seeds derived from user colours, on-colour black/white, stored hex."),
        // TH4 accent presets: the hex values of the six presets, tuned per variant (ThemeAccentPresetTests runs each through the gate).
        new(DesignRules.ColorHex, "Desktop/Theming/ThemeAccentPresets.cs", "", "Accent preset values of Light and Dark, one place, gate-tested."),
        new(DesignRules.ColorCode, "Desktop/Controls/GalleryFilmstrip.cs", "Colors.Black", "Opacity-mask gradient of the faded strip ends (GL5e), not a visible colour."),
        // Key-cap symbols of shortcut gestures are text of the shortcut label, not icons.
        new(DesignRules.GlyphIcon, "Desktop/Commands/EffectiveShortcutBindings.cs", "", "Modifier and navigation key symbols (⌘ ⌥ ⇧ ← ↑ ...) in shortcut gesture text."),
        // Reader navigation capsule (reader-navigation-bar): 32 dip buttons + 2 x 3 padding + 2 x 1 border = ReaderNavigationLayout.BarHeight 40.
        new(DesignRules.SpacingOffGrid, "Desktop/Views/Archive/ArchivePage.axaml", "Padding=\"3\"", "Reader navigation capsule inset: keeps the pinned 40 dip bar height (ReaderNavigationBarTests)."),
        new(DesignRules.GlyphIcon, "Desktop/Localization/PlatformKeyNames.cs", "", "The macOS Option key symbol (⌥) as the modifier name inside running texts, the same glyph as the shortcut labels."),
    };

    // The compact header now uses normal 4/8-DIP spacing. It needs no off-grid waiver.
    public static readonly DesignLayoutContract[] LayoutContracts = [];

    private static readonly Regex FontSizeXaml = new(
        @"(?:\bFontSize\s*=\s*""|Property\s*=\s*""FontSize""\s+Value\s*=\s*"")(?<v>[0-9]+(?:\.[0-9]+)?)""", RegexOptions.Compiled);
    private static readonly Regex FontSizeCode = new(
        @"\bFontSize\s*=\s*(?<v>[0-9]+(?:\.[0-9]+)?)[dDfF]?(?![\w.(])|FontSizeProperty\s*,\s*(?<v>[0-9]+(?:\.[0-9]+)?)[dDfF]?(?![\w.(])", RegexOptions.Compiled);

    private static readonly Regex HexColor = new(@"#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3,4})(?![0-9A-Za-z])", RegexOptions.Compiled);
    private static readonly Regex ColorCodeApi = new(
        @"\bBrushes\.(?!Transparent\b)\w+|\bColors\.(?!Transparent\b)\w+|\bColor\.(?:FromRgb|FromArgb|FromUInt32|Parse|TryParse)\b|\bnew\s+(?:(?:global::)?Avalonia\.Media\.)?Color\s*\(", RegexOptions.Compiled);

    // These members convert incoming/system/media colors or colors that already came from the theme.
    // A paint site remains subject to the rule even when it copies a channel expression from one of them.
    private static readonly HashSet<(string File, string Member)> ChannelConversionMembers =
    [
        ("Desktop/Controls/ThemeColorPicker.cs", "Opaque"),
        ("Desktop/LinuxAppearancePortal.cs", "TryParsePortalRgb"),
        ("Desktop/LinuxAppearancePortal.cs", "TryParseKdeRgb"),
        ("Desktop/Theming/GtkCssColorValue.cs", "Opaque"),
        ("Desktop/Theming/GtkCssColorValue.cs", "CompositeOver"),
        ("Desktop/Theming/LinuxPortalAccent.cs", "FromPlatformSettings"),
        ("Desktop/Theming/LinuxPortalAccent.cs", "TryFromNormalizedRgb"),
        ("Desktop/Theming/MediaAccentContrastClamp.cs", "Clamp"),
        ("Desktop/Theming/MediaAccentQuantizer.cs", "QuantizeBgra"),
        ("Desktop/Theming/MediaAccentTransition.cs", "InterpolateColor"),
        ("Desktop/Theming/SystemAccentPolicy.cs", "FitSavedAccent"),
        ("Desktop/Theming/SystemAccentService.cs", "Evaluate"),
        ("Desktop/Theming/ThemeConfiguratorModel.AutoContrast.cs", "Toward"),
        ("Desktop/Views/Settings/SettingsEditor.ThemeColors.cs", "OnAccentDraftChanged"),
        ("Desktop/WindowMaterialPresentation.cs", "UpdateTint"),
        ("Desktop/WindowMaterialPresentation.cs", "OpaqueTint"),
    ];

    private static readonly Regex SpacingXaml = new(
        @"(?:\b(?<n>(?:Item|Line|Row|Column)?Spacing)\s*=\s*""|Property\s*=\s*""(?<n>(?:Item|Line|Row|Column)?Spacing)""\s+Value\s*=\s*"")(?<v>[^""{]*)""", RegexOptions.Compiled);
    private static readonly Regex ThicknessXaml = new(
        @"(?:\b(?<n>Margin|Padding)\s*=\s*""|Property\s*=\s*""(?<n>Margin|Padding)""\s+Value\s*=\s*"")(?<v>[^""{]*)""", RegexOptions.Compiled);
    private static readonly Regex SpacingCode = new(
        @"\b(?<n>(?:Item|Line|Row|Column)?Spacing)\s*=\s*(?<v>-?[0-9]+(?:\.[0-9]+)?)[dDfF]?(?![\w.(])", RegexOptions.Compiled);
    private static readonly Regex ThicknessCode = new(
        @"(?:(?<n>\w+)\s*=\s*)?new\s+(?:[A-Za-z_][\w]*\.)*Thickness\s*\((?<v>[^()]*)\)", RegexOptions.Compiled);
    /// <summary>Target-typed <c>new(a, b)</c> where the type is known to be a Thickness: the Margin/Padding properties and a
    /// declaration <c>Thickness name = new(...)</c> (a bare <c>new(</c> elsewhere has no visible type and is not guessed).</summary>
    private static readonly Regex ThicknessTargetTyped = new(
        @"(?:\b(?<n>Margin|Padding)\s*=|\bThickness\??\s+\w+\s*=)\s*new\s*\((?<v>[^()]*)\)", RegexOptions.Compiled);

    private static readonly Regex RowHeightXaml = new(
        @"(?:\bRowHeight\s*=\s*""|Property\s*=\s*""RowHeight""\s+Value\s*=\s*"")(?<v>[0-9]+(?:\.[0-9]+)?)""", RegexOptions.Compiled);
    private static readonly Regex RowHeightCode = new(
        @"\bRowHeight\s*=\s*(?<v>[0-9]+(?:\.[0-9]+)?)[dDfF]?(?![\w.(])", RegexOptions.Compiled);

    /// <summary>Controls whose height must come from a Workspace.Size token.</summary>
    private static readonly HashSet<string> HeightControls = new(StringComparer.Ordinal)
    {
        "Button", "ToggleButton", "RepeatButton", "SplitButton", "TextBox", "ComboBox", "NumericUpDown", "AutoCompleteBox",
        "DatePicker", "CalendarDatePicker", "SearchBox", "TagInput", "AccessibleNumberInput", "AddInput"
    };
    private static readonly Regex NewControl = new(
        @"\bnew\s+(?<t>" + string.Join("|", HeightControls) + @")\b\s*(?:\([^()]*\))?\s*\{", RegexOptions.Compiled);
    private static readonly Regex HeightAssign = new(
        @"\b(?<n>(?:Min)?Height)\s*=\s*(?<v>[0-9]+(?:\.[0-9]+)?)[dDfF]?(?![\w.(])", RegexOptions.Compiled);

    private static readonly Regex CodeString = new(@"""(?<s>(?:[^""\\\r\n]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex XamlAttr = new(@"\b(?<n>[A-Za-z][\w.:]*)\s*=\s*""(?<s>[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex XamlText = new(@">(?<s>[^<>{}]{1,10})<", RegexOptions.Compiled);

    /// <summary>The page roots and how to find the element that must carry the page inset. P2 may move the locator.</summary>
    private sealed record PageRoot(string File, string? NamedElement, string[] FirstChildPath,
        string InsetResource = "Workspace.Inset.Page");

    private static readonly PageRoot[] PageRoots =
    {
        new("Desktop/Shell/MainWindow.axaml", "WorkspaceBody", Array.Empty<string>(), "Workspace.Inset.WorkArea"), // Downloads
        // Sources is a SourceContent payload inside PluginsPage; ScanMergedSourcesInset checks the composed owner below.
        new("Desktop/Views/Plugins/PluginsPage.axaml", null, new[] { "Grid" }),
        new("Desktop/Views/Diagnostics/DiagnosticsPage.axaml", null, new[] { "DockPanel" }),
        new("Desktop/Views/Statistics/StatisticsPage.axaml", "StatisticsScroll", new[] { "StackPanel" }),
        new("Desktop/Views/Archive/ArchivePage.axaml", "ArchiveRoot", Array.Empty<string>()),
        new("Desktop/Views/Rules/RulesPage.axaml", null, new[] { "Grid", "Grid" }), // inner page area; the footer below it is full width
        new("Desktop/Views/Settings/SettingsEditor.axaml", null, new[] { "Grid" }),
    };

    /// <summary>Pages built in code: the file must reference Workspace.Inset.Page somewhere.</summary>
    private static readonly string[] CodePageFiles = { "Desktop/Views/Media/MediaPage.cs" };

    // ---- enumeration ------------------------------------------------------------------------------------------------

    internal sealed record DesignLintScanStats(
        IReadOnlyList<DesignViolation> Violations,
        int Files,
        long Chars,
        TimeSpan EnumerateElapsed,
        TimeSpan ReadElapsed,
        TimeSpan ScanElapsed);

    public static IReadOnlyList<DesignViolation> ScanRepository(string repositoryRoot) =>
        ScanRepositoryWithStats(repositoryRoot).Violations;

    internal static DesignLintScanStats ScanRepositoryWithStats(string repositoryRoot)
    {
        string desktop = Path.Combine(repositoryRoot, "Desktop");
        long started = Stopwatch.GetTimestamp();
        (string Path, string Relative)[] files = Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".axaml", StringComparison.Ordinal) || p.EndsWith(".cs", StringComparison.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (Path: p, Relative: Path.GetRelativePath(repositoryRoot, p).Replace('\\', '/')))
            .Where(item => !item.Relative.Contains("/obj/", StringComparison.Ordinal) && !item.Relative.Contains("/bin/", StringComparison.Ordinal))
            .ToArray();
        TimeSpan enumerateElapsed = Stopwatch.GetElapsedTime(started);

        started = Stopwatch.GetTimestamp();
        double[] scale = ReadTypeScale(Path.Combine(repositoryRoot, StylesFile));
        string? pluginManagementText = files.Any(item => item.Relative == MergedSourcesFile)
            ? File.ReadAllText(Path.Combine(repositoryRoot, PluginManagementFile)) : null;
        string[] contents = new string[files.Length];
        long totalChars = 0;
        for (int i = 0; i < files.Length; i++)
        {
            string text = File.ReadAllText(files[i].Path);
            contents[i] = text;
            totalChars += text.Length;
        }
        TimeSpan readElapsed = Stopwatch.GetElapsedTime(started);

        // Materialize the live structural key set on the caller thread before parallel scanning.
        _ = LiveStructuralKeys.Value;

        started = Stopwatch.GetTimestamp();
        IReadOnlyList<DesignViolation>[] perFile = new IReadOnlyList<DesignViolation>[files.Length];
        Parallel.For(0, files.Length, i =>
        {
            string relative = files[i].Relative;
            string? insetOwner = relative == MergedSourcesFile ? pluginManagementText : null;
            perFile[i] = ScanFile(relative, contents[i], scale, insetOwner);
        });
        List<DesignViolation> all = new();
        for (int i = 0; i < perFile.Length; i++) all.AddRange(perFile[i]);
        TimeSpan scanElapsed = Stopwatch.GetElapsedTime(started);
        return new DesignLintScanStats(all, files.Length, totalChars, enumerateElapsed, readElapsed, scanElapsed);
    }

    /// <summary>Reads Workspace.Text.* sizes from the token file so the scale follows the design system.</summary>
    public static double[] ReadTypeScale(string stylesPath)
    {
        try
        {
            string text = File.ReadAllText(stylesPath);
            List<double> values = Regex.Matches(text, @"x:Key=""Workspace\.Text\.\w+"">\s*(?<v>[0-9]+(?:\.[0-9]+)?)\s*<", RegexOptions.None)
                .Select(m => double.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture)).Distinct().OrderBy(v => v).ToList();
            return values.Count > 0 ? values.ToArray() : FallbackTypeScale;
        }
        catch (IOException)
        {
            return FallbackTypeScale;
        }
    }

    internal const string MergedSourcesFile = "Desktop/Views/Sources/SourcesPage.axaml";
    internal const string PluginManagementFile = "Desktop/Views/Plugins/PluginsPage.axaml";

    public static IReadOnlyList<DesignViolation> ScanFile(string relativePath, string content, double[]? typeScale = null, string? mergedInsetOwner = null) =>
        ScanFileWith(relativePath, content, typeScale, LayoutContracts, mergedInsetOwner);

    /// <summary>The scan with an explicit contract list; an empty list shows every violation the contracts would cover.</summary>
    internal static IReadOnlyList<DesignViolation> ScanFileWith(string relativePath, string content, double[]? typeScale, IReadOnlyList<DesignLayoutContract> contracts, string? mergedInsetOwner = null)
    {
        bool xaml = relativePath.EndsWith(".axaml", StringComparison.Ordinal);
        if (relativePath == StylesFile)
        {
            // The token file is exempt from the style rules, but its own styles must not freeze live tokens or reintroduce retired radius keys.
            string styles = StripXamlComments(content);
            List<DesignViolation> frozen = new();
            LineIndex styleLines = new(styles);
            ScanStaticStructuralTokens(relativePath, styles, styleLines, frozen);
            ScanChevronGeometry(relativePath, styles, styleLines, frozen);
            ScanLegacyRadiusKeys(relativePath, styles, styleLines, frozen);
            return frozen;
        }
        typeScale ??= FallbackTypeScale;
        string text = xaml ? StripXamlComments(content) : StripCodeComments(content);
        LineIndex lines = new(text);
        List<DesignViolation> found = new();
        SyntaxNode? syntaxRoot = null;
        XDocument? xamlDoc = null;
        SyntaxNode ParseSyntax() => syntaxRoot ??= CSharpSyntaxTree.ParseText(text).GetRoot();
        XDocument ParseXaml()
        {
            if (xamlDoc != null) return xamlDoc;
            try { return xamlDoc = XDocument.Parse(text, LoadOptions.SetLineInfo); }
            catch (System.Xml.XmlException ex)
            {
                throw new InvalidDataException("Design lint cannot parse " + relativePath + ": " + ex.Message, ex);
            }
        }

        ScanFontSize(relativePath, text, xaml, lines, typeScale, found);
        ScanColors(relativePath, text, xaml, lines, found, ParseSyntax);
        ScanSpacing(relativePath, text, xaml, lines, found);
        ScanGlyphs(relativePath, text, xaml, lines, found, ParseSyntax);
        ScanChevronGeometry(relativePath, text, lines, found);
        ScanHeights(relativePath, text, xaml, lines, found, ParseXaml);
        ScanRadiusLiterals(relativePath, text, xaml, lines, found);
        ScanLegacyRadiusKeys(relativePath, text, lines, found);
        if (xaml) ScanStaticStructuralTokens(relativePath, text, lines, found);
        ScanPanelTextStyles(relativePath, text, xaml, lines, found, ParseSyntax, ParseXaml);
        if (xaml) ScanPageInset(relativePath, text, found, mergedInsetOwner, ParseXaml);
        else if (CodePageFiles.Contains(relativePath, StringComparer.Ordinal)) ScanCodePageInset(relativePath, text, found);

        if (!xaml) ApplyLayoutContracts(relativePath, text, lines, found, contracts);

        return found.Where(v => !IsException(v)).OrderBy(v => v.Line).ToList();
    }

    // Both XAML geometry values (including resource bodies) and C# path strings share the same mini-language.
    private static readonly Regex GeometryLiteral = new(
        """(?<=[">])\s*(?<path>[Mm]\s*[-+.\d][MmLlZz\d\s.,+\-]*)\s*(?=["<])""", RegexOptions.Compiled);
    private static readonly Regex GeometryToken = new(
        @"[MmLlZz]|[-+]?(?:\d+(?:\.\d*)?|\.\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static void ScanChevronGeometry(string file, string text, LineIndex lines, List<DesignViolation> found)
    {
        if (file == "Desktop/Theming/IconCatalog.cs") return;
        foreach (Match literal in GeometryLiteral.Matches(text))
        {
            Group path = literal.Groups["path"];
            if (IsChevronGeometry(path.Value))
                found.Add(new(DesignRules.ChevronGeometry, file, lines.LineOf(path.Index), path.Value.Trim()));
        }
    }

    private static bool IsChevronGeometry(string data)
    {
        MatchCollection tokens = GeometryToken.Matches(data);
        List<(double X, double Y)> points = [];
        (double X, double Y) previous = default;
        bool closed = false;
        char command = 'M';
        for (int i = 0; i < tokens.Count;)
        {
            string value = tokens[i].Value;
            if (value is "z" or "Z")
            {
                if (i != tokens.Count - 1) return false;
                closed = true;
                break;
            }
            if (value is "m" or "M" or "l" or "L")
            {
                command = value[0];
                if (points.Count > 0 && command is 'm' or 'M') return false;
                i++;
            }
            if (i + 1 >= tokens.Count
                || !double.TryParse(tokens[i++].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(tokens[i++].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                return false;
            if (char.IsLower(command)) { x += previous.X; y += previous.Y; }
            previous = (x, y);
            points.Add(previous);
        }

        if (!closed) return points.Count == 3 && IsChevron(points[0], points[1], points[2]);
        // A filled outline has two parallel chevrons around its perimeter.
        return points.Count == 6 && Enumerable.Range(0, 3).Any(start =>
            IsChevron(points[start], points[start + 1], points[start + 2])
            && IsChevron(points[start + 3], points[(start + 4) % 6], points[(start + 5) % 6]));
    }

    private static bool IsChevron((double X, double Y) start, (double X, double Y) tip, (double X, double Y) end)
    {
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.00001;
        static bool Between(double a, double b, double c) => b > Math.Min(a, c) && b < Math.Max(a, c);
        return Same(start.Y, end.Y) && !Same(start.Y, tip.Y) && Between(start.X, tip.X, end.X)
            || Same(start.X, end.X) && !Same(start.X, tip.X) && Between(start.Y, tip.Y, end.Y);
    }

    private static readonly Regex StaticResourceKey = new(@"\{\s*StaticResource\s+(?<k>[^\s}]+)\s*\}", RegexOptions.Compiled);

    private static readonly Lazy<HashSet<string>> LiveStructuralKeys = new(() =>
    {
        // The set comes from the structural resources the runtime publishes, so a new live token is covered without editing this list.
        MeowChan.Desktop.Theming.ResolvedDesignTokens tokens = MeowChan.Desktop.Theming.ThemeTokenResolver.Resolve(null, MeowChan.Desktop.Theming.ThemeTokenTheme.Dark, new Config().PersonalDesignTokens).Tokens!;
        Avalonia.Controls.ResourceDictionary resources = new();
        MeowChan.Desktop.Theming.DesignTokenRuntime.WriteStructuralResources(resources, tokens);
        return resources.Keys.OfType<string>()
            .Where(k => k.StartsWith("Workspace.Type.", StringComparison.Ordinal)
                || (k.StartsWith("Workspace.Shape.Radius.", StringComparison.Ordinal)
                    && k is not ("Workspace.Shape.Radius.Outer" or "Workspace.Shape.Radius.Band"))
                || k.StartsWith("Workspace.Accent.SelectionBar.", StringComparison.Ordinal)
                || k == "Workspace.AccentRole.SelectionBarWidth"
                || (k.StartsWith("Workspace.Layout.", StringComparison.Ordinal) && !k.StartsWith("Workspace.Layout.Band.", StringComparison.Ordinal))
                || (resources[k] is double or Avalonia.Thickness or Avalonia.CornerRadius
                && (k.StartsWith("Workspace.Size.", StringComparison.Ordinal)
                    || k.StartsWith("Workspace.Inset.", StringComparison.Ordinal) || k.StartsWith("Workspace.Text.", StringComparison.Ordinal)
                    || k.StartsWith("Workspace.LineHeight.", StringComparison.Ordinal) || k.EndsWith("CornerRadius", StringComparison.Ordinal))))
            .ToHashSet(StringComparer.Ordinal);
    });

    /// <summary>The structural keys the runtime republishes on every appearance change (the keys the static-structural-token rule protects).</summary>
    internal static IReadOnlyCollection<string> LiveStructuralTokenKeys => LiveStructuralKeys.Value;

    private static void ScanStaticStructuralTokens(string file, string text, LineIndex lines, List<DesignViolation> found)
    {
        foreach (Match m in StaticResourceKey.Matches(text))
            if (LiveStructuralKeys.Value.Contains(m.Groups["k"].Value))
                found.Add(new DesignViolation(DesignRules.StaticStructuralToken, file, lines.LineOf(m.Index), "StaticResource " + m.Groups["k"].Value));
    }

    private static readonly Regex RadiusXaml = new(
        @"(?:\bCornerRadius\s*=\s*""|Property\s*=\s*""CornerRadius""\s+Value\s*=\s*"")(?<v>[^""{]*)""", RegexOptions.Compiled);
    private static readonly Regex RadiusCode = new(
        @"\bnew\s+(?:[A-Za-z_]\w*\.)*CornerRadius\s*\((?<v>[^()]*)\)", RegexOptions.Compiled);
    private static readonly Regex RadiusTargetTyped = new(
        @"\bCornerRadius\s*=\s*new\s*\((?<v>[^()]*)\)", RegexOptions.Compiled);
    private static readonly Regex LegacyRadiusKeyPattern = new(
        @"\bWorkspace\.Radius\.[A-Za-z0-9_.]+\b", RegexOptions.Compiled);

    /// <summary>TS-20 / P6: a non-zero numeric corner radius must come from a Workspace.Shape.Radius.* role so shape.scale reaches it. Zero (square) is allowed;
    /// an argument list with anything but plain numbers (<c>DiscRadius</c>, <c>size / 2</c>) is computed geometry and not flagged.</summary>
    private static void ScanRadiusLiterals(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found)
    {
        IEnumerable<Match> matches = xaml
            ? RadiusXaml.Matches(text)
            : RadiusCode.Matches(text).Concat(RadiusTargetTyped.Matches(text));
        foreach (Match m in matches)
        {
            string[] parts = m.Groups["v"].Value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) continue;
            double[] numbers = new double[parts.Length];
            bool literal = true;
            for (int i = 0; i < parts.Length && literal; i++)
                literal = double.TryParse(parts[i].TrimEnd('d', 'D', 'f', 'F'), NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]);
            if (!literal || numbers.All(n => n == 0)) continue;
            found.Add(new DesignViolation(DesignRules.RadiusLiteral, file, lines.LineOf(m.Index),
                xaml ? "CornerRadius=\"" + string.Join(",", parts) + "\"" : "CornerRadius(" + string.Join(", ", parts) + ")"));
        }
    }

    /// <summary>P6: only the single <c>Workspace.Shape.Radius.*</c> family is allowed; retired <c>Workspace.Radius.*</c> keys are flagged everywhere in Desktop/.</summary>
    private static void ScanLegacyRadiusKeys(string file, string text, LineIndex lines, List<DesignViolation> found)
    {
        foreach (Match m in LegacyRadiusKeyPattern.Matches(text))
            found.Add(new DesignViolation(DesignRules.LegacyRadiusKey, file, lines.LineOf(m.Index), m.Value));
    }

    private static void ScanPanelTextStyles(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found,
        Func<SyntaxNode> parseSyntax, Func<XDocument> parseXaml)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        bool gallery = name == "GalleryViewer";
        // The Booru panel is maintained by the Booru workstream and has its own typography.
        if (file.StartsWith("Desktop/Views/Booru/", StringComparison.Ordinal)) return;
        if (!gallery && !name.Contains("Panel", StringComparison.Ordinal) && !name.Contains("Sidebar", StringComparison.Ordinal)
            && name is not ("QuickTagSurface" or "QuickTagPopover" or "GalleryDecisionRow" or "MediaFactGrid" or "MediaPositionPill")) return;
        if (xaml)
        {
            try
            {
                foreach (XElement block in parseXaml().Descendants()
                    .Where(element => IsPanelTextType(element.Name.LocalName)))
                {
                    if (block.Attribute("Classes") is { Value.Length: > 0 }
                        || block.Attributes().Any(attribute => attribute.Name.LocalName.StartsWith("Classes.", StringComparison.Ordinal))) continue;
                    found.Add(new(DesignRules.PanelTextStyle, file, ((System.Xml.IXmlLineInfo)block).LineNumber, block.Name.LocalName));
                }
            }
            catch (System.Xml.XmlException) { /* Invalid markup is diagnosed by the XAML compiler. */ }
            return;
        }

        SyntaxNode root = parseSyntax();
        foreach (BaseObjectCreationExpressionSyntax creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            if (gallery && creation.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText != "AddContext") continue;
            TypeSyntax? type = creation is ObjectCreationExpressionSyntax explicitCreation ? explicitCreation.Type
                : (creation.Parent?.Parent as VariableDeclaratorSyntax)?.Parent is VariableDeclarationSyntax declaration ? declaration.Type
                : creation.Parent is ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax method } ? method.ReturnType : null;
            string? typeName = type?.GetLastToken().ValueText;
            if (typeName == null || !IsPanelTextType(typeName)) continue;
            bool styled = creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>()
                .Any(assignment => assignment.Left.ToString() == "Classes" && assignment.Right is InitializerExpressionSyntax { Expressions.Count: > 0 }) == true
                || creation.Parent is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "MetaText";
            if (!styled) found.Add(new(DesignRules.PanelTextStyle, file, lines.LineOf(creation.SpanStart), typeName));
        }
        foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                     .Where(call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "AddContext" }))
        {
            // Gallery's helper takes (panel, text, style, name). A style is required even for a plain body line.
            if (call.ArgumentList.Arguments.Count < 3 || call.ArgumentList.Arguments[2].Expression.IsKind(SyntaxKind.NullLiteralExpression))
                found.Add(new(DesignRules.PanelTextStyle, file, lines.LineOf(call.SpanStart), "AddContext"));
        }
    }

    private static bool IsPanelTextType(string name) => name is "TextBlock" or "SelectableTextBlock" or "TrimTipTextBlock";

    /// <summary>Removes the violations covered by a layout contract: inside the one method with the declared signature, on a line
    /// that is exactly the declared statement; at most one violation per contract.</summary>
    private static void ApplyLayoutContracts(string file, string text, LineIndex lines, List<DesignViolation> found, IReadOnlyList<DesignLayoutContract> contracts)
    {
        foreach (DesignLayoutContract contract in contracts.Where(c => string.Equals(c.File, file, StringComparison.Ordinal)))
        {
            if (!TryFindContractBody(text, contract, out int bodyStart, out int bodyEnd)) continue;
            int first = lines.LineOf(bodyStart);
            int last = lines.LineOf(bodyEnd);
            int index = found.FindIndex(v => v.Rule == contract.Rule && v.Snippet == contract.Snippet && v.Line >= first && v.Line <= last
                && string.Equals(lines.LineText(text, v.Line).Trim(), contract.Statement, StringComparison.Ordinal));
            if (index >= 0) found.RemoveAt(index);
        }
    }

    /// <summary>Finds the body of the contract's method in comment-stripped C# text. Fails closed: no match, more than one
    /// match, or unbalanced braces mean no body, so nothing is covered.</summary>
    internal static bool TryFindContractBody(string strippedText, DesignLayoutContract contract, out int bodyStart, out int bodyEnd)
    {
        bodyStart = bodyEnd = 0;
        string pattern = @"(?<![\w.])" + Regex.Escape(contract.Signature).Replace(@"\ ", @"\s+") + @"\s*\{";
        MatchCollection matches = Regex.Matches(strippedText, pattern, RegexOptions.CultureInvariant);
        if (matches.Count != 1) return false;
        int open = matches[0].Index + matches[0].Length - 1;
        int depth = 0;
        for (int i = open; i < strippedText.Length; i++)
        {
            char c = strippedText[i];
            if (c == '"' || c == '\'')
            {
                int j = i + 1;
                while (j < strippedText.Length && strippedText[j] != c && strippedText[j] != '\n') j += strippedText[j] == '\\' ? 2 : 1;
                i = j;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0)
            {
                bodyStart = open + 1;
                bodyEnd = i;
                return true;
            }
        }
        return false;
    }

    private static bool IsException(DesignViolation v) =>
        Exceptions.Any(e => e.Rule == v.Rule && e.File == v.File && v.Snippet.Contains(e.SnippetContains, StringComparison.Ordinal));

    // ---- font size --------------------------------------------------------------------------------------------------

    private static void ScanFontSize(string file, string text, bool xaml, LineIndex lines, double[] scale, List<DesignViolation> found)
    {
        foreach (Match m in (xaml ? FontSizeXaml : FontSizeCode).Matches(text))
        {
            string raw = m.Groups["v"].Value;
            double value = double.Parse(raw, CultureInfo.InvariantCulture);
            string rule = Array.IndexOf(scale, value) >= 0 ? DesignRules.FontSizeLiteral : DesignRules.FontSizeOffScale;
            found.Add(new DesignViolation(rule, file, lines.LineOf(m.Index), "FontSize=" + (xaml ? "\"" + raw + "\"" : raw)));
        }
    }

    // ---- colour -----------------------------------------------------------------------------------------------------

    private static void ScanColors(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found,
        Func<SyntaxNode> parseSyntax)
    {
        MatchCollection hexMatches = HexColor.Matches(text);
        if (xaml)
        {
            foreach (Match match in hexMatches)
                if (InsideAttributeValue(text, match.Index) && (match.Index == 0 || text[match.Index - 1] != '&'))
                    found.Add(new(DesignRules.ColorHex, file, lines.LineOf(match.Index), match.Value));
            return;
        }

        MatchCollection apiMatches = ColorCodeApi.Matches(text);
        if (hexMatches.Count == 0 && apiMatches.Count == 0) return;
        SyntaxNode root = parseSyntax();
        foreach (Match match in hexMatches)
        {
            SyntaxToken token = root.FindToken(match.Index);
            if (!token.Span.Contains(match.Index)) continue;
            if (token.Parent is LiteralExpressionSyntax literal
                && literal.Kind() is SyntaxKind.StringLiteralExpression or SyntaxKind.Utf8StringLiteralExpression)
            {
                if (IsPaletteColumn(file, literal)) continue;
            }
            else if (!token.IsKind(SyntaxKind.InterpolatedStringTextToken)) continue;
            found.Add(new(DesignRules.ColorHex, file, lines.LineOf(match.Index), match.Value));
        }

        foreach (Match match in apiMatches)
        {
            SyntaxToken token = root.FindToken(match.Index + match.Length - 1);
            if (!token.Span.Contains(match.Index + match.Length - 1)) continue;
            bool violation = token.Parent switch
            {
                SimpleNameSyntax { Parent: MemberAccessExpressionSyntax access } name when name == access.Name =>
                    IsColorReference(file, access),
                ArgumentListSyntax { Parent: ObjectCreationExpressionSyntax creation } arguments =>
                    match.Value.StartsWith("new", StringComparison.Ordinal) && arguments.OpenParenToken == token
                    && creation.Type.ToString() is "Color" or "Avalonia.Media.Color" or "global::Avalonia.Media.Color",
                _ => false,
            };
            if (violation)
                found.Add(new(DesignRules.ColorCode, file, lines.LineOf(match.Index), Regex.Replace(match.Value, @"\s+", " ")));
        }
    }

    private static bool IsPaletteColumn(string file, LiteralExpressionSyntax literal) =>
        file == "Desktop/Theming/ThemeColorPalette.cs"
        && literal.IsKind(SyntaxKind.StringLiteralExpression)
        && HexColor.Match(literal.Token.ValueText) is { Success: true, Index: 0 } hex
        && hex.Length == literal.Token.ValueText.Length
        && literal.Parent is ExpressionElementSyntax
        {
            Parent: CollectionExpressionSyntax
            {
                Parent: ArgumentSyntax
                {
                    Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call },
                },
            },
        }
        && call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Create" }
        && call.Parent is EqualsValueClauseSyntax
        {
            Parent: PropertyDeclarationSyntax
            {
                Identifier.ValueText: "Light" or "Dark",
                Type: IdentifierNameSyntax { Identifier.ValueText: "ThemeColorPalette" },
                Parent: ClassDeclarationSyntax { Identifier.ValueText: "ThemeColorPalette" },
            },
        };

    private static bool IsColorReference(string file, MemberAccessExpressionSyntax access)
    {
        string member = access.Name.Identifier.ValueText;
        switch (access.Expression.ToString())
        {
            case "Colors" or "Avalonia.Media.Colors" or "global::Avalonia.Media.Colors":
                return typeof(Avalonia.Media.Colors).GetProperty(member, BindingFlags.Public | BindingFlags.Static) != null
                    && !IsBlackWhiteBackdrop(file, access);
            case "Brushes" or "Avalonia.Media.Brushes" or "global::Avalonia.Media.Brushes":
                return typeof(Avalonia.Media.Brushes).GetProperty(member, BindingFlags.Public | BindingFlags.Static) != null;
            case "Color" or "Avalonia.Media.Color" or "global::Avalonia.Media.Color":
                return !IsColorProcessing(file, access);
            default:
                return false;
        }
    }

    private static bool IsColorProcessing(string file, MemberAccessExpressionSyntax access)
    {
        if (access.Parent is not InvocationExpressionSyntax call || call.Expression != access) return false;
        string method = access.Name.Identifier.ValueText;
        string? enclosingMember = call.Ancestors().FirstOrDefault(node =>
            node is MethodDeclarationSyntax or PropertyDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax) switch
        {
            MethodDeclarationSyntax declaration => declaration.Identifier.ValueText,
            PropertyDeclarationSyntax declaration => declaration.Identifier.ValueText,
            LocalFunctionStatementSyntax declaration => declaration.Identifier.ValueText,
            _ => null,
        };
        if (method == "TryParse")
            return file == "Desktop/Theming/GtkCssColorValue.cs"
                && enclosingMember == "Named"
                && call.Parent is ConditionalExpressionSyntax { Condition: var condition } && condition == call
                && call.ArgumentList.ToString() == "(name, out Color color)";

        if (method is not ("FromRgb" or "FromArgb")) return false;
        if (file == "Desktop/LinuxAppearancePortal.cs" && method == "FromRgb"
            && call.Parent is SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax choices }
            && choices.GoverningExpression.ToString() == "name?.Trim().ToLowerInvariant()"
            && enclosingMember == "TryParseGnomeAccentName")
            return true; // GNOME accent enum to its platform-defined RGB values.

        // RGB conversions of incoming channels or palette colors carry data through to the result.
        // Every RGB channel must read an input. An alpha literal is valid for an opacity conversion.
        if (enclosingMember == null || !ChannelConversionMembers.Contains((file, enclosingMember))) return false;
        SeparatedSyntaxList<ArgumentSyntax> arguments = call.ArgumentList.Arguments;
        int alpha = method == "FromArgb" ? 1 : 0;
        return arguments.Count == alpha + 3 && arguments.Skip(alpha).All(argument =>
            argument.Expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(ReadChannelInput));
    }

    private static bool ReadChannelInput(IdentifierNameSyntax identifier) => identifier.Parent switch
    {
        InvocationExpressionSyntax invocation when invocation.Expression == identifier => false,
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access when invocation.Expression == access => false,
        NameColonSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax => false,
        _ => true,
    };

    private static bool IsBlackWhiteBackdrop(string file, MemberAccessExpressionSyntax access)
    {
        if (access.Parent is not ConditionalExpressionSyntax choice) return false;
        string expression = choice.ToString();
        return file == "Desktop/Theming/GtkCssColorExtractor.cs"
                && expression == "dark ? Colors.Black : Colors.White"
                && choice.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Identifier.ValueText: "backdrop" } }
                && choice.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == "Build"
            || file == "Desktop/WindowMaterialPresentation.cs"
                && choice.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } }
                && choice.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == "UpdateTint"
                && (call.ToString() is """ResolveColor("Workspace.Background", dark ? Colors.Black : Colors.White)"""
                    or """ResolveColor("Workspace.Text", dark ? Colors.White : Colors.Black)""");
    }

    // ---- spacing ----------------------------------------------------------------------------------------------------

    private static void ScanSpacing(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found)
    {
        if (xaml)
        {
            foreach (Match m in SpacingXaml.Matches(text)) CheckSpacing(file, lines, m, m.Groups["n"].Value, m.Groups["v"].Value, found);
            foreach (Match m in ThicknessXaml.Matches(text)) CheckSpacing(file, lines, m, m.Groups["n"].Value, m.Groups["v"].Value, found);
            return;
        }
        foreach (Match m in SpacingCode.Matches(text)) CheckSpacing(file, lines, m, m.Groups["n"].Value, m.Groups["v"].Value, found, SpacingForm.CodeNumber);
        foreach (Match m in ThicknessCode.Matches(text))
        {
            string assigned = m.Groups["n"].Success ? m.Groups["n"].Value : "";
            // BorderThickness and friends are line widths, not spacing.
            if (assigned.EndsWith("Thickness", StringComparison.Ordinal)) continue;
            string target = assigned is "Margin" or "Padding" ? assigned : "Thickness";
            CheckSpacing(file, lines, m, target, m.Groups["v"].Value, found, SpacingForm.CodeThickness);
        }
        foreach (Match m in ThicknessTargetTyped.Matches(text))
        {
            string target = m.Groups["n"].Success ? m.Groups["n"].Value : "Thickness";
            CheckSpacing(file, lines, m, target, m.Groups["v"].Value, found, SpacingForm.CodeThickness);
        }
    }

    private enum SpacingForm { Xaml, CodeNumber, CodeThickness }

    private static readonly Regex NumberInCode = new(@"(?<![\w.])-?[0-9]+(?:\.[0-9]+)?(?=[dDfF]?(?![\w.]))", RegexOptions.Compiled);

    private static void CheckSpacing(string file, LineIndex lines, Match m, string name, string value, List<DesignViolation> found, SpacingForm form = SpacingForm.Xaml)
    {
        bool off;
        string display;
        if (form == SpacingForm.Xaml)
        {
            string[] parts = value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            off = parts.Any(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && Array.IndexOf(SpaceGrid, d) < 0);
            display = "\"" + string.Join(",", parts) + "\"";
        }
        else
        {
            // C#: arguments may be expressions (ternaries); every numeric literal in them must be on the grid.
            off = NumberInCode.Matches(value).Any(n => Array.IndexOf(SpaceGrid, double.Parse(n.Value, CultureInfo.InvariantCulture)) < 0);
            string collapsed = Regex.Replace(value.Trim(), @"\s+", " ");
            display = form == SpacingForm.CodeThickness ? "new Thickness(" + collapsed + ")" : collapsed;
        }
        if (!off) return;
        string snippet = name == "Thickness" ? display : name + "=" + display;
        found.Add(new DesignViolation(DesignRules.SpacingOffGrid, file, lines.LineOf(m.Index), snippet));
    }

    // ---- glyph icons ------------------------------------------------------------------------------------------------

    private static void ScanGlyphs(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found,
        Func<SyntaxNode> parseSyntax)
    {
        if (xaml)
        {
            foreach (Match m in XamlAttr.Matches(text))
            {
                string value = WebUtility.HtmlDecode(m.Groups["s"].Value);
                if (IsGlyphLiteral(value)) found.Add(new DesignViolation(DesignRules.GlyphIcon, file, lines.LineOf(m.Index), m.Groups["n"].Value + "=" + Visible(value)));
            }
            foreach (Match m in XamlText.Matches(text))
            {
                string value = WebUtility.HtmlDecode(m.Groups["s"].Value);
                if (IsGlyphLiteral(value)) found.Add(new DesignViolation(DesignRules.GlyphIcon, file, lines.LineOf(m.Index), "text=" + Visible(value)));
            }
            return;
        }
        foreach (Match m in CodeString.Matches(text))
        {
            string value = UnescapeCode(m.Groups["s"].Value);
            if (!IsGlyphLiteral(value)) continue;
            if (value is "⋯" or "␣")
            {
                if (parseSyntax().FindToken(m.Index).Parent is LiteralExpressionSyntax literal && IsNonRenderingGlyph(file, literal, value))
                    continue;
            }
            found.Add(new DesignViolation(DesignRules.GlyphIcon, file, lines.LineOf(m.Index), Visible(value)));
        }
    }

    private static bool IsNonRenderingGlyph(string file, LiteralExpressionSyntax literal, string value)
    {
        if (value == "⋯")
            return file == "Desktop/ActionToolBar.Flyouts.cs"
                && literal.Parent is ConstantPatternSyntax
                && literal.FirstAncestorOrSelf<IsPatternExpressionSyntax>()?.Expression.ToString() == "item.Content"
                && literal.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == "IsMore";

        // Shortcut display uses the Space symbol internally. The UI receives the localized key name.
        return literal.Parent is ArgumentSyntax search
            && search.Parent is ArgumentListSyntax { Arguments.Count: 3, Parent: InvocationExpressionSyntax replace } arguments
            && arguments.Arguments[0] == search
            && arguments.Arguments[1].Expression.ToString() == "Texts.T(\"key.space\")"
            && arguments.Arguments[2].Expression.ToString() == "StringComparison.Ordinal"
            && replace.Expression is MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Replace" }
            && replace.Parent is ConditionalAccessExpressionSyntax conditional
            && conditional.WhenNotNull == replace
            && conditional.Expression is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.ValueText: "CommandCatalog" },
                    Name.Identifier.ValueText: "ShortcutTooltipDisplay",
                },
            };
    }

    /// <summary>True for a literal that is a symbol/arrow glyph used as an icon: 1-3 characters without letters or digits,
    /// at least one of them a non-ASCII symbol (Sm, So, Sk), no leading or trailing blank (that is a text separator);
    /// or a leading symbol followed by a blank and a word ("▶ Play").</summary>
    public static bool IsGlyphLiteral(string value)
    {
        if (value.Length == 0 || value.Length > 40) return false;
        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])) return false;
        if (value.Length <= 3)
        {
            bool symbol = false;
            foreach (Rune r in value.EnumerateRunes())
            {
                if (Rune.IsLetterOrDigit(r)) return false;
                if (r.Value > 127 && IsSymbol(r)) symbol = true;
            }
            return symbol;
        }
        Rune first = value.EnumerateRunes().First();
        if (first.Value <= 127 || !IsSymbol(first)) return false;
        int len = first.Utf16SequenceLength;
        return value.Length > len + 1 && char.IsWhiteSpace(value[len]) && char.IsLetter(value[len + 1]);
    }

    private static bool IsSymbol(Rune r)
    {
        UnicodeCategory c = Rune.GetUnicodeCategory(r);
        return c is UnicodeCategory.MathSymbol or UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol;
    }

    /// <summary>Escapes non-printable characters so a snippet stays readable and stable in the baseline file.</summary>
    private static string Visible(string value)
    {
        StringBuilder sb = new("\"");
        foreach (Rune r in value.EnumerateRunes())
            sb.Append(r.Value <= 127 ? r.ToString() : r.ToString() + "(U+" + r.Value.ToString("X4", CultureInfo.InvariantCulture) + ")");
        return sb.Append('"').ToString();
    }

    private static string UnescapeCode(string s)
    {
        if (!s.Contains('\\')) return s;
        s = Regex.Replace(s, @"\\u(?<h>[0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups["h"].Value, 16)).ToString());
        s = Regex.Replace(s, @"\\U(?<h>[0-9A-Fa-f]{8})", m => char.ConvertFromUtf32(Convert.ToInt32(m.Groups["h"].Value, 16)));
        return s;
    }

    // ---- heights ----------------------------------------------------------------------------------------------------

    private static void ScanHeights(string file, string text, bool xaml, LineIndex lines, List<DesignViolation> found,
        Func<XDocument> parseXaml)
    {
        MatchCollection rows = (xaml ? RowHeightXaml : RowHeightCode).Matches(text);
        foreach (Match m in rows)
            found.Add(new DesignViolation(DesignRules.RowHeightLiteral, file, lines.LineOf(m.Index), "RowHeight=" + (xaml ? "\"" + m.Groups["v"].Value + "\"" : m.Groups["v"].Value)));

        if (xaml) ScanXamlControlHeights(file, parseXaml(), found);
        else ScanCodeControlHeights(file, text, lines, found);
    }

    private static void ScanXamlControlHeights(string file, XDocument doc, List<DesignViolation> found)
    {
        foreach (XElement element in doc.Descendants())
        {
            string name = element.Name.LocalName;
            if (name == "Setter")
            {
                string property = (string?)element.Attribute("Property") ?? "";
                if (property is not ("Height" or "MinHeight")) continue;
                string selector = (string?)element.Parent?.Attribute("Selector") ?? "";
                Match type = Regex.Match(selector, @"^\s*(?<t>[A-Za-z][\w:|]*)");
                string typeName = type.Success ? type.Groups["t"].Value.Split('|').Last() : "";
                if (!HeightControls.Contains(typeName)) continue;
                AddHeight(element, (string?)element.Attribute("Value"), property, typeName + " style");
                continue;
            }
            if (!HeightControls.Contains(name)) continue;
            foreach (string property in new[] { "Height", "MinHeight" })
                AddHeight(element, (string?)element.Attribute(property), property, name);
        }

        void AddHeight(XElement element, string? value, string property, string owner)
        {
            if (value is null || !IsControlHeight(value)) return;
            int line = ((System.Xml.IXmlLineInfo)element).LineNumber;
            found.Add(new DesignViolation(DesignRules.ControlHeightLiteral, file, line, owner + " " + property + "=\"" + value + "\""));
        }
    }

    /// <summary>Only literals in the 20-48 dip band count as control heights (buttons 28-38, fields 32-44, pager 24);
    /// 0 resets a style minimum and large values size multi-line text areas, which are not row/control heights.</summary>
    private static bool IsControlHeight(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= 20 && d <= 48;

    private static void ScanCodeControlHeights(string file, string text, LineIndex lines, List<DesignViolation> found)
    {
        foreach (Match m in NewControl.Matches(text))
        {
            int open = m.Index + m.Length - 1;
            string body = TopLevelInitializer(text, open, out int bodyStart);
            foreach (Match h in HeightAssign.Matches(body).Where(h => IsControlHeight(h.Groups["v"].Value)))
                found.Add(new DesignViolation(DesignRules.ControlHeightLiteral, file, lines.LineOf(bodyStart + h.Index),
                    m.Groups["t"].Value + " " + h.Groups["n"].Value + "=" + h.Groups["v"].Value));
        }
    }

    /// <summary>The text between the braces at <paramref name="open"/> with nested brace and paren content blanked out, so
    /// only assignments directly on the initialized control match.</summary>
    private static string TopLevelInitializer(string text, int open, out int start)
    {
        start = open + 1;
        StringBuilder sb = new();
        int braces = 1, parens = 0;
        for (int i = open + 1; i < text.Length && braces > 0; i++)
        {
            char c = text[i];
            if (c == '{') braces++;
            else if (c == '}') braces--;
            else if (c == '(') parens++;
            else if (c == ')') parens--;
            if (braces == 0) break;
            sb.Append(braces == 1 && parens == 0 ? c : (c == '\n' ? '\n' : ' '));
        }
        return sb.ToString();
    }

    // ---- page inset -------------------------------------------------------------------------------------------------

    private static void ScanPageInset(string file, string text, List<DesignViolation> found, string? mergedInsetOwner = null,
        Func<XDocument>? parseXaml = null)
    {
        if (file == MergedSourcesFile)
        {
            ScanMergedSourcesInset(parseXaml != null ? parseXaml() : XDocument.Parse(text, LoadOptions.SetLineInfo), mergedInsetOwner, found);
            return;
        }
        PageRoot[] roots = PageRoots.Where(r => r.File == file).ToArray();
        if (roots.Length == 0) return;
        XDocument doc;
        if (parseXaml != null) doc = parseXaml();
        else
        {
            try { doc = XDocument.Parse(text, LoadOptions.SetLineInfo); }
            catch (System.Xml.XmlException ex)
            {
                throw new InvalidDataException("Design lint cannot parse " + file + ": " + ex.Message, ex);
            }
        }
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (PageRoot root in roots)
        {
            XElement? element = root.NamedElement is not null
                ? doc.Descendants().FirstOrDefault(e => (string?)e.Attribute(x + "Name") == root.NamedElement)
                : doc.Root;
            foreach (string step in root.FirstChildPath)
                element = element?.Elements().FirstOrDefault(e => e.Name.LocalName == step);
            if (element is null)
            {
                found.Add(new DesignViolation(DesignRules.PageInset, file, 1, "page root not found (locator out of date): " + (root.NamedElement ?? "root") + "/" + string.Join("/", root.FirstChildPath)));
                continue;
            }
            string margin = (string?)element.Attribute("Margin") ?? "";
            string padding = (string?)element.Attribute("Padding") ?? "";
            if (margin.Contains(root.InsetResource, StringComparison.Ordinal) || padding.Contains(root.InsetResource, StringComparison.Ordinal)) continue;
            string current = margin.Length > 0 ? "Margin=\"" + margin + "\"" : padding.Length > 0 ? "Padding=\"" + padding + "\"" : "no inset";
            found.Add(new DesignViolation(DesignRules.PageInset, file, ((System.Xml.IXmlLineInfo)element).LineNumber, element.Name.LocalName + " " + current));
        }
    }

    // Sources no longer owns a second page inset: its payload inherits the management control's inset. Validate both
    // files and the actual embedding, not an exemption for a missing locator. A single-file scan without the owner fails closed.
    private static void ScanMergedSourcesInset(XDocument source, string? ownerText, List<DesignViolation> found)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        static XElement? Only(IEnumerable<XElement>? elements)
        {
            XElement[] candidates = elements?.Take(2).ToArray() ?? [];
            return candidates.Length == 1 ? candidates[0] : null;
        }
        XElement? host = Only(source.Descendants().Where(e => (string?)e.Attribute(x + "Name") == "SourcePluginManagement"));
        XElement? slot = Only(host?.Elements());
        XElement? content = Only(slot?.Elements());
        if (host is null || slot is null || content is null
            || host.Parent != source.Root || host.Name.LocalName != "PluginsPage"
            || host.Name.NamespaceName is not ("clr-namespace:MeowChan" or "using:MeowChan")
            || slot.Name != host.Name.Namespace + "PluginsPage.SourceContent"
            || content.Name.LocalName != "Grid" || (string?)content.Attribute(x + "Name") != "SourcesSplit")
        {
            found.Add(new(DesignRules.PageInset, MergedSourcesFile, 1, "merged source payload/PluginsPage owner not found"));
            return;
        }
        // Another inset anywhere along the supplied content path would double the common page inset.
        foreach (XElement element in new[] { source.Root!, host, content })
            foreach (string attribute in new[] { "Margin", "Padding" })
                if (element.Attribute(attribute) is { } value && !value.Value.Split(',').All(part =>
                    double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number == 0))
                    found.Add(new(DesignRules.PageInset, MergedSourcesFile, ((System.Xml.IXmlLineInfo)element).LineNumber,
                        "merged payload has extra inset: " + element.Name.LocalName + " " + attribute + "=\"" + value.Value + "\""));

        if (ownerText is null)
        {
            found.Add(new(DesignRules.PageInset, MergedSourcesFile, 1, "merged inset owner source is required: " + PluginManagementFile));
            return;
        }
        XDocument owner = XDocument.Parse(ownerText);
        XElement? ownerGrid = owner.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid");
        XElement? contentHost = Only(owner.Descendants().Where(e => e.Name.LocalName == "ContentControl"
            && (string?)e.Attribute(x + "Name") == "SourceContentHost"));
        if ((string?)owner.Root?.Attribute(x + "Class") != "MeowChan.PluginsPage"
            || ownerGrid is null || contentHost is null || !contentHost.Ancestors().Contains(ownerGrid))
        {
            found.Add(new(DesignRules.PageInset, MergedSourcesFile, 1, "merged inset owner class/SourceContentHost not found"));
            return;
        }
        List<DesignViolation> inherited = new();
        ScanPageInset(PluginManagementFile, ownerText, inherited);
        foreach (DesignViolation violation in inherited)
            found.Add(new(DesignRules.PageInset, MergedSourcesFile, 1, "inherited page inset: " + violation.Snippet));
    }

    private static void ScanCodePageInset(string file, string text, List<DesignViolation> found)
    {
        if (!text.Contains("Workspace.Inset.Page", StringComparison.Ordinal))
            found.Add(new DesignViolation(DesignRules.PageInset, file, 1, "no reference to Workspace.Inset.Page"));
    }

    // ---- text helpers -----------------------------------------------------------------------------------------------

    /// <summary>Replaces comment bodies with blanks of the same length, keeping line breaks so line numbers stay valid.</summary>
    public static string StripXamlComments(string text) =>
        Regex.Replace(text, @"<!--.*?-->", m => Blank(m.Value), RegexOptions.Singleline);

    /// <summary>Blanks // and /* */ comments of C# while leaving string and char literals untouched.</summary>
    public static string StripCodeComments(string text)
    {
        StringBuilder sb = new(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                while (i < text.Length && text[i] != '\n') { sb.Append(text[i] == '\r' ? '\r' : ' '); i++; }
            }
            else if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                sb.Append(Blank(text.Substring(i, end - i)));
                i = end;
            }
            else if (c == '"' && i + 2 < text.Length && next == '"' && text[i + 2] == '"')
            {
                int quotes = 3;
                while (i + quotes < text.Length && text[i + quotes] == '"') quotes++;
                string fence = new('"', quotes);
                int end = text.IndexOf(fence, i + quotes, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + quotes;
                sb.Append(text, i, end - i);
                i = end;
            }
            else if (c == '"')
            {
                bool verbatim = i > 0 && (text[i - 1] == '@' || (i > 1 && text[i - 1] == '$' && text[i - 2] == '@') || (i > 1 && text[i - 1] == '@' && text[i - 2] == '$'));
                int j = i + 1;
                while (j < text.Length)
                {
                    if (verbatim) { if (text[j] == '"') { if (j + 1 < text.Length && text[j + 1] == '"') { j += 2; continue; } break; } }
                    else if (text[j] == '\\') { j += 2; continue; }
                    else if (text[j] == '"' || text[j] == '\n') break;
                    j++;
                }
                j = Math.Min(j + 1, text.Length);
                sb.Append(text, i, j - i);
                i = j;
            }
            else if (c == '\'')
            {
                int j = i + 1;
                while (j < text.Length && text[j] != '\'' && text[j] != '\n') j += text[j] == '\\' ? 2 : 1;
                j = Math.Min(j + 1, text.Length);
                sb.Append(text, i, j - i);
                i = j;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static string Blank(string s) => Regex.Replace(s, @"[^\r\n]", " ");

    private static bool InsideAttributeValue(string text, int index)
    {
        int quotes = 0;
        for (int i = index - 1; i >= 0 && text[i] != '<' && text[i] != '>'; i--)
            if (text[i] == '"') quotes++;
        return quotes % 2 == 1;
    }

    private sealed class LineIndex
    {
        private readonly List<int> _starts = new() { 0 };

        public LineIndex(string text)
        {
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') _starts.Add(i + 1);
        }

        public string LineText(string text, int line)
        {
            int start = _starts[line - 1];
            int end = line < _starts.Count ? _starts[line] : text.Length;
            return text.Substring(start, end - start);
        }

        public int LineOf(int offset)
        {
            int index = _starts.BinarySearch(offset);
            return (index >= 0 ? index : ~index - 1) + 1;
        }
    }
}
