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
    public void TheGalleryLabelWinsWhenTheSameSpaceCouldShowDisplayAsAnIcon()
    {
        ToolbarSpacePlan plan = Build(
            new(80, 80, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
            new(32, 72, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Core),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Secondary),
            new(32, 80, 0, false, ToolbarSpaceMode.Menu, 40));
        // After Gallery's icon, both its text and the Display icon cost another 40 DIP.
        Assert.Equal(40, plan.Needs[2] - plan.Needs[1]);
        Assert.Equal(40, plan.Needs[3] - plan.Needs[2]);
        int step = plan.Resolve(200, plan.Steps.Count);
        Assert.Equal(2, step);
        bool[] shown = new bool[4], labelled = new bool[4];
        plan.Project(step, shown, labelled);
        Assert.True(shown[1] && labelled[1]);
        Assert.False(shown[2]);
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
        Assert.Equal(new ToolbarSpaceStep[] { new(1, ToolbarSpaceOperation.Show), new(2, ToolbarSpaceOperation.Show),
            new(2, ToolbarSpaceOperation.Label) }, plan.Steps);
    }

    private static ToolbarSpacePlan Build(params ToolbarSpaceItem[] items) =>
        ToolbarSpacePlan.Build(items, moreWidth: 40, itemGap: 8, groupGap: 16);
}
