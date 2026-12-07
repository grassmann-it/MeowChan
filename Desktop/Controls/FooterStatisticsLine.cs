using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits whole items into one footer line. A chip's number takes precedence over its optional label.</summary>
public sealed class FooterStatisticsLine : Panel
{
    private const double Gap = WorkspaceMetrics.Space8;
    private readonly List<(Control Child, double Compact, double Full)> _items = [];

    internal double CompactWidth { get; private set; }
    internal double FirstItemWidth => Children.FirstOrDefault(child => child.IsVisible)?.DesiredSize.Width ?? 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        _items.Clear();
        double width = 0, height = 0;
        CompactWidth = 0;
        foreach (Control child in Children)
        {
            if (!child.IsVisible) continue;
            double compact, full;
            if (child is Button { Content: FooterStatisticsLine chip } button)
            {
                chip.Measure(Size.Infinity);
                double insets = button.Padding.Left + button.Padding.Right + button.BorderThickness.Left + button.BorderThickness.Right;
                compact = chip.FirstItemWidth + insets;
                full = chip.CompactWidth + insets;
            }
            else
            {
                child.Measure(Size.Infinity);
                compact = full = child.DesiredSize.Width;
            }
            _items.Add((child, compact, full));
            CompactWidth += (CompactWidth > 0 ? Gap : 0) + compact;
            width += (width > 0 ? Gap : 0) + full;
        }
        foreach (var (child, _, slotWidth) in Fit(availableSize.Width))
        {
            if (child is Button) child.Measure(new Size(slotWidth, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, left, width) in Fit(finalSize.Width))
        {
            bool fits = width > 0;
            child.Opacity = fits ? 1 : 0;
            if (child is Button) child.IsHitTestVisible = child.Focusable = fits;
            child.Arrange(fits ? new Rect(left, 0, width, finalSize.Height) : default);
        }
        return finalSize;
    }

    private IEnumerable<(Control Child, double Left, double Width)> Fit(double availableWidth)
    {
        double x = 0;
        double labelRoom = Math.Max(0, availableWidth - CompactWidth);
        foreach (var (child, compact, full) in _items)
        {
            double width = compact;
            double extra = full - compact;
            if (extra <= labelRoom)
            {
                width += extra;
                labelRoom -= extra;
            }
            double left = x + (x > 0 ? Gap : 0);
            bool fits = width > 0 && left + width <= availableWidth;
            yield return (child, left, fits ? width : 0);
            if (fits) x = left + width;
        }
    }
}
