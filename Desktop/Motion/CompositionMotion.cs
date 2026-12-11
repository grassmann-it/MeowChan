using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;

namespace MeowChan.Desktop.Motion;

/// <summary>Anchor edge for a docked panel's Composition slide-in direction.</summary>
internal enum DockEdge
{
    Left,
    Right,
    Bottom,
    Top
}

/// <summary>
/// FX-09: render-thread Composition micro-animations for thumbnail fade-in, tile hover scale (1.02×),
/// dock reveal (opacity + subtle edge slide), and gallery image switches.
/// <list type="bullet">
/// <item><b>Off</b> (<see cref="MotionLevel.Off"/>): short-circuits before touching <see cref="ElementComposition"/>
/// or allocating animations — zero runtime cost.</item>
/// <item><b>Reduced</b> (<see cref="MotionLevel.Reduced"/>): short non-spatial opacity fades only; hover scaling
/// and dock slide offsets are disabled.</item>
/// <item><b>Full</b> (<see cref="MotionLevel.Full"/>): all four transitions run on the Composition render thread.</item>
/// <item><b>Gallery scrolling &amp; LibVLC airspace</b>: thumbnails appear immediately during scrolling, and hover scale
/// waits for scroll rest. Native LibVLC video surfaces stay opaque.</item>
/// </list>
/// </summary>
internal static class CompositionMotion
{
    internal const double TileHoverScaleFactor = 1.02;
    internal const double DockHorizontalSlideDip = 16.0;
    internal const double DockVerticalSlideDip = 12.0;

    internal static readonly TimeSpan HoverScaleDuration = TimeSpan.FromMilliseconds(110);
    internal static readonly TimeSpan ThumbnailFadeFullDuration = TimeSpan.FromMilliseconds(150);
    internal static readonly TimeSpan ThumbnailFadeReducedDuration = TimeSpan.FromMilliseconds(90);
    internal static readonly TimeSpan DockRevealFullDuration = TimeSpan.FromMilliseconds(180);
    internal static readonly TimeSpan DockRevealReducedDuration = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan ImageSwitchFullDuration = TimeSpan.FromMilliseconds(160);
    internal static readonly TimeSpan ImageSwitchReducedDuration = TimeSpan.FromMilliseconds(90);
    internal static readonly TimeSpan ScrollQuietWindow = TimeSpan.FromMilliseconds(180);

    internal static readonly Vector3D IdentityScale = new(1.0, 1.0, 1.0);
    internal static readonly Vector3D HoverScale = new(TileHoverScaleFactor, TileHoverScaleFactor, 1.0);

    private static readonly CubicEaseOut EaseOut = new();
    private static readonly ConditionalWeakTable<Visual, object> AnimatedDocks = new();
    private static readonly ConditionalWeakTable<Visual, object> AnimatedImages = new();
    private static long _lastGalleryScrollTimestamp;

    // ---- Pure policy decisions (tested directly without needing a compositor) ----

    internal static TimeSpan? ThumbnailFadeDuration(MotionLevel level, bool arrivedAsync, bool hasSource, bool visible) =>
        !arrivedAsync || !hasSource || !visible
            ? null
            : level switch
            {
                MotionLevel.Full => ThumbnailFadeFullDuration,
                MotionLevel.Reduced => ThumbnailFadeReducedDuration,
                _ => null
            };

    internal static bool ShouldAnimateHoverScale(MotionLevel level, bool hovered, bool hasVisualContent, bool recentlyScrolled) =>
        level == MotionLevel.Full && hovered && hasVisualContent && !recentlyScrolled;

