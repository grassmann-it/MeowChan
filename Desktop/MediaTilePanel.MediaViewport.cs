using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop;

public sealed partial class MediaTilePanel
{
    // Leave room for arrange and rendering in the same frame.
    private static readonly TimeSpan InitialMeasureBudget = TimeSpan.FromMilliseconds(8);
    private readonly MountedContainers _mounted;
    private int _mountedFirst = -1, _mountedLast = -1;
    private int? _focusedOutsideViewport;
    private Size _mountedExtent;
    private bool _initialViewportReady, _initialViewportPosted;

    internal bool StageInitialMediaViewport { get; init; }

    private MountedListBox? MountedOwner => ItemsControl is InspectorMediaGrid { UseKeyedItems: false }
        ? null : ItemsControl as MountedListBox;

    private bool _keyedUpdate, _keyedItemsChanged;
    private bool _keepViewSwap, _keepViewSwapChanged;
    private int _keepViewPreviousCount;

    internal void BeginKeyedUpdate() => _keyedUpdate = true;

    internal void BeginKeepViewSwap(int previousCount)
    {
        _keepViewSwap = true;
        _keepViewSwapChanged = false;
        _keepViewPreviousCount = previousCount;
    }

    internal void EndKeepViewSwap()
    {
        _keepViewSwap = false;
        if (!_keepViewSwapChanged) return;
        _keepViewSwapChanged = false;
        if (MountedOwner is not { } owner) return;
        _mounted.RebindKeepView(owner, _scrollAnchors, Items, _keepViewPreviousCount);
        (_mountedFirst, _mountedLast) = _mounted.IndexBounds;
        // A short cached preview can grow to fill the viewport on refresh. Keep its
        // existing tiles in this pass and realize the additions in budgeted slices.
        if (StageInitialMediaViewport && _initialViewportReady && _mountedFirst == 0
            && _mountedLast == _keepViewPreviousCount - 1 && Items.Count > _keepViewPreviousCount)
        {
            _initialViewportReady = false;
            ScheduleInitialViewport();
        }
        _focusedOutsideViewport = null;
        InvalidateMeasure();
    }

    internal void EndKeyedUpdate()
    {
        _keyedUpdate = false;
        if (!_keyedItemsChanged) return;
        _keyedItemsChanged = false;
        if (MountedOwner is not { } owner) return;

        var indices = Items.Select((item, index) => (item, index))
            .Where(pair => pair.item is not null)
            .ToDictionary(pair => pair.item!, pair => pair.index, ReferenceEqualityComparer.Instance);
        _mounted.Reindex(owner, _scrollAnchors, indices);
        InvalidateMeasure();
    }
    internal (int Bound, int Spare) MediaContainerCounts => _mounted.Counts;
    internal void TrimMountedReserve() => _mounted.Trim(0);

    public new int FirstRealizedIndex => MountedOwner is not null ? _mountedFirst : base.FirstRealizedIndex;
    public new int LastRealizedIndex => MountedOwner is not null ? _mountedLast : base.LastRealizedIndex;

    private Size MeasureMountedViewport(MountedListBox owner, Size cell)
    {
        int count = Items.Count;
        if (count == 0) return _mountedExtent = default;

        int lastRow = (count - 1) / Columns;
        Size extent = new(cell.Width * Columns, (lastRow + 1) * cell.Height);
        Rect viewport = _viewport.Intersect(new Rect(extent));
        // A column change can shrink the extent past the previous viewport while
        // the ScrollContentPresenter is still clamping its offset.
        if (_scrollAnchors is ScrollContentPresenter presenter && presenter.Viewport.Height > 0)
        {
            double height = Math.Min(extent.Height, presenter.Viewport.Height);
            if (_mountedResizeTarget is { } anchor && ResizeTargetOffset(presenter, anchor.Index, anchor.Offset) is { } target)
            {
                double relative = Math.Max(0, target - (this.TranslatePoint(default, presenter)?.Y + presenter.Offset.Y ?? 0));
                viewport = new Rect(0, Math.Min(relative, extent.Height - height), extent.Width, height);
            }
            else if (viewport.Height <= 0)
            {
                double top = Math.Clamp(presenter.Offset.Y, 0, extent.Height - height);
                viewport = new Rect(0, top, extent.Width, height);
            }
        }
        double buffer = viewport.Height * CacheLength;
        int first = Math.Min(lastRow, Math.Max(0, (int)((viewport.Top - buffer) / cell.Height))) * Columns;
        int bufferedLastRow = (int)((viewport.Bottom + buffer) / cell.Height);
        int last = bufferedLastRow >= lastRow ? count - 1 : (bufferedLastRow + 1) * Columns - 1;
        bool staging = StageInitialMediaViewport && (!_initialViewportReady || _initialViewportPosted) && !_scrolling
            && _mountedResizeTarget == null;
        int bufferedFirst = first, bufferedLast = last;
        if (staging)
        {
            // Start at the first visible row. Overscan should never take the
            // first slice, especially at a restored position deep in the grid.
            int visibleRow = Math.Clamp((int)(viewport.Top / cell.Height), 0, lastRow);
            first = visibleRow * Columns;
            int lastVisibleRow = Math.Clamp((int)Math.Ceiling(viewport.Bottom / cell.Height) - 1, visibleRow, lastRow);
            last = viewport.Height > 0 ? Math.Min(count, (lastVisibleRow + 1) * Columns) - 1 : first;
        }

        int? previousFocused = _focusedOutsideViewport;
        _focusedOutsideViewport = _mounted.RecycleOutside(owner, _scrollAnchors, bufferedFirst, bufferedLast);
        if (_focusedOutsideViewport is int focused && focused != previousFocused
            && _mounted.At(focused) is ListBoxItem { Content: MediaLibraryTileView focusedView })
            focusedView.SetThumbnailSuppressed(true);
        if (previousFocused is int returned && returned >= bufferedFirst && returned <= bufferedLast
            && _mounted.At(returned) is ListBoxItem { Content: MediaLibraryTileView returnedView })
            returnedView.SetThumbnailSuppressed(false);

        long start = staging ? Stopwatch.GetTimestamp() : 0;
        int measuredLast = first - 1;
        for (int index = first; index <= last; index++)
        {
            Control? container = _mounted.At(index);
            if (container is null)
            {
                if (staging && index != first && (_initialViewportPosted || Stopwatch.GetElapsedTime(start) >= InitialMeasureBudget))
                {
                    ScheduleInitialViewport();
                    break;
                }
                using var phase = StageInitialMediaViewport ? PerformanceDiagnostics.Measure("media.grid.container.realize", revision: index) : default;
                container = _mounted.Realize(owner, index, Items[index]);
            }
            if (container is ListBoxItem { Content: MediaLibraryTileView view }) view.SetThumbnailSuppressed(false);
            // Each container caches its own constraint, including containers
            // retained across an incomplete pass or a viewport change.
            container.Measure(cell);
            measuredLast = index;
        }
        _mountedFirst = measuredLast >= first ? first : -1;
        _mountedLast = measuredLast >= first ? measuredLast : -1;
        if (staging && measuredLast == last && viewport.Height > 0)
        {
            _initialViewportReady = true;
            if (first != bufferedFirst || last != bufferedLast) ScheduleInitialViewport();
        }
        if (_focusedOutsideViewport is int retained && _mounted.At(retained) is { } focusedContainer)
            focusedContainer.Measure(cell);

        _mounted.Trim(owner.PoolVisible ? Columns : 0);
        return _mountedExtent = extent;
    }

