using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

public sealed partial class MediaTilePanel
{
    private readonly MountedContainers _mounted;
    private int _mountedFirst = -1, _mountedLast = -1;
    private int? _focusedOutsideViewport;
    private Size _mountedMeasureCell;

    private MountedListBox? MountedOwner => ItemsControl is InspectorMediaGrid { UseKeyedItems: false }
        ? null : ItemsControl as MountedListBox;

    private bool _keyedUpdate, _keyedItemsChanged;

    internal void BeginKeyedUpdate() => _keyedUpdate = true;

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
        if (count == 0) return default;

        int lastRow = (count - 1) / Columns;
        Size extent = new(cell.Width * Columns, (lastRow + 1) * cell.Height);
        Rect viewport = _viewport.Intersect(new Rect(extent));
        double buffer = viewport.Height * CacheLength;
        int first = Math.Min(lastRow, Math.Max(0, (int)((viewport.Top - buffer) / cell.Height))) * Columns;
        int bufferedLastRow = (int)((viewport.Bottom + buffer) / cell.Height);
        int last = bufferedLastRow >= lastRow ? count - 1 : (bufferedLastRow + 1) * Columns - 1;

        _mountedFirst = first;
        _mountedLast = last;
        int? previousFocused = _focusedOutsideViewport;
        _focusedOutsideViewport = _mounted.RecycleOutside(owner, _scrollAnchors, first, last);
        if (_focusedOutsideViewport is int focused && focused != previousFocused
            && _mounted.At(focused) is ListBoxItem { Content: MediaLibraryTileView focusedView })
            focusedView.SetThumbnailSuppressed(true);
        if (previousFocused is int returned && returned >= first && returned <= last
            && _mounted.At(returned) is ListBoxItem { Content: MediaLibraryTileView returnedView })
            returnedView.SetThumbnailSuppressed(false);

        bool cellChanged = _mountedMeasureCell != cell;
        _mountedMeasureCell = cell;
        for (int index = first; index <= last; index++)
        {
            Control container = _mounted.At(index) ?? _mounted.Realize(owner, index, Items[index]);
            if (container is ListBoxItem { Content: MediaLibraryTileView view }) view.SetThumbnailSuppressed(false);
            if (cellChanged || !container.IsMeasureValid) container.Measure(cell);
        }
        if (_focusedOutsideViewport is int retained && _mounted.At(retained) is { } focusedContainer
            && (cellChanged || !focusedContainer.IsMeasureValid))
            focusedContainer.Measure(cell);

        _mounted.Trim(owner.PoolVisible ? Columns : 0);
        return extent;
    }

    private void ResetMountedViewport(MountedListBox owner)
    {
        _mounted.Reset(owner, _scrollAnchors, owner.PoolVisible && Items.Count > 0 ? Columns : 0);
        _mountedFirst = _mountedLast = -1;
        _focusedOutsideViewport = null;
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is not MountedListBox owner || owner is InspectorMediaGrid { UseKeyedItems: false }) return;
        _mounted.Detach(owner, Children);
        _mountedFirst = _mountedLast = -1;
        _focusedOutsideViewport = null;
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
        for (int index = _mountedFirst; index <= _mountedLast; index++)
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
