using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

// Snapshot of actual UI activity. Opacity alone must never decide input ownership.
internal readonly record struct GalleryOverlayActivity(bool Overlay, bool AutoHide, bool Available,
    bool ActiveWindow, bool Focused, bool Captured, bool Popup, bool Reading, bool Notice = false, bool Hovered = false)
{
    internal bool InUse => Focused || Captured || Popup || Reading || Hovered;
    private bool Held => !Available || !ActiveWindow || InUse;

    /// <summary>Whether the overlay controls may hide after <paramref name="idle"/> without activity; they wait the
    /// "Hide controls after" setting (<see cref="Config.ControlsIdleHideMs"/>, clamped to its range).</summary>
    internal bool CanHide(TimeSpan idle, int hideAfterMs = Config.ControlsIdleHideMsDefault,
        int minimumHideMs = Config.ControlsIdleHideMsMinimum) => Overlay && AutoHide && !Held
        // Notice is retained as a source-compatible observation, never an interaction hold.
        && idle >= TimeSpan.FromMilliseconds(Math.Clamp(hideAfterMs, minimumHideMs, Config.ControlsIdleHideMsMaximum));

    internal bool CanHideAfterHold(long now, int hideAfterMs, ref long lastActivity, ref bool wasHeld,
        int minimumHideMs = Config.ControlsIdleHideMsMinimum)
    {
        // The first idle observation starts a full delay, even when a menu or focus held the footer for minutes.
        if (Held || wasHeld) lastActivity = now;
        wasHeld = Held;
        return CanHide(Stopwatch.GetElapsedTime(lastActivity, now), hideAfterMs, minimumHideMs);
    }
}

internal readonly record struct GalleryOverlayPlacement(bool Controls, bool PostContext)
{
    internal static GalleryOverlayPlacement Resolve(GalleryPlaybackPreferences prefs, bool nativeVideo,
        bool nativeOverlayActive, bool fallback) => fallback || nativeVideo && !nativeOverlayActive
        ? default : new(prefs.OverlayControls, prefs.OverlayPostContext);
}

