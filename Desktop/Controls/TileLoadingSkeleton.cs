using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;
using Ursa.Controls;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Quiet loading placeholder for gallery and media tiles using Ursa 2.3.1's <see cref="Shimmer"/>.
/// Shows a static rounded surface immediately while an asynchronous decode or read is pending, and
/// activates the shimmer sweep only after <see cref="Delay"/> so fast scrolling, container recycling
/// and cache hits never pay animation startup or repaint cost. Respects <see cref="MotionPolicy"/>
/// and the hosting <see cref="TopLevel"/>'s <c>motion-off</c> class live without a restart.
/// </summary>
internal sealed class TileLoadingSkeleton : Border
{
    /// <summary>Quiet settle delay before starting the shimmer sweep so fast scrolls and fast local decodes never animate.</summary>
    internal static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan SweepDuration = TimeSpan.FromMilliseconds(1500);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly HashSet<TileLoadingSkeleton> Watched = [];
    private static readonly List<TileLoadingSkeleton> TickSnapshot = [];
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollActivity> ScrollActivities = new();
    private static DispatcherTimer? _sharedTimer;

    private ScrollActivity? _scrollActivity;
    private long _quietSinceTicks;
    private TopLevel? _topLevel;
    private bool _isLoading;
    private bool _attached;
    private bool _shimmerConfigured;
    private bool _delayElapsed;
    private readonly bool _keepLayout;

    protected override Type StyleKeyOverride => typeof(Border);

