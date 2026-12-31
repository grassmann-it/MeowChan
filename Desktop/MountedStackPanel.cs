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
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop;

/// <summary>A vertical viewport with mounted row recycling and cached row offsets.</summary>
internal sealed class MountedStackPanel : VirtualizingPanel
{
    private readonly MountedContainers _mounted;
    private double _estimate;
    private double[] _heightDeltas = [];
    private double _measureWidth = double.NaN;
    private Rect _viewport;
    private IScrollAnchorProvider? _anchors;
    private bool _inMeasure, _scrolling;
    private int _last = -1;
    private int? _focused;

    internal MountedStackPanel(double estimatedHeight)
    {
        _estimate = estimatedHeight;
        _mounted = new(AddInternalChild, RemoveInternalChild);
        EffectiveViewportChanged += OnViewportChanged;
        AddHandler(LostFocusEvent, (_, _) =>
        {
            if (_focused is not null) InvalidateMeasure();
        }, RoutingStrategies.Bubble);
    }

    internal int FirstRealizedIndex { get; private set; } = -1;
    internal int RealizedRowCount => _mounted.Counts.Bound;
    internal string? MeasureDiagnosticPhase { get; init; }
    private double Buffer => Math.Min(_viewport.Height / 4, _estimate * 2);

    internal void TrimMountedReserve() => _mounted.Trim(0);

    internal void SetEstimatedHeight(double height)
    {
        _estimate = height;
        ResetLayout();
    }

