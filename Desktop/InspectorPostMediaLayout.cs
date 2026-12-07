using System;
using System.Collections.Generic;
using Avalonia;

namespace MeowChan.Desktop;

/// <summary>One image of an opened post: its place inside the media area and, on the last strip tile, how many images stay hidden.</summary>
internal readonly record struct InspectorMediaCell(int Index, Rect Bounds, int HiddenAfter);

/// <summary>
/// MR-02: places the images of one opened post. One image takes the full width in its aspect ratio; two share two columns;
/// from three on the first is large and the rest sit in a strip of square tiles ("+n" on the last when more exist).
/// Pure geometry, so the rules are testable without a window.
/// </summary>
internal static class InspectorPostMediaLayout
{
    internal const double Gap = 4, StripTileMaximum = 88, DefaultAspect = 4d / 3d, DefaultVideoAspect = 16d / 9d;
    private const double AspectMinimum = .5, AspectMaximum = 2.4;

    /// <param name="aspects">Width divided by height per image; null or not positive means unknown.</param>
    /// <param name="width">Available width.</param>
    /// <param name="maxHeight">Upper bound for the large image (share of the visible list).</param>
    /// <param name="stripLimit">Tiles in the strip, at least one.</param>
    /// <param name="isVideo">Whether a cell keeps the video aspect ratio inside its allocated area.</param>
    internal static IReadOnlyList<InspectorMediaCell> Arrange(IReadOnlyList<double?> aspects, double width, double maxHeight, int stripLimit,
        Func<int, bool>? isVideo = null)
    {
        int count = aspects.Count;
        if (count == 0 || !(width > 0) || !(maxHeight > 0)) return Array.Empty<InspectorMediaCell>();
        List<InspectorMediaCell> cells = new(Math.Min(count, Math.Max(1, stripLimit) + 1));
        if (count == 1)
        {
            cells.Add(new(0, LargeCell(), 0));
            return cells;
        }
        if (count == 2)
        {
            double column = Math.Max(0, (width - Gap) / 2);
            double height = Math.Min(maxHeight, column / Math.Clamp(Mean(aspects[0], aspects[1]), 1, 1.6));
            for (int i = 0; i < count; i++)
            {
                double left = i * (column + Gap);
                Rect bounds = isVideo?.Invoke(i) == true
                    ? FitVideo(new Rect(left, 0, column, maxHeight), aspects[i])
                    : new Rect(left, 0, column, height);
                cells.Add(new(i, bounds, 0));
            }
            return cells;
        }
        Rect large = LargeCell();
        cells.Add(new(0, large, 0));
        AddStrip(cells, count, width, double.PositiveInfinity, stripLimit, large.Height);
        if (isVideo != null)
            for (int i = 1; i < cells.Count; i++)
                if (isVideo(i)) cells[i] = cells[i] with { Bounds = FitVideo(cells[i].Bounds, aspects[i]) };
        return cells;

        Rect LargeCell() => isVideo?.Invoke(0) == true
            ? FitVideo(new Rect(0, 0, width, maxHeight), aspects[0])
            : new Rect(0, 0, width, FitHeight(width, aspects[0], maxHeight));
    }

    internal static IReadOnlyList<InspectorMediaCell> ArrangeInline(IReadOnlyList<double?> aspects, double width, double height,
        int stripLimit, Func<int, bool> isVideo)
    {
        if (aspects.Count == 0 || width <= 0 || height <= 0) return Array.Empty<InspectorMediaCell>();
        List<InspectorMediaCell> cells = new();
        int largeCount = aspects.Count == 2 ? 2 : 1;
        double columnWidth = Math.Max(0, (width - Gap * (largeCount - 1)) / largeCount);
        double x = 0;
        for (int i = 0; i < largeCount; i++)
        {
            double aspect = aspects[i] ?? (isVideo(i) ? DefaultVideoAspect : DefaultAspect);
            double fittedWidth = Math.Min(columnWidth, height * aspect);
            cells.Add(new(i, new Rect(x, 0, fittedWidth, fittedWidth / aspect), 0));
            x += fittedWidth + Gap;
        }
        if (aspects.Count > 2)
        {
            Rect large = cells[0].Bounds;
            AddStrip(cells, aspects.Count, Math.Min(width, Math.Max(large.Width, StripTileMaximum)),
                StripTileMaximum, stripLimit, large.Height);
            for (int i = 1; i < cells.Count; i++)
                if (isVideo(i)) cells[i] = cells[i] with { Bounds = FitVideo(cells[i].Bounds, aspects[i]) };
        }
        return cells;
    }

