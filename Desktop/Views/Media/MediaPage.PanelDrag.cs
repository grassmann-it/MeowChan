using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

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
            title: () => _panelRow?.Entry.Name ?? panel.Title.Text ?? Texts.T("media.layout.panel"), previewBounds: PanelDockPreview);
        panel.ConfigureMediaDockMenu(PanelDockMenu, ApplyLayoutRow, _panelDockDrag.TryCancel);
        UpdatePanelDragHeader();
        LocalizePanelDrag();
    }

    private Rect PanelDockPreview(PanelDragEdge edge)
    {
        if (_bodyRow is not { } host || _plan is not { } plan) return default;
        Size size = host.Bounds.Size;
        var density = DesignTokenRuntime.Current(ActualThemeVariant).Layout;
        bool horizontal = edge is PanelDragEdge.Top or PanelDragEdge.Bottom;
        bool right = edge == PanelDragEdge.Right;
        double room = MediaPanelAvailableVertical(includeTagStrip: false);
        double minimum = MediaPanelContentMinimumHeight();
        double stripHeight = MeasureTagStripHeight(plan, size.Width, TagStripMaximum(room, minimum, horizontal));
        double stripTrack = stripHeight > 0 ? stripHeight + AdaptiveMediaDockRules.GripHeight : 0;
        double top = _layout.TagListSide == MediaTagListSide.Top ? stripTrack : 0;
        double bottom = size.Height - (_layout.TagListSide == MediaTagListSide.Bottom ? stripTrack : 0);
        int requestedWidth = _layout.PanelWidthAt(size.Width, ReadAutomaticPanelWidthPercent?.Invoke() ?? Config.MediaPanelAutoWidthPercentDefault);
        var columns = MediaPanelColumns.ForSide(_layout with { PanelWidth = requestedWidth },
            size.Width, !horizontal, plan.Toolbar, stackedToolbar: !_layout.HasSideTagList);
        bool sideTags = plan.TagList && !_layout.TagListAtHorizontalEdge
            && MediaPanelColumns.TagListShown(_layout, size.Width, columns, plan.Toolbar);
        bool tagsRight = _layout.TagListSide == MediaTagListSide.Right;
        double tagTrack = sideTags ? columns.TagListWidth + HandleWidth : 0;

        if (!horizontal)
        {
            double farEdge = right ? size.Width - (tagsRight ? tagTrack : 0) : (!tagsRight ? tagTrack : 0);
            double inset = sideTags && tagsRight == right ? 0 : density.PageInset.Right;
            double x = right ? farEdge - inset - columns.PanelWidth : farEdge + inset;
            top += density.SpacePageInset;
            return new Rect(x, top, columns.PanelWidth, Math.Max(0, bottom - density.PageInset.Bottom - top));
        }

        double available = Math.Max(1, room - stripTrack);
        int desired = AdaptiveMediaDockRules.PreferredHeight(_panelDockHeight, _panelDockHeightManual, available,
            _panelPreferences.MediaDockAutoHeightPercent);
        double dockHeight = AdaptiveMediaDockRules.EffectiveBottomHeight(desired, available, minimum);
        if (edge == PanelDragEdge.Top)
            return new Rect(SidebarMargin, top + density.SpacePageInset, Math.Max(0, size.Width - 2 * SidebarMargin),
                Math.Max(0, dockHeight - density.SpacePageInset));
        double left = sideTags && !tagsRight ? tagTrack : density.PageInset.Left;
        double end = size.Width - (sideTags && tagsRight ? tagTrack : density.PageInset.Right);
        return new Rect(left, bottom - dockHeight, Math.Max(0, end - left), Math.Max(0, dockHeight - density.PageInset.Bottom));
    }

    private LayoutMenuModel PanelDockMenu()
    {
        MediaPanelPlacementRoom room = PanelPlacementRoom();
        List<LayoutMenuRow> rows = new(MediaLayoutMenu.PlacementRows(_panelPlacement, _layout.PanelSide,
            id => MediaLayoutMenu.PlacementDisabledReason(id, _layout, room, _layoutLocked)));
        rows.Add(new(LayoutMenuRowKind.Separator, "media.layout.dock.separator", string.Empty));
        rows.Add(MediaLayoutMenu.LockRow(_layoutLocked));
        rows.Add(ViewFlyout.MoreRow());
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