    private void ScheduleInitialViewport()
    {
        if (_initialViewportPosted) return;
        _initialViewportPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _initialViewportPosted = false;
            if (this.IsAttachedToVisualTree() && IsEffectivelyVisible)
                InvalidateMeasure();
        }, DispatcherPriority.Background);
    }

    internal void ResumeInitialMediaViewport()
    {
        if (StageInitialMediaViewport && !_initialViewportReady)
            InvalidateMeasure();
    }

    // Keep the viewport's containers during WM minimize/restore geometry changes.
    // ThumbnailViewport independently releases the pictures while the window is hidden.
    private bool KeepHiddenMediaViewport => StageInitialMediaViewport && _mounted.Counts.Bound > 0
        && TopLevel.GetTopLevel(this) is Window window && (window.WindowState == WindowState.Minimized || !window.IsVisible);

    private void ResetMountedViewport(MountedListBox owner)
    {
        int reserve = owner.PoolVisible && Items.Count > 0 ? Columns : 0;
        // A new projection usually needs the same viewport. Reuse its just-unbound
        // visuals for the upcoming layout, which trims the pool back to one row.
        if (reserve > 0 && StageInitialMediaViewport)
            reserve = Math.Max(reserve, _mounted.Counts.Bound + _mounted.Counts.Spare);
        _mounted.Reset(owner, _scrollAnchors, reserve);
        _mountedFirst = _mountedLast = -1;
        _focusedOutsideViewport = null;
        _initialViewportReady = _initialViewportReady && Items.Count > 0 && reserve > 0;
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is not MountedListBox owner || owner is InspectorMediaGrid { UseKeyedItems: false }) return;
        _mounted.Detach(owner, Children);
        _mountedFirst = _mountedLast = -1;
        _focusedOutsideViewport = null;
        _initialViewportReady = false;
    }

    protected override Control? ContainerFromIndex(int index) =>
        MountedOwner is not null ? _mounted.At(index) : base.ContainerFromIndex(index);

    protected override int IndexFromContainer(Control container) =>
        MountedOwner is not null ? _mounted.IndexOf(container) : base.IndexFromContainer(container);

    protected override IEnumerable<Control>? GetRealizedContainers() =>
        MountedOwner is not null ? GetMountedContainersInIndexOrder() : base.GetRealizedContainers();

    private IEnumerable<Control> GetMountedContainersInIndexOrder()
    {
        if (_focusedOutsideViewport is int before && before < _mountedFirst && _mounted.At(before) is { } earlier) yield return earlier;
        for (int index = Math.Max(0, _mountedFirst); index <= _mountedLast; index++)
            if (_mounted.At(index) is { } element) yield return element;
        if (_focusedOutsideViewport is int after && after > _mountedLast && _mounted.At(after) is { } later) yield return later;
    }

    public new double GetRegularSnapPoints(Orientation orientation, SnapPointsAlignment snapPointsAlignment, out double offset)
    {
        if (MountedOwner is null) return base.GetRegularSnapPoints(orientation, snapPointsAlignment, out offset);
        offset = 0;
        return orientation == Orientation.Vertical ? ItemHeight : ItemWidth;
    }
}
