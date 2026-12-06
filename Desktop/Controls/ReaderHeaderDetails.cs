using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits the reader title and metadata into the single space left between the back and tab slots.</summary>
internal sealed class ReaderHeaderDetails : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        Control title = Children[0], metadata = Children[1];
        metadata.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double reserved = Math.Min(metadata.DesiredSize.Width, availableSize.Width / 2);
        title.Measure(new Size(availableSize.Width - reserved, availableSize.Height));
        metadata.Measure(new Size(Math.Max(0, availableSize.Width - title.DesiredSize.Width), availableSize.Height));
        return new Size(title.DesiredSize.Width + metadata.DesiredSize.Width,
            Math.Max(title.DesiredSize.Height, metadata.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control title = Children[0], metadata = Children[1];
        double titleWidth = Math.Min(title.DesiredSize.Width, finalSize.Width);
        title.Arrange(new Rect(0, 0, titleWidth, finalSize.Height));
        metadata.Arrange(new Rect(titleWidth, 0, finalSize.Width - titleWidth, finalSize.Height));
        return finalSize;
    }
}
