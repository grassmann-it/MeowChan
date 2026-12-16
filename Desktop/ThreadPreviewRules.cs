using System;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

internal enum ThreadPreviewSlot { None, Right, Bottom, Left, Top }

internal enum PostsStagePlacement { Hidden, Stacked, Beside }

internal static class ThreadPreviewRules
{
    internal const double NarrowWidth = 1120;
    // Widths for enabling the separate preview in short docks. It can still stack above the posts.
    internal const double SplitAutoWidth = 600, SplitOnWidth = 548;
    internal const double SplitPostsMinimum = 320, SplitMediaMinimum = 360, SplitGrip = PanelResizeGrip.DockGap;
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

    internal static double MinimumStackedStage(double height) =>
        Math.Clamp(Math.Ceiling(height * 55 / 100) + Desktop.Controls.DockStageMetrics.BandHeight, 0,
            Math.Max(0, height - SplitGrip - Desktop.Controls.DockStageMetrics.StackedListMinimum(height)));

    internal static bool FitsBeside(double width) => width >= Config.InspectorStageRightSideBySideMinimumWidth;

    internal static bool StackPostsStage(ThreadPreviewSlot slot, double width, double bodyHeight) =>
        slot is not (ThreadPreviewSlot.Right or ThreadPreviewSlot.Bottom or ThreadPreviewSlot.Top)
        || !FitsBeside(width);

    internal static bool StackPostsStage(bool horizontalDock, double width, double bodyHeight, bool leftDock = false) =>
        StackPostsStage(horizontalDock ? ThreadPreviewSlot.Bottom : leftDock ? ThreadPreviewSlot.Left : ThreadPreviewSlot.Right,
            width, bodyHeight);

    internal static PostsStagePlacement ResolvePostsStage(ThreadPreviewSlot slot, bool splitEnabled, bool hasPreview,
        double width, double bodyHeight) =>
        !splitEnabled || !hasPreview || slot == ThreadPreviewSlot.None
            ? PostsStagePlacement.Hidden
            : StackPostsStage(slot, width, bodyHeight)
                ? PostsStagePlacement.Stacked
                : PostsStagePlacement.Beside;

    internal static bool Split(InspectorSplitMode mode, double previewWidth) => mode switch
    {
        InspectorSplitMode.On => previewWidth >= SplitOnWidth,
        InspectorSplitMode.Off => false,
        _ => previewWidth >= SplitAutoWidth
    };

    private const double StandardWindowWidth = 1380, WideWindowWidth = 1920;
    private const double StandardDockWidth = 480, WideDockWidth = 1000;

    internal static double DefaultDockWidth(double windowWidth)
    {
        double wideShare = Math.Clamp((windowWidth - StandardWindowWidth) / (WideWindowWidth - StandardWindowWidth), 0, 1);
        return Math.Round(StandardDockWidth + (WideDockWidth - StandardDockWidth) * wideShare);
    }

    internal static double MaximumDockWidth(double contentWidth) =>
        Math.Clamp(contentWidth - ListMinimumWidth - SplitGrip,
            Config.DownloadsInspectorDockWidthMinimum, Config.DownloadsInspectorDockWidthMaximum);
}
