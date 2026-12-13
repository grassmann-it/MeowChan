using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Fits the reader title and metadata before the tabs, with a stable title slot across status changes.</summary>
internal sealed class ReaderHeaderDetails : Panel
{
    internal const double MinimumTitleWidth = 40;
    private const double StatusRoom = 184;
    private const double HideMetadataBelow = 1000;
    internal const double CompactStatusBelow = 720;
    private double _titleWidth;
    private bool _rightAlignFailure;
    internal bool MetadataFits { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        Control favorite = Children[0], title = Children[1], metadata = Children[2];
        ThreadStatus? status = Children.Count > 3 ? (ThreadStatus)Children[3] : null;
        Size natural = new(double.PositiveInfinity, availableSize.Height);
        favorite.Measure(natural);
        title.Measure(natural);
        metadata.Measure(natural);
        double room = Math.Max(0, availableSize.Width - favorite.DesiredSize.Width);
        double window = TopLevel.GetTopLevel(this)?.ClientSize.Width ?? availableSize.Width;
        bool hasStatus = status?.IsVisible == true;
        _rightAlignFailure = hasStatus && status?.Presentation?.Kind == ThreadStatusKind.MediaFailed;
        double reserved = hasStatus ? Math.Min(StatusRoom, Math.Max(0, room - MinimumTitleWidth)) : 0;
        double titleRoom = Math.Max(0, room - reserved);
        // A trimmed TextBlock reports the width of the last complete glyph. Keep
        // the reserved slot so the status does not move with the ellipsis.
        _titleWidth = Math.Min(titleRoom, title.DesiredSize.Width);
        title.Measure(new Size(titleRoom, availableSize.Height));

        MetadataFits = window >= HideMetadataBelow && metadata.IsVisible
            && metadata.DesiredSize.Width <= titleRoom - _titleWidth;
        if (!MetadataFits) metadata.Measure(new Size(0, availableSize.Height));

        if (status != null)
        {
            double statusWidth = Math.Max(0, room - _titleWidth - (MetadataFits ? metadata.DesiredSize.Width : 0));
            status.Fit(compact: window < CompactStatusBelow, countOnly: statusWidth < 105, separated: MetadataFits && !_rightAlignFailure);
            if (_rightAlignFailure && availableSize.Width < favorite.DesiredSize.Width + title.DesiredSize.Width + StatusRoom)
                status.Fit(compact: true, countOnly: true, separated: false);
            status.Measure(new Size(statusWidth, availableSize.Height));
        }
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width
            : favorite.DesiredSize.Width + title.DesiredSize.Width + (MetadataFits ? metadata.DesiredSize.Width : 0)
                + (hasStatus ? StatusRoom : 0);
        return new Size(width, Math.Max(Math.Max(favorite.DesiredSize.Height, title.DesiredSize.Height),
                Math.Max(MetadataFits ? metadata.DesiredSize.Height : 0, status?.DesiredSize.Height ?? 0)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            Control child = Children[i];
            double width = i == 2 && !MetadataFits ? 0 : Math.Min(i == 1 ? _titleWidth : child.DesiredSize.Width, Math.Max(0, finalSize.Width - x));
            double left = i == 3 && _rightAlignFailure ? finalSize.Width - width : x;
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
