using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits the favorite button, reader title and metadata into the space before the tabs.</summary>
internal sealed class ReaderHeaderDetails : Panel
{
    private const double TitleEllipsisRoom = 24;

    public static readonly StyledProperty<bool> AlignMetadataRightProperty =
        AvaloniaProperty.Register<ReaderHeaderDetails, bool>(nameof(AlignMetadataRight));

    static ReaderHeaderDetails() => AffectsArrange<ReaderHeaderDetails>(AlignMetadataRightProperty);

    public bool AlignMetadataRight
    {
        get => GetValue(AlignMetadataRightProperty);
        set => SetValue(AlignMetadataRightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Control favorite = Children[0], title = Children[1], metadata = Children[2];
        favorite.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double remaining = Math.Max(0, availableSize.Width - favorite.DesiredSize.Width);
        metadata.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        // Keep the metadata intact while the title can still show an ellipsis.
        double titleRoom = Math.Max(remaining - metadata.DesiredSize.Width, Math.Min(TitleEllipsisRoom, remaining / 2));
        title.Measure(new Size(titleRoom, availableSize.Height));
        metadata.Measure(new Size(Math.Max(0, remaining - title.DesiredSize.Width), availableSize.Height));
        return new Size(favorite.DesiredSize.Width + title.DesiredSize.Width + metadata.DesiredSize.Width,
            Math.Max(favorite.DesiredSize.Height, Math.Max(title.DesiredSize.Height, metadata.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Control favorite = Children[0], title = Children[1], metadata = Children[2];
        double favoriteWidth = Math.Min(favorite.DesiredSize.Width, finalSize.Width);
        double titleWidth = Math.Min(title.DesiredSize.Width, finalSize.Width - favoriteWidth);
        favorite.Arrange(new Rect(0, 0, favoriteWidth, finalSize.Height));
        title.Arrange(new Rect(favoriteWidth, 0, titleWidth, finalSize.Height));
        double metadataStart = favoriteWidth + titleWidth;
        double metadataWidth = Math.Min(metadata.DesiredSize.Width, finalSize.Width - metadataStart);
        metadata.Arrange(new Rect(AlignMetadataRight ? finalSize.Width - metadataWidth : metadataStart, 0, metadataWidth, finalSize.Height));
        return finalSize;
    }
}
