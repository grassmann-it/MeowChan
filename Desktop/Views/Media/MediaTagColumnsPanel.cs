using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

/// <summary>Viewport-height bands of equal-width columns, filled down before moving right.</summary>
internal sealed class MediaTagColumnsPanel : VirtualizingPanel
{
    internal const double MinimumRowHeight = 28;

    internal static int ColumnCount(double width) =>
        Math.Clamp((int)Math.Round(width / 200), 1, Math.Max(1, (int)(width / 180)));
    private readonly MountedContainers _mounted;
    private Rect _viewport;
    private int _columns = 1, _rowsPerColumn = 1;
    private double _bandHeight = MinimumRowHeight;
    private int _first, _last = -1;
    private int? _focused;
    private bool _measuring, _scrolling;

    internal MediaTagColumnsPanel()
    {
        _mounted = new(AddInternalChild, RemoveInternalChild);
        EffectiveViewportChanged += (_, e) =>
        {
            _viewport = e.EffectiveViewport;
            var (rows, height) = MeasureBand();
            var (first, last) = VisibleRange();
            if (rows != _rowsPerColumn || Math.Abs(height - _bandHeight) > .01 || first != _first || last != _last)
                InvalidateMeasure();
        };
        LostFocus += (_, _) => InvalidateMeasure();
    }

    private int BandSize => _columns * _rowsPerColumn;

    private double RowHeight => _bandHeight / _rowsPerColumn;

    private bool IsSingleBand => Items.Count <= BandSize;
    private int ShortColumnRows => Items.Count / _columns;
    private int LongColumns => Items.Count % _columns;

    private (int Column, int Row) SingleBandCell(int index)
    {
        int longRows = ShortColumnRows + 1;
        int longItems = LongColumns * longRows;
        return index < longItems ? (index / longRows, index % longRows)
            : (LongColumns + (index - longItems) / ShortColumnRows, (index - longItems) % ShortColumnRows);
    }

    private int SingleBandIndex(int column, int row)
    {
        if (column < 0 || column >= _columns) return -1;
        int rows = ShortColumnRows + (column < LongColumns ? 1 : 0);
        if (rows == 0) return -1;
        return column * ShortColumnRows + Math.Min(column, LongColumns) + Math.Min(row, rows - 1);
    }

    private (int Rows, double Height) MeasureBand()
    {
        double height = double.IsFinite(_viewport.Height) ? Math.Max(MinimumRowHeight, _viewport.Height) : MinimumRowHeight;
        // Fill the viewport with whole rows so the next band starts below the clip.
        return (Math.Max(1, (int)Math.Floor((height + 0.01) / MinimumRowHeight)), height);
    }

    private (int First, int Last) VisibleRange()
    {
        int count = Items.Count;
        if (count == 0) return (0, -1);

        // A band is contiguous in the source even though the items within it read down first.
        int lastBand = (count - 1) / BandSize;
        int first = Math.Clamp((int)(Math.Max(0, _viewport.Top - RowHeight) / _bandHeight), 0, lastBand);
        int last = Math.Clamp((int)(Math.Max(0, _viewport.Bottom + RowHeight) / _bandHeight), first, lastBand);
        return (first * BandSize, Math.Min(count, (last + 1) * BandSize) - 1);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ItemsControl is not MountedListBox owner || Items.Count == 0) return default;
        _measuring = true;
        try
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Math.Max(0, _viewport.Width);
            _columns = ColumnCount(width);
            (_rowsPerColumn, _bandHeight) = MeasureBand();
            (_first, _last) = VisibleRange();
            _focused = _mounted.RecycleOutside(owner, null, _first, _last);
            Size cell = new(width / _columns, RowHeight);
            for (int index = _first; index <= _last; index++)
                _mounted.Realize(owner, index, Items[index]).Measure(cell);
            if (_focused is int indexOutside) _mounted.At(indexOutside)?.Measure(cell);
            _mounted.Trim(owner.PoolVisible ? 2 : 0);

