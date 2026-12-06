using System;
using Avalonia.Data;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Controls.Docking;

/// <summary>
/// Reusable bottom dock host for Downloads, Archive, Media and Gallery (BD-01).
/// Keeps main content above and hosts lazy, virtualizable tabs below without an outer ScrollViewer.
/// Separates remembered wishes from effective viewport layout so small windows never overwrite saved heights.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "CancelActiveTabLoad cancels, disposes and clears _activeTabLoad on tab switch, collapse, close and visual-tree detach.")]
internal sealed class BottomDockHost : Decorator
{
    internal const string ToggleCommandId = "dock.bottom.toggle";
    internal const string ToggleFullCommandId = "dock.bottom.toggle-full";

    private const int MainRow = 0, DockRow = 1;
    private readonly Grid _grid = new() { RowDefinitions = new RowDefinitions("*,0") };
    private readonly Border _mainSlot;
    private readonly Border _dockFrame;
    private readonly Grid _dockGrid;
    private readonly BottomDockTabStrip _tabStrip;
    private readonly Border _headerRule;
    private readonly Border _bodyHost;
    private readonly BottomDockGrip _grip;

    private readonly List<BottomDockTab> _tabs = new();
    private readonly Dictionary<string, Control> _realizedContent = new(StringComparer.Ordinal);

    private BottomDockLimits _limits = BottomDockLimits.Default;
    private DockWish _wish = new(DockMode.Rail, BottomDockLimits.DefaultHeightDefault);
    private string? _activeTabId;
    private string? _loadedTabId;
    private CancellationTokenSource? _activeTabLoad;
    private Size? _viewport;
    private bool _overlayOpen;
    private bool _forceOverlay;
    private bool _suppressed;
    private double _minPinWidth = BottomDockPlan.MinPinWidth;
    private bool _wasOverlay;
    private bool _tabLoadingSuspended;
    private bool _presentationSuppressed;
    private bool _applyingFit;
    private bool _fitInvalidated;
    private double _bottomInset;
    private Control? _lastMainFocus;
    private Control? _focusBeforeDock;
    private IDisposable? _toggleRegistration;
    private IDisposable? _toggleFullRegistration;
    private readonly List<Visual> _visibilityPath = new();
    private bool _hostVisible;
    private DockMode? _frameMode;

