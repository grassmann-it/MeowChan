using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Diagnostics;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// The reader's optional hover preview: while the pointer rests on an attachment for the configured delay, the picture is shown larger
/// in a popup beside it. One popup for the whole reader routes media gestures to its attachment and closes when the pointer leaves
/// both surfaces or the list scrolls. Video work uses the gallery's player or its budgeted scrub cache, with at most one hover
/// video operation in native code until its cleanup completes. Off unless <see cref="ReaderMediaPreferences.HoverEnlarge"/>.
/// </summary>
internal sealed class ReaderHoverEnlarge
{
    private readonly Popup _popup;
    private readonly Border _frame;
    private readonly MediaHoverInput _input;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly DispatcherTimer _timer = new();
    private readonly Grid _media = new() { ClipToBounds = true };
    private static readonly SemaphoreSlim VideoGate = new(1, 1);
    private static Task _playbackRelease = Task.CompletedTask;
    private readonly Func<bool> _allowsPreview;
    private readonly Func<VideoScrubPreviewCache?> _scrubCache;
    private readonly Func<PlaybackArbitrationGate?> _playbackGate;
    private ReaderHoverVideoOptions _videoOptions = ReaderHoverVideoOptions.Default;
    private int _imageDelayMs;
    private CancellationTokenSource? _motion;
    private Bitmap? _sequenceFrame;
    private Action? _stopPlayback;
    private Task _videoWork = Task.CompletedTask;
    private ArchiveAttachmentView? _target;
    private ArchiveAttachmentRow? _row;
    private Control? _anchor;
    private CancellationTokenSource? _loading;
    private Bitmap? _bitmap;
    private int _request;
    // Held in TransientHover's owner slot (not a field) so this type needs no Dispose of its own.
    private TransientHover? HoverLease => TransientHover.Current(this);
    private int _size = ReaderDisplayPreferences.HoverEnlargeSizeDefault;

    internal bool Enabled { get; private set; }
    internal bool IsOpen => _popup.IsOpen;
    /// <summary>The attachment whose preview is waiting, loading or shown (smoke seam).</summary>
    internal ArchiveAttachmentView? Target => _target;
    internal GalleryVideoPlayer? Player => _media.Children.OfType<GalleryVideoPlayer>().SingleOrDefault();
    internal Bitmap? SequenceFrame => _sequenceFrame;
    internal Task VideoWork => _videoWork;

