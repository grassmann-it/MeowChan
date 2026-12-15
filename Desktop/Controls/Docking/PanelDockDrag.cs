using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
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
    private IDisposable? _noticeTimer;

    internal PanelDockDrag(Control header, object panel, Func<Panel?> overlayHost, Func<bool> ready,
        Func<MediaPanelPlacementRoom> placementRoom, Action<string> place, bool includeLeft, string namePrefix,
        Func<bool> locked, Func<string> title, Func<Visual, bool>? exclude = null, Func<Visual, bool>? dragThrough = null,
        Func<PanelDragEdge, Rect>? previewBounds = null)
    {
        _includeLeft = includeLeft;
        _namePrefix = namePrefix;
        if (header is Grid headerGrid)
        {
            // The light-dismiss overlay forwards input to descendants of the header.
            Border surface = new() { Background = Brushes.Transparent };
            AutomationProperties.SetAccessibilityView(surface, AccessibilityView.Raw);
            Grid.SetRowSpan(surface, Math.Max(1, headerGrid.RowDefinitions.Count));
            Grid.SetColumnSpan(surface, Math.Max(1, headerGrid.ColumnDefinitions.Count));
            headerGrid.Children.Insert(0, surface);
        }
        else if (header is Panel background && background.Background == null)
            background.Background = Brushes.Transparent;
        header.DetachedFromVisualTree += (_, _) => Cancel();
        _cancel = WorkspaceDrag.Source(header, (e, hit) =>
        {
            // A control named by dragThrough keeps its press (a click stays a click); only a move past the drag distance docks.
            bool through = dragThrough?.Invoke(hit) == true;
            if ((!ready() && !locked()) || e.KeyModifiers != KeyModifiers.None || exclude?.Invoke(hit) == true
                || !through && (WorkspaceDrag.Part<Button>(hit, header) != null || WorkspaceDrag.Part<TextBox>(hit, header) != null)
                || TopLevel.GetTopLevel(header) is not { } root) return null;

            long revision = ++_revision;
            Size windowSize = root.ClientSize;
            Panel? host = overlayHost();
            Size? hostSize = host?.Bounds.Size;
            bool CurrentHost() => revision == _revision && root.ClientSize == windowSize
                && ReferenceEquals(host, overlayHost()) && host?.Bounds.Size == hostSize;
            if (locked())
                return new(panel, () => locked() && CurrentHost(), Reject: ShowLocked);

            Control? focused = root.FocusManager?.GetFocusedElement() as Control;
            NavigationMethod focusMethod = focused?.Classes.Contains(":focus-visible") == true
                ? NavigationMethod.Tab : WorkspaceFocusInput.ForTransfer(focused);
            // Pressing a drag handle should leave focus on the last dock action.
            // Selectable header text still needs its pointer press.
            if (!through && WorkspaceDrag.Part<SelectableTextBlock>(hit, header) == null)
                e.Handled = true;
            return new(panel, () => ready() && CurrentHost(), show =>
            {
                if (host != null)
                {
                    if (show) host.SizeChanged += OnHostSizeChanged;
                    else host.SizeChanged -= OnHostSizeChanged;
                }
                if (show && focused is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } focus
                    && !ReferenceEquals(root.FocusManager?.GetFocusedElement(), focus))
                    focus.Focus(focusMethod);
                Show(show);
                DraggingChanged?.Invoke(show);
                if (!show && panel is Visual dock && focused != null && dock.IsVisualAncestorOf(focused))
                {
                    // Restore after the pointer is released and a committed drop has run.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (TopLevel.GetTopLevel(focused) == root && focused.IsEffectivelyVisible && focused.IsEffectivelyEnabled
                            && root.FocusManager?.GetFocusedElement() is null or TopLevel)
                            focused.Focus(focusMethod);
                    }, DispatcherPriority.Loaded);
                }
            }, FindDrop);
        });

        void OnHostSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged || e.HeightChanged) Cancel();
        }

        void Show(bool show)
        {
            if (!show)
            {
                if (_zones is { } existing) existing.IsVisible = false;
                return;
            }

            _noticeTimer?.Dispose();
            _noticeTimer = null;
            if (EnsureOverlay() is not { } zones) return;
            MediaPanelPlacementRoom room = placementRoom();
            zones.Show(room.SideFits, room.BottomFits, title());
        }

        void ShowLocked()
        {
            if (EnsureOverlay() is not { } zones) return;
            _noticeTimer?.Dispose();
            zones.ShowLocked();
            _noticeTimer = DispatcherTimer.RunOnce(() =>
            {
                _noticeTimer = null;
                if (!zones.IsDragging) zones.IsVisible = false;
            }, TimeSpan.FromMilliseconds(1600));
        }

        PanelDragZones? EnsureOverlay()
        {
            if (overlayHost() is not { } host) return null;
            _zones ??= new PanelDragZones(_includeLeft, _namePrefix);
            if (host is Grid grid)
            {
                Grid.SetRowSpan(_zones, Math.Max(1, grid.RowDefinitions.Count));
                Grid.SetColumnSpan(_zones, Math.Max(1, grid.ColumnDefinitions.Count));
            }
            if (!ReferenceEquals(_zones.Parent, host))
            {
                if (_zones.Parent is Panel previous) previous.Children.Remove(_zones);
                host.Children.Add(_zones);
            }

            return _zones;
        }

        WorkspaceDrag.Drop? FindDrop(Visual root, Point point)
        {
            if (_zones is not { IsDragging: true } zones || overlayHost() is not { } host
                || root.TranslatePoint(point, host) is not { } local) return null;

            // The host has bounds even if the pointer is released before the overlay's first render.
            MediaPanelPlacementRoom room = placementRoom();
            zones.Move(local, room.SideFits, room.BottomFits);
            PanelDragEdge? target = zones.HitTest(host.Bounds.Size, local);
            zones.Preview(target is { } preview && previewBounds != null ? previewBounds(preview) : default);
            if (target is not { } edge) return null;

            string command = edge switch
            {
                PanelDragEdge.Left => MediaPanelKeys.PlacementLeftCommandId,
                PanelDragEdge.Right => MediaPanelKeys.PlacementRightCommandId,
                PanelDragEdge.Top => MediaPanelKeys.PlacementTopCommandId,
                _ => MediaPanelKeys.PlacementBottomCommandId
            };
            // Dock zones keep their own highlighted and disabled opacity styles.
            return new(zones.Zone(edge), () =>
            {
                place(command);
                TopLevel.GetTopLevel(host)?.UpdateLayout();
            }, Dim: false);
        }
    }

    internal event Action<bool>? DraggingChanged;

    internal static void DescribeHeader(Control header, bool enabled, string hintKey)
    {
        header.Cursor = enabled && header.IsAttachedToVisualTree() ? PointerCursors.Hand : null;
        string? hint = enabled ? Texts.T(hintKey) : null;
        ToolTip.SetTip(header, hint);
        AutomationProperties.SetHelpText(header, hint);
    }

    internal static Control CreateLockIndicator(string name)
    {
        Control icon = WorkspaceIcons.Create("lock");
        icon.Name = name;
        icon.IsVisible = false;
        icon.IsHitTestVisible = false;
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Classes.Add("panel-layout-lock");
        LocalizeLockIndicator(icon);
        return icon;
    }

    internal static void LocalizeLockIndicator(Control icon) =>
        AutomationProperties.SetName(icon, Texts.T("media.layout.lock"));

    internal bool TryCancel()
    {
        if (_zones is not { IsDragging: true }) return false;
        Cancel();
        return true;
    }

    internal void Cancel()
    {
        ++_revision;
        _cancel();
        _noticeTimer?.Dispose();
        _noticeTimer = null;
        if (_zones is { } zones) zones.IsVisible = false;
    }

    internal void ReleaseOverlay()
    {
        Cancel();
        if (_zones is { Parent: Panel host } zones) host.Children.Remove(zones);
        _zones = null;
    }
}
