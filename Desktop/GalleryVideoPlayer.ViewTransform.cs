using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Shared;

namespace MeowChan.Desktop;

// Zoom, pan and rotation of the video picture (plan V4). The viewer owns the rules (GalleryViewMath); this part owns the surface.
//  - Linux and macOS: the software surface is an Image inside a clipping host. Zoom, pan and rotation are one render transform
//    of that image: the decoded frames are neither re-decoded nor copied again, playback is not touched.
//  - Windows: LibVLC draws into its own window and cannot be transformed. Zoom and pan become a crop rectangle the output
//    scales to the window; a rotation uses LibVLC's "transform" video filter, which needs the input restarted at the same
//    position (through the one latest-seek path, so pause and position are kept).
internal sealed partial class GalleryVideoPlayer
{
    private readonly Panel _softwareHost = new() { Name = "GallerySoftwareVideoHost", MinHeight = 100, ClipToBounds = true, Background = Brushes.Transparent };
    private readonly MatrixTransform _surfaceTransform = new();
    private (int Width, int Height)? _sourceSize;
    private bool _fitBooruPicture;
    // Windows: the LibVLC transform types the view wants and the player has.
    private volatile string? _nativeTransform;
    private string? _nativeTransformApplied;
    private int _rotationRunning, _cropScheduled, _sizeQueryPending;
    private string? _wantedCrop;
    private string? _appliedCrop;

    /// <summary>The viewer turns the picture (the player menu's "Rotate 90°").</summary>
    internal event Action? RotateRequested;
    /// <summary>The picture's source size became known or changed, or its area was resized.</summary>
    internal event Action? ViewSurfaceChanged;

    /// <summary>The display size of the software image or the native player's size once known.</summary>
    internal (int Width, int Height)? SourceSize => _sourceSize;
    internal Task<(int Width, int Height)?> ReadTrackDimensionsAsync(bool displaySize = false) =>
        VideoPlaybackObservation.RunAsync<Playback, (int Width, int Height)?>(_operations.WaitAsync, _operations.Release,
            _lifetime, _generation, () => _playback, static playback => playback.Generation, playback =>
            {
                MediaTrack[] tracks = playback.Media.Tracks;
                int selected = displaySize ? playback.Player.VideoTrack : -1;
                MediaTrack track = selected < 0 ? default
                    : tracks.FirstOrDefault(track => track.TrackType == TrackType.Video && track.Id == selected);
                if (track.TrackType != TrackType.Video)
                    track = tracks.FirstOrDefault(track => track.TrackType == TrackType.Video);
                var video = track.Data.Video;
                if (video.Width is 0 or > int.MaxValue || video.Height is 0 or > int.MaxValue) return null;
                int width = (int)video.Width, height = (int)video.Height;
                if (!displaySize) return (width, height);
                if (video.SarNum > 0 && video.SarDen > 0)
                    width = (int)Math.Clamp(Math.Round((double)width * video.SarNum / video.SarDen), 1, int.MaxValue);
                return video.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom
                    or VideoOrientation.RightTop or VideoOrientation.RightBottom ? (height, width) : (width, height);
            }, static _ => null);

    private async Task RefreshBooruPictureSizeAsync(Playback playback, SoftwareVideoSurface surface)
    {
        playback.ReadingPictureSize = true;
        try
        {
            if (await ReadTrackDimensionsAsync(displaySize: true) is { } size
                && IsCurrent(playback.Generation) && ReferenceEquals(_playback, playback))
                surface.SetDisplaySize(new Size(size.Width, size.Height));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Serilog.Log.Debug(exception, "Could not read the Booru video's display dimensions.");
        }
        finally { playback.ReadingPictureSize = false; }
    }

    /// <summary>The area the picture is placed in (the video surface's cell, in dip).</summary>
    internal Size SurfaceSize => SurfaceControl.Bounds.Size;
    internal Control SurfaceControl => UsesSoftwareVideo ? _softwareHost : _video;
    /// <summary>
    /// The picture can be turned now. On Windows the output only turns when the input reopens at the same position, which a playing
    /// video that is not (yet) known as seekable cannot do: the command is unavailable then rather than promised and not shown.
    /// </summary>
    internal bool CanRotate => !IsDisposed && _sourceSize != null && RotateRequested != null && TurnsNow;
    /// <summary>The surface can turn at this moment (always on the software surface; on Windows see <see cref="CanRotate"/>).</summary>
    internal bool TurnsNow => UsesSoftwareVideo
        || VideoNativeRotation.Decide(_intent.Current.Mode, _length, _knownSeekable) != NativeRotationAction.Unavailable;
    /// <summary>Windows: the wanted rotation has not reached the output yet (it waits for a seekable input; nothing is applied meanwhile).</summary>
    internal bool NativeRotationPending => !UsesSoftwareVideo && _nativeTransform != _nativeTransformApplied;

