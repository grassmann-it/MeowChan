using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;

namespace MeowChan.Desktop;

public sealed partial class MediaTilePanel
{
    private readonly record struct RealizedTile(Control Container, bool Generated);

    private readonly Dictionary<int, RealizedTile> _mediaContainers = new();
    private readonly Stack<Control> _mediaPool = new();
    private int _mediaFirst = -1, _mediaLast = -1;
    private int? _focusedOutsideViewport;
    private bool _mediaPoolVisible = true;
    private Size _mediaMeasureCell;

    internal (int Bound, int Spare) MediaContainerCounts => (_mediaContainers.Count, _mediaPool.Count);

    internal void SetMediaPoolVisible(bool visible)
    {
        _mediaPoolVisible = visible;
        if (!visible) TrimMediaPool(0);
    }

    public new int FirstRealizedIndex => ItemsControl is MediaLibraryGrid ? _mediaFirst : base.FirstRealizedIndex;
    public new int LastRealizedIndex => ItemsControl is MediaLibraryGrid ? _mediaLast : base.LastRealizedIndex;

    private Size MeasureMediaViewport(Size cell)
    {
        int count = Items.Count;
        if (count == 0) return default;

        // Calculate extent and buffered rows from the configured cell size. Retain the
        // mounted tile trees across range changes, as the paged Booru grid does.
        int lastRow = (count - 1) / Columns;
        Size extent = new(cell.Width * Columns, (lastRow + 1) * cell.Height);
        Rect viewport = _viewport.Intersect(new Rect(extent));
        double buffer = viewport.Height * CacheLength;
        int first = Math.Min(lastRow, Math.Max(0, (int)((viewport.Top - buffer) / cell.Height))) * Columns;
        int bufferedLastRow = (int)((viewport.Bottom + buffer) / cell.Height);
        int last = bufferedLastRow >= lastRow ? count - 1 : (bufferedLastRow + 1) * Columns - 1;

        _mediaFirst = first;
        _mediaLast = last;
        int? previousFocused = _focusedOutsideViewport;
        _focusedOutsideViewport = null;
        foreach (var (index, tile) in _mediaContainers)
        {
            if (index >= first && index <= last) continue;
            if (tile.Container.IsKeyboardFocusWithin)
            {
                _focusedOutsideViewport = index;
                if (previousFocused != index && tile.Container is ListBoxItem { Content: MediaLibraryTileView focusedView })
                    focusedView.SetThumbnailSuppressed(true);
                continue;
            }
            _mediaContainers.Remove(index);
            RecycleMediaContainer(tile);
        }
        if (previousFocused is int returned && returned >= first && returned <= last
            && _mediaContainers[returned].Container is ListBoxItem { Content: MediaLibraryTileView returnedView })
            returnedView.SetThumbnailSuppressed(false);

        bool cellChanged = _mediaMeasureCell != cell;
        _mediaMeasureCell = cell;
        for (int index = first; index <= last; index++)
        {
            Control container = _mediaContainers.TryGetValue(index, out RealizedTile tile) ? tile.Container : RealizeMediaContainer(index);
            if (cellChanged || !container.IsMeasureValid) container.Measure(cell);
        }
        if (_focusedOutsideViewport is int focused)
        {
            Control container = _mediaContainers[focused].Container;
            if (cellChanged || !container.IsMeasureValid) container.Measure(cell);
        }

        // A spare row absorbs the change in range length from fractional offsets.
        TrimMediaPool(_mediaPoolVisible ? Columns : 0);
        return extent;
    }

    private Control RealizeMediaContainer(int index)
    {
        var generator = ItemContainerGenerator!;
        object? row = Items[index];
        bool needsContainer = generator.NeedsContainer(row, index, out object? key);
        Control? retained = row is MediaLibraryTileRow && _mediaPool.TryPop(out Control? pooled) ? pooled : null;
        Control container = retained ?? (needsContainer ? generator.CreateContainer(row, index, key) : (Control)row!);
        _mediaContainers.Add(index, new(container, needsContainer));
        generator.PrepareItemContainer(container, row, index);
        if (retained is null) AddInternalChild(container);
        container.SetCurrentValue(IsVisibleProperty, true);
        generator.ItemContainerPrepared(container, row, index);
        if (container is ListBoxItem { Content: MediaLibraryTileView view }) view.SetThumbnailSuppressed(false);
        return container;
    }