    internal ReaderHoverEnlarge(Panel host, Func<bool> allowsPreview, Func<VideoScrubPreviewCache?> scrubCache,
        Func<PlaybackArbitrationGate?> playbackGate)
    {
        _allowsPreview = allowsPreview;
        _scrubCache = scrubCache;
        _playbackGate = playbackGate;
        _media.Children.Add(_image);
        Border frame = _frame = new() { Classes = { "workspace-overlay" }, Padding = new Thickness(4), BorderThickness = new Thickness(1), Child = _media };
        frame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Overlay");
        frame[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Contour");
        frame[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Overlay");
        frame[!Border.BoxShadowProperty] = new DynamicResourceExtension("Workspace.Elevation.E4.Shadow");
        _popup = new Popup
        {
            Child = frame, IsLightDismissEnabled = false, Placement = PlacementMode.Right,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX | PopupPositionerConstraintAdjustment.SlideY,
            ShouldUseOverlayLayer = true
        };
        _input = new MediaHoverInput(frame, () => _target is { } view && ReferenceEquals(view.DataContext, _row)
            && view.IsAttachedToVisualTree() ? _anchor : null, Close);
        frame.PointerExited += (_, _) => { if (_anchor?.IsPointerOver != true) StopMotion(); };
        host.Children.Add(_popup);
        _timer.Tick += (_, _) => { _timer.Stop(); OpenActions.Start(ShowAsync, "reader.hover"); };
    }

    internal void Configure(ReaderMediaPreferences media)
    {
        media = media.Clamped();
        Enabled = media.HoverEnlarge;
        _size = media.HoverSize;
        _imageDelayMs = media.HoverDelayMs;
        bool videoChanged = _videoOptions != media.HoverVideo;
        _videoOptions = media.HoverVideo;
        if (!Enabled || videoChanged && _row is { } row && IsVideo(row)) Close();
    }

    internal void Enter(ArchiveAttachmentView view, ArchiveAttachmentRow row, Control anchor)
    {
        if (!Enabled || row.LoadSized == null || !AllowsPreview(view, row)) return;
        Close();
        _target = view; _row = row; _anchor = anchor;
        anchor.PointerExited += OnAnchorExited;
        row.SavedVersionChanged += Close;
        if (IsVideo(row)) MotionPolicy.Changed += OnMotionPolicyChanged;
        TransientHover.Replace(this, anchor, hovered => { if (!hovered) Close(); },
            extraPointer: () => _popup.IsOpen && _input.PointerOverOrTransferring,
            allowsPreview: () => AllowsPreview(view, row),
            interactivePreview: _frame);
        _timer.Interval = TimeSpan.FromMilliseconds(IsVideo(row) ? _videoOptions.DelayMs : _imageDelayMs);
        _timer.Start();
    }

    private static bool IsVideo(ArchiveAttachmentRow row) =>
        row.DisplayEntry?.Kind == SavedMediaKind.Video || ReaderInlineVideoRules.IsVideo(row.Shown.OriginalFileName ?? row.Shown.MediaId);

    private bool AllowsPreview(ArchiveAttachmentView view, ArchiveAttachmentRow row) =>
        LocalPreviewPolicy.Get(view)?.IsActive != true
        && _allowsPreview() && !ArchiveAttachmentView.GetLoadingSuspended(view) && row.AllowsHoverPreview?.Invoke() != false
        && ReferenceEquals(view.DataContext, row) && !row.Attachment.IsDeleted;

    internal void RecheckPrivacy()
    {
        if (_target is { } view && _row is { } row && !AllowsPreview(view, row)) Close();
    }

    internal void RevokeCheckedContent()
    {
        if (_row?.CheckHoverContentOnWorker != null) Close();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e)
    {
        if (MotionPolicy.Reduced || ReaderMotion.Reduced) StopMotion();
    }

    private void OnAnchorExited(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        _input.AllowPointerTransfer();
        if (!_frame.IsPointerOver) StopMotion();
    }

    private void StopMotion()
    {
        _motion?.Cancel();
        _stopPlayback?.Invoke();
        ShowFrame(null);
    }

    private void ShowFrame(Bitmap? frame)
    {
        Bitmap? previous = _sequenceFrame;
        _sequenceFrame = frame;
        _image.Source = frame ?? _bitmap;
        previous?.Dispose();
    }

    internal void Leave(ArchiveAttachmentView view)
    {
        if (ReferenceEquals(_target, view)) Close();
    }

    internal void Close()
    {
        _timer.Stop();
        TransientHover.Release(this);
        ++_request;
        StopMotion();
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        if (_row != null) _row.SavedVersionChanged -= Close;
        CancellationTokenSource? loading = _loading;
        _loading = null;
        try { loading?.Cancel(); } catch (ObjectDisposedException) { }
        if (_anchor != null) _anchor.PointerExited -= OnAnchorExited;
        _target = null; _row = null; _anchor = null;
        if (_popup.IsOpen) _popup.IsOpen = false;
        _popup.PlacementTarget = null;
        _image.Source = null;
        _media.Width = _media.Height = double.NaN;
        if (_bitmap != null) MediaTileThumbnails.Release(_bitmap);
        _bitmap = null;
    }

    internal Task CloseAndJoinAsync()
    {
        Close();
        return Task.WhenAll(_videoWork, _playbackRelease);
    }

    private async Task ShowAsync()
    {
        if (!Enabled || _row is not { LoadSized: { } load } row || _anchor == null) return;
        if (HoverLease?.IsCurrent != true) { Close(); return; }
        int request = ++_request;
        ArchiveAttachmentView? target = _target;
        Control anchor = _anchor;
        // The preview never outgrows the window: the longest side is the setting, at most 90 % of the shorter window side.
        double window = TopLevel.GetTopLevel(anchor) is { } top ? Math.Min(top.Bounds.Width, top.Bounds.Height) * 0.9 : _size;
        int side = (int)Math.Max(ReaderDisplayPreferences.HoverEnlargeSizeMinimum / 2, Math.Min(_size, window));
        CancellationTokenSource loading = new();
        _loading = loading;
        CancellationToken token = loading.Token;
        bool Current() => request == _request && !token.IsCancellationRequested && ReferenceEquals(_target, target)
            && target != null && LocalPreviewPolicy.Get(target)?.IsActive != true && HoverLease?.IsCurrent == true;
        Task<Bitmap?>? pending = null;
        try
        {
            if (row.CheckHoverContentOnWorker is { } check && (!await Task.Run(check, token) || !Current())) return;
            if (IsVideo(row) && row.ResolveEntry is { } resolve)
            {
                GalleryEntry? entry = await resolve(token).WaitAsync(TimeSpan.FromSeconds(15), token);
                if (entry == null || !Current()) return;
                if (entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false })
                {
                    await ShowVideoAsync(entry, side, anchor, Current, token);
                    return;
                }
            }

            pending = load(side, side, token);
            Bitmap? bitmap = await pending.WaitAsync(TimeSpan.FromSeconds(15), token);
            pending = null;
            if (!Current()) { if (bitmap != null) MediaTileThumbnails.Release(bitmap); return; }
            if (bitmap != null) ShowPoster(bitmap, side, anchor, fixedSize: false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A preview that cannot be made is simply not shown.
            loading.Cancel();
            if (pending != null)
            {
                try { if (await pending is { } late) MediaTileThumbnails.Release(late); } catch (Exception) { }
            }
        }
        finally
        {
            if (ReferenceEquals(_loading, loading)) _loading = null;
            loading.Dispose();
        }
    }

    private void ShowPoster(Bitmap bitmap, int side, Control anchor, bool fixedSize)
    {
        _bitmap = bitmap;
        _image.Source = bitmap;
        _image.MaxWidth = side; _image.MaxHeight = side;
        if (fixedSize)
        {
            _media.Width = bitmap.Size.Width;
            _media.Height = bitmap.Size.Height;
        }
        _popup.PlacementTarget = anchor;
        _popup.IsOpen = true;
    }

    private async Task ShowVideoAsync(GalleryEntry entry, int side, Control anchor, Func<bool> current, CancellationToken token)
    {
        await VideoGate.WaitAsync(token);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _videoWork = release.Task;
        long request = PerformanceDiagnostics.NextId();
        PerformanceDiagnostics.Record("reader.hover.video", "admitted", request, asset: entry.Asset.AssetId);
        try
        {
            if (!current() || _playbackRelease.IsFaulted) return;
            var bitmap = await MediaTileThumbnails.LoadPosterAsync(entry.Manifest, entry.Asset, posterCacheDirectory: null,
                side, side, key: null, token, useFailureBackoff: false, joinWorker: true);
            if (!current())
            {
                if (bitmap != null) MediaTileThumbnails.Release(bitmap);
                return;
            }
            if (bitmap == null) return;
            ShowPoster(bitmap, side, anchor, fixedSize: true);
            if (!MotionAllowed() || VideoPosterDecoder.NativeReleaseFailed) return;

            using CancellationTokenSource motion = CancellationTokenSource.CreateLinkedTokenSource(token);
            _motion = motion;
            try { await AnimateVideoAsync(entry, current, motion.Token); }
            finally
            {
                if (ReferenceEquals(_motion, motion)) _motion = null;
                if (current()) ShowFrame(null);
            }
        }
        finally
        {
            PerformanceDiagnostics.Record("reader.hover.video", _playbackRelease.IsFaulted ? "cleanup-failed" : "released",
                request, asset: entry.Asset.AssetId);
            VideoGate.Release();
            release.TrySetResult();
        }
    }

    private bool MotionAllowed() => (_anchor?.IsPointerOver == true || _frame.IsPointerOver)
        && !MotionPolicy.Reduced && !ReaderMotion.Reduced && _playbackGate()?.GalleryOwnsPlayback != true;

    private async Task AnimateVideoAsync(GalleryEntry entry, Func<bool> current, CancellationToken token)
    {
        if (!VideoPosterCache.TryGetInfo(entry.Asset, out ReaderHoverVideoInfo info))
            info = await Task.Run(() => ReaderHoverVideoFrames.ReadInfoAsync(entry, token), token);
        bool CanAnimate() => !token.IsCancellationRequested && current() && MotionAllowed();
        if (!CanAnimate()) return;

        if (_videoOptions.AllowsPlayback(entry.Asset.Length, info.Width, info.Height))
        {
            // Reserve the same pixel budget as other previews. Hover yields when foreground work has it.
            using PixelDecodeAdmission.Lease? pixels = PixelDecodeAdmission.Shared.TryAcquireWithinBudget(info.PlaybackBytes);
            if (pixels != null)
            {
                try { await PlayAsync(entry, info.SourcePixels, token); }
                finally
                {
                    // A failed native release still owns its surfaces and their budget.
                    if (_playbackRelease.IsFaulted) pixels.RetainCharge();
                }
            }
        }

        // Cap the coded frame for speculative keyframe seeks as well as the scaled output.
        if (!CanAnimate() || (ulong)info.Width * info.Height > ReaderHoverVideoFrames.MaximumSequenceSourcePixels
            || _scrubCache() is not { } cache
            || !VideoScrubFrameKey.IsEligible(entry.Manifest, entry.Asset)) return;
        long[] positions = _videoOptions.FramePositions(info.DurationMs).ToArray();
        if (positions.Length < 2) return;

        await using VideoDecodeContext? context = cache.Decoder.CreateContext();
        bool generate = true;
        while (CanAnimate())
        {
            foreach (long position in positions)
            {
                if (!CanAnimate()) return;
                Bitmap? frame = await Task.Run(() => ReaderHoverVideoFrames.ReadFrameAsync(cache, entry, position, context, token,
                    generate, info.SourcePixels), token);
                if (frame == null || !CanAnimate())
                {
                    frame?.Dispose();
                    return;
                }
                ShowFrame(frame);
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            // Later cycles use the disk cache. If storage is unavailable or the frames were
            // evicted, stop the sequence instead of decoding continuously for a stationary pointer.
            generate = false;
        }
    }

    private async Task PlayAsync(GalleryEntry entry, long sourcePixels, CancellationToken token)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new GalleryVideoPlayer(sourcePixels)
        {
            Name = "ReaderHoverVideoPlayer",
            VideoDecoding = _playbackGate()?.VideoDecoding ?? new()
        };
        Task? disposal = null;
        Task Retire()
        {
            if (disposal != null) return disposal;
            finished.TrySetResult();
            disposal = _playbackRelease = DisposePlayerAsync(player);
            return disposal;
        }

        player.ReleaseInlineHost = Retire;
        player.PlaybackFailed += () => finished.TrySetResult();
        player.HoverPlaybackStarted += () => started.TrySetResult();
        player.Configure(autoplay: true, startMuted: true, volume: 0);
        player.SetLoopEnabled(true);
        _media.Children.Add(player);
        _stopPlayback = () => _ = Retire();
        try
        {
            // The overlay host attaches synchronously in normal use. Allow layout to attach it when just opened.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded, token);
            token.ThrowIfCancellationRequested();
            await player.ShowAsync(entry, token);
            await Task.WhenAny(started.Task, finished.Task).WaitAsync(TimeSpan.FromSeconds(4), token);
            await finished.Task.WaitAsync(token);
        }
        catch (TimeoutException) { }
        finally
        {
            _stopPlayback = null;
            await Retire();
        }
    }

    private async Task DisposePlayerAsync(GalleryVideoPlayer player)
    {
        // Dispose immediately invalidates the playback generation. Retain the surface until native cleanup is confirmed.
        ValueTask cleanup = player.DisposeAsync();
        player.IsVisible = false;
        await cleanup;
        _media.Children.Remove(player);
    }
}