    internal TileLoadingSkeleton(bool keepLayout = false)
    {
        _keepLayout = keepLayout;
        Classes.Add("workspace-thumb-placeholder");
        Classes.Add("tile-loading-skeleton");
        IsVisible = keepLayout;
        if (keepLayout) Opacity = 0;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    /// <summary>How long a tile must remain loading before the shimmer sweep starts (zero for panel-level skeletons).</summary>
    internal TimeSpan Delay { get; set; } = DefaultDelay;

    /// <summary>True while Ursa's shimmer sweep animation is actively running on this placeholder.</summary>
    internal bool IsShimmerActive => _shimmerConfigured && Shimmer.GetIsActive(this);

    /// <summary>True while this placeholder represents an in-flight asynchronous load.</summary>
    internal bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (_isLoading == value) return;
            _isLoading = value;
            _delayElapsed = false;
            _quietSinceTicks = Environment.TickCount64;
            if (!value)
            {
                if (_attached) StopObserving();
                if (_keepLayout) Opacity = 0;
                else IsVisible = false;
                return;
            }
            if (_attached) StartObserving();
            if (_keepLayout) Opacity = 1;
            if (IsVisible) SyncShimmerState();
            else IsVisible = true;
        }
    }

    internal bool IsMotionOff() => MotionPolicy.IsOff
        || (_topLevel ?? TopLevel.GetTopLevel(this))?.Classes.Contains(MotionPolicy.OffClass) == true;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (!_isLoading) return;
        _quietSinceTicks = Environment.TickCount64;
        StartObserving();
        SyncShimmerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _delayElapsed = false;
        if (_isLoading) StopObserving();
        base.OnDetachedFromVisualTree(e);
    }

    private void StartObserving()
    {
        MotionPolicy.Changed += OnMotionPolicyChanged;
        ActualThemeVariantChanged += OnThemeVariantChanged;
        ThemeRuntime.Applied += OnThemeApplied;
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel?.Classes is INotifyCollectionChanged classes)
            classes.CollectionChanged += OnTopLevelClassesChanged;
    }

    private void StopObserving()
    {
        Unwatch();
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        ThemeRuntime.Applied -= OnThemeApplied;
        if (_topLevel?.Classes is INotifyCollectionChanged classes)
            classes.CollectionChanged -= OnTopLevelClassesChanged;
        _topLevel = null;
        DeactivateShimmer();
        _scrollActivity = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) SyncShimmerState();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e) => SyncShimmerState();

    private void OnTopLevelClassesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncShimmerState();

    private void OnThemeVariantChanged(object? sender, EventArgs e) => ApplyThemeColors();

    private void OnThemeApplied() => ApplyThemeColors();

    private void OnSharedTick()
    {
        if (!_isLoading || !_attached || !IsVisible || !IsEffectivelyVisible || IsMotionOff())
        {
            _delayElapsed = false;
            DeactivateShimmer();
            if (!_isLoading || !_attached) Unwatch();
            return;
        }
        if (_delayElapsed) return;
        long quietSince = Math.Max(_quietSinceTicks, _scrollActivity?.LastMovement ?? _quietSinceTicks);
        if (Environment.TickCount64 - quietSince < Delay.TotalMilliseconds) return;
        _delayElapsed = true;
        ActivateShimmer();
    }

    private void Watch()
    {
        Watched.Add(this);
        if (_sharedTimer != null) return;
        _sharedTimer = new DispatcherTimer(PollInterval, DispatcherPriority.Background, OnSharedTimerTick);
        _sharedTimer.Start();
    }

    private void Unwatch()
    {
        Watched.Remove(this);
        if (Watched.Count != 0 || _sharedTimer == null) return;
        _sharedTimer.Stop();
        _sharedTimer.Tick -= OnSharedTimerTick;
        _sharedTimer = null;
    }

    private static void OnSharedTimerTick(object? sender, EventArgs e)
    {
        TickSnapshot.AddRange(Watched);
        try
        {
            foreach (TileLoadingSkeleton skeleton in TickSnapshot) skeleton.OnSharedTick();
        }
        finally { TickSnapshot.Clear(); }
    }

    private void SyncShimmerState()
    {
        if (!_isLoading || !_attached || !IsVisible || !IsEffectivelyVisible || IsMotionOff())
        {
            _delayElapsed = false;
            Unwatch();
            DeactivateShimmer();
            return;
        }
        if (Delay <= TimeSpan.Zero)
        {
            _delayElapsed = true;
            ActivateShimmer();
            Watch();
            return;
        }
        if (_scrollActivity == null && this.FindAncestorOfType<ScrollViewer>() is { } viewer)
            _scrollActivity = ScrollActivities.GetValue(viewer, static scroll => new ScrollActivity(scroll));
        // One shared poll replaces per-tile timers; it also notices parent views being hidden.
        Watch();
    }

    private void ActivateShimmer()
    {
        if (!_shimmerConfigured)
        {
            // Shimmer.IsActiveProperty defaults to true and any property change instantiates ShimmerAnimator eagerly;
            // explicitly set false first so duration and colors apply before the first animation frame starts.
            Shimmer.SetIsActive(this, false);
            Shimmer.SetDuration(this, SweepDuration);
            _shimmerConfigured = true;
        }
        ApplyThemeColors();
        if (!Shimmer.GetIsActive(this)) Shimmer.SetIsActive(this, true);
        if (Delay > TimeSpan.Zero) _scrollActivity?.Sweeping.Add(this);
    }

    private void DeactivateShimmer()
    {
        if (!_shimmerConfigured) return;
        _scrollActivity?.Sweeping.Remove(this);
        if (!Shimmer.GetIsActive(this)) return;
        Shimmer.SetIsActive(this, false);
        if (_isLoading && _attached) ApplyThemeColors();
    }

    private void ApplyThemeColors()
    {
        if (!_shimmerConfigured) return;
        if ((this.TryFindResource(WorkspaceTokens.LoadingPlaceholder, ActualThemeVariant, out object? baseResource)
                || this.TryFindResource("Workspace.Raised", ActualThemeVariant, out baseResource))
            && baseResource is ISolidColorBrush baseSolid)
            Shimmer.SetBaseColor(this, baseSolid.Color);
        if ((this.TryFindResource(WorkspaceTokens.LoadingShimmerHighlight, ActualThemeVariant, out object? highlightResource)
                || this.TryFindResource("Workspace.Hover", ActualThemeVariant, out highlightResource))
            && highlightResource is ISolidColorBrush highlightSolid)
            Shimmer.SetHighlightColor(this, highlightSolid.Color);
    }

    // One observer per scroll owner. During a fling the pending tiles only read the shared
    // timestamp in their existing poll, and only running sweeps need an immediate update.
    private sealed class ScrollActivity
    {
        internal long LastMovement { get; private set; }
        internal HashSet<TileLoadingSkeleton> Sweeping { get; } = [];

        internal ScrollActivity(ScrollViewer viewer) => viewer.PropertyChanged += OnViewerPropertyChanged;

        private void OnViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != ScrollViewer.OffsetProperty) return;
            LastMovement = Environment.TickCount64;
            // HashSet permits removal during enumeration. Deactivation removes the running sweep.
            foreach (TileLoadingSkeleton skeleton in Sweeping)
            {
                skeleton._delayElapsed = false;
                skeleton.DeactivateShimmer();
            }
        }
    }
}
