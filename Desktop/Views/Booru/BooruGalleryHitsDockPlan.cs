using System;
using MeowChan.Desktop.Controls;
using static MeowChan.Desktop.Controls.GalleryFilmstripPlan;

namespace MeowChan.Desktop.Booru;

internal readonly record struct BooruGalleryHitsDockPlan(int Columns, double CellWidth, double CellHeight, double RowGap)
{
    internal const double Inset = WorkspaceMetrics.Space8, Gap = WorkspaceMetrics.Space4, MinimumTile = 80, ListHeight = 52, ListPicture = 44;
    internal const double GripHeight = WorkspaceMetrics.Space8;
    internal const double HeaderHeight = DockStageMetrics.SectionHeaderHeight + WorkspaceMetrics.Space4;
    internal const double DetailsMinimum = 200;
    internal const int OverscanRows = 2, MaximumBitmaps = 64, MaximumDecodeEdge = 256;

    internal double RowStride => CellHeight + RowGap;

    internal int WholeRows(double viewport) =>
        RowStride <= 0 ? 1 : Math.Max(1, (int)Math.Floor((Math.Max(0, viewport) + RowGap) / RowStride));

    internal double MaximumWholeRowOffset(int count, double viewport)
    {
        if (count <= 0 || viewport <= 0) return 0;
        double extent = Extent(count);
        if (extent <= viewport) return 0;
        if (CellHeight > viewport) return Math.Max(0, extent - viewport);
        int totalRows = 1 + (count - 1) / Columns;
        return Math.Max(0, (totalRows - WholeRows(viewport)) * RowStride);
    }

    internal double ScrollExtent(int count, double viewport)
    {
        double extent = Extent(count);
        if (count <= 0 || viewport <= 0 || extent <= viewport || CellHeight > viewport) return extent;
        return Math.Max(extent, viewport + MaximumWholeRowOffset(count, viewport));
    }

    internal static BooruGalleryHitsDockPlan ForWidth(double width, BooruGalleryDockView view, MediaTileSize size = MediaTileSize.Medium)
    {
        double content = Math.Max(0, width - 2 * Inset);
        if (view == BooruGalleryDockView.List) return new(1, content, ListHeight, 0);
        double tile = size switch { MediaTileSize.Small => 60, MediaTileSize.Large => 116, _ => MinimumTile };
        int columns = Math.Max(size == MediaTileSize.Large ? 1 : 2, (int)Math.Floor((content + Gap) / (tile + Gap)));
        double edge = Math.Max(1, (content - (columns - 1) * Gap) / columns);
        return new(columns, edge, edge, Gap);
    }

    internal double Extent(int count) => count <= 0 ? 0 : (1 + (count - 1) / Columns) * RowStride - RowGap;
    internal double Top(int index) => index / Columns * RowStride;
    internal double Left(int index) => Inset + index % Columns * (CellWidth + Gap);

    internal TileRange VisibleRows(double offset, double viewport, int count)
    {
        if (count <= 0 || viewport <= 0 || offset >= Extent(count)) return TileRange.Empty;
        double start = Math.Max(0, offset);
        int first = (int)Math.Floor(start / RowStride);
        if (start - first * RowStride >= CellHeight) first++;
        int last = Math.Min((count - 1) / Columns, (int)Math.Ceiling((start + viewport) / RowStride) - 1);
        return new(first, last);
    }

    internal TileRange Items(TileRange rows, int count, int overscan = 0) => rows.IsEmpty ? TileRange.Empty
        : new(Math.Max(0, rows.First - overscan) * Columns, Math.Min(count, (rows.Last + 1 + overscan) * Columns) - 1);

    internal static TileRange DecodeWindow(TileRange realized, TileRange visible, int edge, long budgetBytes)
    {
        int capacity = (int)Math.Min(MaximumBitmaps, budgetBytes / (4L * edge * edge));
        if (capacity <= 0 || visible.IsEmpty) return TileRange.Empty;
        if (realized.Count <= capacity) return realized;
        int first = Math.Clamp(visible.First + (visible.Count - capacity) / 2, realized.First, realized.Last - capacity + 1);
        return new(first, first + capacity - 1);
    }

    internal double RevealOffset(int index, double offset, double viewport, int count)
    {
        if (count <= 0 || index < 0 || viewport <= 0) return 0;
        int row = Math.Clamp(index, 0, count - 1) / Columns;
        double top = row * RowStride;
        double bottom = top + CellHeight;
        double maxOffset = MaximumWholeRowOffset(count, viewport);
        if (CellHeight > viewport || top < offset)
            return Math.Clamp(top, 0, maxOffset);
        if (bottom > offset + viewport)
        {
            int firstRow = Math.Max(0, row - WholeRows(viewport) + 1);
            return Math.Clamp(firstRow * RowStride, 0, maxOffset);
        }
        return Math.Clamp(offset, 0, maxOffset);
    }

    internal static (double Height, bool ForcedCollapsed) ClampHeight(double saved, double column,
        double detailsMin = DetailsMinimum, double min = Config.BooruGalleryDockHeightMinimum)
    {
        double room = column - GripHeight - detailsMin;
        return room < min
            ? (HeaderHeight, true)
            : (Math.Clamp(saved, min, Math.Min(room, Config.BooruGalleryDockHeightMaximum)), false);
    }

    internal static (double Height, bool Collapsed) Snap(double raw, double column)
    {
        var fit = ClampHeight(raw, column);
        return (fit.Height, !fit.ForcedCollapsed && raw < Config.BooruGalleryDockHeightMinimum - DetailsDockRules.Magnet);
    }
}
