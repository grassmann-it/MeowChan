using System;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

internal enum ThreadPreviewSlot { None, Right, Bottom, Left, Top }

internal static class ThreadPreviewRules
{
    internal const double NarrowWidth = 1120;
    internal const double SplitAutoWidth = 600;
    internal const double SplitPostsMinimum = 240, SplitMediaMinimum = 300, SplitGrip = WorkspaceMetrics.Space8;
    internal const double ListMinimumWidth = 480;
    internal const double HardSideWidth = ListMinimumWidth + SplitGrip + Config.DownloadsInspectorDockWidthMinimum;

    internal static ThreadPreviewSlot Resolve(ThreadPreviewPlacement placement, double windowWidth, bool detailsOpen,
        bool? wasOnSide = null) =>
        !detailsOpen ? ThreadPreviewSlot.None : placement switch
        {
            ThreadPreviewPlacement.Top when PanelDockAvailability.Allows(PanelDragEdge.Top) => ThreadPreviewSlot.Top,
            ThreadPreviewPlacement.Left when PanelDockAvailability.Allows(PanelDragEdge.Left) => ThreadPreviewSlot.Left,
            ThreadPreviewPlacement.Bottom when PanelDockAvailability.Allows(PanelDragEdge.Bottom) => ThreadPreviewSlot.Bottom,
            ThreadPreviewPlacement.Right when PanelDockAvailability.Allows(PanelDragEdge.Right) => ThreadPreviewSlot.Right,
            _ when PanelDockAvailability.Allows(PanelDragEdge.Right)
                && (!PanelDockAvailability.Allows(PanelDragEdge.Bottom)
                    || AdaptiveMediaDockRules.FitsOnSide(windowWidth, NarrowWidth, HardSideWidth, wasOnSide)) => ThreadPreviewSlot.Right,
            _ => PanelDockAvailability.Allows(PanelDragEdge.Bottom) ? ThreadPreviewSlot.Bottom : ThreadPreviewSlot.None
        };

    internal static bool Split(InspectorSplitMode mode, double previewWidth) => mode switch
    {
        InspectorSplitMode.On => previewWidth >= SplitPostsMinimum + DetailsDockRules.Grip + SplitMediaMinimum,
        InspectorSplitMode.Off => false,
        _ => previewWidth >= SplitAutoWidth
    };

    private const double StandardWindowWidth = 1380, WideWindowWidth = 1920;
    private const double StandardDockWidth = 560, WideDockWidth = 1000;

    internal static double DefaultDockWidth(double windowWidth)
    {
        double wideShare = Math.Clamp((windowWidth - StandardWindowWidth) / (WideWindowWidth - StandardWindowWidth), 0, 1);
        return Math.Round(StandardDockWidth + (WideDockWidth - StandardDockWidth) * wideShare);
    }

    internal static double MaximumDockWidth(double contentWidth) =>
        Math.Clamp(contentWidth - ListMinimumWidth - SplitGrip,
            Config.DownloadsInspectorDockWidthMinimum, Config.DownloadsInspectorDockWidthMaximum);
}
