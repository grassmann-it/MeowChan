using System;
using Avalonia;

namespace MeowChan.Desktop.Controls.Docking;

internal enum DockEdge { Top, Left, Right, Bottom }
internal enum DockMode { Pinned, AutoHide, Rail, Hidden, Full }

internal readonly record struct DockWish(DockMode Mode, double Extent)
{
    internal static DockWish Default(DockEdge edge) => new(DockMode.Pinned, edge switch
    {
        DockEdge.Top => WorkspaceMetrics.TitleBarHeight,
        DockEdge.Left => WorkspaceMetrics.MediaFactStackWidth,
        DockEdge.Right => 360,
        _ => 96
    });
}

internal readonly record struct DockPlacement(DockMode Mode, double Extent, double ResizeMaximum = 0)
{
    internal double Reserved => Mode switch
    {
        DockMode.Pinned or DockMode.Full => Extent,
        DockMode.Rail => DockPlan.RailSize,
        _ => 0
    };
}

/// <summary>Effective geometry only. Fitting a viewport never writes a user's dock wishes.</summary>
internal readonly record struct DockPlan(DockPlacement Top, DockPlacement Left, DockPlacement Right, DockPlacement Bottom)
{
    internal const double RailSize = WorkspaceMetrics.InputHeight;
    internal const double MinImageWidth = 2 * WorkspaceMetrics.FormFieldMinWidth;
    internal const double MinImageHeight = WorkspaceMetrics.FormFieldMinWidth;
    private const double Wide = 1280, Medium = 900;

    internal DockPlacement this[DockEdge edge] => edge switch
    {
        DockEdge.Top => Top, DockEdge.Left => Left, DockEdge.Right => Right, _ => Bottom
    };

    internal static bool IsSide(DockEdge edge) => edge is DockEdge.Left or DockEdge.Right;

    internal static double Minimum(DockEdge edge) => edge switch
    {
        DockEdge.Top => WorkspaceMetrics.TitleBarHeight,
        DockEdge.Bottom => 2 * WorkspaceMetrics.InputHeight,
        _ => WorkspaceMetrics.FormFieldMinWidth
    };

    private static double Maximum(DockEdge edge) => IsSide(edge) ? 480 : 240;

    internal static double NormalizeExtent(DockEdge edge, double extent) => double.IsFinite(extent)
        ? Math.Clamp(extent, Minimum(edge), Maximum(edge)) : DockWish.Default(edge).Extent;

    internal static DockPlan Fit(Size viewport, DockWish top, DockWish left, DockWish right, DockWish bottom)
    {
        double width = Dimension(viewport.Width), height = Dimension(viewport.Height);
        double horizontalBudget = Math.Max(0, width - MinImageWidth);
        double verticalBudget = Math.Max(0, height - MinImageHeight);
        // At wide sizes only, protect enough room to keep both sides pinned if both minima fit.
        double leftMinimum = Minimum(DockEdge.Left);
        bool bothFit = width >= Wide && left.Mode == DockMode.Pinned && right.Mode == DockMode.Pinned
            && horizontalBudget >= leftMinimum + Minimum(DockEdge.Right);
        DockPlacement r = Reserve(DockEdge.Right, right, horizontalBudget - (bothFit ? leftMinimum : 0),
            allowPin: width >= Medium, fallback: DockMode.AutoHide);
        DockPlacement l = Reserve(DockEdge.Left, left, horizontalBudget - r.Reserved,
            allowPin: width >= Wide, fallback: DockMode.Rail);

        // The top orientation row takes priority over the filmstrip at low heights.
        DockPlacement t = Reserve(DockEdge.Top, top, verticalBudget, allowPin: true, fallback: DockMode.AutoHide);
        DockPlacement b = Reserve(DockEdge.Bottom, bottom, verticalBudget - t.Reserved,
            allowPin: true, fallback: DockMode.Hidden);

        double imageWidth = Math.Max(0, width - l.Reserved - r.Reserved);
        double imageHeight = Math.Max(0, height - t.Reserved - b.Reserved);
        return new(
            Finish(DockEdge.Top, top, t, verticalBudget - b.Reserved, imageHeight),
            Finish(DockEdge.Left, left, l, horizontalBudget - r.Reserved, imageWidth),
            Finish(DockEdge.Right, right, r, horizontalBudget - l.Reserved, imageWidth),
            Finish(DockEdge.Bottom, bottom, b, verticalBudget - t.Reserved, imageHeight));
    }

    private static DockPlacement Reserve(DockEdge edge, DockWish wish, double budget, bool allowPin, DockMode fallback)
    {
        DockMode mode = wish.Mode;
        if (mode == DockMode.Pinned)
        {
            if (allowPin && budget >= Minimum(edge))
                return new(mode, Math.Min(NormalizeExtent(edge, wish.Extent), budget));
            mode = fallback;
        }

        return new(mode == DockMode.Rail && budget < RailSize ? DockMode.AutoHide : mode, 0);
    }

    private static DockPlacement Finish(DockEdge edge, DockWish wish, DockPlacement placement, double budget, double imageExtent) =>
        placement.Mode switch
        {
            DockMode.Pinned => placement with { ResizeMaximum = Math.Min(Maximum(edge), budget) },
            DockMode.AutoHide or DockMode.Rail => placement with { Extent = Math.Min(imageExtent, NormalizeExtent(edge, wish.Extent)) },
            _ => placement
        };

    // The host supplies a finite design size if a parent measures it on an unbounded axis.
    private static double Dimension(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
