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
    private static readonly AttachedProperty<bool> PulseSuspendedProperty =
        AvaloniaProperty.RegisterAttached<TileLoadingSkeleton, Control, bool>("PulseSuspended", inherits: true);

    internal static void SetPulseSuspended(Control root, bool suspended) => root.SetValue(PulseSuspendedProperty, suspended);

    internal static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(33);
    private static readonly HashSet<TileLoadingSkeleton> Watched = [];
    private static readonly List<TileLoadingSkeleton> TickSnapshot = [];
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollActivity> ScrollActivities = new();
    private static readonly ConditionalWeakTable<Visual, AncestorVisibility> VisibilityObservers = new();
    private static DispatcherTimer? _sharedTimer;

    private ScrollActivity? _scrollActivity;
    private long _quietSinceTicks;
    private TopLevel? _topLevel;
    private Window? _window;
    private readonly List<Visual> _visibilityAncestors = [];
    private readonly EventHandler _motionPolicyChanged;
    private readonly Action _themeApplied;
    private readonly Action _visibilityChanged;
    private readonly NotifyCollectionChangedEventHandler _topLevelClassesChanged;
    private readonly EventHandler _themeVariantChanged;
    private bool _isLoading;
    private bool _attached;
    private bool _treeObserved;
    private bool _globalsObserved;
    private bool _scrollActivityResolved;
    private bool _pulseActive;
    private double _pulseMinimum;
    private long _pulseLegMs;
    private bool _delayElapsed;
    private readonly bool _keepLayout;

    protected override Type StyleKeyOverride => typeof(Border);

    static TileLoadingSkeleton()
    {
        IsVisibleProperty.Changed.AddClassHandler<Visual>(static (visual, _) => NotifyVisibilityChanged(visual));
        Window.WindowStateProperty.Changed.AddClassHandler<Window>(static (window, _) => NotifyVisibilityChanged(window));
    }

    internal TileLoadingSkeleton(bool keepLayout = false)
    {
        _keepLayout = keepLayout;
        _motionPolicyChanged = OnMotionPolicyChanged;
        _themeApplied = OnThemeApplied;
        _visibilityChanged = OnVisibilityChanged;
        _topLevelClassesChanged = OnTopLevelClassesChanged;
        _themeVariantChanged = OnThemeVariantChanged;
        Classes.Add("tile-loading-skeleton");
        IsVisible = keepLayout;
        if (keepLayout) Opacity = 0;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    /// <summary>How long a tile must remain loading before the pulse starts (zero for panel-level skeletons).</summary>
    internal TimeSpan Delay { get; set; } = DefaultDelay;

    internal bool IsPulseActive => _pulseActive;
    internal bool IsWatchingPulse => Watched.Contains(this);
    internal static bool IsSharedTimerRunning => _sharedTimer?.IsEnabled == true;
    internal bool IsObservingTree => _treeObserved;
    internal bool IsObservingGlobals => _globalsObserved;
    internal bool HasScrollActivity => _scrollActivity != null;
    internal double PulseMinimumOpacity => _pulseMinimum;
    internal long PulseLegMs => _pulseLegMs;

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
                StopGlobalObservation();
                Unwatch();
                DeactivatePulse(restoreOpacity: !_keepLayout);
                if (_keepLayout) Opacity = 0;
                else IsVisible = false;
                return;
            }
            if (_attached)
            {
                EnsureTreeObserved();
                StartGlobalObservation();
                ReadPulseTokens();
            }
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
        EnsureTreeObserved();
        StartGlobalObservation();
        ReadPulseTokens();
        SyncPulseState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _delayElapsed = false;
        StopGlobalObservation();
        StopTreeObservation();
        base.OnDetachedFromVisualTree(e);
    }

    private void EnsureTreeObserved()
    {
        if (_treeObserved) return;
        _treeObserved = true;
        ActualThemeVariantChanged += _themeVariantChanged;
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel?.Classes is INotifyCollectionChanged classes)
            classes.CollectionChanged += _topLevelClassesChanged;
        _window = _topLevel as Window ?? this.FindAncestorOfType<Window>();
        _visibilityAncestors.AddRange(this.GetVisualAncestors());
        if (_window != null && !_visibilityAncestors.Contains(_window)) _visibilityAncestors.Add(_window);
        // Reuse subscriptions while attached. The shared property handlers route only
        // visibility and minimization, so layout changes never notify the tiles.
        foreach (Visual ancestor in _visibilityAncestors)
            VisibilityObservers.GetValue(ancestor, static _ => new()).Changed += _visibilityChanged;
    }

    private void StopTreeObservation()
    {
        Unwatch();
        DeactivatePulse();
        if (_treeObserved)
        {
            _treeObserved = false;
            ActualThemeVariantChanged -= _themeVariantChanged;
            if (_topLevel?.Classes is INotifyCollectionChanged classes)
                classes.CollectionChanged -= _topLevelClassesChanged;
            foreach (Visual ancestor in _visibilityAncestors)
                if (VisibilityObservers.TryGetValue(ancestor, out AncestorVisibility? observation))
                    observation.Changed -= _visibilityChanged;
            _visibilityAncestors.Clear();
            _window = null;
            _topLevel = null;
        }
        _scrollActivity = null;
        _scrollActivityResolved = false;
    }

    private void StartGlobalObservation()
    {
        if (_globalsObserved) return;
        _globalsObserved = true;
        MotionPolicy.Changed += _motionPolicyChanged;
        ThemeRuntime.Applied += _themeApplied;
    }

    private void StopGlobalObservation()
    {
        if (!_globalsObserved) return;
        _globalsObserved = false;
        MotionPolicy.Changed -= _motionPolicyChanged;
        ThemeRuntime.Applied -= _themeApplied;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_isLoading && (change.Property == IsVisibleProperty || change.Property == PulseSuspendedProperty))
            SyncPulseState();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e) => SyncPulseState();

    private static void NotifyVisibilityChanged(Visual visual)
    {
        if (VisibilityObservers.TryGetValue(visual, out AncestorVisibility? observation))
            observation.Notify();
    }

    private void OnVisibilityChanged()
    {
        if (_isLoading) SyncPulseState();
    }

    private void OnTopLevelClassesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isLoading) SyncPulseState();
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_isLoading) RefreshPulseTokens();
    }

    private void OnThemeApplied()
    {
        if (_isLoading) RefreshPulseTokens();
    }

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
        if (!IsWatchingPulse) return; // A visibility notification may remove a tile from this tick's snapshot.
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
        // Avalonia can report an ancestor's own visibility before propagating effective visibility.
        if (!_isLoading || !_attached || !IsVisible || IsMotionOff() || _pulseLegMs <= 0 || GetValue(PulseSuspendedProperty)
            || _window?.WindowState == WindowState.Minimized || !_visibilityAncestors.TrueForAll(static visual => visual.IsVisible))
        {
            _delayElapsed = false;
            Unwatch();
            DeactivatePulse();
            return;
        }
        if (!IsWatchingPulse) _quietSinceTicks = Environment.TickCount64;
        if (Delay <= TimeSpan.Zero)
        {
            _delayElapsed = true;
            ActivatePulse();
            ApplyPulse(Environment.TickCount64);
            Watch();
            return;
        }
        if (!_scrollActivityResolved)
        {
            _scrollActivityResolved = true;
            if (FindScrollViewer() is { } viewer)
                _scrollActivity = ScrollActivities.GetValue(viewer, static scroll => new ScrollActivity(scroll));
        }
        // Only visible loading tiles use the shared clock, including their scroll and startup delays.
        Watch();
    }

    private ScrollViewer? FindScrollViewer()
    {
        foreach (Visual ancestor in _visibilityAncestors)
            if (ancestor is ScrollViewer viewer) return viewer;
        return null;
    }

    private void ActivatePulse()
    {
        _pulseActive = true;
        if (Delay > TimeSpan.Zero) _scrollActivity?.Pulsing.Add(this);
    }

    private void DeactivatePulse(bool restoreOpacity = true)
    {
        if (!_pulseActive) return;
        _pulseActive = false;
        _scrollActivity?.Pulsing.Remove(this);
        if (restoreOpacity) Opacity = 1;
    }

    private void ApplyPulse(long time)
    {
        double phase = (time % (2 * _pulseLegMs)) / (double)_pulseLegMs;
        double distanceFromPeak = Math.Min(phase, 2 - phase);
        Opacity = 1 - (1 - _pulseMinimum) * distanceFromPeak;
    }

    private sealed class AncestorVisibility
    {
        internal event Action? Changed;
        internal void Notify() => Changed?.Invoke();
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
