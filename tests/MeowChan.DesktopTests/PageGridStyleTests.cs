using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;

namespace MeowChan.DesktopTests;

// UX-DESIGNSYSTEM P2: page grid. Header rhythm (4 title to subtitle), card gap 12, form gap 24, divider rhythm 8.
// Parsed sources only; no Avalonia application.
public sealed class PageGridStyleTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("Workspace.Space.Header", 4)]
    [InlineData("Workspace.Space.Card", 12)]
    [InlineData("Workspace.Form.Gap", 24)]
    [InlineData("Workspace.Form.ValueColumn", 280)]
    public void PageGridTokensHaveTheirSpecValues(string key, double expected)
    {
        XElement token = Assert.Single(XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Descendants(X + "Double"),
            element => (string?)element.Attribute(X + "Key") == key);
        Assert.Equal(expected, double.Parse(token.Value, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void PageHeaderIsTitleAndSubtitleFourApartAndSectionHeaderStaysEight()
    {
        Assert.Equal("{StaticResource Workspace.Space.Header}", Setting("StackPanel.workspace-page-header", "Spacing"));
        Assert.Equal("{StaticResource Workspace.Space.8}", Setting("StackPanel.workspace-section-header", "Spacing"));
    }

    [Fact]
    public void DividerRowsUseSharedDefaultAndCompactInsets()
    {
        const string insetKey = "Workspace.Inset.SettingsRow";
        const string compactInsetKey = "Workspace.Inset.SettingsCompactRow";
        Assert.Equal("{StaticResource " + insetKey + "}", Setting("Border.settings-divider", "Padding"));
        XDocument workspace = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml"));
        AssertInset(insetKey, 8);
        AssertInset(compactInsetKey, 6);

        foreach (string file in new[] { "Desktop/Views/Rules/RulesPage.axaml", "Desktop/Views/Settings/SettingsEditor.axaml" })
        {
            XDocument page = XDocument.Load(Root(file));
            XElement[] styles = page.Descendants(A + "Style")
                .Where(style => ((string?)style.Attribute("Selector") ?? "").Contains("settings-divider", StringComparison.Ordinal)).ToArray();
            if (file.EndsWith("SettingsEditor.axaml", StringComparison.Ordinal))
            {
                XElement style = Assert.Single(styles);
                Assert.Equal("Border.settings-divider", (string?)style.Attribute("Selector"));
                XElement padding = Assert.Single(style.Elements(A + "Setter"));
                Assert.Equal("Padding", (string?)padding.Attribute("Property"));
                Assert.Equal("{StaticResource " + compactInsetKey + "}", (string?)padding.Attribute("Value"));
            }
            else Assert.Empty(styles);
            Assert.DoesNotContain(page.Descendants(),
                resource => (string?)resource.Attribute(X + "Key") is insetKey or compactInsetKey);
            XElement[] dividers = page.Descendants(A + "Border").Where(border => HasClass(border, "settings-divider")).ToArray();
            Assert.NotEmpty(dividers);
            Assert.All(dividers, border =>
            {
                Assert.Null(border.Attribute("Padding"));
                Assert.Null(border.Element(A + "Border.Padding"));
            });
        }

        void AssertInset(string key, double vertical)
        {
            XElement inset = Assert.Single(workspace.Descendants(A + "Thickness"),
                resource => (string?)resource.Attribute(X + "Key") == key);
            Assert.Equal(new Thickness(0, vertical), Thickness.Parse(inset.Value));
        }
    }

    [Theory]
    [InlineData("Desktop/Views/Statistics/StatisticsPage.axaml", "StatisticsHeader")]
    [InlineData("Desktop/Views/Rules/RulesPage.axaml", "RulesHeader")]
    [InlineData("Desktop/Views/Settings/SettingsEditor.axaml", "SettingsTitleBlock")]
    public void EveryPageTitleSitsInAWorkspacePageHeader(string file, string headerName)
    {
        XElement title = Assert.Single(XDocument.Load(Root(file)).Descendants(A + "TextBlock"), text => HasClass(text, "page-title"));
        XElement header = title.Parent!;
        Assert.Equal(headerName, (string?)header.Attribute(X + "Name"));
        Assert.Null(header.Attribute("Spacing")); // the shared header owns the spacing
        XNamespace controls = "clr-namespace:MeowChan.Desktop.Controls";
        if (header.Name == controls + "PageHeader")
            Assert.DoesNotContain(title.Attributes(), attribute => attribute.Name.LocalName == "PageHeader.Role"); // default title slot
        else
        {
            Assert.Equal(A + "StackPanel", header.Name);
            Assert.True(HasClass(header, "workspace-page-header"), headerName);
        }
    }

    [Fact]
    public void PluginsToolbarKeepsTheSemanticPageTitleWithoutTakingLayoutSpace()
    {
        XDocument page = XDocument.Load(Root("Desktop/Views/Plugins/PluginsPage.axaml"));
        XElement heading = Assert.Single(page.Descendants(A + "TextBlock"), text => HasClass(text, "page-title"));
        XNamespace controls = "clr-namespace:MeowChan.Desktop.Controls";
        XElement header = Assert.Single(heading.Parent!.Elements(controls + "PageHeader"));
        Assert.Equal("PluginsPageHeader", (string?)header.Attribute(X + "Name"));
        Assert.True(HasClass(header, "page-header-toolbar"));
        Assert.Null(header.Attribute("Spacing"));
        Assert.Equal("0", (string?)heading.Attribute("Height"));
        Assert.Equal("Content", (string?)heading.Attribute("AutomationProperties.AccessibilityView"));
        Assert.Equal("1", (string?)heading.Attribute("AutomationProperties.HeadingLevel"));
        Assert.Equal("{Binding #PluginsPageHeader.PageName}", (string?)heading.Attribute("AutomationProperties.Name"));
    }

    [Theory]
    [InlineData("Desktop/Views/Sources/SourcesPage.axaml", "SourcesSplit", "ColumnSpacing")]
    [InlineData("Desktop/Views/Plugins/PluginsPage.axaml", "PluginSplit", "ColumnSpacing")]
    public void ListAndDetailColumnsAndListCardsUseTheCardGap(string file, string name, string attribute)
    {
        XElement element = Assert.Single(XDocument.Load(Root(file)).Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Equal("{StaticResource Workspace.Space.Card}", (string?)element.Attribute(attribute));
    }

    [Fact]
    public void RulesFormRowsUseTheFormGapAndTheFooterIsOutsideThePageInset()
    {
        string rules = File.ReadAllText(Root("Desktop/Views/Rules/RulesPage.axaml"));
        Assert.DoesNotContain("ColumnSpacing=\"24\"", rules);
        Assert.DoesNotContain("ColumnSpacing=\"32\"", rules);
        XElement page = XDocument.Load(Root("Desktop/Views/Rules/RulesPage.axaml")).Root!.Elements(A + "Grid").Single();
        XElement area = page.Elements(A + "Grid").Single();
        Assert.Equal("{DynamicResource Workspace.Inset.Page}", (string?)area.Attribute("Margin"));
        Assert.Null(page.Attribute("Margin"));
        Assert.Equal("1", (string?)page.Elements(A + "Border").Single(border => ((string?)border.Attribute("Classes") ?? "").Contains("workspace-dialog-footer")).Attribute("Grid.Row"));
    }

    private static XElement Style(string selector) =>
        Assert.Single(XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style").Where(style => (string?)style.Attribute("Selector") == selector));

    private static string? Setting(string selector, string property) =>
        (string?)Assert.Single(Style(selector).Elements(A + "Setter").Where(setter => (string?)setter.Attribute("Property") == property)).Attribute("Value");

    private static bool HasClass(XElement element, string name) =>
        ((string?)element.Attribute("Classes") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(name);

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