    internal static double InlineHeight(double viewport, double header, int percent) =>
        Math.Max(0, viewport - header) * percent / 100;

    internal static IReadOnlyList<InspectorMediaCell> ArrangeInPane(int count, Size available, int stripLimit)
    {
        if (count == 0 || available.Width <= 0 || available.Height <= 0) return Array.Empty<InspectorMediaCell>();
        List<InspectorMediaCell> cells = new(Math.Min(count, Math.Max(1, stripLimit) + 1));
        int tiles = Math.Min(count - 1, Math.Max(1, stripLimit));
        double stripHeight = tiles == 0 || available.Height <= Gap ? 0
            : Math.Min(StripTileHeight(available.Width, tiles), (available.Height - Gap) / 3);
        double large = stripHeight > 0 ? Math.Max(0, available.Height - stripHeight - Gap) : available.Height;
        cells.Add(new(0, new Rect(0, 0, available.Width, large), 0));
        if (stripHeight > 0) AddStrip(cells, count, available.Width, stripHeight, stripLimit, large);
        return cells;
    }

    private static double StripTileHeight(double width, int tiles) =>
        Math.Min(StripTileMaximum, Math.Max(0, (width - Gap * (tiles - 1)) / tiles));

    private static void AddStrip(List<InspectorMediaCell> cells, int count, double width, double maxHeight, int stripLimit, double large)
    {
        int tiles = Math.Min(count - 1, Math.Max(1, stripLimit));
        double tile = Math.Min(maxHeight, StripTileHeight(width, tiles));
        for (int i = 0; i < tiles; i++)
            cells.Add(new(i + 1, new Rect(i * (tile + Gap), large + Gap, tile, tile), i == tiles - 1 ? count - 1 - tiles : 0));
    }

    /// <summary>Total height the cells need.</summary>
    internal static double Height(IReadOnlyList<InspectorMediaCell> cells)
    {
        double bottom = 0;
        foreach (InspectorMediaCell cell in cells) bottom = Math.Max(bottom, cell.Bounds.Bottom);
        return bottom;
    }

    internal static double? Aspect(int? width, int? height) =>
        width is > 0 && height is > 0 ? (double)width.Value / height.Value : null;

    internal static Rect FitVideo(Rect available, double? aspect)
    {
        double ratio = aspect is > 0 && double.IsFinite(aspect.Value) ? aspect.Value : DefaultVideoAspect;
        double width = Math.Min(available.Width, available.Height * ratio);
        return new Rect(available.X + (available.Width - width) / 2, available.Y, width, width / ratio);
    }

    private static double FitHeight(double width, double? aspect, double maxHeight) =>
        Math.Min(maxHeight, width / Clamp(aspect));

    private static double Mean(double? a, double? b) => (Clamp(a) + Clamp(b)) / 2;

    private static double Clamp(double? aspect) =>
        aspect is > 0 && double.IsFinite(aspect.Value) ? Math.Clamp(aspect.Value, AspectMinimum, AspectMaximum) : DefaultAspect;

    /// <summary>The maximum height of the large image: the setting's share of the visible list, never below a usable minimum.</summary>
    internal static double MaximumHeight(double viewportHeight, int percent) =>
        Math.Max(120, (viewportHeight > 0 ? viewportHeight : 480) * Math.Clamp(percent,
            Config.InspectorMediaHeightPercentMinimum, Config.InspectorMediaHeightPercentMaximum) / 100d);
}
