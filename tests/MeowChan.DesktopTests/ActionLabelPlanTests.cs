using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// The details action row (ActionLabelRow): labels beside the icons while the row has room, then a fixed order of giving up room.
// Pure decision only; widths are the measured ones, so no language or theme constant appears here.
public sealed class ActionLabelPlanTests
{
    private const double Gap = ActionLabelRow.ItemGap;

    // Read, Gallery, Check, Folder, Browser as icons of 32, the two optional actions (Retry, Export) at their full widths, then "More".
    private static readonly double[] Compact = [32, 32, 32, 32, 32, 150, 90, 32];
    private static readonly bool[] Optional = [false, false, false, false, false, true, true, false];
    private static readonly double[] Labels = [36, 52, 70, 46, 56];
    // Six standing icons and five gaps.
    private const double Icons = 6 * 32 + 5 * Gap;

    private static (bool[] Labels, bool[] Parked) Plan(double available, bool[]? visible = null, double[]? labels = null)
    {
        labels ??= Labels;
        bool[] shown = new bool[labels.Length], parked = new bool[Compact.Length];
        visible ??= new[] { true, true, true, true, true, true, true, true };
        ActionLabelPlan.Resolve(Compact.Length, Compact, Optional, visible, labels, available, Gap, shown, parked);
        return (shown, parked);
    }

    [Fact]
    public void AWideRowShowsEveryLabelAndBringsTheOptionalActionsOutOfMore()
    {
        double everything = Icons + Labels.Sum() + 150 + 90 + 2 * Gap;
        var plan = Plan(everything);
        Assert.All(plan.Labels, shown => Assert.True(shown));
        Assert.All(plan.Parked, parked => Assert.False(parked));
        Assert.All(Plan(double.PositiveInfinity).Parked, parked => Assert.False(parked));
    }

    [Fact]
    public void TheOptionalActionsReturnToMoreBeforeAnyLabelGoesTheLastOneFirst()
    {
        double everything = Icons + Labels.Sum() + 150 + 90 + 2 * Gap;
        var withoutExport = Plan(everything - 1);
        Assert.All(withoutExport.Labels, shown => Assert.True(shown));
        Assert.False(withoutExport.Parked[5]);
        Assert.True(withoutExport.Parked[6]);

        var withoutBoth = Plan(Icons + Labels.Sum() + 150 + Gap - 1);
        Assert.All(withoutBoth.Labels, shown => Assert.True(shown));
        Assert.True(withoutBoth.Parked[5]);
        Assert.True(withoutBoth.Parked[6]);
    }

    [Fact]
    public void AnOptionalActionNeverPassesAnEarlierOneThatDoesNotFit()
    {
        // Room for Export (90) but not for Retry (150) before it: both stay under More, so the row never depends on label lengths alone.
        var plan = Plan(Icons + Labels.Sum() + 90 + Gap);
        Assert.True(plan.Parked[5]);
        Assert.True(plan.Parked[6]);
    }

    [Fact]
    public void LabelsGoFromTheLastActionToTheFirstAndTheIconsStay()
    {
        Assert.Equal(new[] { true, true, true, true, false }, Plan(Icons + Labels.Sum() - 1).Labels);
        Assert.Equal(new[] { true, true, true, false, false }, Plan(Icons + 36 + 52 + 70 + 45).Labels);
        Assert.Equal(new[] { true, false, false, false, false }, Plan(Icons + 36 + 51).Labels);
        var narrow = Plan(Icons);
        Assert.All(narrow.Labels, shown => Assert.False(shown));
        // The standing actions never leave the row; only the optional ones are under More.
        Assert.Equal(new[] { false, false, false, false, false, true, true, false }, narrow.Parked);
    }

    [Fact]
    public void ALabelShowsOnlyWhileEveryLabelBeforeItShows()
    {
        // A long third label (a long translation of "Check now") does not let the short labels after it jump the queue.
        double[] labels = [36, 52, 160, 46, 56];
        var plan = Plan(Icons + 36 + 52 + 46 + 56, labels: labels);
        Assert.Equal(new[] { true, true, false, false, false }, plan.Labels);
        Assert.True(plan.Parked[5] && plan.Parked[6]);
    }

    [Fact]
    public void HiddenAndUnofferedItemsTakeNoRoom()
    {
        // A board: no Read and Gallery, no optional actions, no More. Three icons, two gaps, three labels.
        bool[] visible = [false, false, true, true, true, false, false, false];
        double[] labels = [70, 46, 56];
        var plan = Plan(3 * 32 + 2 * Gap + 70 + 46 + 56, visible, labels);
        Assert.All(plan.Labels, shown => Assert.True(shown));
        Assert.All(plan.Parked, parked => Assert.False(parked));
        Assert.Equal(new[] { true, true, false }, Plan(3 * 32 + 2 * Gap + 70 + 46 + 55, visible, labels).Labels);
    }

    [Fact]
    public void TheSameWidthAlwaysGivesTheSameRow()
    {
        for (double width = Icons - 40; width < Icons + Labels.Sum() + 300; width += 7)
        {
            var first = Plan(width);
            var second = Plan(width);
            Assert.Equal(first.Labels, second.Labels);
            Assert.Equal(first.Parked, second.Parked);
            // Monotone: a wider row never shows less.
            var wider = Plan(width + 7);
            Assert.True(wider.Labels.Count(shown => shown) >= first.Labels.Count(shown => shown));
            Assert.True(wider.Parked.Count(parked => parked) <= first.Parked.Count(parked => parked));
        }
    }

    [Fact]
    public void ResolveAllocatesNothingAfterWarmup()
    {
        bool[] visible = [true, true, true, true, true, true, true, true];
        bool[] shown = new bool[Labels.Length];
        bool[] parked = new bool[Compact.Length];
        double width = Icons + Labels.Sum() + 150 + Gap;
        ActionLabelPlan.Resolve(Compact.Length, Compact, Optional, visible, Labels, width, Gap, shown, parked);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
            ActionLabelPlan.Resolve(Compact.Length, Compact, Optional, visible, Labels, width, Gap, shown, parked);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
        Assert.All(shown, label => Assert.True(label));
        Assert.False(parked[5]);
        Assert.True(parked[6]);
    }
}
