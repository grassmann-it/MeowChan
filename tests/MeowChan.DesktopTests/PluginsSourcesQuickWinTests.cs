using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace MeowChan.DesktopTests;

// Static quick-win guards for the shared sources/plugins chrome. Rendering, focus and theme sweeps stay with integration.
public sealed class PluginsSourcesQuickWinTests
{
    private const string Sources = "Desktop/Views/Sources/SourcesPage.axaml";
    private const string Management = "Desktop/Views/Plugins/PluginsPage.axaml";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void SourceDetailHeaderCentersBackAndHeadingAlongsideOverviewAction()
    {
        XElement header = Named(Markup(Sources), "SourceBackButton", "Button").Parent!;
        Assert.Equal("Center", (string?)Named(header, "SourceBackButton", "Button").Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)Named(header, "SourceHeading", "TextBlock").Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)Named(header, "SourceShowOverview", "Button").Attribute("VerticalAlignment"));
    }

    [Theory]
    [InlineData(Sources, "SourcesScroll")]
    [InlineData(Management, "PluginDetailsPane")]
    public void BothDetailScrollViewersReserveTheSharedRightHandGutter(string path, string name)
    {
        Assert.Equal("0,0,12,0", (string?)Named(Markup(path), name, "ScrollViewer").Attribute("Padding"));
    }

    [Theory]
    [InlineData(Sources, "SourcesMoreButton")]
    [InlineData(Sources, "SourcePluginMore")]
    [InlineData(Management, "PluginsMoreButton")]
    [InlineData(Management, "PluginMoreActions")]
    public void EveryOverflowButtonUsesTheSameFlatSquareTreatment(string path, string name)
    {
        string classes = (string?)Named(Markup(path), name, "Button").Attribute("Classes") ?? string.Empty;
        Assert.Contains("bar-flat", classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("icon-square", classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void SourceEmptyStateAndSectionRulesUseWorkspaceSurfacesAndInsets()
    {
        XDocument source = Markup(Sources);
        XElement noMatches = Named(source, "SourcesListNoMatches", "TextBlock");
        Assert.Equal("workspace-empty-text", (string?)noMatches.Attribute("Classes"));
        Assert.Equal("Center", (string?)noMatches.Attribute("TextAlignment"));
        Assert.Equal("Center", (string?)noMatches.Attribute("HorizontalAlignment"));
        Assert.Equal("{StaticResource Workspace.Inset.EmptyState}", (string?)noMatches.Attribute("Margin"));
        foreach (string name in new[] { "SourceOverviewWorkersPanel", "SourcePluginBlock" })
            Assert.Equal("{DynamicResource Workspace.Line.Subtle}", (string?)Named(source, name, "Border").Attribute("BorderBrush"));
    }

    [Fact]
    public void CapabilityCardsUseTheWorkspaceCardSurfaceAndControlTokens()
    {
        string source = Read("Desktop/Views/Sources/SourcesPage.axaml.cs");
        Assert.Contains("Spacing = WorkspaceMetrics.Space4", source);
        Assert.Contains("[!Border.BackgroundProperty] = new DynamicResourceExtension(\"Workspace.Card\")", source);
        Assert.Contains("BorderThickness = new Thickness(0)", source);
        Assert.Contains("[!Border.CornerRadiusProperty] = new DynamicResourceExtension(\"Workspace.Shape.Radius.Control\")", source);
        Assert.Contains("Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8)", source);
    }

    private static XElement Named(XDocument document, string name, string type)
    {
        XElement element = Assert.Single(document.Descendants(), e => (string?)e.Attribute(X + "Name") == name);
        Assert.Equal(type, element.Name.LocalName);
        return element;
    }

    private static XElement Named(XElement parent, string name, string type) =>
        Assert.Single(parent.Descendants(), e => (string?)e.Attribute(X + "Name") == name && e.Name.LocalName == type);

    private static XDocument Markup(string path) => XDocument.Parse(Read(path));
    private static string Read(string path) => File.ReadAllText(Root(path));
    private static string Root(string path, [CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../..", path));
}
