using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Effects;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockStageDesignTests
{
    [Theory]
    [InlineData(320, 900, 600)]
    [InlineData(360, 600, 900)]
    [InlineData(420, 600, 900)]
    public void TheDockFillsAnAxisAndKeepsInfoAtThePictureCorner(int width, int sourceWidth, int sourceHeight) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using RenderTargetBitmap bitmap = new(new PixelSize(sourceWidth, sourceHeight));
            ReaderMediaSidebar stage = InspectorStagePicture.Create("TestStage", docked: true);
            stage.Describe("", "image.png", "", canOpen: true, mediumKey: "image");
            stage.ShowPicture(bitmap, _ => { }, playable: false, 120, 120, mediumKey: "image");
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, 420));

            Rect frame = BoundsIn(stage.Frame, stage);
            Rect picture = BoundsIn(stage.Picture, stage);
            Rect info = BoundsIn(stage.InfoToggle, stage);
            Assert.Equal(default, stage.BorderThickness);
            Assert.Equal(default, stage.Padding);
            Assert.Equal(frame.Center.X, picture.Center.X, 0);
            Assert.Equal(frame.Center.Y, picture.Center.Y, 0);
            Assert.Equal((double)sourceWidth / sourceHeight, picture.Width / picture.Height, 2);
            Assert.True(Math.Abs(frame.Width - picture.Width) <= 1 || Math.Abs(frame.Height - picture.Height) <= 1);
            Assert.Equal(new Size(28, 28), info.Size);
            Assert.Equal(8, picture.Right - info.Right, tolerance: 1);
            if (width == 320) // Landscape leaves room above the fitted picture.
            {
                Assert.True(info.Top >= frame.Top);
                Assert.Equal(8, picture.Top - info.Bottom, tolerance: 1);
            }
            else Assert.Equal(8, info.Top - picture.Top, tolerance: 1);
            Assert.True(stage.InfoToggle.IsTabStop);
            stage.ReleasePicture();
        });

    [Fact]
    public void LongTitleAndOriginLeaveTheDetailHeadButtonsInTheirSlots() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            ReaderMediaSidebar stage = new();
            stage.AttachMediaPostDock((picture, _, _, _) => new MediaPostDock(picture, new MediaPostRepliesView(includeOpening: true)));
            string title = new string('M', 130) + ".png";
            string origin = "/wg/ · " + new string('w', 140);
            stage.Describe("", title, "240 MiB", canOpen: true);
            stage.DescribeMediaHeader(origin);
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(320, 560));
            MediaCompactHeader header = Assert.IsType<MediaCompactHeader>(stage.HeaderRow);

            Assert.Equal(48, header.Bounds.Height);
            Assert.Equal(title, ToolTip.GetTip(stage.Title));
            Assert.Equal(origin, ToolTip.GetTip(header.Meta));
            Assert.True(Assert.Single(stage.Title.TextLayout.TextLines).HasCollapsed);
            Assert.True(Assert.Single(header.Meta.TextLayout.TextLines).HasCollapsed);
            Assert.True(BoundsIn(stage.Title, header).Bottom <= BoundsIn(header.Meta, header).Top);
            Assert.Equal(4, stage.Bounds.Width - BoundsIn(stage.Close, stage).Right, 0);
            Assert.Equal(new Size(28, 28), stage.Close.Bounds.Size);
            Assert.False(header.IsVisualAncestorOf(stage.InfoToggle));
            Assert.False(header.IsVisualAncestorOf(stage.FavoriteButton));
        });

    [Theory]
    [InlineData("FavoritesStage")]
    [InlineData("FilenameSearchStage")]
    public void DialogStageGetsTwoSharesAndAnUnframedPicture(string name) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            InspectorMediaGrid results = new();
            using DialogMediaStage stage = new(name, results, new ThumbnailDecodeGate(1), new(), "archive");
            Grid host = new() { RowDefinitions = new("0,*") };
            Grid.SetRow(results, 1);
            host.Children.Add(results);
            stage.HostAbove(host, 0, stageWeight: 2);
            Assert.Equal(new GridLength(0), host.RowDefinitions[0].Height);
            stage.IsVisible = true;
            ReaderMediaSidebarLayoutTests.Layout(host, new Size(600, 480));

            Assert.Equal(320, stage.Bounds.Height, 0);
            var picture = Assert.IsType<ReaderMediaSidebar>(stage.Children[0]);
            Assert.Equal(default, picture.BorderThickness);
            Assert.Equal(default, picture.Padding);
            Assert.Equal(280, picture.Bounds.Height, 0);
            stage.IsVisible = false;
            Assert.Equal(new GridLength(0), host.RowDefinitions[0].Height);
        });

    [Theory]
    [InlineData(320, 0.3)]
    [InlineData(479, 0.3)]
    [InlineData(480, 0.4)]
    public void DockBackdropIntensityChangesAtTheSmallStageBoundary(int width, double expected)
    {
        Assert.Equal(expected, DockViewerBackdrop.SmallStageOpacity(0.4, width, 480, 0.75), 6);
        Assert.Equal(Config.ViewerBackdropModeSolid, new Config().ViewerBackdropMode);
        Assert.Equal(Config.GalleryBackgroundTheme, new Config().GalleryBackground);
        Assert.Equal(ViewerBackdropSuppression.HighContrast, ViewerBackdropPolicy.Evaluate(
            new(Config.ViewerBackdropModeBlurredMedia, 40, true),
            EffectsEnvironmentSnapshot.Normal with { HighContrast = true }, isLightTheme: false, mediaEligible: true).Suppression);
        Assert.Equal(new Size(288, 388), GalleryViewer.InsetPictureSize(new Size(320, 420), 16));
    }

    [Fact]
    public void DockBackdropKeepsOnlyTheSettledBitmapAndClearsImmediatelyForPrivacy() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap source = new(new PixelSize(32, 24));
            Panel surface = new();
            Window window = new() { Content = surface, Width = 360, Height = 420 };
            bool privacy = false;
            DockViewerBackdrop backdrop = new(surface, () => privacy);
            var cache = ViewerBlurredBackdropCache.Shared;
            string first = Guid.NewGuid().ToString();
            string selected = Guid.NewGuid().ToString();
            try
            {
                window.Show();
                window.UpdateLayout();
                backdrop.Present(first, source, first);
                Assert.Empty(surface.Children);
                backdrop.Configure(new(Config.ViewerBackdropModeBlurredMedia, 40, false));
                backdrop.Present(selected, source, selected);
                Assert.Empty(surface.Children);

                BooruComponentDispatcher.WaitUntil(() => surface.Children.OfType<ViewerBackdropLayer>()
                    .Any(layer => layer.IsVisible), "the settled dock backdrop");
                ViewerBackdropLayer layer = Assert.Single(surface.Children.OfType<ViewerBackdropLayer>());
                Assert.False(cache.Contains(first));
                Assert.True(cache.Contains(selected));
                Assert.NotNull(layer.Picture.Source);
                Assert.Equal(0.3, layer.Opacity, 6);

                privacy = true;
                backdrop.Refresh();
                Assert.False(layer.IsVisible);
                Assert.Null(layer.Picture.Source);
            }
            finally { window.Close(); }
        });

    private static Rect BoundsIn(Control child, Control parent) =>
        new(child.TranslatePoint(default, parent)!.Value, child.Bounds.Size);
}
