using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using static MeowChan.DesktopTests.ReaderMediaSidebarLayoutTests;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderSidebarAlignmentTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullHeightSidebarKeepsTheStableHeaderAndPostsColumnIsolation(bool right) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Assert.Equal(48, ReaderMediaSidebar.HeaderLineHeight);
        Assert.Equal(8, ReaderMediaSidebar.HeaderTopInset);
        ArchivePage page = Page();
        Window window = new() { Width = 1440, Height = 720, Content = page };
        void LayoutAt(double height)
        {
            window.PlatformImpl!.Resize(new Size(1440, height), WindowResizeReason.User);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        try
        {
            window.Show();
            Grid pane = page.FindControl<Grid>("ArchiveReaderPane")!;
            Border posts = page.FindControl<Border>("ArchiveReaderContent")!;
            StackPanel postsHeader = Assert.Single(pane.Children.OfType<StackPanel>(), panel => panel.Name == "ReaderHeaderRows");
            var preferences = ReaderMediaPreferences.From(new Config
            {
                ReaderMediaSidebar = true,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                ReaderMediaSidebarWidth = Config.ReaderMediaSidebarWidthMinimum,
                ReaderMediaSidebarMinimumWidth = Config.ReaderMediaSidebarMinimumWidthMinimum
            });
            page.ApplyReaderMediaPreferences(preferences with { SidebarRight = right });
            LayoutAt(720);
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            Assert.IsType<MediaCompactHeader>(sidebar.HeaderRow);
            GridSplitter splitter = Assert.Single(pane.Children.OfType<GridSplitter>());
            Assert.True(page.IsMediaSidebarShown);
            Assert.Equal(right ? 2 : 0, Grid.GetColumn(sidebar));
            Assert.Equal(right ? 0 : 2, Grid.GetColumn(posts));
            Assert.Equal(Grid.GetColumn(posts), Grid.GetColumn(postsHeader));
            Assert.Equal(1, Grid.GetColumnSpan(postsHeader));
            Assert.Equal(1, Grid.GetColumn(splitter));
            BooruComponentDispatcher.WaitUntil(
                () => AutomationProperties.GetName(sidebar) == Texts.T("reader.sidebar.regionEmpty"),
                "the empty sidebar announcement");
            Assert.False(sidebar.PositionPill.IsVisible);
            Assert.Empty(sidebar.Title.Text!);
            // r93: the reader's sidebar is the shared stage: the 48 DIP stage header (file over location), the picture directly under it and
            // the 40 DIP stage bar; no compact two-line head, no info strip under the picture.
            Assert.Equal(DockStageMetrics.HeaderHeight, sidebar.HeaderRow.Bounds.Height);

            string file = new string('W', 250) + ".png";
            sidebar.Describe("No. 123", file, "", true, savedBytes: 100L * 1024 * 1024);
            sidebar.DescribeMediaHeader("/g/ · No. 123");
            LayoutAt(720);
            var header = Assert.IsType<MediaCompactHeader>(sidebar.HeaderRow);
            Assert.Equal(DockStageMetrics.HeaderHeight, header.Bounds.Height);
            Assert.Equal(file, sidebar.Title.Text);
            Assert.Equal("/g/ · No. 123", header.Meta.Text);
            Assert.False(sidebar.Details.IsEffectivelyVisible);
            MediaStageBar bar = Assert.IsType<MediaStageBar>(sidebar.StageBar);
            double cardTop = sidebar.Card.TranslatePoint(default, sidebar)!.Value.Y;
            Assert.Equal(DockStageMetrics.HeaderHeight, cardTop, 0.5);
            Assert.Equal(sidebar.Bounds.Height - MediaStageBar.Height40, bar.TranslatePoint(default, sidebar)!.Value.Y, 0.5);
            double frameHeight = sidebar.Frame.Bounds.Height;
            LayoutAt(900);
            Assert.Equal(DockStageMetrics.HeaderHeight, sidebar.HeaderRow.Bounds.Height);
            Assert.Equal(180, sidebar.Frame.Bounds.Height - frameHeight, 0.5);
            Assert.Equal(pane.Bounds.Height, sidebar.Bounds.Height);
        }
        finally { window.Close(); page.EndLifetime(); }
    });
}
