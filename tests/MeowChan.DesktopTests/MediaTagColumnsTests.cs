using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaTagColumnsTests
{
    [Theory]
    [InlineData("top", 240)]
    [InlineData("bottom", 160)]
    public void ExistingSideValueCarriesTheEdgeAndKeepsBothSizes(string edge, int height)
    {
        MediaPageLayout layout = MediaPageLayout.Parse($"side={edge};width=283;tagheight={height}", tagList: true);
        Assert.True(layout.TagListAtHorizontalEdge);
        Assert.Equal(283, layout.TagListWidth);
        Assert.Equal(height, layout.TagListFixedHeight);
        Assert.Equal(layout, MediaPageLayout.Parse(layout.Format(), tagList: true));
        Assert.Equal(Config.MediaTagListHeightDefault, MediaPageLayout.Parse("side=right;width=283", true).TagListHeight);
        Assert.Equal(Config.MediaTagListHeightMaximum, MediaPageLayout.Parse($"side={edge};tagheight=900", true).TagListFixedHeight);
        Assert.Equal(Config.MediaTagListHeightMinimum, MediaPageLayout.Parse($"side={edge};tagheight=10", true).TagListFixedHeight);

        string rowId = edge == "top" ? MediaLayoutMenu.SideTopId : MediaLayoutMenu.SideBottomId;
        Assert.True(Assert.Single(MediaLayoutMenu.Rows(layout).Rows, row => row.Id == rowId).Checked);
        Assert.Equal(layout, MediaLayoutMenu.Apply(rowId, layout with { TagListSide = MediaTagListSide.Left }));
        Assert.Equal(0d, MediaPanelColumns.ForSide(layout, 960, sidePanelShown: true).TagListWidth);
    }

    [Fact]
    public void TheDraftMergesWidthAndHeightIndependentlyFromSplitterChanges()
    {
        Config live = new() { MediaLayout = "side=top;width=286;tagheight=182" };
        Config draft = live.Clone();
        live.MediaLayout = "side=bottom;width=313;tagheight=224";
        draft.MediaLayout = "side=top;width=310;tagheight=182";
        live.CopySettingsFieldsFrom(draft);
        MediaPageLayout merged = MediaPageLayout.Parse(live.MediaLayout, true);
        Assert.Equal(MediaTagListSide.Bottom, merged.TagListSide);
        Assert.Equal(310, merged.TagListWidth);
        Assert.Equal(224, merged.TagListFixedHeight);
    }

    [Theory]
    [InlineData(true, MediaSidebarPlacement.Right)]
    [InlineData(false, MediaSidebarPlacement.Right)]
    [InlineData(true, MediaSidebarPlacement.Bottom)]
    [InlineData(false, MediaSidebarPlacement.Bottom)]
    [InlineData(true, MediaSidebarPlacement.Top)]
    public void TheStripUsesThePageWidthAndKeepsTheMediaPanelMounted(bool atTop, MediaSidebarPlacement placement) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPage page = new(_ => throw new InvalidOperationException("The fixture uses a synthetic index."))
            {
                IsAvailable = true,
                PanelMinimumPageWidthSource = () => Config.MediaPanelMinimumPageWidthMinimum,
                TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
            };
            Window window = new() { Content = page, Width = 960, Height = 920 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                page.ApplyLayout(page.PageLayout with { TagList = true, Panel = true }, save: false);
                page.ShowSnapshotForTests(new MediaLibrarySnapshot([MediaTagCountsTests.Entry(1)], [], [], complete: true));
                ContextGestures.Settle(window);
                page.SelectFirstShownMedium();
                ContextGestures.Settle(window);
                page.ApplyPanelPlacement(placement, save: false);
                string target = atTop ? MediaLayoutMenu.SideTopId : MediaLayoutMenu.SideBottomId;
                Assert.True(page.ReadMediaView().Find(target)?.Enabled);
                Assert.True(page.ApplyLayoutChoice(target, save: false));
                Assert.True(page.ReadMediaView().Find(target)?.Checked);
                ContextGestures.Settle(window);

                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                Visual? host = panel.GetVisualParent();
                Assert.True(panel.IsEffectivelyVisible);
                Rect In(Control control) => new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
                Rect tags = In(page.TagSidebar), grid = In(page.Grid), media = In(panel), grip = In(page.TagListHandle);
                Assert.Equal(page.Bounds.Width - 2 * MediaPage.SidebarMargin, tags.Width, 0.5);
                var (chrome, width, inset) = page.TagSidebar.HorizontalExtent(tags.Width);
                Assert.InRange(Math.Abs(tags.Height - MediaPage.TagStripHeight(width, page.TagSidebar.Items.Count, chrome,
                    Config.MediaTagListHeightDefault, null, Config.MediaTagListHeightMaximum, inset)), 0, 1);
                Rect head = In(page.TagSidebar.HeaderRow), list = In(page.TagSidebar.List);
                var close = page.TagSidebar.GetVisualDescendants().OfType<PanelCloseButton>().Single();
                Assert.Equal(head.Top, list.Top, 0.5);
                Assert.True(head.Right <= list.Left);
                Assert.True(list.Right <= In(close).Left);
                Assert.True(MediaTagColumnsPanel.ColumnCount(width) >= 2);
                Assert.True(atTop ? tags.Bottom <= grip.Top + .5 && grip.Bottom <= grid.Top + .5
                    : grid.Bottom <= grip.Top + .5 && grip.Bottom <= tags.Top + .5);
                Assert.True(placement switch
                {
                    MediaSidebarPlacement.Right => media.Left >= grid.Right - .5,
                    MediaSidebarPlacement.Top => media.Top >= grip.Bottom - .5,
                    _ => media.Top >= grid.Bottom - .5 && (atTop || media.Bottom <= grip.Top + .5)
                });

                Assert.True(page.ApplyLayoutChoice(MediaLayoutMenu.SideLeftId, save: false));
                ContextGestures.Settle(window);
                Assert.Same(panel, page.Panel);
                Assert.Same(host, panel.GetVisualParent());
                Assert.Equal(0, page.Grid.SelectedIndex);
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    [Fact]
    public void ColumnsReadDownAndKeepAViewportSizedSetOfContainersForFiveThousandTags() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaTagSidebar sidebar = new() { Top = () => 6000 };
            MediaTagCount[] tags = Enumerable.Range(1, 5000)
                .Select(index => new MediaTagCount(MediaTagGroup.Source, $"tag_{index:D4}", $"tag_{index:D4}", 1))
                .ToArray();
            sidebar.SetHorizontal(true);
            sidebar.SetCounts(new MediaTagCountResult([], tags, 1, 1, true, true), false);
            Window window = new() { Width = 1380, Height = 220, Content = sidebar };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                ListBox list = sidebar.List;
                Assert.IsType<MediaTagColumnsPanel>(list.ItemsPanelRoot);
                Assert.True(list.ItemCount >= 5000);
                Assert.InRange(list.GetRealizedContainers().Count(), 10, 250);

                Control At(int index) => Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
                Assert.Equal(At(0).Bounds.X, At(1).Bounds.X);
                Assert.InRange(At(1).Bounds.Y - At(0).Bounds.Y, MediaTagColumnsPanel.MinimumRowHeight, 35);
                int rows = Enumerable.Range(1, 20).First(index => At(index).Bounds.X > At(0).Bounds.X);
                Assert.Equal(At(0).Bounds.Y, At(rows).Bounds.Y);
                Assert.InRange(At(0).Bounds.Width, 180, 220);
                Assert.Equal(At(0).Bounds.Width, At(rows).Bounds.Width, 1);

                list.SelectedIndex = 0;
                ContextGestures.KeyStroke(At(0), Key.Down, PhysicalKey.ArrowDown);
                Assert.Equal(1, list.SelectedIndex);
                ContextGestures.KeyStroke(At(1), Key.Right, PhysicalKey.ArrowRight);
                Assert.Equal(rows + 1, list.SelectedIndex);
                ContextGestures.KeyStroke(At(rows + 1), Key.Left, PhysicalKey.ArrowLeft);
                Assert.Equal(1, list.SelectedIndex);

                list.SelectedIndex = 2;
                ContextGestures.KeyStroke(At(2), Key.Enter, PhysicalKey.Enter);
                Assert.Equal(3, list.ItemCount);
                ContextGestures.KeyStroke(At(2), Key.Enter, PhysicalKey.Enter);
                Assert.True(list.ItemCount >= 5000);

                ScrollViewer scroller = Assert.Single(list.GetVisualDescendants().OfType<ScrollViewer>());
                for (int step = 1; step <= 40; step++)
                {
                    scroller.Offset = new Vector(0, step / 40d * scroller.ScrollBarMaximum.Y);
                    ContextGestures.Settle(window);
                    Assert.InRange(list.GetRealizedContainers().Count(), 10, 250);
                }
                Assert.Null(list.ContainerFromIndex(0));
                list.ScrollIntoView(list.ItemCount - 1);
                Assert.NotNull(list.ContainerFromIndex(list.ItemCount - 1));

                list.SelectedIndex = 1;
                list.ScrollIntoView(1);
                Assert.NotNull(list.ContainerFromIndex(1));
                sidebar.SetHorizontal(false);
                ContextGestures.Settle(window);
                Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
                Assert.Equal(1, list.SelectedIndex);
            }
            finally { window.Close(); }
        });
}
