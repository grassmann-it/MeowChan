using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using SkiaSharp;
using GlyphPath = Avalonia.Controls.Shapes.Path;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class AffordanceGeometryTests
{
    [Theory]
    [InlineData(400, 1)]
    [InlineData(1280, 2)]
    [InlineData(1920, 2)]
    public void ChevronInkIsCenteredOnTheLabelInBothStates(int width, int scale) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TextBlock menuLabel = new() { Text = "Thread", VerticalAlignment = VerticalAlignment.Center };
            TextBlock rowLabel = new() { Text = "References", VerticalAlignment = VerticalAlignment.Center };
            GlyphPath menu = WorkspaceIcons.CreateChevron();
            GlyphPath row = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
            StackPanel surface = new()
            {
                Width = width,
                Children = { Line(menuLabel, menu), Line(rowLabel, row) }
            };
            Window window = new()
            {
                Width = width,
                Height = 160,
                Classes = { MotionPolicy.OffClass },
                Content = surface
            };
            try
            {
                window.Show();
                foreach (bool open in new[] { false, true })
                {
                    WorkspaceIcons.SetChevronExpanded(menu, open);
                    WorkspaceIcons.SetChevronExpanded(row, open);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();

                    using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size, scale), new Vector(96 * scale, 96 * scale));
                    bitmap.Render(surface);
                    using MemoryStream stream = new();
                    bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    stream.Position = 0;
                    using SKBitmap pixels = SKBitmap.Decode(stream);
                    AssertCentered(menuLabel, menu, pixels);
                    AssertCentered(rowLabel, row, pixels);
                    Assert.InRange((Direction(menu) - (open ? new Point(-1, 0) : new Point(1, 0))).Length, 0, 0.00001);
                    Assert.InRange((Direction(row) - (open ? new Point(0, 1) : new Point(1, 0))).Length, 0, 0.00001);
                }
            }
            finally { window.Close(); }

            void AssertCentered(TextBlock label, GlyphPath chevron, SKBitmap pixels)
            {
                Assert.Equal(new Size(12, 12), chevron.Bounds.Size);
                Assert.Equal(1.5, chevron.StrokeThickness);
                Point center = chevron.TranslatePoint(new Point(6, 6), surface)!.Value;
                Point labelEdge = label.TranslatePoint(new Point(label.Bounds.Width, label.Bounds.Height / 2), surface)!.Value;
                Assert.Equal(6, center.X - 6 - labelEdge.X, 0.5);

                int first = int.MaxValue, last = -1;
                for (int y = (int)Math.Ceiling((center.Y - 6) * scale); y < (center.Y + 6) * scale; y++)
                {
                    for (int x = (int)Math.Ceiling((center.X - 6) * scale); x < (center.X + 6) * scale; x++)
                    {
                        if (pixels.GetPixel(x, y).Alpha < 64) continue;
                        first = Math.Min(first, y);
                        last = Math.Max(last, y);
                    }
                }
                Assert.True(last >= first, "The chevron rendered no ink.");
                Assert.Equal(labelEdge.Y, (first + last + 1) / (2d * scale), 0.5);
            }
        });

    private static StackPanel Line(TextBlock label, GlyphPath glyph)
    {
        glyph.Margin = new Thickness(WorkspaceIcons.ChevronGap, 0, 0, 0);
        glyph.Stroke = Brushes.Black;
        return new StackPanel { Height = 28, Orientation = Orientation.Horizontal, Children = { label, glyph } };
    }

    private static Point Direction(GlyphPath glyph) =>
        (glyph.RenderTransform?.Value ?? Matrix.Identity).Transform(new Point(1, 0));
}