    private void RecycleMediaContainer(RealizedTile tile)
    {
        var grid = (MediaLibraryGrid)ItemsControl!;
        Control container = tile.Container;
        _scrollAnchors?.UnregisterAnchorCandidate(container);
        if (KeyboardNavigation.GetTabOnceActiveElement(grid) == container)
            KeyboardNavigation.SetTabOnceActiveElement(grid, null);
        if (tile.Generated)
        {
            bool keepMounted = container is ListBoxItem { Content: MediaLibraryTileView view }
                && !container.IsKeyboardFocusWithin && container.ContextMenu is not { IsOpen: true } && !view.HasActiveAffordance;
            grid.ItemContainerGenerator.ClearItemContainer(container);
            if (keepMounted)
            {
                _mediaPool.Push(container);
                return;
            }
        }
        RemoveInternalChild(container);
    }

    private void TrimMediaPool(int capacity)
    {
        while (_mediaPool.Count > capacity) RemoveInternalChild(_mediaPool.Pop());
        foreach (Control unused in _mediaPool) unused.SetCurrentValue(IsVisibleProperty, false);
    }

    private void ResetMediaViewport()
    {
        foreach (var (index, tile) in _mediaContainers)
        {
            _mediaContainers.Remove(index);
            RecycleMediaContainer(tile);
        }
        _mediaFirst = _mediaLast = -1;
        _focusedOutsideViewport = null;
        TrimMediaPool(_mediaPoolVisible && Items.Count > 0 ? Columns : 0);
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is not MediaLibraryGrid grid) return;
        foreach (RealizedTile tile in _mediaContainers.Values)
            if (tile.Generated) grid.ItemContainerGenerator.ClearItemContainer(tile.Container);
        _mediaContainers.Clear();
        if (KeyboardNavigation.GetTabOnceActiveElement(grid) is Control active && Children.Contains(active))
            KeyboardNavigation.SetTabOnceActiveElement(grid, null);
        foreach (Control container in Children) grid.RemoveTileContainer(container);
        _mediaPool.Clear();
        _mediaFirst = _mediaLast = -1;
        _focusedOutsideViewport = null;
    }

    protected override Control? ContainerFromIndex(int index)
    {
        if (ItemsControl is not MediaLibraryGrid) return base.ContainerFromIndex(index);
        return _mediaContainers.TryGetValue(index, out RealizedTile tile) ? tile.Container : null;
    }

    protected override int IndexFromContainer(Control container)
    {
        if (ItemsControl is not MediaLibraryGrid) return base.IndexFromContainer(container);
        foreach (var (index, realized) in _mediaContainers)
            if (ReferenceEquals(realized.Container, container)) return index;
        return -1;
    }

    protected override IEnumerable<Control>? GetRealizedContainers() => ItemsControl is MediaLibraryGrid
        ? GetMediaContainersInIndexOrder() : base.GetRealizedContainers();

    private IEnumerable<Control> GetMediaContainersInIndexOrder()
    {
        if (_focusedOutsideViewport is int before && before < _mediaFirst) yield return _mediaContainers[before].Container;
        for (int index = _mediaFirst; index <= _mediaLast; index++)
            if (_mediaContainers.TryGetValue(index, out RealizedTile tile)) yield return tile.Container;
        if (_focusedOutsideViewport is int after && after > _mediaLast) yield return _mediaContainers[after].Container;
    }

    public new double GetRegularSnapPoints(Orientation orientation, SnapPointsAlignment snapPointsAlignment, out double offset)
    {
        if (ItemsControl is not MediaLibraryGrid) return base.GetRegularSnapPoints(orientation, snapPointsAlignment, out offset);
        offset = 0;
        return orientation == Orientation.Vertical ? ItemHeight : ItemWidth;
    }
}
