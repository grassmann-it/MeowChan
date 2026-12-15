using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using SkiaSharp;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>One short-lived memory-output decode. No native window, playback surface, audio or network path.</summary>
internal static class VideoPosterDecoder
{
    private static int _nativeReleaseFailed;
    private static long _nativeBufferBytes;
    private static long _decodeBytes;
    internal static bool NativeReleaseFailed => Volatile.Read(ref _nativeReleaseFailed) != 0;
    internal static long NativeBufferBytes => Interlocked.Read(ref _nativeBufferBytes);
    internal static long DecodeBytes => Interlocked.Read(ref _decodeBytes);
    /// <summary>Largest poster frame (the first-frame poster contract; <see cref="VideoPosterCache.Valid"/> checks the same bounds).</summary>
    internal const int PosterMaximumWidth = 960, PosterMaximumHeight = 640;
    // Allowance for source-resolution codec references and conversion before output scaling.
    internal const int EstimatedNativeBytesPerPixel = 16;
    internal sealed record Frame(byte[] Pixels, int Width, int Height, int Pitch, int CodedWidth = 0, int CodedHeight = 0);

    internal sealed class NativeReleaseException(Exception cause)
        : InvalidOperationException("The video poster decoder could not release its native session; ownership is retained.", cause)
    { }

    /// <summary>The first-frame poster (unchanged contract): decoded from the start, at most 960×640.</summary>
    internal static Task<byte[]> DecodeAsync(Stream verifiedVideo, CancellationToken token) =>
        DecodeAsync(verifiedVideo, sourceName: null, diagnostics: null, token);

    /// <summary>Decode a poster while retaining the verified media suffix for LibVLC's file demuxer.</summary>
    internal static Task<byte[]> DecodeAsync(Stream verifiedVideo, string? sourceName,
        VideoPosterAttemptDiagnostics? diagnostics, CancellationToken token, Action<long>? durationObserved = null,
        Action<ReaderHoverVideoInfo>? previewInfoObserved = null) =>
        DecodeCoreAsync(verifiedVideo, sourceName, TimeSpan.Zero, PosterMaximumWidth, PosterMaximumHeight,
            "video.poster.decode", diagnostics, token, durationObserved: durationObserved, previewInfoObserved: previewInfoObserved);

    /// <summary>
    /// One scrub-preview frame near <paramref name="start"/> (LibVLC <c>:start-time</c>), scaled to fit the given bounds. Like
    /// <see cref="DecodeAsync"/> the decoder owns <paramref name="verifiedVideo"/> from this call on, including failures and cancellation.
    /// A start at or beyond the end fails like a video without a decodable frame. Not exercised natively yet (X06 core, wiring separate).
    /// </summary>
    internal static Task<byte[]> DecodeAtAsync(Stream verifiedVideo, TimeSpan start, int maximumWidth, int maximumHeight, CancellationToken token) =>
        DecodeAtAsync(verifiedVideo, sourceName: null, start, maximumWidth, maximumHeight, token);

    /// <summary>Decode a scrub frame while retaining the verified media suffix for LibVLC's file demuxer.</summary>
    /// <param name="context">P-086: the engine and private file copy shared by the decodes of one scrub session; null decodes alone.</param>
    internal static Task<byte[]> DecodeAtAsync(Stream verifiedVideo, string? sourceName, TimeSpan start,
        int maximumWidth, int maximumHeight, CancellationToken token, VideoDecodeContext? context = null, bool fastSeek = false,
        long sourcePixels = 0)
    {
        if (start < TimeSpan.Zero) { verifiedVideo.Dispose(); throw new ArgumentOutOfRangeException(nameof(start)); }
        if (maximumWidth is < 1 or > PosterMaximumWidth)
        { verifiedVideo.Dispose(); throw new ArgumentOutOfRangeException(nameof(maximumWidth), "The frame bounds exceed the poster limits."); }
        if (maximumHeight is < 1 or > PosterMaximumHeight)
        { verifiedVideo.Dispose(); throw new ArgumentOutOfRangeException(nameof(maximumHeight), "The frame bounds exceed the poster limits."); }
        return DecodeCoreAsync(verifiedVideo, sourceName, start, maximumWidth, maximumHeight, "video.scrub.decode", diagnostics: null, token,
            context, fastSeek: fastSeek, sourcePixels: sourcePixels);
    }