internal sealed partial class GalleryViewer
{
    // The footer covers the picture column. Its contents are measured against that
    // column, but their desired size cannot change the image's grid row.
    private sealed class OverlayFooterSlot : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            base.MeasureOverride(availableSize);
            return default;
        }
    }

    private readonly Panel _overlayFooterSlot = new OverlayFooterSlot { ZIndex = 10 };
    private readonly StackPanel _overlayFooter = new() { Name = "GalleryOverlayFooter", VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Stretch, Classes = { "gallery-footer-tips" }, IsVisible = false };
    private readonly StackPanel _overlayTransportHost = new()
    {
        Name = "GalleryOverlayTransportHost",
        Margin = new Thickness(WorkspaceMetrics.GalleryChromeGap, WorkspaceMetrics.Space4, WorkspaceMetrics.GalleryChromeGap, WorkspaceMetrics.Space4)
    };
    private readonly List<PointerFocusReclaim> _pointerFocusReclaims = new();
    private readonly HashSet<IPointer> _pressedPointers = new();
    private IPointer? _lastPointer;
    private long _lastOverlayActivity = Stopwatch.GetTimestamp();
    private bool _overlayActivityHeld;
    private bool _overlayHidden;
    private long? _lastIndicatorMotion;
    private long _indicatorExpiryArmedAt;
    private DispatcherTimer? _indicatorExpiryTimer;
    private Func<long>? _indicatorTimestampForTests;
    internal int IndicatorExpiryTimerStarts { get; private set; }
    private bool _keyboardInteraction;
    private PixelPoint? _lastPointerScreen;
    private bool _controlsHot, _postHot, _pointerInControls, _pointerInPost;
    private bool _pointerOnControlsIndicator, _pointerOnPostIndicator;
    private bool _hoverContextOpen;
    private PixelPoint? _postHoverDismissedAt;
    private long _lastPostActivity = Stopwatch.GetTimestamp();
    private bool _swallowRevealTap;
    private long? _revealPointerId;
    private bool _applyingOverlayPlacement;
    private int _controlsIdleHideMs = Config.ControlsIdleHideMsDefault;
    /// <summary>Idle time before the overlay controls hide ("Hide controls after"; the reader's navigation bar uses the same value).</summary>
    internal int ControlsIdleHideMs
    {
        get => _controlsIdleHideMs;
        set
        {
            int delay = Math.Clamp(value, Config.ControlsIdleHideMsMinimum, Config.ControlsIdleHideMsMaximum);
            if (_controlsIdleHideMs == delay) return;
            _controlsIdleHideMs = delay;
            _lastOverlayActivity = Stopwatch.GetTimestamp();
        }
    }
    private GalleryOverlayPlacement EffectiveOverlayPlacement => GalleryOverlayPlacement.Resolve(_playbackPreferences,
        _entry?.Kind == SavedMediaKind.Video && OperatingSystem.IsWindows(), _nativeOverlayActive, _nativeOverlayFallback);
    private bool OverlayControlsEffective => EffectiveOverlayPlacement.Controls;
    private bool PostOverlayEffective => EffectiveOverlayPlacement.PostContext;
    private bool WorkHoldsFooter => IsTagMode || _contextOpen;
    private Panel OverlayHost => _nativeOverlayActive ? _nativeVideoOverlay : _visualRoot;
    // F1: the floating footer and bottom edge handle share _body's Col 0 when in the managed root,
    // so they end cleanly before a full-height docked side panel in Col 2.
    private Panel FooterOverlayHost => _nativeOverlayActive ? _nativeVideoOverlay : (Panel?)_body ?? _visualRoot;
    // The splitter column supplies the shared gap when the dock and side panel sit alongside each other.
    private bool DockSharesColumnWithPanel => _contextOpen && !ContextOverPicture && !IsPictureOnlySlideshow
        && !(OverlayControlsEffective && _nativeOverlayActive);

    private bool HasGalleryPopup
    {
        get
        {
            TopLevel? mainTop = TopLevel.GetTopLevel(this);
            if (Commands.CommandRouter.HasOpenPopup((Control?)mainTop ?? this))
                return true;
            if (_nativeVideoOverlay != null && _nativeVideoOverlay.IsAttachedToVisualTree()
                && TopLevel.GetTopLevel(_nativeVideoOverlay) is { } overlayTop
                && !ReferenceEquals(overlayTop, mainTop)
                && Commands.CommandRouter.HasOpenPopup(overlayTop))
                return true;
            return HasAnchoredGalleryPopup(includePassive: false);
        }
    }

    private bool HasAnchoredGalleryPopup(bool includePassive) => HasAnchoredPopup(this, includePassive)
        || _nativeOverlayActive && _nativeVideoOverlay != null && _nativeVideoOverlay.IsAttachedToVisualTree()
            && HasAnchoredPopup(_nativeVideoOverlay, includePassive);

    private bool HasAnchoredPopup(Control root, bool includePassive)
    {
        if (TopLevel.GetTopLevel(root) is not { } top) return false;
        var opened = top.OpenedPopups;
        if (opened.Count == 0) return false;
        foreach (Popup popup in opened)
        {
            // Passive previews keep the footer awake like tooltips, without holding slideshow advance.
            if (!includePassive && (popup.Child is ToolTip || _video?.IsScrubPreview(popup) == true)) continue;
            if (popup.PlacementTarget is Control anchor
                && (ReferenceEquals(root, anchor) || root.IsVisualAncestorOf(anchor)))
                return true;
        }
        return false;
    }

    private bool HasGalleryCapture => _dragging || _pressedPointers.Count != 0 || _lastPointer?.Captured is Visual captured
        && (captured == this || this.IsVisualAncestorOf(captured) || captured == _nativeVideoOverlay || _nativeVideoOverlay.IsVisualAncestorOf(captured));

    private bool HasGalleryDialog
    {
        get
        {
            if (TopLevel.GetTopLevel(this) is not Window host) return false;
            var owned = host.OwnedWindows;
            if (owned.Count == 0) return false;
            foreach (Window window in owned)
            {
                if (window.IsVisible && !OwnsOverlayWindow(window) && !Views.Shortcuts.ShortcutsWindow.IsPassive(window))
                    return true;
            }
            return false;
        }
    }

    private bool IsGalleryWindowActive
    {
        get
        {
            if (TopLevel.GetTopLevel(this) is not Window host || !host.IsEnabled || !IsEffectivelyVisible || !IsEffectivelyEnabled) return false;
            return host.IsActive || _nativeOverlayActive && TopLevel.GetTopLevel(_nativeVideoOverlay) is Window overlay
                && overlay.IsActive && overlay.IsEnabled && overlay.IsVisible;
        }
    }

    // The window's part of "may the slideshow run": the surface is usable (main window enabled, gallery shown in it, not put away for the
    // reader) and, only with "Pause when MeowChan loses focus", the window has the focus. Without the setting, focus loss, minimise and
    // the tray (the window hidden) do not matter; the media inside the window keep their own chain of visibility (ShownInWindow).
    private bool SlideshowSurfaceUsable => _slideshowSurface && TopLevel.GetTopLevel(this) is Window { IsEnabled: true }
        && IsEffectivelyEnabled && ShownInWindow(this);
    private bool WindowHasFocus => _interactionAvailable && IsGalleryWindowActive;
    private bool SlideshowWindowAllows => GallerySlideshowWindowGate.Allows(_playbackPreferences.PauseOnFocusLoss, SlideshowSurfaceUsable, WindowHasFocus);

    /// <summary>Visible up to the window, whether the window itself is shown, minimised or hidden in the tray.</summary>
    private static bool ShownInWindow(Visual visual)
    {
        for (Visual? current = visual; current != null; current = current.GetVisualParent())
        {
            if (current is Window) return true;
            if (!current.IsVisible) return false;
        }
        return false;
    }

    // Called before the slideshow's hold is set: when the focus wait ends the shown medium starts a fresh period (like the tagging hold).
    private void ObserveSlideshowWindow()
    {
        if (_slideshow == null) return;
        if (_windowGate.Observe(_playbackPreferences.PauseOnFocusLoss, SlideshowSurfaceUsable, WindowHasFocus) && _slideshow.IsRunning)
            _slideshow.RenewAfterHold(_slideshowGeneration);
    }

    private bool CanRunSlideshow => !_viewerInteractionStopped && SlideshowWindowAllows && !HasGalleryDialog && !HasGalleryPopup
        && !_videoSuspended && (_playbackPreferences.PictureOnly || !SlideshowBlockedByPanel) && !_helpOpen && !IsFavoriteConfirmOpen && !_mediaFailed && !_sessionCancellation.IsCancellationRequested
        && _entry != null && _entry.Kind != SavedMediaKind.Other;

    private readonly Button _controlsEdgeIndicator = CreateEdgeIndicator(post: false);
    private readonly Button _postEdgeIndicator = CreateEdgeIndicator(post: true);

    // Overlaid in the media cell, never in an Auto footer row. A small visible
    // chevron retains a full 44px keyboard/touch target; keyboard focus adds a disc and ring (GalleryEdgeHandleVisual), not the glyph alone.
    internal static Button CreateEdgeIndicator(bool post)
    {
        var indicator = new Button
        {
            Name = post ? "GalleryPostEdgeIndicator" : "GalleryControlsEdgeIndicator",
            Width = 44, Height = 44, MinWidth = 44, MinHeight = 44,
            HorizontalAlignment = post ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            VerticalAlignment = post ? VerticalAlignment.Center : VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(WorkspaceMetrics.GalleryEdgeHandleInset), Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = true, FocusAdorner = null, IsVisible = false, ZIndex = 15,
            // Own the complete template: theme hover/pressed presenters must never
            // introduce a filled rectangle or white border around these hints.
            // The 44 DIP button around the chevron stays the pointer target.
            Template = new FuncControlTemplate<Button>((button, _) =>
            {
                IconGlyph chevron = MeowChan.Desktop.Controls.WorkspaceIcons.CreateChevron(
                    post ? MeowChan.Desktop.Controls.WorkspaceIcons.ChevronLeft : MeowChan.Desktop.Controls.WorkspaceIcons.ChevronUp);
                chevron.IsVisible = false;
                chevron.Opacity = 0;
                // The composed root keeps the complete transparent handle in the native hit-test map (a bare Path only owns its
                // stroked pixels, so the centre could fall through to the gallery surface) and draws the keyboard focus disc and ring (AX-03).
                return GalleryEdgeHandleVisual.Compose(button, chevron);
            })
        };
        var tip = new ToolTip();
        ToolTip.SetTip(indicator, tip);
        void RefreshLabel()
        {
            string label = EdgeIndicatorLabel(post);
            AutomationProperties.SetName(indicator, label);
            AutomationProperties.SetHelpText(indicator, label);
            tip.Content = label;
        }
        void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess()) RefreshLabel();
            else Dispatcher.UIThread.Post(() => { if (indicator.IsAttachedToVisualTree()) RefreshLabel(); });
        }
        indicator.AttachedToVisualTree += (_, _) => { Texts.Changed += OnLanguageChanged; RefreshLabel(); };
        indicator.DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
        RefreshLabel();
        return indicator;
    }

    private static string EdgeIndicatorLabel(bool post) => post
        ? Texts.T("gallery.overlay.showContext")
        : Texts.T("gallery.overlay.showControls");

    private bool HasSelectedPostText => _contextOpen && _contextPanel != null && GalleryTextSelectionTracker.HasSelection(_contextPanel);
    private bool HasSelectedControlsText => (_chrome != null && GalleryTextSelectionTracker.HasSelection(_chrome))
        || (_infoOverlay != null && GalleryTextSelectionTracker.HasSelection(_infoOverlay))
        || _video?.TransportControl is Control transport && GalleryTextSelectionTracker.HasSelection(transport);

    private void InitializeEdgeIndicators()
    {
        foreach (Button indicator in new[] { _controlsEdgeIndicator, _postEdgeIndicator })
        {
            indicator.GotFocus += (_, _) => UpdateEdgeIndicatorArtwork();
            indicator.LostFocus += (_, _) => UpdateEdgeIndicatorArtwork();
        }
        _controlsEdgeIndicator.AddHandler(PointerReleasedEvent, (_, _) => UpdateEdgeIndicatorArtwork(),
            RoutingStrategies.Bubble, handledEventsToo: true);
        _controlsEdgeIndicator.PointerCaptureLost += (_, _) => UpdateEdgeIndicatorArtwork();
        _controlsEdgeIndicator.Click += (_, e) =>
        {
            RevealOverlayControls();
            FocusRevealedPanel(_overlayFooter);
            e.Handled = true;
        };
        _postEdgeIndicator.Click += (_, e) =>
        {
            // Transient access, like the edge: do not persist a hover/open preference.
            OpenEdgePostContext();
            _lastPostActivity = Stopwatch.GetTimestamp();
            FocusRevealedPanel(_contextPanel);
            UpdateViewerInteractionTimer();
            e.Handled = true;
        };
    }

    private void OpenEdgePostContext()
    {
        // SetContextOpen also stops advancement. Stop it here without changing the
        // native playing/paused intent, even with the legacy PauseSlideshow default.
        PauseSlideshow(pauseVideo: false);
        SetContextOpen(true, notify: false, hover: true);
    }

    private void FocusRevealedPanel(Control panel)
    {
        var method = _keyboardInteraction ? NavigationMethod.Tab : NavigationMethod.Pointer;
        Control? target = panel.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled);
        if (target != null) target.Focus(method);
        else
        {
            bool keyboard = _keyboardInteraction;
            FocusGallerySurface();
            _keyboardInteraction = keyboard;
        }
    }

    private void UpdateEdgeIndicators()
    {
        if (_externalChrome) return;
        UpdateFilmstripPlacement();
        UpdateEdgeIndicatorPlacement();
    }

    private void UpdateEdgeIndicatorPlacement()
    {
        // Buttons have no native resources to Dispose. On stop/detach release their
        // parent and any tooltip popup; do not reparent them into a closing window.
        if (_viewerInteractionStopped)
        {
            _pointerOnControlsIndicator = _pointerOnPostIndicator = false;
            _lastIndicatorMotion = null;
            _indicatorExpiryArmedAt = 0;
            _indicatorExpiryTimer?.Stop();
            foreach (Button indicator in new[] { _controlsEdgeIndicator, _postEdgeIndicator })
            {
                ToolTip.SetIsOpen(indicator, false);
                indicator.IsVisible = false;
                if (indicator.Parent is Panel parent) parent.Children.Remove(indicator);
            }
            return;
        }
        // Same instances follow the controls into/out of the owned native overlay.
        // Unsupported native overlays expose docked controls, not unusable handles.
        MoveOverlayControl(_controlsEdgeIndicator, FooterOverlayHost);
        Grid.SetColumn(_controlsEdgeIndicator, 0); Grid.SetColumnSpan(_controlsEdgeIndicator, 1);
        Grid.SetRow(_controlsEdgeIndicator, 0); Grid.SetRowSpan(_controlsEdgeIndicator, 1);
        MoveOverlayControl(_postEdgeIndicator, OverlayHost);
        Grid.SetColumn(_postEdgeIndicator, 0); Grid.SetColumnSpan(_postEdgeIndicator, 1);
        Grid.SetRow(_postEdgeIndicator, 0); Grid.SetRowSpan(_postEdgeIndicator, 1);
        // The fallback puts row 0 above the native video, alongside the managed favorite and rating badges.
        MoveOverlayControl(_close, OverlayHost);
        Grid.SetRow(_close, 0); Grid.SetRowSpan(_close, 1);
        UpdateCornerChrome();
        bool post = !IsPictureOnlySlideshow && PostOverlayEffective && (!_contextOpen || _pointerOnPostIndicator) && _entry != null;
        bool postHadFocus = _postEdgeIndicator.IsKeyboardFocusWithin;
        _postEdgeIndicator.IsVisible = post;
        UpdateEdgeIndicatorArtwork();
        double transportInset = OverlayControlsEffective && _overlayFooter.IsVisible
            ? _overlayFooter.Bounds.Height + WorkspaceMetrics.GalleryChromeGap
            : !_nativeOverlayActive && _entry?.Kind == SavedMediaKind.Video ? _video?.TransportBottomInset ?? 0 : 0;
        double handleInset = WorkspaceMetrics.GalleryEdgeHandleInset;
        _postEdgeIndicator.Margin = new Thickness(handleInset, handleInset, handleInset, transportInset + handleInset);
        // A Tab reveal or placement change must not leave focus on a hidden handle.
        if (postHadFocus && !post)
        {
            if (_contextOpen) FocusRevealedPanel(_contextPanel);
            else FocusGallerySurface();
        }
    }

    private bool EdgeIndicatorArtworkVisible(Button indicator)
    {
        TimeSpan? age = _lastIndicatorMotion is long motion ? Stopwatch.GetElapsedTime(motion, IndicatorNow()) : null;
        return IsGalleryWindowActive && GalleryEdgeMotion.IsVisible(age, indicator.IsKeyboardFocusWithin);
    }

    private void UpdateEdgeIndicatorArtwork()
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        // The pressed button and its captured pointer identify a gesture on this handle.
        bool pressPending = _interactionAvailable && IsGalleryWindowActive && _controlsEdgeIndicator.IsPressed
            && _pressedPointers.Any(pointer => IsControlsHandleTarget(pointer.Captured));
        var controls = !IsPictureOnlySlideshow && (_overlayHidden || pressPending)
            ? GalleryControlsHandle.Resolve(OverlayControlsEffective, _overlayHidden, pressPending,
                EdgeIndicatorArtworkVisible(_controlsEdgeIndicator))
            : default;
        bool controlsHadFocus = _controlsEdgeIndicator.IsKeyboardFocusWithin;
        if (!controls.Present || !_overlayHidden) _pointerOnControlsIndicator = false;
        _controlsEdgeIndicator.IsHitTestVisible = controls.HitTest;
        SetEdgeIndicatorArtwork(_controlsEdgeIndicator, controls.Artwork);
        _controlsEdgeIndicator.IsVisible = controls.Present;
        if (controlsHadFocus && !controls.Present) FocusRevealedPanel(OverlayControlsEffective ? _overlayFooter : _chrome);

        bool postArtwork = EdgeIndicatorArtworkVisible(_postEdgeIndicator);
        SetEdgeIndicatorArtwork(_postEdgeIndicator, postArtwork);
        _postEdgeIndicator.IsHitTestVisible = _postEdgeIndicator.IsVisible && postArtwork;
    }

    private bool IsControlsHandleTarget(object? target) => target is Visual visual
        && (ReferenceEquals(visual, _controlsEdgeIndicator) || _controlsEdgeIndicator.IsVisualAncestorOf(visual));

    private void SetEdgeIndicatorArtwork(Button indicator, bool shown)
    {
        indicator.ApplyTemplate();
        if (indicator.GetVisualDescendants().OfType<IconGlyph>().FirstOrDefault() is not { } chevron) return;
        // Retire the hint's visual while keeping the handle available for keyboard focus
        // or a captured press. The same expiry updates both the controls and post hint.
        chevron.IsVisible = shown;
        chevron.Opacity = shown ? 1 : 0;
        if (ReferenceEquals(indicator, _controlsEdgeIndicator) && chevron.GetVisualParent() is Border face)
            face.Opacity = chevron.Opacity;
    }

    private void InitializeOverlayInteraction()
    {
        GalleryTextSelectionTracker.EnsureTracking();
        // Install once, on both managed roots. No OS hook and no duplicate control handlers.
        foreach (Control surface in new Control[] { this, _nativeVideoOverlay })
        {
            surface.AddHandler(PointerMovedEvent, OnOverlayPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.PointerEntered += OnOverlayPointerMovedOrExited;
            surface.PointerExited += OnOverlayPointerMovedOrExited;
            surface.AddHandler(GotFocusEvent, (_, e) =>
            {
                if (e.NavigationMethod == NavigationMethod.Pointer) _keyboardInteraction = false;
                else if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) _keyboardInteraction = true;
                if (!ReferenceEquals(e.Source, _controlsEdgeIndicator) && FooterHasFocus)
                {
                    if (_overlayHidden) RevealOverlayControls();
                    else UpdateViewerInteractionTimer();
                }
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            surface.AddHandler(PointerPressedEvent, OnOverlayPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(PointerReleasedEvent, OnOverlayPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(PointerCaptureLostEvent, OnOverlayPointerCaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
            // A click on any chrome control (toolbar, badges, fit and zoom, layout and "More") gives the keys back to the picture, never to the button.
            _pointerFocusReclaims.Add(PointerFocusReclaim.Attach(surface, ReclaimGallerySurface));
            surface.AddHandler(PointerWheelChangedEvent, OnOverlayPointerWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(TappedEvent, OnOverlayTap, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(DoubleTappedEvent, OnOverlayTap, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        InitializeEdgeIndicators();
        TransientPopupPolicy.GuardFooterToolTips(_overlayFooter);
        TransientPopupPolicy.GuardFooterToolTips(_dockStack);
        _overlayFooterSlot.Children.Add(_overlayFooter);
        _menuPausePlate.Child = _menuPauseText;
        _overlayFooterSlot.Children.Add(_menuPausePlate);
        _contextPanel.ZIndex = 20;
        _helpPanel.ZIndex = 30;
        _nativeVideoOverlay.Focusable = true;
        KeyboardNavigation.SetTabNavigation(_nativeVideoOverlay, KeyboardNavigationMode.Cycle);
        ActualThemeVariantChanged += (_, _) => ApplyOverlayBackgrounds();
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(this, ApplyOverlayBackgrounds);
        TopLevel? themeOwner = null;
        void OnThemeOwnerClassesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_overlayHighContrast != VideoPlayMark.IsHighContrast(this)) ApplyOverlayBackgrounds();
        }
        AttachedToVisualTree += (_, _) =>
        {
            themeOwner = TopLevel.GetTopLevel(this);
            if (themeOwner != null) themeOwner.Classes.CollectionChanged += OnThemeOwnerClassesChanged;
            ApplyOverlayBackgrounds();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (themeOwner != null) themeOwner.Classes.CollectionChanged -= OnThemeOwnerClassesChanged;
            themeOwner = null;
        };
        _overlayFooter.Children.Add(_overlayTransportHost);
        _overlayFooter.SizeChanged += (_, e) =>
        {
            UpdateEdgeIndicators();
            if (_contextOpen && _contextOverPicture && e.HeightChanged) LayoutContextPlacement();
        };
        _dockStack.SizeChanged += (_, _) =>
        {
            if (_contextOpen && _contextOverPicture) LayoutContextPlacement();
        };
    }

    private void ApplyOverlayPlacement()
    {
        if (_externalChrome || _terminalRetirement || _applyingOverlayPlacement || _slideshow == null || _chrome.Child == null) return;
        _applyingOverlayPlacement = true;
        try
        {
            bool overlay = OverlayControlsEffective;
            if (!overlay || !_playbackPreferences.AutoHideControls) _overlayHidden = false;
            if (!PostOverlayEffective && _hoverContextOpen) SetContextOpen(false, notify: false, hover: true);
            // Move the same controls, preserving their executors, values and subscriptions.
            // Empty Auto rows collapse, so this actually reclaims the media area.
            // The menu notice uses the non-measuring layer even when the controls are docked.
            MoveOverlayControl(_overlayFooterSlot, FooterOverlayHost);
            if (overlay)
            {
                MoveOverlayControl(_chrome, _overlayFooter);
                MoveOverlayControl(_infoOverlay, _overlayFooter);
                _video?.SetExternalTransportHost(_overlayTransportHost);
            }
            else
            {
                // Restore transport before detaching/hiding its overlay host, including a
                // Windows transparency failure. Never leave the usable controls on a hidden window.
                // GL2: docked, the dock hosts the video bar (above the tools); only the transparency fallback keeps it under the picture.
                if (!DockHostsTransport) _video?.SetExternalTransportHost(null);
                MoveOverlayControl(_chrome, _dockStack);
                MoveOverlayControl(_infoOverlay, _dockStack);
                Grid.SetColumn(_dockStack, 0); Grid.SetColumnSpan(_dockStack, 1);
                Grid.SetRow(_dockStack, _nativeOverlayFallback ? 2 : 1); Grid.SetRowSpan(_dockStack, 1);
                if (DockHostsTransport) _video?.SetExternalTransportHost(_dockTransportHost);
                // Keep the hidden footer parented. Removing it here would detach the
                // source ancestor while its chrome/transport transfers are still queued.
            }
            _overlayFooter.IsVisible = overlay && !_overlayHidden && !IsPictureOnlySlideshow;
            if (_video != null) _video.TransportControl.IsVisible = !IsPictureOnlySlideshow;
            _overlayFooter.IsHitTestVisible = _overlayFooter.IsVisible;
            _overlayTransportHost.IsVisible = overlay && _entry?.Kind == SavedMediaKind.Video && _video?.IsVisible == true;
            _overlayFallbackNotice.IsVisible = _nativeOverlayFallback
                && (_playbackPreferences.OverlayControls || _playbackPreferences.OverlayPostContext);
            ApplyOverlayBackgrounds();
            LayoutContext();
            ApplyChrome();
            UpdateFavoriteIndicators();
            RefreshPlaybackControls();
        }
        finally { _applyingOverlayPlacement = false; }
    }

    private void MoveOverlayControl(Control control, Panel target) => MoveOverlayControlAt(control, target, -1);

    // GL1: the same move at a place (the filmstrip is the first child of the dock); a separate name keeps the two-argument method's
    // signature, which the transfer smoke calls by reflection.
    private void MoveOverlayControlAt(Control control, Panel target, int index)
    {
        if (_terminalRetirement) return;
        Control? focused = control.IsKeyboardFocusWithin
            ? TopLevel.GetTopLevel(control)?.FocusManager?.GetFocusedElement() as Control : null;
        Action? restoreFocus = focused == null ? null : () =>
        {
            // Reparenting never activates another native window to recover focus.
            if (!_terminalRetirement && focused.IsAttachedToVisualTree()
                && TopLevel.GetTopLevel(control) is Window { IsActive: true }
                && focused.IsEffectivelyVisible && focused.IsEffectivelyEnabled)
                focused.Focus(_keyboardInteraction ? NavigationMethod.Tab : NavigationMethod.Pointer);
        };
        // Submit even when target is the actual parent: this may retarget a pending move.
        GalleryControlTransfer.Move(control, target, () => !_terminalRetirement
            && (!(ReferenceEquals(control, _controlsEdgeIndicator) || ReferenceEquals(control, _postEdgeIndicator))
                || !_viewerInteractionStopped), restoreFocus, index);
    }

    // The way back and the star stand at the top LEFT (Tom's rule of 14.11.), the panel at the right: it starts at the top and gives its
    // own head the room (its × stays at its right edge) as long as it does not reach the pair horizontally; a panel that does (a narrow
    // viewer, where it lies over most of the picture) starts below the top row of the way back and the star.
    private double TopRowPairWidth => StarLeftMargin + (_favoriteIndicator.IsVisible || _nativeFavoriteIndicator.IsVisible
        ? (_favoriteIndicator.Bounds.Width > 0 ? _favoriteIndicator.Bounds.Width : 44) : 0) + RatingBadgeShownWidth + WorkspaceMetrics.GalleryFloatingInset;

    private double PostPanelTopInset(double width, double rightMargin, double top)
    {
        double below = Math.Max(TopRowClearance, WorkspaceMetrics.GalleryFloatingInset
            + (_close != null && _close.Bounds.Height > 0 ? _close.Bounds.Height : WorkspaceMetrics.InputHeight)
            + WorkspaceMetrics.GalleryChromeGap);
        if (Bounds.Width <= 0 || !double.IsFinite(width)) return below;
        double left = Bounds.Width - rightMargin - width;
        return left < TopRowPairWidth + StarGap ? below - MediaSidebarHeader.TopInset : top;
    }

    private void LayoutContextPlacement()
    {
        if (_externalChrome || _terminalRetirement) return;
        // A compact Tags panel owns a column so neither the picture nor its footer can cover the editor.
        bool overlay = ContextOverPicture;
        _tagSurface?.UseCompactSidebarSpacing(UseCompactTagSidebar);
        if (overlay != _contextOverPicture) { _contextOverPicture = overlay; ApplyOverlayBackgrounds(); }
        else if (_footerSurfaceOpaque != FooterSurfaceOpaque) ApplyOverlayBackgrounds(); // the docked panel came or went under the footer
        MoveOverlayControl(_contextPanel, overlay ? OverlayHost : _body);
        bool wasContextVisible = _contextPanel.IsVisible;
        bool nextContextVisible = _contextOpen && !IsPictureOnlySlideshow;
        _contextPanel.IsVisible = nextContextVisible;
        if (nextContextVisible && !wasContextVisible)
            Motion.CompositionMotion.RevealDock(_contextPanel, Motion.DockEdge.Right);
        else if (!nextContextVisible && wasContextVisible)
            Motion.CompositionMotion.ResetDock(_contextPanel);
        double gap = WorkspaceMetrics.GalleryChromeGap;
        if (overlay)
        {
            _contextPanel.Width = ContextOverlayWidth;
            _contextPanel.HorizontalAlignment = HorizontalAlignment.Right;
            _contextPanel.VerticalAlignment = VerticalAlignment.Stretch;
            double transportInset = !_nativeOverlayActive && _entry?.Kind == SavedMediaKind.Video
                ? _video?.TransportBottomInset ?? 0 : 0;
            double footerHeight = OverlayControlsEffective
                ? (_overlayFooter is { IsVisible: true } ? _overlayFooter.Bounds.Height : 0)
                : (!_nativeOverlayActive && _dockStack is { IsVisible: true } ? _dockStack.Bounds.Height : 0);
            double bottomMargin = footerHeight > 0 ? footerHeight + gap : transportInset + gap;
            // Both the optional overlay and the narrow panel share the shared GalleryChromeGap and stay above whichever footer is shown.
            _contextPanel.Margin = new Thickness(gap, PostPanelTopInset(ContextOverlayWidth, gap, gap), gap, bottomMargin);
            Grid.SetColumn(_contextPanel, 0); Grid.SetColumnSpan(_contextPanel, 1);
            Grid.SetRow(_contextPanel, 0); Grid.SetRowSpan(_contextPanel, 1);
            ApplyPanelColumns(docked: false, top: 0, bottom: 0);
            // The handle at the panel's left edge: the splitter has no column to sit in while the panel lies over the picture.
            MoveOverlayControl(_overlayGrip, OverlayHost);
            _overlayGrip.Margin = new Thickness(0, _contextPanel.Margin.Top, _contextPanel.Margin.Right + ContextOverlayWidth, _contextPanel.Margin.Bottom);
            _overlayGrip.IsVisible = _contextPanel.IsVisible;
            Grid.SetRow(_overlayGrip, Grid.GetRow(_contextPanel)); Grid.SetColumn(_overlayGrip, 0);
        }
        else
        {
            _contextPanel.Width = double.NaN;
            _contextPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            _contextPanel.VerticalAlignment = VerticalAlignment.Stretch;
            // F1: full-height docked side panel spans all rows of _body (Col 2) and keeps the shared GalleryChromeGap
            // on top, right, and bottom; the splitter column supplies the same gap between picture/dock and panel,
            // so the panel bottom stays flush with the dock regardless of footer visibility or external native roots.
            _contextPanel.Margin = new Thickness(0, PostPanelTopInset(DockedContextWidth, gap, gap), gap, gap);
            Grid.SetColumn(_contextPanel, 2); Grid.SetColumnSpan(_contextPanel, 1);
            Grid.SetRow(_contextPanel, 0); Grid.SetRowSpan(_contextPanel, 3);
            ApplyPanelColumns(docked: _contextPanel.IsVisible, _contextPanel.Margin.Top, _contextPanel.Margin.Bottom);
            _overlayGrip.IsVisible = false;
        }
        _viewport.IsVisible = true; // The picture is never replaced by the panel.
        ApplyDockMargin();
        UpdateEdgeIndicators();
        UpdateFavoriteIndicators();
    }

    private void ApplyOverlayBackgrounds()
    {
        bool light = !Theming.ThemePreference.IsDark(ActualThemeVariant);
        // The overlay tone comes from the theme (Workspace.Overlay: warm in Light, blue-grey in Dark) with the translucency of
        // the former literals; the literal Light value was a cool white that did not match the warm palette.
        Color tone = this.TryFindResource("Workspace.Overlay", ActualThemeVariant, out object? resource) && resource is ISolidColorBrush brush
            ? brush.Color : light ? Color.FromRgb(239, 236, 230) : Color.FromRgb(27, 30, 34);
        _footerSurfaceOpaque = FooterSurfaceOpaque;
        _overlayHighContrast = VideoPlayMark.IsHighContrast(this);
        byte alpha = OverlaySurfaceAlpha(light, _footerSurfaceOpaque, _overlayHighContrast);
        var background = new SolidColorBrush(Color.FromArgb(alpha, tone.R, tone.G, tone.B));
        SetOverlayBackground(_chrome, OverlayControlsEffective, background);
        // V2: docked, the info line stands on the dock without a plate of its own; over the picture it keeps the translucent plate.
        _infoOverlay.Background = InfoLineBackground(OverlayControlsEffective, background);
        // The side panel contains text and chips whose contrast should be independent of the picture.
        SetOverlayBackground(_contextPanel, ContextOverPicture, new SolidColorBrush(tone));
        if (_video?.TransportControl is Border transport)
        {
            SetOverlayBackground(transport, OverlayControlsEffective, background);
            // GL2: in the dock the bar shares the tools' surface and inset (the dock's padding is its only inset); GL5b: the ".in-dock" class
            // of the dock's host gives the bar that padding (SetExternalTransportHost), so nothing is set here.
            transport.ClearValue(Border.PaddingProperty);
        }
        // Deliberately never set parent Opacity: text and controls remain fully opaque.
    }

    /// <summary>
    /// Alpha of the overlay footer's surface (toolbar and info line). Translucent over the picture; opaque while the side panel stands docked
    /// beside the picture, because the picture ends at the panel's edge and a translucent footer would show two different grounds
    /// (the picture left of the edge, the window right of it: a seam under the panel, Tom's review 06.12.2026).
    /// </summary>
    internal static byte OverlaySurfaceAlpha(bool light, bool panelDocked) => panelDocked ? (byte)255 : light ? (byte)238 : (byte)232;

    /// <summary>OS high-contrast disables translucent overlay chrome over imagery so foreground/background contrast stays deterministic.</summary>
    internal static byte OverlaySurfaceAlpha(bool light, bool panelDocked, bool highContrast) =>
        highContrast ? (byte)255 : OverlaySurfaceAlpha(light, panelDocked);

    private bool _footerSurfaceOpaque;
    private bool _overlayHighContrast;

    /// <summary>The footer is an overlay and the side panel is docked beside the picture (open, not laid over it).</summary>
    private bool FooterSurfaceOpaque => OverlayControlsEffective && _contextOpen && !_contextOverPicture && !IsPictureOnlySlideshow;

    internal bool IsFooterSurfaceOpaque => _footerSurfaceOpaque;

    internal static IBrush InfoLineBackground(bool overlay, IBrush overlayBackground) => overlay ? overlayBackground : Brushes.Transparent;

    private static void SetOverlayBackground(Border border, bool overlay, IBrush background)
    {
        if (overlay) border.Background = background;
        else border.ClearValue(Border.BackgroundProperty);
    }

    internal void FocusGallerySurface()
    {
        Control target = _nativeOverlayActive ? _nativeVideoOverlay : this;
        if (TopLevel.GetTopLevel(target) is Window { IsActive: true, IsEnabled: true })
            target.Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// The keys go back to the picture after a pointer action on the chrome (<see cref="PointerFocusReclaim"/>): the next Space, Enter, arrow or letter
    /// reaches playback and the gallery's shortcuts instead of pressing the control that was clicked. The pointer's focus (no keyboard cue), and nothing
    /// for a viewer that is stopping, hidden or in an inactive window.
    /// </summary>
    internal void ReclaimGallerySurface()
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        Control target = _nativeOverlayActive ? _nativeVideoOverlay : this;
        if (target.IsEffectivelyVisible && TopLevel.GetTopLevel(target) is Window { IsActive: true, IsEnabled: true })
            target.Focus(NavigationMethod.Pointer);
    }

    private void RestoreGallerySurfaceFocus()
    {
        if (WorkspaceFocusInput.IsKeyboard(WorkspaceFocusInput.Current)) FocusGallerySurface();
        else ReclaimGallerySurface();
    }

    private void RevealOverlayControls()
    {
        if (IsPictureOnlySlideshow) return;
        _lastOverlayActivity = Stopwatch.GetTimestamp();
        if (_overlayHidden) SetOverlayHidden(false);
        else UpdateCornerChrome();
        UpdateViewerInteractionTimer();
    }

    private void SetOverlayHidden(bool hidden)
    {
        _overlayHidden = hidden;
        bool visible = OverlayControlsEffective && !hidden && !IsPictureOnlySlideshow;
        _overlayFooter.IsVisible = _overlayFooter.IsHitTestVisible = visible;
        UpdateFilmstripVisibility(BuildChromePlan());
        UpdateEdgeIndicatorPlacement();
    }

    private void OnFooterWorkChanged()
    {
        _overlayActivityHeld = WorkHoldsFooter;
        RevealOverlayControls(); // restart the full interval when the last work surface closes
    }

    private void OnHostWindowActivated(object? sender, EventArgs e)
    {
        _lastOverlayActivity = Stopwatch.GetTimestamp();
        if (sender is Window window && ReferenceEquals(window, _nativeShortcutWindow))
            RequestNativeWindowFocus(window);
        QueueEntryFocus();
        RefreshBlurredBackdropEnvironment();
        UpdateViewerInteractionTimer();
    }

    /// <summary>
    /// For a command that opens something at a control of the footer (speed and layout menus, a button-only command): the controls come
    /// first, laid out, so the command never depends on whether they were hidden.
    /// </summary>
    private void RevealControlsForCommand()
    {
        if (_terminalRetirement || _viewerInteractionStopped || !OverlayControlsEffective || !_overlayHidden) return;
        RevealOverlayControls();
        if (this.IsAttachedToVisualTree()) UpdateLayout();
    }

    // M/U and the rating keys act on a picture that shows nothing of it while the controls are auto-hidden: the person sees the change.
    // A rating shows in the info line, so its feedback is the controls as on a mouse move; the favourite needs only its badge.
    private void RevealForRatingFeedback()
    {
        if (_terminalRetirement || _viewerInteractionStopped || !OverlayControlsEffective) return;
        RevealOverlayControls();
    }

    private bool RevealForKeyboard(KeyEventArgs e)
    {
        _keyboardInteraction = true;
        // Keep the hovered panel open until its toggle handles the key. Dismissing it
        // on key down would make the button's subsequent click open it again.
        if (_hoverContextOpen && !_contextPanel.IsKeyboardFocusWithin && !HasGalleryPopup
            && !(_contextToggle.IsKeyboardFocusWithin && e.Key is (Key.Space or Key.Enter))
            && !CommandBindings.Matches(e, "gallery.context-toggle"))
            SetContextOpen(false, notify: false, hover: true);
        // This is an observation, never an input gate. The first command and every
        // repeat must reach the existing gallery/native-control routing immediately.
        // Escape likewise stays entirely with the shell/help/context hierarchy.
        if (GalleryEdgeKeyboard.ShouldReveal(e)) RevealOverlayControls();
        return false;
    }

    private void RememberPointer(object? sender, PointerEventArgs e)
    {
        // Window teardown can dispatch PointerExited after Stop and while the
        // presentation source is being disposed. Never reacquire pointer state
        // or touch coordinate transforms for a retired/detached viewer.
        if (_terminalRetirement || _viewerInteractionStopped) return;
        _lastPointer = e.Pointer;
        if (sender is Control surface && surface.IsAttachedToVisualTree())
            _lastPointerScreen = surface.PointToScreen(e.GetPosition(surface));
        RefreshHoverGeometryAtPointer(e is PointerPressedEventArgs && e.Pointer.Type != PointerType.Mouse);
    }

    private void RefreshHoverGeometry() => RefreshHoverGeometryAtPointer(contactPress: false);

    private void RefreshHoverGeometryAtPointer(bool contactPress)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        bool wasControls = _controlsHot || _pointerInControls || _pointerOnControlsIndicator;
        bool wasPost = _postHot || _pointerInPost || _pointerOnPostIndicator;
        _controlsHot = _postHot = _pointerInControls = _pointerInPost = false;
        _pointerOnControlsIndicator = _pointerOnPostIndicator = false;
        // A fresh touch/pen press provides a position without moving the mouse hover target.
        if ((HasCurrentGalleryPointer || contactPress && IsGalleryWindowActive && _interactionAvailable)
            && _lastPointerScreen is PixelPoint pixel)
        {
            Control surface = _nativeOverlayActive ? _nativeVideoOverlay : _body;
            // A closed TopLevel may remain in the parent chain after its
            // presentation source is gone. Coordinate APIs require attachment,
            // not merely a discoverable window ancestor.
            bool Inside(Control panel) => panel.IsEffectivelyVisible && panel.IsAttachedToVisualTree()
                && new Rect(panel.Bounds.Size).Contains(panel.PointToClient(pixel));
            // Count the actual transport even in docked/native-fallback placement.
            // Its volume/loop controls can sit in the right strip above the bottom band.
            _pointerInControls = Inside(_overlayFooter) || Inside(_chrome) || Inside(_infoOverlay)
                || _video?.TransportControl is Control transport && Inside(transport);
            _pointerInPost = Inside(_contextPanel);
            _pointerOnControlsIndicator = _overlayHidden && Inside(_controlsEdgeIndicator);
            _pointerOnPostIndicator = Inside(_postEdgeIndicator);
            if (surface.IsAttachedToVisualTree())
            {
                var hit = GalleryEdgeHit.At(surface.PointToClient(pixel), surface.Bounds.Size)
                    .WithoutPanelOverlap(_pointerInControls, _pointerInPost,
                        _pointerOnControlsIndicator || _pointerOnPostIndicator);
                _controlsHot = hit.Controls; _postHot = hit.Post;
            }
        }
        long now = Stopwatch.GetTimestamp();
        if (_controlsHot || _pointerInControls || _pointerOnControlsIndicator || wasControls) _lastOverlayActivity = now;
        if (_postHot || _pointerInPost || _pointerOnPostIndicator || wasPost) _lastPostActivity = now;
        // Revealing the footer moves the post handle. A layout tick at the
        // dismissal pixel is not a pointer exit, even if the handle moved away.
        if (!_postHot && !_pointerInPost && !_pointerOnPostIndicator && _lastPointerScreen != _postHoverDismissedAt)
            _postHoverDismissedAt = null;
        RefreshFilmstripHover();
    }

    // A screen coordinate is only a sample, never proof that the pointer is still here.
    // Avalonia clears IsPointerOver on a native window leave even when no final move arrives.
    private bool HasCurrentGalleryPointer => IsGalleryWindowActive && _interactionAvailable
        && (IsPointerOver || _nativeOverlayActive && _nativeVideoOverlay.IsPointerOver);

    private bool PostInteractionHolds => _contextPanel.IsKeyboardFocusWithin || _panelSplitter.IsKeyboardFocusWithin
        || _overlayGrip.IsKeyboardFocusWithin || HasSelectedPostText;

    private void ReleaseTransientOverlays(bool keepInteraction = false)
    {
        if (_controlsHot || _pointerInControls || _pointerOnControlsIndicator || _pointerInFilmstrip)
            _lastOverlayActivity = Stopwatch.GetTimestamp();
        if (!HasCurrentGalleryPointer) _lastPointerScreen = _postHoverDismissedAt = null;
        _decisionRow?.Preview(null);
        _postDecision?.Preview(null);
        _lastCornerMotion = _lastFavoriteFlash = null;
        _controlsHot = _postHot = _pointerInControls = _pointerInPost = false;
        _pointerOnControlsIndicator = _pointerOnPostIndicator = false;
        _pointerInFilmstrip = _filmstripTopHot = false;
        _lastIndicatorMotion = null;
        _indicatorExpiryArmedAt = 0;
        _indicatorExpiryTimer?.Stop();
        if (_hoverContextOpen && !(keepInteraction && (PostInteractionHolds || HasGalleryCapture)))
            SetContextOpen(false, notify: false, hover: true);
        if (_filmstripPeek && !(keepInteraction && _filmstrip.IsKeyboardFocusWithin))
        {
            _filmstripPeek = false;
            UpdateFilmstripPlacement();
        }
        foreach (Button indicator in new[] { _controlsEdgeIndicator, _postEdgeIndicator })
        {
            ToolTip.SetIsOpen(indicator, false);
            indicator.IsHitTestVisible = false;
        }
        UpdateEdgeIndicatorArtwork();
        UpdateCornerChrome();
    }

    private bool KeyboardPanelFocus => _keyboardInteraction && (_overlayFooter.IsKeyboardFocusWithin
        || _chrome.IsKeyboardFocusWithin || _infoOverlay.IsKeyboardFocusWithin
        || _contextPanel.IsKeyboardFocusWithin || _video?.TransportControl.IsKeyboardFocusWithin == true);

    // Real mouse motion anywhere over the gallery (the managed root and the transparent native overlay both feed this) shows the auto-hidden
    // controls, like the bottom edge does, and keeps them while the mouse keeps moving; they hide after "Hide controls after".
    private void RevealControlsOnMotion()
    {
        if (_terminalRetirement || _viewerInteractionStopped || !OverlayControlsEffective) return;
        // The guards come first: motion over a gallery that is not the active, usable surface (another window has the focus, a dialog or popup is over it,
        // a drag or a selection is under way) is not activity of the controls, so it neither shows them nor renews the clock that hides them again.
        bool mayReveal = GalleryEdgeHover.MotionMayReveal(IsGalleryWindowActive, _interactionAvailable, HasGalleryDialog || HasGalleryPopup,
            HasGalleryCapture,
            HasSelectedPostText || HasSelectedControlsText, KeyboardPanelFocus, _helpOpen);
        switch (GalleryEdgeHover.MotionEffect(mayReveal, _overlayHidden))
        {
            case GalleryMotionEffect.RenewClock: _lastOverlayActivity = Stopwatch.GetTimestamp(); break;
            case GalleryMotionEffect.Reveal: RevealOverlayControls(); break;
        }
    }

    private void RevealHoveredPanels() => RevealPanelsAtPointer(allowControlsContact: false);

    private void RevealPanelsAtPointer(bool allowControlsContact)
    {
        if (_terminalRetirement || _viewerInteractionStopped || IsPictureOnlySlideshow) return;
        // Ordinary motion should neither reveal chrome nor scan every popup in the shell.
        // An actionable handle takes its own click. The idle handle still extends the bottom reveal zone.
        bool controls = _controlsHot || _pointerOnControlsIndicator && !_controlsEdgeIndicator.IsHitTestVisible && !_pointerInPost;
        bool post = _postHot || _pointerOnPostIndicator && !_contextOpen && !_pointerInControls;
        if (!controls && !post) { UpdateViewerInteractionTimer(); return; }
        if (!IsGalleryWindowActive || !_interactionAvailable || HasGalleryDialog || HasGalleryPopup) return;
        // A pan/seek drag or focused keyboard task is not a request to open another panel.
        bool captured = HasGalleryCapture;
        if (!GalleryEdgeHover.CanReveal(captured && !allowControlsContact,
            HasSelectedPostText || HasSelectedControlsText, KeyboardPanelFocus, _helpOpen)) return;
        if (controls && _overlayHidden && OverlayControlsEffective) RevealOverlayControls();
        if (post && !captured && PostOverlayEffective && !_contextOpen && _postHoverDismissedAt == null && _entry != null)
            OpenEdgePostContext();
        UpdateViewerInteractionTimer();
    }

    private static readonly TimeSpan IndicatorEarlyTickTolerance = TimeSpan.FromMilliseconds(50);

    private long IndicatorNow() => _indicatorTimestampForTests?.Invoke() ?? Stopwatch.GetTimestamp();

    private void RecordIndicatorMotion(long now)
    {
        _lastIndicatorMotion = now;
        if (_indicatorExpiryTimer == null)
        {
            _indicatorExpiryTimer = new DispatcherTimer { Interval = GalleryEdgeMotion.Lifetime };
            _indicatorExpiryTimer.Tick += OnIndicatorExpiry;
        }
        if (!_indicatorExpiryTimer.IsEnabled)
        {
            _indicatorExpiryArmedAt = now;
            _indicatorExpiryTimer.Interval = GalleryEdgeMotion.Lifetime;
            _indicatorExpiryTimer.Start();
            IndicatorExpiryTimerStarts++;
        }
    }

    private void OnOverlayPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        PixelPoint? previous = _lastPointerScreen;
        RememberPointer(sender, e);
        if (e.Pointer.Type == PointerType.Mouse && _lastPointerScreen is PixelPoint current
            && previous != current)
        {
            // A real mouse move is an input-modality transition even when Avalonia
            // keeps keyboard focus on the last playback action. Without clearing the
            // modality here, KeyboardPanelFocus rejects this motion as a keyboard task
            // and the hidden controls never receive the production center-reveal path.
            _keyboardInteraction = false;
            RecordIndicatorMotion(IndicatorNow());
            RevealCorner(); // clean media while idle, the way back and the star return with the mouse
            if (!IsControlsHandleTarget(e.Source)) RevealControlsOnMotion();
        }
        RevealHoveredPanels();
        UpdateEdgeIndicators();
    }

    private void OnIndicatorExpiry(object? sender, EventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        if (_indicatorExpiryTimer is { } timer)
        {
            timer.Stop();
            if (_lastIndicatorMotion is long motion)
            {
                TimeSpan elapsed = Stopwatch.GetElapsedTime(motion, IndicatorNow());
                TimeSpan remaining = GalleryEdgeMotion.Lifetime - elapsed;
                bool renewedSinceArm = motion > _indicatorExpiryArmedAt;
                if ((renewedSinceArm && remaining > TimeSpan.FromMilliseconds(1))
                    || (!renewedSinceArm && remaining > IndicatorEarlyTickTolerance))
                {
                    TimeSpan nextInterval = remaining > GalleryEdgeMotion.Lifetime ? GalleryEdgeMotion.Lifetime : remaining;
                    _indicatorExpiryArmedAt = motion;
                    timer.Interval = nextInterval;
                    timer.Start();
                    IndicatorExpiryTimerStarts++;
                    return;
                }
            }
        }
        // A one-shot tick may arrive fractionally early. Clear deterministically
        // rather than retaining artwork with no remaining expiry callback.
        _lastIndicatorMotion = null;
        _indicatorExpiryArmedAt = 0;
        UpdateEdgeIndicatorArtwork();
        RefreshHoverGeometry();
    }

    private void OnOverlayPointerMovedOrExited(object? sender, PointerEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        // Exit can also mean that a newly shown child replaced the hit-test target.
        // Keep actual screen geometry instead of treating every routed exit as leaving
        // the gallery (which made a bottom-edge reveal immediately disappear again).
        if (!HasCurrentGalleryPointer)
        {
            _pressedPointers.RemoveWhere(pointer => pointer.Captured == null);
            if (!HasGalleryPopup && !HasAnchoredGalleryPopup(includePassive: true))
                ReleaseTransientOverlays(keepInteraction: IsGalleryWindowActive);
            UpdateViewerInteractionTimer();
            return;
        }
        RememberPointer(sender, e);
        RevealHoveredPanels();
        UpdateEdgeIndicators();
        UpdateViewerInteractionTimer();
    }

    private void OnOverlayPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        _keyboardInteraction = false;
        bool hidden = _overlayHidden, postWasOpen = _contextOpen;
        bool contact = e.Pointer.Type != PointerType.Mouse;
        // Ignore the new contact's implicit capture when it begins in the bottom reveal zone.
        bool allowControlsContact = contact && !HasGalleryCapture;
        RememberPointer(sender, e);
        if (contact) RevealCorner(); // a touch has no motion to bring the pair back
        RevealPanelsAtPointer(allowControlsContact);
        _pressedPointers.Add(e.Pointer);
        if (!e.Handled && ReferenceEquals(e.Source, _nativeVideoOverlay)) _nativeVideoOverlay.Focus(NavigationMethod.Pointer);
        if (e.Handled || !(hidden && !_overlayHidden || !postWasOpen && _hoverContextOpen)) return;
        // A touch/click in a reveal strip opens its panel, not an underlying media action.
        _revealPointerId = e.Pointer.Id; _swallowRevealTap = true; e.Handled = true;
    }
    private void OnOverlayPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        _pressedPointers.Remove(e.Pointer);
        _lastOverlayActivity = Stopwatch.GetTimestamp();
        if (_revealPointerId != e.Pointer.Id) return;
        e.Handled = true;
        Dispatcher.UIThread.Post(() => { _revealPointerId = null; _swallowRevealTap = false; }, DispatcherPriority.Background);
    }
    private void OnOverlayPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        if (_pressedPointers.Remove(e.Pointer) && _revealPointerId == e.Pointer.Id)
        {
            _revealPointerId = null;
            _swallowRevealTap = false;
        }
        _lastOverlayActivity = _lastPostActivity = Stopwatch.GetTimestamp();
        UpdateViewerInteractionTimer();
    }
    private void OnOverlayPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        bool hidden = _overlayHidden, postWasOpen = _contextOpen;
        RememberPointer(sender, e);
        RevealHoveredPanels();
        if (hidden && !_overlayHidden || !postWasOpen && _hoverContextOpen) e.Handled = true;
    }
    private void OnOverlayTap(object? sender, TappedEventArgs e)
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        if (_swallowRevealTap) e.Handled = true;
    }

    private bool FooterHasFocus => _overlayFooter.IsKeyboardFocusWithin || _chrome.IsKeyboardFocusWithin
        || _infoOverlay.IsKeyboardFocusWithin || _contextPanel.IsKeyboardFocusWithin || _panelSplitter.IsKeyboardFocusWithin
        || _overlayGrip.IsKeyboardFocusWithin
        || _filmstrip.IsKeyboardFocusWithin || _video?.TransportControl.IsKeyboardFocusWithin == true
        || _postEdgeIndicator.IsKeyboardFocusWithin || _close.IsKeyboardFocusWithin
        || _favoriteIndicator.IsKeyboardFocusWithin || _nativeFavoriteIndicator.IsKeyboardFocusWithin;

    private void ObserveFooterActivity(long now, bool active, bool captured, bool popup)
    {
        if (IsPictureOnlySlideshow || !OverlayControlsEffective || !_playbackPreferences.AutoHideControls) return;
        // The top-edge peek can expose just the filmstrip while the footer is hidden.
        bool filmstripHoldsFooter = FilmstripHolds && (!_filmstripPeek || !_overlayHidden);
        var activity = new GalleryOverlayActivity(OverlayControlsEffective, _playbackPreferences.AutoHideControls,
            _interactionAvailable, active, FooterHasFocus, captured || _video?.IsSeekInteracting == true, popup,
            WorkHoldsFooter || IsFavoriteConfirmOpen || HasSelectedPostText || HasSelectedControlsText,
            Hovered: _overlayFooter.IsPointerOver || _controlsHot || _pointerInControls || _pointerInPost
                || _pointerOnControlsIndicator || _pointerOnPostIndicator || _panelSplitter.IsPointerOver || _overlayGrip.IsPointerOver || filmstripHoldsFooter
                || _close.IsPointerOver || _favoriteIndicator.IsPointerOver || _nativeFavoriteIndicator.IsPointerOver || RatingBadgePointerOver);
        bool canHide = activity.CanHideAfterHold(now, _controlsIdleHideMs, ref _lastOverlayActivity, ref _overlayActivityHeld);
        if (_overlayHidden && active && _interactionAvailable && activity.InUse) SetOverlayHidden(false);
        else if (!_overlayHidden && canHide) SetOverlayHidden(true);
    }

    private void OnViewerInteractionTick()
    {
        if (_terminalRetirement || _viewerInteractionStopped) return;
        MarkVisibleImageReady();
        bool active = IsGalleryWindowActive;
        // Capture can move through an overlay popup whose visual route bypasses the gallery.
        // Reconcile those presses here as well as on routed release/capture loss.
        if (active) _pressedPointers.RemoveWhere(pointer => pointer.Captured == null);
        else _pressedPointers.Clear();
        bool popup = HasGalleryPopup || HasGalleryDialog || _helpOpen;
        bool footerPopup = popup || HasAnchoredGalleryPopup(includePassive: true) || _video?.IsVolumePopupOpen == true;
        if (!footerPopup && (!active || !HasCurrentGalleryPointer && !_keyboardInteraction))
            ReleaseTransientOverlays(keepInteraction: active);
        bool captured = HasGalleryCapture;
        // In the tagging mode the tag panel does not stop the slideshow; it holds it while it is worked in (UpdateTaggingHold renews the
        // shown medium's period when that ends, so the medium just tagged is never skipped).
        bool tagHold = UpdateTaggingHold();
        bool reading = _helpOpen || SlideshowBlockedByPanel || tagHold || IsFavoriteConfirmOpen || _keyboardInteraction && _infoOverlay.IsKeyboardFocusWithin;
        RefreshHoverGeometry();
        RevealHoveredPanels();
        UpdateCornerChrome(); // the pair's own reveal window may have run out
        if (_hoverContextOpen && !_postHot && !_pointerInPost && !_pointerOnPostIndicator && !captured && !footerPopup
            && !PostInteractionHolds
            && Stopwatch.GetElapsedTime(_lastPostActivity) >= TimeSpan.FromMilliseconds(500))
            SetContextOpen(false, notify: false, hover: true);
        ObserveSlideshowWindow();
        UpdateSlideshowInteraction(!SlideshowWindowAllows || popup || reading || captured
            || _sessionCancellation.IsCancellationRequested);
        if (_lastRunning != _slideshow.IsRunning || _shownSlideshowStatus != CurrentSlideshowStatus) RefreshPlaybackControls();
        _slideshowToggle.IsEnabled = _slideshow.IsRunning || CanRunSlideshow && !_navigationPending;
        ObserveFooterActivity(Stopwatch.GetTimestamp(), active, captured, footerPopup);
        // Diagnostics never reveal or pin controls. Real capture/selection/dialog
        // holds above remain independent of media readiness and failure reporting.
        UpdateViewerInteractionTimer();
    }
}

