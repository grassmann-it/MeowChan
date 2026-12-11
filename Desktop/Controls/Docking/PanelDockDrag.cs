using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls.Docking;

internal sealed class PanelDockDrag
{
    private readonly Action _cancel;
    private readonly bool _includeLeft;
    private readonly string _namePrefix;
    private PanelDragZones? _zones;
    private long _revision;

    internal PanelDockDrag(Control header, object panel, Func<Panel?> overlayHost, Func<bool> ready,
        Func<MediaPanelPlacementRoom> placementRoom, Action<string> place, bool includeLeft, string namePrefix,
        Func<Visual, bool>? exclude = null)
    {
        _includeLeft = includeLeft;
        _namePrefix = namePrefix;
        _cancel = WorkspaceDrag.Source(header, (e, hit) =>
        {
            if (!ready() || e.KeyModifiers != KeyModifiers.None || exclude?.Invoke(hit) == true
                || WorkspaceDrag.Part<Button>(hit, header) != null
                || TopLevel.GetTopLevel(header) is not { } root) return null;

            long revision = ++_revision;
            Size windowSize = root.ClientSize;
            Control? focused = root.FocusManager?.GetFocusedElement() as Control;
            NavigationMethod focusMethod = WorkspaceFocusInput.ForTransfer(focused);
            // Pressing a drag handle should leave focus on the last dock action.
            // Selectable header text still needs its pointer press.
            if (WorkspaceDrag.Part<SelectableTextBlock>(hit, header) == null)
                e.Handled = true;
            return new(panel, () => ready() && revision == _revision && root.ClientSize == windowSize, show =>
            {
                if (show && focused is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } focus
                    && !ReferenceEquals(root.FocusManager?.GetFocusedElement(), focus))
                    focus.Focus(WorkspaceFocusInput.ForTransfer(focus));
                Show(show);
                if (!show && panel is Visual dock && focused != null && dock.IsVisualAncestorOf(focused))
                {
                    // Capture release and an optional drop both run before this callback.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (TopLevel.GetTopLevel(focused) == root && focused.IsEffectivelyVisible && focused.IsEffectivelyEnabled
                            && root.FocusManager?.GetFocusedElement() is null or TopLevel)
                            focused.Focus(focusMethod);
                    }, DispatcherPriority.Loaded);
                }
            }, FindDrop);
        });

        void Show(bool show)
        {
            if (!show)
            {
                if (_zones is { } existing) existing.IsVisible = false;
                return;
            }

            if (overlayHost() is not { } host) return;
            if (_zones == null)
            {
                _zones = new PanelDragZones(_includeLeft, _namePrefix);
                if (host is Grid grid)
                {
                    Grid.SetRowSpan(_zones, Math.Max(1, grid.RowDefinitions.Count));
                    Grid.SetColumnSpan(_zones, Math.Max(1, grid.ColumnDefinitions.Count));
                }
                host.Children.Add(_zones);
            }

            MediaPanelPlacementRoom room = placementRoom();
            _zones.Show(room.SideFits, room.BottomFits, shortLabels: !_includeLeft);
        }

        WorkspaceDrag.Drop? FindDrop(Visual root, Point point)
        {
            if (_zones is not { IsVisible: true } zones || overlayHost() is not { } host
                || root.TranslatePoint(point, host) is not { } local) return null;

            // The host has bounds even if the pointer is released before the overlay's first render.
            MediaPanelPlacementRoom room = placementRoom();
            if (PanelDragZones.HitTest(host.Bounds.Size, local, room.SideFits, room.BottomFits, _includeLeft) is not { } edge)
                return null;

            string command = edge switch
            {
                PanelDragEdge.Left => MediaPanelKeys.PlacementLeftCommandId,
                PanelDragEdge.Right => MediaPanelKeys.PlacementRightCommandId,
                _ => MediaPanelKeys.PlacementBottomCommandId
            };
            // Dock zones keep their own highlighted and disabled opacity styles.
            return new(zones.Zone(edge), () => place(command), Dim: false);
        }
    }

    internal bool TryCancel()
    {
        if (_zones is not { IsVisible: true }) return false;
        Cancel();
        return true;
    }

    internal void Cancel()
    {
        ++_revision;
        _cancel();
    }
}
