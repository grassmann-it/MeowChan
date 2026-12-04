using System;
using Avalonia;

namespace MeowChan;

internal readonly record struct MediaComparisonPane(Size Viewport, Size Image)
{
    internal Size AtZoom(double zoom)
    {
        if (Image.Width <= 0 || Image.Height <= 0 || Viewport.Width <= 0 || Viewport.Height <= 0) return default;
        double scale = zoom * Math.Min(Viewport.Width / Image.Width, Viewport.Height / Image.Height);
        return new Size(Image.Width * scale, Image.Height * scale);
    }
}

// One point in EXIF-oriented image coordinates (0–1) stays at the center of both panes.
internal readonly record struct MediaComparisonView(double Zoom, Point Center)
{
    internal const double MaximumZoom = 16;
    internal static MediaComparisonView Fit => new(1, new Point(.5, .5));

    internal MediaComparisonView ZoomBy(double factor, MediaComparisonPane pane, Point anchor)
    {
        double zoom = Math.Clamp(Zoom * factor, 1, MaximumZoom);
        Size previous = pane.AtZoom(Zoom), next = pane.AtZoom(zoom);
        if (previous.Width <= 0 || previous.Height <= 0) return this;
        return new MediaComparisonView(zoom, new Point(
            Center.X + anchor.X * (1 / previous.Width - 1 / next.Width),
            Center.Y + anchor.Y * (1 / previous.Height - 1 / next.Height)));
    }

    internal MediaComparisonView Pan(MediaComparisonPane pane, Vector delta)
    {
        Size size = pane.AtZoom(Zoom);
        if (size.Width <= 0 || size.Height <= 0) return this;
        return this with { Center = new Point(Center.X - delta.X / size.Width, Center.Y - delta.Y / size.Height) };
    }

    internal MediaComparisonView Clamp(MediaComparisonPane left, MediaComparisonPane right)
    {
        Size a = left.AtZoom(Zoom), b = right.AtZoom(Zoom);
        if (a.Width <= 0 || b.Width <= 0 || a.Height <= 0 || b.Height <= 0) return this;
        double edgeX = Math.Min(.5, Math.Max(left.Viewport.Width / a.Width, right.Viewport.Width / b.Width) / 2);
        double edgeY = Math.Min(.5, Math.Max(left.Viewport.Height / a.Height, right.Viewport.Height / b.Height) / 2);
        return this with { Center = new Point(
            Math.Clamp(Center.X, edgeX, 1 - edgeX),
            Math.Clamp(Center.Y, edgeY, 1 - edgeY)) };
    }

    internal Rect Place(MediaComparisonPane pane)
    {
        Size size = pane.AtZoom(Zoom);
        return new Rect(pane.Viewport.Width / 2 - Center.X * size.Width,
            pane.Viewport.Height / 2 - Center.Y * size.Height, size.Width, size.Height);
    }
}

/// <summary>
/// P-088: how many physical pixels a comparison pane needs. The first decode is made at the pane's physical size (not a fixed
/// 4096² per pane); zooming in asks for a sharper decode once the image is drawn larger than its decoded pixels, up to the source
/// size (the decoder also keeps its own pixel ceiling), so 1:1 detail stays as sharp as before.
/// </summary>
internal static class MediaComparisonDecode
{
    /// <summary>Used before the panes have a size (no layout yet): the former fixed bound.</summary>
    internal const double FallbackPixels = 4096;
    /// <summary>A decode that is at most this much smaller than the drawn size still counts as sharp (rounding, fractional DPI).</summary>
    internal const double Tolerance = 1.02;

    /// <summary>Physical pixels of the image drawn at <paramref name="zoom"/> in <paramref name="pane"/>; zero without a size.</summary>
    internal static Size Needed(MediaComparisonPane pane, double zoom, double renderScaling)
    {
        Size drawn = pane.AtZoom(zoom);
        double scaling = double.IsFinite(renderScaling) && renderScaling > 0 ? renderScaling : 1;
        return new Size(drawn.Width * scaling, drawn.Height * scaling);
    }

    /// <summary>The first decode of a pane: its physical viewport, or the former fixed bound while it has no size yet.</summary>
    internal static Size Initial(Size viewport, double renderScaling)
    {
        double scaling = double.IsFinite(renderScaling) && renderScaling > 0 ? renderScaling : 1;
        return viewport.Width >= 1 && viewport.Height >= 1
            ? new Size(viewport.Width * scaling, viewport.Height * scaling)
            : new Size(FallbackPixels, FallbackPixels);
    }

    /// <summary>
    /// Whether a sharper decode is worth it: the drawn size exceeds the decoded pixels and the decode is still smaller than the
    /// source (a source-sized decode cannot get sharper).
    /// </summary>
    internal static bool NeedsSharper(PixelSize decoded, Size source, Size needed)
    {
        if (decoded.Width <= 0 || decoded.Height <= 0 || needed.Width <= 0 || needed.Height <= 0) return false;
        bool belowSource = decoded.Width < source.Width || decoded.Height < source.Height;
        bool blurred = needed.Width > decoded.Width * Tolerance || needed.Height > decoded.Height * Tolerance;
        return belowSource && blurred;
    }
}
