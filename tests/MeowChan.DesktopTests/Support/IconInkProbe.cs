using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace MeowChan.DesktopTests.Support;

internal static class IconInkProbe
{
    internal readonly record struct Ink(Rect Bounds, Point Centroid)
    {
        internal Point OpticalCenter => new((Bounds.Center.X + Centroid.X) / 2, (Bounds.Center.Y + Centroid.Y) / 2);
    }

    internal static Ink Measure(WriteableBitmap frame, Rect region, double scaling, WriteableBitmap? backdrop = null)
    {
        using SKBitmap pixels = Decode(frame);
        using SKBitmap? background = backdrop is null ? null : Decode(backdrop);
        return Measure(pixels, region, scaling, background);
    }

    internal static Ink Measure(SKBitmap frame, Rect region, double scaling, SKBitmap? backdrop = null)
    {
        int left = frame.Width, top = frame.Height, right = 0, bottom = 0;
        double weightedX = 0, weightedY = 0, weight = 0;
        for (int y = Math.Max(0, (int)Math.Floor(region.Top * scaling)); y < Math.Min(frame.Height, Math.Ceiling(region.Bottom * scaling)); y++)
        {
            for (int x = Math.Max(0, (int)Math.Floor(region.Left * scaling)); x < Math.Min(frame.Width, Math.Ceiling(region.Right * scaling)); x++)
            {
                double ink = Luminance(frame.GetPixel(x, y));
                if (backdrop is not null) ink = Math.Max(0, ink - Luminance(backdrop.GetPixel(x, y)));
                weight += ink;
                weightedX += (x + 0.5) * ink;
                weightedY += (y + 0.5) * ink;
                if (ink < 0.2) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
            }
        }

        Assert.True(right > left && bottom > top, $"No foreground pixels in {region} at scale {scaling}.");
        return new Ink(new Rect(left / scaling, top / scaling, (right - left) / scaling, (bottom - top) / scaling),
            new Point(weightedX / (weight * scaling), weightedY / (weight * scaling)));
    }

    private static double Luminance(SKColor pixel) =>
        (0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue) / 255 * (pixel.Alpha / 255d);

    private static SKBitmap Decode(WriteableBitmap frame)
    {
        using MemoryStream png = new();
        frame.Save(png);
        png.Position = 0;
        return SKBitmap.Decode(png) ?? throw new InvalidOperationException("The headless frame did not decode.");
    }
}