            int lastBand = (Items.Count - 1) / BandSize;
            int lastRows = IsSingleBand ? ShortColumnRows + (LongColumns > 0 ? 1 : 0)
                : Math.Min(Items.Count - lastBand * BandSize, _rowsPerColumn);
            return new Size(width, lastBand * _bandHeight + lastRows * RowHeight);
        }
        finally { _measuring = false; }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int index = _first; index <= _last; index++)
            _mounted.At(index)?.Arrange(CellRect(index, finalSize.Width));
        if (_focused is int focused)
            _mounted.At(focused)?.Arrange(CellRect(focused, finalSize.Width));
        return finalSize;
    }

    private Rect CellRect(int index, double width)
    {
        (int column, int row) = IsSingleBand ? SingleBandCell(index)
            : (index % BandSize / _rowsPerColumn, index % _rowsPerColumn);
        double top = index / BandSize * _bandHeight + row * RowHeight;
        double cellWidth = width / _columns;
        return new Rect(column * cellWidth, top, cellWidth, RowHeight);
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (_measuring || _scrolling || index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        _scrolling = true;
        try
        {
            this.UpdateLayout();
            this.FindAncestorOfType<ScrollContentPresenter>()?.BringDescendantIntoView(this, CellRect(index, Bounds.Width));
            this.UpdateLayout();
            return _mounted.At(index);
        }
        finally { _scrolling = false; }
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int index = from is Control control ? _mounted.IndexOf(control) : -1;
        if (Items.Count == 0 || index < 0 && direction is not (NavigationDirection.First or NavigationDirection.Last))
            return null;

        int target = IsSingleBand && index >= 0
            ? NavigateSingleBand(direction, index) : NavigateBands(direction, index);
        if (wrap && direction is NavigationDirection.Next or NavigationDirection.Previous)
            target = (target + Items.Count) % Items.Count;
        return ScrollIntoView(target);
    }

    private int NavigateSingleBand(NavigationDirection direction, int index)
    {
        (int column, int row) = SingleBandCell(index);
        return direction switch
        {
            NavigationDirection.Up => row > 0 ? index - 1 : -1,
            NavigationDirection.Down => row + 1 < ShortColumnRows + (column < LongColumns ? 1 : 0) ? index + 1 : -1,
            NavigationDirection.Left => SingleBandIndex(column - 1, row),
            NavigationDirection.Right => SingleBandIndex(column + 1, row),
            _ => NavigateBands(direction, index)
        };
    }

    private int NavigateBands(NavigationDirection direction, int index)
    {
        int column = index % BandSize / _rowsPerColumn;
        int row = index % _rowsPerColumn;
        return direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next => index + 1,
            NavigationDirection.Previous => index - 1,
            NavigationDirection.Up => row > 0 ? index - 1 : index - BandSize + _rowsPerColumn - 1,
            NavigationDirection.Down => row < _rowsPerColumn - 1 ? index + 1 : index + BandSize - _rowsPerColumn + 1,
            NavigationDirection.Left when column > 0 => index - _rowsPerColumn,
            NavigationDirection.Right when column + 1 < _columns => index + _rowsPerColumn,
            NavigationDirection.PageUp => Math.Max(0, index - BandSize),
            NavigationDirection.PageDown => Math.Min(Items.Count - 1, index + BandSize),
            _ => -1
        };
    }

    protected override Control? ContainerFromIndex(int index) => _mounted.At(index);
    protected override int IndexFromContainer(Control container) => _mounted.IndexOf(container);

    protected override IEnumerable<Control> GetRealizedContainers()
    {
        // A focused row can stay mounted outside the buffered range. Report by item order for navigation and automation.
        if (_focused is int before && before < _first && _mounted.At(before) is { } earlier) yield return earlier;
        for (int index = _first; index <= _last; index++)
            if (_mounted.At(index) is { } child) yield return child;
        if (_focused is int after && after > _last && _mounted.At(after) is { } later) yield return later;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        if (ItemsControl is MountedListBox owner) _mounted.Reset(owner, null, reserve: 0);
        _first = 0;
        _last = -1;
        _focused = null;
        InvalidateMeasure();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is MountedListBox owner) _mounted.Detach(owner, Children);
        InvalidateMeasure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _viewport = default;
        base.OnDetachedFromVisualTree(e);
    }

    internal void TrimMountedReserve() => _mounted.Trim(0);
}