    internal static (TimeSpan Duration, Vector3D InitialTranslation)? DockRevealPlan(MotionLevel level, DockEdge edge) =>
        level switch
        {
            MotionLevel.Full => (DockRevealFullDuration, edge switch
            {
                DockEdge.Left => new Vector3D(-DockHorizontalSlideDip, 0, 0),
                DockEdge.Right => new Vector3D(DockHorizontalSlideDip, 0, 0),
                DockEdge.Bottom => new Vector3D(0, DockVerticalSlideDip, 0),
                DockEdge.Top => new Vector3D(0, -DockVerticalSlideDip, 0),
                _ => default
            }),
            MotionLevel.Reduced => (DockRevealReducedDuration, default),
            _ => null
        };

    internal static TimeSpan? ImageSwitchDuration(MotionLevel level, bool isVideo, bool isSpreadVisible, bool hasSource) =>
        isVideo || isSpreadVisible || !hasSource
            ? null
            : level switch
            {
                MotionLevel.Full => ImageSwitchFullDuration,
                MotionLevel.Reduced => ImageSwitchReducedDuration,
                _ => null
            };

    // ---- Scroll suppression for tile effects ----

    internal static void NotifyGalleryScroll()
    {
        if (MotionPolicy.IsOff) return;
        Volatile.Write(ref _lastGalleryScrollTimestamp, Stopwatch.GetTimestamp());
    }

    internal static bool IsGalleryScrollingRecently()
    {
        long stamp = Volatile.Read(ref _lastGalleryScrollTimestamp);
        return stamp != 0 && Stopwatch.GetElapsedTime(stamp) < ScrollQuietWindow;
    }

    internal static void ResetScrollTimestampForTests() => Volatile.Write(ref _lastGalleryScrollTimestamp, 0);

    // ---- 1. Thumbnail fade-in (async decode arrivals only; never cache hits or recycled containers) ----