/// <summary>
/// Tracks controls with non-empty text selection per dispatcher so per-pixel pointer guards
/// preserve selection protection (including when overlay controls are already visible) without
/// walking visual subtrees on every mouse move.
/// </summary>
internal static class GalleryTextSelectionTracker
{
    private static readonly ConditionalWeakTable<Dispatcher, List<WeakReference<Control>>> Selected = new();
    private static readonly ConditionalWeakTable<TopLevel, object> Seeded = new();
    private static readonly object SeedMarker = new();

    /// <summary>Full visual-tree selection scans (diagnostics and tests): initial seed per top level or detached fallback.</summary>
    internal static int TreeWalks { get; set; }

    static GalleryTextSelectionTracker()
    {
        SelectableTextBlock.SelectionStartProperty.Changed.AddClassHandler<SelectableTextBlock>(
            (text, _) => Track(text, text.SelectionStart != text.SelectionEnd));
        SelectableTextBlock.SelectionEndProperty.Changed.AddClassHandler<SelectableTextBlock>(
            (text, _) => Track(text, text.SelectionStart != text.SelectionEnd));
        TextBox.SelectionStartProperty.Changed.AddClassHandler<TextBox>(
            (box, _) => Track(box, box.SelectionStart != box.SelectionEnd));
        TextBox.SelectionEndProperty.Changed.AddClassHandler<TextBox>(
            (box, _) => Track(box, box.SelectionStart != box.SelectionEnd));
    }

