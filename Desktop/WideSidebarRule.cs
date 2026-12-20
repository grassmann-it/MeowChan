using System;

namespace MeowChan;

internal static class WideSidebarRule
{
    internal static bool IsWide(double pageWidth, bool wasWide, bool enabled, int threshold) =>
        enabled && double.IsFinite(pageWidth)
        && pageWidth >= Math.Clamp(threshold, Config.WideSidebarThresholdMinimum, Config.WideSidebarThresholdMaximum)
            - (wasWide ? AdaptiveMediaDockRules.WidthHysteresis : 0);

    internal static bool UseWideChoice(bool wide, MediaSidebarPlacement placement, bool fitsOnSide) =>
        wide && fitsOnSide && placement is not (MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom);

    internal static bool IsOpen(bool wide, bool closedWide, bool narrowOpen) => wide ? !closedWide : narrowOpen;

    internal static bool ClosedAfterToggle(bool wide, bool closedWide, bool opening) =>
        !opening && (wide || closedWide);
}