    private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        _viewport = e.EffectiveViewport;
        if (FirstRealizedIndex < 0 || _last >= Items.Count
            || FirstRealizedIndex > 0 && _viewport.Top < TopOf(FirstRealizedIndex)
            || _last < Items.Count - 1 && _viewport.Bottom > TopOf(_last + 1))
            InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Measure);
        using var diagnostic = MeasureDiagnosticPhase is { } name ? PerformanceDiagnostics.Measure(name) : default;
        if (ItemsControl is not MountedListBox owner || Items.Count == 0) return default;
        _inMeasure = true;
        try
        {
            int count = Items.Count;
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Max(0, _viewport.Width);
            bool widthChanged = _measureWidth != width;
            _measureWidth = width;
            if (_heightDeltas.Length != count + 1) _heightDeltas = new double[count + 1];

            double start = Math.Max(0, _viewport.Top - Buffer);
            double end = Math.Max(start, _viewport.Bottom + Buffer);
            int first = IndexAt(start), projectedLast = IndexAt(end);
            _focused = _mounted.RecycleOutside(owner, _anchors, first, projectedLast);
            Size constraint = new(width, double.PositiveInfinity);
            double top = TopOf(first);
            int index = first;
            do
            {
                top += MeasureRow(owner, index, constraint, widthChanged);
                index++;
            } while (index < count && top < end);

            FirstRealizedIndex = first;
            _last = index - 1;
            _focused = _mounted.RecycleOutside(owner, _anchors, first, _last);
            if (_focused is int focus) MeasureRow(owner, focus, constraint, widthChanged);
            _mounted.Trim(owner.PoolVisible ? 2 : 0);
            return new Size(width, TopOf(count));
        }
        finally { _inMeasure = false; }
    }

    private double MeasureRow(MountedListBox owner, int index, Size constraint, bool widthChanged)
    {
        Control child = _mounted.At(index) ?? _mounted.Realize(owner, index, Items[index]);
        // Layoutable caches Measure for the same constraint. Keep that cache
        // and the text layouts on the mounted controls across viewport changes.
        if (widthChanged || !child.IsMeasureValid) child.Measure(constraint);
        double height = Math.Max(1, child.DesiredSize.Height);
        double delta = height - (TopOf(index + 1) - TopOf(index));
        if (Math.Abs(delta) > .001)
            for (int end = index + 1; end < _heightDeltas.Length; end += end & -end)
                _heightDeltas[end] += delta;
        return height;
    }

    // Fenwick tree of measured differences from the estimate. Reading and
    // correcting an offset costs logarithmic time, even in a long thread.
    private double TopOf(int index)
    {
        double top = index * _estimate;
        for (int end = index; end > 0; end -= end & -end) top += _heightDeltas[end];
        return top;
    }

    internal double? GetRowTop(int index) => index >= 0 && index < _heightDeltas.Length - 1
        ? TopOf(index) : null;

    internal double[]? CaptureRowHeights()
    {
        if (_heightDeltas.Length != Items.Count + 1) return null;
        double[] heights = new double[Items.Count];
        double top = 0;
        for (int i = 0; i < heights.Length; i++)
        {
            double bottom = TopOf(i + 1);
            heights[i] = bottom - top;
            top = bottom;
        }
        return heights;
    }

    internal void RestoreRowHeights(IEnumerable<double> heights)
    {
        _heightDeltas = new double[Items.Count + 1];
        int index = 0;
        foreach (double height in heights)
            _heightDeltas[++index] = height > 0 ? height - _estimate : 0;
        for (int i = 1; i < _heightDeltas.Length; i++)
        {
            int parent = i + (i & -i);
            if (parent < _heightDeltas.Length) _heightDeltas[parent] += _heightDeltas[i];
        }
    }

    private int IndexAt(double offset)
    {
        int count = _heightDeltas.Length - 1;
        if (count <= 0) return 0;
        int index = 0;
        double top = 0;
        for (int bit = 1 << System.Numerics.BitOperations.Log2((uint)count); bit > 0; bit >>= 1)
        {
            int next = index + bit;
            if (next >= count) continue;
            double boundary = top + bit * _estimate + _heightDeltas[next];
            if (boundary > offset) continue;
            index = next;
            top = boundary;
        }
        return index;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Arrange);
        for (int index = FirstRealizedIndex; index >= 0 && index <= _last; index++)
        {
            if (_mounted.At(index) is not { } child) continue;
            child.Arrange(RowRect(index, finalSize.Width));
            _anchors?.RegisterAnchorCandidate(child);
        }
        if (_focused is int focused && _mounted.At(focused) is { } focus)
            focus.Arrange(RowRect(focused, finalSize.Width));
        return finalSize;
    }

    private Rect RowRect(int index, double width)
    {
        double top = TopOf(index);
        return new Rect(0, top, width, TopOf(index + 1) - top);
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (_inMeasure || _scrolling || index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        _scrolling = true;
        try
        {
            this.UpdateLayout();
            if (_heightDeltas.Length <= index + 1 || this.FindAncestorOfType<ScrollContentPresenter>() is not { } presenter) return null;
            // Keep the ScrollViewer in charge of offset, clipping and layout.
            // A one-DIP target also works when a post is taller than the viewport.
            if (_mounted.At(index) is { } current && _viewport.Intersects(RowRect(index, Bounds.Width)))
            {
                current.BringIntoView();
                return current;
            }
            Rect target = RowRect(index, Bounds.Width);
            presenter.BringDescendantIntoView(this, target.Height > presenter.Viewport.Height
                ? new Rect(target.X, target.Y, target.Width, 1) : target);
            this.UpdateLayout();
            // The first scroll works with estimated heights and can stop short of the row. The rows mounted on the way are
            // measured now, so one more scroll to the corrected offset reaches it.
            if (_mounted.At(index) is null || !_viewport.Intersects(RowRect(index, Bounds.Width)))
            {
                presenter.BringDescendantIntoView(this, new Rect(0, TopOf(index), Bounds.Width, 1));
                this.UpdateLayout();
            }
            return _mounted.At(index);
        }
        finally { _scrolling = false; }
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int count = Items.Count;
        if (count == 0) return null;
        int index = -1;
        for (Visual? visual = from as Visual; visual is not null && visual != this; visual = visual.GetVisualParent())
            if (visual is Control control && (index = _mounted.IndexOf(control)) >= 0) break;
        int target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next or NavigationDirection.Down when index >= 0 => index + 1,
            NavigationDirection.Previous or NavigationDirection.Up when index >= 0 => index - 1,
            _ => index
        };
        if (target == index) return index >= 0 ? from : null;
        if (wrap) target = target < 0 ? count - 1 : target >= count ? 0 : target;
        return ScrollIntoView(target);
    }

    protected override Control? ContainerFromIndex(int index) => _mounted.At(index);
    protected override int IndexFromContainer(Control container) => _mounted.IndexOf(container);

    protected override IEnumerable<Control> GetRealizedContainers()
    {
        if (_focused is int before && before < FirstRealizedIndex && _mounted.At(before) is { } earlier) yield return earlier;
        for (int index = FirstRealizedIndex; index >= 0 && index <= _last; index++)
            if (_mounted.At(index) is { } child) yield return child;
        if (_focused is int after && after > _last && _mounted.At(after) is { } later) yield return later;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        if (ItemsControl is MountedListBox owner) _mounted.Reset(owner, _anchors, owner.PoolVisible && items.Count > 0 ? 2 : 0);
        ResetLayout();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is MountedListBox owner) _mounted.Detach(owner, Children);
        ResetLayout();
    }

    private void ResetLayout()
    {
        _heightDeltas = [];
        FirstRealizedIndex = _last = -1;
        _focused = null;
        InvalidateMeasure();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (MountedContainers.Entry entry in _mounted.Values) _anchors?.UnregisterAnchorCandidate(entry.Control);
        _anchors = null;
        _viewport = default;
        base.OnDetachedFromVisualTree(e);
    }

    internal void RowMeasureInvalidated()
    {
        if (!_inMeasure) InvalidateMeasure();
    }
}
