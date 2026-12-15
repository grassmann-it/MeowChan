using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;
using SkiaSharp;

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
            IconGlyph menu = WorkspaceIcons.CreateChevron(compact: true);
            IconGlyph row = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight, compact: true);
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
                    menu.Role = open ? WorkspaceIcons.ChevronUp : WorkspaceIcons.ChevronDown;
                    row.Role = open ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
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
                    Assert.Equal(open ? WorkspaceIcons.ChevronUp : WorkspaceIcons.ChevronDown, menu.Role);
                    Assert.Equal(open ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight, row.Role);
                }
            }
            finally { window.Close(); }

            void AssertCentered(TextBlock label, IconGlyph chevron, SKBitmap pixels)
            {
                Assert.Equal(new Size(12, 12), chevron.Bounds.Size);
                Assert.Equal(1.5, Assert.IsType<Avalonia.Controls.Shapes.Path>(chevron.Child).StrokeThickness);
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

    private static StackPanel Line(TextBlock label, IconGlyph glyph)
    {
        glyph.Margin = new Thickness(WorkspaceMetrics.IconTextGap, 0, 0, 0);
        glyph.Foreground = Brushes.Black;
        return new StackPanel { Height = 28, Orientation = Orientation.Horizontal, Children = { label, glyph } };
    }

}
