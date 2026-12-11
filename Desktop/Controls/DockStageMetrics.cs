using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Geometry shared by the dock stage, its header and the post pane (workplace design 2.2–2.7).</summary>
internal static class DockStageMetrics
{
    internal const double HeaderHeight = 48;
    internal const double BandHeight = WorkspaceMetrics.FooterBandHeight;
    internal const double CompactControl = 28;
    internal const double PositionWidth = 52;
    internal const double HeaderLabelWidth = 560;
    internal const double FilmstripDimOpacity = 0.55;
    internal const double TileHoverTintOpacity = 0.05;
    public const double ReplyReaderWidth = 416;
    internal const double StarHitWidth = 20;
    internal const double CompactStageWidth = 280;
    internal const double StagePrimaryActionMinimumWidth = 88;
    internal const double StageFullActionsWidth = 460;
    internal const double PostMinimumHeight = 180;
    internal const double BottomPostMinimumWidth = 340;
    internal const double BottomPostWidthShare = 0.36;
    internal const double SidePostHeightShare = 0.56;

    internal static Rect Fit(Size bounds, double aspect)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || !double.IsFinite(aspect) || aspect <= 0) return default;
        double width = System.Math.Min(bounds.Width, bounds.Height * aspect);
        double height = width / aspect;
        return new Rect((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
    }

    internal static void SizeAction(Button button, double size = WorkspaceMetrics.InputHeight)
    {
        button.Width = button.Height = size;
        button.MinWidth = button.MinHeight = 0;
        button.Padding = default;
        button.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        button.Focusable = button.IsTabStop = true;
    }
}

/// <summary>Arranges dock chrome against the fitted media without requesting space from it.</summary>
internal sealed class DockPictureChrome(System.Func<double?> aspect, bool bottomBand = false, bool fillPicture = false) : Decorator
{
    private Rect Picture(Size size) => aspect() is { } ratio ? DockStageMetrics.Fit(size, ratio) : new Rect(size);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is { } child)
        {
            double width = bottomBand && double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height)
                ? System.Math.Max(0, Picture(availableSize).Width - 2 * WorkspaceMetrics.Space8) : availableSize.Width;
            child.Measure(new Size(width, availableSize.Height));
        }
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child) return finalSize;
        Rect picture = Picture(finalSize);
        double inset = WorkspaceMetrics.Space8;
        double height = child.DesiredSize.Height;
        Rect bounds = fillPicture ? picture : bottomBand
            ? new Rect(picture.Left + inset, System.Math.Max(picture.Top, picture.Bottom - inset - height),
                System.Math.Max(0, picture.Width - 2 * inset), height)
            : new Rect(System.Math.Max(picture.Left, picture.Right - inset - child.DesiredSize.Width),
                picture.Top + inset, child.DesiredSize.Width, height);
        child.Arrange(bounds);
        return finalSize;
    }
}
