using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Media;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

/// <summary>
/// r36-lightmode-settings: targeted WCAG AA contrast and theming-contract verification for all changed views,
/// dialogs and standalone windows across Light, Dark, fixed presets (Sepia and DarkSoft) and all
/// Theme Studio accent presets. Runs purely against markup, source and ThemePalette data (no Avalonia host needed).
/// </summary>
public sealed class LightModeSettingsAreaContrastTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] ModifiedAreaFiles =
    [
        "Desktop/Views/Statistics/StatisticsPage.axaml",
        "Desktop/Views/Statistics/StatisticsPage.axaml.cs",
        "Desktop/Views/Performance/PerformancePage.axaml",
        "Desktop/Views/Performance/PerformancePage.axaml.cs",
        "Desktop/Views/Status/StatusPage.axaml",
        "Desktop/Views/Diagnostics/DiagnosticsPage.axaml",
        "Desktop/Views/Settings/SettingsEditor.axaml",
        "Desktop/Views/Settings/SettingsEditor.Search.cs",
        "Desktop/Views/Settings/SettingsEditor.ThemeColors.cs",
        "Desktop/Views/Settings/DanbooruUserAgentPanel.cs",
        "Desktop/Views/Settings/FirstRunSetupWindow.axaml",
        "Desktop/Views/Plugins/PluginsPage.axaml",
        "Desktop/Views/Plugins/PluginsPage.Migration.cs",
        "Desktop/Views/Rules/RulesPage.axaml",
        "Desktop/Views/Shortcuts/ShortcutBindingsEditor.cs",
        "Desktop/Views/Collections/ReaderGroupsDialog.Rows.cs",
        "Desktop/Views/Collections/TagPromotionDialog.cs",
        "Desktop/Views/Collections/TagToggleSurface.cs",
        "Desktop/Views/Collections/PostBookmarksDialog.axaml",
        "Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml",
        "Desktop/Views/Admission/ExperimentalActivationDialog.axaml",
        "Desktop/Views/Admission/BoardAdmissionWindow.cs",
        "Desktop/YtDlp/YtDlpImportDialog.cs",
        "Desktop/Controls/ToolbarCustomizeDialog.cs",
        "Desktop/Controls/ThemeColorRow.cs",
        "Desktop/Controls/ThemeColorPicker.cs",
        "Desktop/Controls/DialogPrompt.cs",
        "Desktop/Views/Settings/ThemeSchemeChoiceDialog.cs",
        "Desktop/Views/Settings/ProfileDialogs.cs",
        "Desktop/Views/Sources/FolderSourceDialog.cs",
        "Desktop/StartupErrorWindow.cs",
        "Desktop/StartupFolderWindow.cs",
        "Desktop/ProfileCopyWindow.cs",
    ];

    private static string RepoPath(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static string Read(string relative) => File.ReadAllText(RepoPath(relative));

    private static XDocument LoadMarkup(string relative) => XDocument.Load(RepoPath(relative));

    private static XElement Named(XDocument doc, string name) =>
        Assert.Single(doc.Descendants(), e => (string?)e.Attribute(X + "Name") == name);

    private static IEnumerable<(string Name, ThemePalette Palette)> BundledAndAccentPalettes()
    {
        ThemePaletteBase dark = ThemePaletteTests.Base(ThemeTokenTheme.Dark);
        ThemePaletteBase light = ThemePaletteTests.Base(ThemeTokenTheme.Light);

        yield return ("Dark", ThemePalette.Build(dark));
        yield return ("Light", ThemePalette.Build(light));
        yield return (ThemePreference.DarkSoft, WorkspaceThemePresets.BuildDarkSoft(dark));
        yield return (ThemePreference.Sepia, WorkspaceThemePresets.BuildSepia(light));

        foreach (ThemeAccentPreset preset in ThemeAccentPresets.All)
        {
            ThemeColorOverrides overrides = ThemeAccentPresets.Apply(ThemeColorOverrides.Empty, preset,
                theme => (theme == ThemeTokenTheme.Dark ? dark : light).Colors["Workspace.Accent"]);
            foreach (ThemePaletteBase basis in new[] { dark, light })
            {
                ThemePreview preview = ThemeCustomization.Preview(basis, overrides.ColorsFor(basis.Theme));
                Assert.True(preview.Accepted, $"{basis.Theme}/{preset.Id} must pass the base contrast gate.");
                yield return ($"{basis.Theme}/{preset.Id}", preview.Palette);
            }
        }
    }

    private static void AssertPairContrast(string paletteName, IReadOnlyDictionary<string, Color> colors, string fgKey, string bgKey, double minimum)
    {
        Assert.True(colors.TryGetValue(fgKey, out Color fg), $"{paletteName}: missing foreground key '{fgKey}'.");
        Assert.True(colors.TryGetValue(bgKey, out Color bg), $"{paletteName}: missing background key '{bgKey}'.");
        double ratio = ContrastRules.Contrast(ThemePalette.Hex(fg), ThemePalette.Hex(bg));
        Assert.True(ratio >= minimum,
            $"{paletteName}: {fgKey} ({ThemePalette.Hex(fg)}) on {bgKey} ({ThemePalette.Hex(bg)}) = {ratio:0.00}:1, needs >= {minimum:0.0}:1.");
    }

    [Fact]
    public void ChangedElementTokensMeetWcagAaAcrossLightDarkPresetsAndAccents()
    {
        string[] surfaces = ["Workspace.Background", "Workspace.Panel", "Workspace.Card"];
        string[] allSurfaces = ["Workspace.Background", "Workspace.Panel", "Workspace.Raised", "Workspace.Card", "Workspace.Overlay"];

        List<string> checkedPalettes = [];
        foreach (var (name, palette) in BundledAndAccentPalettes())
        {
            checkedPalettes.Add(name);
            IReadOnlyDictionary<string, Color> c = palette.Colors;

            // 1. Status pills (PerformancePage, StatusPage, PluginsPage.Migration, ShortcutBindingsEditor, ReaderGroupsDialog).
            foreach (string tone in new[] { "Watching", "Paused", "Error", "Success", "Neutral" })
            {
                string bg = $"Workspace.Status.{tone}.Background";
                string fg = $"Workspace.Status.{tone}.Foreground";
                string border = $"Workspace.Status.{tone}.Border";
                AssertPairContrast(name, c, fg, bg, 4.5);
                AssertPairContrast(name, c, "Workspace.Text", bg, 4.5);
                AssertPairContrast(name, c, border, bg, 3.0);
                foreach (string surface in surfaces)
                    AssertPairContrast(name, c, border, surface, 3.0);
            }

            // 2. Charts & sparklines (StatisticsPage, PerformancePage).
            foreach (string series in new[] { "Network", "Disk", "Read", "Warning", "Error", "Success" })
                foreach (string surface in surfaces)
                    AssertPairContrast(name, c, "Workspace.Stats." + series, surface, 3.0);
            AssertPairContrast(name, c, "Workspace.Stats.Network", "Workspace.Stats.NetworkSurface", 3.0);
            AssertPairContrast(name, c, "Workspace.Stats.Disk", "Workspace.Stats.DiskSurface", 3.0);
            AssertPairContrast(name, c, "Workspace.Stats.Read", "Workspace.Stats.ReadSurface", 3.0);

            // 3. Selection, focus & interactive chrome (SettingsEditor, PluginsPage, DiagnosticsPage).
            AssertPairContrast(name, c, "Workspace.SelectionForeground", "Workspace.SelectionSurface", 4.5);
            AssertPairContrast(name, c, "Workspace.Accent", "Workspace.AccentSurface", 4.5);
            AssertPairContrast(name, c, "Workspace.Accent", "Workspace.SelectionSurface", 4.5);
            AssertPairContrast(name, c, "Workspace.SelectionBorder", "Workspace.SelectionSurface", 3.0);
            foreach (string surface in surfaces)
            {
                AssertPairContrast(name, c, "Workspace.SelectionBorder", surface, 3.0);
                AssertPairContrast(name, c, "Workspace.FocusRing", surface, 3.0);
                AssertPairContrast(name, c, "Workspace.DividerStrong", surface, 3.0);
            }

            // 4. Empty states (RulesPage, StatisticsPage, SettingsEditor.Search, TagToggleSurface, ShortcutBindingsEditor).
            foreach (string surface in allSurfaces)
            {
                AssertPairContrast(name, c, "Workspace.EmptyStateText", surface, 4.5);
                AssertPairContrast(name, c, "Workspace.EmptyStateIcon", surface, 3.0);
            }

            // 5. Warning banner (YtDlpImportDialog) & contrast card (ThemeColorPicker).
            AssertPairContrast(name, c, "Workspace.Warning", "Workspace.WarningSurface", 4.5);
            AssertPairContrast(name, c, "Workspace.Text", "Workspace.WarningSurface", 4.5);
            AssertPairContrast(name, c, "Workspace.Text", "Workspace.Panel", 4.5);
            AssertPairContrast(name, c, "Workspace.Muted", "Workspace.Panel", 4.5);
            AssertPairContrast(name, c, "Workspace.ControlBorder", "Workspace.Panel", 3.0);
            AssertPairContrast(name, c, "Workspace.ControlBorder", "Workspace.Overlay", 3.0);
        }

        string[] accents = ["simba", "mila", "blue", "green", "violet", "pink"];
        string[] expected = ["Dark", "Light", ThemePreference.DarkSoft, ThemePreference.Sepia,
            .. accents.SelectMany(accent => new[] { $"Dark/{accent}", $"Light/{accent}" })];
        Assert.Equal(expected, checkedPalettes);
    }

    [Fact]
    public void ModifiedFilesContainNoHardcodedColorLiteralsOrNonTransparentSystemBrushes()
    {
        Regex hexColor = new(@"#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\b", RegexOptions.Compiled);
        Regex systemBrush = new(@"\b(?:Brushes|Colors)\.(?!Transparent\b)[A-Za-z]+\b", RegexOptions.Compiled);

        foreach (string file in ModifiedAreaFiles)
        {
            string content = Read(file);
            Assert.False(hexColor.IsMatch(content), $"{file} must not hardcode hex color literals.");
            Assert.False(systemBrush.IsMatch(content), $"{file} must not use fixed Brushes.* or Colors.* values.");
        }
    }

    [Fact]
    public void StatisticsAndPerformanceChartsUseSemanticStatsTokensAndLiveHostedInsets()
    {
        XDocument stats = LoadMarkup("Desktop/Views/Statistics/StatisticsPage.axaml");
        XElement netGraph = Named(stats, "NetGraph");
        Assert.Equal("{DynamicResource Workspace.Stats.Network}", (string?)netGraph.Attribute("Stroke"));
        Assert.Equal("{DynamicResource Workspace.Stats.NetworkSurface}", (string?)netGraph.Attribute("Fill"));
        Assert.Equal("{DynamicResource Workspace.Stats.Guide}", (string?)netGraph.Attribute("GuideStroke"));
        Assert.Equal("{DynamicResource Workspace.Stats.Guide}", (string?)Named(stats, "DiskWriteGraph").Attribute("GuideStroke"));
        Assert.Equal("{DynamicResource Workspace.Stats.Guide}", (string?)Named(stats, "DiskReadGraph").Attribute("GuideStroke"));
        Assert.Equal("{DynamicResource Workspace.EmptyStateText}", (string?)Named(stats, "HistoryEmpty").Attribute("Foreground"));
        Assert.Equal("{DynamicResource Workspace.EmptyStateText}", (string?)Named(stats, "SourcesEmpty").Attribute("Foreground"));
        XElement totalRowStyle = Assert.Single(stats.Descendants(A + "Style"),
            s => (string?)s.Attribute("Selector") == "DataGridRow.stats-total-row DataGridCell");
        Assert.Contains(totalRowStyle.Elements(A + "Setter"),
            s => (string?)s.Attribute("Property") == "BorderBrush" && (string?)s.Attribute("Value") == "{DynamicResource Workspace.DividerStrong}");

        XDocument perf = LoadMarkup("Desktop/Views/Performance/PerformancePage.axaml");
        var expectedStrokes = new (string Name, string Stroke)[]
        {
            ("CpuGraph", "{DynamicResource Workspace.Stats.Network}"),
            ("MemoryGraph", "{DynamicResource Workspace.Stats.Disk}"),
            ("DiskGraph", "{DynamicResource Workspace.Stats.Read}"),
            ("WorkersGraph", "{DynamicResource Workspace.Stats.Warning}"),
            ("RecheckGraph", "{DynamicResource Workspace.Stats.Read}"),
            ("DownloadsGraph", "{DynamicResource Workspace.Stats.Success}"),
            ("ThreadsGraph", "{DynamicResource Workspace.Stats.Network}"),
        };
        foreach (var (graphName, stroke) in expectedStrokes)
        {
            XElement graph = Named(perf, graphName);
            Assert.Equal(stroke, (string?)graph.Attribute("Stroke"));
            Assert.Equal("{DynamicResource Workspace.Stats.Guide}", (string?)graph.Attribute("GuideStroke"));
        }
        Assert.Equal("{DynamicResource Workspace.Stats.Network}", (string?)Named(perf, "MemoryGraph").Attribute("SecondaryStroke"));
        XElement dot = Named(perf, "VerificationStateDot");
        Assert.Contains("thread-status-dot", ((string?)dot.Attribute("Classes") ?? "").Split(' '));
        foreach (var (tone, token) in new[] { ("paused", "Warning"), ("delayed", "Accent"), ("idle", "Muted") })
        {
            XElement style = Assert.Single(dot.Descendants(A + "Style"), row => (string?)row.Attribute("Selector") == "Border.verification-" + tone);
            Assert.Contains(style.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "Background"
                && (string?)setter.Attribute("Value") == "{DynamicResource Workspace." + token + "}");
        }

        string perfCode = Read("Desktop/Views/Performance/PerformancePage.axaml.cs");
        Assert.Contains("ThemeRuntime.FollowApplied", perfCode);

        string statsCode = Read("Desktop/Views/Statistics/StatisticsPage.axaml.cs");
        Assert.Contains("ThemeRuntime.FollowApplied", statsCode);
        Assert.Contains("WorkspaceTokens.InsetPage", statsCode);
    }

    [Fact]
    public void StatusPillsSelectionStatesAndHighContrastRulesAreWiredAcrossViews()
    {
        XDocument status = LoadMarkup("Desktop/Views/Status/StatusPage.axaml");
        XElement warnBadge = Assert.Single(status.Descendants(A + "Style"),
            s => (string?)s.Attribute("Selector") == "Border.chip-badge.workspace-status-warning");
        Assert.Contains(warnBadge.Elements(A + "Setter"),
            s => (string?)s.Attribute("Property") == "Background" && (string?)s.Attribute("Value") == "{DynamicResource Workspace.Status.Paused.Background}");
        Assert.Contains(warnBadge.Elements(A + "Setter"),
            s => (string?)s.Attribute("Property") == "BorderBrush" && (string?)s.Attribute("Value") == "{DynamicResource Workspace.Status.Paused.Border}");

        XDocument diagnostics = LoadMarkup("Desktop/Views/Diagnostics/DiagnosticsPage.axaml");
        Assert.Contains(diagnostics.Descendants(A + "Style"),
            s => ((string?)s.Attribute("Selector"))?.Contains("Button.diagnostic-group-toggle:pointerover", StringComparison.Ordinal) == true);
        Assert.Contains(diagnostics.Descendants(A + "Style"),
            s => ((string?)s.Attribute("Selector"))?.Contains(":is(TopLevel).high-contrast Button.diagnostic-group-toggle", StringComparison.Ordinal) == true);
        Assert.Equal("{DynamicResource Workspace.Size.Input}", (string?)Named(diagnostics, "SessionFeedbackDetails").Attribute("MinHeight"));

        XDocument settings = LoadMarkup("Desktop/Views/Settings/SettingsEditor.axaml");
        XElement categoryStyle = Assert.Single(settings.Descendants(A + "Style"),
            s => (string?)s.Attribute("Selector") == "ToggleButton.settings-category");
        Assert.Contains(categoryStyle.Elements(A + "Setter"),
            s => (string?)s.Attribute("Property") == "MinHeight" && (string?)s.Attribute("Value") == "{DynamicResource Workspace.Size.Control}");
        Assert.Contains(settings.Descendants(A + "Style"),
            s => ((string?)s.Attribute("Selector"))?.Contains(":is(TopLevel).high-contrast ToggleButton.settings-category:checked", StringComparison.Ordinal) == true);
        Assert.Contains(settings.Descendants(A + "Style"),
            s => ((string?)s.Attribute("Selector"))?.Contains(":is(TopLevel).high-contrast Border.settings-search-hit", StringComparison.Ordinal) == true);
        Assert.Equal("0,8", (string?)Named(settings, "SettingsFormLayout").Attribute("Margin"));

        XDocument plugins = LoadMarkup("Desktop/Views/Plugins/PluginsPage.axaml");
        Assert.Contains(plugins.Descendants(A + "Style"),
            s => (string?)s.Attribute("Selector") == "Button.plugin-build.shown /template/ ContentPresenter#PART_ContentPresenter");
        Assert.Contains(plugins.Descendants(A + "Style"),
            s => ((string?)s.Attribute("Selector"))?.Contains(":is(TopLevel).high-contrast Button.plugin-build.shown", StringComparison.Ordinal) == true);

        string migration = Read("Desktop/Views/Plugins/PluginsPage.Migration.cs");
        Assert.Contains("\"status-error\"", migration);
        Assert.Contains("\"status-paused\"", migration);
        Assert.Contains("\"status-watching\"", migration);

        XDocument rules = LoadMarkup("Desktop/Views/Rules/RulesPage.axaml");
        XElement rulesEmpty = Named(rules, "RulesOverviewEmpty");
        Assert.Equal("WorkspaceEmptyState", rulesEmpty.Name.LocalName);
        Assert.Equal("list", (string?)rulesEmpty.Attribute("IconRole"));
        XDocument workspace = LoadMarkup("Desktop/WorkspaceStyles.axaml");
        XElement emptyGlyph = Assert.Single(workspace.Descendants(A + "Style"),
            style => (string?)style.Attribute("Selector") == "controls|IconGlyph.workspace-empty-glyph");
        Assert.Contains(emptyGlyph.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "Foreground"
            && (string?)setter.Attribute("Value") == "{DynamicResource Workspace.Muted}");

        string shortcuts = Read("Desktop/Views/Shortcuts/ShortcutBindingsEditor.cs");
        Assert.Contains("\"status-pill\"", shortcuts);
        Assert.Contains("\"status-error\"", shortcuts);
        Assert.Contains("\"Workspace.EmptyStateText\"", shortcuts);
        Assert.Contains("WorkspaceTokens.SizeControl", shortcuts);
        Assert.Contains("WorkspaceTokens.SizeInput", shortcuts);
        Assert.Contains("\"Workspace.Size.TableHeader\"", shortcuts);
        Assert.Contains("\"Workspace.DividerStrong\"", shortcuts);

        string readerGroups = Read("Desktop/Views/Collections/ReaderGroupsDialog.Rows.cs");
        Assert.Contains("\"status-pill\"", readerGroups);
        Assert.Contains("\"status-success\"", readerGroups);
        Assert.Contains("\"status-watching\"", readerGroups);
        Assert.Contains("\"status-paused\"", readerGroups);
    }

    [Fact]
    public void DialogsControlsAndStandaloneWindowsUseDynamicDensityInsetsSemanticTokensAndReducedMotion()
    {
        foreach (string axaml in new[]
        {
            "Desktop/Views/Collections/PostBookmarksDialog.axaml",
            "Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml",
        })
        {
            XDocument doc = LoadMarkup(axaml);
            Assert.Equal("{DynamicResource Workspace.Inset.DialogHeader}", (string?)Named(doc, "DialogFrameHeader").Attribute("Padding"));
            Assert.Equal("{DynamicResource Workspace.Inset.DialogError}", (string?)Named(doc, "DialogFrameErrorStrip").Attribute("Padding"));
        }

        XDocument activation = LoadMarkup("Desktop/Views/Admission/ExperimentalActivationDialog.axaml");
        Assert.Equal("{DynamicResource Workspace.Inset.DialogTop}", (string?)activation.Root!.Element(A + "Grid")!.Attribute("Margin"));
        Assert.Equal("{DynamicResource Workspace.Inset.DialogError}", (string?)Named(activation, "DialogFrameErrorStrip").Attribute("Padding"));

        XDocument firstRun = LoadMarkup("Desktop/Views/Settings/FirstRunSetupWindow.axaml");
        Assert.Equal("{DynamicResource Workspace.Background}", (string?)firstRun.Root!.Attribute("TransparencyBackgroundFallback"));

        foreach (string dialogFile in new[]
        {
            "Desktop/Controls/DialogPrompt.cs",
            "Desktop/Views/Settings/ThemeSchemeChoiceDialog.cs",
            "Desktop/Views/Settings/ProfileDialogs.cs",
            "Desktop/Views/Settings/SettingsEditor.ThemeColors.cs",
            "Desktop/Views/Sources/FolderSourceDialog.cs",
            "Desktop/StartupErrorWindow.cs",
            "Desktop/StartupFolderWindow.cs",
        })
        {
            string source = Read(dialogFile);
            Assert.Contains("Workspace.Inset.DialogBody", source);
            Assert.DoesNotContain("new Thickness(16, 0, 16, 16)", source);
        }

        Assert.Contains("WorkspaceTokens.SizeControl", Read("Desktop/Views/Admission/BoardAdmissionWindow.cs"));
        Assert.Contains("\"workspace-warning\", \"dialog-banner\"", Read("Desktop/YtDlp/YtDlpImportDialog.cs"));
        Assert.Contains("\"Workspace.Divider\"", Read("Desktop/Controls/ToolbarCustomizeDialog.cs"));
        Assert.Contains("\"Workspace.Divider\"", Read("Desktop/Controls/ThemeColorRow.cs"));
        Assert.Contains("\"Workspace.Divider\"", Read("Desktop/Views/Settings/DanbooruUserAgentPanel.cs"));
        Assert.Contains("\"Workspace.Divider\"", Read("Desktop/Views/Collections/TagPromotionDialog.cs"));
        Assert.Contains("\"Workspace.DividerStrong\"", Read("Desktop/Views/Collections/TagPromotionDialog.cs"));
        Assert.Contains("\"Workspace.EmptyStateText\"", Read("Desktop/Views/Collections/TagToggleSurface.cs"));
        Assert.Contains("\"Workspace.EmptyStateText\"", Read("Desktop/Views/Settings/SettingsEditor.Search.cs"));

        string picker = Read("Desktop/Controls/ThemeColorPicker.cs");
        Assert.Contains("\"Workspace.Panel\"", picker);
        Assert.Contains("WorkspaceTokens.SizeControl", picker);

        Assert.Contains("ThemeLogo.Follow(this);", Read("Desktop/StartupFolderWindow.cs"));

        string profileCopy = Read("Desktop/ProfileCopyWindow.cs");
        Assert.Contains("ThemeLogo.Follow(this);", profileCopy);
        Assert.Contains("WorkspaceTokens.RadiusBadge", profileCopy);
        Assert.Contains("MotionPolicy.DecorationsOff", profileCopy);
        Assert.DoesNotContain("new CornerRadius(2)", profileCopy);
    }
}
