using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

/// <summary>
/// XAML layout and token contracts for the Downloads table, filter/search bars, details inspector,
/// watcher inspector, and footer mode picker (r16-qwd-downloads-01).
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
        Assert.Equal("Auto", (string?)status.Attribute("Width"));
        Assert.Equal("{StaticResource Downloads.Table.StatusMaxWidth}", (string?)status.Attribute("MaxWidth"));
        Assert.Equal("260", Assert.Single(window.Descendants(X + "Double"),
            item => (string?)item.Attribute(X + "Key") == "Downloads.Table.StatusMaxWidth").Value);
        Assert.Single(status.Descendants(A + "Ellipse"));
        Assert.Equal("None", (string?)grid.Attribute("GridLinesVisibility"));
        Assert.Equal("None", (string?)Named(window, "BoardsDataGrid").Attribute("GridLinesVisibility"));
        Assert.Equal("{StaticResource Downloads.Table.StatusMinWidth}", (string?)status.Attribute("MinWidth"));
        XElement title = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "Title");
        Assert.Equal("*", (string?)title.Attribute("Width"));

        XElement transfer = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "Completion");
        XElement transferStack = transfer.Descendants(A + "StackPanel").First();
        Assert.Equal("{StaticResource Workspace.Space.2}", (string?)transferStack.Attribute("Spacing"));

        foreach (string countSort in new[] { "Queued", "Active" })
        {
            XElement column = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == countSort);
            Assert.Equal("96", (string?)column.Attribute("Width"));
            XElement cellText = Assert.Single(column.Descendants(A + "TextBlock"));
            Assert.Equal("Right", (string?)cellText.Attribute("TextAlignment"));
            Assert.Contains("tnum", ClassesOf(cellText));
        }
    }

    [Theory]
    [InlineData("en", 1920)]
    [InlineData("de", 1380)]
    public void PausedStatusGrowsIntoSpaceFromTheTitleColumn(string language, double width) =>
        DownloadWindowFixture.Run(fixture =>
        {
            BooruReviewTestPlatform.Resize(fixture.Window, width);
            fixture.ShowThreads([ThreadStatusPresenterTests.Entry(1)]);
            DataGrid grid = fixture.Threads;
            DataGridColumn status = grid.Columns.Single(column => column.SortMemberPath == "Status");
            DataGridColumn title = grid.Columns.Single(column => column.SortMemberPath == "Title");
            double watchingWidth = status.ActualWidth;
            double titleWidth = title.ActualWidth;

            fixture.SetSessionPaused(true);
            fixture.Layout();

            TextBlock label = Assert.Single(grid.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Classes.Contains("downloads-status-text"));
            Assert.Equal(Assert.Single(fixture.Window.VisibleThreads).Status, label.Text);
            Assert.True(status.ActualWidth > watchingWidth);
            Assert.InRange(status.ActualWidth, 133, 260);
            Assert.InRange(titleWidth - title.ActualWidth, status.ActualWidth - watchingWidth - 1,
                status.ActualWidth - watchingWidth + 1);
            Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
            Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
            return Task.CompletedTask;
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);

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
    public void DetailsPanelUsesTheMiniReaderTabsAndKeepsActionsInItsMenu()
    {
        XDocument window = LoadMainWindow();

        XElement title = Named(window, "InspectorTitle");
        Assert.Equal("NoWrap", (string?)title.Attribute("TextWrapping"));
        Assert.Equal("1", (string?)title.Attribute("MaxLines"));
        Assert.Equal("CharacterEllipsis", (string?)title.Attribute("TextTrimming"));

        XElement panel = Named(window, "WorkspaceInspector");
        Assert.Contains(Named(window, "InspectorPreviewTabs"), panel.Descendants());
        Assert.Contains(Named(window, "InspectorRecentList"), panel.Descendants());
        Assert.Contains(Named(window, "InspectorMediaStageHost"), panel.Descendants());
        Assert.Contains(Named(window, "InspectorMediaStageGrip"), panel.Descendants());
        Assert.Contains(Named(window, "InspectorMediaGrid"), panel.Descendants());
        Assert.DoesNotContain(panel.Descendants(), element => (string?)element.Attribute(X + "Name")
            is "InspectorOpeningPost" or "InspectorDockLink");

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

        Assert.DoesNotContain(scroll.Descendants(), element => (string?)element.Attribute(X + "Name")
            is "InspectorMediaLayoutLabel" or "InspectorMediaLayoutChoice" or "InspectorMediaLayoutHint"
                or "InspectorStageRightHeightLabel" or "InspectorStageRightHeight"
                or "InspectorStageBottomHeightLabel" or "InspectorStageBottomHeight");

        string[] expectedInputs =
        [
            "InspectorPostCount", "InspectorTileCount", "InspectorTileSize", "InspectorTileMinimumEdge", "InspectorTileMaximumEdge",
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
            foreach (string attr in new[] { "Spacing", "ItemSpacing", "LineSpacing", "ColumnSpacing", "RowSpacing" })
            {
                string? value = (string?)element.Attribute(attr);
                if (value == null) continue;
                string control = (string?)element.Attribute(X + "Name") ?? element.Name.LocalName;
                Assert.True(value.StartsWith("{StaticResource Workspace.Space.", StringComparison.Ordinal),
                    $"Expected Workspace.Space token for {control}.{attr}, found '{value}'.");
            }
        }
    }

    [Fact]
    public void TheFooterModePickerKeepsItsTooltipAboveTheBand()
    {
        XElement mode = Named(LoadMainWindow(), "WorkspaceModeComboBox");
        Assert.Contains("tip-above", ClassesOf(mode));
    }
}
