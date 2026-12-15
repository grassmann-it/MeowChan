using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace MeowChan.Desktop.Controls;

internal sealed class WorkspaceFocusRing : Border
{
    private IDisposable? _radius;
    private InputElement? _root;

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Visual? target = AdornerLayer.GetAdornedElement(this);
        if (target is Border or TemplatedControl or ContentPresenter)
            _radius = Bind(CornerRadiusProperty, target.GetObservable(CornerRadiusProperty));

        _root = TopLevel.GetTopLevel(this);
        _root?.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _root?.RemoveHandler(PointerPressedEvent, OnPointerPressed);
        _root = null;
        _radius?.Dispose();
        _radius = null;
        base.OnDetachedFromVisualTree(e);
    }

    // Avalonia creates this adorner only for :focus-visible. Clicking the already focused
    // control keeps the existing focus, so there is no LostFocus to remove its ring.
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e) => IsVisible = false;
}
