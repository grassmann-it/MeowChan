using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using SkiaSharp;

namespace MeowChan.Desktop;

internal enum VideoDecodeFailure { BackendError, NoFrame, BlackFrames, AutomaticUnavailable, EngineUnavailable }

internal sealed partial class GalleryVideoPlayer
{
    private bool HasVideoEngine => _engine != null || _softwareEngine != null;

    private bool IsCurrentPlayer(MediaPlayer player, long generation) =>
        IsCurrent(generation) && Volatile.Read(ref _playback) is { Retired: false } playback
            && ReferenceEquals(playback.Player, player);

    private bool StartNative(Playback playback)
    {
        if (playback.Automatic && !playback.MarkerArmed)
        {
            if (!VideoDecoding.BeginAutomatic(playback.Entry.Asset.Sha256, playback.Codec))
            {
                QueueDecodeFailure(playback.Player, playback.Generation, VideoDecodeFailure.AutomaticUnavailable);
                return false;
            }
            playback.MarkerArmed = true;
        }
        try
        {
            playback.Surface?.ResumeCapture();
            StartFrameProbe(playback);
            if (playback.Player.Play(playback.Media)) return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Serilog.Log.Debug(exception, "VLC rejected video playback.");
        }
        QueueDecodeFailure(playback.Player, playback.Generation, VideoDecodeFailure.BackendError);
        return false;
    }

    private void StopNative(Playback playback)
    {
        playback.Probe = null;
        playback.Surface?.StopCapture();
        playback.Player.Stop();
        ReleaseDecoderMarker(playback);
    }

    private void ReleaseDecoderMarker(Playback playback)
    {
        if (!playback.MarkerArmed) return;
        playback.MarkerArmed = false;
        VideoDecoding.EndAutomatic();
    }

    private static uint VideoCodec(Media media) =>
        media.Tracks?.FirstOrDefault(track => track.TrackType == TrackType.Video).Codec ?? 0;

    private static uint VideoCodec(Playback playback)
    {
        try
        {
            MediaTrack[] tracks = playback.Media.Tracks;
            int selected = playback.Player.VideoTrack;
            uint codec = tracks.FirstOrDefault(track => track.TrackType == TrackType.Video && track.Id == selected).Codec;
            if (codec == 0) codec = tracks.FirstOrDefault(track => track.TrackType == TrackType.Video).Codec;
            return codec != 0 ? codec : playback.Codec;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Serilog.Log.Debug(exception, "Could not read the codec of the active video.");
            return playback.Codec;
        }
    }

    private static bool HasAudioWithoutVideo(Playback playback)
    {
        if (playback.Media.Statistics.DecodedAudio <= 0) return false;
        MediaTrack[] tracks = playback.Media.Tracks;
        return tracks.Any(track => track.TrackType == TrackType.Audio) && tracks.All(track => track.TrackType != TrackType.Video);
    }

    private void StartFrameProbe(Playback playback)
    {
        if (playback.HasUsableFrame || !playback.Automatic && playback.Fallback == null) return;
        playback.Surface?.ResetBlackProbe();
        VideoStartupWatch watch = new(_timeline, playback.Surface?.CapturedFrames ?? playback.Media.Statistics.DisplayedPictures);
        playback.Probe = watch;
        OpenActions.Start(() => WatchFirstFramesAsync(playback, watch, Stopwatch.GetTimestamp()), "video.firstFrames");
    }