    internal static void EnsureTracking() { }

    internal static bool HasSelection(Control root)
    {
        if (!root.IsEffectivelyVisible) return false;
        EnsureTracking();
        TopLevel? top = TopLevel.GetTopLevel(root);
        if (top == null)
        {
            TreeWalks++;
            return GalleryEdgeHover.HasSelection(root);
        }
        if (!Seeded.TryGetValue(top, out _))
        {
            Seeded.AddOrUpdate(top, SeedMarker);
            SeedTopLevel(top);
        }
        if (!Selected.TryGetValue(root.Dispatcher, out List<WeakReference<Control>>? controls) || controls.Count == 0)
            return false;
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            if (!controls[i].TryGetTarget(out Control? control) || !StillHasSelection(control))
            {
                controls.RemoveAt(i);
                continue;
            }
            if (control.IsEffectivelyVisible && (ReferenceEquals(control, root) || root.IsVisualAncestorOf(control)))
                return true;
        }
        return false;
    }

    private static void SeedTopLevel(TopLevel top)
    {
        TreeWalks++;
        foreach (Visual visual in top.GetVisualDescendants())
        {
            if (visual is Control control && StillHasSelection(control))
                Track(control, selected: true);
        }
    }

    private static bool StillHasSelection(Control control) => control switch
    {
        SelectableTextBlock text => text.SelectionStart != text.SelectionEnd,
        TextBox box => box.SelectionStart != box.SelectionEnd,
        _ => false
    };

    private static void Track(Control control, bool selected)
    {
        List<WeakReference<Control>> controls = Selected.GetOrCreateValue(control.Dispatcher);
        controls.RemoveAll(entry => !entry.TryGetTarget(out Control? target) || ReferenceEquals(target, control));
        if (selected) controls.Add(new WeakReference<Control>(control));
    }
}
