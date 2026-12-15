using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ScreenshotFixGeometryTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(4, -1, 0)]
    [InlineData(5, 5, 126)]
    [InlineData(6, 5, 126)]
    [InlineData(0, 5, 0)]
    [InlineData(2, 5, 50.4)]
    public void TransferTrackShowsZeroPartialAndCompletedProgress(int done, int total, double fillWidth)
    {
        var (track, fill) = DownloadTransferBar.Rectangles(new Size(126, 3), done, total);
        Assert.Equal(new Rect(0, 0, 126, 3), track);
        Assert.Equal(fillWidth, fill.Width, 6);
        Assert.Equal(3, fill.Height);
    }

    [Theory]
    [InlineData("4chan", "s", "/s/ - s", "4chan · /s/")]
    [InlineData("4chan", "wg", "/wg/ — Wallpapers/General", "4chan · /wg/ — Wallpapers/General")]
    [InlineData("4chan", "wg", "Wallpapers/General", "4chan · /wg/ — Wallpapers/General")]
    [InlineData("4chan", "wg", null, "4chan · /wg/")]
    public void InfoSourceShowsTheBoardCodeOnce(string host, string board, string? title, string expected) =>
        Assert.Equal(expected, MainWindow.FormatBoardSource(host, board, title));

    [Fact]
    public void AStoredStackedShareCarriesOverToMediaAndPostsGetsItsOwnDefault()
    {
        Config config = System.Text.Json.JsonSerializer.Deserialize<Config>("""{"InspectorStageStackedPercent": 58}""")!;
        Assert.Equal(58, config.InspectorStagePercent(false, stacked: true));
        Assert.Equal(40, config.InspectorStagePercent(false, stacked: true, posts: true));
        config.SetInspectorStagePercent(false, 50, stacked: true, posts: true);
        Assert.Equal(50, config.Clone().InspectorStagePercent(false, stacked: true, posts: true));
        Assert.Equal(58, config.InspectorStagePercent(false, stacked: true));
    }

    [Theory]
    [InlineData(1380, 480)]
    [InlineData(1920, 1000)]
    public void PostsStageUsesTheDockWidthAndRespectsItsHeightLimit(double windowWidth, double dockWidth)
    {
        double width = ThreadPreviewRules.DefaultDockWidth(windowWidth);
        Assert.Equal(dockWidth, width);
        const double availableHeight = 840;
        double height = DockStageMetrics.PostsStageHeight(width, availableHeight, 58, 2);
        Rect stage = new(0, 0, width, height);
        Rect posts = new(0, stage.Bottom + DetailsDockRules.Grip, width, availableHeight - stage.Bottom - DetailsDockRules.Grip);
        Assert.Equal(width, stage.Width);
        Assert.True(posts.Top > stage.Bottom);
        Assert.True(height <= Math.Ceiling(availableHeight * .58) + DockStageMetrics.BandHeight);
        Assert.Equal(Math.Min(Math.Ceiling(width / 2), Math.Ceiling(availableHeight * .58)), height - DockStageMetrics.BandHeight);
    }

    [Theory]
    [InlineData(.63)]
    [InlineData(1.55)]
    public void DefaultDownloadsStageUsesTheWholeSideDockAndLeavesThreePostRows(double aspect)
    {
        const double bodyHeight = 600;
        double width = ThreadPreviewRules.DefaultDockWidth(1380);
        Assert.True(MainWindow.InspectorStageFits(false, width, bodyHeight));
        Assert.True(ThreadPreviewRules.StackPostsStage(false, width, bodyHeight));
        double stage = DockStageMetrics.PostsStageHeight(width, bodyHeight, new Config().InspectorStageStackedPercent, aspect);
        Rect picture = new(0, 0, width, stage - DockStageMetrics.BandHeight);
        Rect posts = new(0, stage + DetailsDockRules.Grip, width, bodyHeight - stage - DetailsDockRules.Grip);
        Assert.Equal(480, picture.Width);
        Assert.True(picture.Height > 0 && picture.Bottom < posts.Top);
        Assert.True(posts.Height >= DockStageMetrics.PostsVisibleMinimum);
    }

    [Theory]
    [InlineData(1380, 8, 5, 96)]
    [InlineData(1380, 40, 5, 200)]
    [InlineData(1380, 300, 5, 200)]
    [InlineData(1920, 8, 8, 96)]
    [InlineData(1920, 40, 8, 164)]
    [InlineData(1920, 300, 8, 200)]
    public void TagStripFillsTheAvailableColumnsAndPreservesSavedHeight(int windowWidth, int count, int columns, int height)
    {
        double contentWidth = windowWidth - 368;
        Assert.Equal(columns, MediaTagColumnsPanel.ColumnCount(contentWidth));
        Assert.Equal(height, MediaPage.TagStripHeight(contentWidth, count, 72, 200, null, 300, 24));
        Assert.Equal(173, MediaPage.TagStripHeight(contentWidth, count, 72, 200, 173, 300, 24));
    }

    [Fact]
    public void PublishedPictureRefreshesTheFavoriteAndRatingAfterTheOldPicture()
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ReaderMediaSidebar sidebar = new();
        sidebar.AttachStageBar("FixRoundStage");
        using RenderTargetBitmap first = new(new PixelSize(100, 100));
        using RenderTargetBitmap second = new(new PixelSize(100, 100));
        Window window = new() { Content = sidebar, Width = 600, Height = 580 };
        try
        {
            window.Show();
            sidebar.Describe("", "first.png", "", true, mediumKey: "first");
            sidebar.SetImageVerification(true);
            sidebar.ShowPicture(first, _ => { }, false, 100, 100, "first");
            sidebar.Describe("", "second.png", "", true, mediumKey: "second");
            sidebar.ConfigureFavorite(() => true, () => true, () => Task.CompletedTask);
            sidebar.ConfigureRating(() => true, () => 5, _ => Task.CompletedTask);
            Assert.True(sidebar.IsShowingStalePicture);
            Assert.False(sidebar.FavoriteButton.IsChecked);
            sidebar.ShowPicture(second, _ => { }, false, 100, 100, "second");
            Assert.True(sidebar.FavoriteButton.IsChecked);
            Assert.Equal(5, sidebar.DecisionRow.View.Rating);
        }
        finally { sidebar.ReleasePicture(); window.Close(); }
    });

    [Fact]
    public void GalleryScopeUsesTheCurrentSourceTitle()
    {
        Assert.Contains("Alpine dawn", MainWindow.GallerySourceScope(new ResourceId("4chan", "wg", "123"), "Alpine dawn"));
        Assert.Contains("/wg/", MainWindow.GallerySourceScope(new ResourceId("4chan", "wg", "123"), null));
        var folder = new ResourceId("meowchan-folder", "4749ff75638d47e18ad3839673105690", "4749ff75638d47e18ad3839673105690");
        Assert.Contains("Landscapes", MainWindow.GallerySourceScope(folder, "Landscapes"));
    }

    [Theory]
    [InlineData(true, "heart-filled")]
    [InlineData(false, "heart")]
    public void FavoriteMenuItemUsesTheSameHeartAsTheTile(bool isFavorite, string glyph)
        => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        foreach (MediaMenuSurface surface in Enum.GetValues<MediaMenuSurface>())
        {
            MediaMenuFacts facts = new(surface, null) { Favorite = isFavorite ? MediaMenuFavorite.On : MediaMenuFavorite.Off };
            MediaMenuSession session = new(surface, null, () => true);
            ContextMenu menu = MediaMenuBuilder.Build(session, MediaMenuComposition.Compose(facts),
                new Dictionary<MediaMenuAction, Func<Task>>(), action => action());
            MenuItem heart = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "favorites.toggle"));
            Assert.Equal(MenuItemToggleType.None, heart.ToggleType);
            Assert.Equal(glyph, MenuIcons.KeyOf(heart));
            CommandBindings.Refresh(heart);
            Assert.Equal(glyph, MenuIcons.KeyOf(heart));
        }
    });

    [Fact]
    public void HoverPreviewStaysInsideTheVisibleGrid()
    {
        Rect viewport = new(12, 168, 936, 400);
        Rect tile = new(12, 168, 140, 180);
        Rect preview = TileHoverPreview.Placement(tile, viewport, new Size(140, 180), 480)!.Value;
        Assert.True(viewport.Contains(preview));
        Assert.False(tile.Intersects(preview));
    }
}
