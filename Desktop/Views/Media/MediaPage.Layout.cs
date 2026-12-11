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

// MP5: the user composes the media page (a booru or "grabber" view if they like). The toolbar's "Layout ▾" button (under More in Barebones),
// the right-click on empty grid space and the entries under More share one menu, GL3's layout menu (C15): MediaLayoutMenu describes the rows
// and what each does, the flyout is a LayoutMenuPanel, the other two are LayoutMenuBuilder.ToContextMenu forms of the same rows: the tag list (switch, side, a drag handle
// on its edge for the width), the rows above the grid (filter chips, status line, subtitle), the parts of a tile's caption and the tile size,
// three ready-made layouts and "Reset layout". The layout is a pure value (MediaPageLayout) turned into what is visible by a pure plan
// (MediaPageLayoutPlan: state in, blocks out) and kept per profile. Applying a plan only changes visibility, the columns of the body row and the
// size of the tiles that are realized; the grid is never presented again (PresentCount stays), a tile keeps its preview, and the tag counts run
// only while the tag list is visible (MediaPage.BooruMode.cs starts none while it is off). The focus mode keeps working as before and the
// chosen blocks come back when it ends. The toggle on the toolbar is the same "Tag list" block as the menu entry.
public sealed partial class MediaPage
{
    /// <summary>The space the tag list keeps from the page edge (the sidebar's own margin); the column is this much wider than the list.</summary>
    internal const double SidebarMargin = WorkspaceMetrics.Space8;
    /// <summary>The width of the drag handle between the tag list and the grid.</summary>
    internal const double HandleWidth = PanelResizeGrip.DockGap;

    private readonly Button _layoutButton = new() { Name = "MediaLayout" };
    private readonly Flyout _layoutFlyout = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private LayoutMenuPanel _layoutPanel = null!;
    private bool _layoutPanelBuilt;
    private bool _layoutMenuHadFocus, _layoutMenuKeyboard;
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
    private bool ShowPanelEmptyState => _tiles.Count > 0 || _filterActive && _unfiltered > 0;
    private MediaSidebarPlacement _panelPlacement = MediaSidebarPlacement.Auto;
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
    /// <summary>The rows of that flyout (smokes and tests).</summary>
    internal LayoutMenuPanel LayoutMenuRows => EnsureLayoutPanel();
    /// <summary>The drag handle on the edge of the tag list (smokes).</summary>
    internal GridSplitter TagListHandle => _tagHandle;
    /// <summary>What the tiles look like now.</summary>
    internal MediaTileAppearance TileAppearance => _tileAppearance;

    // Called once by the constructor, before the toolbar is built. The flyout content is created on first open.
    private void InitializeLayoutButton()
    {
        _layoutButton.Content = new IconLabel(CommandBindings.ButtonIcon(GalleryLayoutMenu.OpenCommandId, 16, _layoutLabel),
            _layoutLabel, trailingIcon: WorkspaceIcons.CreateMenuChevron(_layoutLabel));
        _layoutFlyout.FlyoutPresenterClasses.Add("gallery-overflow");
        PopupToggle.BindFlyout(_layoutButton, _layoutFlyout);
        _layoutButton.Focusable = true; // the toolbar stays on the keyboard path (Tab, and the focus returns here when the menu closes)
        _layoutFlyout.Opening += (_, _) =>
        {
            LayoutMenuPanel panel = EnsureLayoutPanel();
            _layoutMenuHadFocus = false;
            _layoutMenuKeyboard = WorkspaceFocusInput.IsKeyboard(WorkspaceFocusInput.ForTransfer(_layoutButton));
            if (_layoutFlyout.Content is ScrollViewer scroller) scroller.MaxHeight = Math.Max(160, Bounds.Height - 72);
            panel.Refresh(); // the rows show the layout as it is at this moment
        };
        _layoutFlyout.Opened += (_, _) =>
        {
            NavigationMethod method = _layoutMenuKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
            Dispatcher.UIThread.Post(() => { if (_layoutFlyout.IsOpen && _layoutPanelBuilt) _layoutPanel.FocusFirst(method); }, DispatcherPriority.Loaded);
        };
        _layoutFlyout.Closed += (_, _) =>
        {
            if (!_layoutMenuHadFocus || _lifetime.IsCancellationRequested || !_layoutButton.IsEffectivelyVisible) return;
            _layoutMenuHadFocus = false;
            // The focus returns to the button the menu came from.
            _layoutButton.Focus(_layoutMenuKeyboard && WorkspaceFocusInput.Current != NavigationMethod.Pointer
                ? NavigationMethod.Tab : NavigationMethod.Pointer);
        };
    }

