using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _panelDragEnabled = Config.MediaPanelDragDefault;
    private bool _panelDragGripEnabled;
    private long _panelDragRevision;
    private Action? _cancelPanelDrag;
    private Cursor? _panelDragCursor;
    private PanelDragZones? _panelDragZones;

    internal void ConfigurePanelDrag(bool enabled)
    {
        if (_panelDragEnabled == enabled) return;
        _panelDragEnabled = enabled;
        UpdatePanelDragGrip();
    }

    private void InitializePanelDrag(ReaderMediaSidebar panel)
    {
        Control header = panel.HeaderRow;
        header.AttachedToVisualTree += (_, _) => UpdatePanelDragGrip();
        _cancelPanelDrag = WorkspaceDrag.Source(header, (e, hit) =>
        {
            if (!ReadyForPanelDrag(panel) || e.KeyModifiers != KeyModifiers.None
                || WorkspaceDrag.Part<Button>(hit, header) != null
                || TopLevel.GetTopLevel(header) is not { } root) return null;

            long revision = ++_panelDragRevision;
            Size windowSize = root.ClientSize;
            var placement = (_panelPlacement, _layout.PanelSide);
            bool Current() => ReadyForPanelDrag(panel) && revision == _panelDragRevision
                && root.ClientSize == windowSize && placement == (_panelPlacement, _layout.PanelSide);

            return new(panel, Current, ShowPanelDragZones, FindPanelDragDrop);
        });
        UpdatePanelDragGrip();
    }

    private bool ReadyForPanelDrag(ReaderMediaSidebar panel) =>
        _panelDragEnabled && CanDragLayout && CanRunPanel && panel.IsEffectivelyVisible && !_panelObscured;

    internal bool TryCancelPanelDrag()
    {
        if (_panelDragZones is not { IsVisible: true }) return false;
        CancelPanelDrag();
        return true;
    }

    private void UpdatePanelDragGrip()
    {
        bool enabled = _panelDragEnabled && CanDragLayout && _panel?.HeaderRow.IsAttachedToVisualTree() == true;
        if (enabled == _panelDragGripEnabled) return;
        _panelDragGripEnabled = enabled;
        if (!enabled) CancelPanelDrag();
        LocalizePanelDrag();
    }

    private void LocalizePanelDrag()
    {
        if (_panel is not { } panel) return;
        panel.SetHeaderDragAffordance(
            _panelDragGripEnabled ? (_panelDragCursor ??= new Cursor(StandardCursorType.SizeAll)) : null,
            _panelDragGripEnabled ? Texts.T("media.layout.panelDrag.hint") : null);
    }

    private void CancelPanelDrag()
    {
        ++_panelDragRevision;
        _cancelPanelDrag?.Invoke();
    }

    private void ShowPanelDragZones(bool show)
    {
        if (!show)
        {
            if (_panelDragZones is { } existing) existing.IsVisible = false;
            return;
        }

        if (_bodySurface?.Child is not Panel host) return;
        if (_panelDragZones == null)
        {
            _panelDragZones = new PanelDragZones();
            host.Children.Add(_panelDragZones);
        }
        MediaPanelPlacementRoom room = PanelPlacementRoom();
        _panelDragZones.Show(room.SideFits, room.BottomFits);
    }

    private WorkspaceDrag.Drop? FindPanelDragDrop(Visual root, Point point)
    {
        if (_panelDragZones is not { IsVisible: true } zones || _bodySurface?.Child is not Panel host
            || root.TranslatePoint(point, host) is not { } local) return null;

        // The grid's host has bounds even if the pointer is released before the overlay's first render.
        MediaPanelPlacementRoom room = PanelPlacementRoom();
        if (PanelDragZones.HitTest(host.Bounds.Size, local, room.SideFits, room.BottomFits) is not { } edge) return null;
        string command = edge switch
        {
            PanelDragEdge.Left => MediaPanelKeys.PlacementLeftCommandId,
            PanelDragEdge.Right => MediaPanelKeys.PlacementRightCommandId,
            _ => MediaPanelKeys.PlacementBottomCommandId
        };
        return new(zones.Zone(edge), () => TryRunPanelPlacementCommand(command));
    }
}
