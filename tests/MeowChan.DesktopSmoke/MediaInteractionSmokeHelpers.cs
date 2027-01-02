using Avalonia.Input;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using MeowChan.Desktop;

namespace MeowChan.DesktopSmoke;

/// <summary>Geometry and decoder observations only; never fabricates input or playback state.</summary>
internal static class MediaInteractionSmokeHelpers
{
    internal static ToggleButton? PlaybackChoice(GalleryViewer viewer, GalleryPlaybackMode mode) =>
        viewer.GalleryView.EditorOf("gallery.view.mode." + mode) as ToggleButton;

    internal static bool PlaybackChoicesVisible(GalleryViewer viewer)
    {
        ToggleButton? manual = PlaybackChoice(viewer, GalleryPlaybackMode.Manual);
        ToggleButton? slideshow = PlaybackChoice(viewer, GalleryPlaybackMode.Slideshow);
        return viewer.IsLayoutMenuOpen && manual is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 }
            && slideshow is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 }
            && manual.IsChecked.HasValue && slideshow.IsChecked == !manual.IsChecked
            && manual.IsAttachedToVisualTree() && slideshow.IsAttachedToVisualTree()
            && ReferenceEquals(TopLevel.GetTopLevel(manual), TopLevel.GetTopLevel(slideshow))
            && (TopLevel.GetTopLevel(manual) is PopupRoot || manual.FindAncestorOfType<OverlayPopupHost>() != null);
    }

    internal static bool EdgeHintVisible(Button target) => target.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
        .Any(path => path.IsEffectivelyVisible && path.Opacity > .01);

    internal static void RequireBorderlessEdgeTarget(Button target)
    {
        target.ApplyTemplate();
        if (target.BorderThickness != new Thickness(0)
            || target.Background is not ISolidColorBrush background || background.Color.A != 0
            || target.GetVisualDescendants().OfType<Border>().Any(border => border.BorderThickness != new Thickness(0)
                || border.Background is ISolidColorBrush fill && fill.Color.A != 0))
            throw new InvalidOperationException("Edge hint has a persistent box/fill/border: " + target.Name);
    }

    internal static Rect ScreenBoundsIn(Control target, Control owner)
    {
        if (!target.IsAttachedToVisualTree() || !owner.IsAttachedToVisualTree())
            throw new InvalidOperationException("Edge geometry requires two attached visual trees.");
        // Ownership is not visual ancestry. Native video chrome lives in a separate
        // window; TranslatePoint returns null across those roots. Convert both
        // corners through screen pixels so root scaling is respected as well.
        Point first = owner.PointToClient(target.PointToScreen(default));
        Point last = owner.PointToClient(target.PointToScreen(new Point(target.Bounds.Width, target.Bounds.Height)));
        return new Rect(first, last);
    }

    internal static void RequireEdgeTargetWithinViewer(Control target, Control viewer)
    {
        Rect mapped = ScreenBoundsIn(target, viewer);
        bool withinViewer = mapped.Left >= 0 && mapped.Top >= 0
            && mapped.Right <= viewer.Bounds.Width + 1 && mapped.Bottom <= viewer.Bounds.Height + 1;
        Control? host = target.Parent as Control;
        Rect? local = host == null ? null : ScreenBoundsIn(target, host);
        bool withinHost = local is { } bounds && bounds.Left >= 0 && bounds.Top >= 0
            && bounds.Right <= host!.Bounds.Width + 1 && bounds.Bottom <= host.Bounds.Height + 1;
        Console.WriteLine("SMOKE edge bounds: " + System.Text.Json.JsonSerializer.Serialize(new
        {
            target.Name, mapped = mapped.ToString(), viewer = viewer.Bounds.ToString(),
            host = host?.GetType().Name, hostBounds = host?.Bounds.ToString(), local = local?.ToString(),
            separateRoots = !ReferenceEquals(TopLevel.GetTopLevel(target), TopLevel.GetTopLevel(viewer)),
            withinViewer, withinHost
        }));
        if (!withinViewer || !withinHost)
            throw new InvalidOperationException("Edge indicator is clipped outside the usable gallery/host: " + target.Name);
    }

    internal static bool IsPointerTargetReady(Control target, bool requireEnabled = true)
    {
        try
        {
            if (!IsNativeGeometryReady(target, requireEnabled) || TopLevel.GetTopLevel(target) is not { } root) return false;
            PixelPoint pixel = target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
            return root.InputHitTest(root.PointToClient(pixel)) is Visual hit
                && hit.GetSelfAndVisualAncestors().Contains(target);
        }
        catch (ArgumentException)
        {
            // A popup/control transfer can invalidate the target between the geometry
            // probe and the cross-root hit test. Let the caller reacquire the current
            // instance; never turn that transient native-root race into a smoke failure.
            return false;
        }
    }

    /// <summary>Checks the current native popup-root geometry without trusting a stale cross-root hit-test cache.</summary>
    internal static bool IsNativeGeometryReady(Control target, bool requireEnabled = true)
    {
        if (!target.IsAttachedToVisualTree() || !target.IsArrangeValid || !target.IsEffectivelyVisible
            || requireEnabled && !target.IsEffectivelyEnabled || target.Bounds.Width <= 0 || target.Bounds.Height <= 0
            || TopLevel.GetTopLevel(target) is not { IsVisible: true } root) return false;
        try
        {
            PixelPoint pixel = target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
            Point local = root.PointToClient(pixel);
            return new Rect(root.ClientSize).Contains(local);
        }
        catch (ArgumentException)
        {
            // Avalonia can retain a popup visual for one layout turn while its native
            // root is being replaced. It is not a native target until the conversion
            // succeeds; never synthesize a routed event for that interval.
            return false;
        }
    }

    internal static T? GalleryControl<T>(GalleryViewer viewer, string name) where T : Control =>
        viewer.GetGalleryVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);

    internal static object DescribeTarget(Control target)
    {
        TopLevel? root = TopLevel.GetTopLevel(target);
        Point? point = null;
        Visual? hit = null;
        if (root is { IsVisible: true } && target.IsAttachedToVisualTree() && target.IsArrangeValid
            && target.Bounds.Width > 0 && target.Bounds.Height > 0)
        {
            try
            {
                point = root.PointToClient(target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2)));
                hit = root.InputHitTest(point.Value) as Visual;
            }
            catch (ArgumentException) { } // The control can move between native roots during layout.
        }
        return new
        {
            target.Name, automationId = AutomationProperties.GetAutomationId(target),
            attached = target.IsAttachedToVisualTree(), visible = target.IsEffectivelyVisible, enabled = target.IsEffectivelyEnabled,
            target.Focusable, focused = target.IsKeyboardFocusWithin, bounds = target.Bounds.ToString(),
            root = root?.GetType().Name, rootName = root?.Name, rootActive = (root as Window)?.IsActive,
            point = point?.ToString(), hit = (hit as Control)?.Name ?? hit?.GetType().Name,
            hitWithinTarget = hit?.GetSelfAndVisualAncestors().Contains(target)
        };
    }

    internal static void BringOverflowTargetIntoView(GalleryViewer viewer, Control target)
    {
        TopLevel? root = TopLevel.GetTopLevel(target);
        ScrollViewer? scroller = viewer.OverflowFlyout.Content as ScrollViewer;
        root?.UpdateLayout();
        scroller?.UpdateLayout();
        target.BringIntoView();
        if (scroller != null && target.TranslatePoint(default, scroller) is { } origin)
        {
            double y = scroller.Offset.Y;
            if (origin.Y < 0) y += origin.Y;
            else if (origin.Y + target.Bounds.Height > scroller.Viewport.Height)
                y += origin.Y + target.Bounds.Height - scroller.Viewport.Height;
            double max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            scroller.Offset = new Vector(scroller.Offset.X, Math.Clamp(y, 0, max));
        }
        scroller?.UpdateLayout();
        root?.UpdateLayout();
    }

    internal static Task MoveInGalleryAsync(MediaNativeInput native, GalleryViewer viewer, Control presentation, double horizontal) =>
        native.MoveAsync(() => Task.FromResult(TopLevel.GetTopLevel(presentation) is Window root
                && !ReferenceEquals(root, TopLevel.GetTopLevel(viewer)) ? (Control)root : viewer),
            // Use the middle of the picture on macOS. In the upper band Quartz
            // moved the cursor but the gallery received only one of the two points.
            surface => Task.FromResult<Point?>(new Point(surface.Bounds.Width * horizontal,
                surface.Bounds.Height * (OperatingSystem.IsMacOS() ? .50 : .35))),
            requireEnabled: false);

    /// <summary>Reveal auto-hidden controls with real motion in their current native presentation.</summary>
    internal static Task WaitForNativeTargetAsync(MediaNativeInput native, GalleryViewer viewer, Control target, string message,
        bool requireHitTest = true) => WaitForNativeTargetAsync(native, viewer, () => target, message, requireHitTest);

    internal static async Task<T> WaitForNativeTargetAsync<T>(MediaNativeInput native, GalleryViewer viewer, Func<T?> resolveTarget,
        string message, bool requireHitTest = true) where T : Control
    {
        bool Ready(T? target) => target != null && (requireHitTest ? IsPointerTargetReady(target) : IsNativeGeometryReady(target));
        // Enter at two different pixels, away from the edge indicator and footer. A
        // previous fixture (or the last click) can already have parked the pointer
        // at either pixel. Motion over the current root is what reveals controls.
        const int revealAttempts = 8;
        for (int attempt = 0; attempt < revealAttempts; attempt++)
        {
            T? target = resolveTarget();
            if (Ready(target)) return target!;
            if (viewer.IsOverflowOpen) break; // Wait for the popup to arrange its own content.
            Control presentation = target ?? (Control?)GalleryControl<StackPanel>(viewer, "GalleryOverlayFooter") ?? viewer;
            await MoveInGalleryAsync(native, viewer, presentation, attempt % 2 == 0 ? .35 : .48);
            if (TopLevel.GetTopLevel(presentation) is Window root) root.UpdateLayout();
        }

        T? resolved = null;
        await Program.WaitUntilAsync(() => Ready(resolved = resolveTarget()), () => $"{message} " +
            $"Target visible={resolved?.IsEffectivelyVisible}, enabled={resolved?.IsEffectivelyEnabled}, " +
            $"bounds={resolved?.Bounds}, root={(resolved == null ? null : TopLevel.GetTopLevel(resolved)?.GetType().Name) ?? "none"}.");
        return resolved!;
    }

    internal static Point TrackPoint(Slider slider, double fraction)
    {
        if (fraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(fraction));
        slider.ApplyTemplate();
        Track[] tracks = slider.GetVisualDescendants().OfType<Track>().ToArray();
        if (tracks.Length != 1)
            throw new InvalidOperationException($"Expected exactly one native slider track; found {tracks.Length} for {slider.Name}.");
        Track track = tracks[0];
        return track.TranslatePoint(TrackPoint(track, slider.Orientation, fraction), slider)
            ?? throw new InvalidOperationException("Native slider track has no transform.");
    }

    internal static Point TrackPoint(Track track, Orientation orientation, double fraction)
    {
        if (fraction is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(fraction));
        if (track.IsDirectionReversed) fraction = 1 - fraction;
        if (orientation == Orientation.Vertical)
        {
            double thumb = track.Thumb?.Bounds.Height ?? 12;
            return new Point(track.Bounds.Width / 2, track.Bounds.Height - (thumb / 2 + fraction * (track.Bounds.Height - thumb)));
        }
        double width = track.Thumb?.Bounds.Width ?? 12;
        return new Point(width / 2 + fraction * (track.Bounds.Width - width), track.Bounds.Height / 2);
    }

    internal static Point ReadyTrackPoint(Slider slider, double fraction, bool requireEnabled = true)
    {
        bool ready = requireEnabled
            ? IsPointerTargetReady(slider)
            : IsNativeGeometryReady(slider, requireEnabled);
        if (!ready)
            throw new ArgumentException("Native slider geometry is not ready.", nameof(slider));
        return TrackPoint(slider, fraction);
    }

    internal static async Task<Point> TrackPointAsync(Slider slider, double fraction)
    {
        const int maxAttempts = 24;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // TrackPoint and its slider must remain one attached presentation. A
                // transfer can detach the retained PART_Track between TranslatePoint
                // and native input; let the caller's current-target transaction resolve
                // a new slider instead of pairing this point with another instance.
                if (!slider.IsAttachedToVisualTree() || !slider.IsArrangeValid)
                    throw new ArgumentException("Slider presentation changed during native coordinate conversion.", nameof(slider));
                return TrackPoint(slider, fraction);
            }
            catch (ArgumentException) when (attempt < maxAttempts - 1)
            {
                await Task.Delay(25);
            }
        }
    }

    internal static bool HasDecodedFrames(GalleryVideoPlayer.PlaybackEvidence evidence) =>
        OperatingSystem.IsWindows() ? evidence.DisplayedFrames >= 3 : evidence.SurfaceFrames >= 3 && evidence.SurfaceNonUniform;

    internal static async Task HoldStateAsync(GalleryVideoPlayer player, string expected, string interaction,
        int milliseconds = 650)
    {
        GalleryVideoPlayer.PlaybackEvidence first = await player.InspectPlaybackAsync().WaitAsync(TimeSpan.FromSeconds(4));
        GalleryVideoPlayer.PlaybackEvidence last = first;
        Stopwatch clock = Stopwatch.StartNew();
        do
        {
            last = await player.InspectPlaybackAsync().WaitAsync(TimeSpan.FromSeconds(4));
            if (!last.HasPlayback || last.State != expected)
                throw new InvalidOperationException($"{interaction} changed native {expected} intent to {last.State}.");
            await Task.Delay(65);
        } while (clock.ElapsedMilliseconds < milliseconds);
        if (expected == "Playing" && last.Time <= first.Time + 150)
            throw new InvalidOperationException(interaction + " left a Playing label but froze the actual decoder clock.");
        if (expected == "Paused" && Math.Abs(last.Time - first.Time) > 120)
            throw new InvalidOperationException(interaction + " advanced the paused decoder clock.");
    }
}
