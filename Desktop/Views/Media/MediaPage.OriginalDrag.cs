using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MediaPage
{
    internal Func<MediaLibraryEntry, PointerPressedEventArgs, Func<bool>, CancellationToken, Task>? DragOriginalAsync { get; set; }
    private sealed record OriginalDragPress(PointerPressedEventArgs Event, Point Position, Control Tile,
        MediaLibraryTileRow Row, object? Rows, long Revision);

    private OriginalDragPress? _originalDragPress;
    private CancellationTokenSource? _originalDragPreparation;

    private void InitializeOriginalDrag()
    {
        _grid.AddHandler(PointerPressedEvent, OnOriginalDragPressed, RoutingStrategies.Tunnel);
        _grid.AddHandler(PointerMovedEvent, OnOriginalDragMoved, RoutingStrategies.Tunnel);
        _grid.AddHandler(PointerReleasedEvent, OnOriginalDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _grid.AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (_originalDragPreparation != null && !ReferenceEquals(e.Pointer.Captured, _grid))
                CancelOriginalDrag();
        });
        _grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            if (_originalDragPreparation != null) e.Handled = true;
            CancelOriginalDrag();
        }, RoutingStrategies.Tunnel);
    }

    private void OnOriginalDragPressed(object? sender, PointerPressedEventArgs e)
    {
        CancelOriginalDrag();
        if (DragOriginalAsync == null || !MatchProjectionReady || e.Pointer.Type != PointerType.Mouse
            || e.KeyModifiers != KeyModifiers.None || e.GetCurrentPoint(_grid).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || e.Source is not Visual source || RowAt(source) is not { } row)
            return;

        // Links, rating buttons and tag chips keep their own gesture.
        foreach (Visual control in source.GetSelfAndVisualAncestors())
        {
            if (control is Button) return;
            if (control is not MediaLibraryTileView tile) continue;
            _originalDragPress = new(e, e.GetPosition(_grid), tile, row, _grid.ItemsSource, _mediaMenuRevision);
            return;
        }
    }

    private void OnOriginalDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left) CancelOriginalDrag();
    }

    private void OnOriginalDragMoved(object? sender, PointerEventArgs e)
    {
        if (_originalDragPreparation != null || _originalDragPress is not { } pressed
            || DragOriginalAsync is not { } drag || e.Pointer != pressed.Event.Pointer)
            return;
        if (!e.GetCurrentPoint(_grid).Properties.IsLeftButtonPressed)
        {
            CancelOriginalDrag();
            return;
        }

        Vector offset = e.GetPosition(_grid) - pressed.Position;
        const double dragThreshold = 6;
        if (Math.Abs(offset.X) < dragThreshold && Math.Abs(offset.Y) < dragThreshold) return;
        _originalDragPress = null;
        bool TileCurrent() => !_lifetime.IsCancellationRequested && MatchProjectionReady && IsEffectivelyVisible
            && pressed.Revision == _mediaMenuRevision && ReferenceEquals(pressed.Rows, _grid.ItemsSource)
            && pressed.Tile.IsAttachedToVisualTree() && pressed.Tile.IsEffectivelyVisible
            && ReferenceEquals(pressed.Row, pressed.Tile.DataContext);
        if (!TileCurrent()) return;

        e.Handled = true;
        var pointer = pressed.Event.Pointer;
        pointer.Capture(_grid);
        OpenActions.Start(async () =>
        {
            using CancellationTokenSource preparation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _originalDragPreparation = preparation;
            try
            {
                await drag(pressed.Row.Entry, pressed.Event,
                    () => TileCurrent() && ReferenceEquals(pointer.Captured, _grid), preparation.Token);
            }
            finally
            {
                _originalDragPreparation = null;
                if (ReferenceEquals(pointer.Captured, _grid)) pointer.Capture(null);
            }
        }, "media.drag.original");
    }

    private void CancelOriginalDrag()
    {
        _originalDragPress = null;
        _originalDragPreparation?.Cancel();
    }
}
