using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>Places a media flyout inside the dock content, with its chrome excluded from the available rectangle.</summary>
internal static class DockFlyoutPlacement
{
    internal const double FactsWidth = 280, OccurrencesWidth = 340;
    private const double Gap = WorkspaceMetrics.Space8;
    private const double MinimumUsableHeight = 2 * WorkspaceMetrics.InputHeight + 2 * WorkspaceMetrics.Space12;

    internal readonly record struct Plan(Rect Area, Rect Anchor, bool Above, double Height)
    {
        internal Point Origin(Size popup) => new(
            Math.Clamp(Anchor.Right - popup.Width, Area.Left, Math.Max(Area.Left, Area.Right - popup.Width)),
            Above ? Anchor.Top - Gap - popup.Height : Math.Max(Anchor.Bottom, Area.Top - Gap) + Gap);
    }

    internal static Plan? Fit(Rect area, Rect anchor, double windowHeight)
    {
        if (area.Width <= 0 || anchor.Right <= area.Left || anchor.Left >= area.Right
            || anchor.Top >= area.Bottom || area.Height <= 0) return null;
        double above = anchor.Top - Gap - area.Top;
        double below = area.Bottom - Math.Max(area.Top, anchor.Bottom + Gap);
        // Prefer the direction indicated by the window half. A header or dock edge may leave room on only one side.
        bool opensAbove = above > 0 && (below <= 0 || anchor.Center.Y >= windowHeight / 2);
        double height = opensAbove ? above : below;
        double other = opensAbove ? below : above;
        if (height < MinimumUsableHeight && other > height)
        {
            opensAbove = !opensAbove;
            height = other;
        }
        return height > 0 ? new Plan(area, anchor, opensAbove, height) : null;
    }

    internal static Plan? For(Control anchor, Control region, Control? header, double expandToWidth = 0)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } root
            || BoundsIn(region, root) is not { } bounds || BoundsIn(anchor, root) is not { } target) return null;
        Rect viewport = ViewportToolTip.OverlayArea(root);
        Rect area = bounds.Intersect(viewport);
        if (expandToWidth > area.Width)
        {
            double width = Math.Min(viewport.Width, expandToWidth);
            double left = Math.Clamp(area.Right - width, viewport.Left, viewport.Right - width);
            area = new Rect(left, area.Top, width, area.Height);
        }
        // In overlay mode the entire dock can be shorter than the tag editor.
        // Keep its horizontal alignment but allow it to open into the workspace.
        if (anchor.FindAncestorOfType<MediaStageLayout>() is { IsOverlay: true })
            return Fit(new Rect(area.Left, viewport.Top, area.Width, viewport.Height), target, root.ClientSize.Height);
        if (header?.IsEffectivelyVisible == true && BoundsIn(header, root) is { } chrome && chrome.Intersects(area))
        {
            double top = Math.Clamp(chrome.Bottom, area.Top, area.Bottom);
            area = new Rect(area.Left, top, area.Width, area.Bottom - top);
        }
        return Fit(area, target, root.ClientSize.Height);
    }

    internal static bool Prepare(PopupFlyoutBase flyout, Control frame, Control anchor, Control region, Control? header,
        double width, int maximumShare = 100, bool extendOutsideDock = false)
    {
        if (For(anchor, region, header, extendOutsideDock ? width : 0) is not { } plan) return false;
        bool updateQueued = false;
        FitFrame(plan);
        flyout.Popup.ShouldUseOverlayLayer = true;
        flyout.Placement = PlacementMode.Custom;
        // Avalonia copies the callback to the popup when opening. Keep that callback
        // bound to the live plan across dock changes.
        flyout.CustomPopupPlacementCallback = placement => Locate(placement, plan);
        flyout.Opened += OnOpened;
        flyout.Closed += OnClosed;
        return true;

        void OnOpened(object? sender, EventArgs e) => region.LayoutUpdated += OnLayoutUpdated;

        void OnClosed(object? sender, EventArgs e)
        {
            region.LayoutUpdated -= OnLayoutUpdated;
            flyout.Opened -= OnOpened;
            flyout.Closed -= OnClosed;
            flyout.Popup.ClearValue(Popup.PlacementRectProperty);
        }

        void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (updateQueued || For(anchor, region, header, extendOutsideDock ? width : 0) == plan) return;
            updateQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                updateQueued = false;
                if (!flyout.IsOpen || !ReferenceEquals(flyout.Target, anchor)) return;
                if (For(anchor, region, header, extendOutsideDock ? width : 0) is not { } next) { flyout.Hide(); return; }
                if (next == plan) return;
                plan = next;
                FitFrame(plan);
                // A dock can move without changing the button's local bounds or the
                // popup's size. Publish the new anchor to trigger host positioning too.
                flyout.Popup.PlacementRect = new Rect(plan.Origin(frame.Bounds.Size), default(Size));
            }, DispatcherPriority.Loaded);
        }

        void FitFrame(Plan current)
        {
            frame.Width = Math.Min(width, current.Area.Width);
            frame.MaxHeight = Math.Min(current.Height, current.Area.Height * maximumShare / 100);
        }
    }

    private static void Locate(CustomPopupPlacement placement, Plan plan)
    {
        Size size = new Rect(placement.PopupSize).Deflate(placement.Deflate).Size;
        if (size.Width <= 0 || size.Height <= 0) return; // The host positions again after measuring the presenter.
        placement.AnchorRectangle = new Rect(plan.Origin(size), default(Size));
        placement.Anchor = PopupAnchor.TopLeft;
        placement.Gravity = PopupGravity.BottomRight;
        placement.ConstraintAdjustment = PopupPositionerConstraintAdjustment.None;
        placement.Offset = new Point(placement.Deflate.Left, placement.Deflate.Top);
    }

    private static Rect? BoundsIn(Control control, TopLevel root) =>
        control.TransformToVisual(root) is { } transform ? new Rect(control.Bounds.Size).TransformToAABB(transform) : null;
}
