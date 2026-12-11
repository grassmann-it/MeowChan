using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _panelDragEnabled = Config.MediaPanelDragDefault;
    private bool _panelDragHeaderEnabled;
    private PanelDockDrag? _panelDockDrag;
    private Control? _panelLayoutLock;
    private PanelDockDrag? _tagListDockDrag;

    private Control? VisiblePanelDockHeader =>
        _panel?.DockDragHeader is { IsEffectivelyVisible: true } header ? header : null;

    private void InitializeTagListDrag()
    {
        Control header = _tagSidebar.HeaderRow;
        bool Visible() => !_lifetime.IsCancellationRequested && !_panelObscured && _tagSidebar.IsEffectivelyVisible;
        _tagListDockDrag = new PanelDockDrag(header, _tagSidebar, () => _bodyRow, () => CanDragLayout && Visible(),
            () => MediaPanelPlacementRoom.Unconstrained,
            id => ApplyLayoutChoice(id switch
            {
                MediaPanelKeys.PlacementLeftCommandId => MediaLayoutMenu.SideLeftId,
                MediaPanelKeys.PlacementTopCommandId => MediaLayoutMenu.SideTopId,
                MediaPanelKeys.PlacementBottomCommandId => MediaLayoutMenu.SideBottomId,
                _ => MediaLayoutMenu.SideRightId
            }),
            includeLeft: true, namePrefix: "MediaTagListDrag",
            locked: () => _layoutLocked && Visible(), title: () => Texts.T("media.tags.title"),
            exclude: hit => WorkspaceDrag.Part<TwoWayToggle>(hit, header) != null);
        header.AttachedToVisualTree += (_, _) => UpdateTagListDragHeader();
    }

    private void UpdateTagListDragHeader()
    {
        if (!CanDragLayout) _tagListDockDrag?.TryCancel();
        PanelDockDrag.DescribeHeader(_tagSidebar.HeaderRow, CanDragLayout, "media.layout.tagListDrag.hint");
    }

    private MediaPageLayout ResolveTagListSide(MediaPageLayout next)
    {
        if (next.TagListSide == _layout.TagListSide || next.TagListAtHorizontalEdge || !_tagSidebar.IsVisible || !_panelShown || _panelAtBottom
            || (next.TagListSide == MediaTagListSide.Right) != (next.PanelSide == MediaPanelSide.Right)
            || _bodyRow is not { } body) return next;

        if (MediaPanelColumns.FitsSavedWidths(next, body.Bounds.Width, _plan?.Toolbar ?? true, stackedToolbar: false))
            return next;
        return next with { PanelSide = next.PanelSide == MediaPanelSide.Right ? MediaPanelSide.Left : MediaPanelSide.Right };
    }

    internal void ConfigurePanelDrag(bool enabled)
    {
        if (_panelDragEnabled == enabled) return;
        _panelDragEnabled = enabled;
        UpdatePanelDragHeader();
    }

    private void InitializePanelDrag(ReaderMediaSidebar panel)
    {
        Control header = panel.HeaderRow;
        _panelLayoutLock = PanelDockDrag.CreateLockIndicator("MediaPanelLayoutLock");
        panel.InsertLayoutLock(_panelLayoutLock);
        _panelLayoutLock.IsVisible = _layoutLocked;
        header.AttachedToVisualTree += (_, _) => UpdatePanelDragHeader();
        _panelDockDrag = new PanelDockDrag(header, panel, () => _bodyRow,
            () => ReadyForPanelDrag(panel), PanelPlacementRoom, id => TryRunPanelPlacementCommand(id),
            includeLeft: true, namePrefix: "MediaPanelDrag",
            locked: () => _layoutLocked && CanRunPanel && panel.IsEffectivelyVisible && !_panelObscured,
            title: () => _panelRow?.Entry.Name ?? panel.Title.Text ?? Texts.T("media.layout.panel"));
        panel.ConfigureMediaDockMenu(PanelDockMenu, ApplyLayoutRow, _panelDockDrag.TryCancel);
        UpdatePanelDragHeader();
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

    internal bool TryCancelPanelDrag() => _tagListDockDrag?.TryCancel() == true || _panelDockDrag?.TryCancel() == true;

    private void UpdatePanelDragHeader()
    {
        bool enabled = _panelDragEnabled && CanDragLayout && _panel?.HeaderRow.IsAttachedToVisualTree() == true;
        if (_panelLayoutLock is { } icon) icon.IsVisible = _layoutLocked;
        if (enabled == _panelDragHeaderEnabled) return;
        _panelDragHeaderEnabled = enabled;
        if (!enabled) CancelPanelDrag();
        LocalizePanelDrag();
    }

    private void LocalizePanelDrag()
    {
        if (_panel is not { } panel) return;
        if (_panelLayoutLock is { } icon) PanelDockDrag.LocalizeLockIndicator(icon);
        PanelDockDrag.DescribeHeader(panel.HeaderRow, _panelDragHeaderEnabled, "media.layout.panelDrag.hint");
    }

    private void CancelPanelDrag() => _panelDockDrag?.Cancel();
}
