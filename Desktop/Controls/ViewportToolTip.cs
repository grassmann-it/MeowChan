using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Keeps tooltips clear of their anchors and inside the available window or scroll viewport.
/// </summary>
internal static class ViewportToolTip
{
    internal const double Gap = 8;
    public static readonly CustomPopupPlacementCallback Place = placement => Position(placement, preferAbove: PrefersAbove(placement.Target));
    public static readonly CustomPopupPlacementCallback PlaceBeside = placement =>
    {
        bool above = PrefersAbove(placement.Target);
        Position(placement, preferAbove: above, preferBeside: !above);
    };
    public static readonly CustomPopupPlacementCallback PlaceInViewport = placement => Position(placement, limitToViewport: true);

    internal static void PlacePassivePopup(CustomPopupPlacement placement, Action close, Rect? bounds = null) =>
        Position(placement, preferAbove: bounds == null, preferBeside: bounds != null, close: close, bounds: bounds);

    internal static Rect OverlayArea(TopLevel root) =>
        new Rect(root.ClientSize).Deflate(root.InsetsManager?.SafeAreaPadding ?? default);

    /// <summary>The style class that prefers placing the tip above its anchor.</summary>
    internal const string AboveClass = "tip-above";

    /// <summary>Prefers opening the tooltip of <paramref name="target"/> above it when there is room.</summary>
    internal static T OpenAbove<T>(T target) where T : Control
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.Classes.Contains(AboveClass)) target.Classes.Add(AboveClass);
        return target;
    }

    // Match the footer's logical ancestry when positioning an open tip. Most controls never open one.
    internal static bool PrefersAbove(Visual target)
    {
        if (target is not Control control) return false;
        if (control.Classes.Contains(AboveClass)) return true;

        for (ILogical? parent = ((ILogical)control).LogicalParent; parent != null; parent = parent.LogicalParent)
        {
            if (parent is not StyledElement element) continue;
            if (element.StyleKey == typeof(Border) && (element.Classes.Contains("footer-band") || element.Classes.Contains("workspace-dialog-footer"))
                || element.StyleKey == typeof(StackPanel) && element.Classes.Contains("gallery-footer-tips")) return true;
        }
        return false;
    }

    internal static void SetText(Control target, string text)
    {
        ToolTip.SetTip(target, new ToolTip { Content = text });
        ToolTip.AddToolTipOpeningHandler(target, ConstrainWidth);
    }

    internal static void SetLazyText(Control target, string text)
    {
        ToolTip.SetTip(target, text);
        ToolTip.AddToolTipOpeningHandler(target, Materialize);
    }

    private static void Materialize(object? sender, CancelRoutedEventArgs e)
    {
        if (sender is not Control target) return;
        if (ToolTip.GetTip(target) is string text) ToolTip.SetTip(target, new ToolTip { Content = text });
        ConstrainWidth(target, e);
    }

    private static void ConstrainWidth(object? sender, CancelRoutedEventArgs e)
    {
        if (sender is not Control target || ToolTip.GetTip(target) is not ToolTip tip
            || target.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport)
            return;

        // The tooltip wraps to the viewport and reserves room for fractional popup rounding.
        double width = Math.Max(0, viewport.Bounds.Width - 1);
        if (target.TryFindResource("ToolTipMaxWidth", out object? resource) && resource is double themeWidth)
            width = Math.Min(width, themeWidth);
        tip.MaxWidth = width;
    }

    private static void Position(CustomPopupPlacement placement, bool preferAbove = false, bool preferBeside = false,
        bool limitToViewport = false, Action? close = null, Rect? bounds = null)
    {
        if (placement.Target is not Control target
            || TopLevel.GetTopLevel(target) is not { } root)
            return;

        Rect area = bounds ?? AvailableArea(target, root);
        if (limitToViewport && target.FindAncestorOfType<ScrollContentPresenter>() is { } viewport
            && viewport.TransformToVisual(root) is { } transform)
            area = area.Intersect(new Rect(viewport.Bounds.Size).TransformToAABB(transform));

        Rect anchor = placement.AnchorRectangle;
        Rect visibleAnchor = area.Intersect(anchor);
        Size size = placement.PopupSize;
        if (size.Width <= 0 || size.Height <= 0) return; // The host will position again after measuring its child.

        double x = Math.Clamp(visibleAnchor.Center.X - size.Width / 2, area.Left, Math.Max(area.Left, area.Right - size.Width));
        double below = anchor.Bottom + Gap;
        double above = anchor.Top - Gap - size.Height;
        bool fitsBelow = below + size.Height <= area.Bottom;
        bool fitsAbove = above >= area.Top;
        double y = fitsAbove && (preferAbove || !fitsBelow) ? above : below;
        bool fits = fitsAbove || fitsBelow;
        if (preferBeside && size.Height <= area.Height && anchor.Right + Gap + size.Width <= area.Right)
        {
            x = anchor.Right + Gap;
            y = Math.Clamp(visibleAnchor.Center.Y - size.Height / 2, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
            fits = true;
        }

        // Position the whole popup, including its margin. Vertical sliding could put it back over the anchor.
        placement.Anchor = PopupAnchor.Top;
        placement.Gravity = PopupGravity.Bottom;
        placement.ConstraintAdjustment = PopupPositionerConstraintAdjustment.None;
        placement.Offset = new Point(x - anchor.Center.X + placement.Deflate.Left + size.Deflate(placement.Deflate).Width / 2,
            y - anchor.Top + placement.Deflate.Top);

        if (!fits || visibleAnchor.Width <= 0 || visibleAnchor.Height <= 0 || ((limitToViewport || bounds != null) && size.Width > area.Width))
        {
            // The popup is in the middle of positioning. Close it after that call returns.
            Dispatcher.UIThread.Post(close ?? (() => ToolTip.SetIsOpen(target, false)), DispatcherPriority.Render);
        }
    }

    private static Rect AvailableArea(Control target, TopLevel root)
    {
        if (root is PopupRoot nativeRoot && !ToolTip.GetShouldUseOverlayLayer(target))
        {
            TopLevel owner = nativeRoot.ParentTopLevel;
            while (owner is PopupRoot popup) owner = popup.ParentTopLevel;
            if (owner.Screens?.ScreenFromPoint(target.PointToScreen(new Rect(target.Bounds.Size).Center)) is { } screen)
            {
                PixelRect area = screen.WorkingArea is { Width: > 0, Height: > 0 } workingArea ? workingArea : screen.Bounds;
                return new Rect(root.PointToClient(area.TopLeft), root.PointToClient(area.BottomRight));
            }
        }

        return OverlayArea(root);
    }
}
