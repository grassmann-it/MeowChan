using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsResetContractTests
{
    // What each reset puts back is not asserted here by matching source lines (that kept a hand-written list of fields in step with the code and
    // missed whole groups, ST-02). SettingsResetCoverageTests runs every input of the editor through every reset instead.

    private static readonly (string Name, string Scope)[] SectionResets =
    [
        ("ResetInterfaceButton", "settings.interface"),
        ("ResetReadingMediaButton", "settings.reading-media"),
        ("ResetDownloadsButton", "settings.downloads"),
        ("ResetWorkerBudgetsButton", "settings.worker-budgets"),
        ("ResetBooruAccountsButton", "settings.booru-accounts"),
        ("ResetUpdatesButton", "settings.updates"),
        ("ResetNotificationsButton", "settings.notifications"),
        ("ResetBehaviorButton", "settings.behavior")
    ];

    private static readonly (string Name, string Scope)[] GroupResets =
    [
        ("DownloadsPerformanceGroupResetButton", "settings.group-reset.downloads-performance"),
        ("LimitsCatalogsGroupResetButton", "settings.group-reset.limits-catalogs"),
        ("LimitsListsGroupResetButton", "settings.group-reset.limits-lists"),
        ("LimitsPreviewsGroupResetButton", "settings.group-reset.limits-previews"),
        ("LimitsImportGroupResetButton", "settings.group-reset.limits-import"),
        ("LimitsFolderSourcesGroupResetButton", "settings.group-reset.limits-folder-sources"),
        ("LimitsArchiveIndexGroupResetButton", "settings.group-reset.limits-archive-index"),
        ("LimitsLocalTaggerGroupResetButton", "settings.group-reset.limits-local-tagger"),
        ("LimitsQuickTagGroupResetButton", "settings.group-reset.limits-quick-tag"),
        ("LimitsBackgroundPolicyGroupResetButton", "settings.group-reset.limits-background-policy"),
        ("LimitsWorkerBudgetsGroupResetButton", "settings.group-reset.limits-worker-budgets"),
        ("LimitsMascotGroupResetButton", "settings.group-reset.limits-mascot"),
    ];

    [Fact]
    public void ResetButtonsCoverEveryEditableSectionButNotTheShortcutEditor()
    {
        XDocument markup = Markup();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        // "Reset all" is an entry of the head's one More button (with the export), not a button of its own; the section resets stay buttons.
        XElement more = SingleNamed(markup, x, "SettingsMoreButton");
        Assert.Equal("OnSettingsMoreClick", (string?)more.Attribute("Click"));
        Assert.Equal("{Binding IsEditable}", (string?)more.Attribute("IsEnabled"));
        Assert.DoesNotContain(markup.Descendants(), element => (string?)element.Attribute(x + "Name") == "ResetAllSettingsButton");
        Assert.Contains("OpenResetConfirmation(origin, SettingsResetScope.All)", File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Transfer.cs")));

        foreach ((string name, string scope) in SectionResets)
        {
            XElement button = SingleNamed(markup, x, name);
            Assert.Equal(scope, (string?)button.Attribute("Tag"));
            Assert.Equal("OnResetCategoryClick", (string?)button.Attribute("Click"));
            Assert.Equal("{Binding ResetLabel}", (string?)button.Attribute("Content"));
            Assert.Equal("{Binding IsEditable}", (string?)button.Attribute("IsEnabled"));
        }

        Assert.Equal(SettingsEditor.GroupResetButtonNames, GroupResets.Select(entry => entry.Name));
        foreach ((string name, string scope) in GroupResets)
        {
            XElement button = SingleNamed(markup, x, name);
            Assert.Equal(scope, (string?)button.Attribute("Tag"));
            Assert.Equal("OnResetCategoryClick", (string?)button.Attribute("Click"));
            Assert.Equal("{Binding ResetGroupLabel}", (string?)button.Attribute("Content"));
            Assert.Equal("{Binding IsEditable}", (string?)button.Attribute("IsEnabled"));
            Assert.False(string.IsNullOrWhiteSpace((string?)button.Attribute("AutomationProperties.Name")));
            Assert.False(string.IsNullOrWhiteSpace((string?)button.Attribute("ToolTip.Tip")));
        }

        Assert.DoesNotContain(markup.Descendants(), element =>
            element.Name.LocalName == "Button" && (string?)element.Attribute("Tag") == "settings.shortcuts");
        Assert.DoesNotContain(markup.Descendants().Where(element => element.Name.LocalName == "Button"), element =>
            ((string?)element.Attribute(x + "Name"))?.StartsWith("Reset", StringComparison.Ordinal) == true
            && element.Ancestors().Any(ancestor => (string?)ancestor.Attribute(x + "Name") == "ShortcutsEditor"));
    }

    [Fact]
    public void OnlySectionResetButtonsThatOpenMenusShowAChevron() => ReaderSettingsEditorTests.RunWithSettingsResources(() =>
    {
        using SettingsEditor editor = new();
        foreach (var (name, _) in SectionResets)
        {
            Button direct = editor.FindControl<Button>(name)!;
            Assert.False(HasMenuChevron(direct));
        }
        foreach (string name in new[] { "DownloadsSectionMenuButton", "WorkerBudgetsSectionMenuButton" })
        {
            Button menu = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button => button.Name == name);
            Assert.True(HasMenuChevron(menu));
        }

        static bool HasMenuChevron(Button button)
        {
            IconLabel label = Assert.IsType<IconLabel>(button.ContentTemplate!.Build(button.Content));
            return label.Children.OfType<IconGlyph>().Any(icon => WorkspaceIcons.IsChevron(icon.Role));
        }
    });

    [Fact]
    public void ResetStatusIsPoliteAndResetCopyExistsInBothBuiltIns()
    {
        XDocument markup = Markup();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement status = SingleNamed(markup, x, "SettingsFooterStatusText");
        Assert.Equal("Polite", (string?)status.Attribute("AutomationProperties.LiveSetting"));
        Assert.Contains(SingleNamed(markup, x, "SettingsFooter"), status.Ancestors());
        Assert.DoesNotContain(markup.Descendants(), element => (string?)element.Attribute(x + "Name") == "SettingsResetStatus");

        string[] keys = SettingsResetCatalog.Entries.Select(entry => entry.Key).ToArray();
        Assert.Equal(17, keys.Length);
        Assert.All(new[] { "settings.reset.group", "settings.modified.emptyValue", "settings.modified.on", "settings.modified.off" },
            key => Assert.Contains(key, keys));
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key =>
        {
            Assert.True(BuiltInCatalog.English.ContainsKey(key), "Missing English reset text: " + key);
            Assert.True(BuiltInCatalog.German.ContainsKey(key), "Missing German reset text: " + key);
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.English[key]), key);
            Assert.False(string.IsNullOrWhiteSpace(BuiltInCatalog.German[key]), key);
        });
        Assert.Contains("editable", BuiltInCatalog.English["settings.reset.all"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bearbeit", BuiltInCatalog.German["settings.reset.all"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResetUsesAFreshConfigAndDoesNotCrossThePersistenceOrShortcutBoundary()
    {
        string defaults = File.ReadAllText(Root("Desktop/Views/Settings/SettingsDefaults.cs"));
        string reset = File.ReadAllText(Root("Desktop/Views/Settings/SettingsEditor.Reset.cs"));

        Assert.Contains("Values = new Config();", defaults, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", defaults + reset, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperties", defaults + reset, StringComparison.Ordinal);
        Assert.DoesNotContain("PropertyInfo", defaults + reset, StringComparison.Ordinal);
        Assert.DoesNotContain("Activator.", defaults + reset, StringComparison.Ordinal);

        Assert.DoesNotContain("SaveConfig(", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("ShortcutBindings", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("SourceMediaIntegrityPermissions", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadsPaused", reset, StringComparison.Ordinal);
        Assert.DoesNotContain("FirstRunSetup", reset, StringComparison.Ordinal);
        Assert.Contains("ResetNumber(BandwidthInput, BandwidthLimiterMB.Value);", reset, StringComparison.Ordinal);
        Assert.Contains("BandwidthLimiterMiB => Values.BandwidthLimiter / (1024m * 1024m)", defaults, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultsKeepConfigMappingForTheEditorUnits()
    {
        Config expected = new();
        SettingsDefaults defaults = new();

        Assert.Equal(expected.Theme, defaults.Values.Theme);
        Assert.Equal(expected.Language, defaults.Values.Language);
        Assert.Equal(expected.VideoVolume, defaults.Values.VideoVolume);
        Assert.Equal(expected.BandwidthLimiter, defaults.Values.BandwidthLimiter);
        Assert.Equal(expected.BandwidthLimiter / (1024m * 1024m), defaults.BandwidthLimiterMiB);
        Assert.Equal(expected.StatsHeaderGraph, defaults.Values.StatsHeaderGraph);
    }

    private static XElement SingleNamed(XDocument markup, XNamespace x, string name) =>
        Assert.Single(markup.Descendants(), element => (string?)element.Attribute(x + "Name") == name);

    private static XDocument Markup() => XDocument.Load(Root("Desktop/Views/Settings/SettingsEditor.axaml"));

    private static string Root(string relative, [CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../..", relative));
}