    private static async Task<byte[]> DecodeCoreAsync(Stream verifiedVideo, string? sourceName, TimeSpan start,
        int maximumWidth, int maximumHeight, string phase, VideoPosterAttemptDiagnostics? diagnostics, CancellationToken token,
        VideoDecodeContext? context = null, Action<long>? durationObserved = null, bool fastSeek = false,
        Action<ReaderHoverVideoInfo>? previewInfoObserved = null, long sourcePixels = 0)
    {
        // The context stays alive (engine, file copy) until this decode, including its native release, has really returned.
        if (context != null && !context.TryEnter()) context = null;
        try
        {
            return await DecodeWithAsync(verifiedVideo, sourceName, start, maximumWidth, maximumHeight, phase, diagnostics, token, context,
                durationObserved, fastSeek, previewInfoObserved, sourcePixels)
                .ConfigureAwait(false);
        }
        finally { context?.Exit(); }
    }

    private static async Task<byte[]> DecodeWithAsync(Stream verifiedVideo, string? sourceName, TimeSpan start,
        int maximumWidth, int maximumHeight, string phase, VideoPosterAttemptDiagnostics? diagnostics, CancellationToken token,
        VideoDecodeContext? context, Action<long>? durationObserved, bool fastSeek, Action<ReaderHoverVideoInfo>? previewInfoObserved, long sourcePixels)
    {
        await using var decoder = new DecodeSession(verifiedVideo, sourceName, start, maximumWidth, maximumHeight, diagnostics, context, fastSeek, sourcePixels);
        using var measurement = PerformanceDiagnostics.Measure(phase, decoder.Id);
        await decoder.InitializeAsync(token, durationObserved).ConfigureAwait(false);
        Frame frame = await decoder.ReadAsync(token).ConfigureAwait(false);
        if (previewInfoObserved != null)
        {
            try { previewInfoObserved(decoder.ReadInfo(frame)); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { Serilog.Log.Debug(error, "Could not read optional video poster metadata."); }
        }
        decoder.MarkPhase("encode PNG");
        token.ThrowIfCancellationRequested();
        using SKBitmap bitmap = new(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int row = 0; row < frame.Height; row++)
            Marshal.Copy(frame.Pixels, row * frame.Pitch, IntPtr.Add(bitmap.GetPixels(), row * bitmap.RowBytes), frame.Width * 4);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 90);
        token.ThrowIfCancellationRequested();
        return png.ToArray();
    }

    // Warm posters created before metadata was observed need one small native read. VLC 3
    // skips preparsing callback inputs, so use the same verified first-frame decoder as posters.
    internal static async Task<ReaderHoverVideoInfo> ReadPreviewInfoAsync(Stream verifiedVideo, string sourceName,
        CancellationToken token)
    {
        await using var decoder = new DecodeSession(verifiedVideo, sourceName, TimeSpan.Zero,
            VideoScrubPreviewOptions.ThumbnailMaximumWidth, VideoScrubPreviewOptions.ThumbnailMaximumHeight,
            diagnostics: null, context: null, fastSeek: true, sourcePixels: 0);
        await decoder.InitializeAsync(token, durationObserved: null).ConfigureAwait(false);
        Frame frame = await decoder.ReadAsync(token).ConfigureAwait(false);
        return decoder.ReadInfo(frame);
    }

    /// <summary>The engine options of every software poster/scrub decode.</summary>
    internal static LibVLC CreateEngine() =>
        new(VideoDecodingSession.PosterEngineOptions(OperatingSystem.IsMacOS()));

