using Avalonia;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;
using MeowChan.DesktopTests.Support;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class IconAssetAuditTests
{
    [Fact]
    public void ChevronRolesAreCenteredInTheirSourceRaster()
    {
        string[] roles = IconCatalog.GlyphRoles.Where(WorkspaceIcons.IsChevron).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["chevron-down", "chevron-left", "chevron-right", "chevron-up"], roles);
        AssertCentered(roles);
    }

    [Fact]
    public void TransferAndStorageRolesAreCenteredInTheirSourceRaster() =>
        AssertCentered(["activity", "hard-drive"]);

    private static void AssertCentered(IEnumerable<string> roles)
    {
        const int scale = 16;
        const int size = 16;
        using SKPaint paint = new()
        {
            Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, StrokeWidth = 1.5f
        };
        foreach (string role in roles)
        {
            using SKPath path = SKPath.ParseSvgPathData(IconCatalog.Glyph(role).Data);
            using SKBitmap bitmap = new(size * scale, size * scale);
            using (SKCanvas canvas = new(bitmap))
            {
                canvas.Clear(SKColors.Black);
                canvas.Scale(scale);
                canvas.DrawPath(path, paint);
            }

            IconInkProbe.Ink ink = IconInkProbe.Measure(bitmap, new Rect(0, 0, size, size), scale);
            Assert.InRange(ink.Bounds.Center.X, 7.75, 8.25);
            Assert.InRange(ink.Bounds.Center.Y, 7.75, 8.25);
            Assert.InRange(ink.OpticalCenter.X, 7.5, 8.5);
            Assert.InRange(ink.OpticalCenter.Y, 7.5, 8.5);
        }
    }
}
