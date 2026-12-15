using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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

/// <summary>
/// The real inline player: the gallery's <see cref="GalleryVideoPlayer"/> (same engine, verified local stream) wrapped, not changed. The
/// picture goes into the owner's media frame, the transport into the owner's row below it through the player's existing external
/// transport host. The transport is the reader's minimal bar (play or pause, timeline, time, mute, optionally "Open in gallery"), one row
/// exactly as wide as the picture's frame: under the picture rather than over it, because a native video surface (Windows) is always
/// drawn above any overlay, and so that nothing of the picture is covered. Disposal goes through the player's own lifetime; only once its native cleanup
/// returned is the player taken out of the frame (the gallery's contract: the drawable stays owned until then).
/// </summary>
internal sealed class GalleryInlineVideoPlayer : IReaderInlineVideoPlayer
{
    private readonly Panel _area;
    private readonly GalleryEntry _entry;
    private readonly bool _silentPreview;
    private readonly PixelDecodeAdmission.Lease? _hoverPixels;
    private readonly CancellationTokenSource _show = new();
    private bool _failed, _disposed;

    internal GalleryVideoPlayer Player { get; }
    internal event Action<string>? Failed;
    internal event Action<bool>? UserPlayback;
    internal event Action? Clicked;
    internal event Action<bool>? MuteChosen;
    /// <summary>A pointer action on the bar (play, mute, the timeline's neighbours) is through: the owner puts the keys back where the reader's video keys work.</summary>
    internal event Action? ShortcutFocusRequested;

    internal GalleryInlineVideoPlayer(Panel area, Control below, Panel transportHost, GalleryEntry entry, ReaderInlineVideoOptions options, bool startMuted,
        string name, Action? openGallery = null, bool viewer = false, VideoScrubPreviewCache? scrubCache = null, string shortcutContext = "reader",
        VideoDecodingSession? videoDecoding = null, bool fixedFrame = false, bool silentPreview = false,
        ReaderHoverVideoInfo? hover = null, PixelDecodeAdmission.Lease? hoverPixels = null, bool forceSoftwareVideo = false)
    {
        Player = new GalleryVideoPlayer(hover?.SourcePixels ?? 0, forceSoftwareVideo)
        {
            Name = "ReaderInlineVideoPlayer", VideoDecoding = videoDecoding ?? new()
        };
        _hoverPixels = hoverPixels;
        _silentPreview = silentPreview;
        if (silentPreview)
        {
            Player.Focusable = false;
            Player.TransportControl.IsVisible = false;
        }
        Player.ShortcutContext = shortcutContext;
        if (fixedFrame) Player.FitInlineFrame(crop: !silentPreview);
        _area = area;
        _entry = entry;
        AutomationProperties.SetName(Player, name);
        // An inline player is created to play: the activation is the user's Play (or the opted-in muted autoplay).
        Player.Configure(autoplay: true, silentPreview || startMuted, hover != null ? 0 : options.Volume);
        Player.ConfigureSeekStep(options.SeekStepSeconds);
        Player.ConfigureVolumeWheelStep(options.VolumeWheelStep);
        // The timeline's hover preview is the gallery's (its component, cache and budget); the bar's timeline is the very slider it listens to.
        Player.ConfigureScrubPreview(scrubCache);
        // The loop switch of its place (the gallery's "Repeat video" for a video in a post, the sidebar's own for the viewer): a silent
        // preference, not a user toggle; the video loops from its first play on.
        Player.SetLoopEnabled(hover != null || (viewer ? options.SidebarLoop : options.Repeat));
        Player.MuteChosen += muted => MuteChosen?.Invoke(muted);
        Player.PlaybackFailed += () => { _failed = true; Failed?.Invoke(Texts.T("reader.video.failed", Texts.T("gallery.mediaUnavailable"))); };
        Player.DiagnosticNotice += message => { if (!string.IsNullOrWhiteSpace(message)) Failed?.Invoke(Texts.T("reader.video.failed", message)); };
        Player.CleanupDiagnostic += message => Failed?.Invoke(message);
        Player.UserPlaybackRequested += playing => UserPlayback?.Invoke(playing);
        Player.ShortcutFocusRequested += () => ShortcutFocusRequested?.Invoke();
        // The slot owns picture clicks, independently of the transport hosted below the frame.
        Player.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            Clicked?.Invoke();
        }, RoutingStrategies.Bubble);
        // Under the slot's activator, which covers a paused older video so a click or Enter continues it.
        int index = area.Children.IndexOf(below);
        if (index >= 0) area.Children.Insert(index, Player); else area.Children.Add(Player);
        Button? open = null;
        if (openGallery != null)
        {
            open = new Button { Name = "ReaderInlineVideoOpen", Classes = { "media-control" } };
            CommandBindings.Apply(open, "gallery.open", iconOnly: true, iconSize: 18);
            open.Click += (_, e) => { e.Handled = true; openGallery(); };
            PointerFocusReclaim.SetExempt(open, true); // it hands the keys to the gallery that opens, not back to the reader
        }
        Player.UseMinimalTransport(open);
        Player.SetExternalTransportHost(transportHost);
    }

    public bool IsPlaying => !_failed && !_disposed && Player.PlaybackMode == VideoPlaybackMode.Playing;

    public Task StartAsync() => _disposed ? Task.CompletedTask : Player.ShowAsync(_entry, _show.Token);
    public Task PlayAsync() { _failed = false; return _disposed ? Task.CompletedTask : Player.PlayAsync(); }
    public Task PauseAsync() => _disposed ? Task.CompletedTask : Player.PauseAsync();

    public void ApplyLive(int? volume, bool? repeat, bool? muted = null)
    {
        if (_disposed) return;
        if (_hoverPixels == null && volume.HasValue) Player.ConfigureVolume(volume.Value);
        if (_hoverPixels == null && repeat.HasValue) Player.SetLoopEnabled(repeat.Value);
        // "Start muted" changed: the video shown now mutes or unmutes (the speaker is the player's own; this is not the person's session choice).
        if (!_silentPreview && muted.HasValue && Player.Muted != muted.Value) _ = Player.ToggleMuteAsync();
    }

    /// <summary>True when the player's native cleanup failed: it stays in the frame, hidden and disabled, still owning its drawable.</summary>
    internal bool CleanupPending { get; private set; }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _show.Cancel(); } catch (ObjectDisposedException) { }
        try
        {
            await InlineVideoDisposal.DisposeAsync(() => Player.DisposeAsync(), () => _area.Children.Remove(Player), () =>
            {
                // Ownership is retained (the gallery's contract): the drawable stays where it is, but nothing shows or takes input.
                CleanupPending = true;
                Player.IsVisible = false;
                Player.IsEnabled = false;
            });
        }
        finally
        {
            if (CleanupPending) _hoverPixels?.RetainCharge();
            _hoverPixels?.Dispose();
            _show.Dispose();
        }
    }
}