    /// <summary>Whether <paramref name="source"/> is the picture itself (not the transport or another control of the player).</summary>
    internal bool OwnsSurface(object? source) => source is Visual visual
        && (ReferenceEquals(visual, SurfaceControl) || visual.GetVisualAncestors().Contains(SurfaceControl));

    private void InitializeViewTransform()
    {
        _softwareHost.Children.Add(_softwareVideo);
        _softwareVideo.RenderTransform = _surfaceTransform;
        _softwareVideo.PropertyChanged += (_, change) =>
        {
            if (change.Property != Image.SourceProperty || change.NewValue is not IImage image) return;
            if (_fitBooruPicture && _playback is { ReadingPictureSize: false, Surface: { DisplaySize: null } surface } playback)
                OpenActions.Start(() => RefreshBooruPictureSizeAsync(playback, surface), "booru.video.picture-size");
            (int, int) size = ((int)image.Size.Width, (int)image.Size.Height);
            if (size.Item1 <= 0 || size.Item2 <= 0 || _sourceSize == size) return;
            _sourceSize = size;
            ViewSurfaceChanged?.Invoke();
        };
        SurfaceControl.SizeChanged += (_, _) => ViewSurfaceChanged?.Invoke();
    }

    /// <summary>Windows: the rotation the next medium opens with (a new medium 0°, the same medium shown again its own).</summary>
    internal void PrepareRotation(int degrees, bool flipped = false)
    {
        _nativeTransform = NativeTransformType(degrees, flipped);
        _nativeTransformApplied = null;
    }

    // A new medium shows upright and unzoomed until the viewer places it.
    private void ResetViewTransform()
    {
        _sourceSize = null;
        _surfaceTransform.Matrix = Matrix.Identity;
        _nativeTransformApplied = null; // The viewer sets the wanted transform before each medium.
        _wantedCrop = _appliedCrop = null;
        Interlocked.Exchange(ref _cropScheduled, 0);
        Interlocked.Exchange(ref _sizeQueryPending, 0);
        ViewSurfaceChanged?.Invoke();
    }

