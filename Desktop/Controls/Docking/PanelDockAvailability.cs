using System;

namespace MeowChan.Desktop.Controls.Docking;

internal static class PanelDockAvailability
{
    private static readonly PanelDragEdge[] Windows = [PanelDragEdge.Left, PanelDragEdge.Right, PanelDragEdge.Top, PanelDragEdge.Bottom];
    private static readonly PanelDragEdge[] MacOS = [PanelDragEdge.Left, PanelDragEdge.Right, PanelDragEdge.Top, PanelDragEdge.Bottom];
    private static readonly PanelDragEdge[] Other = [PanelDragEdge.Left, PanelDragEdge.Right, PanelDragEdge.Top, PanelDragEdge.Bottom];

    private static readonly PanelDragEdge[] Current = OperatingSystem.IsWindows() ? Windows
        : OperatingSystem.IsMacOS() ? MacOS : Other;

    internal static bool Allows(PanelDragEdge edge) => Array.IndexOf(Current, edge) >= 0;

    internal static bool SideAllowed => Allows(PanelDragEdge.Left) || Allows(PanelDragEdge.Right);

    internal static bool UseRightSide(bool preferredRight) => preferredRight
        ? Allows(PanelDragEdge.Right) : !Allows(PanelDragEdge.Left);

    internal static bool AllowsPlacement(MediaSidebarPlacement placement) => placement switch
    {
        MediaSidebarPlacement.Left => Allows(PanelDragEdge.Left),
        MediaSidebarPlacement.FixedRight => Allows(PanelDragEdge.Right),
        MediaSidebarPlacement.Right => SideAllowed,
        MediaSidebarPlacement.Bottom => Allows(PanelDragEdge.Bottom),
        MediaSidebarPlacement.Top => Allows(PanelDragEdge.Top),
        _ => true
    };
}
