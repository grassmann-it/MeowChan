using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using static MeowChan.DesktopTests.ReaderMediaSidebarLayoutTests;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderSidebarAlignmentTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PostsAndSavedMediaUseTheSameTwoHeaderRows(bool largeReader, bool listShown)
    {
        using ReaderArchiveTestFixture archive = new();
        ArchivedThreadView thread = await archive.CaptureAsync(new("offline", "reader", "1"), "Header rows",
            [new("1", 0, PostFieldPresence.All, Html: "Test post")]);
        archive.Run(page =>
        {
            page.ArchiveThreadListHiddenPreference = !listShown;
            page.ReaderLargeThreadListShownPreference = listShown;
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { Sidebar = true, SidebarAlways = true });
            ReaderArchiveTestFixture.Load(page, thread);
            Control content = largeReader ? page.DetachReader() : page;
            Window window = new() { Content = content, Width = 1920, Height = 1000 };
            try
            {
                window.Show();
                foreach (MediaSidebarPlacement edge in new[]
                    { MediaSidebarPlacement.Left, MediaSidebarPlacement.Right, MediaSidebarPlacement.Top, MediaSidebarPlacement.Bottom })
                {
                    page.ApplyMediaSidebarPlacement(edge, save: false);
                    ContextGestures.Settle(window);
                    ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                    Assert.True(page.IsMediaSidebarShown);
                    sidebar.Describe("No. 1", "fixture.png", "", true);
                    sidebar.DescribeMediaHeader("/reader/ · No. 1");
                    foreach (string tab in new[] { "ArchivePostsTab", "ArchiveMediaTab" })
                    {
                        Find<TabControl>("ArchiveContentTabs").SelectedItem = Find<TabItem>(tab);
                        ContextGestures.Settle(window);
                        Rect head = In(Find<HeaderBar>("ReaderHeaderBar"));
                        Rect tools = In(Find<Grid>("ReaderToolbarRow"));
                        Rect body = In(Find<Border>("ArchiveReaderContent"));
                        Assert.Equal(WorkspaceMetrics.InputHeight, head.Height, 1.0);
                        Assert.Equal(WorkspaceMetrics.Space8, tools.Top - head.Bottom, 1.0);
                        Assert.Equal(WorkspaceMetrics.InputHeight, tools.Height, 1.0);
                        Assert.Equal(WorkspaceMetrics.Space8, body.Top - tools.Bottom, 1.0);
                        if (edge != MediaSidebarPlacement.Top)
                            Assert.Equal(largeReader ? 0 : WorkspaceMetrics.Space12, head.Top, 1.0);
                        if (edge is MediaSidebarPlacement.Left or MediaSidebarPlacement.Right)
                        {
                            Assert.Equal(head.Top, In(sidebar.HeaderRow).Top, 1.0);
                            // The dock title sits against its second line of file facts.
                            Assert.Equal(head.Bottom, In(sidebar.Title).Bottom, 1.0);
                            Assert.Equal(In(sidebar.HeaderRow).Center.Y, In(sidebar.Close).Center.Y, 1.0);
                        }
                        if (listShown)
                        {
                            Rect search = In(Find<Control>("ArchiveSearchText"));
                            Assert.Equal(head.Top, search.Top, 1.0);
                            Assert.Equal(head.Center.Y, search.Center.Y, 1.0);
                        }
                    }
                }
            }
            finally
            {
                if (largeReader) { window.Content = null; page.AttachReader(content); }
                window.Close();
            }

            T Find<T>(string name) where T : Control => Assert.IsAssignableFrom<T>(page.FindControl<Control>(name));
            Rect In(Control control) => new(control.TranslatePoint(default, content)!.Value, control.Bounds.Size);
        }, hosted: true);
    }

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
            Assert.Equal(Texts.T(sidebar.TitleKey), sidebar.Title.Text);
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
            Assert.False(header.Meta.IsEffectivelyVisible);
            Assert.Null(header.Meta.Text);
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
