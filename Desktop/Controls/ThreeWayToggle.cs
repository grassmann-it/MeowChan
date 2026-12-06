using Avalonia.Controls.Primitives;

namespace MeowChan.Desktop.Controls;

internal sealed class ThreeWayToggle() : WorkspaceSegments(3)
{
    internal ToggleButton Third => SegmentAt(2);
}
