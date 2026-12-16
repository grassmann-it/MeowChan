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
    [InlineData("Bottom", 1356, 202, 0.67, false)]
    [InlineData("Bottom", 1896, 232, 1.50, false)]
    [InlineData("Bottom", 1356, 300, 0.67, false)]
    [InlineData("Bottom", 697, 600, 0.67, true)]
    [InlineData("Bottom", 698, 267, 0.67, false)]
    [InlineData("Bottom", 698, 268, 0.67, false)]
    [InlineData("Bottom", 698, 600, 0.67, false)]
    [InlineData("Bottom", 2536, 530, 1.50, false)]
    [InlineData("Top", 697, 600, 0.67, true)]
    [InlineData("Top", 698, 600, 0.67, false)]
    [InlineData("Top", 1000, 440, 1.50, false)]
    [InlineData("Right", 480, 700, 1.50, true)]
    [InlineData("Right", 536, 425, 0.67, true)]
    [InlineData("Right", 536, 425, 1.50, true)]
    [InlineData("Right", 697, 600, 0.67, true)]
    [InlineData("Right", 698, 600, 0.67, false)]
    [InlineData("Right", 976, 605, 0.67, false)]
    [InlineData("Right", 976, 605, 1.50, false)]
    [InlineData("Right", 1000, 900, 0.67, false)]
    [InlineData("Left", 480, 700, 1.50, true)]
    [InlineData("Left", 697, 600, 0.67, true)]
    [InlineData("Left", 698, 600, 0.67, true)]
    [InlineData("Left", 976, 605, 0.67, true)]
    [InlineData("Left", 1000, 900, 0.67, true)]
    public void TheStageLeavesThreePostRowsVisible(string edge, double width, double body, double aspect, bool stacked)
    {
        ThreadPreviewSlot slot = Enum.Parse<ThreadPreviewSlot>(edge);
        Assert.Equal(stacked, ThreadPreviewRules.StackPostsStage(slot, width, body));
        bool horizontal = slot is ThreadPreviewSlot.Bottom or ThreadPreviewSlot.Top;
        bool left = slot == ThreadPreviewSlot.Left;
        Assert.Equal(stacked, ThreadPreviewRules.StackPostsStage(horizontal, width, body, left));
        if (stacked)
        {
            double stage = DockStageMetrics.PostsStageHeight(width, body, Config.InspectorStageStackedPercentDefault, aspect);
            Assert.True(stage > DockStageMetrics.BandHeight);
            Assert.True(body - stage - DetailsDockRules.Grip >= DockStageMetrics.PostsVisibleMinimum);
        }
        else
        {
            Assert.True(body >= DockStageMetrics.PostsVisibleMinimum);
            Assert.True(width >= ThreadPreviewRules.SplitPostsMinimum + ThreadPreviewRules.SplitGrip + ThreadPreviewRules.SplitMediaMinimum);
        }
    }

    [Theory]
    [InlineData("Right", InspectorSplitMode.Auto, true, 480, true, "Stacked")]
    [InlineData("Right", InspectorSplitMode.Auto, true, 697, true, "Stacked")]
    [InlineData("Right", InspectorSplitMode.Auto, true, 697.99, true, "Stacked")]
    [InlineData("Right", InspectorSplitMode.Auto, true, 698, true, "Beside")]
    [InlineData("Right", InspectorSplitMode.Auto, true, 1000, true, "Beside")]
    [InlineData("Left", InspectorSplitMode.Auto, true, 480, true, "Stacked")]
    [InlineData("Left", InspectorSplitMode.Auto, true, 697, true, "Stacked")]
    [InlineData("Left", InspectorSplitMode.Auto, true, 698, true, "Stacked")]
    [InlineData("Left", InspectorSplitMode.Auto, true, 1000, true, "Stacked")]
    [InlineData("Bottom", InspectorSplitMode.Auto, true, 480, true, "Stacked")]
    [InlineData("Bottom", InspectorSplitMode.Auto, true, 697, true, "Stacked")]
    [InlineData("Bottom", InspectorSplitMode.Auto, true, 698, true, "Beside")]
    [InlineData("Bottom", InspectorSplitMode.Auto, true, 1000, true, "Beside")]
    [InlineData("Right", InspectorSplitMode.Off, true, 480, true, "Hidden")]
    [InlineData("Right", InspectorSplitMode.Off, true, 698, true, "Hidden")]
    [InlineData("Right", InspectorSplitMode.Off, true, 1000, true, "Hidden")]
    [InlineData("Left", InspectorSplitMode.Off, true, 1000, true, "Hidden")]
    [InlineData("Bottom", InspectorSplitMode.Off, true, 1000, true, "Hidden")]
    [InlineData("Right", InspectorSplitMode.On, false, 480, true, "Hidden")]
    [InlineData("Right", InspectorSplitMode.On, false, 698, true, "Hidden")]
    [InlineData("Right", InspectorSplitMode.On, false, 1000, true, "Hidden")]
    [InlineData("Left", InspectorSplitMode.On, false, 1000, true, "Hidden")]
    [InlineData("Bottom", InspectorSplitMode.On, false, 1000, true, "Hidden")]
    [InlineData("None", InspectorSplitMode.On, true, 1000, true, "Hidden")]
    public void PostsStageResolvesSideThresholdSplitOffAndMissingPicture(string edge, InspectorSplitMode mode,
        bool hasPreview, double width, bool canShareStage, string expected)
    {
        ThreadPreviewSlot slot = Enum.Parse<ThreadPreviewSlot>(edge);
        bool splitEnabled = mode != InspectorSplitMode.Off && (canShareStage || ThreadPreviewRules.Split(mode, width));
        Assert.Equal(expected, ThreadPreviewRules.ResolvePostsStage(slot, splitEnabled, hasPreview, width, 600).ToString());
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
    [InlineData(InspectorSplitMode.Off, 698, false)]
    [InlineData(InspectorSplitMode.Off, 1000, false)]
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
