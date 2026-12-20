using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

public partial class MainWindow
{
    private PanelDockDrag? _downloadsDockDrag;
    private LayoutMenuPanel? _downloadsDockLayoutMenu;
    private MenuItem? _downloadsDockSubmenu;
    private bool UseDownloadsDockSubmenu => _downloadsDetailsAtBottom && !_downloadsDetailsFullHeight
        && !IsDownloadsWatcherTab && InspectorSelection.IsVisible && InspectorMoreActions.IsVisible
        && InspectorMoreActions.Flyout is MenuFlyout;

    private void PresentDownloadsDockSubmenu(MenuFlyout flyout)
    {
        if (_downloadsDockSubmenu != null) flyout.Items.Remove(_downloadsDockSubmenu);
        _downloadsDockSubmenu = null;
        if (!UseDownloadsDockSubmenu) return;
        _downloadsDockSubmenu = new MenuItem
        {
            Name = "DownloadsDockSubmenu", Header = Texts.T("media.layout.name"),
            Icon = CommandBindings.NamedIcon("panel-right"),
            ItemsSource = LayoutMenuBuilder.ToContextMenu(DownloadsDockLayoutRows(), ApplyDownloadsDockLayoutRow).ComposeItems()
        };
        flyout.Items.Insert(flyout.Items.IndexOf(InspectorRemoveButton), _downloadsDockSubmenu);
    }
    private Control? _downloadsDockLock;
    private Cursor? _downloadsDockDragCursor;
    private bool? _downloadsAutoOnSide;
    private bool _keepDownloadsDockContent;
    private ((int Index, double Offset) Anchor, int Visit)? _downloadsDockAnchor;

    // Reserve room for the grip, tabs and a stacked header before the destination is measured.
    private const double DownloadsDockChromeHeight = DetailsDockRules.Chrome + 48;
    private const double DownloadsDockChromeWidth = 24;
    private bool DownloadsStageOpen => ActiveInspectorTab == InspectorDetailTab.Media && _inspectorStagedEntry != null
        && InspectorMediaStageHost.IsEffectivelyVisible;
    private bool DownloadsSplitInUse => ActiveInspectorTab == InspectorDetailTab.Posts && InspectorSplitPane.IsEffectivelyVisible
        && (InspectorSplitVideo.IsLive || QuickTagPopover.Current is { IsOpen: true } tags
            && InspectorSplitPane.IsVisualAncestorOf(tags.Anchor));

    private double DownloadsActivePreviewMinimumHeight(bool bottom) => DownloadsStageOpen
        ? (bottom ? Config.InspectorStageBottomMinimumHeight : Config.InspectorStageRightMinimumHeight) + DownloadsDockChromeHeight
        : DownloadsSplitInUse ? DetailsDockRules.SplitMinimumContentHeight + DownloadsDockChromeHeight : 0;

    private double DownloadsActivePreviewMinimumWidth(bool bottom) => DownloadsStageOpen
        ? bottom ? Config.InspectorStageBottomMinimumWidth : Config.InspectorStageRightMinimumWidth
        : DownloadsSplitInUse ? ThreadPreviewRules.SplitAutoWidth + DownloadsDockChromeWidth : 0;

    private double DownloadsSideDockAvailableHeight => WorkspaceBody.Bounds.Height;

    private double DownloadsDockAvailableHeight => Math.Max(0, WorkspaceBody.Bounds.Height - DownloadsIntakeSection.Bounds.Height
        - DownloadsIntakeSection.Margin.Bottom);

    private bool CanUseDownloadsDockLayout => _workspaceInitialized && !_isClosing && _selectedPage == WorkspacePage.Downloads
        && WorkspaceInspector.IsEffectivelyVisible && !_largeReaderOpen && (_gallery == null || _gallerySuspended);

    private bool CanDragDownloadsDock => CanUseDownloadsDockLayout && _config.DownloadsPanelDrag && !_config.DownloadsLayoutLocked;

