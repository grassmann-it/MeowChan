using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Where a tooltip opens (rule 2.11, polish plan 04.12.2026): never over the control it describes or over its direct neighbour.
/// Inside a scrolled viewport (tiles, rows) <see cref="Place"/> keeps the tip in the visible part, below the control or above it
/// when there is no room; a control in a row of neighbours (a footer, a bar) opens its tip above (<see cref="OpenAbove"/>, and every
/// control in a <c>workspace-dialog-footer</c> through the style). Menu items open their tip beside the menu (WorkspaceStyles.axaml).
/// </summary>
internal static class ViewportToolTip
{
    public static readonly CustomPopupPlacementCallback Place = PlaceInViewport;

    /// <summary>The style class that opens a control's tip above it, 8 dip clear of its top edge.</summary>
    internal const string AboveClass = "tip-above";

    /// <summary>Opens the tooltip of <paramref name="target"/> above it (the class <see cref="AboveClass"/>); a local placement still wins.</summary>
    internal static T OpenAbove<T>(T target) where T : Control
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.Classes.Contains(AboveClass)) target.Classes.Add(AboveClass);
        return target;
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

    private static void PlaceInViewport(CustomPopupPlacement placement)
    {
        if (placement.Target is not Control target
            || target.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport
            || viewport.TranslatePoint(default, target) is not { } origin)
            return;

        Rect area = new(origin, viewport.Bounds.Size);
        Rect visibleTarget = area.Intersect(new Rect(target.Bounds.Size));
        Size size = placement.PopupSize;
        if (visibleTarget.Width <= 0 || visibleTarget.Height <= 0 || size.Width > area.Width || size.Height > area.Height)
        {
            // The popup is in the middle of positioning. Close it after that call returns.
            Dispatcher.UIThread.Post(() => ToolTip.SetIsOpen(target, false), DispatcherPriority.Render);
            return;
        }

        double x = Math.Clamp(visibleTarget.Center.X - size.Width / 2, area.Left, area.Right - size.Width);
        double y = visibleTarget.Bottom + size.Height <= area.Bottom ? visibleTarget.Bottom : visibleTarget.Top - size.Height;
        // Avalonia has already translated the anchor rectangle into the popup parent's coordinates.
        double popupCenter = x + placement.Deflate.Left + size.Deflate(placement.Deflate).Width / 2;
        placement.Anchor = PopupAnchor.Top;
        placement.Gravity = PopupGravity.Bottom;
        placement.Offset = new Point(popupCenter - placement.AnchorRectangle.Width / 2,
            Math.Clamp(y, area.Top, area.Bottom - size.Height) + placement.Deflate.Top);
    }
}
