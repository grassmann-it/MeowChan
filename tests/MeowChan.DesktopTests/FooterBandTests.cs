using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>
/// UIX-12: the status strip and the page navigation form one Resolve-style bottom band (40 dip), the navigation can be icon only,
/// and the width kept for the status text is a profile setting with default, minimum and maximum.
/// </summary>
[Collection("Localization")]
public sealed class FooterBandTests : IDisposable
{
    public FooterBandTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static FooterFitButton Page(string id, double label = 100, double icon = 32) => new(id, label, icon);

    private static readonly FooterFitButton[] DefaultPages =
    [
        Page("navigation.downloads"), Page("navigation.archive"), Page("navigation.media"), Page("navigation.tagging"),
        Page("navigation.rules"), Page("navigation.status")
    ];

    private static readonly FooterFitButton Settings = Page("navigation.settings", 100, 32);
    private static readonly FooterFitButton More = Page("navigation.tools-menu", 80, 32);
    private static int Separators(bool[] flags) => flags.Count(flag => flag) > 0 ? 1 : 0;

    // ---- settings with default / minimum / maximum ----

    [Fact]
    public void StatusWidthHasADefaultAMinimumAndAMaximumAndIconsOnlyIsOffByDefault()
    {
        Config config = new();
        Assert.Equal(144, Config.FooterStatusMinWidthDefault);
        Assert.Equal(80, Config.FooterStatusMinWidthMinimum);
        Assert.Equal(480, Config.FooterStatusMinWidthMaximum);
        Assert.Equal(Config.FooterStatusMinWidthDefault, config.FooterStatusMinWidth);
        Assert.False(config.FooterIconsOnly);
        config.Validate();
    }

