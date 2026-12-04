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
