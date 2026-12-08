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
    public void TheReaderCompactsLabelsBeforeMovingCopyAndKeepsThreadAndDisplayLonger()
    {
        ToolbarLabelPlan labels = WorkViewPolicy.ReaderToolbarLabels;
        ToolbarSpacePlan plan = ToolbarSpacePlan.Build(
            [
                new(32, 32, 0, false, ToolbarSpaceMode.Required, 0, ToolbarLabelClass.Never),
                Tool("reader.toolbar.gallery", 36, 90, 1),
                Tool("reader.toolbar.thread", 44, 120, 3),
                Tool("reader.toolbar.settings", 44, 100, 3),
                Tool("reader.toolbar.copy-post-link", 32, 120, 4),
                new(32, 100, 2, false, ToolbarSpaceMode.Menu, 0)
            ],
            moreWidth: 40, itemGap: 8, groupGap: 16, showIconsBeforeLabels: labels.ShowIconsBeforeLabels);
        bool[] shown = new bool[6], labelled = new bool[6];
        int step = plan.Steps.Count;

        Check(plan.Needs[step], [true, true, true, true, true, false]);
        Assert.All(labelled[1..5], label => Assert.True(label));
        Check(plan.Needs[4], [true, true, true, true, true, false]);
        Assert.DoesNotContain(true, labelled);
        Check(plan.Needs[4] - 1, [true, true, true, true, false, false]);
        Assert.DoesNotContain(true, labelled);
        Check(plan.Needs[3] - 1, [true, true, true, false, false, false]);
        Check(plan.Needs[2] - 1, [true, true, false, false, false, false]);

        ToolbarSpaceItem Tool(string id, double icon, double text, int group)
        {
            var (labelClass, rank) = labels.RankOf(id);
            return new(icon, text, group, false, ToolbarSpaceMode.Optional, WorkViewPolicy.Get(id).OverflowOrder, labelClass, rank);
        }

        void Check(double available, bool[] expected)
        {
            step = plan.Resolve(available, step);
            plan.Project(step, available, shown, labelled);
            Assert.Equal(expected, shown);
        }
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
    public void TheReaderAndGalleryStayVisibleBeforeSecondaryToolsEvenWithAnIconOverride()
    {
        ToolbarSpacePlan plan = Build(
            new(32, 68, 0, false, ToolbarSpaceMode.Optional, 30, ToolbarLabelClass.Core, Label: ToolbarItemLabel.Icon),
            new(32, 80, 0, false, ToolbarSpaceMode.Optional, 20, ToolbarLabelClass.Core, 1),
            new(36, 80, 0, false, ToolbarSpaceMode.Optional, 10, ToolbarLabelClass.Secondary));

        Assert.Equal(new ToolbarSpaceStep[] { new(0, ToolbarSpaceOperation.Show), new(1, ToolbarSpaceOperation.Show),
            new(1, ToolbarSpaceOperation.Label), new(2, ToolbarSpaceOperation.Show), new(2, ToolbarSpaceOperation.Label) }, plan.Steps);
        bool[] shown = new bool[3], labelled = new bool[3];
        plan.Project(plan.Resolve(112, 0), 112, shown, labelled);
        Assert.Equal(new[] { true, true, false }, shown);
        Assert.DoesNotContain(true, labelled);

        plan.Project(plan.Resolve(116, 0), 116, shown, labelled);
        Assert.All(shown, item => Assert.True(item));
        Assert.DoesNotContain(true, labelled);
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
