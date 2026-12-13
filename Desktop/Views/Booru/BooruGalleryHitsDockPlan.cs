using System;
using MeowChan.Desktop.Controls;
using static MeowChan.Desktop.Controls.GalleryFilmstripPlan;

namespace MeowChan.Desktop.Booru;

internal readonly record struct BooruGalleryHitsDockPlan(int Columns, double CellWidth, double CellHeight, double RowGap)
{
    internal const double Inset = 8, Gap = 4, MinimumTile = 80, ListHeight = 52, ListPicture = 44;
    internal const double DetailsMinimum = 200;
    internal const int OverscanRows = 2, MaximumBitmaps = 64, MaximumDecodeEdge = 256;

    internal double RowStride => CellHeight + RowGap;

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
        double top = Top(index);
        double bottom = top + CellHeight;
        double target = top < offset || CellHeight > viewport ? top : Math.Max(offset, bottom - viewport);
        return Math.Clamp(target, 0, Math.Max(0, Extent(count) - viewport));
    }

    internal static (double Height, bool ForcedCollapsed) ClampHeight(double saved, double column,
        double detailsMin = DetailsMinimum, double min = Config.BooruGalleryDockHeightMinimum)
    {
        double room = column - DetailsDockRules.Grip - detailsMin;
        return room < min
            ? (DetailsDockRules.Head, true)
            : (Math.Clamp(saved, min, Math.Min(room, Config.BooruGalleryDockHeightMaximum)), false);
    }

    internal static (double Height, bool Collapsed) Snap(double raw, double column)
    {
        var fit = ClampHeight(raw, column);
        return (fit.Height, !fit.ForcedCollapsed && raw < Config.BooruGalleryDockHeightMinimum - DetailsDockRules.Magnet);
    }
}
