namespace MeowChan.DesktopTests;

public sealed class ThreadPreviewRulesTests
{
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
    [InlineData(1280, 794)]
    [InlineData(480, 288)]
    public void MaximumWidthReservesTheListAndItsGrip(double contentWidth, double expected) =>
        Assert.Equal(expected, ThreadPreviewRules.MaximumDockWidth(contentWidth));
}
