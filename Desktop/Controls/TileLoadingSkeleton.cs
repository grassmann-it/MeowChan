using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Motion;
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

    private DispatcherTimer? _delayTimer;
    private TopLevel? _topLevel;
    private bool _isLoading;
    private bool _attached;
    private bool _shimmerConfigured;
    private bool _delayElapsed;

    protected override Type StyleKeyOverride => typeof(Border);

    internal TileLoadingSkeleton()
    {
        Classes.Add("workspace-thumb-placeholder");
        Classes.Add("tile-loading-skeleton");
        IsVisible = false;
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
            StopDelayTimer();
            if (!value)
            {
                DeactivateShimmer();
                IsVisible = false;
                return;
            }
            IsVisible = true;
            SyncShimmerState();
        }
    }

    internal bool IsMotionOff() => MotionPolicy.IsOff
        || (_topLevel ?? TopLevel.GetTopLevel(this))?.Classes.Contains(MotionPolicy.OffClass) == true;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        MotionPolicy.Changed += OnMotionPolicyChanged;
        ActualThemeVariantChanged += OnThemeVariantChanged;
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel?.Classes is INotifyCollectionChanged classes)
            classes.CollectionChanged += OnTopLevelClassesChanged;
        if (_isLoading) SyncShimmerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _delayElapsed = false;
        StopDelayTimer();
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        if (_topLevel?.Classes is INotifyCollectionChanged classes)
            classes.CollectionChanged -= OnTopLevelClassesChanged;
        _topLevel = null;
        DeactivateShimmer();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) SyncShimmerState();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e) => SyncShimmerState();

    private void OnTopLevelClassesChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncShimmerState();

    private void OnThemeVariantChanged(object? sender, EventArgs e) => ApplyThemeColors();

    private void OnDelayElapsed(object? sender, EventArgs e)
    {
        StopDelayTimer();
        _delayElapsed = true;
        SyncShimmerState();
    }

    private void SyncShimmerState()
    {
        if (!_isLoading || !_attached || !IsVisible || !IsEffectivelyVisible || IsMotionOff())
        {
            StopDelayTimer();
            DeactivateShimmer();
            return;
        }
        if (_delayElapsed || Delay <= TimeSpan.Zero)
        {
            _delayElapsed = true;
            StopDelayTimer();
            ActivateShimmer();
            return;
        }
        if (_delayTimer == null)
        {
            _delayTimer = new DispatcherTimer(Delay, DispatcherPriority.Background, OnDelayElapsed);
            _delayTimer.Start();
        }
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
    }

    private void DeactivateShimmer()
    {
        if (!_shimmerConfigured) return;
        if (Shimmer.GetIsActive(this)) Shimmer.SetIsActive(this, false);
        if (_isLoading && _attached) ApplyThemeColors();
    }

    private void ApplyThemeColors()
    {
        if (!_shimmerConfigured) return;
        if (this.TryFindResource("Workspace.Raised", ActualThemeVariant, out object? baseResource)
            && baseResource is ISolidColorBrush baseSolid)
            Shimmer.SetBaseColor(this, baseSolid.Color);
        if (this.TryFindResource("Workspace.Hover", ActualThemeVariant, out object? highlightResource)
            && highlightResource is ISolidColorBrush highlightSolid)
            Shimmer.SetHighlightColor(this, highlightSolid.Color);
    }

    private void StopDelayTimer()
    {
        if (_delayTimer == null) return;
        _delayTimer.Stop();
        _delayTimer.Tick -= OnDelayElapsed;
        _delayTimer = null;
    }
}
