using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Places the origin and live status beside the title and gives the title the remaining room.</summary>
internal sealed class DownloadsTitleLine : Panel
{
    private const double OriginGap = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 4) return default;
        Control favorite = Children[0], title = ActiveTitle, metadata = Children[3];
        var status = ((DockPanel)metadata).Children.OfType<ThreadStatus>().First();
        var natural = new Size(double.PositiveInfinity, availableSize.Height);
        favorite.Measure(natural);
        title.Measure(natural);
        metadata.Measure(natural);
        double width = availableSize.Width;
        double gap = metadata.DesiredSize.Width > 0 ? OriginGap : 0;
        double required = favorite.DesiredSize.Width + title.DesiredSize.Width + gap + metadata.DesiredSize.Width
            + status.HiddenWatchingWidth;
        if (status.SetWatchingDotOnly(required > width))
            metadata.Measure(natural);

        double titleRoom = Math.Max(0, width - favorite.DesiredSize.Width - gap);
        // Keep enough title room on narrow docks even with a long source label.
        double metadataWidth = Math.Min(metadata.DesiredSize.Width, Math.Max(0, titleRoom - 48));
        if (status.Presentation?.Kind == ThreadStatusKind.MediaFailed)
        {
            status.Fit(compact: metadataWidth < status.DesiredSize.Width, countOnly: metadataWidth < status.DesiredSize.Width, separated: false);
            metadata.Measure(natural);
        }
        metadata.Measure(new Size(Math.Min(metadataWidth, metadata.DesiredSize.Width), availableSize.Height));
        title.Measure(new Size(Math.Max(0, titleRoom - metadata.DesiredSize.Width), availableSize.Height));
        double desiredWidth = favorite.DesiredSize.Width + title.DesiredSize.Width + gap + metadata.DesiredSize.Width;
        return new Size(status.Presentation?.Kind == ThreadStatusKind.MediaFailed && double.IsFinite(width)
            ? width : Math.Min(width, desiredWidth),
            Math.Max(favorite.DesiredSize.Height, Math.Max(title.DesiredSize.Height, metadata.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 4) return finalSize;
        double x = 0;
        foreach (Control control in new[] { Children[0], ActiveTitle, Children[3] })
        {
            if (!control.IsVisible) continue;
            if (ReferenceEquals(control, Children[3]) && x > 0) x += OriginGap;
            double width = Math.Min(control.DesiredSize.Width, Math.Max(0, finalSize.Width - x));
            double height = control.DesiredSize.Height;
            bool problem = ReferenceEquals(control, Children[3]) && ((DockPanel)control).Children
                .OfType<ThreadStatus>().First().Presentation?.Kind == ThreadStatusKind.MediaFailed;
            control.Arrange(new Rect(problem ? finalSize.Width - width : x, Math.Max(0, (finalSize.Height - height) / 2), width, height));
            x += width;
        }
        return finalSize;
    }

    private Control ActiveTitle => Children[2].IsVisible ? Children[2] : Children[1];
}
