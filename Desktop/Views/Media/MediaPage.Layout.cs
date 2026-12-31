using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Feedback;
using MeowChan.Diagnostics;

namespace MeowChan;

// The Media View flyout and the grid context menu share the same layout choices.
public sealed partial class MediaPage
{
    /// <summary>The space the tag list keeps from the page edge (the sidebar's own margin); the column is this much wider than the list.</summary>
    internal const double SidebarMargin = WorkspaceMetrics.Space12;
    /// <summary>The width of the drag handle between the tag list and the grid.</summary>
    internal const double HandleWidth = PanelResizeGrip.DockGap;

    private readonly Button _layoutButton = new() { Name = "MediaLayout" };
    private ViewFlyout _mediaView = null!;
    private Flyout _layoutFlyout => _mediaView.Flyout;
    internal Action? OpenMediaViewSettingsRequested { get; set; }
    private readonly TextBlock _layoutLabel = new() { Name = "MediaLayoutLabel", VerticalAlignment = VerticalAlignment.Center };
    private readonly PanelResizeGrip _tagHandle = new()
    {
        Name = "MediaTagListHandle", IsVisible = false, DrawHandleOnly = true, Orientation = Orientation.Vertical,
        ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Brushes.Transparent,
        KeyboardIncrement = PanelResizeGrip.KeyboardStep
    };
    private readonly PanelResizeGrip _panelHandle = new()
    {
        Name = "MediaPanelHandle", IsVisible = false, DrawHandleOnly = true, Background = Brushes.Transparent,
        KeyboardIncrement = PanelResizeGrip.KeyboardStep
    };
    private MediaPageLayout _layout = MediaPageLayout.Standard;
    private MediaPageLayoutPlan? _plan;
    private MediaTileAppearance _tileAppearance = MediaTileMetrics.Standard;
    private readonly StackPanel _pageHeader = new()
    {
        Name = "MediaPageHeader",
        [!MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPageHeading),
        [!StackPanel.SpacingProperty] = new DynamicResourceExtension(DesignTokenKeys.LayoutSpaceControlGap),
        Classes = { "workspace-page-header" }
    };
    private Grid? _bodyRow, _contentGrid;
    private Border? _bodySurface;
    private Control? _chipRow;
    private bool _layoutInstalled, _statusAttention;
    private double _appliedTagListWidth, _appliedPanelWidth, _panelEdge = SidebarMargin;
    private bool _panelHasItems = true;
    private bool ShowPanelEmptyState => _tiles.Count > 0;
    private MediaSidebarPlacement _panelPlacement = MediaSidebarPlacement.Auto;
    private bool _emptyPanelHeightAdjusted;
    private bool _panelDockHeightManual;
    private int _panelDockHeight = AdaptiveMediaDockRules.BottomHeightDefault;
    private readonly AdaptiveMediaDockState _panelDockState = new();
    private bool _panelAtBottom, _panelCollapsedByHeight;
    private bool _layoutLocked;

    /// <summary>Saves the layout of the profile (the tag list switch and the rest); null: nothing is saved.</summary>
    internal Func<MediaPageLayout, Task>? SaveLayoutAsync { get; set; }
    /// <summary>Saves the layout lock state of the profile; null: nothing is saved.</summary>
    internal Func<bool, Task>? SaveLayoutLockAsync { get; set; }
    /// <summary>Whether splitter handles, position rows, drag and layout reset are locked.</summary>
    internal bool IsLayoutLocked => _layoutLocked;
    /// <summary>Whether layout dragging (splitters and panel drag) is currently permitted.</summary>
    internal bool CanDragLayout => !_layoutLocked && !_lifetime.IsCancellationRequested;
    /// <summary>The layout as it is now (the tag list switch included).</summary>
    internal MediaPageLayout PageLayout => _layout;
    /// <summary>What the layout shows now (tests and smokes).</summary>
    internal MediaPageLayoutPlan? LayoutPlan => _plan;
    /// <summary>The "Layout ▾" button of the toolbar.</summary>
    internal Button LayoutButton => _layoutButton;
    /// <summary>The flyout of the "Layout ▾" button (smokes and tests).</summary>
    internal Flyout LayoutFlyout => _layoutFlyout;
    internal ViewFlyout MediaView => _mediaView;
    /// <summary>The drag handle on the edge of the tag list (smokes).</summary>
    internal GridSplitter TagListHandle => _tagHandle;
    /// <summary>What the tiles look like now.</summary>
    internal MediaTileAppearance TileAppearance => _tileAppearance;

    private void InitializeLayoutButton()
    {
        _mediaView = new("MediaViewFlyout", ReadMediaView, ApplyLayoutRow, "view.mediaSettings",
            () => OpenMediaViewSettingsRequested?.Invoke());
        PopupToggle.BindFlyout(_layoutButton, _layoutFlyout);
        ViewFlyout.SetTrigger(_layoutButton, _layoutLabel);
        AddHandler(KeyDownEvent, OnMediaViewKeyDown, RoutingStrategies.Tunnel);
        _mediaView.Surface.AddHandler(KeyDownEvent, OnMediaViewKeyDown, RoutingStrategies.Bubble);
    }

