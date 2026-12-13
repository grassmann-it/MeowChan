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
        metadata.Measure(new Size(Math.Min(metadata.DesiredSize.Width, Math.Max(0, titleRoom - 48)), availableSize.Height));
        title.Measure(new Size(Math.Max(0, titleRoom - metadata.DesiredSize.Width), availableSize.Height));
        return new Size(Math.Min(width, favorite.DesiredSize.Width + title.DesiredSize.Width + gap + metadata.DesiredSize.Width),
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
            control.Arrange(new Rect(x, Math.Max(0, (finalSize.Height - height) / 2), width, height));
            x += width;
        }
        return finalSize;
    }

    private Control ActiveTitle => Children[2].IsVisible ? Children[2] : Children[1];
}
