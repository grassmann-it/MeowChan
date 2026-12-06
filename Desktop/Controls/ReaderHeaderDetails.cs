using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Keeps the tab strip next to the thread title and its metadata.</summary>
internal sealed class ReaderHeaderDetails : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        Control title = Children[0], metadata = Children[1], tabs = Children[2];
        // Give the tab strip room to show its localized labels and let long titles trim before they push it to the far edge.
        double width = availableSize.Width;
        tabs.Measure(new Size(width * 0.75, availableSize.Height));
        double detailsWidth = tabs.IsVisible ? Math.Min(width / 2, width - tabs.DesiredSize.Width) : width;
        metadata.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double reserved = Math.Min(metadata.DesiredSize.Width, detailsWidth / 2);
        title.Measure(new Size(detailsWidth - reserved, availableSize.Height));
        metadata.Measure(new Size(Math.Max(0, detailsWidth - title.DesiredSize.Width), availableSize.Height));
        return new Size(title.DesiredSize.Width + metadata.DesiredSize.Width + tabs.DesiredSize.Width,
            Math.Max(tabs.DesiredSize.Height, Math.Max(title.DesiredSize.Height, metadata.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control title = Children[0], metadata = Children[1], tabs = Children[2];
        double tabsWidth = Math.Min(tabs.DesiredSize.Width, finalSize.Width);
        double titleWidth = Math.Min(title.DesiredSize.Width, finalSize.Width - tabsWidth);
        double metadataWidth = Math.Min(metadata.DesiredSize.Width, finalSize.Width - tabsWidth - titleWidth);
        title.Arrange(new Rect(0, 0, titleWidth, finalSize.Height));
        metadata.Arrange(new Rect(titleWidth, 0, metadataWidth, finalSize.Height));
        tabs.Arrange(new Rect(titleWidth + metadataWidth, 0, tabsWidth, finalSize.Height));
        return finalSize;
    }
}
