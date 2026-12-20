using System;
using Avalonia;
using Avalonia.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>Geometry shared by the dock stage, its header and the post pane (workplace design 2.2–2.7).</summary>
internal static class DockStageMetrics
{
    internal const double HeaderHeight = 48;
    internal const double BandHeight = WorkspaceMetrics.FooterBandHeight;
    internal const double CompactControl = 28;
    internal const double CompactBandHeight = 36;
    internal const double TabHeight = CompactControl;
    internal const double TabHorizontalPadding = WorkspaceMetrics.Space12;
    internal const double TabGap = WorkspaceMetrics.Space4;
    internal const double CompactFooterHeight = CompactBandHeight + TabHeight;
    internal const double PositionWidth = 54;
    internal const double HeaderLabelWidth = 480;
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

    internal const double SectionHeaderHeight = 32;
    internal const double InfoColumnMinimum = 280;

    internal const double StageInfoShare = 0.58;
    internal const double StageSlotMinimum = 160;
    internal const double StageOverlayBelow = 200;
    internal const double PostsVisibleMinimum = 3 * 20;

    // The host has already removed its fixed header and any tabs.
    internal static double StageSlotHeight(double bodyHeight, double band = BandHeight) =>
        System.Math.Max(0, bodyHeight < StageOverlayBelow ? bodyHeight : bodyHeight - band);

    internal static double MediaDockPictureHeight(double width, double aspect, double budget, double previous = 0)
    {
        budget = Math.Max(0, budget);
        double height = Math.Clamp(Math.Round(width / aspect), Math.Min(StageSlotMinimum, budget), budget);
        return previous > 0 && previous <= budget && previous >= Math.Min(StageSlotMinimum, budget)
            && Math.Abs(height - previous) < WorkspaceMetrics.Space24 ? previous : height;
    }

    internal static double InfoSlotHeight(double free) =>
        System.Math.Min(free, System.Math.Max(StageSlotMinimum, System.Math.Round(free * StageInfoShare)));

    internal static double UpdateSideAspect(double previous, double? aspect)
    {
        if (aspect is not double ratio || !double.IsFinite(ratio) || ratio <= 0) return previous;
        if (ratio < (previous > 0 ? 1.08 : 1.16)) return 0;
        return previous > 0 && Math.Abs(ratio / previous - 1) < 0.1 ? previous : ratio;
    }

    internal static double SidePictureHeight(double width, double available, double landscapeAspect) =>
        landscapeAspect > 0 ? Math.Clamp(Math.Ceiling(width / landscapeAspect), Math.Min(StageSlotMinimum, available), available)
            : available;

    // A stacked divider stores the picture share of the body below the header.
    // The controls and grip occupy their own space, outside the picture.
    internal static double StackedStageWeight(double bodyHeight, int percent)
    {
        double span = bodyHeight - DetailsDockRules.Grip;
        if (span <= 0) return percent;
        return System.Math.Min(100, 100 * (System.Math.Ceiling(bodyHeight * percent / 100) + BandHeight) / span);
    }

    internal static double PostsStageHeight(double width, double bodyHeight, int percent, double? aspect)
    {
        double room = System.Math.Max(0, bodyHeight - DetailsDockRules.Grip - StackedListMinimum(bodyHeight));
        double preferred = aspect is > 0 ? System.Math.Ceiling(width / aspect.Value) : double.PositiveInfinity;
        double picture = System.Math.Min(preferred, System.Math.Ceiling(bodyHeight * percent / 100));
        return System.Math.Min(room, picture + BandHeight);
    }

    internal static double StackedListMinimum(double bodyHeight) =>
        System.Math.Clamp(bodyHeight * 0.18, PostsVisibleMinimum, Config.InspectorStageMinimumPaneHeight);

    internal const double OverlayActionWidth = 320;
    internal const double StageHorizontalMinimumWidth = OverlayActionWidth + InfoColumnMinimum + WorkspaceMetrics.Space8;
    internal const double StageHorizontalInfoMinimumHeight = SectionHeaderHeight + 2 * WorkspaceMetrics.InputHeight;

    internal static double HorizontalPictureWidth(double height) => height * 4 / 3;

    internal static double StagePictureWidth(double width, double height, int preferredWidth = 0,
        double automaticMinimum = MediaSectionPreferences.PictureWidthMinimum)
    {
        double maximum = System.Math.Max(0, width - InfoColumnMinimum - WorkspaceMetrics.Space8);
        return preferredWidth == MediaSectionPreferences.PictureWidthDefault
            ? System.Math.Clamp(HorizontalPictureWidth(height),
                System.Math.Min(automaticMinimum, maximum), System.Math.Min(width / 2, maximum))
            : System.Math.Clamp(preferredWidth, System.Math.Min(MediaSectionPreferences.PictureWidthMinimum, maximum), maximum);
    }

    internal static int InfoColumnCount(double width, int groups)
    {
        if (double.IsPositiveInfinity(width)) return groups;
        return System.Math.Clamp((int)((width + WorkspaceMetrics.Space16) / (InfoColumnMinimum + WorkspaceMetrics.Space16)), 1, groups);
    }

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
internal sealed class DockPictureChrome(System.Func<double?> aspect, bool bottomBand = false, bool fillPicture = false,
    Image? image = null, Control? fittedFrame = null) : Decorator
{
    private Rect Picture(Size size)
    {
        if (aspect() is not { } ratio) return new Rect(size);
        if (image == null) return DockStageMetrics.Fit(size, ratio);
        Size limit = new(Math.Min(size.Width, image.MaxWidth), Math.Min(size.Height, image.MaxHeight));
        Rect fitted = DockStageMetrics.Fit(limit, ratio);
        return new Rect((size.Width - fitted.Width) / 2, (size.Height - fitted.Height) / 2, fitted.Width, fitted.Height);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is { } child)
        {
            double width = bottomBand && double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height)
                ? Picture(availableSize).Width : availableSize.Width;
            child.Measure(new Size(width, availableSize.Height));
        }
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child) return finalSize;
        // The video frame in the same grid cell already has pixel-aligned edges.
        Rect picture = fittedFrame is { Bounds.Width: > 0, Bounds.Height: > 0 } ? fittedFrame.Bounds : Picture(finalSize);
        double inset = WorkspaceMetrics.Space8;
        double height = child.DesiredSize.Height;
        Rect bounds;
        if (fillPicture) bounds = picture;
        else if (bottomBand)
        {
            // The child margin includes the transport inset and any reserved overlay footer.
            // A shared footer needs both insets. Only a standalone bar can give up the upper gap.
            double required = child.Margin.Bottom > inset ? height : height - child.Margin.Top;
            double top = finalSize.Height - picture.Bottom >= required
                ? Math.Min(picture.Bottom, finalSize.Height - height)
                : Math.Max(picture.Top, picture.Bottom - height);
            bounds = new Rect(picture.Left, top, picture.Width, height);
        }
        else
        {
            double top = picture.Top >= height + inset ? picture.Top - height - inset : picture.Top + inset;
            bounds = new Rect(Math.Max(picture.Left, picture.Right - inset - child.DesiredSize.Width),
                top, child.DesiredSize.Width, height);
        }
        child.Arrange(bounds);
        return finalSize;
    }
}
