using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly record struct MediaIdentity(ResourceId? Thread, string Directory, string Asset);
    private sealed record MediaPosition(MediaIdentity[] Order, int Index, double Offset, MediaIdentity[] Selection, bool FocusSelection = false);

    private sealed class MediaOrder : IReadOnlyList<ArchiveAssetRow>, IList
    {
        private readonly ArchiveAssetRow[] _rows;
        private readonly Dictionary<ArchiveAssetRow, int> _rowIndices;
        private readonly Dictionary<MediaIdentity, int> _identityIndices;
        internal static readonly MediaOrder Empty = new([], null, new Dictionary<MediaAssetSnapshot, string>());

        internal MediaOrder(ArchiveAssetRow[] rows, ResourceId? thread, IReadOnlyDictionary<MediaAssetSnapshot, string> directories)
        {
            _rows = rows;
            Order = new MediaIdentity[rows.Length];
            _rowIndices = new(rows.Length, ReferenceEqualityComparer.Instance);
            _identityIndices = new(rows.Length);
            for (int i = 0; i < rows.Length; i++)
            {
                Order[i] = new(thread, directories[rows[i].Manifest], rows[i].Asset.AssetId);
                _identityIndices.TryAdd(Order[i], i);
                _rowIndices.TryAdd(rows[i], i);
            }
        }

        internal MediaIdentity[] Order { get; }
        internal int IndexOf(ArchiveAssetRow row) => _rowIndices.GetValueOrDefault(row, -1);
        internal int IndexOf(MediaIdentity key) => _identityIndices.GetValueOrDefault(key, -1);
        public int Count => _rows.Length;
        public ArchiveAssetRow this[int index] => _rows[index];
        public IEnumerator<ArchiveAssetRow> GetEnumerator() => ((IEnumerable<ArchiveAssetRow>)_rows).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _rows.GetEnumerator();
        object? IList.this[int index] { get => _rows[index]; set => throw new NotSupportedException(); }
        int IList.IndexOf(object? item) => item is ArchiveAssetRow row ? IndexOf(row) : -1;
        bool IList.Contains(object? item) => ((IList)this).IndexOf(item) >= 0;
        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => true;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        void ICollection.CopyTo(Array array, int index) => _rows.CopyTo(array, index);
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
    }

    private sealed record MediaAnchorTransition(MediaIdentity[] Previous, int[] Successors);
    private MediaOrder CurrentMediaOrder => _shownMedia as MediaOrder ?? MediaOrder.Empty;
    private IReadOnlyList<ArchiveAssetRow> _shownMedia = Array.Empty<ArchiveAssetRow>();
    private ResourceId? _shownMediaThread;
    private MediaPosition? _retainedMediaPosition;
    private int _mediaPositionRequest;
    private bool _rebindingMedia;
    private bool _mediaProjectionPending;
    private bool _applyingMediaRestore;
    private HashSet<MediaIdentity> _pendingMediaSelection = new();
    private int _pendingMediaSelectionRequest;

    // DataGrid can publish its initial SelectedItem event after applying its template.
    // An echo of this request's own selection must not cancel the deferred scroll.
    private bool IsPendingMediaSelectionEcho(object? sender)
    {
        if (_pendingMediaSelectionRequest != _mediaPositionRequest) return false;
        System.Collections.IList? selected = sender is DataGrid ? ArchiveMediaGrid.SelectedItems : ArchiveMediaTiles.SelectedItems;
        HashSet<MediaIdentity> keys = MediaSelectionKeys(selected).ToHashSet();
        return keys.SetEquals(_pendingMediaSelection);
    }

    private IEnumerable<MediaIdentity> MediaSelectionKeys(IList? items)
    {
        if (items == null) yield break;
        MediaOrder order = CurrentMediaOrder;
        foreach (ArchiveAssetRow row in items.OfType<ArchiveAssetRow>())
            if (order.IndexOf(row) is >= 0 and var index) yield return order.Order[index];
    }

    private void InitializeMediaPositionInput()
    {
        foreach (Control control in new Control[] { ArchiveMediaTiles, ArchiveMediaGrid })
        {
            control.AddHandler(InputElement.PointerWheelChangedEvent, OnMediaPositionInput, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(InputElement.PointerPressedEvent, OnMediaPositionInput, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(InputElement.PointerReleasedEvent, OnMediaPositionInput, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(InputElement.KeyDownEvent, OnMediaPositionInput, RoutingStrategies.Tunnel, handledEventsToo: true);
            control.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) ++_mediaPositionRequest;
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        InitializeMediaTileSize(); // the tile list's own size input and panel (ArchivePage.TileSize.cs), set up with the list's other input
    }

    private void OnMediaPositionInput(object? sender, RoutedEventArgs e)
    {
        ++_mediaPositionRequest;
    }

    private static string CanonicalMediaDirectory(string path)
    {
        string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory;
    }

    private MediaTilePanel? TilePanel() => ArchiveMediaTiles
        .GetVisualDescendants().OfType<MediaTilePanel>().FirstOrDefault();

    private static double MediaHeaderHeight(DataGrid grid)
    {
        DataGridRowsPresenter? rows = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (rows?.TranslatePoint(default, grid) is { } origin) return origin.Y;
        return grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Select(header => (header.TranslatePoint(default, grid)?.Y ?? 0) + header.Bounds.Height)
            .DefaultIfEmpty(0).Max();
    }

    private MediaPosition? CaptureMediaPosition(bool compact = false)
    {
        if (_shownMedia.Count == 0)
            return _retainedMediaPosition?.Order.FirstOrDefault().Thread == _selectedThread ? _retainedMediaPosition : null;
        if (_shownMediaThread != _selectedThread) return null;
        MediaOrder order = CurrentMediaOrder;
        if (order.Count == 0) return null;
        int index = 0;
        double offset = 0;
        if (_mediaTiles && TilePanel()?.CaptureAnchor() is { } tile)
        {
            index = Math.Clamp(tile.Index, 0, _shownMedia.Count - 1);
            offset = -tile.Offset;
        }
        else if (!_mediaTiles)
        {
            DataGrid grid = ArchiveMediaGrid;
            double header = MediaHeaderHeight(grid);
            var firstVisible = grid.GetVisualDescendants().OfType<DataGridRow>()
                .Where(row => row.IsVisible && row.DataContext is ArchiveAssetRow)
                .Select(row => (Row: row, Point: row.TranslatePoint(default, grid)))
                .Where(row => row.Point.HasValue && row.Point.Value.Y + row.Row.Bounds.Height > header)
                .OrderBy(row => row.Point!.Value.Y).FirstOrDefault();
            if (firstVisible.Row?.DataContext is ArchiveAssetRow asset)
            {
                index = Math.Max(0, order.IndexOf(asset));
                offset = Math.Max(0, header - firstVisible.Point!.Value.Y);
            }
        }
        MediaIdentity[] selection = MediaSelectionKeys(_mediaTiles ? ArchiveMediaTiles.SelectedItems : ArchiveMediaGrid.SelectedItems).ToArray();
        if (!compact) return new MediaPosition(order.Order, index, offset, selection);
        int first = Math.Max(0, index - 16);
        int end = Math.Min(order.Count, index + 17);
        return new MediaPosition(order.Order[first..end], index - first, offset, selection);
    }

    private void RestoreMediaPosition(MediaPosition? position, MediaAnchorTransition? transition = null)
    {
        int request = ++_mediaPositionRequest;
        if (position == null || position.Order.FirstOrDefault().Thread != _selectedThread) return;
        if (_mediaViewRequested != _mediaViewPublished && !ReferenceEquals(_mediaViewPublished?.Rows, _assets))
        {
            _retainedMediaPosition = position;
            return;
        }
        MediaOrder order = CurrentMediaOrder;
        if (order.Count == 0) return;
        int target = -1;
        if (ReferenceEquals(position.Order, order.Order)) target = position.Index;
        else if (ReferenceEquals(position.Order, transition?.Previous)) target = transition!.Successors[position.Index];
        else
            for (int old = position.Index; old < position.Order.Length && target < 0; old++)
                target = order.IndexOf(position.Order[old]);
        double retainedOffset = target >= 0 ? position.Offset : 0;
        target = Math.Clamp(target, 0, _shownMedia.Count - 1);
        // Every selected file that is still shown stays selected (found by its bytes' identity); the others drop out.
        int[] selected = position.Selection.Select(order.IndexOf).Where(index => index >= 0).Distinct().Order().ToArray();
        _pendingMediaSelection = selected.Select(index => order.Order[index]).ToHashSet();
        _pendingMediaSelectionRequest = request;
        // The list that is not shown keeps no selection of its own: a switch between list and tiles restores it from here.
        bool rebinding = _rebindingMedia;
        _rebindingMedia = true;
        try
        {
            ArchiveMediaTiles.Selection.Clear();
            ArchiveMediaGrid.SelectedItems.Clear();
            if (_mediaTiles)
            {
                for (int i = 0; i < selected.Length; i++)
                {
                    int start = selected[i];
                    while (i + 1 < selected.Length && selected[i + 1] == selected[i] + 1) i++;
                    ArchiveMediaTiles.Selection.SelectRange(start, selected[i]);
                }
            }
            else if (selected.Length == order.Count) ArchiveMediaGrid.SelectAll();
            else foreach (int index in selected) ArchiveMediaGrid.SelectedItems.Add(order[index]);
        }
        finally { _rebindingMedia = rebinding; }
        if (position.FocusSelection && ArchiveMediaTab.IsSelected && !_obscuredByGallery)
            FocusSelectedMedia();
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || request != _mediaPositionRequest || _shownMedia.Count == 0) return;
            using var measurement = PerformanceDiagnostics.Measure("archive.media.restore-position", request: request);
            _applyingMediaRestore = true;
            try
            {
                if (_mediaTiles) TilePanel()?.RestoreAnchor(target, -Math.Min(retainedOffset, (TilePanel()?.ItemHeight ?? MediaTilePanel.CellHeight) - 1));
                else
                {
                    DataGrid grid = ArchiveMediaGrid;
                    grid.ScrollIntoView(_shownMedia[target], null);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_ended || request != _mediaPositionRequest) return;
                        using var insetMeasurement = PerformanceDiagnostics.Measure("archive.media.restore-inset", request: request);
                        _applyingMediaRestore = true;
                        try
                        {
                            DataGridRow? row = grid.GetVisualDescendants().OfType<DataGridRow>()
                                .FirstOrDefault(row => ReferenceEquals(row.DataContext, _shownMedia[target]));
                            ScrollBar? scroll = grid.GetVisualDescendants().OfType<ScrollBar>()
                                .FirstOrDefault(scroll => scroll.Name == "PART_VerticalScrollbar");
                            if (row?.TranslatePoint(default, grid) is not { } point || scroll == null) return;
                            double delta = point.Y - MediaHeaderHeight(grid) + Math.Min(retainedOffset, Math.Max(0, row.Bounds.Height - 1));
                            // DataGrid owns a pixel scrollbar rather than a ScrollViewer.
                            // Public PageUp/Down forwards Scroll to its native row presenter;
                            // a temporary page size lets that presenter apply the exact delta.
                            double page = scroll.LargeChange;
                            try
                            {
                                scroll.SetCurrentValue(ScrollBar.LargeChangeProperty, Math.Abs(delta));
                                if (delta > 0) scroll.PageDown(); else if (delta < 0) scroll.PageUp();
                            }
                            finally { scroll.SetCurrentValue(ScrollBar.LargeChangeProperty, page); }
                        }
                        finally { _applyingMediaRestore = false; }
                    }, DispatcherPriority.Loaded);
                }
            }
            finally { _applyingMediaRestore = false; }
        }, DispatcherPriority.Loaded);
    }
}
