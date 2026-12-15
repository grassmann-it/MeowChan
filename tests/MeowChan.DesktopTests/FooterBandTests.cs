using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FooterBandTests : IDisposable
{
    public FooterBandTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static FooterFitButton Page(string id, double label = 84, double icon = 16) => new(id, label, icon);

    private static readonly FooterFitButton[] DefaultPages =
    [
        Page("navigation.downloads"), Page("navigation.archive"), Page("navigation.media"), Page("navigation.tagging"),
        Page("navigation.rules"), Page("navigation.status")
    ];

    private static readonly FooterFitButton Settings = Page("navigation.settings");
    private static readonly FooterFitButton More = Page("navigation.tools-menu", 64);

    [Fact]
    public void CloneBothCopyPathsAndPersistenceKeepIconsOnly()
    {
        using TempDirectory directory = new();
        Config source = new() { FooterIconsOnly = true, DownloadPath = Path.Combine(directory.Path, "media") };
        Config cloned = source.Clone();
        Config copied = new(); copied.CopyFrom(cloned);
        Config settings = new(); settings.CopySettingsFieldsFrom(cloned);
        Assert.All(new[] { cloned, copied, settings }, config => Assert.True(config.FooterIconsOnly));
        copied.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.True(loaded.FooterIconsOnly);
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
        FooterFitResult labelled = FooterFitPlanner.Plan(2000, 4, 16, 8, DefaultPages, "navigation.downloads", Settings, More);
        Assert.False(labelled.Compact);
        FooterFitResult icons = FooterFitPlanner.Plan(2000, 4, 16, 8, DefaultPages, "navigation.downloads", Settings, More, iconsOnly: true);
        Assert.True(icons.PagesIconOnly && icons.SettingsIconOnly && icons.DownloadsIconOnly && icons.ToolsIconOnly);
        Assert.Empty(icons.MovedToMore); // icons are a choice, not a lack of room: nothing moved to More
    }

    [Fact]
    public void IconsOnlyStillMovesPagesToMoreWhenEvenIconsDoNotFit()
    {
        FooterFitResult tight = FooterFitPlanner.Plan(150, 4, 16, 8, DefaultPages, "navigation.downloads", Settings, More, iconsOnly: true);
        Assert.NotEmpty(tight.MovedToMore);
        Assert.DoesNotContain("navigation.downloads", tight.MovedToMore); // Downloads never leaves
    }

    [Theory]
    [InlineData(836, 16, false, 836)]
    [InlineData(801, 13.5, false, 801)]
    [InlineData(724, 8, false, 724)]
    [InlineData(723, 8, true, 384)]
    public void TheCommonInsetShrinksBeforeThePageLabelsGo(double available, double inset, bool pagesIconOnly, double rowWidth)
    {
        FooterFitResult fit = FooterFitPlanner.Plan(available, 4, 16, 8, DefaultPages, "navigation.downloads", Settings, More);
        Assert.Equal(inset, fit.Inset);
        Assert.Equal(rowWidth, fit.Width);
        Assert.Equal(pagesIconOnly, fit.PagesIconOnly);
        Assert.False(fit.DownloadsIconOnly || fit.SettingsIconOnly || fit.ToolsIconOnly);
        Assert.Empty(fit.MovedToMore);
    }

    // ---- the markup, the metric and the code seams ----

    [Fact]
    public void TheShellHasOneFooterBandRowOfFortyDipForNavigationAndModeSelection()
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
        XElement band = Assert.Single(navigation.Elements());
        Assert.Equal("*,Auto", (string?)band.Attribute("ColumnDefinitions"));
        Assert.Equal(new[] { "WorkspaceNavigationButtons", "WorkspaceModeComboBox" },
            band.Elements().Select(element => (string?)element.Attribute(x + "Name")));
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
        Assert.Contains("modes.DesiredSize.Width + WorkspaceBandGrid.ColumnSpacing", navigation);
        Assert.Contains("bandInner - rightReservation", navigation);
        Assert.Contains("_config.FooterIconsOnly", navigation);
        string chrome = File.ReadAllText(Root("Desktop/Shell/MainWindow.MediaFocusChrome.cs"));
        Assert.Contains("RowDefinitions[2].Height = hideFooter ? new GridLength(0) : WorkspaceMetrics.FooterBandRow", chrome);
        string displays = File.ReadAllText(Root("Desktop/Shell/MainWindow.FooterDisplays.cs"));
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
        string[] keys = ["settings.footer.iconsOnly", "settings.footer.iconsOnly.hint", "settings.footer.displays", "settings.titleBar.status.hint"];
        foreach (string key in keys)
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), key);
            Assert.NotEqual(BuiltInCatalog.English[key], BuiltInCatalog.German[key]);
        }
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

            Assert.False(strings.TryGetProperty("settings.footer.io", out _));
            Assert.False(strings.TryGetProperty("settings.footer.statistics", out _));
            Assert.False(strings.TryGetProperty("settings.footer.statusMinWidth", out _));
        }
    }

    [Fact]
    public void TheSettingsPageKeepsTheIconChoiceAndItsRowMenu()
    {
        string markup = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        Assert.Contains("x:Name=\"FooterIconsOnlyInput\"", markup);
        string footer = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Footer.cs"));
        Assert.Contains("candidate.FooterIconsOnly = FooterIconsOnly;", footer);
        string menu = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.RowMenu.cs"));
        Assert.Contains("Flag(FooterIconsOnlyInput", menu);
    }
}
