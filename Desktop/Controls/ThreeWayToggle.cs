using Avalonia.Controls.Primitives;

namespace MeowChan.Desktop.Controls;

internal sealed class ThreeWayToggle(bool equalWidth = false) : WorkspaceSegments(3, equalWidth)
{
    internal ToggleButton Third => SegmentAt(2);
}