    private void OnMediaViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _focusMode || _lifetime.IsCancellationRequested || ShortcutService.IsCapturing
            || CommandRouter.IsNativeInput(e.Source, e.Key) || !ShortcutService.Current.Matches(e, "media.view", "media")) return;
        e.Handled = true;
        if (_mediaView.IsOpen) _mediaView.Hide();
        else OpenMediaView();
    }

    private void OpenMediaView()
    {
        Control anchor = _layoutButton.IsEffectivelyVisible ? _layoutButton : _more;
        if (anchor.IsEffectivelyVisible) _mediaView.Show(anchor);
    }

    internal ViewFlyoutModel ReadMediaView()
    {
        LayoutMenuModel model = MediaLayoutMenu.Rows(EffectivePanelLayout, PanelHint(), _panelPlacement, PanelPlacementRoom(), _layoutLocked);
        LayoutMenuRow Row(string id) => model.Find(id)!;
        ViewRow Toggle(string id) => ViewRow.Switch(Row(id));
        LayoutMenuRow Short(string id, string labelKey, string? icon = null) =>
            Row(id) with { Label = Texts.T(labelKey), IconKey = icon };
        LayoutMenuRow SizeChoice(string id, string labelKey) =>
            Short(id, labelKey) with { AccessibleName = Row(id).Label };
        LayoutMenuRow[] PanelPositions() => model.Rows.Where(row => row.Group == MediaLayoutMenu.PanelSideGroup).ToArray();
        List<ViewRow> shows = [Toggle(MediaLayoutMenu.TagListId), Toggle(MediaLayoutMenu.PanelId),
            ViewRow.Switch(new(LayoutMenuRowKind.Toggle, MediaInfoSections.InfoKey, Texts.T(MediaInfoSections.InfoKey))
                { Checked = _panel is { } panel ? panel.InfoVisible : !_panelAtBottom && CurrentPanelSections.ShowsInfo(false) })];
        if (!_panelAtBottom)
            shows.Add(ViewRow.Switch(MediaInfoSections.AutomaticRow(_panel?.AutomaticSections ?? CurrentPanelSections.UsesAutomaticSections)));
        if (!_panelAtBottom) shows.Add(ViewRow.Switch(MediaTagDock.FillRow(ReadTagDockPreferences?.Invoke().FillFreeSpace ?? true)));
        shows.AddRange([Toggle(MediaLayoutMenu.ChipsId), Toggle(MediaLayoutMenu.StatusId)]);
        return new(
        [
            new("view.show", shows),
            new("view.arrange",
            [
                new(Texts.T("media.tagList"), ViewRowKind.Segment,
                [
                    Short(MediaLayoutMenu.SideLeftId, "media.layout.side.left", "panel-left"),
                    Short(MediaLayoutMenu.SideRightId, "media.layout.side.right", "panel-right"),
                    Short(MediaLayoutMenu.SideTopId, MediaLayoutMenu.SideTopId, PanelDragZones.Icon(PanelDragEdge.Top)),
                    Short(MediaLayoutMenu.SideBottomId, MediaLayoutMenu.SideBottomId, PanelDragZones.Icon(PanelDragEdge.Bottom))
                ]),
                new(Texts.T("media.layout.panel"), ViewRowKind.Segment, PanelPositions()),
                ViewRow.Switch(MediaPageLayout.AutomaticWidthRow(_layout.UsesAutomaticPanelWidth, !_layoutLocked)),
                Toggle(MediaLayoutMenu.LockId)
            ]),
            new("view.tiles",
            [
                new(Texts.T("view.size"), ViewRowKind.Segment,
                [
                    SizeChoice(MediaLayoutMenu.SizeSmallId, "view.size.small"), SizeChoice(MediaLayoutMenu.SizeMediumId, "view.size.medium"),
                    SizeChoice(MediaLayoutMenu.SizeLargeId, "view.size.large")
                ]),
                new(Texts.T("booru.tiles.fit"), ViewRowKind.Segment,
                [
                    new(LayoutMenuRowKind.Choice, "view.fit", Texts.T("gallery.fit"))
                        { Checked = !GetValue(SlotImage.CropProperty), Hint = Texts.T("booru.tiles.fit.letterbox") },
                    new(LayoutMenuRowKind.Choice, "view.crop", Texts.T("view.crop"))
                        { Checked = GetValue(SlotImage.CropProperty), Hint = Texts.T("booru.tiles.fit.crop") }
                ]),
                new(Texts.T("view.caption"), ViewRowKind.Chips,
                [
                    Short(MediaLayoutMenu.CaptionNameId, "view.caption.name"), Short(MediaLayoutMenu.CaptionTagsId, "view.caption.tags"),
                    Short(MediaLayoutMenu.CaptionQueueId, "view.caption.queue"), Short(MediaLayoutMenu.CaptionSourceId, "view.caption.source"),
                    Short(MediaLayoutMenu.CaptionDetailsId, "view.caption.extra")
                ], Stacked: true),
                new(Texts.T("view.preset"), ViewRowKind.Segment,
                    model.Rows.Where(row => row.Group == MediaLayoutMenu.PresetGroup).ToArray(), Stacked: true)
            ])
        ], Row(MediaLayoutMenu.ResetId));
    }

    private void ApplyLayoutRow(LayoutMenuRow row)
    {
        if (!row.Enabled) return;
        if (row.Id == MediaPageLayout.AutoWidthKey)
            ApplyLayout(_layout with { PanelWidth = Config.MediaPanelWidthDefault, ManualPanelWidth = false });
        else if (row.Id == MediaInfoSections.InfoKey) EnsurePanel().ToggleInfoPanel();
        else if (row.Id == MediaInfoSections.AutomaticKey) EnsurePanel().SetAutomaticSections(!row.Checked);
        else if (row.Id == MediaTagDock.FillKey) SavePanelSetting?.Invoke(config => config.TagDock = config.TagDock with { FillFreeSpace = !row.Checked });
        else if (row.Id is "view.fit" or "view.crop")
        {
            bool crop = row.Id == "view.crop";
            ((Control?)TopLevel.GetTopLevel(this) ?? this).SetValue(SlotImage.CropProperty, crop);
            SavePanelSetting?.Invoke(config => config.MediaTileCrop = crop);
        }
        else if (row.Id == ViewFlyout.MoreId)
            Dispatcher.UIThread.Post(() => OpenMediaView(), DispatcherPriority.Background);
        else
            ApplyLayoutChoice(row.Id);
    }

    internal bool ApplyLayoutChoice(string rowId, bool save = true)
    {
        if (_lifetime.IsCancellationRequested) return false;
        if (MediaLayoutMenu.Apply(rowId, new MediaPageLayoutChoice(_layout, _panelPlacement, _panelDockHeight, _layoutLocked, _panelDockHeightManual)) is not { } next)
            return false;
        if (rowId == MediaLayoutMenu.PanelId)
            next = next with { Layout = WithPanelEnabled(!PanelEnabled) };
        if (rowId == MediaLayoutMenu.PresetGridSidebarId || rowId == MediaLayoutMenu.ResetId && !_layoutLocked)
            next = next with { Layout = next.Layout with
            {
                Panel = rowId == MediaLayoutMenu.PresetGridSidebarId && _useWidePanel ? _layout.Panel : next.Layout.Panel,
                PanelClosedWide = _layout.PanelClosedWide.Set(_workView, false)
            } };
        if (rowId is MediaLayoutMenu.SideLeftId or MediaLayoutMenu.SideRightId)
            next = next with { Layout = ResolveTagListSide(next.Layout) };
        ApplyLayoutChoice(next, save);
        if (rowId == MediaLayoutMenu.ResetId && save) EnsurePanel().SetAutomaticSections(true);
        return true;
    }

    internal void ApplyLayoutChoice(MediaPageLayoutChoice next, bool save = true)
    {
        if (_lifetime.IsCancellationRequested) return;
        MediaPageLayoutChoice normalized = next.Normalized();
        bool layoutChanged = normalized.Layout != _layout || normalized.Layout.TagList != _booruModeOn;
        bool placementChanged = normalized.PanelPlacement != _panelPlacement;
        bool heightChanged = normalized.PanelDockHeight != _panelDockHeight || normalized.ManualDockHeight != _panelDockHeightManual;
        bool lockChanged = normalized.LayoutLocked != _layoutLocked;
        if (lockChanged)
        {
            _layoutLocked = normalized.LayoutLocked;
            _panelDockState.ClearDrag();
            ApplyHandleLockState(restoreGridFocus: true);
        }
        if (placementChanged || heightChanged)
        {
            _panelPlacement = normalized.PanelPlacement;
            _panelDockHeight = normalized.PanelDockHeight;
            _panelDockHeightManual = normalized.ManualDockHeight;
            if (heightChanged) _emptyPanelHeightAdjusted = _panelDockHeightManual;
            _panelDockState.ClearDrag();
            if (placementChanged)
            {
                if (_panelDockState.WasOnSide == false) _panelDockState.WasOnSide = null;
                if (_panelDockState.WasAtBottom == false) _panelDockState.WasAtBottom = null;
            }
        }
        if (layoutChanged)
            ApplyLayout(normalized.Layout, save);
        else if (placementChanged || heightChanged || lockChanged)
        {
            if (_panelMountDeferred && PanelEnabled) MountDeferredPanel();
            else if (_plan is { } plan) LayoutBody(plan);
        }
        else if (_panelMountDeferred && PanelEnabled)
            MountDeferredPanel();
        if (save && (placementChanged || heightChanged))
            SavePanelDock();
        if (save && lockChanged)
            SaveLayoutLock();
    }

    // The same rows as menu items (new at every call: a control has one parent, the submenu under More and the context menu each take their own).
    internal IReadOnlyList<Control> LayoutMenuItems() =>
        ContextMenuBuilder.Build(LayoutMenuBuilder.ToContextMenu(MediaLayoutMenu.Rows(EffectivePanelLayout, PanelHint(), _panelPlacement, PanelPlacementRoom(), _layoutLocked), ApplyLayoutRow, Texts.T("view.name")).ToModel())?.ItemsSource
            is IEnumerable<Control> items ? items.ToArray() : [];

    private MenuItem LayoutSubmenu()
    {
        MenuItem item = new()
        {
            Header = Texts.T(ViewFlyout.MoreId), Name = "MediaLayoutSubmenu",
            Icon = CommandBindings.NamedIcon(ViewFlyout.Icon)
        };
        item.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenMediaView(), DispatcherPriority.Background);
        return item;
    }

    private void LocalizeLayout()
    {
        ViewFlyout.LocalizeTrigger(_layoutButton, _layoutLabel, "media.view", "media");
        LocalizeTagListHandle();
    }

    // The Layout menu's panel row reports the width or height needed to show the panel when collapsed by space.
    private string? PanelHint() => _plan is { } plan
        ? AdaptiveMediaDockGrip.CollapseHint(_panelCollapsed, _panelCollapsedByHeight,
            "media.layout.panel.collapsed", "media.layout.panel.collapsedHeight",
            MediaPanelColumns.MinimumBodyWidth(_layout, PanelMinimumPageWidth, plan.Toolbar, AllowStackedToolbarForSideDock),
            MediaPanelContentMinimumHeight())
        : null;

    // The page host: tag list, handle and content column. The content column owns header and grid rows;
    // the media sidebar and its handle span both rows on the side, or dock below the grid row when narrow.
    // Sides, widths, heights and margins come from the plan (LayoutBody).
    private Grid CreateBodyRow(Control tagList, Border surface)
    {
        Grid content = _contentGrid = new() { Name = "MediaContentRow", RowDefinitions = new RowDefinitions("Auto,*"), ColumnDefinitions = new ColumnDefinitions("*,0,0") };
        Avalonia.Controls.Grid.SetRow(surface, 1);
        Avalonia.Controls.Grid.SetRowSpan(_panelHandle, 2);
        if (!_deferSetup) content.Children.Add(surface);
        content.Children.Add(_panelHandle);
        Grid row = new() { Name = "MediaBodyRow", ColumnDefinitions = new ColumnDefinitions("0,0,*") };
        row.Children.Add(tagList); row.Children.Add(_tagHandle); row.Children.Add(content);
        _bodyRow = row;
        _bodySurface = surface;
        InitializeTagListDrag();
        // The direction sets the resize cursor, which needs the platform: it is set once the handle is shown.
        _tagHandle.AttachedToVisualTree += (_, _) => ApplyTagHandleCursor();
        _tagHandle.AddHandler(PointerPressedEvent, (_, e) => { if (_layoutLocked) e.Handled = true; }, RoutingStrategies.Tunnel);
        _tagHandle.AddHandler(KeyDownEvent, (_, e) => { if (_layoutLocked) e.Handled = true; }, RoutingStrategies.Tunnel);
        _tagHandle.DragCompleted += (_, _) => CommitTagListSize();
        _tagHandle.ResetRequested = () =>
        {
            if (!_layoutLocked && _tagStripShown && _layout.TagListFixedHeight.HasValue)
                ApplyLayout(_layout with { TagListFixedHeight = null });
        };
        _tagSidebar.HorizontalExtentChanged += () =>
        {
            if (_layout.TagListAtHorizontalEdge && _plan is { TagList: true } plan) LayoutBody(plan);
        };
        _tagHandle.KeyUp += (_, _) => CommitTagListSize();
        _panelHandle.Width = HandleWidth;
        _panelHandle.Orientation = Orientation.Vertical;
        _panelHandle.AttachedToVisualTree += (_, _) =>
            _panelHandle.ResizeDirection = _panelAtBottom ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        _panelHandle.DragCompleted += (_, _) => { if (!_panelAtBottom) CommitPanelWidth(); };
        _panelHandle.KeyUp += (_, _) => { if (!_panelAtBottom) CommitPanelWidth(); };
        ApplyHandleLockState(restoreGridFocus: false);
        DeferredLayoutUpdate resizeBody = new(() =>
        {
            if (!_lifetime.IsCancellationRequested && _plan is { } plan) LayoutBody(plan);
        });
        row.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged && !e.HeightChanged) return;
            CancelPanelDrag();
            resizeBody.Request();
        };
        _pageHeader.SizeChanged += (_, e) => { if (e.HeightChanged) resizeBody.Request(); };
        return row;
    }

    // After the header and the body are composed: finds the rows the layout shows or hides, applies the layout read before (if any).
    private void InstallLayout()
    {
        _chipRow = (Control)_filterChips.Parent!;
        _layoutInstalled = true;
        ApplyLayoutPlan();
    }

    /// <summary>The saved layout of the profile (the shell, once); nothing is saved back.</summary>
    internal void RestoreLayout(MediaPageLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (_lifetime.IsCancellationRequested) return;
        _layout = layout.Normalized();
        SyncPanelToggle();
        SetBooruMode(_layout.TagList, save: false);
        ApplyLayoutPlan();
    }

    /// <summary>Applies and saves a layout (the menu, the presets, the width handle, tests). The tag list switch goes through the one Tag list mode.</summary>
    internal void ApplyLayout(MediaPageLayout next, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (_lifetime.IsCancellationRequested) return;
        MediaPageLayout layout = next.Normalized();
        bool tagListChanged = layout.TagList != _booruModeOn;
        if (layout == _layout && !tagListChanged)
        {
            if (_panelMountDeferred && PanelEnabled) MountDeferredPanel();
            return;
        }
        _panelDeferOnColdStart = false;
        _layout = layout;
        SyncPanelToggle();
        if (tagListChanged) SetBooruMode(layout.TagList, save: false);
        ApplyLayoutPlan();
        if (save) SaveLayout();
    }

    /// <summary>Shows the tag list dimensions saved in settings.</summary>
    internal void ApplySavedTagListSize(int? width, int? height) =>
        ApplyLayout(_layout with { TagListWidth = width ?? _layout.TagListWidth, TagListHeight = height ?? _layout.TagListHeight }, save: false);

    /// <summary>The media panel width that the settings page saved (M1): shown now, nothing saved again. The page width below which the panel hides is read again too.</summary>
    internal Func<int>? ReadAutomaticPanelWidthPercent { get; set; }
    internal void ApplySavedPanelWidth(int width, bool manual = false)
    {
        if (_layout.PanelWidth != width || _layout.ManualPanelWidth != manual)
            ApplyLayout(_layout with { PanelWidth = width, ManualPanelWidth = manual }, save: false);
        else ApplyLayoutPlan();
    }

    /// <summary>The media tile gap that Settings saved (UIX-13): shown now, nothing saved again.</summary>
    internal void ApplySavedTileGap(int gap) => ApplyLayout(_layout with { TileGap = gap }, save: false);

    /// <summary>The saved layout lock of the profile (the shell, once); nothing is saved back.</summary>
    internal void RestoreLayoutLock(bool locked)
    {
        if (_lifetime.IsCancellationRequested) return;
        _layoutLocked = locked;
        _panelDockState.ClearDrag();
        ApplyHandleLockState(restoreGridFocus: false);
        if (_plan is { } plan) LayoutBody(plan);
    }

    /// <summary>Locks or unlocks splitter handles, position rows, drag and layout reset, and saves the choice when requested.</summary>
    internal void ApplyLayoutLock(bool locked, bool save = true)
    {
        if (_lifetime.IsCancellationRequested || locked == _layoutLocked) return;
        _layoutLocked = locked;
        _panelDockState.ClearDrag();
        ApplyHandleLockState(restoreGridFocus: true);
        if (_plan is { } plan) LayoutBody(plan);
        if (save) SaveLayoutLock();
    }

    private void SaveLayoutLock()
    {
        if (SaveLayoutLockAsync is not { } saveLock || _lifetime.IsCancellationRequested) return;
        OpenActions.Start(() => saveLock(_layoutLocked), "media.layout.lock");
    }

    private void ApplyTagHandleCursor()
    {
        if (!_tagHandle.IsAttachedToVisualTree()) return;
        try
        {
            if (_layoutLocked) _tagHandle.Cursor = null;
            else _tagHandle.ResizeDirection = _tagStripShown ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        }
        catch (Exception error) when (error is InvalidOperationException or NullReferenceException) { }
    }

    private bool ApplyHandleLockState(bool restoreGridFocus)
    {
        _panel?.SetPictureSplitLocked(_layoutLocked);
        bool unlocked = !_layoutLocked;
        bool handleFocusLost = !unlocked && (_tagHandle.IsFocused || _panelHandle.IsFocused);
        _tagHandle.IsEnabled = unlocked;
        _tagHandle.Focusable = unlocked;
        _panelHandle.IsEnabled = unlocked;
        _panelHandle.Focusable = unlocked;
        ApplyTagHandleCursor();
        UpdatePanelDragHeader();
        UpdateTagListDragHeader();
        if (restoreGridFocus && handleFocusLost && _layoutInstalled)
            FocusGrid();
        return handleFocusLost;
    }

    private void SaveLayout()
    {
        if (SaveLayoutAsync is not { } saveLayout || _lifetime.IsCancellationRequested) return;
        OpenActions.Start(() => saveLayout(_layout), "media.layout.save");
    }

    // Visibility, columns and tile size only: no presentation, no rebuilt row, no thumbnail loaded again.
    private void ApplyLayoutPlan(bool updateBody = true)
    {
        if (!_layoutInstalled || _lifetime.IsCancellationRequested) return;
        MediaPageLayoutPlan plan = MediaPageLayoutPlan.Of(EffectivePanelLayout, new MediaPageLayoutState(_focusMode, _statusAttention));
        MediaPageLayoutPlan? before = _plan;
        _plan = plan;
        // The summary and the selection actions are one context line (same height, same place): while tiles are selected the actions take the place
        // of the summary, unless the summary says something that must stay visible (a read problem, an incomplete index).
        bool chips = ChipRowShown(plan), status = plan.StatusLine && (_grid.Selection.Count == 0 || _statusAttention);
        // A row that goes away takes the keyboard focus with it: it continues on the grid.
        bool focusLost = (!chips && _chipRow!.IsVisible && FocusWithin(_chipRow)) || (!status && _statusContext.IsVisible && FocusWithin(_statusContext));
        _chipRow!.IsVisible = chips;
        _statusContext.IsVisible = status;
        _secondToolbar.IsVisible = !_focusMode || _grid.Selection.Count > 0;
        UpdateMediaHeaderContext();
        if (updateBody) LayoutBody(plan);
        if (before == null || before.Tiles != plan.Tiles) ApplyTileAppearance(plan.Tiles);
        if (focusLost) FocusGrid();
    }

    private bool ChipRowShown(MediaPageLayoutPlan plan) => plan.FilterChips && ShowFilterAdd;

    // Chips or results changed. A layout that hides the row keeps it hidden.
    private void UpdateChipRowVisibility()
    {
        if (!_layoutInstalled || _plan is not { } plan || _lifetime.IsCancellationRequested) return;
        bool shown = ChipRowShown(plan);
        if (_chipRow!.IsVisible == shown) return;
        bool focusLost = !shown && FocusWithin(_chipRow);
        _chipRow.IsVisible = shown;
        if (focusLost) FocusGrid();
    }

    // The body row of this plan: the sides, widths and margins of the tag list and the media panel with their handles. The tag list column is its width
    // plus the page margin, a handle sits between each block and the grid (it takes the place of half the gap the grid kept before). MediaPanelColumns
    // (pure) decides the widths and whether the panel shows: it hides on a narrow page and keeps the choice; the grid keeps the rest.
    private (int Index, long Selection, long Interaction)? _visibleSelectionBeforeResize;

    protected override Size MeasureOverride(Size availableSize)
    {
        // The intermediate layout still has the old sidebar. It can recycle a
        // visible tile before the deferred dock decision sees the new width.
        if (_panelShown && Bounds.Width > 0 && double.IsFinite(availableSize.Width)
            && Math.Abs(availableSize.Width - Bounds.Width) > 0.5 && SelectedRow is { } selected
            && _grid.ContainerFromIndex(selected.Index) is Control tile && IsExactTileInViewport(tile))
            _visibleSelectionBeforeResize = (selected.Index, _selectionStamp, _booruHandoffInteractionRevision);
        return base.MeasureOverride(availableSize);
    }

    private void LayoutBody(MediaPageLayoutPlan plan, bool mountDeferredPanel = false)
    {
        if (_bodyRow is not { } row || _bodySurface is not { } surface || _contentGrid is not { } content) return;
        using var phase = PerformanceDiagnostics.Measure("media.page.layoutBody");
        LayoutTokens density = DesignTokenRuntime.Current(ActualThemeVariant).Layout;
        double bodyWidth = row.Bounds.Width;
        double availableVertical = MediaPanelAvailableVertical(includeTagStrip: false);
        double contentMinimumHeight = MediaPanelContentMinimumHeight();
        bool stackedToolbar = AllowStackedToolbarForSideDock;
        double hardMinSideWidth = MediaPanelColumns.HardMinimumBodyWidth(_layout, plan.Toolbar, stackedToolbar);
        double nominalSideWidth = MediaPanelColumns.MinimumBodyWidth(_layout, PanelMinimumPageWidth, plan.Toolbar, stackedToolbar);
        bool previousWide = _useWidePanel;
        _useWidePanel = _widePanelLayout?.UsesWideChoice(_panelPlacement, PanelDockAvailability.SideAllowed && bodyWidth > 0
            && AdaptiveMediaDockRules.FitsOnSide(bodyWidth, nominalSideWidth, hardMinSideWidth, _panelDockState.WasOnSide)) == true;
        if (previousWide != _useWidePanel)
        {
            _plan = plan = plan with { Panel = PanelEnabled };
            SyncPanelToggle();
        }
        bool tagAtHorizontalEdge = _layout.TagListAtHorizontalEdge;
        double tagStripMaximum = TagStripMaximum(availableVertical, contentMinimumHeight,
            PanelEnabled && ShowPanelEmptyState && (_panelPlacement is MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom
                || _panelPlacement == MediaSidebarPlacement.Auto
                    && !AdaptiveMediaDockRules.FitsOnSide(bodyWidth, nominalSideWidth, hardMinSideWidth, _panelDockState.WasOnSide)));
        if (plan.TagList && tagAtHorizontalEdge && tagStripMaximum > 0) _tagSidebar.SetHorizontal(true);
        double tagStripHeight = MeasureTagStripHeight(plan, bodyWidth, tagStripMaximum);
        if (tagStripHeight > 0) availableVertical = Math.Max(1, availableVertical - tagStripHeight - AdaptiveMediaDockRules.GripHeight);
        AdaptiveMediaDockPlan dockPlan = _panelDockState.Resolve(
            panelEnabled: PanelEnabled,
            placement: _panelPlacement,
            hostWidth: bodyWidth,
            nominalSideWidth: nominalSideWidth,
            hardMinimumSideWidth: hardMinSideWidth,
            availableHeight: availableVertical,
            savedBottomHeight: _panelDockHeight,
            heightPercent: _panelPreferences.MediaDockAutoHeightPercent, manualHeight: _panelDockHeightManual,
            contentMinimumHeight: contentMinimumHeight);

        _panelHasItems = ShowPanelEmptyState;
        // In narrow focus mode, collapse an empty bottom-docked media bar so the grid keeps the full height until a tile is selected.
        bool collapseEmptyFocusBottom = _focusMode && dockPlan.IsBottom && _grid.Selection.Count == 0;
        bool panelShown = dockPlan.IsShown && _panelHasItems && !collapseEmptyFocusBottom;
        bool panelOnSide = dockPlan.IsSide && panelShown;
        bool panelHorizontal = dockPlan.IsHorizontal && panelShown;
        bool panelAtTop = dockPlan.IsTop && panelShown;
        if (panelAtTop != _panelAtTop)
        {
            _pageHeader[!MarginProperty] = new DynamicResourceExtension(panelAtTop
                ? WorkspaceTokens.InsetPageHeadingBelowDock : WorkspaceTokens.InsetPageHeading);
            _tagSidebar.SetBelowTopDock(panelAtTop);
        }
        bool placementChanged = panelHorizontal != _panelAtBottom || panelAtTop != _panelAtTop
            || panelOnSide && _panel is { } existing && Avalonia.Controls.Grid.GetColumn(existing)
                != (PanelDockAvailability.UseRightSide(plan.PanelSide == MediaPanelSide.Right) ? 2 : 0);
        bool redocking = panelShown && _panelShown && placementChanged;
        (int Index, double Offset)? gridAnchor = previousWide != _useWidePanel && panelShown != _panelShown || redocking
            ? TilePanel()?.CaptureAnchor() : null;
        long interaction = _booruHandoffInteractionRevision;
        MediaLibraryTileRow? selectedInView = (redocking || gridAnchor != null) && SelectedRow is { } selected
            && ((redocking && _visibleSelectionBeforeResize == (selected.Index, _selectionStamp, interaction))
                || _grid.ContainerFromIndex(selected.Index) is Control tile && IsExactTileInViewport(tile)) ? selected : null;
        _visibleSelectionBeforeResize = null;
        int targetPanelWidth = _layout.PanelWidthAt(bodyWidth, ReadAutomaticPanelWidthPercent?.Invoke() ?? Config.MediaPanelAutoWidthPercentDefault);
        MediaPanelColumns panelColumns = MediaPanelColumns.ForSide(_layout with { PanelWidth = targetPanelWidth },
            bodyWidth, panelOnSide, plan.Toolbar, stackedToolbar);

        bool right = plan.TagListSide == MediaTagListSide.Right;
        bool shown = tagAtHorizontalEdge ? tagStripHeight > 0 : MediaPanelColumns.TagListShown(_layout, bodyWidth, panelColumns, plan.Toolbar);
        bool sideTagsShown = shown && !tagAtHorizontalEdge;
        bool tagFocusLost = !shown && (_tagSidebar.IsKeyboardFocusWithin || _tagHandle.IsFocused);
        int listColumn = right ? 2 : 0, contentColumn = right ? 0 : 2;
        Control? tagFocusMoved = PlaceTagList(panelAtTop && !tagAtHorizontalEdge ? content : row);
        ApplyTagStrip(row, content, tagStripHeight, tagStripMaximum);
        if (!tagAtHorizontalEdge)
        {
            // The top media dock spans the page. A side tag list shares the rows of the toolbar and the grid below it.
            int tagRow = panelAtTop ? HorizontalDockRows.FirstHeaderRowBelowDock : 0, tagRows = panelAtTop ? 2 : 1;
            Avalonia.Controls.Grid.SetRow(_tagSidebar, tagRow);
            Avalonia.Controls.Grid.SetRowSpan(_tagSidebar, tagRows);
            Avalonia.Controls.Grid.SetRow(_tagHandle, tagRow);
            Avalonia.Controls.Grid.SetRowSpan(_tagHandle, tagRows);
            Avalonia.Controls.Grid.SetColumn(_tagSidebar, listColumn);
            Avalonia.Controls.Grid.SetColumn(_tagHandle, 1);
        }
        Avalonia.Controls.Grid.SetColumnSpan(_tagSidebar, tagAtHorizontalEdge ? 3 : 1);
        Avalonia.Controls.Grid.SetColumnSpan(_tagHandle, tagAtHorizontalEdge ? 3 : 1);
        Avalonia.Controls.Grid.SetColumn(content, panelAtTop || tagAtHorizontalEdge ? 2 : contentColumn);
        double width = sideTagsShown ? panelColumns.TagListWidth : 0;
        _appliedTagListWidth = width;
        if (panelAtTop || tagAtHorizontalEdge)
            SetTagListColumns(row.ColumnDefinitions, 0, 2, 0, 0);
        if (!tagAtHorizontalEdge)
        {
            double maximum = MediaPanelColumns.MaximumTagListWidth(bodyWidth, panelOnSide, panelColumns.PanelWidth, plan.Toolbar);
            SetTagListColumns((panelAtTop ? content : row).ColumnDefinitions, listColumn, contentColumn, width, maximum);
        }
        _tagHandle.IsVisible = shown;
        _tagSidebar.IsVisible = shown;
        _tagSidebar.Classes.Set(ToastHost.RightPaneClass, sideTagsShown && right);
        _tagSidebar.Classes.Set(ToastHost.TopBarClass, _tagStripShown && plan.TagListSide == MediaTagListSide.Top);
        _tagSidebar.Classes.Set(ToastHost.BottomBarClass, _tagStripShown && plan.TagListSide == MediaTagListSide.Bottom);
        _tagSidebar.Margin = tagAtHorizontalEdge ? new Thickness(SidebarMargin, 0, SidebarMargin, 0)
            : right ? new Thickness(0, 0, SidebarMargin, density.PageInset.Bottom)
            : new Thickness(SidebarMargin, 0, 0, density.PageInset.Bottom);

        bool panelRight = PanelDockAvailability.UseRightSide(plan.PanelSide == MediaPanelSide.Right);
        int panelColumn = panelHorizontal ? 0 : (panelRight ? 2 : 0);
        int surfaceColumn = panelAtTop && !tagAtHorizontalEdge ? contentColumn : panelHorizontal ? 0 : (panelRight ? 0 : 2);
        // The handle owns the gap when the tag list adjoins the panel.
        double edge = sideTagsShown && right == panelRight ? 0 : density.PageInset.Right;
        _panelEdge = edge;
        _appliedPanelWidth = panelOnSide ? panelColumns.PanelWidth : plan.PanelWidth;

        // A horizontal dock keeps its page inset inside the allocated track.
        double dockWidth = Math.Max(0, bodyWidth - (sideTagsShown && !panelAtTop ? width + SidebarMargin + HandleWidth : 0)
            - (sideTagsShown && !right ? 0 : density.PageInset.Left)
            - (sideTagsShown && right ? 0 : density.PageInset.Right));
        RowDefinitions contentRows = content.RowDefinitions;
        HorizontalDockRows tracks = default;
        if (panelHorizontal)
        {
            double dockHeight = dockPlan.BottomHeight;
            if (_panelWanted == null && _grid.Selection.Count == 0)
            {
                double inset = panelAtTop ? density.SpacePageInset : density.PageInset.Bottom;
                double measured = (_panel?.MeasureEmptyDockHeight(dockWidth) ?? 0) + inset;
                double compact = Math.Max(AdaptiveMediaDockRules.BottomHeightMinimum, Math.Ceiling(measured));
                double requested = _emptyPanelHeightAdjusted || _panelDockState.DragBottomHeight.HasValue ? dockHeight : compact;
                dockHeight = Math.Min(Math.Max(compact, requested), AdaptiveMediaDockRules.MaximumBottomHeight(availableVertical, contentMinimumHeight));
            }
            _panelDockState.AppliedBottomHeight = dockHeight;
            double minimum = Math.Min(contentMinimumHeight,
                Math.Max(0, availableVertical - AdaptiveMediaDockRules.GripHeight - dockHeight));
            if (panelAtTop) tracks = HorizontalDockRows.ApplyAbove(contentRows, 1, dockHeight, minimum);
            else
            {
                HorizontalDockRows.Restore(contentRows, 1);
                tracks = HorizontalDockRows.Apply(contentRows, 1, atTop: false, dockHeight, minimum);
            }
        }
        else if (contentRows.Count > 2)
        {
            _panelDockState.ResetAppliedBottom();
            HorizontalDockRows.Restore(contentRows, 1);
        }

        ColumnDefinitions inner = content.ColumnDefinitions;
        Avalonia.Controls.Grid.SetColumn(_pageHeader, surfaceColumn);
        Avalonia.Controls.Grid.SetRow(_pageHeader, panelAtTop ? HorizontalDockRows.FirstHeaderRowBelowDock : 0);
        Avalonia.Controls.Grid.SetColumn(surface, surfaceColumn);
        Avalonia.Controls.Grid.SetRow(surface, panelHorizontal ? tracks.Content : 1);
        Avalonia.Controls.Grid.SetColumnSpan(_panelHandle, panelAtTop ? 3 : 1);
        if (panelHorizontal)
        {
            // At the top the inner columns carry the tag list, set above.
            for (int i = 0; i < 3 && (!panelAtTop || tagAtHorizontalEdge); i++)
            {
                inner[i].MinWidth = 0;
                inner[i].MaxWidth = double.PositiveInfinity;
                inner[i].Width = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            }
            Avalonia.Controls.Grid.SetRow(_panelHandle, tracks.Grip);
            Avalonia.Controls.Grid.SetRowSpan(_panelHandle, 1);
            Avalonia.Controls.Grid.SetColumn(_panelHandle, 0);
        }
        else
        {
            Avalonia.Controls.Grid.SetRow(_panelHandle, 0);
            Avalonia.Controls.Grid.SetRowSpan(_panelHandle, 2);
            Avalonia.Controls.Grid.SetColumn(_panelHandle, 1);
            double effectivePanelWidth = panelColumns.PanelWidth + edge;
            inner[panelColumn].MinWidth = panelOnSide ? (_layoutLocked ? effectivePanelWidth : Math.Min(MeowChan.Config.MediaPanelWidthMinimum, panelColumns.PanelWidth) + edge) : 0;
            inner[panelColumn].MaxWidth = panelOnSide ? (_layoutLocked ? effectivePanelWidth : MediaPanelColumns.MaximumPanelWidth(bodyWidth, width, plan.Toolbar, stackedToolbar) + edge) : double.PositiveInfinity;
            inner[panelColumn].Width = new GridLength(panelOnSide ? effectivePanelWidth : 0);
            inner[1].Width = new GridLength(panelOnSide ? HandleWidth : 0);
            inner[surfaceColumn].MinWidth = 0;
            inner[surfaceColumn].MaxWidth = double.PositiveInfinity;
            inner[surfaceColumn].Width = new GridLength(1, GridUnitType.Star);
        }
        ConfigurePanelHandleMode(panelHorizontal);
        bool handleFocusLost = ApplyHandleLockState(restoreGridFocus: false);
        _panelHandle.IsVisible = panelShown;
        // Keep each pane's children together so Tab follows the pane order below the top dock.
        bool gridFirst = panelHorizontal ? !panelAtTop : panelRight;
        bool tagsBelowDock = shown && ReferenceEquals(_tagSidebar.Parent, content);
        var tabMode = tagsBelowDock ? KeyboardNavigationMode.Local : KeyboardNavigationMode.Continue;
        KeyboardNavigation.SetTabNavigation(content, tabMode);
        KeyboardNavigation.SetTabNavigation(surface, tabMode);
        KeyboardNavigation.SetTabNavigation(_tagSidebar, tabMode);
        KeyboardNavigation.SetTabIndex(_panelHandle, 1);
        KeyboardNavigation.SetTabIndex(surface, gridFirst ? 0 : tagsBelowDock && !right ? 4 : 2);
        if (_tagHandle.Orientation == Orientation.Vertical)
        {
            KeyboardNavigation.SetTabIndex(_tagSidebar, tagsBelowDock ? right ? 4 : 2 : 0);
            KeyboardNavigation.SetTabIndex(_tagHandle, tagsBelowDock ? 3 : 0);
        }
        // The handle supplies the whole gap between panes. Only the outside edges get an inset.
        bool leftBlock = sideTagsShown && !right || panelOnSide && !panelRight, rightBlock = sideTagsShown && right || panelOnSide && panelRight;
        double leftInset = leftBlock ? 0 : density.PageInset.Left;
        double rightInset = rightBlock ? 0 : density.PageInset.Right;
        Thickness dockMargin = panelAtTop
            ? new(SidebarMargin, density.SpacePageInset, SidebarMargin, 0)
            : new(leftInset, 0, rightInset, density.PageInset.Bottom);
        surface.Margin = new Thickness(leftInset, 0, rightInset, panelHorizontal && !panelAtTop ? 0 : density.PageInset.Bottom);
        _panelAtBottom = panelHorizontal;
        _panelAtTop = panelAtTop;
        _panelCollapsed = dockPlan.CollapsedByWidth && !dockPlan.IsShown;
        _panelCollapsedByHeight = dockPlan.CollapsedByHeight && !dockPlan.IsShown;
        bool focusLost = !panelShown && _panelShown && (_panel?.IsKeyboardFocusWithin == true || _panelHandle.IsFocused);
        bool wasDeferredMount = _panelMountDeferred;
        bool deferPanel = !mountDeferredPanel && (_panel == null || wasDeferredMount)
            && panelShown && (_grid.Selection.Count == 0 || wasDeferredMount && _deferSetup) && _panelWanted == null
            && (_panelDeferOnColdStart || _snapshot is { Complete: false });
        if (panelShown && !deferPanel)
        {
            if (wasDeferredMount) StopPanelThumbnailWait();
            _panelMountDeferred = false;
            _panelDeferOnColdStart = false;
            ReaderMediaSidebar created = EnsurePanel();
            // Explicit opens can bypass the queued cold-start steps.
            created.MountPendingEmptyState();
            AttachPanel(content, created);
        }
        else _panelMountDeferred = deferPanel;
        if (!deferPanel && _panel is { } panel)
        {
            KeyboardNavigation.SetTabNavigation(panel, tabMode);
            KeyboardNavigation.SetTabIndex(panel, gridFirst ? 2 : 0);
            bool wasVisible = panel.IsVisible;
            Avalonia.Controls.Grid.SetRow(panel, panelHorizontal ? tracks.Dock : 0);
            Avalonia.Controls.Grid.SetRowSpan(panel, panelHorizontal ? 1 : 2);
            Avalonia.Controls.Grid.SetColumn(panel, panelColumn);
            Avalonia.Controls.Grid.SetColumnSpan(panel, panelAtTop ? 3 : 1);
            panel.SetDockPlacement(panelHorizontal, dockWidth);
            panel.BorderThickness = default;
            panel.IsVisible = panelShown;
            if (panelShown && !wasVisible)
                MeowChan.Desktop.Motion.CompositionMotion.RevealDock(panel,
                    panelAtTop ? MeowChan.Desktop.Motion.DockEdge.Top
                    : panelHorizontal ? MeowChan.Desktop.Motion.DockEdge.Bottom
                    : panelRight ? MeowChan.Desktop.Motion.DockEdge.Right : MeowChan.Desktop.Motion.DockEdge.Left);
            else if (!panelShown && wasVisible)
            {
                CancelPanelDrag();
                MeowChan.Desktop.Motion.CompositionMotion.ResetDock(panel);
            }
        }
        if (panelShown != _panelShown || (panelShown && !deferPanel && wasDeferredMount))
        {
            _panelShown = panelShown;
            if (!deferPanel) OnPanelShownChanged(panelShown);
        }
        if (deferPanel) ScheduleDeferredPanelMount();
        if (_panel is { } aligned)
        {
            aligned.Classes.Set(ToastHost.TopBarClass, panelAtTop);
            if (panelHorizontal)
            {
                aligned.Margin = dockMargin;
                aligned.Classes.Set(ToastHost.RightPaneClass, false);
                aligned.Classes.Set(ToastHost.BottomBarClass, !panelAtTop);
            }
            else
            {
                AlignPanel(aligned, panelRight, edge);
                aligned.Classes.Set(ToastHost.RightPaneClass, panelOnSide && panelRight);
                aligned.Classes.Set(ToastHost.BottomBarClass, false);
            }
        }
        AlignToolbarToGrid();
        ReapplyToolbarLabels(force: false);
        if (gridAnchor != null || selectedInView != null)
            Dispatcher.UIThread.Post(() =>
            {
                if (_lifetime.IsCancellationRequested || _panelAtBottom != panelHorizontal || _panelAtTop != panelAtTop
                    || interaction != _booruHandoffInteractionRevision) return;
                if (gridAnchor is { } kept) TilePanel()?.RestoreAnchor(kept.Index, kept.Offset);
                if (selectedInView is not { } retained || !ReferenceEquals(retained, SelectedRow)) return;
                // The mounted grid can defer an anchor until its new extent is ready.
                // Check the arranged viewport before correcting an offscreen selection.
                _grid.UpdateLayout();
                if (ReferenceEquals(retained, SelectedRow) && (_grid.ContainerFromIndex(retained.Index) is not Control item
                    || !IsExactTileInViewport(item))) _grid.ScrollIntoView(retained.Index);
            }, DispatcherPriority.Loaded);
        if (focusLost || tagFocusLost || handleFocusLost) FocusGrid();
        else if (tagFocusMoved is { } focused && shown)
            _tagSidebar.RestoreDockFocus(focused);
    }

    private Control? PlaceTagList(Avalonia.Controls.Grid host)
    {
        if (ReferenceEquals(_tagSidebar.Parent, host)) return null;
        Control? focused = _tagSidebar.FocusedControl();
        (_tagSidebar.Parent as Avalonia.Controls.Panel)?.Children.Remove(_tagSidebar);
        (_tagHandle.Parent as Avalonia.Controls.Panel)?.Children.Remove(_tagHandle);
        host.Children.Insert(0, _tagHandle);
        host.Children.Insert(0, _tagSidebar);
        return focused;
    }

    private void SetTagListColumns(ColumnDefinitions columns, int listColumn, int contentColumn, double width, double maximum)
    {
        double effective = width > 0 ? width + SidebarMargin : 0;
        columns[listColumn].MinWidth = width <= 0 ? 0 : _layoutLocked ? effective
            : Math.Min(MeowChan.Config.MediaTagListWidthMinimum, width) + SidebarMargin;
        columns[listColumn].MaxWidth = width <= 0 ? double.PositiveInfinity : _layoutLocked ? effective : maximum + SidebarMargin;
        columns[listColumn].Width = new GridLength(effective);
        columns[1].Width = new GridLength(width > 0 ? HandleWidth : 0);
        columns[contentColumn].MinWidth = 0;
        columns[contentColumn].MaxWidth = double.PositiveInfinity;
        columns[contentColumn].Width = GridLength.Star;
    }

    private void ApplyBodyDensity()
    {
        if (_plan is { } plan) LayoutBody(plan);
    }

    // Commit the splitter's final size once after a pointer or keyboard resize.
    private void CommitTagListSize()
    {
        if (_layoutLocked || _plan is not { TagList: true } plan || _bodyRow is not { } row || _lifetime.IsCancellationRequested) return;
        Avalonia.Controls.Grid tagHost = _tagSidebar.Parent as Avalonia.Controls.Grid ?? row;
        if (_layout.TagListAtHorizontalEdge)
        {
            if (!_tagStripShown) return;
            RowDefinition band = tagHost.RowDefinitions[Avalonia.Controls.Grid.GetRow(_tagSidebar)];
            int height = (int)Math.Round(band.Height.Value);
            if (Math.Abs(height - _appliedTagStripHeight) >= 1)
                ApplyLayout(_layout with { TagListFixedHeight = height });
            return;
        }
        double actual = tagHost.ColumnDefinitions[plan.TagListSide == MediaTagListSide.Right ? 2 : 0].ActualWidth - SidebarMargin;
        if (!double.IsFinite(actual) || actual <= 0) return;
        int width = (int)Math.Round(actual);
        if (Math.Abs(width - _appliedTagListWidth) < 1) return;
        ApplyLayout(_layout with { TagListWidth = width });
    }

    // The same for the media panel's handle.
    private void CommitPanelWidth()
    {
        if (_layoutLocked || !_panelShown || _panelAtBottom || _contentGrid is not { } content || _plan is not { } plan || _lifetime.IsCancellationRequested) return;
        double actual = content.ColumnDefinitions[plan.PanelSide == MediaPanelSide.Right ? 2 : 0].ActualWidth - _panelEdge;
        if (!double.IsFinite(actual) || actual <= 0) return;
        int width = Math.Clamp((int)Math.Round(actual), MeowChan.Config.MediaPanelWidthMinimum, MeowChan.Config.MediaPanelWidthMaximum);
        if (Math.Abs(width - _appliedPanelWidth) < 1) return;
        ApplyLayout(_layout with { PanelWidth = width, ManualPanelWidth = width == Config.MediaPanelWidthDefault });
    }

    // The realized tiles change their own size and parts, the tile panel its cell; the rows, the selection and the previews stay.
    private void ApplyTileAppearance(MediaTileAppearance appearance)
    {
        MediaTilePanel? panel = TilePanel();
        (int Index, double Offset)? anchor = panel?.CaptureAnchor();
        _tileAppearance = appearance;
        foreach (Control container in _grid.GetRealizedContainers())
            if (container is ContentControl { Presenter.Child: MediaLibraryTileView tile }) tile.Appearance = appearance;
        if (panel == null) return;
        panel.ColumnWidth = appearance.CellWidth;
        panel.ItemHeight = appearance.CellHeight;
        panel.SetMediaGridGeometry(appearance.Gap, appearance.CaptionHeight);
        panel.InvalidateMeasure();
        // The row at the top of the view stays at the top of the view while the cells grow or shrink.
        if (anchor is { } kept)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_lifetime.IsCancellationRequested) panel.RestoreAnchor(kept.Index, -Math.Min(-kept.Offset, appearance.CellHeight - 1));
            }, DispatcherPriority.Background);
    }

    // The status line the user left out still shows while it says something that is not a count (a read problem, missing threads, the index over its
    // limit) or while there is nothing to count yet.
    private void UpdateStatusAttention()
    {
        bool attention = _unavailableAlbumMembers > 0 || _boundaryHidden > 0 || _failed || _snapshot == null
            || (_snapshot is { Complete: false } && _building == null) || CacheLimitNote() != null;
        _status.TextWrapping = attention ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap;
        _status.TextTrimming = attention ? Avalonia.Media.TextTrimming.None : Avalonia.Media.TextTrimming.CharacterEllipsis;
        if (attention == _statusAttention) return;
        _statusAttention = attention;
        // Header size changes already schedule the body measurement. Keep index status updates out of dock mounting.
        ApplyLayoutPlan(updateBody: false);
    }
}
