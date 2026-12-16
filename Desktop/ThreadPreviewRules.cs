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

    internal static double EffectiveBesideStageWidth(double span, int stagePercent, double minStage, double minOther)
    {
        if (span <= 0) return 0;
        double maxStage = span - minOther;
        if (maxStage <= minStage) return Math.Max(0, minStage);
        return Math.Clamp(span * stagePercent / 100.0, minStage, maxStage);
    }

    internal static (double Min, double Max) ReachableBesideStageRange(double span, double minStage, double minOther,
        int minStagePercent, int maxStagePercent)
    {
        if (span <= 0) return (0, 0);
        double min = Math.Max(minStage, span * minStagePercent / 100.0);
        double max = Math.Min(span - minOther, span * maxStagePercent / 100.0);
        return max > min ? (min, max) : (min, min);
    }

    internal static int? StepBesideStagePercent(double span, int currentStagePercent, int direction,
        double keyStepPixels, double minStage, double minOther, int minStagePercent, int maxStagePercent)
    {
        if (direction == 0 || span <= 0) return null;
        var (min, max) = ReachableBesideStageRange(span, minStage, minOther, minStagePercent, maxStagePercent);
        if (max - min <= 0.01) return null;
        double currentWidth = Math.Clamp(span * currentStagePercent / 100.0, min, max);
        int stepPercent = Math.Max(1, (int)Math.Round(100 * keyStepPixels / span));
        double stepPixels = Math.Max(keyStepPixels, stepPercent * span / 100.0);
        double targetWidth = Math.Clamp(currentWidth + Math.Sign(direction) * stepPixels, min, max);
        if (Math.Abs(targetWidth - currentWidth) <= 0.01) return null;

        double rawPercent = 100 * targetWidth / span;
        int nextPercent = (int)Math.Round(rawPercent);
        if (direction > 0 && nextPercent <= currentStagePercent)
            nextPercent = (int)Math.Ceiling(rawPercent);
        else if (direction < 0 && nextPercent >= currentStagePercent)
            nextPercent = (int)Math.Floor(rawPercent);
        nextPercent = Math.Clamp(nextPercent, minStagePercent, maxStagePercent);

        double nextWidth = Math.Clamp(span * nextPercent / 100.0, min, max);
        if (direction > 0 ? nextWidth <= currentWidth + 0.01 : nextWidth >= currentWidth - 0.01)
            return null;
        return nextPercent;
    }

    internal static int? DragBesideStagePercent(double span, double startStageWidth, double stageDelta,
        int startStagePercent, int currentStagePercent, double minStage, double minOther,
        int minStagePercent, int maxStagePercent)
    {
        if (span <= 0) return null;
        var (min, max) = ReachableBesideStageRange(span, minStage, minOther, minStagePercent, maxStagePercent);
        if (max - min <= 0.01) return null;
        double clampedStart = Math.Clamp(startStageWidth, min, max);
        double targetWidth = Math.Clamp(clampedStart + stageDelta, min, max);
        if (Math.Abs(targetWidth - clampedStart) <= 0.01)
            return currentStagePercent == startStagePercent ? null : startStagePercent;
        double rawPercent = 100 * targetWidth / span;
        int percent = (int)Math.Round(rawPercent);
        if (targetWidth > clampedStart + 0.01 && percent <= startStagePercent)
            percent = (int)Math.Ceiling(rawPercent);
        else if (targetWidth < clampedStart - 0.01 && percent >= startStagePercent)
            percent = (int)Math.Floor(rawPercent);
        return Math.Clamp(percent, minStagePercent, maxStagePercent);
    }

    internal static int? ExtremeBesideStagePercent(double span, int currentStagePercent, bool toMaximum,
        double minStage, double minOther, int minStagePercent, int maxStagePercent)
    {
        if (span <= 0) return null;
        var (min, max) = ReachableBesideStageRange(span, minStage, minOther, minStagePercent, maxStagePercent);
        if (max - min <= 0.01) return null;
        double currentWidth = Math.Clamp(span * currentStagePercent / 100.0, min, max);
        if (toMaximum ? currentWidth >= max - 0.01 : currentWidth <= min + 0.01) return null;
        return toMaximum ? maxStagePercent : minStagePercent;
    }
}
