using System;

namespace MeowChan;

internal enum ThreadPreviewSlot { None, Right, Bottom }

internal static class ThreadPreviewRules
{
    internal const double NarrowWidth = 1120;
    internal const double SplitAutoWidth = 600;
    internal const double SplitPostsMinimum = 240, SplitMediaMinimum = 300, SplitGrip = 6;
    internal const double ListMinimumWidth = 480;

    internal static ThreadPreviewSlot Resolve(ThreadPreviewPlacement placement, double windowWidth, bool detailsOpen, bool watcherTab) =>
        !detailsOpen || watcherTab ? ThreadPreviewSlot.None : placement switch
        {
            ThreadPreviewPlacement.Bottom => ThreadPreviewSlot.Bottom,
            ThreadPreviewPlacement.Right => ThreadPreviewSlot.Right,
            _ => windowWidth > 0 && windowWidth < NarrowWidth ? ThreadPreviewSlot.Bottom : ThreadPreviewSlot.Right
        };

    internal static bool Split(InspectorSplitMode mode, double previewWidth) => mode switch
    {
        InspectorSplitMode.On => previewWidth >= SplitPostsMinimum + SplitGrip + SplitMediaMinimum,
        InspectorSplitMode.Off => false,
        _ => previewWidth >= SplitAutoWidth
    };

    internal static double MaximumDockWidth(double contentWidth) =>
        Math.Clamp(contentWidth - ListMinimumWidth - SplitGrip,
            Config.DownloadsInspectorDockWidthMinimum, Config.DownloadsInspectorDockWidthMaximum);
}
