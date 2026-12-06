namespace MeowChan.DesktopTests;

public sealed class ThreadPreviewRulesTests
{
    [Theory]
    [InlineData(ThreadPreviewPlacement.Auto, 0, true, false, "Right")]
    [InlineData(ThreadPreviewPlacement.Auto, 800, true, false, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Auto, 1119, true, false, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Auto, 1120, true, false, "Right")]
    [InlineData(ThreadPreviewPlacement.Right, 800, true, false, "Right")]
    [InlineData(ThreadPreviewPlacement.Bottom, 1920, true, false, "Bottom")]
    [InlineData(ThreadPreviewPlacement.Bottom, 1920, true, true, "None")]
    [InlineData(ThreadPreviewPlacement.Bottom, 1920, false, false, "None")]
    public void PlacementFollowsThePreferenceAndNeverUsesTheWatcherTab(ThreadPreviewPlacement placement,
        double width, bool open, bool watcher, string slot) =>
        Assert.Equal(slot, ThreadPreviewRules.Resolve(placement, width, open, watcher).ToString());

    [Theory]
    [InlineData(InspectorSplitMode.Auto, 599, false)]
    [InlineData(InspectorSplitMode.Auto, 600, true)]
    [InlineData(InspectorSplitMode.On, 545, false)]
    [InlineData(InspectorSplitMode.On, 546, true)]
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