    // The delegates and native buffers remain strongly rooted until MediaPlayer.Dispose has
    // returned. Callbacks never throw across the ABI; native stop/disposal never runs in a callback.
    private sealed class DecodeSession : IAsyncDisposable
    {
        internal readonly long Id = PerformanceDiagnostics.NextId();
        private readonly Stream _verifiedVideo;
        private readonly string? _sourceName;
        private readonly TimeSpan _start;
        private readonly bool _fastSeek;
        private readonly long _sourcePixels;
        private readonly int _maximumWidth, _maximumHeight;
        private readonly object _disposeLock = new();
        private Task? _dispose;
        private readonly VideoCleanupWatch _cleanupWatch = new("video.poster.cleanup");
        private readonly VideoPosterAttemptDiagnostics? _diagnostics;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "The scrub session owns and disposes this borrowed context. DecodeCoreAsync holds its usage guard until this decoder is disposed.")]
        private readonly VideoDecodeContext? _context;
        private bool _ownsEngine = true;
        private LibVLC? _engine;
        private Stream? _meteredVideo;
        private StreamMediaInput? _input;
        private VerifiedVideoFile? _nativeFile;
        private Media? _media;
        private MediaPlayer? _player;
        private readonly VlcEventSubscriptions _playerEvents = new();
        private GCHandle _root;
        private readonly TaskCompletionSource<Frame> _frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Keyed by the aligned pixel address. Retain all formats until player disposal joins
        // the callbacks, so the opaque cannot be reused by a later vout in this session.
        private readonly Dictionary<IntPtr, CaptureBuffer> _buffers = new();
        private readonly MediaPlayer.LibVLCVideoFormatCb _format;
        private readonly NativeVideoRuntime.VideoCleanup _cleanup;
        private readonly MediaPlayer.LibVLCVideoLockCb _lock;
        private readonly MediaPlayer.LibVLCVideoUnlockCb _unlock;
        private readonly MediaPlayer.LibVLCVideoDisplayCb _display;
        private sealed record CaptureBuffer(IntPtr Allocation, IntPtr Pixels, int Width, int Height, int Pitch, int CodedWidth, int CodedHeight);
        private readonly object _bufferLock = new();
        private int _count;
        private int _allocatedBytes;
        private long _reservedBytes;
        private IDisposable? _decodeLease;
        private Frame? _last;

        internal DecodeSession(Stream stream, string? sourceName, TimeSpan start, int maximumWidth, int maximumHeight,
            VideoPosterAttemptDiagnostics? diagnostics, VideoDecodeContext? context, bool fastSeek, long sourcePixels)
        {
            _context = context;
            _verifiedVideo = stream; _sourceName = sourceName;
            _start = start; _maximumWidth = maximumWidth; _maximumHeight = maximumHeight;
            _diagnostics = diagnostics;
            _fastSeek = fastSeek;
            _sourcePixels = sourcePixels;
            if (_diagnostics != null)
            {
                VideoCleanupWatch cleanupWatch = _cleanupWatch;
                _diagnostics.ReadCleanup = () => cleanupWatch.Evidence;
            }
            _format = Format;
            _cleanup = _ => { }; // Format allocations are released together after native teardown.
            _lock = Lock;
            _unlock = fastSeek ? (_, _, _) => { } : Unlock;
            // A seek can initially decode frames that the vout never displays.
            _display = fastSeek ? (opaque, picture) => Unlock(opaque, picture, IntPtr.Zero) : (_, _) => { };
        }
        internal async Task InitializeAsync(CancellationToken token, Action<long>? durationObserved)
        {
            MarkPhase("initialize native runtime");
            if (NativeReleaseFailed)
                throw new InvalidOperationException("Video poster decoding is unavailable after a native cleanup failure.");
            // Four callback surfaces, a captured frame, the encoder's working pixels and its encoded output.
            int pitch = (_maximumWidth * 4 + 31) & ~31;
            int lines = (_maximumHeight + 31) & ~31;
            long reservation = 4L * (pitch * lines + 31) + 3L * pitch * _maximumHeight;
            reservation += _sourcePixels * EstimatedNativeBytesPerPixel;
            _decodeLease = _sourcePixels > 0
                ? await PixelDecodeAdmission.Shared.AcquireWithinBudgetAsync(reservation, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The hover frame exceeds the configured pixel budget.")
                : await PixelDecodeAdmission.Shared.AcquireAsync(reservation, token).ConfigureAwait(false);
            _reservedBytes = reservation;
            Interlocked.Add(ref _decodeBytes, reservation);
            NativeVideoRuntime.EnsureInitialized();
            MarkPhase("create LibVLC engine");
            // One small still is copied back for PNG encoding. Keep cold preview requests
            // independent of GPU setup and driver availability. Scrub cache hits skip decoding.
            // P-086: within a scrub session every decode uses the session's one engine instead of creating its own.
            if (_context != null) { _engine = _context.Engine; _ownsEngine = false; }
            else _engine = CreateEngine();
            if (VideoNativeInput.UsesFileInput)
            {
                // P-086: the private copy of the verified original is made once per session; a copy that changed since is not reused.
                string? path = _context?.TryGetFile();
                if (path == null)
                {
                    MarkPhase("materialize verified file");
                    _nativeFile = await VideoNativeInput.MaterializeAsync(_verifiedVideo, _sourceName, token).ConfigureAwait(false);
                    path = _nativeFile.Path;
                    if (_context?.TryAdopt(_nativeFile) == true) _nativeFile = null; // the context deletes it at session end
                }
                MarkPhase("open native file media");
                PerformanceDiagnostics.Record("video.native.open", "file", Id, value: MediaLength(_verifiedVideo));
                _media = new Media(_engine, path, FromType.FromPath);
            }
            else
            {
                MarkPhase("open native stream media");
                PerformanceDiagnostics.Record("video.native.open", "stream", Id, value: MediaLength(_verifiedVideo));
                _meteredVideo = _verifiedVideo is FileStream
                    ? (Stream?)BudgetedMediaReadStream.ForVerification(_verifiedVideo, token, nativeCallbacks: true)
                        ?? GalleryDiskReadStream.TryWrapFile(_verifiedVideo, lane: MediaReadLane.NativeInput)
                    : null;
                _input = new StreamMediaInput(_meteredVideo ?? _verifiedVideo);
                _media = new Media(_engine, _input);
            }
            _media.AddOption(":no-audio");
            if (_fastSeek)
            {
                _media.AddOption(":input-fast-seek");
                _media.AddOption(ReaderHoverVideoFrames.DecoderThreadsOption);
            }
            // The first-frame poster passes zero and keeps its exact former option set.
            if (_start > TimeSpan.Zero)
                _media.AddOption(":start-time=" + _start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            MarkPhase("configure player callbacks");
            var player = new MediaPlayer(_engine);
            _player = player;
            // A root independent of this async call remains until native release joins callbacks.
            _root = GCHandle.Alloc(this);
            NativeVideoRuntime.SetMemoryVideoCallbacks(player, _format, _cleanup, _lock, _unlock, _display);
            _playerEvents.Attach<EventArgs>(h => player.EncounteredError += h, h => player.EncounteredError -= h, OnError);
            _playerEvents.Attach<EventArgs>(h => player.EndReached += h, h => player.EndReached -= h, OnEnd);
            if (durationObserved != null)
            {
                EventHandler<MediaPlayerLengthChangedEventArgs> onLength = (_, e) =>
                {
                    if (e.Length > 0) durationObserved(e.Length);
                };
                _playerEvents.Attach(h => player.LengthChanged += h, h => player.LengthChanged -= h, onLength);
            }
        }
        internal async Task<Frame> ReadAsync(CancellationToken token)
        {
            MarkPhase("start player");
            token.ThrowIfCancellationRequested();
            if (!_player!.Play(_media!)) throw new InvalidDataException("The local video decoder could not start.");
            MarkPhase("wait for frame");
            Frame frame = await _frame.Task.WaitAsync(token).ConfigureAwait(false);
            (_meteredVideo as BudgetedMediaReadStream)?.CheckRead();
            // vmem receives coded dimensions (for example VP8 160×96 for visible 160×90).
            // Crop padding using the played media's visible track dimensions; retain the native pitch.
            MarkPhase("read video track");
            MediaTrack track = _media!.Tracks.FirstOrDefault(item => item.TrackType == TrackType.Video);
            uint visibleWidth = track.Data.Video.Width, visibleHeight = track.Data.Video.Height;
            if (visibleWidth > 0 && visibleHeight > 0 && frame.CodedWidth > 0 && frame.CodedHeight > 0)
                frame = frame with { Width = Math.Clamp((int)((long)frame.Width * visibleWidth / frame.CodedWidth), 1, frame.Width),
                    Height = Math.Clamp((int)((long)frame.Height * visibleHeight / frame.CodedHeight), 1, frame.Height) };
            return frame;
        }

        internal ReaderHoverVideoInfo ReadInfo(Frame frame)
        {
            MediaTrack track = _media!.Tracks.Where(track => track.TrackType == TrackType.Video)
                .OrderByDescending(track => (ulong)track.Data.Video.Width * track.Data.Video.Height).FirstOrDefault();
            return new(Math.Max((uint)frame.CodedWidth, track.Data.Video.Width),
                Math.Max((uint)frame.CodedHeight, track.Data.Video.Height), Math.Max(_media.Duration, _player!.Length));
        }

        internal void MarkPhase(string phase)
        {
            if (_diagnostics == null) return;
            _diagnostics.DecoderPhase = phase;
            PerformanceDiagnostics.Record("video.poster.decode-phase", phase, Id);
        }

        private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
        {
            IntPtr allocation = IntPtr.Zero;
            try
            {
                ulong maximumPixels = _sourcePixels > 0 ? (ulong)_sourcePixels : 80_000_000;
                if (width == 0 || height == 0 || (ulong)width * height > maximumPixels)
                { _frame.TrySetException(new InvalidDataException("The video frame exceeds safe limits.")); return 0; }
                int codedWidth = (int)width, codedHeight = (int)height;
                double ratio = Math.Min(1, Math.Min((double)_maximumWidth / width, (double)_maximumHeight / height));
                uint scaledWidth = (uint)Math.Max(1, (int)(width * ratio));
                uint scaledHeight = (uint)Math.Max(1, (int)(height * ratio));
                uint alignedPitch = (scaledWidth * 4 + 31) & ~31u;
                uint alignedLines = (scaledHeight + 31) & ~31u;
                int allocationBytes = checked((int)(alignedPitch * alignedLines) + 31);
                IntPtr pixels;
                lock (_bufferLock)
                {
                    if (_buffers.Count >= 4)
                    { _frame.TrySetException(new InvalidDataException("The video frame exceeds safe limits.")); return 0; }
                    allocation = Marshal.AllocHGlobal(allocationBytes);
                    pixels = new((allocation.ToInt64() + 31) & ~31L);
                    _buffers.Add(pixels, new CaptureBuffer(allocation, pixels, (int)scaledWidth, (int)scaledHeight,
                        (int)alignedPitch, codedWidth, codedHeight));
                    _allocatedBytes += allocationBytes;
                    Interlocked.Add(ref _nativeBufferBytes, allocationBytes);
                    allocation = IntPtr.Zero;
                }
                width = scaledWidth;
                height = scaledHeight;
                pitches = alignedPitch;
                lines = alignedLines;
                Marshal.Copy(new byte[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
                if (_diagnostics != null)
                {
                    _diagnostics.FormatReady = true;
                    PerformanceDiagnostics.Record("video.poster.callback", "format", Id);
                }
                opaque = pixels;
                return 1;
            }
            catch
            {
                if (allocation != IntPtr.Zero) Marshal.FreeHGlobal(allocation);
                _frame.TrySetException(new InvalidDataException("The video frame format is not supported."));
                return 0;
            }
        }
        private IntPtr Lock(IntPtr opaque, IntPtr planes)
        {
            try
            {
                CaptureBuffer? buffer;
                lock (_bufferLock) _buffers.TryGetValue(opaque, out buffer);
                if (buffer == null)
                { _frame.TrySetException(new InvalidDataException("The video buffer is not ready.")); return IntPtr.Zero; }
                Marshal.WriteIntPtr(planes, buffer.Pixels);
                if (_diagnostics is { LockReturned: false })
                {
                    _diagnostics.LockReturned = true;
                    PerformanceDiagnostics.Record("video.poster.callback", "first lock", Id);
                }
                return opaque; // VLC hands this picture identifier back to Unlock.
            }
            catch { _frame.TrySetException(new InvalidDataException("The video buffer could not be locked.")); }
            return IntPtr.Zero;
        }
        private void Unlock(IntPtr opaque, IntPtr picture, IntPtr planes)
        {
            try
            {
                lock (_bufferLock)
                {
                    if (_frame.Task.IsCompleted) return;
                    if (picture != opaque || !_buffers.TryGetValue(picture, out CaptureBuffer? buffer))
                    { _frame.TrySetException(new InvalidDataException("The decoded video frame could not be read.")); return; }
                    Capture(buffer);
                }
            }
            catch { _frame.TrySetException(new InvalidDataException("The decoded video frame could not be read.")); }
        }

        private void Capture(CaptureBuffer buffer)
        {
            byte[] bytes = new byte[checked(buffer.Pitch * buffer.Height)];
            Marshal.Copy(buffer.Pixels, bytes, 0, bytes.Length);
            Frame frame = new(bytes, buffer.Width, buffer.Height, buffer.Pitch, buffer.CodedWidth, buffer.CodedHeight);
            Volatile.Write(ref _last, frame);
            int captured = ++_count;
            if (_diagnostics != null)
            {
                _diagnostics.CapturedFrames = captured;
                PerformanceDiagnostics.Record("video.poster.callback", "frame captured", Id, value: captured);
            }
            if (captured >= 3) _frame.TrySetResult(frame);
        }
        private void OnError(object? sender, EventArgs args)
        {
            _diagnostics?.PlayerEvent = "EncounteredError";
            _frame.TrySetException(new InvalidDataException("The local video could not be decoded."));
        }
        private void OnEnd(object? sender, EventArgs args)
        {
            _diagnostics?.PlayerEvent = "EndReached";
            Frame? frame = Volatile.Read(ref _last);
            if (frame != null) _frame.TrySetResult(frame);
            else _frame.TrySetException(new InvalidDataException("The local video has no decodable video frame."));
        }
        public ValueTask DisposeAsync()
        {
            lock (_disposeLock) return new ValueTask(_dispose ??= DisposeCoreAsync());
        }

        private async Task DisposeCoreAsync()
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            _cleanupWatch.Begin(Id);
            _cleanupWatch.Owns("native operation, player, callback buffers/delegates, media/input, verified stream, native file, engine");
            try
            {
                MediaPlayer? player = _player;
                if (player != null)
                {
                    _cleanupWatch.Phase("native-stop");
                    try { player.Stop(); }
                    catch (Exception) { /* A successful Dispose can still join all callbacks. */ }
                }
                _cleanupWatch.Phase("events-detach");
                _playerEvents.DetachAll();
                if (player != null)
                {
                    _cleanupWatch.Phase("player-dispose");
                    player.Dispose(); _player = null;
                }
                _cleanupWatch.Owns("native operation, callback buffers/delegates, media/input, verified stream, native file, engine");
                _cleanupWatch.Phase("media-dispose");
                _media?.Dispose(); _media = null;
                _cleanupWatch.Owns("native operation, callback buffers/delegates, input, native file, verified stream, engine");
                _cleanupWatch.Phase("input-dispose");
                _input?.Dispose(); _input = null;
                _meteredVideo?.Dispose(); _meteredVideo = null;
                _cleanupWatch.Owns("native operation, callback buffers/delegates, native file, verified stream, engine");
                _cleanupWatch.Phase("native-file-dispose");
                _nativeFile?.Dispose(); _nativeFile = null;
                _cleanupWatch.Owns("native operation, callback buffers/delegates, verified stream, engine");
                _cleanupWatch.Phase("engine-dispose");
                if (_ownsEngine) _engine?.Dispose(); // a session engine is released by its VideoDecodeContext
                _engine = null;
                _cleanupWatch.Owns("callback buffers/delegates, verified stream");
                _cleanupWatch.Phase("stream-dispose");
                _verifiedVideo.Dispose();
                // Only actual successful native release permits freeing callback-reachable memory.
                lock (_bufferLock)
                {
                    foreach (CaptureBuffer buffer in _buffers.Values) Marshal.FreeHGlobal(buffer.Allocation);
                    _buffers.Clear();
                    Interlocked.Add(ref _nativeBufferBytes, -_allocatedBytes);
                }
                if (_root.IsAllocated) _root.Free();
                _decodeLease?.Dispose();
                Interlocked.Add(ref _decodeBytes, -_reservedBytes);
                GC.KeepAlive(_format); GC.KeepAlive(_cleanup); GC.KeepAlive(_lock); GC.KeepAlive(_unlock); GC.KeepAlive(_display);
                _cleanupWatch.Complete();
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _nativeReleaseFailed, 1);
                if (!_root.IsAllocated) _root = GCHandle.Alloc(this);
                _cleanupWatch.Fail();
                throw new NativeReleaseException(exception);
            }
            finally { _cleanupWatch.Dispose(); }
        }

        private static long MediaLength(Stream stream)
        {
            try { return stream.CanSeek ? stream.Length : 0; }
            catch (Exception error) when (error is NotSupportedException or ObjectDisposedException or IOException) { return 0; }
        }

    }
}