    /// <summary>
    /// Shows the medium at <paramref name="placement"/> in the orientation of <paramref name="geometry"/>. Cheap and
    /// repeatable: the software surface only receives a matrix.
    /// </summary>
    internal void ApplyViewTransform(GalleryViewGeometry geometry, GalleryViewPlacement placement, double displayScale)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsDisposed) return;
        if (UsesSoftwareVideo)
        {
            Size cell = _softwareHost.Bounds.Size;
            _surfaceTransform.Matrix = VideoSurfaceTransform.For(geometry.SourceWidth, geometry.SourceHeight, cell.Width, cell.Height,
                displayScale, placement, geometry.Rotation, geometry.Flipped).ToMatrix();
            return;
        }
        ApplyNativeView(geometry, placement, displayScale);
    }

    private void ApplyNativeView(GalleryViewGeometry geometry, GalleryViewPlacement placement, double displayScale)
    {
        _nativeTransform = NativeTransformType(geometry.Rotation, geometry.Flipped);
        if (_nativeTransform != _nativeTransformApplied) _ = SyncNativeRotationAsync();
        // The native output always fills its window: the crop is relative to that uncapped fit.
        (int width, int height) = geometry.Oriented;
        double fit = GalleryGeometry.Fit(width, height, geometry.ViewportWidth, geometry.ViewportHeight, displayScale);
        SetNativeCrop(VideoNativeCrop.For(width, height, fit, displayScale, placement).Geometry);
    }

    // The latest wanted crop wins; one queued native command applies it (never a failure of the medium).
    private void SetNativeCrop(string geometry)
    {
        _wantedCrop = geometry;
        if ((_appliedCrop ?? string.Empty) == geometry || Interlocked.Exchange(ref _cropScheduled, 1) != 0) return;
        _ = CommandAsync(playback =>
        {
            Interlocked.Exchange(ref _cropScheduled, 0);
            string wanted = _wantedCrop ?? string.Empty;
            if ((_appliedCrop ?? string.Empty) == wanted) return;
            try { playback.Player.CropGeometry = wanted.Length == 0 ? null : wanted; _appliedCrop = wanted; }
            catch (Exception error) { Serilog.Log.Debug(error, "The native video output refused a crop; the picture stays whole and playback goes on."); }
        });
    }

    // LibVLC's transform filter is a media option, read when the input opens: add it, then reopen at the same position.
    private async Task SyncNativeRotationAsync()
    {
        long generation = _generation;
        if (Interlocked.Exchange(ref _rotationRunning, 1) != 0) return;
        try
        {
            while (_nativeTransform != _nativeTransformApplied && IsCurrent(generation) && !IsDisposed)
            {
                string? target = _nativeTransform, attached = _nativeTransformApplied;
                NativeRotationAction action = VideoNativeRotation.Decide(_intent.Current.Mode, _length, _knownSeekable);
                // A playing input that cannot reopen at its position keeps its orientation: nothing is added or marked as applied,
                // the wish stays pending and the next view update tries again once the video is seekable.
                if (action == NativeRotationAction.Unavailable) break;
                bool reopen = action == NativeRotationAction.ReopenAtPosition;
                long position = _timeline.DisplayPosition;
                await CommandAsync(playback =>
                {
                    AddTransformOptions(playback.Media, attached, target);
                    if (reopen) playback.Player.Stop();
                }).ConfigureAwait(true);
                _nativeTransformApplied = target;
                if (!reopen || !IsCurrent(generation)) continue;
                if (_timeline.Request(generation, Math.Clamp(position * 1000d / _length, 0, 1000), _length, seekable: true) is { } request)
                    _ = _seeks.Enqueue(request);
            }
        }
        catch (Exception error) { Serilog.Log.Warning(error, "Turning the native video output failed; the player keeps its last orientation."); }
        finally { Interlocked.Exchange(ref _rotationRunning, 0); }
    }

    /// <summary>The media options of a rotation (0° removes the filter again). Later options win over earlier ones.</summary>
    internal static string[] RotationOptions(int degrees) => VideoNativeRotation.Options(NativeTransformType(degrees));

    internal static string? NativeTransformType(int degrees, bool flipped = false)
    {
        int rotation = GalleryRotation.Normalize(degrees);
        // The mirror acts on the displayed image, after its rotation.
        if (flipped)
            return rotation switch { 90 => "transpose", 180 => "vflip", 270 => "antitranspose", _ => "hflip" };
        return rotation == 0 ? null : rotation.ToString(CultureInfo.InvariantCulture);
    }

    private static void AddTransformOptions(Media media, string? attached, string? wanted)
    {
        foreach (string option in VideoNativeRotation.OptionsToAdd(attached, wanted)) media.AddOption(option);
    }

    // A medium shown again opens in its existing orientation.
    private void AddInitialRotation(Media media)
    {
        if (UsesSoftwareVideo || _nativeTransform is not string wanted) return;
        AddTransformOptions(media, null, wanted);
        _nativeTransformApplied = wanted;
    }

    // Windows reports the video size once its output exists: ask on the worker after the first time ticks, until it is known.
    private void RequestNativeSize(long generation, MediaPlayer player)
    {
        if (UsesSoftwareVideo || _sourceSize != null || Interlocked.Exchange(ref _sizeQueryPending, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            (int, int)? size = null;
            await _operations.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_playback?.Player, player) && IsCurrent(generation))
                {
                    uint width = 0, height = 0;
                    if (player.Size(0, ref width, ref height) && width > 0 && height > 0) size = ((int)width, (int)height);
                }
            }
            catch (Exception) { }
            finally { _operations.Release(); }
            Interlocked.Exchange(ref _sizeQueryPending, 0);
            if (size is not { } known) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent(generation) || IsDisposed || _sourceSize != null) return;
                // The size of an already turned output is the turned one: report the picture's own size.
                _sourceSize = _nativeTransformApplied is "90" or "270" or "transpose" or "antitranspose"
                    ? (known.Item2, known.Item1) : known;
                ViewSurfaceChanged?.Invoke();
            });
        });
    }
}

/// <summary>What a wanted native (Windows) rotation can do now.</summary>
internal enum NativeRotationAction
{
    /// <summary>Add the options and reopen the input at its position (a seekable playing or paused video).</summary>
    ReopenAtPosition,
    /// <summary>No input is running: the options go on the media and take effect when it next opens.</summary>
    ApplyOnNextOpen,
    /// <summary>A running input that cannot seek back to its position: the output would stay upright, so nothing is applied.</summary>
    Unavailable
}

/// <summary>The rule of the native rotation (W3-17), apart from the player so it needs no window or engine.</summary>
internal static class VideoNativeRotation
{
    internal static NativeRotationAction Decide(VideoPlaybackMode mode, long length, bool knownSeekable) =>
        mode == VideoPlaybackMode.Stopped ? NativeRotationAction.ApplyOnNextOpen
        : length > 0 && knownSeekable ? NativeRotationAction.ReopenAtPosition
        : NativeRotationAction.Unavailable;

    /// <summary>
    /// The media options to add for <paramref name="wanted"/> when <paramref name="attached"/> is what the media already carries:
    /// none when they agree, otherwise the one option set of the wanted turn (options are only ever appended to a media, the later
    /// win, so a repeated or no-op request must add nothing).
    /// </summary>
    internal static string[] OptionsToAdd(int attached, int wanted) =>
        OptionsToAdd(GalleryVideoPlayer.NativeTransformType(attached), GalleryVideoPlayer.NativeTransformType(wanted));

    internal static string[] OptionsToAdd(string? attached, string? wanted) =>
        attached == wanted ? Array.Empty<string>() : Options(wanted);

    internal static string[] Options(string? type) => type == null
        ? new[] { ":video-filter=" }
        : new[] { ":video-filter=transform", ":transform-type=" + type };
}
