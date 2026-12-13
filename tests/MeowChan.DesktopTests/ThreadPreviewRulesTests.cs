using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

public sealed class ThreadPreviewRulesTests
{
    [Theory]
    [InlineData(960, 480)]
    [InlineData(1380, 480)]
    [InlineData(1650, 740)]
    [InlineData(1920, 1000)]
    public void DefaultWidthGrowsFromStandardToWide(double windowWidth, double expected) =>
        Assert.Equal(expected, ThreadPreviewRules.DefaultDockWidth(windowWidth));

    [Theory]
    [InlineData(ThreadPreviewPlacement.Auto, 0, true, "Right")]
    [InlineData(ThreadPreviewPlacement.Auto, 800, true, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Auto, 1119, true, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Auto, 1120, true, "Right")]
    [InlineData(ThreadPreviewPlacement.Right, 800, true, "Right")]
    [InlineData(ThreadPreviewPlacement.Bottom, 1920, true, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Bottom, 1920, false, "None")]
    public void PlacementFollowsThePreferenceWhenDetailsAreOpen(ThreadPreviewPlacement placement,
        double width, bool open, string slot) =>
        Assert.Equal(slot, ThreadPreviewRules.Resolve(placement, width, open).ToString());

    [Theory]
    [InlineData(420, false)]
    [InlineData(560, false)]
    [InlineData(688, false)]
    [InlineData(697.99, false)]
    [InlineData(698, true)]
    [InlineData(700, true)]
    [InlineData(1900, true)]
    public void PostsBesidePictureRequiresBothMinimumWidthsAndGrip(double width, bool beside) =>
        Assert.Equal(beside, ThreadPreviewRules.FitsBeside(width));

    [Theory]
    [InlineData(true, 1356, 202, 0.67, false)]
    [InlineData(true, 1896, 232, 1.50, false)]
    [InlineData(true, 1356, 300, 0.67, false)]
    [InlineData(true, 697, 600, 0.67, true)]
    [InlineData(true, 698, 267, 0.67, false)]
    [InlineData(true, 698, 268, 0.67, false)]
    [InlineData(true, 698, 600, 0.67, false)]
    [InlineData(true, 2536, 530, 1.50, false)]
    [InlineData(false, 1000, 900, 0.67, true)]
    [InlineData(false, 480, 700, 1.50, true)]
    [InlineData(false, 536, 425, 0.67, true)]
    [InlineData(false, 536, 425, 1.50, true)]
    [InlineData(false, 976, 605, 0.67, true)]
    [InlineData(false, 976, 605, 1.50, true)]
    public void TheStageLeavesThreePostRowsVisible(bool horizontal, double width, double body, double aspect, bool stacked)
    {
        Assert.Equal(stacked, ThreadPreviewRules.StackPostsStage(horizontal, width, body));
        if (stacked)
        {
            double stage = DockStageMetrics.PostsStageHeight(width, body, Config.InspectorStageStackedPercentDefault, aspect);
            Assert.True(stage > DockStageMetrics.BandHeight);
            Assert.True(body - stage - DetailsDockRules.Grip >= DockStageMetrics.PostsVisibleMinimum);
        }
        else
            Assert.True(body >= DockStageMetrics.PostsVisibleMinimum);
    }

    [Theory]
    [InlineData(420)]
    [InlineData(560)]
    [InlineData(792)]
    [InlineData(1080)]
    public void StackedDefaultReservesSeventyPercentForPictureBeforeAddingControls(int bodyHeight)
    {
        double weight = DockStageMetrics.StackedStageWeight(bodyHeight, new Config().InspectorStageStackedPercent);
        double stage = Math.Round((bodyHeight - DetailsDockRules.Grip) * weight / 100);
        Assert.InRange(DockStageMetrics.StageSlotHeight(stage), bodyHeight * 0.7, bodyHeight * 0.7 + 1);
    }

    [Fact]
    public void SideDefaultsAndStackedMinimumKeepThePictureReadableAfterDragging()
    {
        Assert.Equal(42, 100 - new Config().InspectorStageRightPercent);
        Assert.Equal(360, ThreadPreviewRules.SplitMediaMinimum);
        Assert.Equal(320, ThreadPreviewRules.SplitPostsMinimum);
        Assert.Equal(440, DockStageMetrics.StageSlotHeight(ThreadPreviewRules.MinimumStackedStage(800)));
    }

    [Fact]
    public void AutomaticPlacementUsesTheMediaHysteresisAndFixedPlacementWins()
    {
        const double nominal = ThreadPreviewRules.NarrowWidth;
        const double hysteresis = AdaptiveMediaDockRules.WidthHysteresis;
        Assert.Equal(ThreadPreviewSlot.Right, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Auto, nominal - hysteresis, true, true));
        Assert.Equal(ThreadPreviewSlot.Bottom, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Auto, nominal - hysteresis - 1, true, true));
        Assert.Equal(ThreadPreviewSlot.Bottom, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Auto, nominal + hysteresis - 1, true, false));
        Assert.Equal(ThreadPreviewSlot.Right, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Auto, nominal + hysteresis, true, false));
        Assert.Equal(ThreadPreviewSlot.Right, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Right, nominal - 200, true, false));
        Assert.Equal(ThreadPreviewSlot.Bottom, ThreadPreviewRules.Resolve(ThreadPreviewPlacement.Bottom, nominal + 200, true, true));
    }

    [Theory]
    [InlineData(InspectorSplitMode.Auto, 599, false)]
    [InlineData(InspectorSplitMode.Auto, 600, true)]
    [InlineData(InspectorSplitMode.On, 545, false)]
    [InlineData(InspectorSplitMode.On, 546, false)]
    [InlineData(InspectorSplitMode.On, 547, false)]
    [InlineData(InspectorSplitMode.On, 548, true)]
    [InlineData(InspectorSplitMode.Off, 1200, false)]
    public void SplitRequiresRoomForBothPanes(InspectorSplitMode mode, double width, bool expected) =>
        Assert.Equal(expected, ThreadPreviewRules.Split(mode, width));

    [Theory]
    [InlineData(1920, 1200)]
    [InlineData(1280, 782)]
    [InlineData(480, 288)]
    public void MaximumWidthReservesTheListAndItsGrip(double contentWidth, double expected) =>
        Assert.Equal(expected, ThreadPreviewRules.MaximumDockWidth(contentWidth));
}
