using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    // Avalonia.Native reports state through this callback as well as through
    // managed WindowState assignments. Only the latter express a new request.
    internal sealed class FullscreenWindowStateFeedback(Action<WindowState>? originalCallback)
    {
        internal Action<WindowState>? OriginalCallback { get; } = originalCallback;
        private int _nativeCallbackDepth;

        internal void OnNativeStateChanged(WindowState state)
        {
            ++_nativeCallbackDepth;
            try { OriginalCallback?.Invoke(state); }
            finally { --_nativeCallbackDepth; }
        }

        internal bool IsExplicitNormalRestore(WindowState previous, WindowState current, bool restoringFullscreen) =>
            _nativeCallbackDepth == 0 && !restoringFullscreen
            && previous == WindowState.Maximized && current == WindowState.Normal;
    }

    private FullscreenWindowStateFeedback? _fullscreenWindowStateFeedback;
    internal sealed record FullscreenOrigin(WindowState State, Size Client, PixelPoint Position, PixelRect? Monitor, Size Decoration)
    {
        // The destination can become Normal without changing which native exit
        // frames are eligible for repair. Record copies retain this provenance.
        internal bool RestoredFromMaximized { get; } = State == WindowState.Maximized;

        internal FullscreenOrigin WithNormalRequest() => this with { State = WindowState.Normal };

        internal bool ShouldRepairExitFrame(Size client, IReadOnlyCollection<Size> staleClients, bool maximizePending) =>
            !RestoredFromMaximized || !maximizePending && ShouldRepairKnownMaximizedExitFrame(client, Client, staleClients);
    }
    private FullscreenOrigin? _fullscreenOrigin;
    private Size _lastNormalClient = new(1380, 850);
    private PixelPoint _lastNormalPosition;
    private bool _restoringFullscreen;
    private Control? _helpOrigin;
    private Size _normalDecoration;
    private Size? _fullscreenRestoreClient;
    private Size _fullscreenRestoreFromClient;
    private bool _fullscreenCorrectionQueued;
    // Cocoa can acknowledge an Enter after Avalonia has accepted an early Exit.
    // Keep the intended destination until a later native FullScreen report can be corrected.
    private FullscreenOrigin? _fullscreenExitIntent;
    private string? _fullscreenExitMode;
    private bool _fullscreenExitRepairQueued;
    private bool _fullscreenExitRepairConsumed;
    private bool _fullscreenExitSizeCorrectionQueued;
    private readonly List<Size> _fullscreenExitStaleNativeClients = new();
    private int _fullscreenExitGeneration;
    private int _fullscreenRestoreGeneration;
    private bool _applyingFullscreenRestoreGeometry;
    private Size? _fullscreenRestoreRequestedClient;
    private Size? _fullscreenMaximizeRestoreClient;
    private bool _fullscreenMaximizeRestoreQueued;
    private bool _fullscreenMaximizeSizeCorrectionQueued;
    private bool _fullscreenMaximizeRestoreCancelled;
    private (FullscreenOrigin Origin, int Generation)? _linuxFullscreenNormalRestore;
    private Size _fullscreenMaximizeRestoreDecoration;
    private readonly bool _traceFullscreen = Environment.GetEnvironmentVariable("MEOWCHAN_FULLSCREEN_TRACE") == "1";
    private int _fullscreenTraceCount;

    private void TraceFullscreen(string step)
    {
        if (!_traceFullscreen || _fullscreenTraceCount++ >= 256) return;
        Console.Error.WriteLine($"FULLSCREEN TRACE {DateTime.UtcNow:HH:mm:ss.fff} {step}; state={WindowState}; client={ClientSize}; frame={FrameSize}; requested={Width}x{Height}; "
            + $"origin={_fullscreenOrigin?.State}/{_fullscreenOrigin?.Client}; intent={_fullscreenExitIntent?.State}/{_fullscreenExitIntent?.Client}; "
            + $"restore={_restoringFullscreen}/{_fullscreenRestoreGeneration}; requested-restore={_fullscreenRestoreRequestedClient}; "
            + $"expected={_fullscreenRestoreClient}; from={_fullscreenRestoreFromClient}; pending-max={_fullscreenMaximizeRestoreClient}/{_fullscreenMaximizeRestoreQueued}/{_fullscreenMaximizeSizeCorrectionQueued}/{_fullscreenMaximizeRestoreCancelled}; repair={_fullscreenExitRepairQueued}/{_fullscreenExitRepairConsumed}/{_fullscreenExitSizeCorrectionQueued}; exit-generation={_fullscreenExitGeneration}; mode={_config.WorkspaceMode}.");
    }

    /// <summary>The theme to switch to, or null when the app already requests it.</summary>
    internal static Avalonia.Styling.ThemeVariant? ThemeChangeNeeded(Avalonia.Styling.ThemeVariant? current, Avalonia.Styling.ThemeVariant next)
        => Equals(current ?? Avalonia.Styling.ThemeVariant.Default, next) ? null : next;

    internal static Avalonia.Styling.ThemeVariant ThemeForPreference(string theme) =>
        MeowChan.Desktop.Theming.ThemePreference.Variant(theme);

    private void InitializeShellPresentation()
    {
        if (OperatingSystem.IsMacOS() && PlatformImpl is { } platform)
        {
            _fullscreenWindowStateFeedback = new(platform.WindowStateChanged);
            platform.WindowStateChanged = _fullscreenWindowStateFeedback.OnNativeStateChanged;
        }
        InitializeShortcutRouting();
        AddHandler(KeyDownEvent, OnShellKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnShellKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnShellPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        Activated += OnFullscreenActivated;
        Deactivated += OnShellDeactivated;
        PositionChanged += OnShellPositionChanged;
        Resized += OnFullscreenRestoreResized;
        PropertyChanged += OnFullscreenStateChanged;
        WorkspaceTitleBarFrame.PropertyChanged += OnFullscreenHeaderVisibilityChanged;
        Screens.Changed += OnShellScreensChanged;
        FullscreenButton.Click += (_, _) => ToggleFullscreen();
        ShellHelpClose.Click += (_, _) => DismissShellHelp();
        ShortcutHelpMenuItem.Click += (_, _) => ShowShellHelp();
        RefreshShellCommands();
    }

    private void DisposeShellPresentation()
    {
        if (_fullscreenWindowStateFeedback is { } feedback && PlatformImpl is { } platform
            && platform.WindowStateChanged == feedback.OnNativeStateChanged)
            platform.WindowStateChanged = feedback.OriginalCallback;
        _fullscreenWindowStateFeedback = null;
        DisposeShortcutRouting();
        RemoveHandler(KeyDownEvent, OnShellKeyDown);
        RemoveHandler(KeyUpEvent, OnShellKeyUp);
        RemoveHandler(PointerPressedEvent, OnShellPointerPressed);
        Activated -= OnFullscreenActivated;
        Deactivated -= OnShellDeactivated;
        PositionChanged -= OnShellPositionChanged;
        Resized -= OnFullscreenRestoreResized;
        PropertyChanged -= OnFullscreenStateChanged;
        WorkspaceTitleBarFrame.PropertyChanged -= OnFullscreenHeaderVisibilityChanged;
        Screens.Changed -= OnShellScreensChanged;
        _linuxFullscreenNormalRestore = null;
        ClearFullscreenExitIntent();
    }

    private void OnShellPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (WindowState == WindowState.Normal && _fullscreenOrigin == null && !_restoringFullscreen)
            { _lastNormalPosition = Position; QueueWindowPreferences(); }
    }

    private void RememberNormalGeometry()
    {
        if (WindowState != WindowState.Normal || _fullscreenOrigin != null || _restoringFullscreen || ClientSize.Width <= 0 || IsFullscreenRestoreStale(ClientSize)) return;
        if (_startupWindowClient is Size target
            && (Math.Abs(ClientSize.Width - target.Width) > 1 || Math.Abs(ClientSize.Height - target.Height) > 1)) return;
        _lastNormalClient = ClientSize;
        _lastNormalPosition = Position;
        if (FrameSize is Size frame)
            _normalDecoration = new Size(Math.Max(0, frame.Width - ClientSize.Width), Math.Max(0, frame.Height - ClientSize.Height));
    }

    private void OnShellScreensChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.FullScreen && Screens.ScreenFromWindow(this) == null && Screens.Primary is { } screen)
            Position = screen.WorkingArea.Position;
        if (WindowState == WindowState.FullScreen) UpdateMacFullscreenInset();
    }

    internal void ToggleFullscreen()
    {
        TraceFullscreen("toggle requested");
        if (!CanChangeFullscreen)
        {
            TraceFullscreen("toggle blocked");
            return;
        }
        if (WindowState == WindowState.FullScreen) LeaveFullscreen();
        else
        {
            _fullscreenMaximizeRestoreClient = null;
            _fullscreenMaximizeRestoreQueued = false;
            _fullscreenMaximizeSizeCorrectionQueued = false;
            ClearFullscreenExitIntent();
            RememberNormalGeometry();
            _fullscreenRestoreClient = null;
            _fullscreenOrigin = new(WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal,
                _lastNormalClient, _lastNormalPosition, Screens.ScreenFromWindow(this)?.Bounds, _normalDecoration);
            TraceFullscreen("enter requested");
            WindowState = WindowState.FullScreen;
        }
        TraceFullscreen("toggle completed");
        RefreshShellCommands();
    }

    private bool CanChangeFullscreen => !_isClosing && !_restoringFullscreen && IsEnabled && !HasVisibleShellDialog()
        && _archivePage?.IsFilenameSearchOpen != true;

    private void LeaveFullscreen(WindowState? targetState = null)
    {
        TraceFullscreen("leave started");
        FullscreenOrigin origin = _fullscreenOrigin ?? _fullscreenExitIntent
            ?? new(WindowState.Normal, _lastNormalClient, _lastNormalPosition, null, _normalDecoration);
        if (targetState is { } target) origin = origin with { State = target };
        if (OperatingSystem.IsMacOS() && (_fullscreenExitIntent == null || targetState != null))
        {
            _fullscreenExitIntent = origin;
            _fullscreenExitMode = _config.WorkspaceMode;
            // Keep frames already observed during native entry: Cocoa can
            // acknowledge one of them again after Normal and a newer resize.
            // A fresh explicit entry already cleared the previous history.
        }
        _fullscreenOrigin = null;
        _fullscreenRestoreFromClient = ClientSize;
        _restoringFullscreen = true;
        _fullscreenRestoreRequestedClient = null;
        _fullscreenMaximizeRestoreClient = null;
        _fullscreenMaximizeRestoreQueued = false;
        _fullscreenMaximizeSizeCorrectionQueued = false;
        _fullscreenMaximizeRestoreCancelled = false;
        int restoreGeneration = ++_fullscreenRestoreGeneration;
        _linuxFullscreenNormalRestore = null;
        WindowState = WindowState.Normal;
        TraceFullscreen("leave normal requested");
        // KWin/XWayland can retain FullScreen past this dispatcher turn. Wait for
        // its Normal acknowledgement before asking for saved normal geometry.
        if (OperatingSystem.IsLinux())
        {
            _linuxFullscreenNormalRestore = (origin, restoreGeneration);
            ContinueLinuxFullscreenNormalRestore();
        }
        else Dispatcher.UIThread.Post(() => ApplyFullscreenRestore(origin, restoreGeneration), DispatcherPriority.Loaded);
    }

    private void ContinueLinuxFullscreenNormalRestore()
    {
        if (!OperatingSystem.IsLinux() || _linuxFullscreenNormalRestore is not { } pending
            || WindowState != WindowState.Normal || _isClosing) return;
        _linuxFullscreenNormalRestore = null;
        TraceFullscreen($"native normal acknowledged generation={pending.Generation}");
        Dispatcher.UIThread.Post(() => ApplyFullscreenRestore(pending.Origin, pending.Generation), DispatcherPriority.Loaded);
    }

    private void ApplyFullscreenRestore(FullscreenOrigin origin, int restoreGeneration)
    {
        TraceFullscreen($"restore callback start generation={restoreGeneration}");
        if (restoreGeneration != _fullscreenRestoreGeneration) return;
        if (_isClosing) { _restoringFullscreen = false; return; }
        if (OperatingSystem.IsLinux() && WindowState != WindowState.Normal)
        {
            _linuxFullscreenNormalRestore = (origin, restoreGeneration);
            return;
        }
        FullscreenOrigin destination = OperatingSystem.IsMacOS() ? _fullscreenExitIntent ?? origin : origin;
        TraceFullscreen($"restore destination={destination.State}/{destination.Client}");
        _applyingFullscreenRestoreGeometry = true;
        try
        {
            Screen? screen = Screens.All.FirstOrDefault(candidate => candidate.Bounds == destination.Monitor)
                ?? Screens.ScreenFromPoint(destination.Position) ?? Screens.Primary;
            if (screen != null)
            {
                WindowStartupFit fit = WindowStartupGeometry.Fit(destination.Client, new Size(destination.Client.Width + destination.Decoration.Width, destination.Client.Height + destination.Decoration.Height),
                    new Size(MinWidth, MinHeight), screen.WorkingArea, screen.Scaling, destination.Position,
                    WindowStartupGeometry.NormalFrameInsetPixels);
                MinWidth = fit.Minimum.Width; MinHeight = fit.Minimum.Height;
                Width = fit.Client.Width; Height = fit.Client.Height; Position = fit.Position;
                _lastNormalClient = fit.Client; _lastNormalPosition = fit.Position;
                // Keep the known normal frame even when returning to Maximized.
                // X11 may otherwise use the fullscreen-sized frame when a later
                // native restore requests Normal.
                _fullscreenRestoreClient = fit.Client;
            }
            else { Width = destination.Client.Width; Height = destination.Client.Height; Position = destination.Position; }
            // A normal resize can arrive after the managed state changes but
            // before this queued native restore applies its saved geometry.
            // Keep that explicit request instead of restoring the old size.
            if (_fullscreenRestoreRequestedClient is Size requested)
            {
                Width = requested.Width; Height = requested.Height;
                _lastNormalClient = requested;
                _fullscreenRestoreClient = requested;
            }
            if (destination.State == WindowState.Maximized && !_fullscreenMaximizeRestoreCancelled)
            {
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
                {
                    _fullscreenMaximizeRestoreClient = _fullscreenRestoreClient ?? destination.Client;
                    _fullscreenMaximizeRestoreDecoration = destination.Decoration;
                }
                else WindowState = WindowState.Maximized;
            }
        }
        finally { _fullscreenRestoreRequestedClient = null; _applyingFullscreenRestoreGeometry = false; _restoringFullscreen = false; }
        ContinueFullscreenRestore();
        ContinuePendingFullscreenExitSizeRepair();
        ContinueFullscreenMaximizeRestore();
        TraceFullscreen("restore callback completed");
        RefreshShellCommands();
    }

    private bool IsFullscreenRestoreStale(Size size) => _fullscreenRestoreClient is Size expected
        && ((Math.Abs(size.Width - _fullscreenRestoreFromClient.Width) <= 1
                && Math.Abs(size.Height - _fullscreenRestoreFromClient.Height) <= 1)
            || (_normalDecoration.Width > 0 || _normalDecoration.Height > 0)
                && ((Math.Abs(size.Width - (expected.Width - _normalDecoration.Width)) <= 1
                        && Math.Abs(size.Height - (expected.Height - _normalDecoration.Height)) <= 1)
                    || (Math.Abs(size.Width - (_fullscreenRestoreFromClient.Width - _normalDecoration.Width)) <= 1
                        && Math.Abs(size.Height - (_fullscreenRestoreFromClient.Height - _normalDecoration.Height)) <= 1)));

    internal enum FullscreenUserResizeAction { RememberTransition, RepairKnownFrame, AcceptUserSize }

    internal static FullscreenUserResizeAction ClassifyFullscreenUserResize(bool restoring, Size client,
        Size intended, IReadOnlyCollection<Size> staleClients) => restoring
        ? FullscreenUserResizeAction.RememberTransition
        : client != intended && staleClients.Contains(client)
            ? FullscreenUserResizeAction.RepairKnownFrame : FullscreenUserResizeAction.AcceptUserSize;

    internal readonly record struct FullscreenExitRepairSnapshot(FullscreenOrigin? Intent,
        bool Entering, bool Restoring, bool Closing, WindowState State, Size Client, bool MaximizePending);

    // Pure admission decision shared with the deterministic feedback replay. It
    // observes the latest state at dispatch, never an earlier captured target.
    internal static Size? ResolveFullscreenExitSizeRepair(FullscreenExitRepairSnapshot current,
        IReadOnlyCollection<Size> staleClients, int queuedGeneration, int currentGeneration)
    {
        if (queuedGeneration != currentGeneration || current.Intent is not { } intent
            || current.Entering || current.Restoring || current.Closing || current.State != WindowState.Normal
            || !intent.ShouldRepairExitFrame(current.Client, staleClients, current.MaximizePending)
            || Math.Abs(current.Client.Width - intent.Client.Width) <= 1
                && Math.Abs(current.Client.Height - intent.Client.Height) <= 1) return null;
        return intent.Client;
    }

    private FullscreenExitRepairSnapshot CaptureFullscreenExitRepairSnapshot() => new(_fullscreenExitIntent,
        _fullscreenOrigin != null, _restoringFullscreen, _isClosing, WindowState, ClientSize,
        _fullscreenMaximizeRestoreClient != null);

    private void OnFullscreenRestoreResized(object? sender, WindowResizedEventArgs e)
    {
        ObserveStartupWindowResize(e);
        if (_fullscreenOrigin != null || _fullscreenExitIntent != null || _restoringFullscreen)
            TraceFullscreen($"resized reason={e.Reason} event-client={e.ClientSize}");
        if (OperatingSystem.IsMacOS() && _fullscreenOrigin != null && WindowState == WindowState.FullScreen)
            RememberFullscreenExitStaleClient(e.ClientSize);
        if (_fullscreenMaximizeRestoreClient != null)
        {
            ContinueFullscreenMaximizeRestore();
            return;
        }
        if (e.Reason == WindowResizeReason.User)
        {
            if (OperatingSystem.IsMacOS() && _fullscreenExitIntent is { } intent
                && WindowState == WindowState.Normal)
            {
                FullscreenUserResizeAction action = ClassifyFullscreenUserResize(_restoringFullscreen,
                    ClientSize, intent.Client, _fullscreenExitStaleNativeClients);
                if (action == FullscreenUserResizeAction.RememberTransition)
                {
                    // Cocoa can label its own exit animation as User. Remember
                    // this exact native frame, including a Maximized origin,
                    // so a delayed duplicate cannot replace the normal frame.
                    if (ClientSize != intent.Client) RememberFullscreenExitStaleClient(ClientSize);
                    return;
                }
                if (action == FullscreenUserResizeAction.RepairKnownFrame)
                {
                    TraceFullscreen($"duplicate native exit frame ignored={ClientSize}");
                    ContinuePendingFullscreenExitSizeRepair();
                    return;
                }
                if (ClientSize != intent.Client)
                    _fullscreenExitStaleNativeClients.Clear();
            }
            _fullscreenRestoreClient = null;
            if (WindowState == WindowState.Normal && !_restoringFullscreen)
                CapturePendingFullscreenExitSize(ClientSize);
        }
        else
        {
            ContinueFullscreenRestore();
            ContinuePendingFullscreenExitSizeRepair();
        }
    }

    private void OnFullscreenStateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
            TraceFullscreen($"state changed old={e.OldValue} new={e.NewValue}");
        else if (_fullscreenExitIntent != null && (e.Property == WidthProperty || e.Property == HeightProperty))
            TraceFullscreen($"size property changed {e.Property.Name} old={e.OldValue} new={e.NewValue}");
        if (e.Property == WindowStateProperty)
        {
            if (e.OldValue is WindowState previous
                && _fullscreenWindowStateFeedback?.IsExplicitNormalRestore(
                    previous, WindowState, _restoringFullscreen) == true
                && _fullscreenExitIntent is { State: WindowState.Maximized } intent
                && _fullscreenOrigin == null && !_applyingFullscreenRestoreGeometry
                && _config.WorkspaceMode == _fullscreenExitMode)
            {
                // A later unmaximize supersedes the saved exit destination, but
                // keep its normal geometry and late-entry repair generation.
                // Cocoa's intermediate Normal reports must not do this.
                _fullscreenExitIntent = intent.WithNormalRequest();
                _fullscreenMaximizeRestoreCancelled = true;
                _fullscreenMaximizeRestoreClient = null;
                _fullscreenMaximizeRestoreQueued = false;
                _fullscreenMaximizeSizeCorrectionQueued = false;
                TraceFullscreen("maximized exit superseded by explicit normal request");
            }
            if (e.OldValue is WindowState before && e.NewValue is WindowState after
                && FullscreenPresentationChanged(before, after))
            {
                LocalMediaPreviewPrivacy.ResetInput();
                bool enteringFullscreen = after == WindowState.FullScreen;
                ApplyShellChromePresentation(enteringFullscreen);
                if (enteringFullscreen) QueueFullscreenContentFocus();
                else if (!_gallerySuspended && _gallery is { } viewer)
                    viewer.RequestEntryFocus(FocusManager?.GetFocusedElement());
                RefreshFullscreenButton();
            }
            ContinueLinuxFullscreenNormalRestore();
            ContinueFullscreenRestore();
            ContinuePendingFullscreenExitSizeRepair();
            ContinueFullscreenMaximizeRestore();
        }
        else if (e.Property == FrameSizeProperty)
            ContinueFullscreenMaximizeRestore();
        if (!OperatingSystem.IsMacOS() || _fullscreenExitIntent == null) return;
        if (e.Property != WindowStateProperty) return;
        if (_config.WorkspaceMode != _fullscreenExitMode)
        {
            ClearFullscreenExitIntent();
            return;
        }
        if (WindowState == WindowState.FullScreen)
            QueueFullscreenExitRepair();
    }

    internal void RequestNormalWindowSize(Size requested)
    {
        if (!_applyingStartupWindowSize) CancelStartupWindowFit();
        TraceFullscreen($"normal size requested={requested}");
        bool pendingFullscreenExit = OperatingSystem.IsMacOS() && _fullscreenExitIntent != null
            && _fullscreenOrigin == null;
        if (OperatingSystem.IsMacOS() && (_restoringFullscreen || _fullscreenMaximizeRestoreClient != null
            || pendingFullscreenExit && (WindowState == WindowState.Normal || WindowState == WindowState.FullScreen)))
        {
            // Persist the cancellation in the destination: a late FullScreen
            // acknowledgement starts another restore and resets transient flags.
            if (pendingFullscreenExit && _fullscreenExitIntent is { } intent
                && _config.WorkspaceMode == _fullscreenExitMode)
                _fullscreenExitIntent = intent.WithNormalRequest();
            _fullscreenMaximizeRestoreCancelled = true;
            _fullscreenMaximizeRestoreClient = null;
            _fullscreenMaximizeRestoreQueued = false;
            _fullscreenMaximizeSizeCorrectionQueued = false;
            TraceFullscreen("pending maximize cancelled by normal size request");
        }
        // Cocoa can report its earlier fullscreen entry after an exit request.
        // Keep an explicit normal resize in that pending exit even if the native
        // report has temporarily changed the managed state back to FullScreen.
        if (WindowState == WindowState.Normal || (pendingFullscreenExit && WindowState == WindowState.FullScreen))
        {
            if (_fullscreenExitIntent is { State: WindowState.Normal } prior && prior.Client != requested)
                RememberFullscreenExitStaleClient(prior.Client);
            CapturePendingFullscreenExitSize(requested);
            if (_restoringFullscreen && WindowState == WindowState.Normal)
                _fullscreenRestoreRequestedClient = requested;
            if (WindowState == WindowState.FullScreen) return;
            if (!_restoringFullscreen) _fullscreenRestoreClient = null;
        }
        Width = requested.Width;
        Height = requested.Height;
        TraceFullscreen("normal size applied");
    }

    private void CapturePendingFullscreenExitSize(Size requested)
    {
        FullscreenOrigin? intent = _fullscreenExitIntent;
        if (!OperatingSystem.IsMacOS() || intent == null
            || (WindowState != WindowState.Normal
                && (WindowState != WindowState.FullScreen || _fullscreenOrigin != null))
            || _applyingFullscreenRestoreGeometry || !double.IsFinite(requested.Width) || !double.IsFinite(requested.Height)
            || requested.Width <= 0 || requested.Height <= 0) return;
        _fullscreenExitIntent = intent with { Client = requested };
        TraceFullscreen($"exit intent captured={requested}");
    }

    private void ClearFullscreenExitIntent()
    {
        if (_fullscreenExitIntent != null) TraceFullscreen("exit intent cleared");
        _fullscreenExitIntent = null;
        _fullscreenExitMode = null;
        _fullscreenExitRepairQueued = false;
        _fullscreenExitRepairConsumed = false;
        _fullscreenExitSizeCorrectionQueued = false;
        _fullscreenExitStaleNativeClients.Clear();
        ++_fullscreenExitGeneration;
    }

    private void RememberFullscreenExitStaleClient(Size client)
    {
        if (RememberFullscreenTransitionClient(_fullscreenExitStaleNativeClients, client))
            TraceFullscreen($"native transition frame remembered={client}");
    }

    internal static bool RememberFullscreenTransitionClient(List<Size> clients, Size client)
    {
        if (clients.Contains(client)) return false;
        if (clients.Count == 4) clients.RemoveAt(0);
        clients.Add(client);
        return true;
    }

    internal static bool ShouldRepairKnownMaximizedExitFrame(Size client, Size target, IReadOnlyCollection<Size> staleClients) =>
        client != target && staleClients.Contains(client);

    private void ContinuePendingFullscreenExitSizeRepair()
    {
        // After a Maximized exit has been restaged and the caller unmaximizes,
        // only a frame observed during the exit is stale. Other native Layout
        // sizes can be later, deliberate normal-window resizes.
        if (!OperatingSystem.IsMacOS() || _applyingFullscreenRestoreGeometry || _fullscreenExitSizeCorrectionQueued
            || ResolveFullscreenExitSizeRepair(CaptureFullscreenExitRepairSnapshot(), _fullscreenExitStaleNativeClients,
                _fullscreenExitGeneration, _fullscreenExitGeneration) == null) return;
        TraceFullscreen("normal size correction queued");
        _fullscreenExitSizeCorrectionQueued = true;
        int generation = _fullscreenExitGeneration;
        // A native resize acknowledgement can arrive after an explicit normal
        // resize and overwrite Width/Height. Reapply only the still-pending exit
        // target; a real user drag updates that target in OnFullscreenRestoreResized.
        Dispatcher.UIThread.Post(() =>
        {
            TraceFullscreen($"normal size correction callback generation={generation}");
            if (generation != _fullscreenExitGeneration) return;
            _fullscreenExitSizeCorrectionQueued = false;
            if (ResolveFullscreenExitSizeRepair(CaptureFullscreenExitRepairSnapshot(), _fullscreenExitStaleNativeClients,
                generation, _fullscreenExitGeneration) is not Size target) return;
            TraceFullscreen($"normal size correction applied={target}");
            Width = target.Width;
            Height = target.Height;
        }, DispatcherPriority.Background);
    }

    private void ContinueFullscreenMaximizeRestore()
    {
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) || _fullscreenMaximizeRestoreClient is not Size expected
            || _fullscreenMaximizeRestoreCancelled || _restoringFullscreen || _isClosing
            || WindowState != WindowState.Normal) return;
        if (Math.Abs(ClientSize.Width - expected.Width) > 1
            || Math.Abs(ClientSize.Height - expected.Height) > 1)
        {
            QueueFullscreenMaximizeSizeCorrection(expected);
            return;
        }
        if (_fullscreenMaximizeRestoreQueued
            || FrameSize is not Size frame
            || !FullscreenNormalFrameMatches(frame, expected)) return;
        _fullscreenMaximizeRestoreQueued = true;
        int generation = _fullscreenRestoreGeneration;
        TraceFullscreen($"maximize after native normal frame queued={expected}");
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _fullscreenRestoreGeneration) return;
            _fullscreenMaximizeRestoreQueued = false;
            if (_fullscreenMaximizeRestoreClient != expected || _fullscreenMaximizeRestoreCancelled
                || _restoringFullscreen || _isClosing || WindowState != WindowState.Normal
                || Math.Abs(ClientSize.Width - expected.Width) > 1
                || Math.Abs(ClientSize.Height - expected.Height) > 1
                || FrameSize is not Size currentFrame
                || !FullscreenNormalFrameMatches(currentFrame, expected)) return;
            _fullscreenMaximizeRestoreClient = null;
            TraceFullscreen("maximize after native normal frame applied");
            WindowState = WindowState.Maximized;
        }, DispatcherPriority.Loaded);
    }

    private bool FullscreenNormalFrameMatches(Size frame, Size client)
    {
        Size decoration = OperatingSystem.IsLinux() ? _fullscreenMaximizeRestoreDecoration : default;
        // X11 can report the normal client frame with or without its saved WM
        // border; both are a settled normal size, unlike the fullscreen frame.
        return (Math.Abs(frame.Width - client.Width - decoration.Width) <= 1
                || OperatingSystem.IsLinux() && Math.Abs(frame.Width - client.Width) <= 1)
            && (Math.Abs(frame.Height - client.Height - decoration.Height) <= 1
                || OperatingSystem.IsLinux() && Math.Abs(frame.Height - client.Height) <= 1);
    }

    private void QueueFullscreenMaximizeSizeCorrection(Size expected)
    {
        if (_fullscreenMaximizeSizeCorrectionQueued) return;
        _fullscreenMaximizeSizeCorrectionQueued = true;
        int generation = _fullscreenRestoreGeneration;
        TraceFullscreen($"normal frame before maximize correction queued={expected}");
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _fullscreenRestoreGeneration) return;
            _fullscreenMaximizeSizeCorrectionQueued = false;
            if (_fullscreenMaximizeRestoreClient != expected || _fullscreenMaximizeRestoreCancelled
                || _restoringFullscreen || _isClosing || WindowState != WindowState.Normal
                || Math.Abs(ClientSize.Width - expected.Width) <= 1
                    && Math.Abs(ClientSize.Height - expected.Height) <= 1) return;
            TraceFullscreen($"normal frame before maximize correction applied={expected}");
            Width = expected.Width;
            Height = expected.Height;
            // X11 can acknowledge the undecorated exit frame after Width/Height
            // already contain the intended normal client size. Reassigning those
            // unchanged properties then sends no native resize and leaves this
            // pending maximize waiting forever. The inherited ClientSize setter
            // requests the resize through Window, including its decoration inset;
            // the native frame acknowledgement still gates the pending maximize.
            if (OperatingSystem.IsLinux() && _fullscreenMaximizeRestoreClient == expected
                && !_fullscreenMaximizeRestoreCancelled && !_restoringFullscreen && !_isClosing
                && WindowState == WindowState.Normal
                && (Math.Abs(ClientSize.Width - expected.Width) > 1
                    || Math.Abs(ClientSize.Height - expected.Height) > 1))
                ClientSize = expected;
        }, DispatcherPriority.Background);
    }

    private void QueueFullscreenExitRepair()
    {
        if (_fullscreenExitRepairQueued || _fullscreenExitRepairConsumed || _fullscreenExitIntent == null || _isClosing) return;
        TraceFullscreen("late fullscreen exit repair queued");
        _fullscreenExitRepairQueued = true;
        int generation = _fullscreenExitGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            TraceFullscreen($"late fullscreen exit repair callback generation={generation}");
            if (generation != _fullscreenExitGeneration) return;
            _fullscreenExitRepairQueued = false;
            if (_isClosing || _fullscreenExitRepairConsumed || _fullscreenExitIntent == null
                || WindowState != WindowState.FullScreen) return;
            if (_config.WorkspaceMode != _fullscreenExitMode)
            {
                ClearFullscreenExitIntent();
                return;
            }
            if (_restoringFullscreen)
            {
                // The original restore callback was posted before this late native report.
                QueueFullscreenExitRepair();
                return;
            }
            LeaveFullscreen();
            // Keep the revised target until the queued native restore applies it.
            // Only one late-entry correction is allowed for this exit request.
            _fullscreenExitRepairConsumed = true;
            TraceFullscreen("late fullscreen exit repair consumed");
        }, DispatcherPriority.Loaded);
    }

    private void ContinueFullscreenRestore()
    {
        if (_fullscreenRestoreClient is not Size expected || WindowState != WindowState.Normal || _restoringFullscreen || _isClosing) return;
        if (!IsFullscreenRestoreStale(ClientSize))
        {
            // A new explicit normal resize supersedes this transition correction.
            if (ClientSize != expected && ClientSize != _fullscreenRestoreFromClient
                && (Math.Abs(ClientSize.Width - (_fullscreenRestoreFromClient.Width - _normalDecoration.Width)) > 1
                    || Math.Abs(ClientSize.Height - (_fullscreenRestoreFromClient.Height - _normalDecoration.Height)) > 1))
                _fullscreenRestoreClient = null;
            return;
        }
        if (_fullscreenCorrectionQueued) return;
        _fullscreenCorrectionQueued = true;
        // On X11 a queued ConfigureNotify may contain the undecorated requested
        // size after Normal restored its managed shadow. Avalonia subtracts that
        // shadow again. Repair only this exact stale size, never an unrelated resize.
        Dispatcher.UIThread.Post(() =>
        {
            _fullscreenCorrectionQueued = false;
            if (_isClosing || WindowState != WindowState.Normal || _fullscreenRestoreClient != expected || !IsFullscreenRestoreStale(ClientSize)) return;
            Width = expected.Width; Height = expected.Height;
        }, DispatcherPriority.Background);
    }

    /// <summary>Closes the shortcuts window (or the former in-window overlay) as Escape's first layer; false when neither is open.</summary>
    private bool DismissShellHelp()
    {
        if (MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(this) is { IsVisible: true } window)
        {
            window.RequestClose();
            return true;
        }
        // The in-window overlay is no longer opened (KS2); kept until its markup is removed.
        Border help = ShellHelpOverlay;
        if (!help.IsVisible) return false;
        help.IsVisible = false;
        RestoreHelpOrigin();
        return true;
    }

    private void RestoreHelpOrigin()
    {
        if (_helpOrigin is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } origin
            && origin.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(origin), this))
        {
            if (!origin.Focus()) Focus();
        }
        else Focus();
        _helpOrigin = null;
    }

    /// <summary>F1, the app menu and the macOS Help menu: toggles the one shortcuts window on the area the user works in (KS2); the gallery passes its own context.</summary>
    private void ShowShellHelp(MeowChan.Desktop.Views.Shortcuts.ShortcutHelpContext? context = null)
    {
        if (MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.For(this) is { IsVisible: true } visible)
        {
            DismissShellHelp();
            ShortcutHelpMenuItem.IsChecked = visible.IsVisible;
            return;
        }
        _helpOrigin = FocusManager?.GetFocusedElement() as Control;
        var window = MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.Open(this, SettingsEditor, context
            ?? (_gallery != null && !_gallerySuspended ? _gallery.ShortcutHelp() : ShellHelpContext()));
        ShortcutHelpMenuItem.IsChecked = window.IsVisible;
        window.Closed -= OnShortcutsWindowClosed;
        window.Closed += OnShortcutsWindowClosed;
    }

    private void OnShortcutsWindowClosed(object? sender, EventArgs e)
    {
        ShortcutHelpMenuItem.IsChecked = false;
        if (_isClosing) return;
        Activate();
        RestoreHelpOrigin();
    }

    /// <summary>The context of F1: the current area, its commands in the order of the former help list (only actions that
    /// are available here), which of them the work view keeps under More, and the notes of the old help.</summary>
    private MeowChan.Desktop.Views.Shortcuts.ShortcutHelpContext ShellHelpContext()
    {
        var ids = new List<string>(MainPageOrder.CommandIds);
        ids.AddRange(new[] { "session.pause", "input.focus-url", "navigation.settings", "window.fullscreen", "viewer.shortcut-help" });
        if (_largeReaderOpen)
        {
            foreach (var pair in new[] { ("ArchiveOpenGallery", "gallery.open"), ("ExportArchiveButton", "export.open-html-dialog"),
                ("ReaderPreviousPost", "reader.previous-post"), ("ReaderNextPost", "reader.next-post"),
                ("ReaderPreviousThread", "reader.previous-thread"), ("ReaderNextThread", "reader.next-thread") })
                if (_archivePage?.FindControl<Button>(pair.Item1)?.IsEnabled == true) ids.Insert(0, pair.Item2);
            // The three back commands are listed by their state (the same answer the Back gesture gets: CanRunBack), the page buttons by the
            // enabled state their page keeps: a button that layout hides (narrow chrome, a work view, the More menu) leaves its command in force.
            foreach (string id in BackCommands) if (CanRunBack(id)) ids.Insert(0, id);
            if (_archivePage?.FindControl<TabControl>("ArchiveContentTabs")?.SelectedItem is TabItem { Name: "ArchiveReferencesTab" })
                foreach (var pair in new[] { ("PreviousReferences", "pagination.previous"), ("NextReferences", "pagination.next") })
                    if (_archivePage.FindControl<Button>(pair.Item1)?.IsEnabled == true) ids.Insert(0, pair.Item2);
        }
        else if (CanUseDownloadsWatchers)
        {
            ids.Insert(0, "watch.import-clipboard");
            if (SelectedDownloadsWatcher is not null) ids.InsertRange(0, new[] { "thread.details", "watch.check" });
        }
        else if (_selectedPage == WorkspacePage.Downloads && !IsDownloadsWatcherTab && _restoreCompleted && !WorkspaceCommandBusy)
        {
            ids.InsertRange(0, new[] { "input.focus-download-search", "selection.select-all", "menu.context-open", "watch.import-clipboard" });
            bool boards = DownloadsTabs.SelectedIndex == 1;
            DownloadMenuTarget? target = CaptureDownloadMenu(boards);
            if (target != null)
            {
                ids.InsertRange(0, new[] { "thread.details", "selection.copy-links", "location.open-folder", "location.open-source", "rules.edit-scope", "watch.remove" });
                if (!boards)
                {
                    ids.InsertRange(0, new[] { "gallery.open", "export.open-html-dialog" });
                    if (target.Threads.Length == 1) ids.Insert(0, "thread.read");
                }
                else ids.Insert(0, "board.filters");
                if (target.Checkable.Length > 0) ids.Insert(0, "watch.check");
                if (target.Retriable.Length > 0) ids.Insert(0, "watch.retry-media");
            }
        }
        if (CanSizeDownloadsDetails) ids.InsertRange(0, DownloadsDetailsSizeCommands);
        if (_selectedPage == WorkspacePage.Media && !_largeReaderOpen) ids.Insert(0, "input.focus-media-search");
        if (DiagnosticsSegmentShown && !_largeReaderOpen) ids.Insert(0, "input.focus-diagnostics-search");
        if (_selectedPage == WorkspacePage.Archive && !_largeReaderOpen)
            ids.InsertRange(0, new[] { "input.focus-search", "archive.select-page", "menu.context-open",
                "archive.previous-page", "archive.next-page", "export.open-all-results-html-dialog" });
        if ((_largeReaderOpen || _selectedPage == WorkspacePage.Archive) && CanRunQuoteForward)
            ids.Insert(0, "reader.history-forward");
        // The Status page's commands are those of the segment it shows (diagnostics or statistics).
        string activePage = _selectedPage == WorkspacePage.Status ? CurrentStatusSegment.ToString() : _selectedPage.ToString();
        string activeContext = _largeReaderOpen ? "reader" : activePage.ToLowerInvariant();
        // These download commands were selected above from the actual row target.
        // The registry supplement must not add unavailable selection actions back.
        var downloadSelectionCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "thread.read", "thread.details", "selection.copy-links", "location.open-folder", "location.open-source",
            "rules.edit-scope", "watch.remove", "gallery.open", "export.open-html-dialog", "board.filters",
            "watch.check", "watch.retry-media"
        };
        downloadSelectionCommands.UnionWith(DownloadsDetailsSizeCommands);
        ids.AddRange(CommandCatalog.All.Where(command => command.IsImplemented
            && command.Id != "archive.delete-permanently"
            && (command.ExecutionContexts.Contains(activeContext) || command.ExecutionContexts.Contains("shell"))
            && (activeContext != "downloads" || (!downloadSelectionCommands.Contains(command.Id)
                && (!IsDownloadsWatcherTab || !command.ExecutionContexts.Contains("downloads"))))
            && (command.Id != "reader.history-forward" || CanRunQuoteForward)
            && command.ShortcutDisplay != null).Select(command => command.Id));
        // R9: a shortcut whose button this view keeps under "More" says so.
        WorkView helpView = ConfiguredWorkView;
        WorkViewPage[] helpPages = WorkViewHelp.HelpPages(_selectedPage.ToString(), _largeReaderOpen);
        List<string> notes = new();
        if (_largeReaderOpen && _archivePage?.ReaderShowsPosts == true) notes.Add("help.reader.mediaActivation");
        return new MeowChan.Desktop.Views.Shortcuts.ShortcutHelpContext(
            MeowChan.Desktop.Views.Shortcuts.ShortcutHelpContext.AreaFor(_selectedPage.ToString(), _largeReaderOpen),
            // The F1 area lists what has a gesture here (as the former overlay did); the window still offers every command.
            ids.Distinct(StringComparer.Ordinal).Where(id => CommandCatalog.TryGet(id, out _) && CommandCatalog.ShortcutDisplay(id) != null).ToArray(),
            id => WorkViewHelp.UnderMore(id, helpView, helpPages),
            _largeReaderOpen ? CommandScope.Reader : CommandScope.None,
            notes);
    }

    private bool DismissShellMenu()
    {
        if (_downloadsView?.IsOpen == true)
        {
            _downloadsView.Hide();
            return true;
        }
        if ((_downloadsWatcherDetailsMenu?.OpenMenu ?? _downloadsWatcherMenu?.OpenMenu) is { } watcherMenu)
        {
            watcherMenu.Close();
            return true;
        }
        foreach (Control control in this.GetLogicalDescendants().OfType<Control>())
        {
            if (control.ContextMenu?.IsOpen == true) { control.ContextMenu.Close(); return true; }
            if (control is Button { Flyout.IsOpen: true } button) { button.Flyout!.Hide(); return true; }
        }
        MenuItem? submenu = this.GetLogicalDescendants().OfType<MenuItem>().LastOrDefault(item => item.IsSubMenuOpen);
        if (submenu == null) return false;
        submenu.IsSubMenuOpen = false;
        return true;
    }

    private Key _titleBarAltKey;

    private void OnFullscreenActivated(object? sender, EventArgs e) => QueueFullscreenContentFocus();

    private void OnFullscreenHeaderVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && !WorkspaceTitleBarFrame.IsVisible) QueueFullscreenContentFocus();
    }

    private void QueueFullscreenContentFocus()
    {
        if (WindowState != WindowState.FullScreen) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || !IsActive || WindowState != WindowState.FullScreen || WorkspaceTitleBarFrame.IsVisible
                || HasVisibleShellDialog() || CommandRouter.HasOpenPopup(this)
                || FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) return;
            FocusWorkspaceContent();
            if (FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true })
                WorkspacePages.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnShellDeactivated(object? sender, EventArgs e) => _titleBarAltKey = Key.None;

    private void OnShellKeyUp(object? sender, KeyEventArgs e)
    {
        if (_titleBarAltKey == Key.None || e.Key != _titleBarAltKey) return;
        _titleBarAltKey = Key.None;
        if (!e.Handled && !ShortcutService.IsCapturing && CanChangeFullscreen
            && !HasBlockingPageDecision() && _archivePage?.IsReaderDialogOpen != true
            && !CommandRouter.HasOpenPopup(this))
            e.Handled = ToggleTitleBarFocus();
    }

    internal static bool EscapeBelongsToTextComposition(object? source) =>
        MeowChan.Desktop.Controls.TextComposition.IsComposing(source);

    internal void RouteTagPopoverShellKey(KeyEventArgs e) => OnShellKeyDown(this, e);

    internal bool TryCancelWorkspaceDockDrag()
    {
        if (_largeReaderOpen) return _archivePage?.TryCancelReaderDockDrag() == true;
        return _selectedPage switch
        {
            WorkspacePage.Downloads => TryCancelDownloadsDockDrag(),
            WorkspacePage.Media => _mediaPage?.TryCancelPanelDrag() == true,
            WorkspacePage.Archive => _archivePage?.TryCancelReaderDockDrag() == true,
            WorkspacePage.Tagging => _taggingPage?.TryCancelPanelDockDrag() == true,
            WorkspacePage.Booru => _booruPage?.View.TryCancelMediaSidebarDrag() == true,
            _ => false
        };
    }

    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (PostBookmarkPopover.OwnsKeySource(e.Source) || CascadingMenu.IsMenuSource(e.Source)) return;
        bool escape = e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None;
        if (escape && TryCancelWorkspaceDockDrag())
        {
            e.Handled = true;
            return;
        }
        if (_selectedPage == WorkspacePage.Media && _mediaPage?.IsInlinePanelTagSource(e.Source) == true
            || _selectedPage == WorkspacePage.Tagging && _taggingPage?.IsInlinePanelTagSource(e.Source) == true
            || !escape && _archivePage?.IsInlineMediaTagSource(e.Source) == true)
        {
            _titleBarAltKey = Key.None;
            return;
        }
        QuickTagPopover? popover = QuickTagPopover.Current;
        bool tagPopover = popover?.HasKeyScope(this) == true || popover?.OwnsKeySource(e.Source) == true;
        GalleryViewer? gallery = _gallerySuspended ? null : _gallery;
        bool tagWriting = tagPopover || gallery?.OwnsTagWritingKeys(e.Source) == true;
        bool allowTagShellKey = !tagWriting || TagKeyScope.AllowsShellChord(e, ShortcutService.Current.Platform,
            TextComposition.IsComposing(e.Source));
        // A bare Alt release outside tagging transfers focus to the title bar.
        _titleBarAltKey = !tagPopover && gallery?.TagScopeActive != true && TitleBarFloats && (e.Key is Key.LeftAlt or Key.RightAlt)
            && (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Alt) ? e.Key : Key.None;
        if (ShortcutService.IsCapturing) return;
        if (e.Handled || _isClosing || !IsEnabled || HasVisibleShellDialog()) return;
        // Every text filter, including the work-view filter, keeps Escape while its IME
        // composition is active. Let the editor finish the composition before shell routing.
        if (escape && EscapeBelongsToTextComposition(e.Source)) return;
        bool inDownloadSearch = IsDownloadSearchSource(e.Source);
        if (inDownloadSearch && (escape || DownloadsMatches(e, "input.focus-download-search"))
            && DownloadSearchIsComposing()) return;
        if (escape)
        {
            if (tagPopover) return;
            // Popups/editors own their first Escape; never cascade a handled key.
            // A native submenu can close before this shell handler
            // sees Escape on macOS. The gallery retains that ownership for one
            // bounded grace so closing the popup cannot close the gallery too.
            if (_gallery != null && !_gallerySuspended && _gallery.ConsumeRecentlyClosedPlaybackMenuEscape(e)) return;
            if (inDownloadSearch)
            {
                e.Handled = true;
                if (!DismissShellMenu()) CloseDownloadSearch();
                return;
            }
            if (DiagnosticsSegmentShown && !_largeReaderOpen && (_gallery == null || _gallerySuspended)
                && _diagnosticsPage?.RouteDiagnosticFilterKey(e) == true) return;
            if (CanFocusDownloadSearch && IsAdmissionDismissSource(e.Source)) return;
            // A search field with text takes its first Escape to clear itself (SearchBox); nothing around it reacts to that key.
            bool readerFindSource = _archivePage?.IsThreadFindSource(e.Source) == true;
            if ((readerFindSource || _archivePage?.IsTagBarSource(e.Source) == true || _archivePage?.IsReplyDraftSource(e.Source) == true)
                && MeowChan.ArchivePage.ReaderInputIsComposing(e.Source)) return;
            if (!readerFindSource && MeowChan.Desktop.Controls.SearchBox.OwnsEscape(e.Source)) return;
            if (e.Source is Visual inputVisual && inputVisual.GetSelfAndVisualAncestors().Any(v => v is Ursa.Controls.AutoCompleteBox)) return;
            if (e.Source is Control control && control.GetLogicalAncestors().Prepend(control).OfType<ComboBox>().Any(combo => combo.IsDropDownOpen)) return;
            if (_selectedPage == WorkspacePage.Tagging && _taggingPage is { StampOpen: true } tagging)
            {
                e.Handled = tagging.DismissStampByEscape();
                return;
            }
            if (DismissShellMenu() || DismissReadingHistory() || DismissShellHelp() || (_gallery != null && !_gallerySuspended && _gallery.TryDismissOverlay()) ||
                (_selectedPage == WorkspacePage.Media && !_largeReaderOpen && _mediaPage?.TryDismissPanelOverlay(e) == true) ||
                (_archivePage?.TryDismissOverlay(e.Source) ?? false))
            { e.Handled = true; return; }
            if (MediaStageBar.IsPositionEditor(e.Source)) return;
            if (_archivePage?.IsReaderDialogOpen == true) return;
            if (CanReturnToMediaPostDock) { e.Handled = true; CloseLargeReader(); return; }
            if (_selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null
                && _mediaPage?.TryRoutePanelPostKey(e, escapeOnly: true) == true) return;
            if (_selectedPage == WorkspacePage.Rules && _rulesPage?.TryDismissRuleDecision() == true)
            { e.Handled = true; return; }
            if (_selectedPage == WorkspacePage.Sources && _pluginsPage?.IsDiscardConfirmationOpen == true)
            { _pluginsPage.CancelDiscardConfirmation(); e.Handled = true; return; }
            if (_selectedPage == WorkspacePage.Sources && _gallery == null && !_largeReaderOpen && _sourcesPage?.TryDismissMergedLayer() == true)
            { e.Handled = true; return; }
            if (_selectedPage == WorkspacePage.Downloads && _gallery == null && !_largeReaderOpen)
            {
                if (InspectorQuotePreview.IsOpen)
                {
                    InspectorQuotePreview.Hide();
                    e.Handled = true;
                    return;
                }
                if (InspectorSplitMedia?.InvalidateTagEditor() == true || InspectorLayout.IsKeyboardFocusWithin
                    && InspectorMediaGrid.TryDismissKeyboardPreview(e.Source))
                {
                    e.Handled = true;
                    return;
                }
                if (InspectorMediaStage?.TryDismissFlyout() == true || InspectorSplitMedia?.TryDismissFlyout() == true
                    || TryDismissInspectorMediaStage())
                {
                    e.Handled = true;
                    return;
                }
                if (InspectorLayout.IsKeyboardFocusWithin && InspectorRecentList.FoldNestedPost())
                {
                    e.Handled = true;
                    return;
                }
                if (TryReturnToInspectorMedia())
                {
                    e.Handled = true;
                    return;
                }
                if (_downloadsDetailsFullHeight && InspectorLayout.IsKeyboardFocusWithin && _downloadsWatcherRemovalTarget is null)
                {
                    ToggleDownloadsDetailsFull();
                    e.Handled = true;
                    return;
                }
                if (InspectorLayout.IsKeyboardFocusWithin && InspectorRecentList.FoldOpenPost())
                {
                    e.Handled = true;
                    return;
                }
            }
            if (DownloadsWatcherTabShowing && WorkspaceInspector.IsVisible)
            {
                // An open removal question owns the first Escape; only a plain inspector closes here.
                e.Handled = true;
                if (_downloadsWatcherRemovalTarget is not null) CompleteDownloadsWatcherRemoval(confirm: false);
                else ToggleWorkspaceDetails();
                return;
            }
            if (CanFocusDownloadSearch && (WorkspaceInspector.IsVisible || _downloadSearchOpen))
            {
                e.Handled = true;
                if (WorkspaceInspector.IsVisible) ToggleWorkspaceDetails();
                else CloseDownloadSearch();
                return;
            }
            if (_selectedPage == WorkspacePage.Settings && _settingsEditor?.TryDismissFolderSourceRemoval() == true)
            { e.Handled = true; return; }
            if (_selectedPage == WorkspacePage.Settings && !_largeReaderOpen && (_gallery == null || _readerSettingsVisit != null && _gallerySuspended)
                && _settingsEditor?.TryDismissSectionNavigation() == true)
            { e.Handled = true; return; }
            if (_selectedPage == WorkspacePage.Tagging && _taggingPage?.TryDismissClearQuestion() == true)
            { e.Handled = true; return; }
            if (_gallery == null && CancelPendingMediaGalleryResolution()) { e.Handled = true; return; }
            if (WindowState == WindowState.FullScreen) { e.Handled = true; LeaveFullscreen(); return; }
            if (_gallery != null && !_gallerySuspended) { e.Handled = true; CloseGallery(); return; }
            if (_largeReaderOpen) { e.Handled = true; CloseLargeReaderFromEscape(); return; }
            return;
        }
        if (HasBlockingPageDecision()) return;
        if (!tagWriting && RouteDownloadsDetailsSizeKey(e)) return;
        // A list can consume letters for type-ahead before the window's bubble handler.
        // The Downloads inspector and gallery each resolve their own media context.
        if (gallery == null && !tagWriting && e.Key == Key.F && e.KeyModifiers == KeyModifiers.None
            && (_largeReaderOpen || _selectedPage is WorkspacePage.Media or WorkspacePage.Archive or WorkspacePage.Tagging)
            && CanExecuteShellPowerCommand(e) && CommandRouter.IsRoutingContextActive(this, e.Source))
        {
            string? context = _largeReaderOpen || _selectedPage == WorkspacePage.Archive
                ? _archivePage?.MediaShortcutContext(e) : ShellKeyContext(e);
            if (context != null)
            {
                using var scope = EffectiveShortcutBindings.EnterKeyContext(context);
                if (TryMediaFullscreen(e)) return;
            }
        }
        if (allowTagShellKey && CommandBindings.Matches(e, "window.fullscreen"))
        {
            if (_archivePage?.IsReaderDialogOpen == true) return;
            e.Handled = true; ToggleFullscreen(); return;
        }
        if (allowTagShellKey && (e.Key is Key.F6 or Key.F10) && e.KeyModifiers == KeyModifiers.None && _archivePage?.IsReaderDialogOpen != true
            && (e.Key == Key.F10 || !IntakeOwnsDetailsKey(e.Source))
            && (tagPopover || !CommandRouter.HasOpenPopup(this)) && ToggleTitleBarFocus())
        { e.Handled = true; return; }
        if (allowTagShellKey && CommandBindings.Matches(e, "viewer.shortcut-help") && (gallery == null || tagPopover))
        { e.Handled = true; ShowShellHelp(gallery?.ShortcutHelp()); return; }
        if (!allowTagShellKey) return;
        // Command-M on macOS (the Window menu entry): the menu bar never owns a key equivalent, the window resolves it.
        if (!tagWriting && CommandBindings.Matches(e, "window.minimize"))
        { e.Handled = true; MinimizeWindow(toTray: false); return; }
        if (_archivePage?.IsReaderDialogOpen == true) return;
        if (!tagWriting && (_selectedPage == WorkspacePage.Archive || _largeReaderOpen) && (_gallery == null || _gallerySuspended)
            && _archivePage?.TryToggleArchiveColumnsByKey(e) == true)
        { e.Handled = true; return; }
        if (!tagWriting && TryRouteMediaReturn(e)) return;
        // Native video -> image retirement can clear focus before the next key.
        // A Window-source arrow would otherwise reach Avalonia's directional focus
        // navigation before our bubble fallback, focusing unrelated shell chrome.
        // Enter the same gallery policy from this existing tunnel handler, ONLY
        // for genuine unfocused host input; focused controls/popups retain ownership.
        if (!tagPopover && _gallery is { BlocksUnfocusedHostKeys: false } activeGallery && !_gallerySuspended
            && !ShellHelpOverlay.IsVisible
            && activeGallery.RouteUnfocusedHostShortcut(e)) return;
        if (!tagWriting && _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen
            && (_gallery == null || _gallerySuspended) && CanOpenDownloadsView && MatchesDownloadsView(e)
            && CanExecuteShellPowerCommand(e.Source, e.Key, IsDownloadsViewChord(e) || CommandBindings.IsTextSafeChord(e)))
        {
            e.Handled = true;
            ToggleDownloadColumnsFromShortcut();
            return;
        }
        if (CanExecuteShellPowerCommand(e))
        {
            if (TryOpenCommandPaletteByKey(e)) return;
            if (ShellPageCommand(e, CanOpenBooru) is { } pageCommand)
            {
                bool enteringMedia = pageCommand == "navigation.media" && _selectedPage != WorkspacePage.Media;
                e.Handled = NavigateByShellCommand(pageCommand);
                if (e.Handled) RecordStartupInputAccepted(_selectedPage);
                if (e.Handled && enteringMedia && _mediaPage is { } media)
                {
                    Func<bool> current = CaptureMediaPageMenuGuard();
                    media.RestoreWorkspaceTileFocus(() => current() && !_largeReaderOpen);
                }
                return;
            }
            if (tagWriting) return;
            // Compatibility route: saved plugin shortcuts open the merged page's All plugins mode, not a hidden footer button.
            if (CommandBindings.Matches(e, "navigation.plugins"))
            {
                if (_gallery != null) CloseGallery(restoreOrigin: false);
                if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
                e.Handled = NavigateWorkspace(WorkspacePage.Sources, sourcesFilter: SourcesPluginsFilter.AllPlugins);
                if (e.Handled)
                    RecordStartupInputAccepted(WorkspacePage.Sources);
                return;
            }
            // The old Diagnostics and Statistics commands: no default gesture, a saved binding opens their segment.
            foreach (string id in MainPageOrder.StatusSegmentCommandIds)
            {
                if (!CommandBindings.Matches(e, id) || StatusSegmentFor(id) is not { } segment) continue;
                if (_gallery != null) CloseGallery(restoreOrigin: false);
                if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
                e.Handled = ShowStatus(segment);
                if (e.Handled) RecordStartupInputAccepted(WorkspacePage.Status);
                return;
            }
            if (CommandBindings.Matches(e, "session.pause"))
            {
                if (!_session.IsPauseTransitioning && PauseButton.IsEnabled)
                {
                    e.Handled = true;
                    OnPauseClick(sender, e);
                }
                return;
            }
            if (_restoreCompleted && RouteDownloadsWatcherKey(e)) return;
            if (_restoreCompleted && !IsDownloadsWatcherTab && InspectorLayout.IsKeyboardFocusWithin
                && InspectorMediaRetryButton.IsEffectivelyVisible && InspectorMediaRetryButton.IsEffectivelyEnabled
                && DownloadsMatches(e, "watch.retry-media"))
            {
                e.Handled = true;
                OnRetryMissingMediaClick(InspectorMediaRetryButton, e);
                return;
            }
            if (InspectorPreviewHeader.IsEffectivelyVisible && InspectorLayout.IsKeyboardFocusWithin
                && MeowChan.Desktop.Controls.Docking.BottomDockPlatform.IsTabCycleShortcut(e, out bool backward))
            {
                CycleInspectorTab(backward);
                e.Handled = true;
                return;
            }
            if (CanFocusDownloadSearch && DownloadsMatches(e, "input.focus-download-search"))
            {
                e.Handled = true;
                ToggleDownloadSearch();
                return;
            }
            if (CanOpenDownloadsView && DownloadsMatches(e, "table.choose-columns"))
            {
                e.Handled = true;
                ToggleDownloadColumnsFromShortcut();
                return;
            }
            if (TryRunUnroutedShellCommand(e)) return;
        }
        if (tagWriting) return;
        if (CommandBindings.Matches(e, "input.focus-url"))
        {
            e.Handled = true;
            if (_gallery != null) CloseGallery(restoreOrigin: false);
            if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
            if (NavigateWorkspace(WorkspacePage.Downloads) && UrlInput.IsEnabled) UrlInput.Focus();
        }
        else if (CommandBindings.Matches(e, "navigation.settings"))
        {
            e.Handled = true;
            if (NavigateByShellCommand("navigation.settings")) RecordStartupInputAccepted(WorkspacePage.Settings);
        }
        // RD-02: with the focus inside the reader (embedded, or its sidebar) the same key finds in the thread; the list and the search fields keep the archive search.
        else if ((_selectedPage == WorkspacePage.Archive || _largeReaderOpen) && (_gallery == null || _gallerySuspended) && _archivePage?.TryOpenReaderFindByKey(e) == true)
        { e.Handled = true; }
        else if (CommandBindings.Matches(e, "input.focus-search") && (_gallery == null || _gallerySuspended)
            && (_largeReaderOpen ? _archivePage?.IsThreadListVisible == true && !_archivePage.IsReaderFindContext(e.Source)
                : _selectedPage == WorkspacePage.Archive))
        {
            if (_archivePage?.IsReplyDraftSource(e.Source) == true
                || (_archivePage?.IsThreadFindSource(e.Source) == true && MeowChan.ArchivePage.ReaderInputIsComposing(e.Source))) return;
            e.Handled = true;
            _archivePage?.FocusArchiveTextSearch();
        }
        else if (CommandBindings.Matches(e, "input.focus-media-search") && _selectedPage == WorkspacePage.Media && _mediaPage != null && !_largeReaderOpen && (_gallery == null || _gallerySuspended))
        { e.Handled = true; _mediaPage.FocusSearch(); }
        // AP2: the diagnostics message filter is the same search field and takes Primary+F like the other pages.
        else if (DiagnosticsSegmentShown && !_largeReaderOpen && (_gallery == null || _gallerySuspended))
            _diagnosticsPage?.RouteDiagnosticFilterKey(e);
    }

    /// <summary>The shell's power commands for this key: a chord that types no text also runs while a text field has the focus (the commands that
    /// reach there say so themselves, <see cref="CommandBindings.Matches"/>); every other key stays with the field.</summary>
    internal bool CanExecuteShellPowerCommand(KeyEventArgs e) => CanExecuteShellPowerCommand(e.Source, e.Key, CommandBindings.IsTextSafeChord(e));

    internal bool CanExecuteShellPowerCommand(object? source, Key key) => CanExecuteShellPowerCommand(source, key, allowTextInput: false);

    private bool CanExecuteShellPowerCommand(object? source, Key key, bool allowTextInput) => _workspaceInitialized
        && _session.State is DesktopSessionState.Starting or DesktopSessionState.Ready or DesktopSessionState.RecoveryFailed
        && !HasBlockingProfileDecision
        && !_isClosing && IsEnabled && !WorkspaceCommandBusy && !HasVisibleShellDialog() && !HasBlockingPageDecision()
        && (allowTextInput || !CommandRouter.IsNativeInput(source, key)) && !ShellHelpOverlay.IsVisible
        && _archivePage?.IsReaderDialogOpen != true && !(_gallery is { } blocking && GalleryBlocksShellPowerCommands(blocking.BlocksUnfocusedHostKeys, _gallerySuspended))
        && !this.GetLogicalDescendants().OfType<Control>().Any(control => control.ContextMenu?.IsOpen == true
            || control is Button { Flyout.IsOpen: true } || control is MenuItem { IsSubMenuOpen: true }
            || control is ComboBox { IsDropDownOpen: true });

    // Modeless shortcuts help and Booru previews leave the main window interactive.
    private bool HasVisibleShellDialog(Window? except = null) => OwnedWindows.Any(window => window.IsVisible &&
        !ReferenceEquals(window, except) && window is not BooruResultViewerWindow
        && !(_gallery?.OwnsOverlayWindow(window) ?? false) && !MeowChan.Desktop.Views.Shortcuts.ShortcutsWindow.IsPassive(window));

    private void RefreshFullscreenButton()
    {
        if (!_workspaceInitialized) return;
        CommandBindings.Apply(FullscreenButton, "window.fullscreen", iconOnly: true);
        FullscreenButton.Content = CommandBindings.Icon("window.fullscreen", 16,
            WindowState == WindowState.FullScreen ? "fullscreen" : "windowed");
        FullscreenButton.Classes.Set("selected", WindowState == WindowState.FullScreen);
        Avalonia.Automation.AutomationProperties.SetHelpText(FullscreenButton,
            CommandBindings.Tooltip("window.fullscreen") + " · " + MeowChan.Desktop.Localization.Texts.T(WindowState == WindowState.FullScreen ? "window.fullscreen.on" : "window.fullscreen.off"));
    }

    private void RefreshShellCommands()
    {
        RefreshReaderGroupsEntry(); // URSA-12 shared localization/availability refresh.
        if (!_workspaceInitialized) return;
        RefreshFullscreenButton();
        // The help's close cross in its header bar: the catalog icon, the same name and tooltip as the former footer button.
        CommandBindings.Apply(ShellHelpClose, "window.close", iconOnly: true);
        foreach (var pair in new[] { ("ManualImportMenuItem", "import.open"), ("SettingsMenuItem", "navigation.settings"), ("AboutMenuItem", "navigation.about"),
            ("ShortcutHelpMenuItem", "viewer.shortcut-help"), ("UserGuideMenuItem", "help.user-guide"), ("ExitMenuItem", "app.quit") })
            CommandBindings.Apply(WorkspaceControl<MenuItem>(pair.Item1), pair.Item2);
        if (ToolsNavigationButton.Flyout is MenuFlyout tools)
            foreach (MenuItem item in tools.Items.OfType<MenuItem>())
                if (item.Tag is string tag && MainPageOrder.CommandIds.FirstOrDefault(id => MainPageOrder.Tag(id) == tag) is { } navigationId)
                    CommandBindings.Apply(item, navigationId);
        RefreshWorkViewMenu();
    }
}
