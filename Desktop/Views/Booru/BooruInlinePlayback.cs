using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Booru;

/// <summary>Attaches the existing gallery video or GIF player to a Booru picture and its transport host.</summary>
internal sealed class BooruInlinePlayback : IDisposable
{
    private readonly Control _host;
    private readonly Panel _picture;
    private readonly Panel? _transport;
    private readonly Func<BooruPlaybackOptions> _options;
    private readonly Func<VideoDecodingSession?> _decoding;
    private readonly Action<bool> _presenting;
    private readonly Image _animation;
    private readonly Button _gifToggle = new() { Name = "BooruGifPlayPause", IsVisible = false };
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "ReleaseAsync retires the decoder through the slot before its media file is released.")]
    private GalleryInlineVideoPlayer? _inline;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "ReleaseAsync retires the decoder through the slot before its media file is released.")]
    private GalleryVideoPlayer? _video;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "ReleaseAsync retires the decoder through the slot before its media file is released.")]
    private GalleryGifPlayback? _gif;
    private Action? _videoFailed;
    private Action<Exception>? _gifFailed;
    private bool _visible;

    internal BooruInlinePlayback(Control host, Panel picture, Panel? transport, BooruSearchModel search,
        Func<BooruPlaybackOptions> options, Func<VideoDecodingSession?> decoding, Action<bool> presenting,
        BooruPlaybackPriority priority = BooruPlaybackPriority.Inline, Func<BooruResultTarget, bool>? current = null,
        Action? fullscreen = null, Func<bool>? motionReduced = null, Image? preview = null)
    {
        _host = host;
        _picture = picture;
        _transport = transport;
        _options = options;
        _decoding = decoding;
        _presenting = presenting;
        Fullscreen = fullscreen;
        _animation = new()
        {
            IsVisible = false,
            Stretch = Stretch.Uniform,
            StretchDirection = preview?.StretchDirection ?? StretchDirection.Both
        };
        _picture.Children.Add(_animation);
        if (priority != BooruPlaybackPriority.Hover)
        {
            (transport ?? picture).Children.Add(_gifToggle);
            if (transport is null)
            {
                _gifToggle.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                _gifToggle.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            }
            CommandBindings.BindExisting(_gifToggle, "video.play-pause");
            _gifToggle.Click += (_, _) => Toggle();
            _animation.AddHandler(InputElement.PointerReleasedEvent, OnPictureClick, RoutingStrategies.Bubble);
        }
        else _animation.IsHitTestVisible = false;

        Slot = new(host, priority, search.LoadPlaybackAsync,
            target => (current?.Invoke(target) ?? true) && search.IsPlaybackCurrent(target),
            options, OpenAsync, Conceal, ReleaseAsync, motionReduced: motionReduced);
    }

    internal BooruPlaybackSlot Slot { get; }
    internal Action? Fullscreen { get; }
    internal bool IsPresenting => _visible;
    internal Control? ActiveVideoTransport => _visible ? _video?.TransportControl : null;
    internal GifPlaybackEvidence? GifForTests => _gif?.Evidence;
    internal Func<GalleryVideoPlayer, GalleryEntry, CancellationToken, Task<bool>>? StartVideoForTests { get; set; }
    internal Func<GalleryVideoPlayer, Task>? BeforeVideoReleaseForTests { get; set; }

    internal bool TryToggle(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing
            || e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None
            || ItemActivation.IsOwnedByInteractivePart(e.Source, _picture)) return false;
        if (_visible) Toggle();
        else if (!Slot.TryPlayManually()) return false;
        e.Handled = true;
        return true;
    }

    /// <summary>The speed keys on the running video (the same commands as the gallery's); GIFs and a hidden player leave the key alone.</summary>
    internal bool TryRouteSpeed(KeyEventArgs e)
    {
        if (!_visible || _video is not { } video || SpeedStepOf(e) is not int step) return false;
        e.Handled = true;
        video.StepRate(step);
        return true;
    }

    // The commands of this surface that take a key before the speed command: a person's own binding of one of them (a result-selection key
    // set to C, say) must not be taken by the default speed key (Astra 8).
    internal static bool OwnerClaims(Func<string, bool> matches) =>
        matches(CommandCatalog.BooruSelectResult) || matches(CommandCatalog.BooruRevealPreview);

    private static int? SpeedStepOf(KeyEventArgs e) => MeowChan.Desktop.StageVideoKeys.SpeedStep(e, OwnerClaims);

    private void Toggle()
    {
        if (!_visible) return;
        if (_video is { } video) OpenActions.Start(video.TogglePlaybackAsync, "booru.video.toggle");
        else if (_gif is { } gif) OpenActions.Start(gif.ToggleAsync, "booru.gif.toggle");
    }

    private void OnPictureClick(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || !_visible) return;
        _host.Focus(NavigationMethod.Pointer);
        Toggle();
        e.Handled = true;
    }

    private async Task<bool> OpenAsync(GalleryEntry entry, CancellationToken token)
    {
        BooruPlaybackOptions options = _options();
        bool hover = Slot.Priority == BooruPlaybackPriority.Hover;
        if (entry.Kind == SavedMediaKind.Image)
        {
            _gif = await GalleryGifPlayback.OpenAsync(entry, _animation, token, async (media, cancellation) =>
                await GifFrameDecoder.OpenAnimationAsync(media, cancellation,
                    maximumGifPixels: hover ? (int)options.HoverPixels : null), loop: true);
            if (_gif is not { } gif || !Slot.IsCurrent() || token.IsCancellationRequested) return false;
            gif.StateChanged += UpdateGifButton;
            _gifFailed = _ => { if (!token.IsCancellationRequested) Slot.Fail(); };
            gif.Failed += _gifFailed;
            _animation.IsVisible = true;
            SetPresenting(true);
            gif.Adopt();
            gif.SetActive(true);
            UpdateGifButton();
            return true;
        }

        if (_transport is not null)
        {
            _inline = new GalleryInlineVideoPlayer(_picture, _animation, _transport, entry, options.Video, startMuted: true,
                Texts.T("media.tile.kind.video"), viewer: true, shortcutContext: "booru",
                videoDecoding: _decoding(), forceSoftwareVideo: true);
            _inline.Clicked += () =>
            {
                _host.Focus(NavigationMethod.Pointer);
                Toggle();
            };
            _video = _inline.Player;
        }
        else
        {
            _video = new GalleryVideoPlayer(hover ? options.HoverPixels : 0, forceSoftwareVideo: true)
            {
                Name = hover ? "BooruHoverVideo" : "BooruStageVideo",
                VideoDecoding = _decoding() ?? new(),
                IsHitTestVisible = !hover
            };
            _video.Configure(autoplay: true, startMuted: true, options.Video.Volume);
            _video.ConfigureSeekStep(options.Video.SeekStepSeconds);
            _video.ConfigureVolumeWheelStep(options.Video.VolumeWheelStep);
            _video.SetLoopEnabled(true);
            if (!hover)
            {
                _video.ShortcutContext = CommandCatalog.BooruInlineGallery;
                _video.FullscreenRequested += () => Fullscreen?.Invoke();
                _video.AddHandler(InputElement.PointerReleasedEvent, (sender, e) =>
                {
                    if (!ItemActivation.IsOwnedByInteractivePart(e.Source, sender as Control)) OnPictureClick(sender, e);
                }, RoutingStrategies.Bubble);
            }
            _picture.Children.Insert(1, _video);
        }

        GalleryVideoPlayer player = _video;
        if (!hover) player.FitBooruPicture(_animation.StretchDirection);
        player.ReleaseInlineHost = Slot.Retire;
        _videoFailed = () => { if (!token.IsCancellationRequested) Slot.Fail(); };
        player.PlaybackFailed += _videoFailed;
        SetPresenting(true);
        if (StartVideoForTests is { } start) return await start(player, entry, token);
        if (_inline is { } inline) await inline.StartAsync();
        else await player.ShowAsync(entry, token);
        return player.InspectPlaybackLifecycle().PlaybackGeneration.HasValue && !token.IsCancellationRequested && Slot.IsCurrent();
    }

    private void UpdateGifButton()
    {
        _gifToggle.IsVisible = _visible && _gif is not null && Slot.Priority != BooruPlaybackPriority.Hover;
        if (!_gifToggle.IsVisible) return;
        string label = Texts.T(_gif!.UserPaused ? "viewer.video.play" : "viewer.video.pause");
        _gifToggle.Content = label;
        AutomationProperties.SetName(_gifToggle, label);
        ToolTip.SetTip(_gifToggle, label);
    }

    private void SetPresenting(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _presenting(visible);
    }

    private void Conceal()
    {
        if (_video is { } player)
        {
            player.IsVisible = false;
            player.TransportControl.IsVisible = false;
            OpenActions.Start(player.StopAsync, "booru.inline.stop");
        }
        _gif?.SetActive(false);
        _gifToggle.IsVisible = _animation.IsVisible = false;
        SetPresenting(false);
    }

    private async Task ReleaseAsync()
    {
        if (_gif is { } gif)
        {
            gif.StateChanged -= UpdateGifButton;
            gif.Failed -= _gifFailed;
            _gifFailed = null;
            await gif.DisposeAsync();
            _gif = null;
        }
        if (_video is { } player)
        {
            player.ReleaseInlineHost = null;
            player.PlaybackFailed -= _videoFailed;
            _videoFailed = null;
            if (BeforeVideoReleaseForTests is { } before) await before(player);
            if (_inline is { } inline) await inline.DisposeAsync();
            else await InlineVideoDisposal.DisposeAsync(player.DisposeAsync, () => _picture.Children.Remove(player), Conceal);
            _inline = null;
            _video = null;
        }
    }
    public void Dispose() => Slot.Dispose();
}
