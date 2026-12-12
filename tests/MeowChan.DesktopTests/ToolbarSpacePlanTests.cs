using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

public sealed class ToolbarSpacePlanTests
{
    [Fact]
    public void EachWidthSweepAddsOrRemovesOnlyStepsAtTheEndOfThePrefix()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 132, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Core, 2),
            new(44, 160, 1, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Core, 0),
            new(38, 138, 1, false, ToolbarSpaceMode.Optional, 10),
            new(34, 120, 2, false, ToolbarSpaceMode.Preferred, 5, ToolbarLabelClass.Secondary));

        int growing = 0, shrinking = plan.Steps.Count;
        var shown = new bool[4];
        var labelled = new bool[4];
        for (int width = 300; width <= 2000; width++)
        {
            int nextGrowing = plan.Resolve(width, growing);
            int nextShrinking = plan.Resolve(2300 - width, shrinking);
            Assert.Equal(nextGrowing, plan.Resolve(width, nextGrowing));
            Assert.True(nextGrowing >= growing);
            Assert.True(nextShrinking <= shrinking);
            AssertPrefix(nextGrowing);
            AssertPrefix(nextShrinking);
            growing = nextGrowing;
            shrinking = nextShrinking;
        }
        Assert.Equal(plan.Steps.Count, growing);
        Assert.InRange(shrinking, 0, plan.Steps.Count - 1);

        void AssertPrefix(int step)
        {
            plan.Project(step, shown, labelled);
            for (int i = 0; i < shown.Length; i++)
            {
                Assert.Equal(i == 0 || plan.Steps.Take(step).Contains(new(i, ToolbarSpaceOperation.Show)), shown[i]);
                Assert.Equal(plan.Steps.Take(step).Contains(new(i, ToolbarSpaceOperation.Label)), labelled[i]);
            }
        }
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 16)]
    public void AStepReturnsOnlyWithItsClearance(bool label, double room)
    {
        ToolbarSpacePlan plan = Build(
            new ToolbarSpaceItem(100, 180, 0, false, label ? ToolbarSpaceMode.Required : ToolbarSpaceMode.Optional,
                0, label ? ToolbarLabelClass.Core : ToolbarLabelClass.Never));
        Assert.Equal(label ? ToolbarSpaceOperation.Label : ToolbarSpaceOperation.Show, Assert.Single(plan.Steps).Operation);
        double need = plan.Needs[1];
        Assert.Equal(0, plan.Resolve(need - 0.1, 1));
        Assert.Equal(0, plan.Resolve(need + room - 0.1, 0));
        Assert.Equal(1, plan.Resolve(need + room, 0));
        Assert.Equal(1, plan.Resolve(need, 1));
    }

    [Fact]
    public void AnOversizedCoreIconDoesNotTakeTheReaderAndGalleryLabels()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 90, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Always, 0, Core: true),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Always, 1, Core: true),
            new(800, 900, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Core),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 40, ToolbarLabelClass.Core, 1),
            new(32, 80, 0, false, ToolbarSpaceMode.Menu, 50));

        bool[] shown = new bool[5], labelled = new bool[5];
        int step = plan.Resolve(258, plan.Steps.Count);
        plan.Project(step, 258, shown, labelled);
        Assert.Equal(4, step);
        Assert.Equal([true, true, false, true, false], shown);
        Assert.Equal([true, true, false, false, false], labelled);
        Assert.Equal(258, plan.WidthOf(shown, labelled));
    }

    [Fact]
    public void ShrinkingReversesThePhasesAndKeepsTheReaderLabelLongest()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 78, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Always, 0, Core: true),
            new(32, 94, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Always, 1, Core: true),
            new(36, 90, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Core),
            new(32, 84, 0, false, ToolbarSpaceMode.Optional, 40, ToolbarLabelClass.Secondary, Core: true),
            new(32, 85, 0, false, ToolbarSpaceMode.Optional, 50, ToolbarLabelClass.Never),
            new(32, 32, 0, false, ToolbarSpaceMode.Menu, 60, ToolbarLabelClass.Never));

        Assert.Equal([
            new(0, ToolbarSpaceOperation.Show), new(0, ToolbarSpaceOperation.Label),
            new(1, ToolbarSpaceOperation.Show), new(1, ToolbarSpaceOperation.Label),
            new(2, ToolbarSpaceOperation.Show), new(3, ToolbarSpaceOperation.Show),
            new(2, ToolbarSpaceOperation.Label), new(4, ToolbarSpaceOperation.Show),
            new(3, ToolbarSpaceOperation.Label)
        ], plan.Steps);
        bool[] shown = new bool[6], labelled = new bool[6];
        plan.Project(3, plan.Needs[3], shown, labelled);
        Assert.True(shown[0] && labelled[0]);
        Assert.False(shown[1]);

        int step = plan.Steps.Count;
        while (step > 0)
        {
            Assert.Equal(step - 1, plan.Resolve(plan.Needs[step] - 0.1, step));
            step--;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheaperLabelsFillTheSamePhaseAndOnlyYieldOnceOnTheWayUp(bool preferred)
    {
        ToolbarLabelClass labelClass = preferred ? ToolbarLabelClass.Core : ToolbarLabelClass.Secondary;
        ToolbarSpacePlan plan = Build(
            new(32, 128, 0, false, ToolbarSpaceMode.Required, 0, labelClass, 0),
            new(32, 60, 0, false, ToolbarSpaceMode.Required, 10, labelClass, 1));
        bool[] shown = new bool[2], labelled = new bool[2];
        bool[] previous = new bool[2];
        int step = 0;
        var transitions = new List<(int Width, bool First, bool Second)>();
        for (int width = 64; width <= 220; width++)
        {
            step = plan.Resolve(width, step);
            plan.Project(step, width, shown, labelled, previousLabels: previous);
            if (!labelled.SequenceEqual(previous)) transitions.Add((width, labelled[0], labelled[1]));
            labelled.CopyTo(previous, 0);
        }
        Assert.Equal([(116, false, true), (184, true, false), (212, true, true)], transitions);

        // A label added out of order gets the same dead band as a prefix label.
        plan.Project(0, 108, shown, labelled, previousLabels: [false, true]);
        Assert.Equal([false, true], labelled);
        plan.Project(0, 108, shown, labelled, previousLabels: [false, false]);
        Assert.Equal([false, false], labelled);
    }

    [Fact]
    public void OptionalAlwaysAndTextOverrideAreLabelledOrInMore()
    {
        foreach (var (labelClass, choice) in new[] { (ToolbarLabelClass.Always, ToolbarItemLabel.Default),
            (ToolbarLabelClass.Symbol, ToolbarItemLabel.Text) })
        {
            ToolbarSpacePlan plan = Build(
                new(32, 90, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Always),
                new(32, 124, 0, false, ToolbarSpaceMode.Optional, 10, labelClass, Label: choice),
                new(32, 32, 0, false, ToolbarSpaceMode.Menu, 20, ToolbarLabelClass.Never));
            Assert.Equal(new ToolbarSpaceStep(1, ToolbarSpaceOperation.ShowAndLabel), Assert.Single(plan.Steps));
            bool[] shown = new bool[3], labelled = new bool[3];
            for (double width = 130; width <= 280; width++)
            {
                plan.Project(plan.Resolve(width, plan.Steps.Count), width, shown, labelled);
                Assert.True(labelled[0]);
                Assert.Equal(width >= plan.Needs[1], shown[1]);
                Assert.Equal(shown[1], labelled[1]);
            }
        }
    }

    [Fact]
    public void TheSelectionRowMovesOptionalPairsBeforeCompactingRequiredLabels()
    {
        ToolbarSpaceItem[] items = [
            new(32, 90, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Always, 0),
            new(32, 84, 0, false, ToolbarSpaceMode.Required, 1, ToolbarLabelClass.Always, 1),
            new(32, 96, 0, false, ToolbarSpaceMode.Optional, 2, ToolbarLabelClass.Always, 2)
        ];
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(items, 40, 8, 16, compactRequiredLabels: true);
        Assert.Equal([
            new(0, ToolbarSpaceOperation.Label), new(1, ToolbarSpaceOperation.Label),
            new(2, ToolbarSpaceOperation.ShowAndLabel)
        ], plan.Steps);
        bool[] shown = new bool[3], labelled = new bool[3];
        plan.Project(plan.Resolve(plan.Needs[2], 3), plan.Needs[2], shown, labelled);
        Assert.Equal([true, true, false], shown);
        Assert.Equal([true, true, false], labelled);
        plan.Project(plan.Resolve(plan.Needs[0], 2), plan.Needs[0], shown, labelled);
        Assert.Equal([true, true, false], shown);
        Assert.Equal([false, false, false], labelled);
    }

    [Theory]
    [InlineData(ToolbarItemLabel.Default)]
    [InlineData(ToolbarItemLabel.Icon)]
    public void CopyLinkCanOnlyFollowALabelledPostLinkEvenWhenPinned(ToolbarItemLabel postLinkChoice)
    {
        ToolbarSpaceItem[] items = [
            new(32, 100, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Secondary, Label: postLinkChoice, Core: true),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Secondary, 1, Pinned: true)
        ];
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(items, 40, 8, 16, new Dictionary<int, int> { [1] = 0 });
        bool[] shown = new bool[2], labelled = new bool[2];
        for (int width = 32; width <= 240; width++)
        {
            plan.Project(plan.Resolve(width, plan.Steps.Count), width, shown, labelled);
            Assert.False(shown[1] && !labelled[0]);
        }
        Assert.Equal(postLinkChoice == ToolbarItemLabel.Default, shown[1]);
    }

    [Fact]
    public void AFixedPanelSlotIsReservedWithoutGeneratingSteps()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Core),
            new(96, 96, 1, false, ToolbarSpaceMode.Required, 0, Fixed: true));
        Assert.Equal(96, plan.FixedWidth);
        Assert.Equal([40d, 48d, 96d], plan.Needs);
        Assert.All(plan.Steps, step => Assert.Equal(0, step.Item));
        bool[] shown = new bool[2], labelled = new bool[2];
        plan.Project(0, shown, labelled);
        Assert.Equal([false, true], shown);
    }

    [Fact]
    public void TheLastShowCanFitEvenWhenItsPredecessorNeedsMoreRoomForTheMenu()
    {
        ToolbarSpacePlan plan = Build(
            new(110, 110, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
            new(110, 110, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Never),
            new(18, 18, 0, true, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Never));
        Assert.Equal(new double[] { 150, 268, 254 }, plan.Needs);
        Assert.Equal(2, plan.Resolve(254, 2));
        Assert.Equal(2, plan.Resolve(262, 0));
        bool[] shown = new bool[3], labelled = new bool[3];
        plan.Project(plan.Resolve(254, 0), 254, shown, labelled);
        Assert.All(shown, item => Assert.True(item));
    }

    [Fact]
    public void SpareRoomCanRestoreTheLastMenuEntryOnlyAfterTheReturnMargin()
    {
        ToolbarSpacePlan plan = Build(
            new(110, 110, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
            new(110, 110, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Never),
            new(18, 18, 0, true, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Never));
        bool[] shown = new bool[3], labelled = new bool[3], returning = [false, true, true];
        const double room = ToolbarLabelTiers.OverflowReturnRoom;

        plan.Project(plan.Resolve(254, 0), 254, shown, labelled, returning, room);
        Assert.Equal(new[] { true, false, true }, shown);
        plan.Project(plan.Resolve(262, 0), 262, shown, labelled, returning, room);
        Assert.All(shown, item => Assert.True(item));
    }

    [Fact]
    public void AnIconOverrideKeepsTheReaderAheadOfGalleryAndOtherCoreTools()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 68, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Always, Label: ToolbarItemLabel.Icon, Core: true),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Always, 1, Core: true),
            new(36, 80, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Core));

        Assert.Equal([
            new(0, ToolbarSpaceOperation.Show), new(1, ToolbarSpaceOperation.Show), new(1, ToolbarSpaceOperation.Label),
            new(2, ToolbarSpaceOperation.Show), new(2, ToolbarSpaceOperation.Label)
        ], plan.Steps);
        bool[] shown = new bool[3], labelled = new bool[3];
        plan.Project(plan.Resolve(plan.Needs[3], plan.Steps.Count), plan.Needs[3], shown, labelled);
        Assert.Equal([true, true, false], shown);
        Assert.Equal([false, true, false], labelled);
    }

    [Fact]
    public void ASmallerActionUsesTheExactRemainingSpaceAfterAWiderActionOverflows()
    {
        ToolbarSpacePlan plan = Build(
            new(100, 100, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
            new(100, 180, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Core),
            new(100, 180, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Core, 1),
            new(180, 240, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Secondary),
            new(36, 90, 0, false, ToolbarSpaceMode.Optional, 40, ToolbarLabelClass.Secondary),
            new(36, 36, 0, false, ToolbarSpaceMode.Menu, 50, ToolbarLabelClass.Never));

        // 476 DIP for the required control and both core labels, 40 for More,
        // and exactly 44 left for the small action including its leading gap.
        bool[] shown = new bool[6], labelled = new bool[6];
        foreach (int previous in new[] { 0, plan.Steps.Count })
        {
            plan.Project(plan.Resolve(560, previous), 560, shown, labelled);
            Assert.Equal(new[] { true, true, true, false, true, false }, shown);
            Assert.Equal(new[] { false, true, true, false, false, false }, labelled);
        }
    }

    [Fact]
    public void JoinedLayoutSegmentsFitOrOverflowTogetherDuringPrefixAndBackfill()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 32, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
            new(300, 300, 1, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Never, Core: true),
            new(64, 64, 2, true, ToolbarSpaceMode.Optional, 40, ToolbarLabelClass.Never, Core: true),
            new(32, 32, 2, false, ToolbarSpaceMode.Unavailable, 0),
            new(64, 64, 2, true, ToolbarSpaceMode.Optional, 45, ToolbarLabelClass.Never, Core: true),
            new(32, 32, 2, false, ToolbarSpaceMode.Menu, 50, ToolbarLabelClass.Never));
        bool[] shown = new bool[6], labelled = new bool[6];
        const double pairWidth = 32 + 16 + 64 + 64 + 40;
        int step = plan.Steps.Count;
        plan.Project(step, shown, labelled);
        Assert.True(shown[2] && shown[4]);

        for (int width = 32; width <= pairWidth; width++)
        {
            plan.Project(plan.Resolve(width, step), width, shown, labelled);
            Assert.Equal(width >= pairWidth, shown[2]);
            Assert.Equal(shown[2], shown[4]);
        }
        Assert.False(shown[1]);
        Assert.Equal(pairWidth, plan.WidthOf(shown, labelled));

        bool[] returning = [false, false, true, false, true, false];
        plan.Project(0, pairWidth, shown, labelled, returning);
        Assert.False(shown[2] || shown[4]);
        plan.Project(0, pairWidth + ToolbarLabelTiers.OverflowReturnRoom, shown, labelled, returning);
        Assert.True(shown[2] && shown[4]);
    }

    [Fact]
    public void PinsTakePrecedenceWhenTheyFitAndOtherwiseRemainInTheMenu()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 90, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Core, Label: ToolbarItemLabel.Text),
            new(32, 100, 1, false, ToolbarSpaceMode.Optional, 50, Label: ToolbarItemLabel.Icon, Pinned: true),
            new(32, 90, 1, false, ToolbarSpaceMode.Optional, 10, Label: ToolbarItemLabel.Text),
            new(32, 100, 1, false, ToolbarSpaceMode.Menu, 0, ToolbarLabelClass.Core, Label: ToolbarItemLabel.Text, Pinned: true));
        Assert.Equal(130, plan.Needs[0]);
        Assert.Equal(178, plan.Needs[1]);
        Assert.Equal(0, plan.Resolve(177, plan.Steps.Count));
        bool[] shown = new bool[4], labelled = new bool[4];
        plan.Project(0, shown, labelled);
        Assert.Equal(new[] { true, false, false, false }, shown);
        Assert.Equal(new[] { true, false, false, false }, labelled);
        Assert.Equal(1, plan.Resolve(178, plan.Steps.Count));
        plan.Project(1, shown, labelled);
        Assert.Equal(new[] { true, true, false, false }, shown);
        Assert.Equal(1, plan.Resolve(186, 0));
        Assert.Equal(new ToolbarSpaceStep[] { new(1, ToolbarSpaceOperation.Show), new(2, ToolbarSpaceOperation.ShowAndLabel) }, plan.Steps);
    }

    private static ToolbarSpacePlan Build(params ToolbarSpaceItem[] items) =>
        ToolbarSpacePlan.Build(items, moreWidth: 40, itemGap: 8, groupGap: 16);
}
