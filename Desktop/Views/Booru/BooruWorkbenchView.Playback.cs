using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkbenchView
{
    internal Func<Config>? PlaybackConfig { get; set; }
    internal PlaybackArbitrationGate? PlaybackGate { get; set; }

    private BooruInlinePlayback? _hoverPlayback;
    private BooruPreviewPresentation? _hoverPresentation;
    private Control? _hoverAnchor;
    private ResultActions? _hoverResult;
    private bool _playbackShuttingDown;

    private bool CanPlayResults => !_playbackShuttingDown && !_bitmapsHidden && _resultViewer is null && IsCurrentSearchSurface()
        && PlaybackGate?.GalleryOwnsPlayback != true;

    private BooruPlaybackOptions ReadPlaybackOptions() => BooruPlaybackOptions.From(PlaybackConfig?.Invoke() ?? _listProfile);

    internal void RefreshVideoPlaybackSettings()
    {
        DismissTileHoverPreview();
        _gallery.RefreshPlayback();
        _mediaSidebar.RefreshPlayback();
        _resultViewer?.RefreshPlayback();
    }

    private bool CanHoverVideo => _tileHoverPreview.Enabled && _resultView == BooruResultView.Grid && CanPlayResults
        && PlaybackConfig?.Invoke().ReaderHoverVideoAutoplay == true && !MotionPolicy.Reduced && !ReaderMotion.Reduced;

    private void TrackResultTileHover(Border anchor, PointerEventArgs pointer, ResultPreview preview, ResultActions result,
        Func<Bitmap?> thumbnail)
    {
        if (!_tileHoverPreview.Enabled) return;
        var presentation = preview.Presentation;
        if (result.Target.Post.Playback is null || !CanHoverVideo)
        {
            if (presentation.Treatment == MeowChan.Booru.BooruPreviewTreatment.Show && preview.Image.Source is not null)
                _tileHoverPreview.Track(anchor, pointer, thumbnail);
            return;
        }

        bool Current() => CanHoverVideo && presentation.IsPictureExposed && result.IsCurrent()
            && ReferenceEquals(preview.Row?.Post, result.Target.Post) && VideoPlaybackHost.CanPlay(anchor);
        if (!Current()) return;
        _tileHoverPreview.Track(anchor, pointer, () => Current() ? preview.Image.Source as Bitmap : null,
            allowsPreview: Current, showMotion: picture => StartTilePlayback(anchor, picture, presentation, result),
            stopMotion: ClearTilePlayback);
    }

    private void StartTilePlayback(Control anchor, Panel picture, BooruPreviewPresentation presentation, ResultActions result)
    {
        _hoverPlayback ??= new(picture, picture, null, _model.Search, HoverPlaybackOptions,
            () => PlaybackGate?.VideoDecoding, _tileHoverPreview.SetMotionVisible, BooruPlaybackPriority.Hover,
            target => CanHoverVideo && _hoverPresentation?.IsPictureExposed == true && _hoverAnchor?.IsPointerOver == true
                && _hoverResult is { } hovered && hovered.Target == target && hovered.IsCurrent(), motionReduced: () => MotionPolicy.Reduced || ReaderMotion.Reduced);
        _hoverPresentation = presentation;
        _hoverAnchor = anchor;
        _hoverResult = result;
        presentation.PictureExposureChanged += RefreshTilePlayback;
        RefreshTilePlayback();
    }

    internal BooruPlaybackOptions HoverPlaybackOptions()
    {
        Config? config = PlaybackConfig?.Invoke() ?? _listProfile;
        BooruPlaybackOptions options = BooruPlaybackOptions.From(config);
        ReaderHoverVideoOptions hover = config is null ? ReaderHoverVideoOptions.Default : ReaderHoverVideoOptions.From(config);
        return options with
        {
            AutoplayBytes = Math.Min(options.AutoplayBytes, (long)hover.MaxFileMiB * 1024 * 1024),
            HoverPixels = (long)hover.MaxMegapixels * 1_000_000,
            Dwell = TimeSpan.FromMilliseconds(Math.Max(0, hover.DelayMs - _tileHoverPreview.ConfiguredDelayMilliseconds))
        };
    }

    private void RefreshTilePlayback() =>
        _hoverPlayback?.Slot.Present(_hoverResult?.Target, _hoverPresentation?.IsPictureExposed == true);

    private void ClearTilePlayback()
    {
        if (_hoverPresentation is { } presentation) presentation.PictureExposureChanged -= RefreshTilePlayback;
        _hoverPresentation = null;
        _hoverAnchor = null;
        _hoverResult = null;
        _hoverPlayback?.Slot.Present(null, false);
    }

    internal Task ReleasePlaybackForGalleryAsync()
    {
        DismissTileHoverPreview();
        _gallery.RefreshPlayback();
        _mediaSidebar.RefreshPlayback();
        DismissResultViewer();
        return Task.WhenAll(_gallery.PlaybackCleanup, _mediaSidebar.PlaybackCleanup, HoverPlaybackCleanup,
            _resultViewer?.Cleanup ?? Task.CompletedTask, _retiredViewerCleanup);
    }

    internal Task ReleasePlaybackForShutdownAsync()
    {
        _playbackShuttingDown = true;
        return ReleasePlaybackForGalleryAsync();
    }

    private Task HoverPlaybackCleanup => _hoverPlayback?.Slot.Cleanup ?? Task.CompletedTask;
}