    internal BottomDockHost()
    {
        Name = "BottomDockHost";
        Classes.Add("bottom-dock-host");
        ClipToBounds = true;

        _mainSlot = new Border
        {
            Name = "BottomDockMain"
        };
        Grid.SetRow(_mainSlot, MainRow);
        _mainSlot.AddHandler(GotFocusEvent, OnMainGotFocus, RoutingStrategies.Bubble);

        _grip = new BottomDockGrip(this);

        _tabStrip = new BottomDockTabStrip();
        _tabStrip.TabActivated += OnTabStripActivated;
        _tabStrip.ExpandRequested += () => Open(focusDock: true);
        _tabStrip.RailRequested += () => CollapseToRail(restoreFocus: true);
        _tabStrip.HalfRequested += RequestHalf;
        _tabStrip.FullRequested += RequestFull;
        _tabStrip.CloseRequested += () => Close(restoreFocus: true);

        _headerRule = new Border
        {
            Name = "BottomDockHeaderRule",
            Height = 1,
            IsHitTestVisible = false,
            IsVisible = false
        };
        _headerRule[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Border");

        // No outer ScrollViewer here: lists and media grids inside tab content must retain finite bounds and stay virtualized.
        // Using Border (Decorator) attaches lazily created tab content synchronously so FocusDock can enter it immediately.
        _bodyHost = new Border
        {
            Name = "BottomDockBody",
            IsVisible = false
        };

        _dockGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("0,Auto,0,*"),
            Children = { _grip, _tabStrip, _headerRule, _bodyHost }
        };
        Grid.SetRow(_grip, 0);
        Grid.SetRow(_tabStrip, 1);
        Grid.SetRow(_headerRule, 2);
        Grid.SetRow(_bodyHost, 3);

        _dockFrame = new Border
        {
            Name = "BottomDockFrame",
            Classes = { "bottom-dock" },
            ClipToBounds = true,
            IsVisible = false,
            Child = _dockGrid
        };
        _dockFrame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel");
        _dockFrame[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Border");
        Grid.SetRow(_dockFrame, DockRow);

        _grid.Children.Add(_mainSlot);
        _grid.Children.Add(_dockFrame);
        Child = _grid;

        AddHandler(KeyDownEvent, OnHostTunnelKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnHostBubbleKeyDown, RoutingStrategies.Bubble);

        RefreshText();
    }

    internal event Action<BottomDockViewState>? StateChanged;
    internal event Action? OverlayOpening;
    internal event Action<string>? ActiveTabChanged;
    internal event Action? PlanChanged;

    internal Control? MainContent
    {
        get => _mainSlot.Child;
        set => _mainSlot.Child = value;
    }

    internal BottomDockLimits Limits
    {
        get => _limits;
        set
        {
            BottomDockLimits normalized = value.Normalize();
            if (_limits == normalized) return;
            _limits = normalized;
            _wish = _wish with { Extent = BottomDockPlan.NormalizeExtent(_wish.Extent, _limits) };
            ReapplyIfLaidOut();
        }
    }

    internal DockWish Wish => _wish;
    internal BottomDockPlan Plan { get; private set; }
    /// <summary>Whether the host has been laid out once, so <see cref="Plan"/> describes a real viewport.</summary>
    internal bool HasPlan => _viewport.HasValue;
    internal string? ActiveTabId => _activeTabId;
    internal IReadOnlyList<BottomDockTab> Tabs => _tabs;
    internal BottomDockTabStrip TabStrip => _tabStrip;
    internal bool IsOverlayOpen => Plan.IsOverlay;
    internal bool IsFocusWithinDock => _dockFrame.IsKeyboardFocusWithin || _grip.IsKeyboardFocusWithin;
    internal bool IsDockInput(object? source) => source is Visual visual && IsInsideDock(visual);
    internal bool ContainsDockPoint(PixelPoint screenPoint) => _dockFrame.IsEffectivelyVisible && _dockFrame.IsAttachedToVisualTree()
        && new Rect(_dockFrame.Bounds.Size).Contains(_dockFrame.PointToClient(screenPoint));

    internal bool HandleToggleShortcut { get; set; } = true;
    internal Func<Size, string?, BottomDockFitContext>? FitContext { get; set; }
    internal Func<bool>? KeepOverlayOnUnpin { get; set; }
    internal Action? FocusMainFallback { get; set; }
    internal Func<bool>? TryDismissLightbox { get; set; }
    internal Func<bool>? TryDismissOpenPost { get; set; }

    internal double BottomInset
    {
        get => _bottomInset;
        set
        {
            if (_bottomInset == value) return;
            _bottomInset = value;
            ReapplyIfLaidOut();
        }
    }

    internal string? HintText
    {
        get => _tabStrip.HintText;
        set => _tabStrip.HintText = value;
    }

    /// <summary>
    /// The least width of this host at which the half-size dock may stay pinned. A view whose host is only a column of the
    /// content (Downloads keeps its details panel beside it) lowers it by the width the neighbour takes (BD-04).
    /// </summary>
    internal double MinPinWidth
    {
        get => _minPinWidth;
        set
        {
            double next = double.IsFinite(value) ? Math.Max(0, value) : BottomDockPlan.MinPinWidth;
            if (_minPinWidth == next) return;
            _minPinWidth = next;
            ReapplyIfLaidOut();
        }
    }

    /// <summary>
    /// Takes the dock away without touching the remembered wish: a view that has nothing to show in it for now (Downloads on its
    /// watcher list) lays out the main area over the full height and gets its dock back unchanged (BD-04).
    /// </summary>
    internal bool Suppressed
    {
        get => _suppressed;
        set
        {
            if (_suppressed == value) return;
            _suppressed = value;
            _overlayOpen = false;
            ReapplyIfLaidOut();
        }
    }

    internal bool ForceOverlay
    {
        get => _forceOverlay;
        set
        {
            if (_forceOverlay == value) return;
            _forceOverlay = value;
            if (!_forceOverlay && _overlayOpen && _wish.Mode == DockMode.Pinned) _overlayOpen = false;
            ReapplyIfLaidOut();
        }
    }

    internal void SetTabs(IEnumerable<BottomDockTab> tabs, string? activeTabId = null)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        CancelActiveTabLoad(deactivatePrevious: true);
        _tabs.Clear();
        _realizedContent.Clear();
        _bodyHost.Child = null;

        foreach (BottomDockTab tab in tabs)
            _tabs.Add(tab);

        _activeTabId = ResolveActiveTabId(activeTabId ?? _activeTabId);
        _tabStrip.SetTabs(_tabs, _activeTabId);
        SyncActiveTab();
    }

    internal void SetTabVisible(string tabId, bool visible)
    {
        BottomDockTab? tab = FindTab(tabId);
        if (tab == null || tab.IsVisible == visible) return;
        tab.IsVisible = visible;
        string? previous = _activeTabId;
        _activeTabId = ResolveActiveTabId(_activeTabId);
        if (string.Equals(previous, _activeTabId, StringComparison.Ordinal)) _tabStrip.UpdateTabs();
        else _tabStrip.UpdateState(Plan.Placement.Mode, _activeTabId);
        _tabStrip.UpdateTabs();
        SyncActiveTab();
        if (!string.Equals(previous, _activeTabId, StringComparison.Ordinal) && _activeTabId != null)
            ActiveTabChanged?.Invoke(_activeTabId);
    }

    internal void SetTabBadge(string tabId, string? badge)
    {
        BottomDockTab? tab = FindTab(tabId);
        if (tab == null || string.Equals(tab.Badge, badge, StringComparison.Ordinal)) return;
        tab.Badge = badge;
        _tabStrip.UpdateTabs();
    }

    internal void SelectTab(string tabId, bool openIfCollapsed = false)
    {
        BottomDockTab? tab = FindVisibleTab(tabId);
        if (tab == null) return;
        bool tabChanged = !string.Equals(_activeTabId, tab.Id, StringComparison.Ordinal);
        _activeTabId = tab.Id;

        if (openIfCollapsed && !Plan.IsBodyOpen)
        {
            OpenCore(focusDock: false, tabChanged);
            if (tabChanged) ActiveTabChanged?.Invoke(tab.Id);
            return;
        }

        _tabStrip.UpdateState(Plan.Placement.Mode, _activeTabId);
        if (tabChanged && FitContext != null) ReapplyIfLaidOut();
        else SyncActiveTab();
        if (tabChanged)
        {
            ActiveTabChanged?.Invoke(tab.Id);
            NotifyStateChanged();
        }
    }

