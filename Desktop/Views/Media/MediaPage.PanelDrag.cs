using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _panelDragEnabled = Config.MediaPanelDragDefault;
    private bool _panelDragGripEnabled;
    private Cursor? _panelDragCursor;
    private PanelDockDrag? _panelDockDrag;
    private Control? _panelLayoutLock;

    internal void ConfigurePanelDrag(bool enabled)
    {
        if (_panelDragEnabled == enabled) return;
        _panelDragEnabled = enabled;
        UpdatePanelDragGrip();
    }

    private void InitializePanelDrag(ReaderMediaSidebar panel)
    {
        Control header = panel.HeaderRow;
        _panelLayoutLock = PanelDockDrag.CreateLockIndicator("MediaPanelLayoutLock");
        panel.InsertLayoutLock(_panelLayoutLock);
        panel.ConfigureMediaDockMenu(PanelDockMenu, ApplyLayoutRow);
        _panelLayoutLock.IsVisible = _layoutLocked;
        header.AttachedToVisualTree += (_, _) => UpdatePanelDragGrip();
        _panelDockDrag = new PanelDockDrag(header, panel, () => _bodyRow,
            () => ReadyForPanelDrag(panel), PanelPlacementRoom, id => TryRunPanelPlacementCommand(id),
            includeLeft: true, namePrefix: "MediaPanelDrag",
            locked: () => _layoutLocked && CanRunPanel && panel.IsEffectivelyVisible && !_panelObscured,
            title: () => _panelRow?.Entry.Name ?? panel.Title.Text ?? Texts.T("media.layout.panel"));
        UpdatePanelDragGrip();
        LocalizePanelDrag();
    }

    private LayoutMenuModel PanelDockMenu()
    {
        MediaPanelPlacementRoom room = PanelPlacementRoom();
        List<LayoutMenuRow> rows = new(MediaLayoutMenu.PlacementRows(_panelPlacement, _layout.PanelSide,
            id => MediaLayoutMenu.PlacementDisabledReason(id, _layout, room, _layoutLocked)));
        rows.Add(new(LayoutMenuRowKind.Separator, "media.layout.dock.separator", string.Empty));
        rows.Add(MediaLayoutMenu.LockRow(_layoutLocked));
        rows.Add(MediaLayoutMenu.ResetRow(_layoutLocked));
        return new(string.Empty, rows);
    }

    private bool ReadyForPanelDrag(ReaderMediaSidebar panel) =>
        _panelDragEnabled && CanDragLayout && CanRunPanel && panel.IsEffectivelyVisible && !_panelObscured;

    internal bool TryCancelPanelDrag() => _panelDockDrag?.TryCancel() == true;

    private void UpdatePanelDragGrip()
    {
        bool enabled = _panelDragEnabled && CanDragLayout && _panel?.HeaderRow.IsAttachedToVisualTree() == true;
        if (_panelLayoutLock is { } icon) icon.IsVisible = _layoutLocked;
        if (enabled == _panelDragGripEnabled) return;
        _panelDragGripEnabled = enabled;
        if (!enabled) CancelPanelDrag();
        LocalizePanelDrag();
    }

    private void LocalizePanelDrag()
    {
        if (_panel is not { } panel) return;
        if (_panelLayoutLock is { } icon) PanelDockDrag.LocalizeLockIndicator(icon);
        panel.SetHeaderDragAffordance(
            _panelDragGripEnabled ? (_panelDragCursor ??= new Cursor(StandardCursorType.Hand)) : null,
            _panelDragGripEnabled ? Texts.T("media.layout.panelDrag.hint") : null);
    }

    private void CancelPanelDrag() => _panelDockDrag?.Cancel();
}
