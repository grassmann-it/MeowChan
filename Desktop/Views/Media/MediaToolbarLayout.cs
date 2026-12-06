using System;
using MeowChan.Desktop;

namespace MeowChan;

/// <summary>Width rules for the center raster column shared by the search and view groups.</summary>
internal static class MediaToolbarLayout
{
    internal const double ReducedWidth = 950;
    internal const double CompactWidth = 870;
    internal const double SearchMinWidth = 240, SearchMaxWidth = 690;
    internal const double SortMinWidth = 160, NarrowSortMinWidth = 120;
    internal const double GroupGap = WorkspaceMetrics.Space24;
    internal const double HorizontalMargin = WorkspaceMetrics.Space12;
    internal const double WindowMinimumWidth = 340;
    internal const double NarrowestWindowRowWidth = WindowMinimumWidth - 2 * HorizontalMargin;
    internal const double NarrowestRowWidth = 616;

    internal enum Level { Wide, Reduced, Compact }

    internal static Level For(double width) =>
        !double.IsFinite(width) || width <= 0 ? Level.Wide
        : width < CompactWidth ? Level.Compact
        : width < ReducedWidth ? Level.Reduced : Level.Wide;

    internal static bool ShowsSortLabel(Level level) => level != Level.Compact;

    internal static double SortMin(Level level) => level == Level.Compact ? NarrowSortMinWidth : SortMinWidth;

    internal static bool Fits(double width, double queryWidth, double viewWidth) =>
        SearchMinWidth + queryWidth + GroupGap + viewWidth <= width;
}
