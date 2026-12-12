using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockStageMetricsTests
{
    [Theory]
    [InlineData(960, 700, 152)]
    [InlineData(1380, 860, 232)]
    [InlineData(1920, 1040, 292)]
    [InlineData(2560, 1400, 292)]
    public void HorizontalDockKeepsAllColumnsAndTheActionBandInside(int width, int height, int body) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            foreach (bool top in new[] { false, true })
            foreach (double aspect in new[] { 0.67, 1.65 })
            {
                var (stage, picture, bar) = MakeStage(aspect);
                stage.Height = body;
                stage.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                Grid window = new() { Children = { stage } };
                ReaderMediaSidebarLayoutTests.Layout(window, new Size(width, height));
                Assert.Equal(top ? 0 : height - body, stage.Bounds.Top);
                Assert.True(stage.Sections.Horizontal);
                Assert.True(picture.Bounds.Right < stage.Sections.Bounds.Left);
                Assert.True(new Rect(0, 0, width, body).Contains(bar.Bounds));
                Assert.Equal(DockStageMetrics.BandHeight, bar.Bounds.Height);
                Assert.Equal(stage.IsOverlay ? picture.Bounds.Left : stage.Sections.Bounds.Left, bar.Bounds.Left);
                Assert.All(stage.Sections.Children.Where(column => column.IsVisible), column =>
                {
                    Assert.True(column.Bounds.Width >= DockStageMetrics.InfoColumnMinimum);
                    Assert.True(new Rect(stage.Sections.Bounds.Size).Contains(column.Bounds));
                });
            }
        });

    [Theory]
    [InlineData(607, 96, false)]
    [InlineData(608, 95, false)]
    [InlineData(608, 96, true)]
    [InlineData(608, 199, true)]
    [InlineData(608, 200, true)]
    public void SideBySideSectionsStartAtTheWidthAndHeightThresholds(int width, int height, bool visible) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            var (stage, picture, _) = MakeStage(0.89);
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, height));
            Assert.Equal(visible, stage.Sections.Horizontal);
            Assert.Equal(visible, stage.Sections.IsVisible);
            Assert.Equal(visible ? height < 200 ? 320 : 160 : width, picture.Bounds.Width);
        });

    [Theory]
    [InlineData(.89, 225)]
    [InlineData(.90, 400)]
    [InlineData(null, 400)]
    public void AutomaticPictureWidthUsesTwoStepsAndAStoredWidthWins(double? aspect, double expected)
    {
        Assert.Equal(expected, DockStageMetrics.StagePictureWidth(1380, 300, aspect: aspect));
        Assert.Equal(560, DockStageMetrics.StagePictureWidth(1380, 300, 560, aspect));
        Assert.Equal(280, 608 - 8 - DockStageMetrics.StagePictureWidth(608, 600, 560, aspect));
    }

    [Fact]
    public void OldPreferencesAndTheTwoInfoTogglesAreIndependent() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Config old = JsonSerializer.Deserialize(
                """{"MediaSections":{"InfoVisible":false},"DownloadPostSections":{"InfoVisible":false}}""",
                ConfigJsonContext.Default.Config)!;
            var sidebar = new ReaderMediaSidebar();
            MediaSectionPreferences saved = old.MediaSections;
            sidebar.ConfigureStageSections(saved, updated => saved = updated);
            var stage = sidebar.PlaceStageSections(new Border(), new MediaStageBar("Info"), horizontalInfo: true);
            stage.Horizontal = true;
            stage.Obscured = false;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(1380, 292));
            Assert.True(stage.Sections.IsVisible);
            sidebar.ToggleInfoPanel();
            Assert.False(saved.InfoVisible);
            Assert.True(saved.HorizontalInfoHidden);
            stage.Horizontal = false;
            sidebar.ToggleInfoPanel();
            Assert.True(saved.InfoVisible);
            Assert.True(saved.HorizontalInfoHidden);

            var posts = new ReaderMediaSidebar();
            posts.ConfigureStageSections(old.DownloadPostSections);
            var postsStage = posts.PlaceStageSections(new Border(), new MediaStageBar("Posts"), horizontalInfo: false);
            postsStage.Horizontal = true;
            postsStage.Obscured = false;
            ReaderMediaSidebarLayoutTests.Layout(postsStage, new Size(1380, 292));
            Assert.False(postsStage.Sections.IsVisible);
        });

    private static (MediaStageLayout Stage, Border Picture, MediaStageBar Bar) MakeStage(double aspect)
    {
        Border picture = new();
        MediaStageBar bar = new("Info");
        MediaInfoSections sections = new(new MediaInfoSection(MediaInfoSectionKind.Tags, "media.sections.tags"),
            new MediaInfoSection(MediaInfoSectionKind.Post, "media.sections.post"),
            new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file"));
        foreach (var section in sections.Sections)
            section.Present(() => new Border { Height = 40 });
        MediaStageLayout stage = new(picture, bar, sections, horizontalInfo: true)
        {
            Horizontal = true, Obscured = false, PictureAspect = () => aspect
        };
        return (stage, picture, bar);
    }
}
