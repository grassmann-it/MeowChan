using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>R15: in the narrow mode of the section navigation a pick in the open list jumps at once; nothing else navigates (arrow keys on the closed box, programmatic selection).</summary>
[Collection("Avalonia global state")]
public sealed class SectionNavigationPickTests
{
    private static (SectionNavigationControl Control, List<string> Unavailable) Build(SectionNavigationController controller)
    {
        Control target = new();
        controller.SetSections([new SectionDescriptor("a", "A", () => target), new SectionDescriptor("b", "B", () => target)]);
        List<string> requests = [];
        // Without a window the controller answers a request with "unavailable": that is the observable trace of a jump.
        controller.TargetUnavailable += () => requests.Add("jump");
        SectionNavigationControl control = new();
        control.Connect(controller);
        return (control, requests);
    }

    [Fact]
    public void ChoosingADifferentSectionInTheOpenListJumpsWithoutTheGoButton()
    {
        using SectionNavigationController controller = new(new ScrollViewer(), () => true);
        (SectionNavigationControl control, List<string> requests) = Build(controller);
        control.BeginSelectionPick();
        control.CompactSelection.SelectedIndex = 1;
        control.CompleteSelectionPick();
        Assert.Single(requests);
    }

    [Fact]
    public void ClosingTheListWithoutAChangeDoesNotJump()
    {
        using SectionNavigationController controller = new(new ScrollViewer(), () => true);
        (SectionNavigationControl control, List<string> requests) = Build(controller);
        control.CompactSelection.SelectedIndex = 0;
        control.BeginSelectionPick();
        control.CompleteSelectionPick();
        Assert.Empty(requests);
    }

    [Fact]
    public void ChangingTheSelectionOutsideAnOpenListNeverJumps()
    {
        using SectionNavigationController controller = new(new ScrollViewer(), () => true);
        (SectionNavigationControl control, List<string> requests) = Build(controller);
        control.CompactSelection.SelectedIndex = 1;
        control.CompleteSelectionPick();
        Assert.Empty(requests);
    }
}
