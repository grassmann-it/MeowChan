using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop.MediaActions;

/// <summary>Routes gestures on a hover picture back to the control that supplied that picture.</summary>
internal sealed class MediaHoverInput
{
    private readonly Control _preview;
    private readonly Func<Control?> _target;
    private readonly Action _dismiss;
    private long _until;

    internal MediaHoverInput(Control preview, Func<Control?> target, Action dismiss)
    {
        _preview = preview;
        _target = target;
        _dismiss = dismiss;
        preview.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        preview.DoubleTapped += OnDoubleTapped;
        preview.PointerExited += (_, _) => AllowPointerTransfer();
    }

    internal void AllowPointerTransfer() => _until = Environment.TickCount64 + 250;

    internal bool PointerOverOrTransferring => _preview.IsEffectivelyVisible
        && (_preview.IsPointerOver || Environment.TickCount64 <= _until);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ContextClick.IsPress(e, _preview) || _target() is not { } target) return;
        e.Handled = true;
        _dismiss();
        target.RaiseEvent(new ContextRequestedEventArgs(e) { RoutedEvent = InputElement.ContextRequestedEvent });
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_target() is not { } target || TopLevel.GetTopLevel(target) is not { } root) return;
        e.Handled = true;
        _dismiss();
        // Owners of a thumbnail route activation by the visual source. Keep its exact source
        // and use its centre as the hit position for surfaces with a custom hit test.
        var position = target.TranslatePoint(new(target.Bounds.Width / 2, target.Bounds.Height / 2), root) ?? default;
        target.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
            new PointerEventArgs(InputElement.PointerReleasedEvent, target, e.Pointer, root, position, 0,
                PointerPointProperties.None, KeyModifiers.None)));
    }
}
