using System;
using System.Collections.Generic;
using Avalonia;

namespace MeowChan.Desktop;

/// <summary>One image of an opened post: its place inside the media area and, on legacy truncated strips, how many images stay hidden.</summary>
internal readonly record struct InspectorMediaCell(int Index, Rect Bounds, int HiddenAfter);

/// <summary>
/// Places the media of one post: one medium takes the full width in its aspect ratio; from two media on, one large medium spans the
/// full post width above a horizontal scrollable filmstrip containing all media of the post (including the first).
/// Pure geometry, so the rules are testable without a window.
/// </summary>
internal static class InspectorPostMediaLayout
{
    internal const double Gap = 4, StripTileMaximum = 88, DefaultAspect = 4d / 3d, DefaultVideoAspect = 16d / 9d;
    internal const double FilmstripHeightDefault = 48, FilmstripHeightMinimum = 32, FilmstripHeightMaximum = 96;
    internal const double FilmstripTileAspect = 4d / 3d, FilmstripItemPadding = 2;
    internal const int FilmstripPreload = 2, FilmstripFallbackVisible = 8;
    private const double AspectMinimum = .5, AspectMaximum = 2.4;
    private const double MinimumPostTextWidth = 360, MinimumPostMediaWidth = 272, SwitchAllowance = 16;
    internal const double PostColumnGap = WorkspaceMetrics.Space12;

    internal static bool PostTextBeside(double width, bool wasBeside) =>
        double.IsFinite(width) && width >= MinimumPostMediaWidth + PostColumnGap + MinimumPostTextWidth
            + (wasBeside ? 0 : SwitchAllowance);

    internal static double PostMediaColumnLimit(double width) =>
        Math.Min(PostLandscapeWidth(width), width - MinimumPostTextWidth - PostColumnGap);

    internal static double PostLandscapeWidth(double width) => width * .6;

    // The reader uses 44 em for about 80 characters. Reserve about 90 here.
    internal static double PostReadingWidth(double fontSize) => Math.Max(MinimumPostTextWidth, fontSize * 49.5);

    internal static double StackedMediaRoom(double viewport, double textHeight) =>
        Math.Max(0, viewport - Math.Min(textHeight, viewport / 2));

    internal static double ClampFilmstripHeight(double height) => double.IsFinite(height)
        ? Math.Clamp(Math.Round(height), FilmstripHeightMinimum, FilmstripHeightMaximum)
        : FilmstripHeightDefault;

    internal static double FilmstripTileWidth(double tileHeight) =>
        Math.Round(ClampFilmstripHeight(tileHeight) * FilmstripTileAspect);

    internal static double FilmstripBandHeight(double tileHeight) =>
        ClampFilmstripHeight(tileHeight) + 2 * FilmstripItemPadding;

    internal static double FilmstripTilePitch(double tileHeight) =>
        FilmstripTileWidth(tileHeight) + 2 * FilmstripItemPadding + Gap;

    /// <summary>
    /// Computes the inclusive-start and length of filmstrip thumbnail indices that should hold decoded bitmaps for the current
    /// horizontal viewport. Offscreen thumbnails stay undecoded and release their memory budget leases.
    /// </summary>
    internal static (int Start, int Count) VisibleFilmstripRange(int total, double scrollOffset, double viewportWidth,
        double tileHeight, int selectedIndex, int preload = FilmstripPreload, int fallbackVisible = FilmstripFallbackVisible)
    {
        if (total <= 0) return (0, 0);
        int clampedSelected = Math.Clamp(selectedIndex, 0, total - 1);
        double pitch = FilmstripTilePitch(tileHeight);
        if (!(viewportWidth > 0) || !double.IsFinite(viewportWidth) || !(pitch > 0))
        {
            int count = Math.Min(total, Math.Max(1, fallbackVisible));
            int start = Math.Clamp(clampedSelected - count / 2, 0, total - count);
            return (start, count);
        }
        double offset = Math.Max(0, double.IsFinite(scrollOffset) ? scrollOffset : 0);
        int extra = Math.Max(0, preload);
        int first = Math.Clamp((int)Math.Floor(offset / pitch) - extra, 0, total - 1);
        int last = Math.Clamp((int)Math.Ceiling((offset + viewportWidth) / pitch) + extra - 1, first, total - 1);
        return (first, last - first + 1);
    }