    private void InitializeDownloadsDockLayout()
    {
        _downloadsDockLock = PanelDockDrag.CreateLockIndicator("DownloadsDockLayoutLock");
        InspectorHeaderButtons.Children.Insert(0, _downloadsDockLock);
        InspectorHeader.AttachedToVisualTree += (_, _) => UpdateDownloadsDockDragAffordance();
        _downloadsDockDrag = new PanelDockDrag(InspectorHeader, WorkspaceInspector, () => WorkspaceBody,
            () => CanDragDownloadsDock, DownloadsPlacementRoom, id => TryRunDownloadsDockPlacement(id),
            includeLeft: true, namePrefix: "DownloadsPanelDrag",
            locked: () => CanUseDownloadsDockLayout && _config.DownloadsPanelDrag && _config.DownloadsLayoutLocked,
            title: () => PresentedInspectorTitle ?? Texts.T("detail.title"),
            exclude: hit => WorkspaceDrag.Part<SelectableTextBlock>(hit, InspectorHeader) is { } text
                && text.SelectionStart != text.SelectionEnd, previewBounds: DownloadsDockPreview);
        _downloadsDockDrag.DraggingChanged += dragging =>
        {
            if (dragging) ToolTip.SetTip(InspectorHeader, Texts.T("detail.dock.dragHint"));
            ToolTip.SetIsOpen(InspectorHeader, dragging);
            if (!dragging) ToolTip.SetTip(InspectorHeader, null);
        };

        var menu = new LayoutMenuPanel("DownloadsDockLayoutMenu", DownloadsDockLayoutRows, ApplyDownloadsDockLayoutRow, dockMenu: true);
        _downloadsDockLayoutMenu = menu;
        var scroller = new ScrollViewer
        {
            Content = menu, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var flyout = new Flyout
        {
            Content = scroller, Placement = PlacementMode.BottomEdgeAlignedRight, FlyoutPresenterClasses = { "gallery-overflow", "dock-layout-menu" }
        };
        DownloadsDockLayoutButton.Content = CommandBindings.NamedIcon("panel-right");
        PopupToggle.BindFlyout(DownloadsDockLayoutButton, flyout);
        DownloadsDockLayoutButton.Focusable = true;
        menu.CloseRequested += () => flyout.Hide();
        menu.AddHandler(KeyDownEvent, (_, e) => { if (menu.HandleMenuKey(e)) e.Handled = true; }, RoutingStrategies.Tunnel);
        flyout.Opening += (_, _) =>
        {
            scroller.MaxHeight = Math.Max(120, Bounds.Height - 72);
            menu.Refresh();
        };
        flyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (flyout.IsOpen) menu.FocusFirst(WorkspaceFocusInput.Current);
        }, DispatcherPriority.Loaded);
        flyout.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            var focused = FocusManager?.GetFocusedElement();
            if (!flyout.IsOpen && CanUseDownloadsDockLayout
                && (focused is null or TopLevel || focused is Control control && !control.IsAttachedToVisualTree()))
                DownloadsDockLayoutButton.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        ApplyDownloadsDockLock();
    }

    private Rect DownloadsDockPreview(PanelDragEdge edge)
    {
        if (WorkspaceContentGrid.TranslatePoint(default, WorkspaceBody) is not { } origin) return default;
        Rect area = new(origin, WorkspaceContentGrid.Bounds.Size);
        double intake = DownloadsIntakeSection.Bounds.Height + DownloadsIntakeSection.Margin.Bottom;
        if (edge is PanelDragEdge.Left or PanelDragEdge.Right)
        {
            bool overlay = Bounds.Width < ThreadPreviewRules.NarrowWidth;
            double active = DownloadsActivePreviewMinimumWidth(bottom: false);
            double width = overlay
                ? Math.Min(area.Width, Math.Max(Config.DownloadsInspectorDockWidthDefault, active))
                : Math.Clamp(Math.Max(_workspaceInspectorWidth ?? ThreadPreviewRules.DefaultDockWidth(Bounds.Width), active),
                    Config.DownloadsInspectorDockWidthMinimum, ThreadPreviewRules.MaximumDockWidth(area.Width));
            double top = overlay ? intake + (IsDownloadsWatcherTab ? DownloadsListHeader.Bounds.Height : 0) : 0;
            return new Rect(edge == PanelDragEdge.Left ? area.Left : area.Right - width, area.Top + top, width, Math.Max(0, area.Height - top));
        }
        bool atTop = edge == PanelDragEdge.Top;
        double available = atTop ? WorkspaceBody.Bounds.Height : DownloadsDockAvailableHeight;
        DataGrid list = DownloadList(DownloadsTabs.SelectedIndex == 1);
        var tokens = DesignTokenRuntime.Current(ActualThemeVariant);
        double header = tokens.Layout.TableHeaderHeight(tokens.Typography);
        double minimum = MeasureDownloadsDockListMinimum(list, header, atTop, intake);
        bool sameEdge = _downloadsDetailsAtBottom && _downloadsDetailsAtTop == atTop;
        DetailsDockFit fit = FitDownloadsDock((_config.DownloadsDetailsDockSize, _config.DownloadsDetailsDockHeight),
            sameEdge && _downloadsDetailsFullHeight, available, minimum, atTop ? intake : 0, DownloadsStageOpen || DownloadsSplitInUse);
        double height = fit.ListHidden ? fit.Height : Math.Max(0, fit.Height - DetailsDockRules.Grip);
        return new Rect(area.Left, atTop ? area.Top : area.Bottom - height, area.Width, height);
    }

    private MediaPanelPlacementRoom DownloadsPlacementRoom()
    {
        var (sideFits, minimumWidth) = DownloadsSidePlacementRoom(overlay: Bounds.Width < ThreadPreviewRules.NarrowWidth);
        double bottomHeight = _downloadsDetailsListMinimum + Math.Max(DetailsDockRules.CompactHeight, DownloadsActivePreviewMinimumHeight(bottom: true));
        return new MediaPanelPlacementRoom(sideFits && DownloadsSideDockAvailableHeight >= DownloadsActivePreviewMinimumHeight(bottom: false),
            minimumWidth, (DownloadsDockAvailableHeight <= 0 || DownloadsDockAvailableHeight >= bottomHeight)
                && WorkspaceContentGrid.Bounds.Width >= DownloadsActivePreviewMinimumWidth(bottom: true), Math.Ceiling(bottomHeight));
    }

    private (bool Fits, double MinimumWidth) DownloadsSidePlacementRoom(bool overlay)
    {
        double needed = DownloadsActivePreviewMinimumWidth(bottom: false);
        double minimumWidth = needed + (overlay ? 0 : ThreadPreviewRules.ListMinimumWidth + ThreadPreviewRules.SplitGrip);
        return (needed == 0 || WorkspaceContentGrid.Bounds.Width >= minimumWidth, minimumWidth);
    }

    private bool DownloadsActivePreviewFits(bool bottom)
    {
        if (bottom)
            return DownloadsPlacementRoom().BottomFits;
        return DownloadsSidePlacementRoom(overlay: false).Fits
            && DownloadsSideDockAvailableHeight >= DownloadsActivePreviewMinimumHeight(bottom: false);
    }

    internal bool TryCancelDownloadsDockDrag() => _downloadsDockDrag?.TryCancel() == true;

    private void BeginDownloadsDockMove()
    {
        _downloadsDockDrag?.Cancel();
        CaptureDownloadsDockViewport();
        _keepDownloadsDockContent = DownloadsStageOpen || DownloadsSplitInUse;
        _inspectorMediaDockPlacementPending = true;
        _inspectorStageDragging = false;
        QueueInspectorContentLayout();
    }

    private void CaptureDownloadsDockViewport()
    {
        if (_inspectorMediaDockPlacementPending) return;
        if (InspectorRecentList.IsEffectivelyVisible && InspectorRecentList.SavePostPlacement().Anchor is { } posts)
            InspectorRecentList.RestoreDockViewport(posts);
        if (InspectorMediaGrid.IsEffectivelyVisible && InspectorMediaGrid.CaptureScrollAnchor() is { } media)
            _downloadsDockAnchor = (media, _inspectorMediaVisit);
    }

    private void RestoreDownloadsDockViewport()
    {
        var anchor = _downloadsDockAnchor;
        _downloadsDockAnchor = null;
        if (anchor is not { } saved || saved.Visit != _inspectorMediaVisit || !InspectorMediaGrid.IsEffectivelyVisible) return;
        if (_inspectorStageTransitionQueued) _inspectorStagePendingAnchor = saved.Anchor;
        else QueueInspectorStageTransitionSync(saved.Anchor, revealSelection: false, returnFocus: false);
    }

    private string? DownloadsDockPlacementDisabledReason(string id)
    {
        if (_config.DownloadsLayoutLocked) return Texts.T("media.layout.lockedReason");
        string row = MediaLayoutMenu.RowIdForCommand(id) ?? id;
        double height = DownloadsActivePreviewMinimumHeight(bottom: false);
        if (row is MediaLayoutMenu.PanelSideLeftId or MediaLayoutMenu.PanelSideRightId && height > DownloadsSideDockAvailableHeight)
            return Texts.T("media.layout.panelPlacement.needsHeight", Math.Ceiling(height));
        double width = DownloadsActivePreviewMinimumWidth(bottom: true);
        if (row is MediaLayoutMenu.PanelPlacementBottomId or MediaLayoutMenu.PanelPlacementTopId && width > WorkspaceContentGrid.Bounds.Width)
            return Texts.T("media.layout.panelPlacement.needsWidth", Math.Ceiling(width));
        return MediaLayoutMenu.PlacementRoomDisabledReason(row, DownloadsPlacementRoom());
    }

    private static ThreadPreviewPlacement? DownloadsPlacementFor(string command) => command switch
    {
        MediaPanelKeys.PlacementLeftCommandId => ThreadPreviewPlacement.Left,
        MediaPanelKeys.PlacementRightCommandId => ThreadPreviewPlacement.Right,
        MediaPanelKeys.PlacementBottomCommandId => ThreadPreviewPlacement.Bottom,
        MediaPanelKeys.PlacementTopCommandId => ThreadPreviewPlacement.Top,
        MediaPanelKeys.PlacementAutoCommandId => ThreadPreviewPlacement.Auto,
        _ => null
    };

    private bool CanRunDownloadsDockPlacement(string id) => CanUseDownloadsDockLayout
        && DownloadsPlacementFor(id) != null && DownloadsDockPlacementDisabledReason(id) == null;

    internal bool TryRunDownloadsDockPlacement(string id)
    {
        if (!CanRunDownloadsDockPlacement(id) || DownloadsPlacementFor(id) is not { } placement) return false;
        if (_config.ThreadPreviewPlacement == placement) return true;
        SetDownloadsDockPlacement(placement);
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.ThreadPreviewPlacement = placement),
            "downloads.dock.placement");
        return true;
    }

    private void SetDownloadsDockPlacement(ThreadPreviewPlacement placement)
    {
        _downloadsDockDrag?.Cancel();
        bool moveOpenInspector = !IsDownloadsWatcherTab && DownloadsDetailsVisible;
        _config.ThreadPreviewPlacement = placement;
        if (placement == ThreadPreviewPlacement.Auto) _downloadsAutoOnSide = null;
        // A drop or a placement command explicitly opens the destination, even when
        // moving from an automatically opened side to a previously closed bottom dock.
        if (moveOpenInspector) ChooseDownloadsInspector(open: true);
        UpdateWorkspaceLayout();
    }

    private LayoutMenuModel DownloadsDockLayoutRows()
    {
        MediaSidebarPlacement placement = _config.ThreadPreviewPlacement switch
        {
            ThreadPreviewPlacement.Left or ThreadPreviewPlacement.Right => MediaSidebarPlacement.Right,
            ThreadPreviewPlacement.Bottom => MediaSidebarPlacement.Bottom,
            ThreadPreviewPlacement.Top => MediaSidebarPlacement.Top,
            _ => MediaSidebarPlacement.Auto
        };
        MediaPanelSide side = _config.ThreadPreviewPlacement == ThreadPreviewPlacement.Left ? MediaPanelSide.Left : MediaPanelSide.Right;
        List<LayoutMenuRow> rows = new(MediaLayoutMenu.PlacementRows(placement, side, DownloadsDockPlacementDisabledReason));
        rows.Add(new(LayoutMenuRowKind.Separator, "detail.dock.layout.separator", string.Empty));
        rows.Add(MediaLayoutMenu.LockRow(_config.DownloadsLayoutLocked));
        rows.Add(ViewFlyout.MoreRow());
        return new(string.Empty, rows);
    }

    private void ApplyDownloadsDockLayoutRow(LayoutMenuRow row)
    {
        if (_selectedPage != WorkspacePage.Downloads || !row.Enabled) return;
        if (row.CommandId is { } command)
        {
            if (DownloadsPlacementFor(command) is { } placement)
            {
                if (CanUseDownloadsDockLayout) TryRunDownloadsDockPlacement(command);
                else if (DownloadsDockPlacementDisabledReason(command) == null)
                {
                    SetDownloadsDockPlacement(placement);
                    OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.ThreadPreviewPlacement = placement),
                        "downloads.dock.placement");
                }
            }
            return;
        }

        switch (row.Id)
        {
            case MediaLayoutMenu.LockId:
                bool locked = !_config.DownloadsLayoutLocked;
                void SaveLock(Config config)
                {
                    config.DownloadsLayoutLocked = locked;
                    if (!locked) config.DownloadsPanelDrag = true;
                }
                SaveLock(_config);
                ApplyDownloadsDockLock();
                UpdateWorkspaceLayout();
                OpenActions.Start(() => _session.SaveViewPreferencesAsync(SaveLock), "downloads.dock.lock");
                break;
            case ViewFlyout.MoreId:
                DownloadsDockLayoutButton.Flyout?.Hide();
                Dispatcher.UIThread.Post(() => _downloadsView.Show(DownloadsColumnsButton), DispatcherPriority.Background);
                break;
        }
    }

    private void ApplyDownloadsDockLock()
    {
        bool editable = !_config.DownloadsLayoutLocked;
        if (_downloadsDockLock is { } icon) icon.IsVisible = !editable;
        WorkspaceInspectorSplitter.IsEnabled = DownloadsDetailsGrip.IsEnabled = editable;
        InspectorMediaStageGrip.IsEnabled = InspectorSplitGrip.IsEnabled = editable;
        InspectorDockSizeSettings.IsEnabled = InspectorSplitModeChoice.IsEnabled = InspectorSplitShare.IsEnabled = editable;
        DownloadsDetailsCollapse.IsEnabled = DownloadsDetailsFull.IsEnabled = editable;
        if (!editable)
        {
            _downloadsDetailsFullHeight = false;
            _downloadsDetailsDrag = null;
            _inspectorStageDragging = false;
        }
        UpdateDownloadsDockDragAffordance();
    }

    private void LocalizeDownloadsDockLayout()
    {
        if (_downloadsDockLock is { } icon) PanelDockDrag.LocalizeLockIndicator(icon);
        string title = Texts.T("detail.previewPlacement");
        AutomationProperties.SetName(DownloadsDockLayoutButton, title);
        SetInspectorTip(DownloadsDockLayoutButton, title);
        UpdateDownloadsDockDragAffordance();
        if (DownloadsDockLayoutButton.Flyout?.IsOpen == true) _downloadsDockLayoutMenu?.Refresh();
    }

    private void UpdateDownloadsDockDragAffordance()
    {
        bool enabled = _config.DownloadsPanelDrag && !_config.DownloadsLayoutLocked;
        if (!enabled) _downloadsDockDrag?.Cancel();
        InspectorHeader.Cursor = enabled && InspectorHeader.IsAttachedToVisualTree()
            ? _downloadsDockDragCursor ??= new Cursor(StandardCursorType.Hand) : null;
        string? hint = enabled ? Texts.T("detail.dock.dragHint") : null;
        AutomationProperties.SetHelpText(InspectorHeader, hint);
    }

    private void ResetDownloadsDockLayout()
    {
        string profile = _config.WorkspaceMode;
        void ResetGeometry(Config config)
        {
            config.ThreadPreviewPlacement = ThreadPreviewPlacement.Auto;
            config.DownloadsInspectorDockWidth = null;
            config.DownloadsInspectorClosedWide = false;
            config.DownloadsDetailsDockSize = DetailsDockSize.Half;
            config.DownloadsDetailsDockHeight = Config.DownloadsDetailsDockHeightDefault;
            config.DownloadsDetailsListRows = Config.DownloadsDetailsListRowsDefault;
            config.GetLayoutProfile(profile).InspectorSplitModeOverride = null;
            config.InspectorSplitPostsPercent = Config.InspectorSplitPostsPercentDefault;
            config.InspectorStageRightPercent = Config.InspectorStageRightPercentDefault;
            config.SetInspectorStagePercent(bottom: true, Config.InspectorStageBottomPercentDefault, manual: false);
            config.DownloadMediaSections = config.DownloadMediaSections.RestoreAutomatic();
        }

        // A pending splitter save must not reapply the dimensions that were just reset.
        _pendingInspectorDockWidth = null;
        _pendingDownloadsDetailsDock = null;
        _workspaceInspectorWidth = null;
        _downloadsDetailsLastExpanded = DetailsDockSize.Half;
        _downloadsDetailsDrag = null;
        _downloadsDetailsFullHeight = false;
        _inspectorStageDragging = false;
        _keepDownloadsDockContent = DownloadsStageOpen || DownloadsSplitInUse;
        ResetGeometry(_config);
        InspectorMediaStage?.ConfigureStageSections(_config.DownloadMediaSections);
        SetDownloadsDockPlacement(ThreadPreviewPlacement.Auto);
        QueueInspectorContentLayout();
        OpenActions.Start(() => _session.SaveViewPreferencesAsync(ResetGeometry), "downloads.dock.reset");
    }
}
