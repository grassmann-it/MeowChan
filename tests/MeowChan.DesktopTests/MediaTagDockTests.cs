using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaTagDockTests
{
    [Theory]
    [InlineData(279, 89, false)]
    [InlineData(280, 87, false)]
    [InlineData(280, 88, true)]
    [InlineData(281, 89, true)]
    public void AutomaticDockFitsAtTheConfiguredInnerWidthAndFreeHeight(int width, int freeHeight, bool expected) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border picture = new();
            MediaStageBar bar = new("TagDockTest");
            MediaInfoSections sections = new();
            sections.Restore(true, MediaInfoSectionKind.None, automatic: true);
            MediaTagDock dock = new();
            MediaStageLayout stage = new(picture, bar, sections) { PictureAspect = () => 2, Obscured = false };
            bool? choice = null;
            stage.AttachTagDock(dock, () => new(), () => choice, () => true, _ => { });
            double outerWidth = width + 2 * Desktop.WorkspaceMetrics.SectionInset;
            double imageHeight = Math.Ceiling(outerWidth / 2);
            double header = dock.MeasureHeader(outerWidth);
            Size bounds = new(outerWidth, imageHeight + DockStageMetrics.BandHeight + header + freeHeight);
            stage.Measure(bounds);
            stage.Arrange(new Rect(bounds));
            Assert.Equal(expected, dock.Expanded);
            Assert.Equal(imageHeight, picture.Bounds.Height);
            Assert.True(bar.Bounds.Bottom <= dock.Bounds.Top);
            choice = false;
            stage.InvalidateMeasure();
            stage.Measure(bounds);
            Assert.False(dock.Expanded);
            stage.Protected = true;
            stage.Measure(bounds);
            Assert.False(dock.IsVisible);
            Assert.False(stage.CanOpenTagDock);
        });

    [Fact]
    public void ProfileAppliesDefaultsAndClampsTagDockLimits()
    {
        Assert.True(new Config().TagDock.FillFreeSpace);
        Config config = JsonSerializer.Deserialize<Config>("""{"TagDock":{"FillFreeSpace":false,"InlineWidth":180,"InlineHeight":999,"SuggestionRows":0,"ReplyLimit":80}}""")!;
        Assert.False(config.TagDock.FillFreeSpace);
        Assert.Equal(200, config.TagDock.InlineWidth);
        Assert.Equal(240, config.TagDock.InlineHeight);
        Assert.Equal(1, config.TagDock.SuggestionRows);
        Assert.Equal(40, config.TagDock.ReplyLimit);
    }
}
