using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace MeowChan.DesktopTests;

/// <summary>
/// XAML layout and token contracts for the Downloads table, filter/search bars, details inspector,
/// watcher inspector, and bottom status strip (r16-qwd-downloads-01).
/// </summary>
public sealed class DownloadsLayoutPolishTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Desktop = "clr-namespace:MeowChan.Desktop";

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));

    private static XDocument LoadMainWindow() =>
        XDocument.Load(Root("Desktop/Shell/MainWindow.axaml"));

    private static XElement Named(XContainer root, string name) =>
        Assert.Single(root.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));

    private static string[] ClassesOf(XElement element) =>
        ((string?)element.Attribute("Classes") ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public void ThreadsDataGridGivesStatusEnoughWidthSeparatesTransferBarAndRightAlignsCounts()
    {
        XDocument window = LoadMainWindow();
        XElement grid = Named(window, "ThreadsDataGrid");
        XElement[] columns = grid.Descendants(A + "DataGridTemplateColumn").ToArray();

        XElement status = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "Status");
        Assert.Equal("200", (string?)status.Attribute("Width"));
        Assert.Equal("120", (string?)status.Attribute("MinWidth"));

        XElement transfer = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "Completion");
        XElement transferStack = transfer.Descendants(A + "StackPanel").First();
        Assert.Equal("{StaticResource Workspace.Space.2}", (string?)transferStack.Attribute("Spacing"));

        foreach (string countSort in new[] { "Queued", "Active" })
        {
            XElement column = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == countSort);
            Assert.Equal("96", (string?)column.Attribute("Width"));
            XElement cellText = Assert.Single(column.Descendants(A + "TextBlock"));
            Assert.Equal("Right", (string?)cellText.Attribute("HorizontalAlignment"));
        }
    }

    [Fact]
    public void DownloadSearchAlignsWithTheTableAndStatusFiltersStayInTheirFlyout()
    {
        XDocument window = LoadMainWindow();
        XElement filter = Named(window, "DownloadFilterButton");
        XElement flyout = Assert.Single(filter.Descendants(A + "Flyout"));
        XElement statusFilters = Named(window, "DownloadStatusFilterBar");
        Assert.Equal(A + "StackPanel", statusFilters.Name);
        Assert.Same(flyout, statusFilters.Parent);
        Assert.Equal("{StaticResource Workspace.ChoiceFlyout}", (string?)flyout.Attribute("FlyoutPresenterTheme"));
        Assert.Equal(4, statusFilters.Elements().Count());
        Assert.All(statusFilters.Elements(), row =>
        {
            Assert.Equal(A + "RadioButton", row.Name);
            Assert.Equal("{StaticResource Workspace.FilterChoice}", (string?)row.Attribute("Theme"));
        });
        Assert.Equal("12,4,12,8", (string?)Named(window, "DownloadSearchBar").Attribute("Margin"));
    }

    [Fact]
    public void DetailsPanelPolishesTitleOpeningPostCardAndDockLink()
    {
        XDocument window = LoadMainWindow();

        XElement title = Named(window, "InspectorTitle");
        Assert.Equal("Wrap", (string?)title.Attribute("TextWrapping"));
        Assert.Equal("2", (string?)title.Attribute("MaxLines"));

        XElement dockSummary = Named(window, "InspectorDockSummary");
        Assert.DoesNotContain(dockSummary.Elements(A + "Border"),
            b => (string?)b.Attribute("Height") == "1" && b.Attribute(X + "Name") == null);

        XElement openingPost = Named(window, "InspectorOpeningPost");
        Assert.Equal("12,8", (string?)openingPost.Attribute("Padding"));
        Assert.Equal("{DynamicResource Workspace.Radius.Card}", (string?)openingPost.Attribute("CornerRadius"));

        XElement dockLink = Named(window, "InspectorDockLink");
        string[] dockLinkClasses = ClassesOf(dockLink);
        Assert.Contains("ghost", dockLinkClasses);
        Assert.DoesNotContain("detail-action", dockLinkClasses);
        Assert.Equal("Stretch", (string?)dockLink.Attribute("HorizontalAlignment"));
        Assert.Equal("Left", (string?)dockLink.Attribute("HorizontalContentAlignment"));

        XElement removeAction = Named(window, "InspectorRemoveButton");
        Assert.Equal(A + "MenuItem", removeAction.Name);
        Assert.Contains(removeAction, Named(window, "InspectorMoreActions").Descendants(A + "MenuItem"));
    }

    [Fact]
    public void InspectorMediaSettingsFlyoutOpensAboveIsWiderAndScrollsItsInputs()
    {
        XDocument window = LoadMainWindow();
        XElement button = Named(window, "InspectorMediaSettings");
        XElement flyout = Assert.Single(button.Descendants(A + "Flyout"));

        Assert.Equal("TopEdgeAlignedRight", (string?)flyout.Attribute("Placement"));
        Assert.Equal("OnInspectorMediaSettingsOpened", (string?)flyout.Attribute("Opened"));
        Assert.Equal("OnInspectorMediaSettingsClosed", (string?)flyout.Attribute("Closed"));

        XElement rootStack = Assert.Single(flyout.Elements(A + "StackPanel"));
        Assert.Equal("240", (string?)rootStack.Attribute("MinWidth"));

        XElement scroll = Assert.Single(rootStack.Elements(A + "ScrollViewer"));
        Assert.Equal("360", (string?)scroll.Attribute("MaxHeight"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));

        string[] expectedInputs =
        [
            "InspectorPostCount", "InspectorTileCount", "InspectorTileSize",
            "InspectorMediaHeight", "InspectorMediaStrip", "InspectorQuoteLines", "InspectorReplyRefs"
        ];
        foreach (string inputName in expectedInputs)
        {
            XElement input = Assert.Single(scroll.Descendants(Desktop + "SettingsNumberInput"),
                e => (string?)e.Attribute(X + "Name") == inputName);
            Assert.NotNull(input);
        }

        XElement header = Named(rootStack, "InspectorMediaSettingsHeader");
        XElement apply = Named(rootStack, "InspectorMediaApply");
        Assert.DoesNotContain(header, scroll.Descendants());
        Assert.DoesNotContain(apply, scroll.Descendants());
    }

    [Fact]
    public void WatcherPanelAndInspectorUseWorkspaceSpaceTokensInsteadOfRawLiterals()
    {
        XDocument window = LoadMainWindow();

        XElement watcherPanel = Named(window, "DownloadsWatcherPanel");
        XElement watcherWrap = Assert.Single(watcherPanel.Descendants(A + "WrapPanel"));
        Assert.Equal("{StaticResource Workspace.Space.8}", (string?)watcherWrap.Attribute("ItemSpacing"));
        Assert.Equal("{StaticResource Workspace.Space.4}", (string?)watcherWrap.Attribute("LineSpacing"));

        XElement watcherInspector = Named(window, "DownloadsWatcherInspector");
        foreach (XElement element in watcherInspector.DescendantsAndSelf())
        {
            foreach (string attr in new[] { "Spacing", "ItemSpacing", "LineSpacing", "ColumnSpacing" })
            {
                string? value = (string?)element.Attribute(attr);
                if (value == null) continue;
                Assert.True(value.StartsWith("{StaticResource Workspace.Space.", StringComparison.Ordinal),
                    $"Expected Workspace.Space token for {element.Name.LocalName}.{attr}, found '{value}'.");
            }
        }
    }

    [Fact]
    public void FooterStatusStripUsesDynamicTextMetaAndOpensTooltipsAbove()
    {
        XDocument window = LoadMainWindow();

        foreach (string name in new[] { "WorkspaceStatus", "WorkspaceStoreWarning", "WorkspaceCounts", "FooterNetworkRate", "FooterDiskRate" })
        {
            XElement element = Named(window, name);
            Assert.Equal("{DynamicResource Workspace.Text.Meta}", (string?)element.Attribute("FontSize"));
        }

        foreach (string name in new[] { "WorkspaceStatus", "WorkspaceStoreWarningButton", "WorkspaceCounts", "FooterNetworkRate", "FooterDiskRate", "WorkspaceModeComboBox" })
        {
            XElement element = Named(window, name);
            Assert.Contains("tip-above", ClassesOf(element));
        }
    }
}
