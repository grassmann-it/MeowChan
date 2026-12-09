using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits the reader title, favorite button and metadata into the space before the tabs.</summary>
internal sealed class ReaderHeaderDetails : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        Control title = Children[0], favorite = Children[1], metadata = Children[2];
        favorite.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double remaining = Math.Max(0, availableSize.Width - favorite.DesiredSize.Width);
        metadata.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double reserved = Math.Min(metadata.DesiredSize.Width, remaining / 2);
        title.Measure(new Size(remaining - reserved, availableSize.Height));
        metadata.Measure(new Size(Math.Max(0, remaining - title.DesiredSize.Width), availableSize.Height));
        return new Size(title.DesiredSize.Width + favorite.DesiredSize.Width + metadata.DesiredSize.Width,
            Math.Max(favorite.DesiredSize.Height, Math.Max(title.DesiredSize.Height, metadata.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control title = Children[0], favorite = Children[1], metadata = Children[2];
        double favoriteWidth = Math.Min(favorite.DesiredSize.Width, finalSize.Width);
        double titleWidth = Math.Min(title.DesiredSize.Width, finalSize.Width - favoriteWidth);
        title.Arrange(new Rect(0, 0, titleWidth, finalSize.Height));
        favorite.Arrange(new Rect(titleWidth, 0, favoriteWidth, finalSize.Height));
        double metadataStart = titleWidth + favoriteWidth;
        metadata.Arrange(new Rect(metadataStart, 0, finalSize.Width - metadataStart, finalSize.Height));
        return finalSize;
    }
}
