using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

/// <summary>
/// XAML layout and token contracts for the Downloads table, filter/search bars, details inspector,
/// watcher inspector, and footer mode picker (r16-qwd-downloads-01).
/// </summary>
[Collection("Localization")]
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
        Assert.Equal("Status", (string?)status.Attribute("Header"));
        Assert.Equal(Array.IndexOf(columns, title) - 1, Array.IndexOf(columns, status));

        XElement transfer = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "Completion");
        Assert.Equal("{StaticResource Downloads.Table.NumericHeading}", (string?)transfer.Attribute("HeaderTemplate"));
        XElement transferLayout = Assert.Single(transfer.Descendants(A + "Grid"),
            part => (string?)part.Attribute("ColumnDefinitions") == "Auto,*");
        XElement compactStatus = Assert.Single(transferLayout.Elements(A + "TextBlock"));
        Assert.Equal("{Binding ShowCompactStatus}", (string?)compactStatus.Attribute("IsVisible"));
        Assert.Equal("{Binding CompactStatus}", (string?)compactStatus.Attribute("Text"));
        XElement transferBands = Assert.Single(transferLayout.Elements(A + "Grid"));
        Assert.Equal("1", (string?)transferBands.Attribute("Grid.Column"));
        Assert.Equal("6,Auto,2,3", (string?)transferBands.Attribute("RowDefinitions"));

        XElement threadId = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == "ThreadNumber");
        Assert.Equal("112", (string?)threadId.Attribute("MinWidth"));
        foreach (string countSort in new[] { "Queued", "Active" })
        {
            XElement column = Assert.Single(columns, c => (string?)c.Attribute("SortMemberPath") == countSort);
            Assert.Equal("96", (string?)column.Attribute("Width"));
            Assert.Equal("96", (string?)column.Attribute("MinWidth"));
            Assert.Equal("{StaticResource Downloads.Table.NumericHeading}", (string?)column.Attribute("HeaderTemplate"));
            XElement cellText = Assert.Single(column.Descendants(A + "TextBlock"));
            Assert.Equal("Right", (string?)cellText.Attribute("HorizontalAlignment"));
            Assert.Equal("{Binding " + countSort + "Display}", (string?)cellText.Attribute("Text"));
            Assert.Contains("tnum", ClassesOf(cellText));
        }
    }

    [Theory]
    [InlineData("en", 1920)]
    [InlineData("en", 1380)]
    [InlineData("de", 1920)]
    [InlineData("de", 1380)]
    public void PausedStatusGrowsIntoSpaceFromTheTitleColumn(string language, double width) =>
        DownloadWindowFixture.Run(fixture =>
        {
            BooruReviewTestPlatform.Resize(fixture.Window, width);
            // Finish the user resize before measuring. Otherwise the automatic
            // inspector can take its share of the title between the two samples.
            fixture.WindowField<WideSidebarLayout>("_wideDownloadsInspector").FinishWindowResize();
            fixture.ShowThreads([ThreadStatusPresenterTests.Entry(1)]);
            fixture.Layout();
            DataGrid grid = fixture.Threads;
            Border inspector = fixture.Find<Border>("WorkspaceInspector");
            Assert.Equal(width == 1920, inspector.IsEffectivelyVisible);
            if (width == 1920) Assert.Equal(Config.DownloadsInspectorDockWidthWide, inspector.Bounds.Width);
            double tableWidth = grid.Bounds.Width;
            DataGridColumn status = grid.Columns.Single(column => column.SortMemberPath == "Status");
            DataGridColumn title = grid.Columns.Single(column => column.SortMemberPath == "Title");
            double watchingWidth = status.ActualWidth;
            double titleWidth = title.ActualWidth;

            fixture.SetSessionPaused(true);
            fixture.Layout();

            TextBlock label = Assert.Single(grid.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Classes.Contains("downloads-status-text"));
            Assert.Equal(Assert.Single(fixture.Window.VisibleThreads).Status, label.Text);
            Assert.Equal(tableWidth, grid.Bounds.Width);
            Assert.True(status.ActualWidth > watchingWidth);
            Assert.InRange(status.ActualWidth, 133, 260);
            Assert.InRange(titleWidth - title.ActualWidth, status.ActualWidth - watchingWidth - 1,
                status.ActualWidth - watchingWidth + 1);
            Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
            Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
            return Task.CompletedTask;
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);

    [Theory]
    [InlineData("de", 1380)]
    [InlineData("en", 1920)]
    public void RestoredPausedRowsFitBeforeTheFirstDockResize(string language, double width) =>
        DownloadWindowFixture.Run(fixture =>
        {
            BooruReviewTestPlatform.Resize(fixture.Window, width);
            fixture.SetSessionPaused(true);
            fixture.ShowThreads([ThreadStatusPresenterTests.Entry(1)]);
            fixture.Layout();
            var label = Assert.Single(fixture.Threads.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Classes.Contains("downloads-status-text"));
            Assert.Contains(Texts.T("work.paused"), label.Text);
            Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            DataGrid grid = fixture.Threads;
            var transfer = grid.Columns.Single(c => c.SortMemberPath == "Completion");
            var status = grid.Columns.Single(c => c.SortMemberPath == "Status");
            double fullMinimum = status.MinWidth;
            grid.Width = 780;
            fixture.Layout();
            var cell = Assert.IsAssignableFrom<Control>(transfer.GetCellContent(Assert.Single(fixture.Window.VisibleThreads)));
            Assert.InRange(cell.TranslatePoint(new Point(cell.Bounds.Width, 0), grid)!.Value.X, 1, grid.Bounds.Width);
            grid.ClearValue(Control.WidthProperty);
            fixture.Layout();
            Assert.Equal(fullMinimum, status.MinWidth);
            return Task.CompletedTask;
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()), language: language);

    [Fact]
    public void TheThreeNumericHeadingsShareTheRightEdgeOfTheirValues() => WithTransferRow((grid, row) =>
    {
        foreach (string sort in new[] { "Completion", "Queued", "Active" })
        {
            DataGridColumn column = grid.Columns.Single(column => column.SortMemberPath == sort);
            DataGridColumnHeader header = Assert.Single(grid.GetVisualDescendants().OfType<DataGridColumnHeader>(),
                candidate => Equals(candidate.Content, column.Header));
            TextBlock heading = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(),
                text => Equals(text.Text, column.Header));
            Assert.Equal(TextAlignment.Right, heading.TextAlignment);
            Assert.All(heading.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
            Control cell = Assert.IsAssignableFrom<Control>(column.GetCellContent(row.DataContext!));
            TextBlock value = cell as TextBlock
                ?? cell.GetVisualDescendants().OfType<TextBlock>().Last(text => text.Classes.Contains("tnum"));
            double valueRight = value.TranslatePoint(new Point(value.Bounds.Width, 0), grid)!.Value.X;
            double headingRight = heading.TranslatePoint(new Point(heading.Bounds.Width, 0), grid)!.Value.X;
            Assert.InRange(headingRight, valueRight - 1, valueRight + 1);
            Assert.InRange(valueRight, 0, grid.Bounds.Width);
        }
    });

    [Fact]
    public void TheTransferCountsAndOtherNumbersSitOnTheRowCentreAboveTheBar() => WithTransferRow((grid, row) =>
    {
        foreach (string sort in new[] { "Completion", "Queued", "Active" })
        {
            DataGridColumn column = grid.Columns.Single(column => column.SortMemberPath == sort);
            Control cell = Assert.IsAssignableFrom<Control>(column.GetCellContent(row.DataContext!));
            TextBlock[] numbers = cell is TextBlock value ? [value]
                : cell.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("tnum")).ToArray();
            Assert.Equal(sort == "Completion" ? 3 : 1, numbers.Length);
            foreach (TextBlock number in numbers)
            {
                Assert.Contains("tnum", number.Classes);
                double centre = number.TranslatePoint(new Point(0, number.Bounds.Height / 2), row)!.Value.Y;
                Assert.InRange(centre, row.Bounds.Height / 2 - 1, row.Bounds.Height / 2 + 1);
            }
            if (sort == "Completion")
            {
                DownloadTransferBar bar = Assert.Single(cell.GetVisualDescendants().OfType<DownloadTransferBar>());
                double barTop = bar.TranslatePoint(default, row)!.Value.Y;
                double numbersBottom = numbers[0].TranslatePoint(new Point(0, numbers[0].Bounds.Height), row)!.Value.Y;
                Assert.InRange(barTop - numbersBottom, 1, 3);
                Assert.Equal(3, bar.Bounds.Height);
                var (track, _) = DownloadTransferBar.Rectangles(bar.Bounds.Size, 1, 2);
                Point barRight = bar.TranslatePoint(track.BottomRight, grid)!.Value;
                Point countRight = numbers[^1].TranslatePoint(new Point(numbers[^1].Bounds.Width, 0), grid)!.Value;
                Assert.InRange(barRight.X - countRight.X, -1, 1);
                var tableCell = bar.GetVisualAncestors().OfType<DataGridCell>().First();
                Rect band = new(bar.TranslatePoint(default, tableCell)!.Value, bar.Bounds.Size);
                Assert.InRange(band.Left, 11, 13);
                Assert.InRange(tableCell.Bounds.Width - band.Right, 11, 13);
            }
        }
    });

    private static void WithTransferRow(Action<DataGrid, DataGridRow> check) =>
        DownloadWindowFixture.Run(fixture =>
        {
            BooruReviewTestPlatform.Resize(fixture.Window, 1920);
            fixture.ShowThreads([ThreadStatusPresenterTests.Entry(3)]);
            var row = Assert.Single(fixture.Threads.GetVisualDescendants().OfType<DataGridRow>(),
                candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, fixture.Window.VisibleThreads.Single()));
            check(fixture.Threads, row);
            return Task.CompletedTask;
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    [Fact]
    public void QueuedAndActiveCellsKeepTheirValuesThroughSelectionAndHorizontalScrolling() =>
        DownloadWindowFixture.Run(fixture =>
        {
            DataGrid grid = fixture.Threads;
            fixture.Window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
            BooruReviewTestPlatform.Resize(fixture.Window, 1380);
            var other = DownloadWindowFixture.Thread(2);
            var waiting = ThreadStatusPresenterTests.Entry(4);
            fixture.ShowThreads([ThreadStatusPresenterTests.Entry(3), waiting with
            {
                WatchId = other.WatchId,
                Snapshot = waiting.Snapshot with { Id = other.Snapshot.Id, Url = other.Snapshot.Url }
            }]);
            var rows = fixture.Window.VisibleThreads.ToArray();
            Assert.Equal(2, rows.Length);
            var columns = new[] { "Queued", "Active" }.Select(key => grid.Columns.Single(column => column.SortMemberPath == key)).ToArray();
            AssertCells();

            BooruReviewTestPlatform.Resize(fixture.Window, 960);
            fixture.Layout();
            foreach (var row in rows)
            {
                grid.ScrollIntoView(row, grid.Columns[0]);
                grid.SelectedItem = row;
                fixture.Layout();
                grid.ScrollIntoView(row, columns[^1]);
                fixture.Layout();
                AssertCells();
            }
            grid.SelectedItem = null;
            fixture.Layout();
            AssertCells();
            return Task.CompletedTask;

            void AssertCells()
            {
                foreach (var row in rows)
                {
                    string?[] values = columns.Select(column =>
                        Assert.IsType<TextBlock>(column.GetCellContent(row)).Text).ToArray();
                    Assert.All(values, value => Assert.False(string.IsNullOrEmpty(value)));
                    Assert.Equal(new[] { row.QueuedDisplay, row.ActiveDisplay }, values);
                }
            }
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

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