    internal void SetWish(DockWish wish) => SetWishInternal(wish, notify: true);

    internal void ApplyState(BottomDockViewState state)
    {
        _overlayOpen = false;
        _wish = state.ToWish(_limits);
        _activeTabId = ResolveActiveTabId(state.ActiveTabId ?? _activeTabId);
        _tabStrip.UpdateState(Plan.Placement.Mode, _activeTabId);
        ReapplyIfLaidOut();
    }

    internal BottomDockViewState CaptureState() => new(_wish.Mode, _wish.Extent, _activeTabId);

    internal void ApplyViewDefault(BottomDockViewKind view)
    {
        _overlayOpen = false;
        _wish = BottomDockPlan.DefaultWish(view, _limits);
        ReapplyIfLaidOut();
    }

    internal void Open(string? tabId = null, bool focusDock = false)
    {
        bool tabChanged = false;
        if (!string.IsNullOrEmpty(tabId) && FindVisibleTab(tabId) is { } target
            && !string.Equals(_activeTabId, target.Id, StringComparison.Ordinal))
        {
            _activeTabId = target.Id;
            tabChanged = true;
        }

        OpenCore(focusDock, tabChanged);
        if (tabChanged && _activeTabId != null) ActiveTabChanged?.Invoke(_activeTabId);
    }

    internal void CollapseToRail(bool restoreFocus = false)
    {
        bool hadDockFocus = IsFocusWithinDock;
        bool changed = _overlayOpen || _wish.Mode != DockMode.Rail;
        _overlayOpen = false;
        _wish = _wish with { Mode = DockMode.Rail };
        ReapplyIfLaidOut();
        if (changed) NotifyStateChanged();
        if (restoreFocus && hadDockFocus) RestoreFocusToMain();
    }

    internal void Close(bool restoreFocus = false)
    {
        bool hadDockFocus = IsFocusWithinDock;
        bool changed = _overlayOpen || _wish.Mode != DockMode.Hidden;
        _overlayOpen = false;
        _wish = _wish with { Mode = DockMode.Hidden };
        ReapplyIfLaidOut();
        if (changed) NotifyStateChanged();
        if (restoreFocus && hadDockFocus) RestoreFocusToMain();
    }

    /// <summary>
    /// Implements ⌘⇧B / Ctrl+Shift+B: open the dock and focus it; when focus is already inside an open dock,
    /// collapse it back to the rail and return focus to the main area.
    /// </summary>
    internal void ToggleFocusOrCollapse()
    {
        if (Plan.IsBodyOpen && IsFocusWithinDock)
        {
            CollapseToRail(restoreFocus: true);
            return;
        }

        CaptureFocusBeforeDock();
        if (!Plan.IsBodyOpen) OpenCore(focusDock: true);
        else FocusDock();
    }

    /// <summary>Implements the explicit Half ↔ Full toggle command (unbound by default, never triggered by drag).</summary>
    internal void ToggleFull()
    {
        if (Plan.IsFull)
        {
            RequestHalf();
            return;
        }

        RequestFull();
        if (Plan.IsFull && !IsFocusWithinDock) FocusDock();
    }

    /// <summary>Closes a transient bottom overlay back to the rail when another overlay opens (never two overlays at once).</summary>
    internal void DismissOverlay(bool restoreFocus = false)
    {
        if (!_overlayOpen) return;
        bool hadDockFocus = IsFocusWithinDock;
        _overlayOpen = false;
        ReapplyIfLaidOut();
        if (restoreFocus && hadDockFocus) RestoreFocusToMain();
    }

    internal void RefreshActiveTab()
    {
        if (_tabLoadingSuspended || !_hostVisible || !_viewport.HasValue || !Plan.IsBodyOpen) return;
        BottomDockTab? active = FindVisibleTab(_activeTabId);
        if (active == null) return;
        CancelActiveTabLoad(deactivatePrevious: false);
        _loadedTabId = active.Id;
        StartActiveTabLoad(active);
    }

    internal void SetTabLoadingSuspended(bool suspended)
    {
        if (_tabLoadingSuspended == suspended) return;
        _tabLoadingSuspended = suspended;
        SyncActiveTab();
    }

    internal void SetPresentationSuppressed(bool suppressed)
    {
        if (_presentationSuppressed == suppressed) return;
        _presentationSuppressed = suppressed;
        ReapplyIfLaidOut();
    }

    internal void RefreshFit() => ReapplyIfLaidOut();

    internal void InvalidateTab(string tabId)
    {
        if (string.Equals(_loadedTabId, tabId, StringComparison.Ordinal))
            CancelActiveTabLoad(deactivatePrevious: true);
        if (_realizedContent.Remove(tabId, out Control? removed) && ReferenceEquals(_bodyHost.Child, removed))
            _bodyHost.Child = null;
        SyncActiveTab();
    }

    internal void InvalidateAllTabs()
    {
        CancelActiveTabLoad(deactivatePrevious: true);
        _realizedContent.Clear();
        _bodyHost.Child = null;
        SyncActiveTab();
    }