    private LayoutMenuPanel EnsureLayoutPanel()
    {
        if (_layoutPanelBuilt) return _layoutPanel;
        _layoutPanelBuilt = true;
        _layoutPanel = new LayoutMenuPanel("MediaLayoutMenu", () => MediaLayoutMenu.Rows(_layout, PanelHint(), _panelPlacement, PanelPlacementRoom(), _layoutLocked), ApplyLayoutRow);
        _layoutPanel.CloseRequested += () => _layoutFlyout.Hide();
        _layoutFlyout.Content = new ScrollViewer
        {
            Content = _layoutPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _layoutPanel.AddHandler(KeyDownEvent, (_, e) =>
        {
            _layoutMenuKeyboard = true;
            if (_layoutPanel.HandleMenuKey(e)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _layoutPanel.GotFocus += (_, _) => _layoutMenuHadFocus = true;
        _layoutPanel.AddHandler(PointerPressedEvent, (_, _) => _layoutMenuKeyboard = false,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        return _layoutPanel;
    }

    // A row was chosen (flyout, submenu or right-click): the layout, panel placement and lock state it asks for are applied and saved.
    private void ApplyLayoutRow(LayoutMenuRow row)
    {
        if (!row.Enabled) return;
        ApplyLayoutChoice(row.Id);
    }

    internal bool ApplyLayoutChoice(string rowId, bool save = true)
    {
        if (_lifetime.IsCancellationRequested) return false;
        if (MediaLayoutMenu.Apply(rowId, new MediaPageLayoutChoice(_layout, _panelPlacement, _panelDockHeight, _layoutLocked)) is not { } next)
            return false;
        if (rowId is MediaLayoutMenu.SideLeftId or MediaLayoutMenu.SideRightId)
            next = next with { Layout = ResolveTagListSide(next.Layout) };
        ApplyLayoutChoice(next, save);
        return true;
    }

    internal void ApplyLayoutChoice(MediaPageLayoutChoice next, bool save = true)
    {
        if (_lifetime.IsCancellationRequested) return;
        MediaPageLayoutChoice normalized = next.Normalized();
        bool layoutChanged = normalized.Layout != _layout || normalized.Layout.TagList != _booruModeOn;
        bool placementChanged = normalized.PanelPlacement != _panelPlacement;
        bool heightChanged = normalized.PanelDockHeight != _panelDockHeight;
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
            if (_panelMountDeferred && normalized.Layout.Panel) MountDeferredPanel();
            else if (_plan is { } plan) LayoutBody(plan);
        }
        else if (_panelMountDeferred && normalized.Layout.Panel)
            MountDeferredPanel();
        if (save && (placementChanged || heightChanged))
            SavePanelDock();
        if (save && lockChanged)
            SaveLayoutLock();
    }

    // The same rows as menu items (new at every call: a control has one parent, the submenu under More and the context menu each take their own).
    internal IReadOnlyList<Control> LayoutMenuItems() =>
        ContextMenuBuilder.Build(LayoutMenuBuilder.ToContextMenu(MediaLayoutMenu.Rows(_layout, PanelHint(), _panelPlacement, PanelPlacementRoom(), _layoutLocked), ApplyLayoutRow, MediaLayoutMenu.MenuName).ToModel())?.ItemsSource
            is IEnumerable<Control> items ? items.ToArray() : [];

    // The entries of the layout menu as a submenu of the toolbar's More ("Layout" while the view or the width keeps the button under it).
    private MenuItem LayoutSubmenu()
    {
        MenuItem item = new()
        {
            Header = Texts.T("media.layout.name"), Name = "MediaLayoutSubmenu", ItemsSource = LayoutMenuItems(),
            Icon = CommandBindings.Icon(GalleryLayoutMenu.OpenCommandId)
        };
        AutomationProperties.SetName(item, Texts.T("media.layout.name"));
        if (ToolTip.GetTip(_layoutButton) is string tip) ToolTip.SetTip(item, tip);
        return item;
    }

    private void LocalizeLayout()
    {
        string name = Texts.T("media.layout.name"), tip = Texts.T("media.layout.tip");
        _layoutLabel.Text = name;
        AutomationProperties.SetName(_layoutButton, name);
        AutomationProperties.SetHelpText(_layoutButton, tip);
        ToolTip.SetTip(_layoutButton, tip);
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
            if (_panelMountDeferred && layout.Panel) MountDeferredPanel();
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
    internal void ApplySavedPanelWidth(int width)
    {
        if (_layout.PanelWidth != width) ApplyLayout(_layout with { PanelWidth = width }, save: false);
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
        _ = SaveQuietlyAsync(saveLock(_layoutLocked));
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
        _ = SaveQuietlyAsync(saveLayout(_layout));
    }

    // Visibility, columns and tile size only: no presentation, no rebuilt row, no thumbnail loaded again.
    private void ApplyLayoutPlan()
    {
        if (!_layoutInstalled || _lifetime.IsCancellationRequested) return;
        MediaPageLayoutPlan plan = MediaPageLayoutPlan.Of(_layout, new MediaPageLayoutState(_focusMode, _statusAttention));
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
        LayoutBody(plan);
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
        bool tagAtHorizontalEdge = _layout.TagListAtHorizontalEdge;
        double tagStripMaximum = TagStripMaximum(availableVertical, contentMinimumHeight,
            _layout.Panel && ShowPanelEmptyState && (_panelPlacement is MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom
                || _panelPlacement == MediaSidebarPlacement.Auto
                    && !AdaptiveMediaDockRules.FitsOnSide(bodyWidth, nominalSideWidth, hardMinSideWidth, _panelDockState.WasOnSide)));
        double tagStripHeight = plan.TagList && tagAtHorizontalEdge
            ? Math.Min(_layout.TagListHeight, tagStripMaximum) : 0;
        if (tagStripHeight > 0) availableVertical = Math.Max(1, availableVertical - tagStripHeight - AdaptiveMediaDockRules.GripHeight);
        AdaptiveMediaDockPlan dockPlan = _panelDockState.Resolve(
            panelEnabled: _layout.Panel,
            placement: _panelPlacement,
            hostWidth: bodyWidth,
            nominalSideWidth: nominalSideWidth,
            hardMinimumSideWidth: hardMinSideWidth,
            availableHeight: availableVertical,
            savedBottomHeight: _panelDockHeight,
            contentMinimumHeight: contentMinimumHeight);

        _panelHasItems = ShowPanelEmptyState;
        // In narrow focus mode, collapse an empty bottom-docked media bar so the grid keeps the full height until a tile is selected.
        bool collapseEmptyFocusBottom = _focusMode && dockPlan.IsBottom && _grid.Selection.Count == 0;
        bool panelShown = dockPlan.IsShown && _panelHasItems && !collapseEmptyFocusBottom;
        bool panelOnSide = dockPlan.IsSide && panelShown;
        bool panelHorizontal = dockPlan.IsHorizontal && panelShown;
        bool panelAtTop = dockPlan.IsTop && panelShown;
        (int Index, double Offset)? gridAnchor = panelShown && _panelShown
            && (panelHorizontal != _panelAtBottom || panelAtTop != _panelAtTop
                || panelOnSide && _panel is { } existing && Avalonia.Controls.Grid.GetColumn(existing)
                    != (PanelDockAvailability.UseRightSide(plan.PanelSide == MediaPanelSide.Right) ? 2 : 0))
            ? TilePanel()?.CaptureAnchor() : null;
        MediaPanelColumns panelColumns = MediaPanelColumns.ForSide(_layout, bodyWidth, panelOnSide, plan.Toolbar, stackedToolbar);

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
            : right ? new Thickness(0, 0, SidebarMargin, density.MediaGridGap)
            : new Thickness(SidebarMargin, 0, 0, density.MediaGridGap);

        bool panelRight = PanelDockAvailability.UseRightSide(plan.PanelSide == MediaPanelSide.Right);
        int panelColumn = panelHorizontal ? 0 : (panelRight ? 2 : 0);
        int surfaceColumn = panelAtTop && !tagAtHorizontalEdge ? contentColumn : panelHorizontal ? 0 : (panelRight ? 0 : 2);
        // The handle owns the gap when the tag list adjoins the panel.
        double edge = sideTagsShown && right == panelRight ? 0 : density.SpaceControlGap;
        _panelEdge = edge;
        _appliedPanelWidth = panelOnSide ? panelColumns.PanelWidth : plan.PanelWidth;

        RowDefinitions contentRows = content.RowDefinitions;
        HorizontalDockRows tracks = default;
        if (panelHorizontal)
        {
            _panelDockState.AppliedBottomHeight = dockPlan.BottomHeight;
            double minimum = Math.Min(contentMinimumHeight,
                Math.Max(0, availableVertical - AdaptiveMediaDockRules.GripHeight - dockPlan.BottomHeight));
            if (panelAtTop) tracks = HorizontalDockRows.ApplyAbove(contentRows, 1, dockPlan.BottomHeight, minimum);
            else
            {
                HorizontalDockRows.Restore(contentRows, 1);
                tracks = HorizontalDockRows.Apply(contentRows, 1, atTop: false, dockPlan.BottomHeight, minimum);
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
        // Tab follows what is seen: panel, handle, grid on the left; grid, handle, panel on the right or bottom.
        bool gridFirst = panelHorizontal ? !panelAtTop : panelRight;
        KeyboardNavigation.SetTabIndex(surface, gridFirst ? 0 : 2);
        KeyboardNavigation.SetTabIndex(_panelHandle, 1);
        if (_panel != null) KeyboardNavigation.SetTabIndex(_panel, gridFirst ? 2 : 0);
        // The handle supplies the whole gap between panes. Only the outside edges get an inset.
        bool leftBlock = sideTagsShown && !right || panelOnSide && !panelRight, rightBlock = sideTagsShown && right || panelOnSide && panelRight;
        double leftInset = leftBlock ? 0 : density.SpaceControlGap;
        double rightInset = rightBlock ? 0 : density.SpaceControlGap;
        Thickness dockMargin = panelAtTop
            ? new(SidebarMargin, 0, SidebarMargin, 0)
            : new(leftInset, 0, rightInset, density.SpaceControlGap);
        surface.Margin = new Thickness(leftInset, 0, rightInset, panelHorizontal && !panelAtTop ? 0 : density.SpaceControlGap);
        _panelAtBottom = panelHorizontal;
        _panelAtTop = panelAtTop;
        _panelCollapsed = dockPlan.CollapsedByWidth && !dockPlan.IsShown;
        _panelCollapsedByHeight = dockPlan.CollapsedByHeight && !dockPlan.IsShown;
        bool focusLost = !panelShown && _panelShown && (_panel?.IsKeyboardFocusWithin == true || _panelHandle.IsFocused);
        bool wasDeferredMount = _panelMountDeferred;
        bool deferPanel = !mountDeferredPanel && _panel == null && panelShown && _grid.Selection.Count == 0 && _panelWanted == null
            && (_panelDeferOnColdStart || _snapshot is { Complete: false });
        if (panelShown && !deferPanel)
        {
            if (wasDeferredMount) StopPanelThumbnailWait();
            _panelMountDeferred = false;
            _panelDeferOnColdStart = false;
            ReaderMediaSidebar created = EnsurePanel();
            if (!content.Children.Contains(created))
                content.Children.Add(created);
        }
        else _panelMountDeferred = deferPanel;
        if (_panel is { } panel)
        {
            bool wasVisible = panel.IsVisible;
            Avalonia.Controls.Grid.SetRow(panel, panelHorizontal ? tracks.Dock : 0);
            Avalonia.Controls.Grid.SetRowSpan(panel, panelHorizontal ? 1 : 2);
            Avalonia.Controls.Grid.SetColumn(panel, panelColumn);
            Avalonia.Controls.Grid.SetColumnSpan(panel, panelAtTop ? 3 : 1);
            double tagListRoom = sideTagsShown && !panelAtTop ? width + SidebarMargin + HandleWidth : 0;
            panel.SetDockPlacement(panelHorizontal, Math.Max(0, bodyWidth - tagListRoom - leftInset - rightInset));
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
        if (gridAnchor is { } kept)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_lifetime.IsCancellationRequested) TilePanel()?.RestoreAnchor(kept.Index, kept.Offset);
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
                ApplyLayout(_layout with { TagListHeight = height });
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
        ApplyLayout(_layout with { PanelWidth = width });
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
        ApplyLayoutPlan();
    }
}
