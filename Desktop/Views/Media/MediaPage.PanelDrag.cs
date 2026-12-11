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
    private Cursor? _panelDragCursor;
    private PanelDockDrag? _panelDockDrag;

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
        _panelDockDrag = new PanelDockDrag(header, panel, () => _bodySurface?.Child as Panel,
            () => ReadyForPanelDrag(panel), PanelPlacementRoom, id => TryRunPanelPlacementCommand(id),
            includeLeft: true, namePrefix: "MediaPanelDrag");
        UpdatePanelDragGrip();
    }

    private bool ReadyForPanelDrag(ReaderMediaSidebar panel) =>
        _panelDragEnabled && CanDragLayout && CanRunPanel && panel.IsEffectivelyVisible && !_panelObscured;

    internal bool TryCancelPanelDrag() => _panelDockDrag?.TryCancel() == true;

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

    private void CancelPanelDrag() => _panelDockDrag?.Cancel();
}
