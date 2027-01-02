using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>Delivers input through the arranged headless window or popup. Pointer coordinates are local to the target control.</summary>
internal static class ContextGestures
{
    // On Windows a video can put the gallery's controls and keyboard focus in
    // a separate native window. A dialog or an unrelated popup is never a target.
    internal static Window? FocusedGalleryWindow(Window host, GalleryViewer viewer)
    {
        if (!ReferenceEquals(TopLevel.GetTopLevel(viewer), host) || !viewer.IsEffectivelyVisible
            || host.OwnedWindows.Any(w => w.IsVisible && w.IsActive && !viewer.OwnsOverlayWindow(w))) return null;
        foreach (Window overlay in host.OwnedWindows)
        {
            if (overlay.IsActive && overlay.IsEnabled && overlay.IsVisible && viewer.OwnsOverlayWindow(overlay)
                && overlay.FocusManager?.GetFocusedElement() is Visual focused
                && focused.GetSelfAndVisualAncestors().OfType<NativeVideoOverlayRoot>().Any())
                return overlay;
        }
        return host.IsActive && host.IsEnabled && viewer.IsKeyboardFocusWithin ? host : null;
    }

    internal static void PressGalleryEscape(Window host, Window input)
    {
        input.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        // The key press may retire the overlay before key release.
        Window release = input.IsVisible && input.IsActive ? input : host;
        release.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
    }

    internal static void RightClick(Control target, Point? point = null, RawInputModifiers modifiers = RawInputModifiers.None) =>
        Click(target, MouseButton.Right, point, modifiers);

    internal static void MiddleClick(Control target, Point? point = null, RawInputModifiers modifiers = RawInputModifiers.None) =>
        Click(target, MouseButton.Middle, point, modifiers);

    internal static void ControlClick(Control target, Point? point = null) =>
        Click(target, MouseButton.Left, point, RawInputModifiers.Control);

    internal static void DoubleClick(Control target, Point? point = null, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var (root, position) = Locate(target, point);
        // Send the pair together so Avalonia can recognize the double tap from the raw clicks.
        ClickAt(root, position, MouseButton.Left, modifiers);
        ClickAt(root, position, MouseButton.Left, modifiers);
        Settle(root);
    }

    internal static void MenuKey(Control target) => KeyStroke(target, Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None);

    internal static void ShiftF10(Control target) => KeyStroke(target, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);

    internal static async Task<string> TraceCenterClickAsync(TopLevel root, Control target, MouseButton button,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Point position = default;
        string route = string.Empty;
        await AtRenderedCenterAsync(root, target, hover: false, point =>
        {
            position = point;
            route = TracePointer(root, () => ClickAt(root, point, button, modifiers));
        });
        Settle(root);
        return $"point={position}, {route}";
    }

    // Adaptive stage controls can move when the pointer first enters the panel.
    // Allow hover layout to finish, then deliver exactly one click to the verified button.
    internal static async Task ClickStageButtonAsync(TopLevel root, Button target)
    {
        Point position = default;
        int clicks = 0;
        void Count(object? sender, RoutedEventArgs args) => clicks++;
        target.AddHandler(Button.ClickEvent, Count, handledEventsToo: true);
        string route = string.Empty;
        try
        {
            await AtRenderedCenterAsync(root, target, hover: true, point =>
            {
                position = point;
                route = TracePointer(root, () =>
                {
                    root.MouseDown(point, MouseButton.Left);
                    try
                    {
                        // Capture alone can send both events to a button that
                        // has moved. Check the pressed frame at the same pixel.
                        if (target.ClickMode == ClickMode.Release)
                        {
                            CommitRender(root);
                            Assert.True(target.IsPressed, $"{DescribeVisual(target)} lost its press at {point}.");
                            Assert.Contains(target, Assert.IsAssignableFrom<Visual>(root.InputHitTest(point))
                                .GetSelfAndVisualAncestors());
                        }
                    }
                    finally { root.MouseUp(point, MouseButton.Left); }
                });
            });
            Settle(root);
        }
        finally { target.RemoveHandler(Button.ClickEvent, Count); }
        Assert.True(clicks == 1, $"{DescribeVisual(target)} at {position} received {clicks} clicks, {route}");
    }