/// <summary>
/// P-086: the native resources shared by the software decodes of one scrub session (one opened video): a LibVLC engine created at
/// the first decode, and on platforms with file input the private copy of the verified original (<see cref="VerifiedVideoFile"/>)
/// made once instead of per slot. Each decode re-verifies the original before it runs; a copy whose file identity changed since it
/// was written is not reused. The resources are released when the session ended and the last decode using them has really
/// returned, including a native decode that outlived its timeout.
/// </summary>
internal sealed class VideoDecodeContext : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly Func<LibVLC> _createEngine;
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LibVLC? _engine;
    private VerifiedVideoFile? _file;
    private MeowChan.Persistence.RegularProfileFileIdentity? _fileIdentity;
    private readonly List<VerifiedVideoFile> _retired = new();
    private int _active;
    private bool _ending;

    internal VideoDecodeContext(Func<LibVLC>? createEngine = null) => _createEngine = createEngine ?? VideoPosterDecoder.CreateEngine;

    /// <summary>Decodes running with this context (tests and diagnostics).</summary>
    internal int Active { get { lock (_lock) return _active; } }

    /// <summary>Whether the engine was created (tests).</summary>
    internal bool HasEngine { get { lock (_lock) return _engine != null; } }

    /// <summary>Joins a decode; false once the session ended (the decode then uses resources of its own).</summary>
    internal bool TryEnter()
    {
        lock (_lock)
        {
            if (_ending) return false;
            _active++;
            return true;
        }
    }

    internal void Exit()
    {
        bool release;
        lock (_lock) release = --_active == 0 && _ending;
        if (release) Release();
    }

    /// <summary>The session's engine, created on first use. Only valid between <see cref="TryEnter"/> and <see cref="Exit"/>.</summary>
    internal LibVLC Engine
    {
        get { lock (_lock) return _engine ??= _createEngine(); }
    }

    /// <summary>The path of the session's private copy when it is still exactly the file that was written; null otherwise.</summary>
    internal string? TryGetFile()
    {
        lock (_lock)
        {
            if (_file == null) return null;
            string path;
            try { path = _file.Path; }
            catch (ObjectDisposedException) { return null; }
            if (_fileIdentity is { } written && MeowChan.Persistence.RegularProfileFile.TryGetIdentity(path) == written) return path;
            // Changed or unreadable: never used again; deleted with the context.
            _retired.Add(_file);
            _file = null;
            _fileIdentity = null;
            return null;
        }
    }

    /// <summary>Takes over a freshly written private copy (true) unless one is held already or the session ended.</summary>
    internal bool TryAdopt(VerifiedVideoFile file)
    {
        MeowChan.Persistence.RegularProfileFileIdentity? identity;
        try { identity = MeowChan.Persistence.RegularProfileFile.TryGetIdentity(file.Path); }
        catch (ObjectDisposedException) { return false; }
        if (identity == null) return false; // without an identity a later reuse could not be checked
        lock (_lock)
        {
            if (_ending || _file != null) return false;
            _file = file;
            _fileIdentity = identity;
            return true;
        }
    }

    /// <summary>Ends the session: resources go once no decode uses them any more. Completes when they are released.</summary>
    public ValueTask DisposeAsync()
    {
        bool release;
        lock (_lock)
        {
            if (_ending) return new ValueTask(_released.Task);
            _ending = true;
            release = _active == 0;
        }
        if (release) Release();
        return new ValueTask(_released.Task);
    }

    // Native release runs on the thread pool, never in a callback or on the UI thread.
    private void Release()
    {
        LibVLC? engine;
        List<VerifiedVideoFile> files;
        lock (_lock)
        {
            engine = _engine; _engine = null;
            files = new List<VerifiedVideoFile>(_retired);
            if (_file != null) files.Add(_file);
            _file = null; _retired.Clear();
        }
        _ = Task.Run(() =>
        {
            try { engine?.Dispose(); }
            catch (Exception exception) { Serilog.Log.Warning(exception, "Could not release the scrub preview engine."); }
            foreach (VerifiedVideoFile file in files)
            {
                try { file.Dispose(); }
                catch (Exception exception) { Serilog.Log.Warning(exception, "Could not delete a private scrub preview copy."); }
            }
            _released.TrySetResult();
        });
    }
}