    // Bound to this playback (player identity and its watch), not to the timeline revision: focus loss or an
    // ended gesture leaves the check running, and a seek restarts it for the new position instead of ending it.
    private async Task WatchFirstFramesAsync(Playback playback, VideoStartupWatch watch, long origin)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), playback.Token).ConfigureAwait(false);
                await _operations.WaitAsync(playback.Token).ConfigureAwait(false);
                try
                {
                    if (!IsCurrentPlayer(playback.Player, playback.Generation) || playback.Probe != watch
                        || _intent.Current.Mode != VideoPlaybackMode.Playing) return;
                    int frames = playback.Surface?.CapturedFrames ?? playback.Media.Statistics.DisplayedPictures;
                    TimeSpan now = Stopwatch.GetElapsedTime(origin);
                    if (watch.RestartAfterSeek(frames, now))
                    {
                        playback.Surface?.ResetBlackProbe();
                        continue;
                    }
                    bool? nonBlack = playback.Surface is { } surface
                        ? surface.HasNonBlackFrame : frames > 0 ? ReadNativeFrame(playback.Player) : null;
                    VideoDecodeFailure? failure = watch.Observe(frames, nonBlack, now);
                    VideoStartupProbe probe = watch.Probe;
                    bool confirmedSoftwarePicture = probe.HasFrame
                        && playback.Fallback is VideoDecodeFailure.BackendError or VideoDecodeFailure.NoFrame
                            or VideoDecodeFailure.EngineUnavailable;
                    if (probe.HasContent || confirmedSoftwarePicture)
                    {
                        playback.HasUsableFrame = true;
                        playback.Probe = null;
                        if (playback.Fallback is not (null or VideoDecodeFailure.AutomaticUnavailable))
                            VideoDecoding.UseSoftware(playback.Entry.Asset.Sha256, VideoCodec(playback));
                        return;
                    }
                    if (failure != null)
                    {
                        playback.Probe = null;
                        // Black is legitimate content unless the CPU attempt plays the same opening with visible pixels.
                        if (failure == VideoDecodeFailure.NoFrame && HasAudioWithoutVideo(playback)) return;
                        if (failure == VideoDecodeFailure.NoFrame || playback.Automatic)
                            QueueDecodeFailure(playback.Player, playback.Generation, failure.Value);
                        return;
                    }
                    if (probe.Finished) { playback.Probe = null; return; }
                }
                finally { _operations.Release(); }
            }
        }
        catch (OperationCanceledException) when (playback.Token.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Serilog.Log.Debug(exception, "Could not observe the startup video frames.");
        }
    }

    // End may arrive before the first watchdog tick (including clips under 250 ms).
    private async Task CheckEarlyEndAsync(MediaPlayer player, long generation, VideoPlaybackIntentStamp intent, Action publishEnd)
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrentPlayer(player, generation) || !_intent.IsCurrent(intent)) return;
            Playback playback = _playback!;
            int frames = playback.Surface?.CapturedFrames ?? playback.Media.Statistics.DisplayedPictures;
            if (frames == 0 && !playback.HasUsableFrame && !HasAudioWithoutVideo(playback))
                QueueDecodeFailure(player, generation, VideoDecodeFailure.NoFrame);
            else publishEnd();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Serilog.Log.Debug(exception, "Could not observe the last video frame.");
            publishEnd();
        }
        finally { _operations.Release(); }
    }

    private static bool? ReadNativeFrame(MediaPlayer player)
    {
        DirectoryInfo? directory = null;
        try
        {
            directory = Directory.CreateTempSubdirectory("meowchan-vlc-frame-");
            string path = Path.Combine(directory.FullName, "frame.png");
            if (!player.TakeSnapshot(0, path, 64, 0) || !File.Exists(path)) return null;
            byte[] snapshot = File.ReadAllBytes(path);
            GalleryDiskReadStream.Count(snapshot.Length);
            using SKBitmap? bitmap = SKBitmap.Decode(snapshot);
            if (bitmap == null) return null;
            for (int row = 0; row < bitmap.Height; row += Math.Max(1, bitmap.Height / 16))
                for (int column = 0; column < bitmap.Width; column += Math.Max(1, bitmap.Width / 16))
                {
                    SKColor pixel = bitmap.GetPixel(column, row);
                    if (Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue)) > VideoStartupProbe.BlackLevel) return true;
                }
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Debug(exception, "Could not sample a native video frame.");
            return null;
        }
        finally
        {
            try { directory?.Delete(recursive: true); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { Serilog.Log.Debug(exception, "Could not remove a temporary video frame."); }
        }
    }

    // VLC callbacks enqueue work and return before Stop can join them. Both the selection
    // and the native player identity must match, even though a retry keeps the same selection.
    private void QueueDecodeFailure(MediaPlayer player, long generation, VideoDecodeFailure reason)
    {
        if (IsCurrentPlayer(player, generation))
            _ = Task.Run(() => RecoverDecodingAsync(player, generation, reason));
    }

    private async Task RecoverDecodingAsync(MediaPlayer player, long generation, VideoDecodeFailure reason)
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrentPlayer(player, generation)) return;
            Playback playback = _playback!;
            if (_intent.Current.Mode == VideoPlaybackMode.Stopped) return;
            if (!playback.Automatic)
            {
                Post(generation, () => { if (IsCurrentPlayer(player, generation)) OpenActions.Start(() => FailAsync(generation), "video.decodeFailure"); });
                return;
            }
            uint codec = reason is VideoDecodeFailure.BackendError or VideoDecodeFailure.NoFrame ? VideoCodec(playback) : 0;
            if (reason is VideoDecodeFailure.BackendError or VideoDecodeFailure.NoFrame)
                VideoDecoding.UseSoftware(playback.Entry.Asset.Sha256, codec);
            PerformanceDiagnostics.Record("video.decoding.fallback", reason.ToString(),
                _lifetime.RequestId(generation), revision: generation, value: codec);
            await ClearPlaybackAsync(generation).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent(generation)) return;
                _ended = _isPlaying = _canSeek = _knownSeekable = false;
                _audioAvailable = false;
                _audioTracks = -1;
                _audioProbe.BeginMedia();
                _appliedCrop = null;
                if (!UsesSoftwareVideo) _sourceSize = null;
                CancelSeekGesture();
                _timeline.Reset(generation);
                RenderTime();
                EnableTransport(false);
                RefreshTransportPresentation();
            });
            await StartPlaybackAsync(playback.Entry, generation, _lifetime.RequestId(generation), playback.Token, reason).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Post(generation, () => OpenActions.Start(() => FailAsync(generation, exception), "video.decodeFailure"));
            Serilog.Log.Debug(exception, "Could not restart video playback with software decoding.");
        }
        finally { _operations.Release(); }
    }
}