    private static Task AtRenderedCenterAsync(TopLevel root, Control target, bool hover, Action<Point> click)
    {
        Point? position = null;
        return BooruTestSupport.WaitAsync(() =>
        {
            Settle(root);
            CommitRender(root);
            if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0
                || target.TranslatePoint(new Rect(target.Bounds.Size).Center, root) is not { } center
                || (hover && (!target.IsEffectivelyEnabled || !PopupContentAssertions.VisibleBounds(target, root).Contains(center)))
                || !new Rect(root.ClientSize).Contains(center)
                || root.InputHitTest(center) is not Visual hit || !hit.GetSelfAndVisualAncestors().Contains(target))
                return false;
            bool moved = position != center;
            position = center;
            if (hover && (moved || !target.IsPointerOver))
            {
                root.MouseMove(center);
                return false;
            }
            // An await after the hit test can let a newly measured info section
            // replace the stage bar at this point. Deliver exactly once in this turn.
            click(center);
            return true;
        }, $"the rendered center of {DescribeVisual(target)} to receive input");
    }

    internal static string TracePointer(TopLevel root, Action gesture)
    {
        string pressed = "none", released = "none";
        void OnPressed(object? sender, PointerPressedEventArgs e) => pressed = VisualPath(e.Source as Visual);
        void OnReleased(object? sender, PointerReleasedEventArgs e) => released = VisualPath(e.Source as Visual);
        root.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        try { gesture(); }
        finally
        {
            root.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
            root.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
        }
        return $"pressed={pressed}, released={released}";
    }

    internal static void Click(Control target, MouseButton button = MouseButton.Left, Point? point = null,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var (root, position) = Locate(target, point);
        ClickAt(root, position, button, modifiers);
        Settle(root);
    }

    // Keep press and release available separately for gestures that cross rows or open a popup on press.
    internal static void Press(Control target, MouseButton button, Point? point = null, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var (root, position) = Locate(target, point);
        root.MouseDown(position, button, modifiers);
        Settle(root);
    }

    internal static void Release(Control target, MouseButton button, Point? point = null, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var (root, position) = Locate(target, point);
        root.MouseUp(position, button, modifiers);
        Settle(root);
    }

    internal static Point MenuItemPointer(MenuItem item, TopLevel root)
    {
        TopLevel itemRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(item));
        Assert.Same(root, itemRoot);
        ScrollViewer? scroller = item.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        ScrollContentPresenter? viewport = item.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault();
        Rect visible = default;
        Rect itemBounds = default;
        Rect clipBounds = default;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            Vector? offsetBefore = scroller?.Offset;
            Rect viewportBefore = viewport?.Bounds ?? default;
            item.BringIntoView();
            Settle(root);
            CommitRender(root);
            scroller ??= item.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
            viewport ??= item.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault();
            itemBounds = BoundsIn(item, root);
            clipBounds = ClipBounds(item, root);
            visible = PopupContentAssertions.VisibleBounds(item, root);
            bool full = itemBounds.Width > 0 && itemBounds.Height > 0
                && clipBounds.Width > 0 && clipBounds.Height > 0
                && visible.Width >= Math.Min(itemBounds.Width, clipBounds.Width) - 0.5
                && visible.Height >= Math.Min(itemBounds.Height, clipBounds.Height) - 0.5;
            bool settled = scroller?.Offset == offsetBefore && (viewport?.Bounds ?? default) == viewportBefore;
            if (full && settled) break;
        }

        string label = DescribeVisual(item);
        string context = $"root={root.GetType().Name}({root.ClientSize}), offset={scroller?.Offset}, "
            + $"viewport={(viewport is null ? "none" : BoundsIn(viewport, root).ToString())}, "
            + $"itemBounds={itemBounds}, clipBounds={clipBounds}, visible={visible}";
        Assert.True(item.IsEffectivelyVisible, $"The menu item {label} is not effectively visible ({context}).");
        Assert.True(visible.Width > 0 && visible.Height > 0, $"The menu item {label} has no visible hit area ({context}).");
        double expectedHeight = Math.Min(itemBounds.Height, clipBounds.Height);
        Assert.True(visible.Height >= expectedHeight - 0.5,
            $"The menu item {label} is only partially scrolled into view (visible height {visible.Height:0.##} < expected {expectedHeight:0.##}; {context}).");

        Point point = visible.Center;
        Visual? hit = root.InputHitTest(point) as Visual;
        Assert.True(hit is not null && hit.GetSelfAndVisualAncestors().Contains(item),
            $"The menu item {label} at {point} was not hit-tested (hit {VisualPath(hit)}; {context}).");
        return point;
    }

    internal static void ClickMenuItem(MenuItem item, TopLevel root, bool moveFirst = false)
    {
        Point point = MenuItemPointer(item, root);
        bool pressedSeen = false;
        bool releasedSeen = false;
        bool pressedOnItem = false;
        bool releasedOnItem = false;
        string? pressedPath = null;
        string? releasedPath = null;
        EventHandler<PointerPressedEventArgs> onPressed = (_, e) =>
        {
            if (pressedSeen) return;
            pressedSeen = true;
            Visual? source = e.Source as Visual;
            pressedOnItem = source is not null && source.GetSelfAndVisualAncestors().Contains(item);
            if (!pressedOnItem) pressedPath = VisualPath(source);
        };
        EventHandler<PointerReleasedEventArgs> onReleased = (_, e) =>
        {
            if (releasedSeen) return;
            releasedSeen = true;
            Visual? source = e.Source as Visual;
            releasedOnItem = source is not null && source.GetSelfAndVisualAncestors().Contains(item);
            if (!releasedOnItem) releasedPath = VisualPath(source);
        };
        // An overlay or popup can route through its owner instead of the input top level.
        const RoutingStrategies route = RoutingStrategies.Tunnel | RoutingStrategies.Bubble;
        item.AddHandler(InputElement.PointerPressedEvent, onPressed, route, handledEventsToo: true);
        item.AddHandler(InputElement.PointerReleasedEvent, onReleased, route, handledEventsToo: true);
        try
        {
            if (moveFirst) root.MouseMove(point);
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
        }
        finally
        {
            item.RemoveHandler(InputElement.PointerPressedEvent, onPressed);
            item.RemoveHandler(InputElement.PointerReleasedEvent, onReleased);
        }
        BooruComponentDispatcher.DrainJobs();
        string label = DescribeVisual(item);
        Assert.True(pressedOnItem,
            $"PointerPressed at {point} did not reach menu item {label} (source {pressedPath ?? "none"}).");
        Assert.True(releasedOnItem,
            $"PointerReleased at {point} did not reach menu item {label} (source {releasedPath ?? "none"}).");
    }

    private static void ClickAt(TopLevel root, Point position, MouseButton button, RawInputModifiers modifiers)
    {
        root.MouseDown(position, button, modifiers);
        root.MouseUp(position, button, modifiers);
    }

    internal static void KeyStroke(Control target, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        TopLevel root = Arrange(target);
        if (!ReferenceEquals(root.FocusManager?.GetFocusedElement(), target)) Assert.True(target.Focus());
        Assert.Same(target, root.FocusManager?.GetFocusedElement());
        root.KeyPress(key, modifiers, physicalKey, null);
        root.KeyRelease(key, modifiers, physicalKey, null);
        Settle(root);
    }

    private static (TopLevel Root, Point Position) Locate(Control target, Point? point)
    {
        TopLevel root = Arrange(target);
        Rect bounds = new(target.Bounds.Size);
        Assert.True(bounds.Width > 0 && bounds.Height > 0, "The gesture target needs arranged bounds.");
        Point local = point ?? bounds.Center;
        Assert.True(bounds.Contains(local), $"The gesture point {local} is outside the target bounds {bounds}.");
        Point position = Assert.IsType<Point>(target.TranslatePoint(local, root));
        Assert.True(new Rect(root.ClientSize).Contains(position), $"The gesture point {position} is outside the window or popup.");
        return (root, position);
    }

    private static TopLevel Arrange(Control target)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(target));
        Settle(root);
        Assert.True(target.IsEffectivelyVisible, "The gesture target needs to be visible.");
        return root;
    }

    internal static void Settle(TopLevel root)
    {
        BooruComponentDispatcher.DrainJobs();
        root.UpdateLayout();
        BooruComponentDispatcher.DrainJobs();
        root.UpdateLayout();
    }

    internal static void CommitRender(TopLevel root)
    {
        // InputHitTest reads the compositor frame, including the menu's arranged scroll offset.
        BooruComponentDispatcher.DrainJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        BooruComponentDispatcher.DrainJobs();
        if (!root.IsMeasureValid || !root.IsArrangeValid)
        {
            Settle(root);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            BooruComponentDispatcher.DrainJobs();
        }
        // A single tick only schedules the frame. Wait until the compositor has rendered a batch that includes everything above.
        if (ElementComposition.GetElementVisual(root)?.Compositor is { } compositor)
        {
            Task rendered = compositor.RequestCompositionBatchCommitAsync().Rendered;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            while (!rendered.IsCompleted)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Timed out waiting for the compositor to render the committed frame.");
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                BooruComponentDispatcher.DrainJobs();
                Thread.Sleep(1);
            }
        }
    }

    private static Rect BoundsIn(Visual visual, TopLevel root) =>
        visual.TranslatePoint(default, root) is { } origin ? new Rect(origin, visual.Bounds.Size) : default;

    private static Rect ClipBounds(Visual visual, TopLevel root)
    {
        Rect bounds = new(root.ClientSize);
        foreach (Visual ancestor in visual.GetVisualAncestors())
        {
            if ((ancestor.ClipToBounds || ancestor is ScrollContentPresenter) && ancestor.TranslatePoint(default, root) is { } clip)
                bounds = bounds.Intersect(new Rect(clip, ancestor.Bounds.Size));
        }
        return bounds;
    }

    private static string DescribeVisual(Visual visual)
    {
        string type = visual.GetType().Name;
        string? id = visual.Name ?? AutomationProperties.GetAutomationId(visual);
        string? header = visual is MenuItem { Header: { } h } ? h.ToString() : null;
        return (id, header) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{type}[{id}: {header}]",
            ({ Length: > 0 }, _) => $"{type}[{id}]",
            (_, { Length: > 0 }) => $"{type}[{header}]",
            _ => type
        };
    }

    private static string VisualPath(Visual? visual) => visual is null
        ? "null"
        : string.Join(" <- ", visual.GetSelfAndVisualAncestors().Take(8).Select(DescribeVisual));
}
