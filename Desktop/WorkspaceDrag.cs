using System;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Data;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Xaml.Interactions.DragAndDrop;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

/// <summary>Same-window drags never advertise app identities or paths to the OS. Only a left release commits;
/// capture loss, Escape, detaching or deactivating the window cancel even over a valid target.</summary>
internal static class WorkspaceDrag
{
    private const string Format = "MeowChan.Workspace";
    private const string Highlight = "workspace-drop-target";
    private static readonly ConditionalWeakTable<Control, Func<object, Visual, Drop?>> Targets = new();

    internal sealed record Offer(object Value, Func<bool> Current, Action<bool>? State = null,
        Func<Visual, Point, Drop?>? ResolveDrop = null, Action? Reject = null);
    internal sealed record Drop(Control Highlight, Action Commit, bool Dim = true);

    internal static void Target(Control control, Func<object, Visual, Drop?> resolve) => Targets.Add(control, resolve);

    internal static Action Source(Control control, Func<PointerPressedEventArgs, Visual, Offer?> resolve)
    {
        (IPointer Pointer, Point Start, Offer Offer)? pending = null;
        TopLevel? inputRoot = null;
        InputElement? route = null;
        Window? window = null;
        Control? highlighted = null;
        IDisposable? highlightOpacity = null;
        bool active = false;
        ManagedDragDropService drag = ManagedDragDropService.Instance;

        void Paint(Drop? drop)
        {
            Control? next = drop?.Highlight;
            if (ReferenceEquals(next, highlighted)) return;
            highlightOpacity?.Dispose();
            highlightOpacity = null;
            highlighted?.Classes.Remove(Highlight);
            highlighted = next;
            highlighted?.Classes.Add(Highlight);
            if (drop is { Dim: true })
                highlightOpacity = drop.Highlight.SetValue(Visual.OpacityProperty, 0.65, BindingPriority.StyleTrigger);
        }

        void Finish()
        {
            var previous = pending;
            pending = null;
            if (window is { } owner) owner.Deactivated -= Cancel;
            if (route is { } root)
            {
                root.RemoveHandler(InputElement.PointerMovedEvent, Move);
                root.RemoveHandler(InputElement.PointerReleasedEvent, Release);
                root.RemoveHandler(InputElement.KeyDownEvent, KeyDown);
            }
            inputRoot = null;
            route = null;
            window = null;
            if (!active) return;
            active = false;
            Paint(null);
            drag.End();
            previous?.Offer.State?.Invoke(false);
            if (previous is { } press && ReferenceEquals(press.Pointer.Captured, control)) press.Pointer.Capture(null);
        }

        Drop? Find(Point point)
        {
            if (window is not { IsActive: true } || inputRoot is not { } root || pending is not { } press || !press.Offer.Current()
                || !new Rect(root.Bounds.Size).Contains(point)) return null;
            if (press.Offer.ResolveDrop is { } resolveDrop) return resolveDrop(root, point);
            if (root.InputHitTest(point) is not Visual hit) return null;
            foreach (var ancestor in hit.GetSelfAndVisualAncestors())
                if (ancestor is Control target && target.IsEffectivelyEnabled && Targets.TryGetValue(target, out var resolveTarget)
                    && resolveTarget(press.Offer.Value, hit) is { } result) return result;
            return null;
        }

        void Cancel(object? sender, EventArgs e) => Finish();
        void KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (active) e.Handled = true;
            Finish();
        }

        void Move(object? sender, PointerEventArgs e)
        {
            if (pending is not { } press || e.Pointer != press.Pointer || inputRoot is not { } root) return;
            if (!e.GetCurrentPoint(root).Properties.IsLeftButtonPressed || !press.Offer.Current()) { Finish(); return; }
            Point point = e.GetPosition(root);
            if (!active)
            {
                Vector distance = point - press.Start;
                if (distance.Length < WorkspaceMetrics.DragStartDistance) return;
                if (drag.IsDragging) { Finish(); return; }
                if (press.Offer.Reject is { } reject)
                {
                    Finish();
                    reject();
                    e.Handled = true;
                    return;
                }
                press.Pointer.Capture(control);
                active = true;
                drag.Begin(root, press.Offer.Value, Format, DragDropEffects.Move, point);
                press.Offer.State?.Invoke(true);
            }
            e.Handled = true;
            drag.Move(point);
            Paint(Find(point));
        }

        void Release(object? sender, PointerReleasedEventArgs e)
        {
            if (pending is not { } press || e.Pointer != press.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            Drop? drop = null;
            if (active && inputRoot is { } root)
            {
                e.Handled = true;
                drop = Find(e.GetPosition(root));
            }
            Finish();
            // Do not open a dialog or change a virtualized list inside the pointer delivery.
            if (drop != null) Dispatcher.UIThread.Post(() => { if (press.Offer.Current()) drop.Commit(); });
        }

        control.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (active) return;
            Finish();
            if (drag.IsDragging || e.Pointer.Type != PointerType.Mouse || TopLevel.GetTopLevel(control) is not { } root
                || MenuLayout.HostTopLevel(control) is not Window { IsActive: true } owner
                || e.GetCurrentPoint(control).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
                || e.Source is not Visual hit || resolve(e, hit) is not { } offer) return;
            pending = (e.Pointer, e.GetPosition(root), offer);
            inputRoot = root;
            window = owner;
            owner.Deactivated += Cancel;
            // Flyout input can bypass the visual root, even for an in-window overlay.
            // Track the pressed button on that route and keep hit-testing in root coordinates.
            route = control is Button && (root is PopupRoot || control.FindAncestorOfType<OverlayPopupHost>() != null)
                ? control : root;
            route.AddHandler(InputElement.PointerMovedEvent, Move, RoutingStrategies.Tunnel, handledEventsToo: true);
            route.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel, handledEventsToo: true);
            route.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }, RoutingStrategies.Tunnel);
        control.AddHandler(InputElement.PointerCaptureLostEvent, (_, e) =>
        {
            if (active && pending is { } press && e.Pointer == press.Pointer && !ReferenceEquals(e.Pointer.Captured, control)) Finish();
        });
        control.DetachedFromVisualTree += Cancel;
        return Finish;
    }

    internal static T? Part<T>(Visual? hit, Control root) where T : Control
    {
        for (Visual? part = hit; part != null && !ReferenceEquals(part, root); part = part.GetVisualParent())
            if (part is T requested) return requested;
        return null;
    }
}
