using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class MediaPagePanelLayoutTests
{
    [Fact]
    public void WidePanelTracksThePageAndRemembersEachWorkView() => MediaTileEnterTests.Run(fixture =>
    {
        MediaPage page = fixture.Page;
        Window window = Assert.IsType<Window>(TopLevel.GetTopLevel(page));
        page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
        fixture.Grid.SelectedIndex = 0;
        Check(1400, false);
        Check(1599, false);
        Check(1600, true);
        Check(1568, true);
        Check(1567, false);
        Check(1600, true);
        page.TogglePanelByShortcut();
        Check(1600, false);
        MediaPageLayout saved = MediaPageLayout.Parse(page.PageLayout.Format(), false);
        Assert.True(saved.PanelClosedWide.Advanced);
        Assert.False(saved.Panel);
        page.RestoreLayout(saved);
        page.ApplyWorkView(WorkView.Simple, viewChanged: true);
        Check(1600, true);
        page.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        Check(1600, false);
        Assert.True(page.ApplyLayoutChoice(MediaLayoutMenu.PanelId, save: false));
        Assert.False(page.PageLayout.PanelClosedWide.Advanced);
        Assert.False(page.PageLayout.Panel);
        Check(1600, true);
        Assert.True(page.ApplyLayoutChoice(MediaLayoutMenu.PanelPlacementBottomId, save: false));
        Check(1600, false);
        Assert.True(page.ApplyLayoutChoice(MediaLayoutMenu.PanelPlacementAutoId, save: false));
        Check(1600, true);
        page.TogglePanelByShortcut();
        Assert.True(page.ApplyLayoutChoice(MediaLayoutMenu.ResetId, save: false));
        Assert.False(page.PageLayout.PanelClosedWide.Advanced);
        Check(1600, true);

        void Check(int width, bool visible)
        {
            page.Width = width;
            ContextGestures.Settle(window);
            Assert.Equal(width, page.Bounds.Width);
            Assert.Equal(visible, page.IsPanelShown);
            Assert.Equal(visible, page.PanelToggleButton.IsChecked);
            Assert.Equal(0, fixture.Grid.SelectedIndex);
        }
    }, showWindow: true);

    [Theory]
    [InlineData(1380, 455)]
    [InlineData(1920, 634)]
    [InlineData(2560, 680)]
    public void AutomaticPanelWidthAllowsALegacyOrExplicitManualWidth(double pageWidth, int expected)
    {
        Assert.Equal(expected, MediaPageLayout.Parse(null, false).PanelWidthAt(pageWidth, 33));
        Assert.Equal(522, MediaPageLayout.Parse("pwidth=522", false).PanelWidthAt(pageWidth, 33));
        Assert.Equal(expected, MediaPageLayout.Parse("pwidth=360", false).PanelWidthAt(pageWidth, 33));
        MediaPageLayout dragged = MediaPageLayout.Parse("pmanual=1", false);
        Assert.Equal(360, dragged.PanelWidthAt(pageWidth, 33));
        Assert.Equal(dragged, MediaPageLayout.Parse(dragged.Format(), false));
    }

    [Fact]
    public void PanelToggleStaysInTheToolbarWhenThePreviewCannotFit()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        MediaTileEnterTests.Run(fixture =>
        {
            MediaPage page = fixture.Page;
            page.PanelMinimumPageWidthSource = () => 1000;

            void Layout(double width)
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    page.InvalidateMeasure();
                    page.Measure(new Size(width, 800));
                    page.Arrange(new Rect(0, 0, width, 800));
                    BooruComponentDispatcher.DrainJobs();
                }
            }

            page.ApplyLayout(page.PageLayout with { Panel = true }, save: false);
            Layout(900);
            Assert.True(page.PageLayout.Panel);
            Assert.True(page.PanelToggleButton.IsVisible);
            Layout(1300);
            Assert.True(page.PanelToggleButton.IsVisible);

            page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
            Layout(900);
            Assert.False(page.PageLayout.Panel);
            Assert.True(page.PanelToggleButton.IsVisible);
            Layout(1300);
            Assert.True(page.PanelToggleButton.IsVisible);
        });
    }

    [Theory]
    [InlineData(920, 600, true)]
    [InlineData(1100, 780, false)]
    [InlineData(1440, 1000, true)]
    public void SidebarAndDividerFillHostIndependentlyOfGridHeader(int width, int height, bool right)
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        MediaTileEnterTests.Run(fixture =>
        {
            MediaPage page = fixture.Page;
            MediaPanelSide side = right ? MediaPanelSide.Right : MediaPanelSide.Left;
            page.Resources["Workspace.Size.Control"] = 32d;
            page.PanelMinimumPageWidthSource = () => Config.MediaPanelMinimumPageWidthMinimum;
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = side }, save: false);
            Grid host = page.GetLogicalDescendants().OfType<Grid>().Single(control => control.Name == "MediaContentRow");
            ReaderMediaSidebar panel = null!;
            Border surface = page.GetLogicalDescendants().OfType<Border>().Single(control => control.Name == "MediaGridSurface");

            StackPanel pageHeader = Assert.Single(host.Children.OfType<StackPanel>(), child => child.Name == "MediaPageHeader");

            void CheckHeaderBounds()
            {
                Assert.Equal(0, Grid.GetRow(pageHeader));
                Assert.Equal(Grid.GetColumn(surface), Grid.GetColumn(pageHeader));
                Assert.True(pageHeader.IsVisible && pageHeader.Bounds.Width > 0 && pageHeader.Bounds.Height > 0);
                Assert.Equal(surface.Bounds.X - surface.Margin.Left + pageHeader.Margin.Left, pageHeader.Bounds.X, 0.5);
                Assert.Equal(surface.Bounds.Right + surface.Margin.Right - pageHeader.Margin.Right, pageHeader.Bounds.Right, 0.5);
            }

            void Layout(int availableHeight)
            {
                // SizeChanged queues responsive columns for the next layout pass.
                for (int pass = 0; pass < 3; pass++)
                {
                    foreach (Layoutable child in page.GetVisualDescendants().OfType<Layoutable>().Reverse()) child.InvalidateMeasure();
                    page.InvalidateMeasure();
                    page.Measure(new Size(width, availableHeight));
                    page.Arrange(new Rect(0, 0, width, availableHeight));
                    BooruComponentDispatcher.DrainJobs();
                }
                Assert.True(page.IsPanelShown);
                panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                Assert.IsType<MediaCompactHeader>(panel.HeaderRow);
                double bottomInset = MeowChan.Desktop.Theming.DesignTokenRuntime.Current(page.ActualThemeVariant).Layout.PageInset.Bottom;
                Assert.Equal(host.Bounds.Height - WorkspacePageGrid.TopInset - bottomInset, panel.Bounds.Height);
                Assert.Equal(0, pageHeader.Bounds.Top);
                Assert.Equal(WorkspacePageGrid.TopInset, panel.Bounds.Top);
                Assert.Equal(host.Bounds.Height, page.PanelHandle.Bounds.Height);
                Assert.Equal(2, Grid.GetRowSpan(panel));
                Assert.Equal(2, Grid.GetRowSpan(page.PanelHandle));
                Assert.Equal(1, Grid.GetRow(surface));
                CheckHeaderBounds();
                if (right) Assert.True(pageHeader.Bounds.Right <= page.PanelHandle.Bounds.X);
                else Assert.True(pageHeader.Bounds.X >= page.PanelHandle.Bounds.Right);
                Assert.NotEqual(Grid.GetColumn(surface), Grid.GetColumn(panel));
                Assert.Equal(default, panel.BorderThickness);
                Assert.Equal(default, panel.Padding);
                Assert.Equal(WorkspacePageGrid.TopInset, panel.Margin.Top);
                Assert.Equal(bottomInset, panel.Margin.Bottom);
                var header = Assert.IsType<MediaCompactHeader>(panel.HeaderRow);
                bool singleRow = header.Bounds.Width >= 504;
                Assert.Equal(singleRow ? 40 : 48, header.Bounds.Height);
                Assert.Equal(singleRow ? 40 : WorkspacePageGrid.RowHeight, header.RowDefinitions[0].ActualHeight);
                Assert.Equal(singleRow ? 0 : DockStageMetrics.HeaderHeight - WorkspacePageGrid.RowHeight, header.RowDefinitions[1].ActualHeight);
                double headerTop = header.TranslatePoint(default, panel)!.Value.Y;
                Assert.Equal(0, headerTop);
                Assert.Equal(headerTop, panel.Card.TranslatePoint(default, panel)!.Value.Y);
                Assert.True(panel.Card.Bounds.Height > 0);
                Assert.False(panel.Details.IsEffectivelyVisible);
                Control last = Assert.IsType<MediaStagePostSection>(page.PostDock);
                Assert.Equal(panel.Bounds.Height, last.TranslatePoint(default, panel)!.Value.Y + last.Bounds.Height, 0.5);
            }
            Layout(height);
            double firstFrame = panel.Frame.Bounds.Height;
            Layout(height + 200);
            double expandedFrame = panel.Frame.Bounds.Height;
            Assert.True(expandedFrame >= firstFrame);
            Assert.Equal(page.PostDock!.Bounds.Height, expandedFrame, 1);

            // Expanding chrome in the neighbouring column must not add any inset or cap to the sidebar.
            Control filters = (Control)typeof(MediaPage).GetField("_filterSurface", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            filters.IsVisible = true;
            Layout(height + 200);
            Assert.True(panel.Frame.Bounds.Height > 0);

            page.ApplyLayout(page.PageLayout with { PanelWidth = Config.MediaPanelWidthMinimum }, save: false);
            panel.Describe("No. 123", "media.png", "10 MiB", canOpen: true, threadPosition: new(1234567890, 1234567891, false));
            ReaderMediaSidebarLayoutTests.Layout(page, new Size(width, height));
            Control header = SidePanelDesignTests.ById<MediaCompactHeader>(panel, "ReaderMediaSidebarHeaderRow");
            Assert.Equal(48, header.Bounds.Height);
            Assert.Equal(new Point(12, 0), header.TranslatePoint(default, panel)!.Value);
            Assert.True(header.IsVisualAncestorOf(panel.Close));
            Assert.Equal(28, panel.Close.Bounds.Width);
            Assert.Equal("media.png", ToolTip.GetTip(panel.Title));

            page.ApplyLayout(page.PageLayout with { Panel = false }, save: false);
            ReaderMediaSidebarLayoutTests.Layout(page, new Size(width, height));
            Assert.False(panel.IsVisible);
            CheckHeaderBounds();
            Assert.Equal(host.Bounds.Width, surface.Bounds.Width + surface.Margin.Left + surface.Margin.Right);
        });
    }

    [Fact]
    public void NarrowFocusModeCollapsesEmptyBottomPanelUntilSelectionAndRestoresFullGridHeight()
    {
        using IDisposable platform = AvaloniaTestPlatform.EnterSkia();
        MediaTileEnterTests.Run(fixture =>
        {
            using DockLayoutCycleProbe cycles = new();
            MediaPage page = fixture.Page;
            page.PanelMinimumPageWidthSource = () => 1000;
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right }, save: false);
            Border surface = page.GetLogicalDescendants().OfType<Border>().Single(control => control.Name == "MediaGridSurface");

            void Layout(int width, int height)
            {
                for (int pass = 0; pass < 4; pass++)
                {
                    foreach (Layoutable child in page.GetVisualDescendants().OfType<Layoutable>().Reverse())
                        child.InvalidateMeasure();
                    page.InvalidateMeasure();
                    page.Measure(new Size(width, height));
                    page.Arrange(new Rect(0, 0, width, height));
                    BooruComponentDispatcher.DrainJobs();
                }
                cycles.AssertNoCycles($"Media focus at {width}×{height}");
            }

            // Wide focus mode without selection keeps the side panel visible at full height.
            page.ClearSelection();
            page.SetFocusMode(true);
            Assert.True(page.IsFocusMode);
            Layout(1380, 850);
            Assert.True(page.IsPanelShown);
            Assert.False(page.IsPanelAtBottom);

            // Narrow focus mode (760×500) without selection collapses the empty bottom panel so the grid keeps the full height.
            Layout(760, 500);
            Assert.False(page.IsPanelShown);
            Assert.False(page.IsPanelAtBottom);
            Assert.False(page.PanelHandle.IsVisible);
            Assert.True(page.Panel is null or { IsVisible: false });
            double fullFocusGridHeight = surface.Bounds.Height;
            Assert.True(fullFocusGridHeight >= 400, $"Expected full grid height in narrow focus mode, got {fullFocusGridHeight}.");

            // Selecting a tile in narrow focus mode opens the bottom media panel within the 500 DIP viewport without clipping.
            fixture.Grid.SelectedIndex = 0;
            Layout(760, 500);
            Assert.True(page.IsPanelShown);
            Assert.True(page.IsPanelAtBottom);
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            Assert.True(panel.IsVisible);
            double panelBottom = panel.TranslatePoint(new Point(0, panel.Bounds.Height), page)!.Value.Y;
            Assert.True(panelBottom <= 500 + 1, $"Bottom media panel overflowed 500 DIP viewport (bottom={panelBottom}).");
            Assert.True(surface.Bounds.Height >= MediaPage.FocusBottomContentMinimumHeight - 1,
                $"Grid height below focus minimum: {surface.Bounds.Height}.");

            // Clearing the selection in narrow focus mode collapses the empty panel again and restores full grid height.
            page.ClearSelection();
            Layout(760, 500);
            Assert.False(page.IsPanelShown);
            Assert.False(page.IsPanelAtBottom);
            Assert.False(panel.IsVisible);
            Assert.InRange(surface.Bounds.Height, fullFocusGridHeight - 1, fullFocusGridHeight + 1);

            page.SetFocusMode(false);
            Layout(1380, 850);
            Assert.False(page.IsFocusMode);
            Assert.True(page.IsPanelShown);
            Assert.False(page.IsPanelAtBottom);
        });
    }
}