    /// <param name="aspects">Width divided by height per medium; null or not positive means unknown.</param>
    /// <param name="width">Available width.</param>
    /// <param name="maxHeight">Upper bound for the large medium (share of the visible list).</param>
    /// <param name="stripLimit">Retained for caller compatibility; the horizontal filmstrip holds all media of the post.</param>
    /// <param name="isVideo">Whether a cell keeps the video aspect ratio inside its allocated area.</param>
    /// <param name="filmstripHeight">Height of each filmstrip thumbnail in DIPs.</param>
    internal static IReadOnlyList<InspectorMediaCell> Arrange(IReadOnlyList<double?> aspects, double width, double maxHeight,
        int stripLimit = Config.InspectorMediaStripDefault, Func<int, bool>? isVideo = null, double filmstripHeight = FilmstripHeightDefault)
    {
        _ = stripLimit;
        int count = aspects.Count;
        if (count == 0 || !(width > 0) || !(maxHeight > 0)) return Array.Empty<InspectorMediaCell>();
        Rect large = isVideo?.Invoke(0) == true
            ? FitVideo(new Rect(0, 0, width, maxHeight), aspects[0])
            : new Rect(0, 0, width, FitHeight(width, aspects[0], maxHeight));
        if (count == 1) return [new(0, large, 0)];

        List<InspectorMediaCell> cells = new(1 + count) { new(0, large, 0) };
        AddFilmstrip(cells, count, large.Bottom, ClampFilmstripHeight(filmstripHeight));
        return cells;
    }

    internal static IReadOnlyList<InspectorMediaCell> ArrangeInline(IReadOnlyList<double?> aspects, double width, double height,
        int stripLimit, Func<int, bool> isVideo, double filmstripHeight = FilmstripHeightDefault)
    {
        _ = stripLimit;
        int count = aspects.Count;
        if (count == 0 || width <= 0 || height <= 0) return Array.Empty<InspectorMediaCell>();
        double aspect = InlineAspect(aspects[0], isVideo(0));
        double fittedWidth = Math.Min(width, height * aspect);
        if (count == 1) return [new(0, new Rect(0, 0, fittedWidth, fittedWidth / aspect), 0)];

        Rect large = isVideo(0)
            ? FitVideo(new Rect(0, 0, width, height), aspects[0])
            : new Rect(0, 0, width, Math.Min(height, width / Clamp(aspects[0])));
        List<InspectorMediaCell> cells = new(1 + count) { new(0, large, 0) };
        AddFilmstrip(cells, count, large.Bottom, ClampFilmstripHeight(filmstripHeight));
        return cells;
    }

    internal static double InlineHeight(double viewport, double header, int percent) =>
        Math.Max(0, viewport - header) * Math.Clamp(percent,
            Config.InspectorMediaHeightPercentMinimum, Config.InspectorMediaHeightPercentMaximum) / 100;

    internal static IReadOnlyList<InspectorMediaCell> ArrangeInPane(int count, Size available, int stripLimit = Config.InspectorMediaStripDefault,
        double filmstripHeight = FilmstripHeightDefault)
    {
        _ = stripLimit;
        if (count == 0 || available.Width <= 0 || available.Height <= 0) return Array.Empty<InspectorMediaCell>();
        if (count == 1) return [new(0, new Rect(0, 0, available.Width, available.Height), 0)];

        double tileHeight = ClampFilmstripHeight(filmstripHeight);
        double stripHeight = available.Height <= Gap ? 0 : Math.Min(tileHeight, (available.Height - Gap) / 3);
        double largeHeight = stripHeight > 0 ? Math.Max(0, available.Height - stripHeight - Gap) : available.Height;
        List<InspectorMediaCell> cells = new(1 + count) { new(0, new Rect(0, 0, available.Width, largeHeight), 0) };
        if (stripHeight > 0) AddFilmstrip(cells, count, largeHeight, stripHeight);
        return cells;
    }

    private static void AddFilmstrip(List<InspectorMediaCell> cells, int count, double largeBottom, double tileHeight)
    {
        double height = Math.Max(1, double.IsFinite(tileHeight) ? tileHeight : FilmstripHeightDefault);
        double tileWidth = Math.Round(height * FilmstripTileAspect);
        double y = largeBottom + Gap;
        for (int i = 0; i < count; i++)
            cells.Add(new(i, new Rect(i * (tileWidth + Gap), y, tileWidth, height), 0));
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

    internal static double InlineAspect(double? aspect, bool video) =>
        aspect is > 0 && double.IsFinite(aspect.Value) ? aspect.Value : video ? DefaultVideoAspect : DefaultAspect;

    internal static Rect FitVideo(Rect available, double? aspect)
    {
        double ratio = aspect is > 0 && double.IsFinite(aspect.Value) ? aspect.Value : DefaultVideoAspect;
        double width = Math.Min(available.Width, available.Height * ratio);
        return new Rect(available.X + (available.Width - width) / 2, available.Y, width, width / ratio);
    }

    private static double FitHeight(double width, double? aspect, double maxHeight) =>
        Math.Min(maxHeight, width / Clamp(aspect));

    private static double Clamp(double? aspect) =>
        aspect is > 0 && double.IsFinite(aspect.Value) ? Math.Clamp(aspect.Value, AspectMinimum, AspectMaximum) : DefaultAspect;
}