    internal bool IsTabRealized(string tabId) => _realizedContent.ContainsKey(tabId);

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = new(
            double.IsFinite(availableSize.Width) ? availableSize.Width : 1280,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 720);
        if (_viewport != size || _fitInvalidated) Apply(size);
        _grid.Measure(DockViewport(size));
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_viewport != finalSize || _fitInvalidated)
        {
            Apply(finalSize);
            _grid.Measure(DockViewport(finalSize));
        }
        _grid.Arrange(new Rect(DockViewport(finalSize)));
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _visibilityPath.AddRange(this.GetSelfAndVisualAncestors());
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged += OnVisibilityPathChanged;
        _hostVisible = _visibilityPath.All(visual => visual.IsVisible);
        if (HandleToggleShortcut && TopLevel.GetTopLevel(this) is MainWindow shell)
            shell.RegisterBottomDockCommands(this);
        Texts.Changed += OnLanguageChanged;
        ShortcutService.Changed += OnShortcutBindingsChanged;
        RefreshText();
        if (_viewport is { } size) Apply(size);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (Visual visual in _visibilityPath) visual.PropertyChanged -= OnVisibilityPathChanged;
        _visibilityPath.Clear();
        _hostVisible = false;
        _toggleRegistration?.Dispose();
        _toggleRegistration = null;
        _toggleFullRegistration?.Dispose();
        _toggleFullRegistration = null;
        ShortcutService.Changed -= OnShortcutBindingsChanged;
        Texts.Changed -= OnLanguageChanged;
        _grip.StopDrag();
        _overlayOpen = false;
        _focusBeforeDock = null;
        _lastMainFocus = null;
        SyncActiveTab();
        SyncOverlayReveal(isOverlay: false);
        base.OnDetachedFromVisualTree(e);
    }

    internal void RegisterCommands(CommandRouter router, Func<bool> workspaceActive, string? keyContext)
    {
        _tabStrip.ShortcutContext = keyContext;
        bool IsActive() => CanUseDockCommands && workspaceActive();
        _toggleRegistration = router.Register(new CommandRegistration(ToggleCommandId, this,
            IsActive, () => true, ToggleFocusOrCollapse));
        _toggleFullRegistration = router.Register(new CommandRegistration(ToggleFullCommandId, this,
            IsActive, () => true, ToggleFull));
    }

    private bool CanUseDockCommands => !Suppressed && IsEffectivelyEnabled && IsEffectivelyVisible && _activeTabId != null;

    private void OnVisibilityPathChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        bool visible = _visibilityPath.All(visual => visual.IsVisible);
        if (_hostVisible == visible) return;
        _hostVisible = visible;
        SyncActiveTab();
    }

    private void OnShortcutBindingsChanged()
    {
        if (Dispatcher.CheckAccess()) _tabStrip.RefreshShortcuts();
        else Dispatcher.Post(() => { if (this.IsAttachedToVisualTree()) _tabStrip.RefreshShortcuts(); });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) RefreshText();
        else Dispatcher.Post(() => { if (this.IsAttachedToVisualTree()) RefreshText(); });
    }

    private void RefreshText()
    {
        _tabStrip.RefreshText();
        _grip.RefreshText();
    }

    private void OnTabStripActivated(string tabId)
    {
        bool tabChanged = !string.Equals(_activeTabId, tabId, StringComparison.Ordinal);
        _activeTabId = tabId;
        if (!Plan.IsBodyOpen)
        {
            CaptureFocusBeforeDock();
            OpenCore(focusDock: false, tabChanged);
            if (tabChanged) ActiveTabChanged?.Invoke(tabId);
            return;
        }

        _tabStrip.UpdateState(Plan.Placement.Mode, _activeTabId);
        if (tabChanged && FitContext != null) ReapplyIfLaidOut();
        else SyncActiveTab();
        if (tabChanged)
        {
            ActiveTabChanged?.Invoke(tabId);
            NotifyStateChanged();
        }
    }

    private void RequestHalf()
    {
        bool canPin = CanPinHalfNow();
        if (canPin)
        {
            _overlayOpen = false;
            SetWishInternal(_wish with { Mode = DockMode.Pinned }, notify: true);
            return;
        }

        // Small viewport where docked half does not fit: present half as an overlay instead of hiding the dock.
        bool changed = _wish.Mode != DockMode.Pinned || !_overlayOpen;
        _wish = _wish with { Mode = DockMode.Pinned };
        if (!_overlayOpen)
        {
            if (FitContext == null) OverlayOpening?.Invoke();
            _overlayOpen = true;
        }
        ReapplyIfLaidOut();
        if (changed) NotifyStateChanged();
    }

    private void RequestFull()
    {
        if (!IsFocusWithinDock) CaptureFocusBeforeDock();
        _overlayOpen = false;
        SetWishInternal(_wish with { Mode = DockMode.Full }, notify: true);
    }

    private void OpenCore(bool focusDock, bool tabChanged = false)
    {
        bool canPin = CanPinHalfNow();
        bool changed;
        if (canPin)
        {
            changed = _overlayOpen || _wish.Mode != DockMode.Pinned;
            _overlayOpen = false;
            _wish = _wish with { Mode = DockMode.Pinned };
        }
        else
        {
            bool wasHidden = _wish.Mode == DockMode.Hidden;
            if (wasHidden) _wish = _wish with { Mode = DockMode.Rail };
            changed = wasHidden || !_overlayOpen;
            if (FitContext != null)
            {
                changed |= _wish.Mode != DockMode.Pinned;
                _wish = _wish with { Mode = DockMode.Pinned };
            }
            if (!_overlayOpen)
            {
                if (FitContext == null) OverlayOpening?.Invoke();
                _overlayOpen = true;
            }
        }

        ReapplyIfLaidOut();
        if (focusDock) FocusDock();
        if (changed || tabChanged) NotifyStateChanged();
    }

    private bool CanPinHalfNow()
    {
        if (_viewport is not { } viewport) return !_forceOverlay;
        return Fit(viewport, overlayOpen: false, wish: _wish with { Mode = DockMode.Pinned }).CanPinHalf;
    }

    private BottomDockPlan Fit(Size viewport, bool overlayOpen, DockWish? wish = null)
    {
        DockWish effectiveWish = wish ?? _wish;
        if (_suppressed || _presentationSuppressed) effectiveWish = effectiveWish with { Mode = DockMode.Hidden };
        return BottomDockPlan.Fit(DockViewport(viewport), effectiveWish, _limits, overlayOpen, _forceOverlay,
            _minPinWidth, FitContext?.Invoke(viewport, _activeTabId));
    }

    private Size DockViewport(Size viewport) => new(viewport.Width, Math.Max(0, viewport.Height - _bottomInset));

    private void SetWishInternal(DockWish wish, bool notify)
    {
        DockWish normalized = new(BottomDockPlan.NormalizeWishMode(wish.Mode), BottomDockPlan.NormalizeExtent(wish.Extent, _limits));
        if (_wish == normalized) return;
        _wish = normalized;
        if (_wish.Mode is DockMode.Hidden or DockMode.Full) _overlayOpen = false;
        ReapplyIfLaidOut();
        if (notify) NotifyStateChanged();
    }

    private void ReapplyIfLaidOut()
    {
        if (_applyingFit) _fitInvalidated = true;
        else if (_viewport is { } size) Apply(size);
        InvalidateMeasure();
    }

    private void Apply(Size viewport)
    {
        _applyingFit = true;
        _fitInvalidated = false;
        try { ApplyFit(viewport); }
        finally { _applyingFit = false; }
    }

    private void ApplyFit(Size viewport)
    {
        if (_viewport != viewport) _grip.StopDrag();
        _viewport = viewport;

        // If the viewport grew enough to dock half cleanly, promote a Pinned wish out of transient overlay.
        BottomDockPlan previous = Plan;
        BottomDockPlan probe = Fit(viewport, _overlayOpen);
        if (previous.IsPinned && probe.IsRail && _wish.Mode == DockMode.Pinned && KeepOverlayOnUnpin?.Invoke() == true)
        {
            _overlayOpen = true;
            probe = Fit(viewport, overlayOpen: true);
        }
        if (_overlayOpen && probe.CanPinHalf && _wish.Mode == DockMode.Pinned)
        {
            _overlayOpen = false;
            probe = Fit(viewport, overlayOpen: false);
        }

        bool hadDockFocus = IsFocusWithinDock;
        Plan = probe;
        if (FitContext != null && (Plan.IsOverlay && !previous.IsOverlay || Plan.IsFull && !previous.IsFull))
            OverlayOpening?.Invoke();

        if (Plan.IsFull)
        {
            _grid.RowDefinitions[MainRow].Height = new GridLength(0);
            _grid.RowDefinitions[DockRow].Height = new GridLength(1, GridUnitType.Star);
            _mainSlot.IsVisible = false;
        }
        else
        {
            _grid.RowDefinitions[MainRow].Height = new GridLength(1, GridUnitType.Star);
            _grid.RowDefinitions[DockRow].Height = new GridLength(Plan.ReservedHeight);
            _mainSlot.IsVisible = true;
        }

        PositionDockFrame(Plan);
        _grip.IsVisible = Plan.ShowsGrip;
        _dockGrid.RowDefinitions[0].Height = new GridLength(Plan.ShowsGrip ? BottomDockPlan.GripHeight : 0);
        _headerRule.IsVisible = Plan.IsBodyOpen;
        _dockGrid.RowDefinitions[2].Height = new GridLength(Plan.IsBodyOpen ? 1 : 0);

        _activeTabId = ResolveActiveTabId(_activeTabId);
        _tabStrip.UpdateState(Plan.Placement.Mode, _activeTabId);
        SyncActiveTab();
        if (Plan != previous) PlanChanged?.Invoke();

        if (hadDockFocus && !IsFocusWithinDock)
        {
            if (Plan.IsVisible && _tabStrip.FocusActiveTab()) return;
            RestoreFocusToMain();
        }
    }

    private bool _overlayFrameStyle;

    private void PositionDockFrame(BottomDockPlan plan)
    {
        bool overlayOverMain = plan.IsOverlay && plan.ReservedHeight <= BottomDockPlan.RailHeight;
        if (overlayOverMain) _dockFrame.Height = plan.Placement.Extent;
        if (_frameMode == plan.Placement.Mode && _overlayFrameStyle == overlayOverMain)
        {
            SyncOverlayReveal(overlayOverMain);
            return;
        }

        _frameMode = plan.Placement.Mode;
        _dockFrame.IsVisible = plan.IsVisible;
        _dockFrame.Classes.Set("bottom-dock-rail", plan.IsRail);
        _dockFrame.Classes.Set("bottom-dock-full", plan.IsFull);
        if (_overlayFrameStyle != overlayOverMain)
        {
            _overlayFrameStyle = overlayOverMain;
            _dockFrame.Classes.Set("bottom-dock-overlay", overlayOverMain);
            Grid.SetRow(_dockFrame, overlayOverMain ? MainRow : DockRow);
            Grid.SetRowSpan(_dockFrame, overlayOverMain ? 2 : 1);
            _dockFrame.VerticalAlignment = overlayOverMain ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
            _dockFrame.ZIndex = overlayOverMain ? 3 : 0;
            _dockFrame.CornerRadius = overlayOverMain
                ? new CornerRadius(WorkspaceMetrics.Space8, WorkspaceMetrics.Space8, 0, 0) : default;
            _dockFrame[!Border.BackgroundProperty] = new DynamicResourceExtension(overlayOverMain ? "Workspace.Overlay" : "Workspace.Panel");
            _dockFrame[!Border.BorderBrushProperty] = new DynamicResourceExtension(overlayOverMain ? "Workspace.CardEdge" : "Workspace.Border");
            if (overlayOverMain) _dockFrame[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Shadow.Overlay");
            else _dockFrame.ClearValue(Border.BoxShadowProperty);
        }
        if (!overlayOverMain) _dockFrame.Height = double.NaN;
        _dockFrame.BorderThickness = overlayOverMain ? new Thickness(1, 1, 1, 0)
            : plan.IsFull || plan.ShowsGrip ? default : new Thickness(0, 1, 0, 0);
        SyncOverlayReveal(overlayOverMain);
    }

    private void SyncOverlayReveal(bool isOverlay)
    {
        if (isOverlay)
        {
            if (!_wasOverlay)
            {
                _wasOverlay = true;
                _dockFrame.Classes.Add(OverlayReveal.StyleClass);
                if (MotionPolicy.IsOff)
                {
                    _dockFrame.Classes.Set(OverlayReveal.ShownClass, true);
                }
                else
                {
                    _dockFrame.Classes.Set(OverlayReveal.ShownClass, false);
                    Dispatcher.Post(() =>
                    {
                        if (_wasOverlay && _dockFrame.IsVisible)
                            _dockFrame.Classes.Set(OverlayReveal.ShownClass, true);
                    }, DispatcherPriority.Render);
                }
            }
            return;
        }

        if (_wasOverlay)
        {
            _wasOverlay = false;
            _dockFrame.Classes.Set(OverlayReveal.ShownClass, false);
            _dockFrame.Classes.Remove(OverlayReveal.StyleClass);
        }
    }

    private void SyncActiveTab()
    {
        BottomDockTab? active = FindVisibleTab(_activeTabId);
        if (_tabLoadingSuspended || !_hostVisible || !_viewport.HasValue || !Plan.IsBodyOpen || active == null)
        {
            CancelActiveTabLoad(deactivatePrevious: true);
            _bodyHost.IsVisible = false;
            _bodyHost.Child = null;
            return;
        }

        bool activating = !string.Equals(_loadedTabId, active.Id, StringComparison.Ordinal);
        if (activating) CancelActiveTabLoad(deactivatePrevious: true);

        if (!_realizedContent.TryGetValue(active.Id, out Control? content))
        {
            content = active.ContentFactory();
            _realizedContent[active.Id] = content;
        }

        if (!ReferenceEquals(_bodyHost.Child, content))
        {
            _bodyHost.Child = null;
            _bodyHost.Child = content;
        }
        _bodyHost.IsVisible = true;

        if (activating)
        {
            _loadedTabId = active.Id;
            StartActiveTabLoad(active);
        }
    }

    private void StartActiveTabLoad(BottomDockTab tab)
    {
        CancelActiveTabLoad(deactivatePrevious: false);
        _activeTabLoad = new CancellationTokenSource();
        CancellationToken token = _activeTabLoad.Token;
        tab.OnActivated?.Invoke(token);
        if (tab.OnActivatedAsync is { } asyncLoad)
            OpenActions.Start(() => ObserveTabLoadAsync(asyncLoad, token), "dock.tab.load");
    }

    private static async Task ObserveTabLoadAsync(Func<CancellationToken, Task> load, CancellationToken token)
    {
        try
        {
            await load(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Serilog.Log.Debug("Bottom dock tab load failed ({FailureType}).", error.GetType().Name);
        }
    }

    private void CancelActiveTabLoad(bool deactivatePrevious)
    {
        CancellationTokenSource? previous = _activeTabLoad;
        _activeTabLoad = null;
        if (previous != null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
            finally { previous.Dispose(); }
        }

        if (deactivatePrevious && _loadedTabId is { } loadedId)
        {
            _loadedTabId = null;
            FindTab(loadedId)?.OnDeactivated?.Invoke();
        }
    }

    private void OnHostTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsFocusWithinDock) return;
        if (!BottomDockPlatform.IsTabCycleShortcut(e, out bool backward)) return;

        List<BottomDockTab> visible = VisibleTabs();
        if (visible.Count < 2) return;

        int current = visible.FindIndex(tab => string.Equals(tab.Id, _activeTabId, StringComparison.Ordinal));
        if (current < 0) current = 0;
        int next = backward
            ? (current - 1 + visible.Count) % visible.Count
            : (current + 1) % visible.Count;

        SelectTab(visible[next].Id, openIfCollapsed: false);
        if (Plan.IsRail) _tabStrip.FocusActiveTab();
        else FocusDock();
        e.Handled = true;
    }

    private void OnHostBubbleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        // Esc chain inside dock: 1. Lightbox -> 2. Open post -> 3. Full -> Half -> 4. Focus back.
        // Esc never closes the dock to Hidden (zu).
        if (IsFocusWithinDock && HandleEscape(e)) return;

        if (!HandleToggleShortcut || _toggleRegistration != null || !CanUseDockCommands || ShortcutService.IsCapturing
            || CommandRouter.IsNativeInput(e.Source, e.Key) || !CommandRouter.IsRoutingContextActive(this, e.Source))
            return;

        if (BottomDockPlatform.Matches(e, ToggleCommandId))
        {
            ToggleFocusOrCollapse();
            e.Handled = true;
        }
        else if (BottomDockPlatform.Matches(e, ToggleFullCommandId))
        {
            ToggleFull();
            e.Handled = true;
        }
    }

    internal bool HandleEscape(KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return false;
        DismissByEscape();
        e.Handled = true;
        return true;
    }

    internal void DismissByEscape()
    {
        if (TryDismissLightbox?.Invoke() == true || TryDismissOpenPost?.Invoke() == true
            || FindVisibleTab(_activeTabId)?.TryHandleEscape?.Invoke() == true) return;
        if (Plan.IsFull)
        {
            RequestHalf();
            if (!IsFocusWithinDock) FocusDock();
            return;
        }
        if (Plan.IsOverlay) DismissOverlay(restoreFocus: true);
        else RestoreFocusToMain();
    }

    private void OnMainGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Control control && !IsInsideDock(control))
            _lastMainFocus = control;
    }

    private void CaptureFocusBeforeDock()
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (focused != null && !IsInsideDock(focused)) _focusBeforeDock = focused;
        else if (_lastMainFocus != null && !IsInsideDock(_lastMainFocus)) _focusBeforeDock = _lastMainFocus;
    }

    private bool IsInsideDock(Visual visual) =>
        visual.GetSelfAndVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, _dockFrame) || ReferenceEquals(ancestor, _grip));

    private void FocusDock()
    {
        if (Plan.IsBodyOpen && _bodyHost.Child is Control content && FocusFirstFocusable(content)) return;
        if (_tabStrip.FocusActiveTab()) return;
        _tabStrip.FocusFirstAction();
    }

    private void RestoreFocusToMain()
    {
        Control? origin = _focusBeforeDock ?? _lastMainFocus;
        _focusBeforeDock = null;
        if (origin != null && !IsInsideDock(origin) && CanTakeFocus(origin) && origin.Focus()) return;
        if (FocusMainFallback is { } focusMain) { focusMain(); return; }
        if (MainContent is { } main && FocusFirstFocusable(main)) return;
        if (CanTakeFocus(_mainSlot)) _mainSlot.Focus();
    }

    private static bool FocusFirstFocusable(Control root)
    {
        if (CanTakeFocus(root) && root.Focus()) return true;
        foreach (Control descendant in root.GetVisualDescendants().OfType<Control>())
            if (CanTakeFocus(descendant) && descendant.Focus()) return true;
        return false;
    }

    private static bool CanTakeFocus(Control control) =>
        control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable;

    private void ResizeFromGrip(double extent)
    {
        if (!Plan.IsPinned) return;
        double clamped = Math.Clamp(extent, Plan.Limits.MinHeight, Math.Max(Plan.Limits.MinHeight, Plan.Placement.ResizeMaximum));
        // A clamped no-op at the responsive ceiling must not overwrite a larger, currently unfit wish.
        if (clamped != Plan.Placement.Extent)
            SetWishInternal(new DockWish(DockMode.Pinned, clamped), notify: true);
    }

    private void ResetToDefaultHeight()
    {
        if (!Plan.IsPinned) return;
        SetWishInternal(new DockWish(DockMode.Pinned, _limits.DefaultHeight), notify: true);
    }

    private void SnapToRailFromDrag(double preservedExtent)
    {
        _grip.StopDrag();
        bool hadDockFocus = IsFocusWithinDock;
        _overlayOpen = false;
        _wish = new DockWish(DockMode.Rail, BottomDockPlan.NormalizeExtent(preservedExtent, _limits));
        ReapplyIfLaidOut();
        NotifyStateChanged();
        if (hadDockFocus && !_tabStrip.FocusActiveTab()) RestoreFocusToMain();
    }

    private void NotifyStateChanged() => StateChanged?.Invoke(CaptureState());

    private string? ResolveActiveTabId(string? preferred)
    {
        if (!string.IsNullOrEmpty(preferred) && FindVisibleTab(preferred) is { } match) return match.Id;
        foreach (BottomDockTab tab in _tabs)
            if (tab.IsVisible) return tab.Id;
        return null;
    }

    private List<BottomDockTab> VisibleTabs()
    {
        List<BottomDockTab> visible = new(_tabs.Count);
        foreach (BottomDockTab tab in _tabs)
            if (tab.IsVisible) visible.Add(tab);
        return visible;
    }

    private BottomDockTab? FindTab(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (BottomDockTab tab in _tabs)
            if (string.Equals(tab.Id, id, StringComparison.Ordinal)) return tab;
        return null;
    }

    private BottomDockTab? FindVisibleTab(string? id)
    {
        BottomDockTab? tab = FindTab(id);
        return tab is { IsVisible: true } ? tab : null;
    }

    private sealed class BottomDockGrip : GridSplitter
    {
        private readonly BottomDockHost _host;
        private (double Origin, double StartExtent, double PreservedWishExtent)? _drag;

        internal BottomDockGrip(BottomDockHost host)
        {
            _host = host;
            Name = "BottomDockGrip";
            Classes.Add("bottom-dock-grip");
            Classes.Add("tip-above");
            Focusable = true;
            ZIndex = 2;
            ResizeDirection = GridResizeDirection.Rows;
            Height = BottomDockPlan.GripHeight;
            VerticalAlignment = VerticalAlignment.Top;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            Template = new FuncControlTemplate<GridSplitter>((_, _) => new Border
            {
                [!Border.BackgroundProperty] = new TemplateBinding(BackgroundProperty)
            });
            AttachedToVisualTree += (_, _) =>
            {
                if (Cursor != null) return;
                try { Cursor = new Cursor(StandardCursorType.SizeNorthSouth); }
                catch (Exception error) when (error is InvalidOperationException or NullReferenceException) { }
            };
        }

        protected override Type StyleKeyOverride => typeof(GridSplitter);

        internal void RefreshText()
        {
            string name = Texts.T("bottomDock.resize");
            string hint = Texts.T("bottomDock.resizeHint");
            AutomationProperties.SetName(this, name);
            AutomationProperties.SetHelpText(this, hint);
            ToolTip.SetTip(this, name + "\n" + hint);
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            string token = IsFocused ? "Workspace.Accent"
                : IsPointerOver ? "Workspace.ControlBorder"
                : "Workspace.Border";
            if (this.TryFindResource(token, ActualThemeVariant, out object? value) && value is IBrush brush)
            {
                double lineHeight = IsFocused ? 2 : 1;
                context.FillRectangle(brush, new Rect(0, 0, Bounds.Width, lineHeight));

                double pillWidth = Math.Min(WorkspaceMetrics.InputHeight, Math.Max(0, Bounds.Width - WorkspaceMetrics.Space16));
                if (pillWidth > 0)
                {
                    double pillHeight = IsFocused ? 3 : 2;
                    Rect pill = new((Bounds.Width - pillWidth) / 2.0, (Bounds.Height - pillHeight) / 2.0, pillWidth, pillHeight);
                    context.DrawRectangle(brush, null, new RoundedRect(pill, pillHeight / 2.0));
                }
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsFocusedProperty || change.Property == IsPointerOverProperty)
                InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Never consume macOS Cmd/Option/Ctrl/Shift chords, horizontal arrows, Tab or Space.
            if (e.KeyModifiers != KeyModifiers.None || !IsFocused || _drag.HasValue || !_host.Plan.IsPinned) return;
            switch (e.Key)
            {
                case Key.Up:
                    _host.ResizeFromGrip(_host.Plan.Placement.Extent + BottomDockPlan.KeyboardStep);
                    e.Handled = true;
                    break;
                case Key.Down:
                    _host.ResizeFromGrip(_host.Plan.Placement.Extent - BottomDockPlan.KeyboardStep);
                    e.Handled = true;
                    break;
                case Key.Home:
                    _host.ResizeFromGrip(_host.Plan.Limits.MinHeight);
                    e.Handled = true;
                    break;
                case Key.End:
                    _host.ResizeFromGrip(_host.Plan.Placement.ResizeMaximum);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    _host.ResetToDefaultHeight();
                    e.Handled = true;
                    break;
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None) return;
            Focus(NavigationMethod.Pointer);
            if (e.ClickCount == 2)
            {
                StopDrag();
                _host.ResetToDefaultHeight();
                e.Handled = true;
                return;
            }
            base.OnPointerPressed(e);
        }

        protected override void OnDragStarted(VectorEventArgs e)
        {
            if (_host.Plan.IsPinned && Offset() is { } origin)
                _drag = (origin, _host.Plan.Placement.Extent, _host.Wish.Extent);
        }

        protected override void OnDragDelta(VectorEventArgs e)
        {
            if (_drag is not { } drag || Offset() is not { } offset) return;
            double rawTarget = drag.StartExtent - (offset - drag.Origin + e.Vector.Y);
            if (BottomDockPlan.ShouldSnapToRail(rawTarget, _host.Limits))
            {
                _host.SnapToRailFromDrag(drag.PreservedWishExtent);
                return;
            }
            _host.ResizeFromGrip(rawTarget);
        }

        protected override void OnDragCompleted(VectorEventArgs e) => StopDrag();

        internal void StopDrag() => _drag = null;

        private double? Offset() => this.TranslatePoint(default, _host) is { } point ? point.Y : null;
    }
}
