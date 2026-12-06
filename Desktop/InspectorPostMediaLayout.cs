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
    internal const double Gap = 4, StripTileMaximum = 88, DefaultAspect = 4d / 3d;
    private const double AspectMinimum = .5, AspectMaximum = 2.4;

    /// <param name="aspects">Width divided by height per image; null or not positive means unknown.</param>
    /// <param name="width">Available width.</param>
    /// <param name="maxHeight">Upper bound for the large image (share of the visible list).</param>
    /// <param name="stripLimit">Tiles in the strip, at least one.</param>
    internal static IReadOnlyList<InspectorMediaCell> Arrange(IReadOnlyList<double?> aspects, double width, double maxHeight, int stripLimit)
    {
        int count = aspects.Count;
        if (count == 0 || !(width > 0) || !(maxHeight > 0)) return Array.Empty<InspectorMediaCell>();
        List<InspectorMediaCell> cells = new(Math.Min(count, Math.Max(1, stripLimit) + 1));
        if (count == 1)
        {
            cells.Add(new(0, new Rect(0, 0, width, FitHeight(width, aspects[0], maxHeight)), 0));
            return cells;
        }
        if (count == 2)
        {
            double column = Math.Max(0, (width - Gap) / 2);
            double height = Math.Min(maxHeight, column / Math.Clamp(Mean(aspects[0], aspects[1]), 1, 1.6));
            cells.Add(new(0, new Rect(0, 0, column, height), 0));
            cells.Add(new(1, new Rect(column + Gap, 0, column, height), 0));
            return cells;
        }
        double large = FitHeight(width, aspects[0], maxHeight);
        cells.Add(new(0, new Rect(0, 0, width, large), 0));
        AddStrip(cells, count, width, double.PositiveInfinity, stripLimit, large);
        return cells;
    }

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