    [Theory]
    [InlineData(int.MinValue, 80)]
    [InlineData(0, 80)]
    [InlineData(79, 80)]
    [InlineData(80, 80)]
    [InlineData(300, 300)]
    [InlineData(480, 480)]
    [InlineData(481, 480)]
    [InlineData(int.MaxValue, 480)]
    public void LoadClampsTheStoredWidthAndKeepsUnrelatedSettings(int stored, int expected)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"FooterStatusMinWidth\":" + stored + ",\"FooterIconsOnly\":true,\"RecheckTimer\":120}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(expected, loaded.FooterStatusMinWidth);
        Assert.True(loaded.FooterIconsOnly);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Null(loaded.LoadWarning);
        loaded.Validate();
    }

    [Theory]
    [InlineData("\"wide\"")]
    [InlineData("null")]
    [InlineData("12.5")]
    [InlineData("{\"a\":1}")]
    public void AnInvalidStoredWidthFallsBackToTheDefaultWithoutLosingTheProfile(string stored)
    {
        using TempDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "settings.json"),
            "{\"FooterStatusMinWidth\":" + stored + ",\"RecheckTimer\":120}");
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Equal(Config.FooterStatusMinWidthDefault, loaded.FooterStatusMinWidth);
        Assert.Equal(120, loaded.RecheckTimer);
        Assert.Null(loaded.LoadWarning);
    }

    [Theory]
    [InlineData(79)]
    [InlineData(481)]
    public void EditedCandidatesAreRejectedInsteadOfSilentlyClamped(int width)
    {
        Config candidate = new() { FooterStatusMinWidth = width };
        var error = Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate);
        Assert.Equal(nameof(Config.FooterStatusMinWidth), error.ParamName);
    }

    [Fact]
    public void CloneBothCopyPathsAndPersistenceKeepIconsOnlyAndTheWidth()
    {
        using TempDirectory directory = new();
        Config source = new() { FooterIconsOnly = true, FooterStatusMinWidth = 216, DownloadPath = Path.Combine(directory.Path, "media") };
        Config cloned = source.Clone();
        Config copied = new(); copied.CopyFrom(cloned);
        Config settings = new(); settings.CopySettingsFieldsFrom(cloned);
        foreach (Config config in new[] { cloned, copied, settings })
        {
            Assert.True(config.FooterIconsOnly);
            Assert.Equal(216, config.FooterStatusMinWidth);
        }
        copied.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.True(loaded.FooterIconsOnly);
        Assert.Equal(216, loaded.FooterStatusMinWidth);
        Assert.Null(loaded.LoadWarning);
    }

    [Fact]
    public void TheFooterPreferencesCarryIconsOnlyAndApplyOnlyChangedFields()
    {
        Config config = new() { FooterIconsOnly = true };
        FooterDisplayPreferences displays = FooterDisplayPreferences.FromConfig(config);
        Assert.True(displays.IconsOnly);
        // A draft that left the field alone must not replace a newer choice made through the footer menu.
        Config newer = new() { FooterIconsOnly = false };
        displays.ApplyChangesTo(newer, displays);
        Assert.False(newer.FooterIconsOnly);
        displays.ApplyChangesTo(newer, displays with { IconsOnly = false });
        Assert.True(newer.FooterIconsOnly);
    }

    // ---- the pure band geometry ----

    [Fact]
    public void IconsOnlyTurnsEveryButtonIntoAnIconEvenInAWideWindow()
    {
        FooterFitResult labelled = FooterFitPlanner.Plan(2000, 4, 9, DefaultPages, "navigation.downloads", Settings, More, Separators);
        Assert.False(labelled.Compact);
        FooterFitResult icons = FooterFitPlanner.Plan(2000, 4, 9, DefaultPages, "navigation.downloads", Settings, More, Separators, iconsOnly: true);
        Assert.True(icons.PagesIconOnly && icons.SettingsIconOnly && icons.DownloadsIconOnly && icons.ToolsIconOnly);
        Assert.Empty(icons.MovedToMore); // icons are a choice, not a lack of room: nothing moved to More
        Assert.True(icons.RequiredWidth < labelled.RequiredWidth);
    }

    [Fact]
    public void IconsOnlyStillMovesPagesToMoreWhenEvenIconsDoNotFit()
    {
        FooterFitResult tight = FooterFitPlanner.Plan(150, 4, 9, DefaultPages, "navigation.downloads", Settings, More, Separators, iconsOnly: true);
        Assert.NotEmpty(tight.MovedToMore);
        Assert.DoesNotContain("navigation.downloads", tight.MovedToMore); // Downloads never leaves
    }

    [Fact]
    public void TheMinimumNavigationIsDownloadsSettingsAndMoreAsIcons()
    {
        double minimum = FooterBandLayout.MinimumNavigationWidth(4, 9, DefaultPages, "navigation.downloads", Settings, More, Separators);
        // Settings 32 + Downloads 32 + More 32 + one separator 9 + three gaps of 4 between the four items.
        Assert.Equal(32 + 32 + 32 + 9 + 3 * 4, minimum);
        FooterFitButton[] onlyDownloads = [Page("navigation.downloads")];
        double bare = FooterBandLayout.MinimumNavigationWidth(4, 9, onlyDownloads, "navigation.downloads", Settings, More, flags => 0);
        Assert.Equal(32 + 32 + 4, bare); // no page can move, so there is no More button
    }

    [Fact]
    public void TheStatusReserveIsTheConfiguredWidthButNeverStarvesTheEssentialNavigation()
    {
        const double inner = 1000, mode = 140, gap = 12, minNav = 117;
        Assert.Equal(0, FooterBandLayout.EffectiveStatusReserve(inner, mode, gap, false, 300, minNav));
        Assert.Equal(300, FooterBandLayout.EffectiveStatusReserve(inner, mode, gap, true, 300, minNav));
        // Out-of-range values are clamped to 80 to 480.
        Assert.Equal(80, FooterBandLayout.EffectiveStatusReserve(inner, mode, gap, true, 5, minNav));
        Assert.Equal(480, FooterBandLayout.EffectiveStatusReserve(inner, mode, gap, true, 5000, minNav));
        Assert.Equal(144, FooterBandLayout.EffectiveStatusReserve(inner, mode, gap, true, double.NaN, minNav));
        // A narrow window: the room that is left after the selector and the essential navigation caps the reserve.
        double narrow = FooterBandLayout.EffectiveStatusReserve(400, mode, gap, true, 480, minNav);
        Assert.Equal(400 - mode - 2 * gap - minNav, narrow);
        Assert.Equal(minNav, FooterBandLayout.AvailableNavigationWidth(400, mode, gap, true, 480, minNav));
        Assert.Equal(0, FooterBandLayout.EffectiveStatusReserve(100, mode, gap, true, 480, minNav)); // never negative
        Assert.Equal(0, FooterBandLayout.AvailableNavigationWidth(100, mode, gap, true, 480, minNav));
    }

    [Fact]
    public void AvailableNavigationShrinksByExactlyTheReserveAndIgnoresTheLiveStatusText()
    {
        double without = FooterBandLayout.AvailableNavigationWidth(1000, 140, 12, false, 144, 117);
        double with = FooterBandLayout.AvailableNavigationWidth(1000, 140, 12, true, 144, 117);
        Assert.Equal(1000 - 140 - 12, without);
        Assert.Equal(without - 12 - 144, with);
        // The planner input depends only on width, visibility and the setting: asking again gives the same answer (no jitter from ticking counters).
        Assert.Equal(with, FooterBandLayout.AvailableNavigationWidth(1000, 140, 12, true, 144, 117));
    }

    [Theory]
    [InlineData(1400, 600, true, 144, true)]   // both wings have room
    [InlineData(1000, 600, true, 144, true)]   // 188 dip a wing: left takes the 144 dip reserve, right the 140 dip selector
    [InlineData(911, 600, true, 144, false)]   // 143.5 dip a wing: one DIP below the threshold
    [InlineData(900, 600, true, 144, false)]   // 138 dip a wing: too narrow for the selector
    [InlineData(1000, 600, false, 144, true)]  // no status: only the selector wing counts
    [InlineData(700, 600, false, 144, false)]  // not even the selector fits symmetrically
    [InlineData(2000, 600, true, 480, true)]
    [InlineData(1600, 600, true, 480, true)]   // 488 dip a wing: the reserve fits, the selector wing is judged on its own
    [InlineData(1100, 600, true, 480, false)]  // 238 dip a wing: too narrow for the reserve
    public void NavigationIsCenteredOnlyWhileBothWingsHaveRoom(double inner, double navigation, bool statusVisible, double reserve, bool expected) =>
        Assert.Equal(expected, FooterBandLayout.ShouldCenter(inner, navigation, 140, 12, statusVisible, reserve));

    [Theory]
    [InlineData(912, 600, 140, 144, true)]     // the reserve is the wider demand: 2 × 144 + 600 + 24
    [InlineData(911, 600, 140, 144, false)]
    [InlineData(1024, 600, 200, 80, true)]     // the selector is the wider demand: 2 × 200 + 600 + 24
    [InlineData(1023, 600, 200, 80, false)]
    public void EachWingIsJudgedByItsOwnDemandNeverByTheSumOfBoth(double inner, double navigation, double selector, double reserve, bool expected) =>
        Assert.Equal(expected, FooterBandLayout.ShouldCenter(inner, navigation, selector, 12, true, reserve));

    [Fact]
    public void CenteringIsStableAtTheThresholdAndSurvivesNonFiniteInput()
    {
        // Centered, a wing is (inner - nav - 2 * gap) / 2 wide and takes either demand on its own, so the boundary follows
        // the larger of the selector and the reserve, never their sum: it is inclusive, one DIP below it is not.
        const double nav = 600, selector = 140, reserve = 144, gap = 12;
        double boundary = 2 * Math.Max(selector, reserve) + nav + 2 * gap;
        Assert.Equal(912, boundary);
        Assert.True(FooterBandLayout.ShouldCenter(boundary, nav, selector, gap, true, reserve));
        Assert.False(FooterBandLayout.ShouldCenter(boundary - 1, nav, selector, gap, true, reserve));
        // Up to the former boundary (the sum of both demands) navigation is centered as well.
        double sumBoundary = 2 * (selector + reserve) + nav + 2 * gap;
        Assert.True(FooterBandLayout.ShouldCenter(sumBoundary - 1, nav, selector, gap, true, reserve));
        Assert.True(FooterBandLayout.ShouldCenter(sumBoundary, nav, selector, gap, true, reserve));
        Assert.False(FooterBandLayout.ShouldCenter(double.NaN, nav, selector, gap, true, reserve));
        Assert.False(FooterBandLayout.ShouldCenter(double.PositiveInfinity, nav, selector, gap, true, reserve));
    }

    // ---- the markup, the metric and the code seams ----

    [Fact]
    public void TheShellHasOneFooterBandRowOfFortyDipWithTheStatusStripInsideIt()
    {
        Assert.Equal(40, WorkspaceMetrics.FooterBandHeight);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument window = XDocument.Load(Root("Desktop/Shell/MainWindow.axaml"));
        XElement root = window.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "WorkspaceRoot");
        XElement[] rows = root.Element(root.Name.Namespace + "Grid.RowDefinitions")!.Elements().ToArray();
        Assert.Equal(3, rows.Length); // title bar, content, the one footer band
        Assert.Equal("{x:Static desktop:WorkspaceMetrics.FooterBandRow}", (string?)rows[2].Attribute("Height"));
        XElement navigation = window.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "WorkspaceNavigation");
        Assert.Equal("2", (string?)navigation.Attribute("Grid.Row"));
        Assert.Contains(navigation.Descendants(), e => (string?)e.Attribute(x + "Name") == "WorkspaceStatusBar");
        Assert.Contains(navigation.Descendants(), e => (string?)e.Attribute(x + "Name") == "WorkspaceNavigationButtons");
        // The status strip is no longer a sibling row of the root.
        Assert.DoesNotContain(root.Elements(), e => (string?)e.Attribute(x + "Name") == "WorkspaceStatusBar");
        // The root is square: the band adds no corner radius (UIX: outer windows and bands stay angular).
        Assert.Null(navigation.Attribute("CornerRadius"));
        Assert.Null(root.Attribute("CornerRadius"));
    }

    [Fact]
    public void TheBandHeightResourceMirrorsTheCodeConstant()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement resource = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Descendants()
            .Single(e => (string?)e.Attribute(x + "Key") == "Workspace.Size.FooterBand");
        Assert.Equal(WorkspaceMetrics.FooterBandHeight, double.Parse(resource.Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheWindowFeedsThePlannerWithTheBandGeometryAndTheSettings()
    {
        string navigation = File.ReadAllText(Root("Desktop/Shell/MainWindow.Navigation.cs"));
        Assert.Contains("FooterBandLayout.AvailableNavigationWidth(", navigation);
        Assert.Contains("FooterBandLayout.ShouldCenter(", navigation);
        Assert.Contains("_config.FooterIconsOnly", navigation);
        Assert.Contains("_config.FooterStatusMinWidth", navigation);
        // Perf: the layout is planned from measured widths and settings only, never from the ticking status text.
        Assert.DoesNotContain("WorkspaceCounts.Text", navigation);
        Assert.DoesNotContain("FooterNetworkRate.Text", navigation);
        string chrome = File.ReadAllText(Root("Desktop/Shell/MainWindow.MediaFocusChrome.cs"));
        Assert.Contains("RowDefinitions[2].Height = hideFooter ? new GridLength(0) : WorkspaceMetrics.FooterBandRow", chrome);
        string displays = File.ReadAllText(Root("Desktop/Shell/MainWindow.FooterDisplays.cs"));
        Assert.Contains("_appliedFooterStatusMinWidth", displays);
        Assert.Contains("\"footer.iconsOnly\"", displays);
    }

    // ---- shortcuts stay discoverable when only the icon is shown ----

    [Fact]
    public void IconOnlyButtonsKeepTheirShortcutsInTheTooltipsWithMacSymbolsOnMac()
    {
        string? mac = CommandCatalog.ShortcutTooltipDisplay("navigation.settings", true);
        string? other = CommandCatalog.ShortcutTooltipDisplay("navigation.settings", false);
        Assert.NotNull(mac);
        Assert.NotNull(other);
        Assert.Contains("⌘", mac);
        Assert.DoesNotContain("Ctrl", mac);
        Assert.Contains("Ctrl", other);
        Assert.DoesNotContain("⌘", other);
        // The page buttons: the tooltip carries the label of the command; the accessible name is set by CommandBindings.
        string bindings = File.ReadAllText(Root("Desktop/Commands/CommandBindings.cs"));
        Assert.Contains("AutomationProperties.SetName(button, label);", bindings);
        Assert.Contains("ToolTip.SetTip(button, tip);", bindings);
    }

    // ---- texts in every language ----

    [Fact]
    public void TheNewTextsExistInEveryBundledLanguageAndInEnglishAndGerman()
    {
        string[] keys = ["settings.footer.iconsOnly", "settings.footer.iconsOnly.hint", "settings.footer.statusMinWidth", "settings.footer.statusMinWidth.hint"];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), key);
            Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        }
        Assert.Contains("144", BuiltInCatalog.English["settings.footer.statusMinWidth.hint"]);
        Assert.Contains("80", BuiltInCatalog.English["settings.footer.statusMinWidth.hint"]);
        Assert.Contains("480", BuiltInCatalog.English["settings.footer.statusMinWidth.hint"]);
        string[] codes = Texts.BundledPackCodes().ToArray();
        Assert.Equal(10, codes.Length);
        foreach (string code in codes)
        {
            using Stream stream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(stream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in keys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), code + " lacks " + key);
                string text = value.GetString() ?? "";
                Assert.False(string.IsNullOrWhiteSpace(text), code + " " + key);
                Assert.NotEqual(BuiltInCatalog.English[key], text);
            }
            // The limits belong to the explanation in every language.
            string hint = strings.GetProperty("settings.footer.statusMinWidth.hint").GetString()!;
            Assert.All(new[] { "144", "80", "480" }, number => Assert.Contains(number, hint));
        }
    }

    [Fact]
    public void TheSettingsPageOffersBothChoicesAndRegistersThemForResetAndTheRowMenu()
    {
        string markup = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        Assert.Contains("x:Name=\"FooterIconsOnlyInput\"", markup);
        Assert.Contains("x:Name=\"FooterStatusMinWidthInput\"", markup);
        Assert.Contains("x:Name=\"FooterStatusMinWidthInputError\"", markup);
        string footer = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Footer.cs"));
        Assert.Contains("candidate.FooterIconsOnly = FooterIconsOnly;", footer);
        Assert.Contains("Config.FooterStatusMinWidthMinimum, Config.FooterStatusMinWidthMaximum", footer);
        Assert.Contains("FooterStatusMinWidth = values.FooterStatusMinWidth;", footer);
        string menu = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        Assert.Contains("Flag(FooterIconsOnlyInput", menu);
        Assert.Contains("Number(FooterStatusMinWidthInput", menu);
        string validation = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Validation.cs"));
        Assert.Contains("FooterNumericFields()", validation);
    }
}