/// <summary>
/// The disposal contract of an inline player's frame (the gallery's own): the player leaves the frame only once its native cleanup
/// returned. When the cleanup failed it stays (the caller hides it) and the failure is raised once, to the caller.
/// </summary>
internal static class InlineVideoDisposal
{
    internal static async Task DisposeAsync(Func<ValueTask> disposePlayer, Action removeFromFrame, Action retainAfterFailure)
    {
        ArgumentNullException.ThrowIfNull(disposePlayer);
        ArgumentNullException.ThrowIfNull(removeFromFrame);
        ArgumentNullException.ThrowIfNull(retainAfterFailure);
        try { await disposePlayer(); }
        catch
        {
            retainAfterFailure();
            throw;
        }
        removeFromFrame();
    }
}

internal readonly record struct InlineVideoResume(string Key, long Position, bool? Muted = null);

/// <summary>
/// One place in the reader where a video can play inline: a post's attachment or the media sidebar. It owns the activator button over
/// the poster (named for the video, a click plays), the row under the frame with the moved transport, a visible error line and a
/// polite live region that announces play and pause. Only the reader's current video shows its transport (one set of video controls
/// in the reader at a time). Nothing is created until the video is asked to play. A hidden host or a playback handoff
/// returns the player and leaves the poster available to play again.
/// </summary>
internal sealed class ReaderInlineVideoSlot : IReaderInlineVideoOwner
{
    // The compact bar plus the vertical padding of workspace-media-transport.in-dock.
    internal const double ReservedTransportHeight = InlineVideoBarLayout.RowHeight + 2 * WorkspaceMetrics.Space4;
    private readonly Panel _area;
    private readonly bool _activatorWhenIdle;
    private readonly bool _trackViewport;
    private readonly bool _silentPreview;
    private readonly bool _centeredPlay;
    private Rect? _viewport;
    // "in-dock": the bar's own strip style of the gallery's dock (no side inset, 4 dip above and below its 32 dip controls).
    private readonly Panel _transportHost = new() { Name = "ReaderInlineVideoTransport", Classes = { "in-dock" } };
    private readonly TextBlock _error = new() { Name = "ReaderInlineVideoError", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _live = new() { Name = "ReaderInlineVideoLive", Opacity = 0, IsHitTestVisible = false, Height = 0 };
    private ReaderInlineVideoController? _controller;
    private GalleryInlineVideoPlayer? _player;
    private CancellationTokenSource? _activation;
    private string? _key;
    private string? _lastOfferedKey;
    private string? _autoplaySuppressedKey;
    private InlineVideoResume? _returnPlayback;
    private string? _posterKey;
    private Func<CancellationToken, Task<GalleryEntry?>>? _resolve;
    private string _name = string.Empty;
    private Action? _openGallery;
    private string? _playerKey;
    private (IPointer Pointer, string? Key)? _pointerPlay;
    private (IPointer Pointer, int ClickCount, string Key)? _picturePress;
    private (IPointer Pointer, string? Key)? _pictureDoubleClick;
    private bool _current;
    private bool _startsBlocked;
    private bool _localPreviewExposed = true;
    private bool _showRetiredActivator;

    /// <summary>
    /// Whether one of the owner's own commands has a key (the argument says whether the key is a command's gesture): the video key then gives way to it.
    /// The reader's by default; the Media page's panel sets its page's.
    /// </summary>
    internal string ShortcutContext { get; set; } = "reader";
    internal Func<Func<string, bool>, bool> OwnerClaims { get; set; } = ReaderVideoKeys.ReaderClaims;

    /// <summary>The identity of an attachment for the slot: the same file at the same place of a rebuilt row keeps its player. A legacy row without a
    /// revision key tells a replaced file only by its checksum, so the checksum is part of the identity.</summary>
    internal static string KeyOf(MeowChan.Archive.CapturedAttachment attachment) => string.Join("\n", attachment.Position,
        attachment.MediaId ?? string.Empty, attachment.Variant, attachment.OriginalFileName ?? string.Empty, attachment.AttachmentRevisionKey ?? string.Empty,
        attachment.ExpectedMd5 ?? string.Empty);

    internal ReaderInlineVideoSlot(Panel area, bool activatorWhenIdle, bool trackViewport = false, bool showPlayMark = false,
        Rect? initialViewport = null, bool silentPreview = false, bool centeredPlay = false)
    {
        _area = area;
        _activatorWhenIdle = activatorWhenIdle;
        _trackViewport = trackViewport;
        _silentPreview = silentPreview;
        _centeredPlay = centeredPlay;
        _viewport = initialViewport;
        Activator = CreateActivator();
        if (showPlayMark || centeredPlay) AddPlayMark(area, Activator);
        if (centeredPlay)
        {
            Activator.HorizontalAlignment = HorizontalAlignment.Center;
            Activator.VerticalAlignment = VerticalAlignment.Center;
            Activator.Focusable = true;
            Activator.IsTabStop = true;
        }
        area.AddHandler(InputElement.PointerPressedEvent, OnPicturePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        area.AddHandler(InputElement.PointerReleasedEvent, OnPictureReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        area.PointerCaptureLost += (_, e) =>
        {
            if (_pictureDoubleClick?.Pointer == e.Pointer && e.Pointer.Captured != area) _pictureDoubleClick = null;
        };
        area.DoubleTapped += (_, e) =>
        {
            if (_openGallery is not { } open || !CanPlayHere() || !IsVideoPictureSource(e.Source)) return;
            e.Handled = true;
            open();
        };
        // A pointer click on the activator is told apart from Space on it: pointer play gives the focus back, keyboard play moves it to the bar.
        // The full-frame activator opens the offered medium with Enter. The dedicated play button keeps native activation.
        Activator.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (_centeredPlay || e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _openGallery == null) return;
            e.Handled = true;
            if (CanPlayHere()) _openGallery();
            else ReturnFocusToOwner();
        }, RoutingStrategies.Tunnel);
        Activator.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(Activator).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                _pointerPlay = (e.Pointer, _key);
        }, RoutingStrategies.Tunnel);
        Activator.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || _pointerPlay is not { } press || press.Pointer != e.Pointer) return;
            Dispatcher.UIThread.Post(() => { if (_pointerPlay is { } current && current == press) _pointerPlay = null; }, DispatcherPriority.Background);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Activator.PointerCaptureLost += (_, e) => { if (_pointerPlay?.Pointer == e.Pointer) _pointerPlay = null; };
        Activator.Click += (_, e) =>
        {
            e.Handled = true;
            var pointer = _pointerPlay;
            _pointerPlay = null;
            bool canActivate = CanPlayHere() && (pointer is not { } press || press.Key == _key
                && (_area.FindAncestorOfType<ReaderMediaSidebar>() is not { } sidebar || sidebar.CanPlayFromFrame(press.Pointer, _posterKey)));
            if (canActivate && _centeredPlay)
            {
                // This target always plays, even when the stage makes a picture click open the gallery.
                OpenActions.Start(() => PlayAsync(muted: false, pointer: pointer.HasValue), "reader.video.play");
                return;
            }
            if (!canActivate)
            {
                ReturnFocusToOwner();
                return;
            }
            if (pointer.HasValue && PictureActivated is { } activate && StageTransportOverlay) activate();
            else OpenActions.Start(() => PlayAsync(muted: false, pointer: pointer.HasValue), "reader.video.play");
        };
        area.Children.Add(Activator);
        Activator.AttachedToVisualTree += (_, _) =>
        {
            ShortcutService.Changed += RefreshActivationHelp;
            if (showPlayMark || centeredPlay) Texts.Changed += OnPreviewLanguageChanged;
            RefreshActivationHelp();
        };
        Activator.DetachedFromVisualTree += (_, _) =>
        {
            ShortcutService.Changed -= RefreshActivationHelp;
            if (showPlayMark || centeredPlay) Texts.Changed -= OnPreviewLanguageChanged;
        };
        _error.Classes.Add("workspace-error");
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(_live, AutomationLiveSetting.Polite);
        Row = new ReaderInlineVideoRow(_transportHost, _error, _live) { IsVisible = false };
        if (trackViewport)
        {
            area.EffectiveViewportChanged += (_, e) =>
            {
                _viewport = e.EffectiveViewport;
                RetireOutsideViewport();
                RetryPlaybackHandoff();
            };
            area.SizeChanged += (_, _) => RecheckViewport();
            area.DetachedFromVisualTree += (_, _) => _viewport = null;
        }
        void HidePlayback()
        {
            _returnPlayback = null;
            ForgetPictureClick();
            SuppressAutoplay();
            HostHidden?.Invoke();
            OpenActions.Start(RetireForHostAsync, "reader.video.host-hidden");
        }
        _ = new VideoPlaybackHost(area, visible =>
        {
            if (!visible) HidePlayback();
        });
        // Keys on the video's own surface (not its buttons, which handle Enter and Space themselves): Enter and Space play or pause, the
        // reader's video keys act on it (bubble). The reader's navigation keys come first (tunnel): the timeline never keeps the arrows.
        if (silentPreview) return;
        foreach (Control target in new Control[] { area, Row })
        {
            target.AddHandler(InputElement.KeyDownEvent, (_, e) => OnKeyDown(e), RoutingStrategies.Bubble);
            target.AddHandler(InputElement.KeyDownEvent, (_, e) => OnNavigationKey(e), RoutingStrategies.Tunnel);
        }
    }

    private bool IsVideoPictureSource(object? source) => !_centeredPlay && source is Visual visual
        && !MediaActions.MediaMenuPresenter.IsNativeTextSource(visual)
        && (Contains(Activator, visual) || Player is { } player && _playerKey == _key && Contains(player, visual));

    private static bool Contains(Control surface, Visual source) => surface.IsEffectivelyVisible
        && (ReferenceEquals(surface, source) || surface.IsVisualAncestorOf(source));

    private bool CanOpenFromPicture(IPointer pointer) => IsOffered && CanPlayHere()
        && (_area.FindAncestorOfType<ReaderMediaSidebar>() is not { } sidebar || sidebar.CanPlayFromFrame(pointer, _posterKey));

    private void OnPicturePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse) return;
        var previous = _picturePress;
        _picturePress = null;
        if (e.Handled || _openGallery == null || _key is not { } key || !IsVideoPictureSource(e.Source)
            || e.GetCurrentPoint(_area).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || !CanOpenFromPicture(e.Pointer)) return;

        _picturePress = (e.Pointer, e.ClickCount, key);
        if (e.ClickCount % 2 != 0 || previous is not { } first || first.Pointer != e.Pointer
            || first.ClickCount + 1 != e.ClickCount || first.Key != key) return;

        // The first click can replace the activator with a player under the same point.
        // Avalonia pairs taps on the same captured element. Pair mouse clicks on the slot.
        e.Handled = true;
        // Releasing the old target's capture can bubble through this slot during Capture.
        e.Pointer.Capture(_area);
        if (ReferenceEquals(e.Pointer.Captured, _area)) _pictureDoubleClick = (e.Pointer, key);
    }

    private void OnPictureReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || _pictureDoubleClick is not { } click || click.Pointer != e.Pointer) return;
        _pictureDoubleClick = null;
        bool handled = e.Handled;
        e.Handled = true;
        if (!ReferenceEquals(e.Pointer.Captured, _area)) return;
        e.Pointer.Capture(null);
        if (!handled && click.Key != null && _key == click.Key && _openGallery is { } open && CanOpenFromPicture(e.Pointer)
            && IsVideoPictureSource(MiddleClickTracker.HitAt(e, _area))) open();
    }

    private void ForgetPictureClick()
    {
        _picturePress = null;
        // Consume an already captured release even when its video has gone away.
        if (_pictureDoubleClick is { } click) _pictureDoubleClick = (click.Pointer, null);
    }

    internal static Button CreateActivator() => new()
    {
        Name = "ReaderInlineVideoPlay", Classes = { "video-activator" }, Focusable = false, IsTabStop = false,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, IsVisible = false,
        Cursor = new Cursor(StandardCursorType.Hand)
    };

    internal static void AddPlayMark(Panel area, Button activator)
    {
        VideoPlayMarkView mark = new() { Name = "ReaderInlineVideoPlayMark" };
        activator.HorizontalContentAlignment = HorizontalAlignment.Center;
        activator.VerticalContentAlignment = VerticalAlignment.Center;
        activator.Content = mark;
        void Resize(object? sender, SizeChangedEventArgs e) => mark.Diameter = VideoPlayMark.Diameter(e.NewSize);
        activator.AttachedToVisualTree += (_, _) =>
        {
            area.SizeChanged += Resize;
            mark.Diameter = VideoPlayMark.Diameter(area.Bounds.Size);
        };
        activator.DetachedFromVisualTree += (_, _) => area.SizeChanged -= Resize;
    }

    private void RefreshActivationHelp()
    {
        string help = _centeredPlay ? Texts.T("detail.stageVideoHint") : ReaderShortcutHelp.PlayHint(ShortcutContext);
        AutomationProperties.SetHelpText(Activator, help);
        ToolTip.SetTip(Activator, help);
    }

    private void OnPreviewLanguageChanged(object? sender, EventArgs e)
    {
        void Refresh()
        {
            RefreshActivationLabel();
            RefreshActivationHelp();
        }
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }

    private void RefreshActivationLabel() =>
        AutomationProperties.SetName(Activator, Texts.T("reader.video.play", _name.Length > 0 ? _name : Texts.T("reader.video.unnamed")));

    /// <summary>The row under the frame as its type (the owner gives it the frame's width).</summary>
    internal ReaderInlineVideoRow Row { get; }

    /// <summary>The "Play video here" button over the poster or a paused older video.</summary>
    internal Button Activator { get; }
    /// <summary>The row the owner places under the media frame: transport (current video only), error line, live region.</summary>
    internal Control Below => Row;
    internal bool IsLive => _player != null;

    /// <summary>Fence starts and hide the native surface before asynchronously retiring a masked player.</summary>
    internal void SetLocalPreviewExposure(bool exposed)
    {
        if (_localPreviewExposed == exposed) return;
        _localPreviewExposed = exposed;
        if (!exposed)
        {
            ForgetPictureClick();
            if (_player is { } player)
            {
                player.Player.IsVisible = false;
                player.Player.DismissScrubPreview();
            }
            if (_player is not null || _activation is not null)
                OpenActions.Start(RetireForHostAsync, "reader.video.preview-masked");
        }
        UpdatePresentation();
    }

    internal bool IsOffered => _localPreviewExposed && !_startsBlocked && _key != null && _controller?.Options.Enabled == true;
    internal bool CanAutoplay => IsOffered && CanPlayHere() && _key != _autoplaySuppressedKey;
    internal bool IsPlaying => _player?.IsPlaying == true;
    internal bool IsSilentPreview => _silentPreview;
    internal string LiveText => _live.Text ?? string.Empty;
    internal string ErrorText => _error.IsVisible ? _error.Text ?? string.Empty : string.Empty;
    internal GalleryVideoPlayer? Player => _player?.Player;
    internal Task ActivationTask { get; private set; } = Task.CompletedTask;

    // Sample before the host is hidden and retires its native player. Resume only if the
    // same video is still offered when the originating panel is shown again.
    internal Action? CapturePlayingReturn()
    {
        if (_key is not { } key || _playerKey != key || _player is not { IsPlaying: true } playing) return null;
        long position = playing.Player.PositionMs;
        return () => _returnPlayback = new(key, position);
    }

    /// <summary>Capture the running video's position and mute state before changing Downloads tabs.</summary>
    internal InlineVideoResume? CapturePlaybackHandoff() =>
        _key is { } key && _playerKey == key && _player is { IsPlaying: true } playing
            ? new(key, playing.Player.PositionMs, playing.Player.Muted) : null;

    /// <summary>r93: this slot resumes that video at that place as soon as it offers it on a visible stage.</summary>
    internal void ResumeWhenOffered(InlineVideoResume playing) => _returnPlayback = playing;

    internal void RetryPlaybackHandoff()
    {
        if (_returnPlayback is { Muted: not null } saved) QueueReturnPlayback(saved);
    }

    private void QueueReturnPlayback(InlineVideoResume saved)
    {
        if (_key != saved.Key) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_returnPlayback == saved && _key == saved.Key && !IsLive && _activation == null)
                OpenActions.Start(() => PlayAsync(), "reader.video.return");
        }, DispatcherPriority.Loaded);
    }

    internal Action? HostHidden { get; set; }
    internal Action? PresentationChanged { get; set; }
    internal Action? PictureActivated { get; init; }
    internal bool ContainVideoFrame { get; init; }
    internal bool ForceSoftwareVideo { get; init; }
    // A software stage is clipped by Avalonia even on Windows. During redocking its
    // new bounds can arrive before the effective viewport catches up.
    private bool UsesNativeSurface => !ForceSoftwareVideo && ReaderInlineVideoRules.NativeSurface;
    internal bool StageTransportOverlay
    {
        get => _transportHost.Classes.Contains("dock-stage-transport");
        init => _transportHost.Classes.Set("dock-stage-transport", value);
    }
    internal Func<bool>? DeferViewportRetirement { get; init; }
    internal ReaderHoverVideoInfo? HoverPreviewInfo { get; set; }

    private bool InViewport()
    {
        if (!_trackViewport) return true;
        Rect bounds = new(_area.Bounds.Size);
        return _viewport is { } viewport && FitsViewport(viewport, bounds, UsesNativeSurface);
    }

    // The effective viewport and arranged bounds can round to adjacent DIPs on resize.
    internal static bool FitsViewport(Rect viewport, Rect bounds, bool nativeSurface) =>
        viewport.Intersects(bounds) && (!nativeSurface || viewport.Inflate(1).Contains(bounds));

    private bool CanPlayHere() => _localPreviewExposed && VideoPlaybackHost.CanPlay(_area) && InViewport()
        && _area.FindAncestorOfType<ReaderMediaSidebar>()?.IsShowingStalePicture != true;

    private void RetireOutsideViewport()
    {
        if ((_activation != null || _player != null) && DeferViewportRetirement?.Invoke() != true && !InViewport())
            OpenActions.Start(RetireForHostAsync, "reader.video.out-of-viewport");
    }

    internal void RecheckViewport()
    {
        if (_activation != null || _player != null)
            Dispatcher.UIThread.Post(RetireOutsideViewport, DispatcherPriority.Loaded);
    }

    internal void OfferSavedPreview(ReaderInlineVideoController? controller, GalleryEntry? entry,
        Func<bool> current, Action openGallery)
    {
        if (controller == null || entry is not { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false } || !current())
        {
            WithdrawPreview();
            return;
        }
        string key = string.Join("\n", entry.EntryKey, entry.Asset.Sha256);
        Offer(controller, key, token => Task.FromResult<GalleryEntry?>(!token.IsCancellationRequested && current() ? entry : null),
            entry.Asset.OriginalFileName ?? entry.Asset.RequestedFileName, openGallery);
    }

    internal void WithdrawPreview()
    {
        if (_key == null) return;
        OpenActions.Start(RetireForHostAsync, "reader.video.host-hidden");
        Offer(null, null, null, string.Empty);
    }

    internal bool IsPlayerFor(GalleryVideoPlayer player, string? key) => ReferenceEquals(Player, player) && _playerKey == key;

    /// <summary>
    /// The video this slot can play now (a key per attachment, so a rebuilt row keeps a running player), or none. A different video
    /// or none gives the player back. <paramref name="controller"/> null or switched off offers nothing.
    /// </summary>
    internal void Offer(ReaderInlineVideoController? controller, string? key, Func<CancellationToken, Task<GalleryEntry?>>? resolve, string name,
        Action? openGallery = null, string? posterKey = null)
    {
        if (_startsBlocked) return;
        bool usable = controller is { Options.Enabled: true } && key != null && resolve != null;
        if (!usable) { key = null; resolve = null; name = string.Empty; }
        // A tab handoff carries the actual mute state. The target tab can offer its old
        // selection before revealing the carried video. Once offered, leaving that video ends the handoff.
        if (_returnPlayback is { Muted: not null } handoff && _key == handoff.Key && key != handoff.Key)
            _returnPlayback = null;
        if (!ReferenceEquals(controller, _controller) || !string.Equals(key, _key, StringComparison.Ordinal))
        {
            ForgetPictureClick();
            OpenActions.Start(ReleaseAsync, "reader.video.release");
            _showRetiredActivator = false;
        }
        if (key != null)
        {
            bool visible = VideoPlaybackHost.CanPlay(_area);
            if (key != _lastOfferedKey && visible) _autoplaySuppressedKey = null;
            _lastOfferedKey = key;
            if (!visible && _autoplaySuppressedKey != null) _autoplaySuppressedKey = key;
        }
        _controller = controller;
        _key = key;
        _posterKey = posterKey ?? key;
        _resolve = resolve;
        _name = name;
        _openGallery = usable ? openGallery : null;
        RefreshActivationLabel();
        RefreshActivationHelp();
        if (!usable)
        {
            _live.Text = string.Empty;
            ShowError(null);
        }
        else
        {
            UpdatePresentation();
            if (_returnPlayback is { } saved && VideoPlaybackHost.CanPlay(_area))
            {
                if (saved.Key == key) QueueReturnPlayback(saved);
                else if (saved.Muted == null) _returnPlayback = null;
            }
        }
    }

    /// <summary>Click, Enter or autoplay: plays the offered video here (creating its player if the bound allows), or resumes it.</summary>
    internal Task PlayAsync(bool muted = false) => PlayAsync(muted, pointer: false);

    internal Task AutoplayAsync(bool muted = false) => CanAutoplay ? PlayAsync(muted) : Task.CompletedTask;
    internal void SuppressAutoplay() => _autoplaySuppressedKey = _lastOfferedKey;

    internal Task PlayAsync(bool muted, bool pointer)
    {
        if (_controller is not { } controller || controller.PlaybackGate?.GalleryOwnsPlayback == true
            || !IsOffered || !CanPlayHere()) return Task.CompletedTask;
        InlineVideoResume? resume = _returnPlayback is { } saved && saved.Key == _key ? saved : null;
        bool focus = resume == null && Activator.IsKeyboardFocusWithin && !pointer;
        Task task;
        if (_player != null) task = ActivationTask = ResumeAsync(controller, focus);
        else if (_activation != null) return ActivationTask; // already loading
        else
        {
            // A stage's autoplay may arrive before the queued resume. Both start paths take the same handoff.
            if (resume != null) _returnPlayback = null;
            CancellationTokenSource activation = new();
            _activation = activation;
            task = ActivationTask = CreateAsync(controller, activation, muted, focus, resume);
        }
        // The play button hides itself once the video runs; after a click the focus goes back where the reader's keys work (not into the bar).
        if (pointer && PointerPlayFocus is { } back)
            _ = task.ContinueWith(_ => Dispatcher.UIThread.Post(back, DispatcherPriority.Loaded), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// After a click on the bar's own buttons (mute, play or pause) the keys go back to the owner, as after a click on the activator: the owner's hook
    /// (<see cref="PointerPlayFocus"/>: the sidebar's posts, the Media page's grid), else the post row the video sits in, so Space plays or pauses
    /// the video and the reader's keys keep working instead of pressing the clicked button again. Keyboard activation keeps the focus on the bar.
    /// </summary>
    private void ReturnFocusToOwner()
    {
        if (PointerPlayFocus is { } owner) { owner(); return; }
        _area.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer);
    }

    /// <summary>
    /// Where the focus goes after a pointer click started or resumed the video here (the owner's posts or grid), so Up and Down keep moving the reader
    /// and the video keys keep acting on the video; a keyboard start puts it on the bar's play button instead. Unset leaves the focus alone.
    /// </summary>
    internal Action? PointerPlayFocus { get; set; }

    private async Task ResumeAsync(ReaderInlineVideoController controller, bool focus)
    {
        if (await controller.PlayAsync(this) && focus) FocusTransport();
    }

    private async Task CreateAsync(ReaderInlineVideoController controller, CancellationTokenSource activation, bool muted, bool focus, InlineVideoResume? resume)
    {
        string? key = _key;
        long? galleryClaim = controller.PlaybackGate?.GalleryClaimVersion;
        bool Current() => ReferenceEquals(_activation, activation) && !activation.IsCancellationRequested
            && controller.PlaybackGate?.GalleryClaimVersion == galleryClaim && controller.PlaybackGate?.GalleryOwnsPlayback != true
            && ReferenceEquals(_controller, controller) && _key == key && IsOffered && CanPlayHere();
        try
        {
            ShowError(null);
            GalleryEntry? entry = _resolve == null ? null : await _resolve(activation.Token);
            if (!Current()) return;
            if (entry == null) { ShowError(Texts.T("archive.notSaved")); return; }
            if (entry.Kind != SavedMediaKind.Video) { ShowError(Texts.T("reader.sidebar.unavailable")); return; }
            if (ReaderInlineVideoRules.LimitReason(controller.Options, entry.Asset.Length, _name) is { } reason) { ShowError(reason); return; }
            ReaderInlineVideoOptions options = controller.Options;
            bool playing = await controller.PlayAsync(this, () =>
            {
                // The controller yields before creating a player, so a release may have cancelled this activation.
                activation.Token.ThrowIfCancellationRequested();
                bool startMuted = ReaderInlineVideoRules.StartMutedForSlot(options, controller.SessionMuted,
                    viewer: _activatorWhenIdle, autoplay: muted, resumedMuted: resume?.Muted);
                GalleryInlineVideoPlayer player = CreatePlayer(entry, options, controller, startMuted);
                player.Player.InitialPlaybackPosition = resume?.Position;
                player.Player.ReleaseInlineHost = () => ReferenceEquals(_player, player) ? RetireForHostAsync() : Task.CompletedTask;
                player.MuteChosen += muted => controller.SessionMuted = muted;
                player.Failed += message => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_player, player)) ShowError(message); });
                player.UserPlayback += playing => { if (ReferenceEquals(_player, player)) controller.OnUserPlayback(this, playing); };
                player.ShortcutFocusRequested += () => { if (ReferenceEquals(_player, player)) ReturnFocusToOwner(); };
                player.Clicked += () =>
                {
                    if (!ReferenceEquals(_player, player)) return;
                    if (PictureActivated is { } activate) activate();
                    else if (!_silentPreview) OpenActions.Start(() => controller.ToggleAsync(this), "reader.video.toggle");
                };
                _player = player;
                _playerKey = key;
                UpdatePresentation();
                return player;
            }, canCreate: Current);
            if (playing && focus && Current() && _player is { } started)
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_player, started) && !_startsBlocked) FocusTransport();
                }, DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) { }
        catch (ArchiveAttachmentNotSavedException error)
        {
            if (Current()) ShowError(Texts.T(error.Key));
        }
        // Shutdown awaits ActivationTask to prove the resolver released its native decoder.
        catch (Exception error) when (error is not (OutOfMemoryException or VideoPosterDecoder.NativeReleaseException))
        {
            if (Current())
            {
                string cause = UserFacingError.Report(error, "Starting an inline reader video");
                if (error is IOException or InvalidDataException) cause = Texts.T("gallery.video.error.read");
                ShowError(Texts.T("reader.video.failed", cause));
            }
        }
        finally
        {
            if (ReferenceEquals(_activation, activation)) _activation = null;
            activation.Dispose();
        }
    }

    private GalleryInlineVideoPlayer CreatePlayer(GalleryEntry entry, ReaderInlineVideoOptions options,
        ReaderInlineVideoController controller, bool startMuted)
    {
        ReaderHoverVideoInfo? hover = HoverPreviewInfo;
        PixelDecodeAdmission.Lease? pixels = hover is { } info
            ? PixelDecodeAdmission.Shared.TryAcquireWithinBudget(info.PlaybackBytes) ?? throw new OperationCanceledException()
            : null;
        try
        {
            GalleryInlineVideoPlayer player = new(_area, Activator, _transportHost, entry, options,
                startMuted,
                _name.Length > 0 ? _name : Texts.T("reader.video.unnamed"), StageTransportOverlay ? null : _openGallery,
                viewer: _activatorWhenIdle, scrubCache: controller.ScrubCache, shortcutContext: ShortcutContext,
                videoDecoding: controller.PlaybackGate?.VideoDecoding, fixedFrame: _trackViewport || _silentPreview,
                silentPreview: _silentPreview, hover: hover, hoverPixels: pixels, forceSoftwareVideo: ForceSoftwareVideo);
            if (StageTransportOverlay) player.Player.FitBooruPicture();
            else if (ContainVideoFrame) player.Player.FitInlineFrame(crop: false);
            if (PictureActivated != null) player.Player.Focusable = false;
            return player;
        }
        catch
        {
            pixels?.Dispose();
            throw;
        }
    }

    internal Task ToggleAsync() => _player != null && _controller != null ? _controller.ToggleAsync(this) : PlayAsync();

    internal Task PauseAsync() => _player != null && _controller != null ? _controller.PauseAsync(this) : Task.CompletedTask;

    internal Task RetireForHostAsync()
    {
        SuppressAutoplay();
        if (_controller?.IsLive(this) == true)
        {
            _showRetiredActivator = true;
            ((IReaderInlineVideoOwner)this).PlaybackChanged(false);
        }
        return ReleaseAsync();
    }

    /// <summary>Gives the player back (no-op without one); an activation still resolving its file is cancelled.</summary>
    internal Task ReleaseAsync()
    {
        CancellationTokenSource? activation = _activation;
        _activation = null;
        try { activation?.Cancel(); } catch (ObjectDisposedException) { }
        return _controller?.ReleaseAsync(this) ?? Task.CompletedTask;
    }

    internal Task CloseForShutdownAsync()
    {
        _startsBlocked = true;
        _openGallery = null;
        Task release = ReleaseAsync();
        UpdatePresentation();
        return Task.WhenAll(ActivationTask, release);
    }

    /// <summary>The page applies the viewport rule (scrolled out pauses; on a native surface, partly out releases).</summary>
    internal void ApplyViewport(bool intersects, bool fullyVisible)
    {
        ReaderInlineVideoRules.ViewportAction action = ReaderInlineVideoRules.OnViewport(intersects, fullyVisible, UsesNativeSurface);
        if (action == ReaderInlineVideoRules.ViewportAction.Keep) return;
        if (_activation != null)
        {
            SuppressAutoplay();
            OpenActions.Start(ReleaseAsync, "reader.video.out-of-viewport");
            return;
        }
        if (_player == null) return;
        switch (action)
        {
            case ReaderInlineVideoRules.ViewportAction.Pause: _ = PauseAsync(); break;
            case ReaderInlineVideoRules.ViewportAction.Release: _ = ReleaseAsync(); break;
        }
    }

    // Tunnel, before the control sees the key. Up, Down and the page keys never belong to a video control: they move the reader's posts (by its bindings)
    // from the play button, the timeline or the picture alike, so a click on a video never costs the keyboard its place in the reader. Left and Right
    // are the video's: the timeline seeks with them (its own keys), and on the picture they seek by the seek step; without a player they go on
    // to the reader. A key the reader does not bind stays with the control (a rebinding never costs the keyboard a function).
    private void OnNavigationKey(KeyEventArgs e)
    {
        if (e.Handled || !IsOffered || !ReaderVideoKeys.IsNavigationKey(e.Key)) return;
        bool inTimeline = e.Source is Visual source && source.GetSelfAndVisualAncestors().Any(node => node is Slider);
        switch (ReaderVideoKeys.OwnerOf(e.Key, e.KeyModifiers, inTimeline, _player != null))
        {
            case VideoControlKeyOwner.Reader:
                if (_controller?.NavigationKeys is { } route && route(e)) e.Handled = true;
                break;
            case VideoControlKeyOwner.Seek:
                if (_player?.Player is { } player)
                {
                    e.Handled = true;
                    player.SeekByStep(forward: e.Key == Key.Right);
                }
                break;
        }
    }

    private void OnKeyDown(KeyEventArgs e)
    {
        if (e.Handled || !IsOffered) return;
        // Enter opens the offered medium; Space controls playback. Buttons retain their native activation.
        if (e.Source is not Button)
        {
            if (!_activatorWhenIdle && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _openGallery != null)
            {
                e.Handled = true;
                _openGallery();
                return;
            }
            switch (ReaderInlineVideoRules.Classify(e.Key, e.KeyModifiers))
            {
                case ReaderInlineVideoRules.KeyAction.Play:
                    e.Handled = true;
                    OpenActions.Start(() => PlayAsync(), "reader.video.play");
                    return;
                case ReaderInlineVideoRules.KeyAction.Toggle:
                    if (CommandBindings.Matches(e, "video.play-pause") && !OwnerClaims(id => CommandBindings.Matches(e, id)))
                    {
                        e.Handled = true;
                        OpenActions.Start(ToggleAsync, "reader.video.toggle");
                        return;
                    }
                    break;
            }
        }
        // The other video keys: the gallery's commands from the bindings (the text-input guard is the binding match's own).
        ReaderVideoAction action = ReaderVideoKeys.Classify(id => CommandBindings.Matches(e, id));
        if (action == ReaderVideoAction.None || action == ReaderVideoAction.PlayPause || OwnerClaims(id => CommandBindings.Matches(e, id))) return;
        e.Handled = true;
        OpenActions.Start(() => ExecuteAsync(action), "reader.video.key");
    }

    /// <summary>One of the reader's video keys on this video. Without a live player only play or pause (which creates it) does anything.</summary>
    internal Task ExecuteAsync(ReaderVideoAction action)
    {
        if (_silentPreview || !IsOffered) return Task.CompletedTask;
        if (action == ReaderVideoAction.PlayPause) return ToggleAsync();
        if (_player?.Player is not { } player) return Task.CompletedTask;
        switch (action)
        {
            case ReaderVideoAction.Mute: return player.ToggleMuteAsync();
            case ReaderVideoAction.Loop: player.ToggleLoopByKey(); break;
            case ReaderVideoAction.StepBack: player.SeekByStep(forward: false); break;
            case ReaderVideoAction.StepForward: player.SeekByStep(forward: true); break;
            case ReaderVideoAction.Slower: player.StepRate(-1); break;
            case ReaderVideoAction.Faster: player.StepRate(1); break;
            case ReaderVideoAction.NormalSpeed: player.StepRate(0); break;
            case ReaderVideoAction.NextFrame: return player.StepFrameAsync();
        }
        return Task.CompletedTask;
    }

    private void FocusTransport()
    {
        // The transport's play/pause button: the next stop after the activator, which gives way once the video plays.
        Button? playPause = _transportHost.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "GalleryVideoPlayPause");
        if (playPause?.IsEffectivelyVisible == true) playPause.Focus(NavigationMethod.Tab);
    }

    private void ShowError(string? message)
    {
        _error.Text = message ?? string.Empty;
        _error.IsVisible = !string.IsNullOrEmpty(message);
        UpdatePresentation();
    }

    private void UpdatePresentation()
    {
        bool live = _player != null;
        _transportHost.IsVisible = _localPreviewExposed && !_silentPreview && live && _current;
        Activator.IsVisible = !_silentPreview && (_centeredPlay || PictureActivated == null) && IsOffered
            && (live ? !_current : _centeredPlay || _activatorWhenIdle || _showRetiredActivator);
        Row.IsVisible = _localPreviewExposed && !_silentPreview && (_transportHost.IsVisible || _error.IsVisible || !string.IsNullOrEmpty(_live.Text));
        PresentationChanged?.Invoke();
    }

    // The slots of the sidebar, the large reader and the Media page's panel are the viewer (they show the idle poster with the activator).
    bool IReaderInlineVideoOwner.IsViewer => _activatorWhenIdle;

    void IReaderInlineVideoOwner.PlayerReleased()
    {
        SuppressAutoplay();
        _player = null;
        _playerKey = null;
        _current = false;
        UpdatePresentation();
    }

    void IReaderInlineVideoOwner.CurrentChanged(bool current)
    {
        _current = current;
        UpdatePresentation();
    }

    void IReaderInlineVideoOwner.PlaybackChanged(bool playing)
    {
        string name = _name.Length > 0 ? _name : Texts.T("reader.video.unnamed");
        _live.Text = Texts.T(playing ? "reader.video.playing" : "reader.video.paused", name);
        UpdatePresentation();
    }
}
