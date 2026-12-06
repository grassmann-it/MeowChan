using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits whole numbers and labels into one footer line. The button exposes all values in its tooltip.</summary>
public sealed class FooterStatisticsLine : Panel
{
    private const double Gap = WorkspaceMetrics.Space8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            child.Measure(Size.Infinity);
            width += (width > 0 ? Gap : 0) + NaturalWidth(child);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        double compactWidth = Children.Where(child => child.IsVisible).Sum(child => CompactWidth(child) + Gap) - Gap;
        double labelRoom = Math.Max(0, finalSize.Width - compactWidth);
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            double width = CompactWidth(child);
            if (child is GalleryToolbarActionContent metric)
            {
                metric.ShowLabel = metric.AllowLabel && metric.LabelWidth <= labelRoom;
                if (metric.ShowLabel)
                {
                    width += metric.LabelWidth;
                    labelRoom -= metric.LabelWidth;
                }
            }
            double left = x + (x > 0 ? Gap : 0);
            bool fits = left + width <= finalSize.Width;
            child.Opacity = fits ? 1 : 0;
            child.Arrange(fits ? new Rect(left, 0, width, finalSize.Height) : default);
            if (fits) x = left + width;
        }
        return finalSize;
    }

    private static double CompactWidth(Control child) =>
        child is GalleryToolbarActionContent metric ? metric.Icon.DesiredSize.Width : child.DesiredSize.Width;

    private static double NaturalWidth(Control child) => CompactWidth(child)
        + (child is GalleryToolbarActionContent { AllowLabel: true } metric ? metric.LabelWidth : 0);
}
