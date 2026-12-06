using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>R15: in the narrow mode of the section navigation a pick in the open list jumps at once; nothing else navigates (arrow keys on the closed box, programmatic selection).</summary>
[Collection("Avalonia global state")]
public sealed class SectionNavigationPickTests
{
    private static (SectionNavigationControl Control, List<string> Unavailable) Build()
    {
        Control target = new();
        SectionNavigationController controller = new(new ScrollViewer(), () => true);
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
        (SectionNavigationControl control, List<string> requests) = Build();
        control.BeginSelectionPick();
        control.CompactSelection.SelectedIndex = 1;
        control.CompleteSelectionPick();
        Assert.Single(requests);
    }

    [Fact]
    public void ClosingTheListWithoutAChangeDoesNotJump()
    {
        (SectionNavigationControl control, List<string> requests) = Build();
        control.CompactSelection.SelectedIndex = 0;
        control.BeginSelectionPick();
        control.CompleteSelectionPick();
        Assert.Empty(requests);
    }

    [Fact]
    public void ChangingTheSelectionOutsideAnOpenListNeverJumps()
    {
        (SectionNavigationControl control, List<string> requests) = Build();
        control.CompactSelection.SelectedIndex = 1;
        control.CompleteSelectionPick();
        Assert.Empty(requests);
    }
}
