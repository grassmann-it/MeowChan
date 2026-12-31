using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Diagnostics;
using Ursa.Controls;

namespace MeowChan.Desktop;

/// <summary>
/// Fixed cells. Media and Tagging retain mounted tiles across recycling. Other owners use Ursa's
/// realization/recycling. Audited against Ursa 2.3.1
/// (commit 28d87a18 / PR #1060 only added EffectiveColumns): Ursa's pending-scroll flag
/// (_isWaitingForViewportUpdate), depth-dependent arrange loop and mutation-index
/// bookkeeping remain unfixed, so all three overrides stay required.
/// </summary>
public sealed partial class MediaTilePanel : VirtualizingUniformGrid, IScrollSnapPointsInfo
{
    public const double CellWidth = 190;
    /// <summary>Default cell height (archive tiles). A page with taller tiles sets <c>ItemHeight</c>; layout, virtualization and paging follow it.</summary>
    public const double CellHeight = 210;
    private bool _layoutSubscribed;
    private bool _inLayout;
    private bool _scrolling;
    private Rect _viewport;
    private (int Index, double Offset)? _resizeAnchor;
    private (int Index, double Offset)? _mountedResizeTarget;
    private int _restoreGeneration;
    private bool _resizeRestorePosted;
    private int? _heldIndex;
    private ItemsControl? _inputOwner;
    private IScrollAnchorProvider? _scrollAnchors;
    private Size _measuredCell, _measureConstraint, _measuredExtent;
    private (int Rows, double Height) _snapPoints;
    private bool _canReuseMeasure;