    internal static bool FadeInThumbnail(Visual target, bool arrivedAsync, bool hasSource)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsGalleryScrollingRecently()) return false;
        if (ThumbnailFadeDuration(MotionPolicy.Level, arrivedAsync, hasSource, target.IsEffectivelyVisible) is not { } duration)
            return false;
        if (ElementComposition.GetElementVisual(target) is not { } visual)
            return false;

        StartOpacityFadeIn(visual, duration);
        return true;
    }

    internal static void ClearThumbnailFade(Visual target, bool hadFade)
    {
        if (!hadFade) return;
        ArgumentNullException.ThrowIfNull(target);
        if (ElementComposition.GetElementVisual(target) is not { } visual) return;
        visual.StopAnimation("Opacity");
        visual.Opacity = 1f;
    }

    // ---- 2. Tile hover scale 1.02× (Composition ImplicitAnimations on Scale; Full mode only; scroll-safe) ----

    internal static bool ApplyTileHover(Visual target, bool hovered, bool hasVisualContent, bool wasActive)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (hovered)
        {
            if (!ShouldAnimateHoverScale(MotionPolicy.Level, hovered: true, hasVisualContent, IsGalleryScrollingRecently()))
                return false;
            if (ElementComposition.GetElementVisual(target) is not { } visual)
                return false;

            EnsureScaleImplicitAnimation(visual);
            Rect bounds = target.Bounds;
            visual.CenterPoint = new Vector3D(bounds.Width * 0.5, bounds.Height * 0.5, 0);
            visual.Scale = HoverScale;
            return true;
        }

        if (!wasActive) return false;
        if (ElementComposition.GetElementVisual(target) is not { } leaving) return false;

        if (MotionPolicy.IsFull)
        {
            EnsureScaleImplicitAnimation(leaving);
            leaving.Scale = IdentityScale;
        }
        else
        {
            leaving.ImplicitAnimations = null;
            leaving.StopAnimation("Scale");
            leaving.Scale = IdentityScale;
        }
        return false;
    }

    internal static void ResetTileHover(Visual target, bool wasActive)
    {
        if (!wasActive) return;
        ArgumentNullException.ThrowIfNull(target);
        if (ElementComposition.GetElementVisual(target) is not { } visual) return;
        visual.ImplicitAnimations = null;
        visual.StopAnimation("Scale");
        visual.Scale = IdentityScale;
    }

    private static void EnsureScaleImplicitAnimation(CompositionVisual visual)
    {
        ImplicitAnimationCollection? existing = visual.ImplicitAnimations;
        if (existing != null && existing.ContainsKey("Scale"))
            return;

        Compositor compositor = visual.Compositor;
        Vector3DKeyFrameAnimation animation = compositor.CreateVector3DKeyFrameAnimation();
        animation.Target = "Scale";
        animation.Duration = HoverScaleDuration;
        animation.InsertExpressionKeyFrame(1f, "this.FinalValue", EaseOut);

        ImplicitAnimationCollection collection = existing ?? compositor.CreateImplicitAnimationCollection();
        collection["Scale"] = animation;
        if (existing == null) visual.ImplicitAnimations = collection;
    }

    // ---- 3. Dock / side-panel reveal (Composition Opacity + Translation in Full; Opacity-only in Reduced) ----

    internal static bool RevealDock(Control dock, DockEdge edge)
    {
        ArgumentNullException.ThrowIfNull(dock);
        if (DockRevealPlan(MotionPolicy.Level, edge) is null)
            return false;

        // Post at Render priority so newly shown controls have a realized CompositionVisual.
        Dispatcher.UIThread.Post(() =>
        {
            if (!dock.IsVisible || DockRevealPlan(MotionPolicy.Level, edge) is not { } plan)
                return;
            if (ElementComposition.GetElementVisual(dock) is not { } visual)
                return;

            AnimatedDocks.AddOrUpdate(dock, dock);
            StartOpacityFadeIn(visual, plan.Duration);

            if (plan.InitialTranslation != default)
            {
                Vector3DKeyFrameAnimation slide = visual.Compositor.CreateVector3DKeyFrameAnimation();
                slide.Target = "Translation";
                slide.Duration = plan.Duration;
                slide.InsertKeyFrame(0f, plan.InitialTranslation);
                slide.InsertKeyFrame(1f, default(Vector3D), EaseOut);
                visual.Translation = default;
                visual.StartAnimation("Translation", slide);
            }
            else
            {
                visual.StopAnimation("Translation");
                visual.Translation = default;
            }
        }, DispatcherPriority.Render);
        return true;
    }

    internal static void ResetDock(Visual dock)
    {
        ArgumentNullException.ThrowIfNull(dock);
        if (!AnimatedDocks.Remove(dock)) return;
        if (ElementComposition.GetElementVisual(dock) is not { } visual) return;
        visual.StopAnimation("Opacity");
        visual.Opacity = 1f;
        visual.StopAnimation("Translation");
        visual.Translation = default;
    }

    // ---- 4. Gallery image switch (Composition Opacity on _image only; LibVLC video stays opaque & untouched) ----

    internal static bool AnimateImageSwitch(Visual image, bool isVideo, bool isSpreadVisible, bool hasSource)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (ImageSwitchDuration(MotionPolicy.Level, isVideo, isSpreadVisible, hasSource) is not { } duration)
            return false;
        if (ElementComposition.GetElementVisual(image) is not { } visual)
            return false;

        AnimatedImages.AddOrUpdate(image, image);
        StartOpacityFadeIn(visual, duration);
        return true;
    }

    internal static void ClearImageSwitch(Visual image, bool preserveOpacity = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!AnimatedImages.Remove(image)) return;
        if (ElementComposition.GetElementVisual(image) is not { } visual) return;
        visual.StopAnimation("Opacity");
        if (!preserveOpacity) visual.Opacity = 1f;
    }

    private static void StartOpacityFadeIn(CompositionVisual visual, TimeSpan duration)
    {
        ScalarKeyFrameAnimation opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
        opacity.Target = "Opacity";
        opacity.Duration = duration;
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(1f, 1f, EaseOut);
        visual.Opacity = 1f;
        visual.StartAnimation("Opacity", opacity);
    }
}