/// <summary>
/// Creates the native engine, media and player for one attempt. When the automatic engine, its media or its player
/// cannot be created, the partial attempt is released first and the same verified input is opened once with the
/// software engine, so the promised CPU path does not depend on a later playback start.
/// </summary>
internal static class VideoEngineFallback
{
    /// <returns>Whether the automatic engine is in use.</returns>
    internal static bool Open(bool automatic, Action<bool> create, Action release, Action<Exception> fellBack)
    {
        if (!automatic)
        {
            create(false);
            return false;
        }
        try
        {
            create(true);
            return true;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or OperationCanceledException))
        {
            release();
            fellBack(exception);
            create(false);
            return false;
        }
    }
}

/// <summary>
/// The first-frame check of one playback. A seek requested since the last tick moves the opening to another position:
/// the check then starts over there with a fresh frame baseline and deadline. Everything else that touches the
/// timeline (focus loss, an ended or cancelled gesture without a seek) leaves the running check and its deadline alone.
/// </summary>
internal sealed class VideoStartupWatch
{
    private readonly VideoTimelineInteraction _timeline;
    private long _seekRequests;

    internal VideoStartupWatch(VideoTimelineInteraction timeline, int frames, TimeSpan now = default)
    {
        _timeline = timeline;
        _seekRequests = timeline.SeekRequests;
        Probe = new VideoStartupProbe(frames);
        Started = now;
    }

    internal VideoStartupProbe Probe { get; private set; }
    internal TimeSpan Started { get; private set; }

    /// <summary>True when a seek was requested since the previous tick; the caller skips this tick's observation.</summary>
    internal bool RestartAfterSeek(int frames, TimeSpan now)
    {
        long seekRequests = _timeline.SeekRequests;
        if (seekRequests == _seekRequests) return false;
        _seekRequests = seekRequests;
        Probe = new VideoStartupProbe(frames);
        Started = now;
        return true;
    }

    internal VideoDecodeFailure? Observe(int frames, bool? nonBlack, TimeSpan now) =>
        Probe.Observe(frames, nonBlack, now - Started);
}

internal sealed class VideoStartupProbe(int initialFrames)
{
    internal const int BlackLevel = 16;
    private TimeSpan? _blackSince;
    private int _blackFrames;
    internal bool HasFrame { get; private set; }
    internal bool HasContent { get; private set; }
    internal bool Finished { get; private set; }

    internal VideoDecodeFailure? Observe(int frames, bool? nonBlack, TimeSpan elapsed)
    {
        HasFrame |= frames != initialFrames;
        if (HasFrame && nonBlack == true)
        {
            HasContent = Finished = true;
            return null;
        }
        if (HasFrame && nonBlack == false)
        {
            if (_blackSince == null) { _blackSince = elapsed; _blackFrames = frames; }
            if (frames >= _blackFrames + 2 && elapsed - _blackSince >= TimeSpan.FromSeconds(2))
                return VideoDecodeFailure.BlackFrames;
        }
        if (elapsed < TimeSpan.FromSeconds(5)) return null;
        Finished = true;
        if (!HasFrame) return VideoDecodeFailure.NoFrame;
        return _blackSince != null ? VideoDecodeFailure.BlackFrames : null;
    }
}
