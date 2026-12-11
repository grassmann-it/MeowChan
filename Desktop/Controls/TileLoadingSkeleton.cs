using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// A static tile placeholder that pulses after loading and scrolling have settled.
/// The shared clock preserves the tile's geometry and stops the pulse under reduced motion.
/// </summary>
internal sealed class TileLoadingSkeleton : Border
{
    internal static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(33);
    private static readonly HashSet<TileLoadingSkeleton> Watched = [];
    private static readonly List<TileLoadingSkeleton> TickSnapshot = [];
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollActivity> ScrollActivities = new();
    private static DispatcherTimer? _sharedTimer;

    private ScrollActivity? _scrollActivity;
    private long _quietSinceTicks;
    private TopLevel? _topLevel;
    private bool _isLoading;
    private bool _attached;
    private bool _pulseActive;
    private double _pulseMinimum;
    private long _pulseLegMs;
    private bool _delayElapsed;
    private readonly bool _keepLayout;

    protected override Type StyleKeyOverride => typeof(Border);

    internal TileLoadingSkeleton(bool keepLayout = false)
    {
        _keepLayout = keepLayout;
        Classes.Add("tile-loading-skeleton");
        IsVisible = keepLayout;
        if (keepLayout) Opacity = 0;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    /// <summary>How long a tile must remain loading before the pulse starts (zero for panel-level skeletons).</summary>
    internal TimeSpan Delay { get; set; } = DefaultDelay;

    internal bool IsPulseActive => _pulseActive;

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
            if (IsVisible) SyncPulseState();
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
        SyncPulseState();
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
        ReadPulseTokens();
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
        DeactivatePulse();
        _scrollActivity = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) SyncPulseState();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e) => SyncPulseState();

    private void OnTopLevelClassesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncPulseState();

    private void OnThemeVariantChanged(object? sender, EventArgs e) => RefreshPulseTokens();

    private void OnThemeApplied() => RefreshPulseTokens();

    private void RefreshPulseTokens()
    {
        ReadPulseTokens();
        SyncPulseState();
    }

    private void ReadPulseTokens()
    {
        _pulseLegMs = DesignTokenRuntime.Current(ActualThemeVariant).Motion.SlowMs;
        _pulseMinimum = this.TryFindResource("Workspace.Media.LoadingPulseMinOpacity", ActualThemeVariant, out object? value)
            && value is double minimum ? minimum : 1;
    }

    private void OnSharedTick()
    {
        if (!_isLoading || !_attached || !IsVisible || !IsEffectivelyVisible || IsMotionOff() || _pulseLegMs <= 0)
        {
            _delayElapsed = false;
            DeactivatePulse();
            if (!_isLoading || !_attached) Unwatch();
            return;
        }
        long now = Environment.TickCount64;
        long quietSince = Math.Max(_quietSinceTicks, _scrollActivity?.LastMovement ?? _quietSinceTicks);
        if (!_delayElapsed)
        {
            if (now - quietSince < Delay.TotalMilliseconds) return;
            _delayElapsed = true;
            ActivatePulse();
        }
        ApplyPulse(now);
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

    private void SyncPulseState()
    {
        if (!_isLoading || !_attached || !IsVisible || IsMotionOff() || _pulseLegMs <= 0)
        {
            _delayElapsed = false;
            Unwatch();
            DeactivatePulse();
            return;
        }
        // Keep watching when a parent is hidden so the same tile can resume when it returns.
        if (!IsEffectivelyVisible)
        {
            Watch();
            return;
        }
        if (Delay <= TimeSpan.Zero)
        {
            _delayElapsed = true;
            ActivatePulse();
            ApplyPulse(Environment.TickCount64);
            Watch();
            return;
        }
        if (_scrollActivity == null && this.FindAncestorOfType<ScrollViewer>() is { } viewer)
            _scrollActivity = ScrollActivities.GetValue(viewer, static scroll => new ScrollActivity(scroll));
        // One shared poll replaces per-tile timers; it also notices parent views being hidden.
        Watch();
    }

    private void ActivatePulse()
    {
        _pulseActive = true;
        _scrollActivity?.Pulsing.Add(this);
    }

    private void DeactivatePulse()
    {
        if (!_pulseActive) return;
        _pulseActive = false;
        _scrollActivity?.Pulsing.Remove(this);
        Opacity = 1;
    }

    private void ApplyPulse(long time)
    {
        double phase = (time % (2 * _pulseLegMs)) / (double)_pulseLegMs;
        double distanceFromPeak = Math.Min(phase, 2 - phase);
        Opacity = 1 - (1 - _pulseMinimum) * distanceFromPeak;
    }

    // One observer per scroll owner. During a fling the pending tiles only read the shared
    // timestamp in their existing poll, and only running pulses need an immediate update.
    private sealed class ScrollActivity
    {
        internal long LastMovement { get; private set; }
        internal HashSet<TileLoadingSkeleton> Pulsing { get; } = [];

        internal ScrollActivity(ScrollViewer viewer) => viewer.PropertyChanged += OnViewerPropertyChanged;

        private void OnViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != ScrollViewer.OffsetProperty) return;
            LastMovement = Environment.TickCount64;
            // HashSet permits removal during enumeration. Deactivation removes the running pulse.
            foreach (TileLoadingSkeleton skeleton in Pulsing)
            {
                skeleton._delayElapsed = false;
                skeleton.DeactivatePulse();
            }
        }
    }
}