    public MediaTilePanel()
    {
        _mounted = new(AddInternalChild, RemoveInternalChild);
        ItemWidth = CellWidth;
        ItemHeight = CellHeight;
        UniformItemHeight = true;
        CacheLength = .5;
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, OnMountedFocusLost, RoutingStrategies.Bubble);
        EffectiveViewportChanged += (_, e) =>
        {
            if (KeepHiddenMediaViewport) return;
            Rect previous = _viewport;
            _viewport = e.EffectiveViewport;
            if (ItemsControl is MediaLibraryGrid && _viewport != previous)
                InvalidateMeasure();
            if (previous != default && (Math.Abs(previous.Top - _viewport.Top) > 0.5 || Math.Abs(previous.Left - _viewport.Left) > 0.5))
                Motion.CompositionMotion.NotifyGalleryScroll();
            ViewportChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? ViewportChanged;

    /// <summary>Share the available width across the same column axes in every row.</summary>
    internal bool FillColumns { get; init; }
    /// <summary>Use the column width as the row height after fitting to the viewport.</summary>
    internal bool FitSquareCells { get; set; }
    private (int Minimum, int Maximum)? _tileEdges;
    private bool _fillViewportHeight;
    private double _fitViewportHeight;
    private (double Gap, double Captions)? _mediaGrid;
    private const int MinimumGridPictureWidth = 160;

    internal void SetMediaGridGeometry(double gap, double captions)
    {
        if (_mediaGrid == (gap, captions)) return;
        _mediaGrid = (gap, captions);
        InvalidateMeasure();
    }

    internal static (int Columns, double Width) FitMediaGridColumns(double width, double target, double gap,
        int minimum = MinimumGridPictureWidth, int maximum = int.MaxValue)
    {
        int most = Math.Max(1, (int)Math.Floor(width / (Math.Max(minimum, MinimumGridPictureWidth) + gap)));
        int fewest = Math.Min(most, Math.Max(Math.Min(2, most), (int)Math.Ceiling(width / ((double)maximum + gap))));
        int preferred = (int)Math.Round(width / target, MidpointRounding.AwayFromZero);
        int columns = Math.Clamp(preferred, fewest, most);
        return (columns, width / columns);
    }

    private bool FitsRowHeight => FitSquareCells || _fillViewportHeight || _mediaGrid.HasValue;

    internal void SetTileEdgeRange(int minimum, int maximum, bool fillViewportHeight = false)
    {
        var edges = (minimum, maximum);
        if (_tileEdges == edges && _fillViewportHeight == fillViewportHeight) return;
        _tileEdges = edges;
        _fillViewportHeight = fillViewportHeight;
        InvalidateMeasure();
    }

    internal void SetFitViewportHeight(double height)
    {
        if (!_fillViewportHeight || _fitViewportHeight == height) return;
        _fitViewportHeight = height;
        InvalidateMeasure();
    }

    internal static (int Columns, double Width) FitTileColumns(double width, double target, int minimum, int maximum)
    {
        int mostColumns = Math.Max(1, (int)Math.Floor(width / minimum));
        int fewestColumns = Math.Max(Math.Min(2, mostColumns), (int)Math.Ceiling(width / maximum));
        int preferredColumns = (int)Math.Round(width / target, MidpointRounding.AwayFromZero);
        int columns = Math.Clamp(preferredColumns, Math.Min(fewestColumns, mostColumns), mostColumns);
        // Close bounds can leave no column count that fills the width exactly.
        return (columns, Math.Min(width / columns, maximum));
    }

    internal bool NavigateAcrossRowEdges { get; init; } = true;
    internal bool AppendWithoutReset { get; init; }

    private double _columnWidth = CellWidth;

    /// <summary>
    /// The width of one cell (default <see cref="CellWidth"/>). A page with another tile size (MP5, the media page's Layout menu) sets it;
    /// the columns and the cell width follow at the next layout, the items are not touched.
    /// </summary>
    public double ColumnWidth
    {
        get => _columnWidth;
        set
        {
            if (!double.IsFinite(value) || value < 1 || _columnWidth == value) return;
            _columnWidth = value;
            InvalidateMeasure();
        }
    }

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not Key.PageUp and not Key.PageDown || ItemsControl is not ListBox list) return;
        // ScrollViewer consumes Page keys while bubbling from an item, before
        // ListBox can move selection. Forward to the owning ListBox directly so
        // its native range/selection/focus logic calls our GetControl override.
        KeyEventArgs forwarded = new()
        {
            RoutedEvent = KeyDownEvent,
            Key = e.Key,
            KeyModifiers = e.KeyModifiers
        };
        list.RaiseEvent(forwarded);
        e.Handled = forwarded.Handled;
    }


    protected override Size MeasureOverride(Size availableSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Measure);
        if (KeepHiddenMediaViewport) return _mountedExtent;
        using var mediaPhase = StageInitialMediaViewport ? PerformanceDiagnostics.Measure("media.grid.measure") : default;
        _inLayout = true;
        try
        {
            // The presenter has already removed padding, borders and the vertical
            // scrollbar from this constraint. Never use the outer ListBox width.
            if (double.IsFinite(availableSize.Width))
            {
                double width = Math.Max(1, availableSize.Width);
                int columns;
                double cellWidth;
                double cellHeight;
                if (_mediaGrid is { } grid)
                {
                    (int minimum, int maximum) = _tileEdges ?? (MinimumGridPictureWidth, int.MaxValue);
                    (columns, cellWidth) = FitMediaGridColumns(width, _columnWidth, grid.Gap, minimum, maximum);
                    cellHeight = MediaTileMetrics.ImageHeight(cellWidth - grid.Gap) + grid.Gap + grid.Captions;
                }
                else if (_tileEdges is { } edges)
                {
                    (columns, cellWidth) = FitTileColumns(width, _columnWidth, edges.Minimum, edges.Maximum);
                    cellHeight = Math.Max(edges.Minimum, cellWidth);
                    if (_fillViewportHeight && Items.Count > 0)
                    {
                        // The last partial row uses the same columns and height as the full rows.
                        int rows = (Items.Count - 1) / columns + 1;
                        cellHeight = Math.Clamp(_fitViewportHeight / rows, cellHeight, edges.Maximum);
                    }
                }
                else
                {
                    columns = Math.Max(1, (int)Math.Floor(width / _columnWidth));
                    cellWidth = FillColumns || FitSquareCells ? width / columns : Math.Min(_columnWidth, width);
                    cellHeight = cellWidth;
                }
                bool rowsChanged = Columns != columns || FitsRowHeight && ItemHeight != cellHeight;
                if (!_scrolling && rowsChanged && (!FitsRowHeight || _viewport.Top > 0)
                    && _resizeAnchor is null && CaptureAnchor() is { } anchor)
                {
                    _resizeAnchor = anchor;
                    ++_restoreGeneration;
                }
                if (Columns != columns) SetCurrentValue(ColumnsProperty, columns);
                if (ItemWidth != cellWidth) SetCurrentValue(ItemWidthProperty, cellWidth);
                if (FitsRowHeight && ItemHeight != cellHeight) SetCurrentValue(ItemHeightProperty, cellHeight);
            }
            Size cell = new(ItemWidth, ItemHeight);
            if (MountedOwner is { } owner) return MeasureMountedViewport(owner, cell);
            if (_canReuseMeasure && availableSize == _measureConstraint && cell == _measuredCell
                && HasMeasuredViewport()) return _measuredExtent;

            _measureConstraint = availableSize;
            _measuredCell = cell;
            _measuredExtent = base.MeasureOverride(availableSize);
            _canReuseMeasure = ItemsControl is not null && UniformItemHeight;
            return _measuredExtent;
        }
        finally { _inLayout = false; }
    }

    private bool HasMeasuredViewport()
    {
        if (!UniformItemHeight || Items.Count == 0) return false;
        Rect viewport = _viewport.Intersect(new Rect(Bounds.Size));
        double buffer = viewport.Height * Math.Max(0, CacheLength);
        int first = Math.Max(0, (int)((viewport.Top - buffer) / ItemHeight)) * Columns;
        int lastRow = Math.Min((Items.Count - 1) / Columns, (int)((viewport.Bottom + buffer) / ItemHeight));
        int last = Math.Min(Items.Count - 1, (lastRow + 1) * Columns - 1);
        if (FirstRealizedIndex != first || LastRealizedIndex != last) return false;
        // Invalidated content (text, image, layout tokens) still needs Measure.
        for (int index = first; index <= last; index++)
            if (ContainerFromIndex(index) is not { IsMeasureValid: true }) return false;
        return true;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Arrange);
        if (KeepHiddenMediaViewport) return finalSize;
        using var mediaPhase = StageInitialMediaViewport ? PerformanceDiagnostics.Measure("media.grid.arrange") : default;
        _inLayout = true;
        try
        {
            double layoutScale = CellLayoutScale();
            if (ItemsControl is null)
            {
                for (int i = 0; i < Children.Count; i++) Children[i].Arrange(CellRect(i, layoutScale));
            }
            else if (FirstRealizedIndex >= 0)
            {
                // Only enumerate realized containers; absolute index arithmetic
                // keeps arrange independent of the number of preceding rows.
                for (int index = FirstRealizedIndex; index <= LastRealizedIndex; index++)
                {
                    if (ContainerFromIndex(index) is not { } child) continue;
                    Rect rect = CellRect(index, layoutScale);
                    child.Arrange(rect);
                    // A panel change can leave a realized container outside the presenter's visual tree.
                    if (_scrollAnchors is not { } anchors) continue;
                    if (anchors is not Visual presenter || !presenter.IsVisualAncestorOf(child))
                        anchors.UnregisterAnchorCandidate(child);
                    else if (child.IsVisible && _viewport.Intersects(rect))
                        anchors.RegisterAnchorCandidate(child);
                }
                if (_focusedOutsideViewport is int focused && ContainerFromIndex(focused) is { } focusedChild)
                    focusedChild.Arrange(CellRect(focused, layoutScale));
            }
            if (_mountedResizeTarget is { } target && _scrollAnchors is ScrollContentPresenter resizePresenter)
            {
                _mountedResizeTarget = null;
                ApplyAnchorOffset(resizePresenter, target.Index, target.Offset);
            }
            return finalSize;
        }
        finally
        {
            _inLayout = false;
            int count = ItemsControl is null ? Children.Count : Items.Count;
            var snapPoints = ((count + Columns - 1) / Columns, ItemHeight);
            if (_snapPoints != snapPoints)
            {
                _snapPoints = snapPoints;
                RaiseEvent(new RoutedEventArgs(VerticalSnapPointsChangedEvent));
            }
        }
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        CancelResizeRestore();
        _canReuseMeasure = false;
        if (MountedOwner is { } owner)
        {
            if (_keyedUpdate) { _keyedItemsChanged = true; return; }
            if (_keepViewSwap) { _keepViewSwapChanged = true; return; }
            ResetMountedViewport(owner);
            InvalidateMeasure();
            return;
        }
        // Ursa's incremental bookkeeping does not shift its realized first index.
        // Reset preserves the owning ListBox selection while recycling containers.
        bool append = AppendWithoutReset && e.Action == NotifyCollectionChangedAction.Add
            && e.NewItems != null && e.NewStartingIndex == items.Count - e.NewItems.Count;
        base.OnItemsChanged(items, append ? e : new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private bool IsExtentReady(ScrollContentPresenter presenter) =>
        IsMeasureValid && IsArrangeValid && presenter.IsArrangeValid
        && presenter.Extent.Height + .1 >= DesiredSize.Height;

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_resizeAnchor is not { } pending || _resizeRestorePosted || _inLayout || _scrolling) return;
        ScrollContentPresenter? presenter = this.FindAncestorOfType<ScrollContentPresenter>();
        // Measure can finish before the presenter publishes its new extent.
        // Clamping a restored offset to the previous extent loses deep anchors
        // when a narrower grid adds rows. Wait for completed ancestor layout.
        if (presenter is null || !IsExtentReady(presenter)) return;
        if (StageInitialMediaViewport && MountedOwner != null)
        {
            // Moving the presenter first would paint the old realized range at the
            // new offset. Bind and arrange the destination before moving the viewport.
            _resizeAnchor = null;
            _mountedResizeTarget = (pending.Index, Math.Max(pending.Offset, 1 - ItemHeight));
            InvalidateMeasure();
            return;
        }
        _resizeRestorePosted = true;
        int generation = _restoreGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _restoreGeneration) return;
            _resizeRestorePosted = false;
            if (_resizeAnchor is not { } restore) return;
            _resizeAnchor = null;
            // A smaller row must still contain the point that was inside the old row.
            double offset = FitsRowHeight ? Math.Max(restore.Offset, 1 - ItemHeight) : restore.Offset;
            RestoreAnchor(restore.Index, offset);
        }, DispatcherPriority.Background);
    }

    private void CancelResizeRestore()
    {
        ++_restoreGeneration;
        _resizeAnchor = _mountedResizeTarget = null;
        _resizeRestorePosted = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scrollAnchors = this.FindAncestorOfType<IScrollAnchorProvider>();
        if (!_layoutSubscribed) { LayoutUpdated += OnLayoutUpdated; _layoutSubscribed = true; }
        _inputOwner = ItemsControl;
        // The scrollbar is outside the panel but inside its owning ListBox.
        // Cancel queued restoration before fresh user scroll/selection input.
        _inputOwner?.AddHandler(PointerPressedEvent, OnUserInput, RoutingStrategies.Tunnel);
        _inputOwner?.AddHandler(PointerReleasedEvent, OnUserInput, RoutingStrategies.Tunnel);
        _inputOwner?.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        _inputOwner?.AddHandler(PointerWheelChangedEvent, OnUserInput, RoutingStrategies.Tunnel);
        _inputOwner?.AddHandler(KeyDownEvent, OnUserInput, RoutingStrategies.Tunnel);
    }

    private void OnMountedFocusLost(object? sender, RoutedEventArgs e)
    {
        if (_focusedOutsideViewport is not null) InvalidateMeasure();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if ((_resizeAnchor is not null || _mountedResizeTarget is not null) && _inputOwner is { } owner
            && e.GetCurrentPoint(owner).Properties.IsLeftButtonPressed)
            CancelResizeRestore();
    }

    private void OnUserInput(object? sender, RoutedEventArgs e)
    {
        if (_resizeAnchor is not null || _mountedResizeTarget is not null) CancelResizeRestore();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_layoutSubscribed) { LayoutUpdated -= OnLayoutUpdated; _layoutSubscribed = false; }
        _inputOwner?.RemoveHandler(PointerPressedEvent, OnUserInput);
        _inputOwner?.RemoveHandler(PointerReleasedEvent, OnUserInput);
        _inputOwner?.RemoveHandler(PointerMovedEvent, OnPointerMoved);
        _inputOwner?.RemoveHandler(PointerWheelChangedEvent, OnUserInput);
        _inputOwner?.RemoveHandler(KeyDownEvent, OnUserInput);
        foreach (MountedContainers.Entry entry in _mounted.Values) _scrollAnchors?.UnregisterAnchorCandidate(entry.Control);
        _inputOwner = null;
        _scrollAnchors = null;
        _canReuseMeasure = false;
        CancelResizeRestore();
        base.OnDetachedFromVisualTree(e);
    }

    private double CellLayoutScale() => (FillColumns || FitSquareCells || _tileEdges.HasValue || _mediaGrid.HasValue) && UseLayoutRounding && VisualRoot is not null
        ? LayoutHelper.GetLayoutScale(this) : 0;

    private Rect CellRect(int index) => CellRect(index, CellLayoutScale());

    private Rect CellRect(int index, double scale)
    {
        int column = index % Columns;
        int row = index / Columns;
        double left = column * ItemWidth, width = ItemWidth;
        double top = row * ItemHeight, height = ItemHeight;
        if (scale > 0)
        {
            // Round shared edges before Avalonia rounds each container's origin and size.
            double leftPixel = Math.Round(left * scale);
            double rightPixel = Math.Round((column + 1) * ItemWidth * scale);
            left = leftPixel / scale;
            width = (rightPixel - leftPixel) / scale;
            // Both computed and configured row heights can be fractional. Round each shared edge once.
            double topPixel = Math.Round(top * scale);
            double bottomPixel = Math.Round((row + 1) * ItemHeight * scale);
            top = topPixel / scale;
            height = (bottomPixel - topPixel) / scale;
        }
        return new Rect(left, top, width, height);
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (_heldIndex == index)
        {
            _heldIndex = null;
            return index >= 0 && index < Items.Count ? ContainerFromIndex(index) : null;
        }
        if (_inLayout || _scrolling || index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        CancelResizeRestore();
        if (StageInitialMediaViewport && IsMeasureValid && IsArrangeValid
            && ContainerFromIndex(index) is { IsArrangeValid: true } visible && _viewport.Contains(CellRect(index)))
            return visible;
        _scrolling = true;
        try
        {
            this.UpdateLayout();
            ScrollContentPresenter? presenter = this.FindAncestorOfType<ScrollContentPresenter>();
            // Avalonia transforms the panel rectangle into content coordinates
            // (including its origin/padding), minimally scrolls and clamps offset.
            presenter?.BringDescendantIntoView(this, CellRect(index));
            // Native ListBox navigation needs the generated target immediately,
            // before GetControl returns. Layout delivers the effective viewport
            // change and the following measure realizes its buffered row range.
            this.UpdateLayout();
            return ContainerFromIndex(index);
        }
        finally { _scrolling = false; }
    }

    /// <summary>
    /// Lets the owning list's own scroll to its selection anchor at <paramref name="anchor"/> pass without effect, once, until the dispatcher is idle
    /// again. A page that swaps the rows and carries the selection over (SelectingItemsControl queues a scroll to the anchor whenever the anchor's
    /// position changed) and puts the view back itself (<see cref="RestoreAnchor"/>) calls it after the swap; any other scroll, and a later
    /// click or key, scrolls as usual.
    /// </summary>
    public void HoldScrollIntoView(int anchor)
    {
        if (anchor < 0) return;
        bool posted = _heldIndex != null;
        _heldIndex = anchor;
        if (!posted) Dispatcher.UIThread.Post(() => _heldIndex = null, DispatcherPriority.Background);
    }

    public (int Index, double Offset)? CaptureAnchor()
    {
        if (Items.Count == 0 || _viewport.Height <= 0) return null;
        int lastRow = (Items.Count - 1) / Columns;
        int row = (int)Math.Clamp(Math.Floor(_viewport.Top / ItemHeight), 0, lastRow);
        int index = row * Columns;
        // The visible boundary follows the pixel-rounded cell geometry used by ArrangeOverride.
        if (row > 0 && CellRect(index).Top > _viewport.Top)
            index -= Columns;
        else if (row < lastRow && CellRect(index + Columns).Top <= _viewport.Top)
            index += Columns;
        return (index, RowOffsetInViewport(index));
    }

    // Both ends of a data refresh need the same pixel-rounded row edge as ArrangeOverride.
    internal double RowOffsetInViewport(int index) => CellRect(index).Top - _viewport.Top;

    public void RestoreAnchor(int index, double offset)
    {
        if (_scrolling || Items.Count == 0) return;
        CancelResizeRestore();
        if (StageInitialMediaViewport)
        {
            PerformanceDiagnostics.Record("media.grid.anchor", "requested", request: _restoreGeneration, revision: index);
            // An ItemsSource swap invalidates the extent. Let the normal layout
            // publish it, so restoring the offset cannot force two viewport passes.
            if (!_inLayout && this.FindAncestorOfType<ScrollContentPresenter>() is { } mediaPresenter && IsExtentReady(mediaPresenter))
                ApplyAnchorOffset(mediaPresenter, index, offset);
            else
                _resizeAnchor = (index, offset);
            return;
        }
        if (_inLayout)
        {
            _resizeAnchor = (index, offset);
            return;
        }
        _scrolling = true;
        try
        {
            this.UpdateLayout();
            ScrollContentPresenter? presenter = this.FindAncestorOfType<ScrollContentPresenter>();
            if (presenter is null) return;
            if (!IsExtentReady(presenter))
            {
                _resizeAnchor = (index, offset);
                return;
            }
            if (ApplyAnchorOffset(presenter, index, offset)) this.UpdateLayout();
        }
        finally { _scrolling = false; }
    }

    private double? ResizeTargetOffset(ScrollContentPresenter presenter, int index, double offset)
    {
        if (Items.Count == 0 || this.TranslatePoint(default, presenter) is not { } origin) return null;
        int target = Math.Clamp(index, 0, Items.Count - 1);
        double top = origin.Y + presenter.Offset.Y + CellRect(target).Top - offset;
        return Math.Clamp(top, 0, Math.Max(0, presenter.Extent.Height - presenter.Viewport.Height));
    }

    private bool ApplyAnchorOffset(ScrollContentPresenter presenter, int index, double offset)
    {
        if (ResizeTargetOffset(presenter, index, offset) is not { } target) return false;
        Vector previous = presenter.Offset;
        if (target != previous.Y)
            presenter.SetCurrentValue(ScrollContentPresenter.OffsetProperty, new Vector(previous.X, target));
        if (StageInitialMediaViewport && presenter.Offset.Y == target)
            PerformanceDiagnostics.Record("media.grid.anchor", "offset-reached", request: _restoreGeneration, revision: Math.Clamp(index, 0, Items.Count - 1));
        return presenter.Offset != previous;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int fromIndex = -1;
        for (Visual? visual = from as Visual; visual is not null && visual != this; visual = visual.GetVisualParent())
            if (visual is Control control && (fromIndex = IndexFromContainer(control)) >= 0) break;
        int toIndex = NavigationIndex(direction, fromIndex, wrap);
        return toIndex >= 0 ? ScrollIntoView(toIndex) : null;
    }

    internal int NavigationIndex(NavigationDirection direction, int fromIndex, bool wrap = false)
    {
        int count = Items.Count;
        if (count == 0 || fromIndex < 0 && direction is not NavigationDirection.First and not NavigationDirection.Last) return -1;
        int pageRows = Math.Max(1, (int)Math.Floor(_viewport.Height / ItemHeight));
        int lastRow = (count - 1) / Columns;
        NavigationDirection logical = FlowDirection == FlowDirection.RightToLeft
            ? direction switch
            {
                NavigationDirection.Left => NavigationDirection.Right,
                NavigationDirection.Right => NavigationDirection.Left,
                _ => direction
            }
            : direction;
        int toIndex = logical switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next => fromIndex + 1,
            NavigationDirection.Previous => fromIndex - 1,
            NavigationDirection.Left when NavigateAcrossRowEdges || _fillViewportHeight && Columns == 1 || fromIndex % Columns > 0 => fromIndex - 1,
            NavigationDirection.Right when NavigateAcrossRowEdges || _fillViewportHeight && Columns == 1 || fromIndex % Columns < Columns - 1 => fromIndex + 1,
            NavigationDirection.Up when fromIndex >= Columns => fromIndex - Columns,
            NavigationDirection.Down when fromIndex / Columns < lastRow => Math.Min(count - 1, fromIndex + Columns),
            NavigationDirection.PageUp => Math.Max(0, fromIndex - pageRows * Columns),
            NavigationDirection.PageDown => Math.Min(count - 1, fromIndex + pageRows * Columns),
            _ => -1
        };
        if (wrap && direction is NavigationDirection.Next or NavigationDirection.Previous)
            toIndex = (toIndex + count) % count;
        return toIndex >= 0 && toIndex < count ? toIndex : -1;
    }

    /// <summary>
    /// P-058: how many item containers the panel holds realized now (viewport plus its own overscan, <c>CacheLength</c>). Read-only; the
    /// realization is bounded by the current viewport.
    /// </summary>
    internal int RealizedContainerCount => MountedOwner is not null ? _mounted.Counts.Bound
        : FirstRealizedIndex < 0 || LastRealizedIndex < FirstRealizedIndex ? 0 : LastRealizedIndex - FirstRealizedIndex + 1;

    /// <summary>
    /// P-058: the most containers the current viewport may realize: the rows of the viewport widened by <c>CacheLength</c> on each side,
    /// plus one partial row at each edge, times the columns. The keyboard focus can hold one additional Media container.
    /// </summary>
    internal int RealizationBudget
    {
        get
        {
            if (_viewport.Height <= 0 || ItemHeight <= 0 || double.IsNaN(ItemHeight)) return 0;
            int rows = (int)Math.Ceiling(_viewport.Height * (1 + 2 * Math.Max(0, CacheLength)) / ItemHeight) + 2;
            return Math.Max(1, Columns) * rows + (_focusedOutsideViewport is null ? 0 : 1);
        }
    }

    internal void RequestCellInView(int index)
    {
        CancelResizeRestore();
        this.FindAncestorOfType<ScrollContentPresenter>()?.BringDescendantIntoView(this, CellRect(index));
    }
}
