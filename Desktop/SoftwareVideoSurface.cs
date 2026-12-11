using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace MeowChan.Desktop;

/// <summary>
/// Presents LibVLC memory-output frames through Avalonia on macOS and Linux,
/// avoiding native CGL/GLX and VAAPI/VDPAU output dependencies across compositor
/// changes. One pending frame keeps the latest picture available when the UI is busy.
/// </summary>
internal sealed class SoftwareVideoSurface : IDisposable
{
    private static readonly TimeSpan PausedPictureRefresh = TimeSpan.FromSeconds(5);
    private readonly Image _image;
    private readonly TimeProvider _clock;
    private readonly MediaPlayer.LibVLCVideoFormatCb _format;
    private readonly NativeVideoRuntime.VideoCleanup _cleanup;
    private readonly MediaPlayer.LibVLCVideoLockCb _lock;
    private readonly MediaPlayer.LibVLCVideoUnlockCb _unlock;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _display;
    private readonly List<FrameBuffer> _allocations = new();
    private GCHandle _root;
    private readonly int _maximumWidth = 3840, _maximumHeight = 2160;
    private readonly long _maximumSourcePixels = 80_000_000;
    private readonly Action? _sourceTooLarge;
    // The allocation lock also serializes display callbacks and ownership of the pending copy.
    private (byte[] Bytes, FrameBuffer Buffer)? _pending;
    private byte[]? _presenting;
    private bool _presentationQueued, _playing, _awaitingFirstPausedFrame;
    private volatile bool _captureEnabled;
    private long _pausedRefreshUntil;
    private int _disposed, _presented, _invalidated, _nonUniform, _captured, _blackProbe;
    private WriteableBitmap? _bitmap;

    private sealed record FrameBuffer(IntPtr Allocation, IntPtr Pixels, int Width, int Height, int Pitch)
    {
        internal GCHandle Root;
        internal int Retired;
        // The latest copy is the comparison baseline for a paused seek or step.
        // Latest and Spare are touched only under _allocations.
        internal byte[]? Latest, Spare;
    }

    internal int PresentedFrames => Volatile.Read(ref _presented);
    internal int FrameInvalidations => Volatile.Read(ref _invalidated);
    internal bool NonUniform => Volatile.Read(ref _nonUniform) != 0;
    internal int CapturedFrames => Volatile.Read(ref _captured);
    internal bool HasNonBlackFrame => Volatile.Read(ref _blackProbe) == 2;
    internal void ResetBlackProbe() => Volatile.Write(ref _blackProbe, 1);
    internal Size? DisplaySize { get; private set; }

    internal void ResumeCapture()
    {
        lock (_allocations)
        {
            _playing = true;
            _awaitingFirstPausedFrame = false;
            _pausedRefreshUntil = 0;
            _captureEnabled = true;
        }
    }

    internal void PauseCapture()
    {
        lock (_allocations)
        {
            if (!_playing) return;
            _playing = false;
            _awaitingFirstPausedFrame = _captured == 0;
            _captureEnabled = _awaitingFirstPausedFrame || _pausedRefreshUntil != 0;
        }
    }

    internal void StopCapture()
    {
        lock (_allocations)
        {
            _playing = _awaitingFirstPausedFrame = false;
            _pausedRefreshUntil = 0;
            _captureEnabled = false;
        }
    }

    // VLC queues Time and NextFrame internally. Its display callback has no timestamp
    // and may redisplay the old picture before the command arrives at the decoder.
    // Check this deadline only on callbacks. There is no timer to wake a paused player.
    internal void RequestPausedRefresh() => RequestPausedRefresh(PausedPictureRefresh);

    internal void RequestPausedRefresh(TimeSpan duration)
    {
        lock (_allocations)
        {
            _pausedRefreshUntil = _clock.GetTimestamp() + (long)(duration.TotalSeconds * _clock.TimestampFrequency);
            _captureEnabled = true;
        }
    }

    // LibVLC's memory output can rescale the visible picture to an aligned buffer.
    // Keep that buffer for painting and use the video track's dimensions for layout.
    private sealed class VideoFrame(Bitmap bitmap, Size size) : IImage
    {
        internal Bitmap Bitmap { get; } = bitmap;
        public Size Size { get; } = size;

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            double x = Bitmap.Size.Width / Size.Width, y = Bitmap.Size.Height / Size.Height;
            context.DrawImage(Bitmap, new Rect(sourceRect.X * x, sourceRect.Y * y,
                sourceRect.Width * x, sourceRect.Height * y), destRect);
        }
    }

    internal static Bitmap? GetBitmap(IImage? image) => image is VideoFrame frame ? frame.Bitmap : image as Bitmap;

    internal void SetDisplaySize(Size size)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (size.Width <= 0 || size.Height <= 0 || !double.IsFinite(size.Width) || !double.IsFinite(size.Height)) return;
        DisplaySize = size;
        PublishBitmap();
    }

    private void PublishBitmap()
    {
        if (_bitmap is not { } bitmap) return;
        if (DisplaySize is { } size && size != bitmap.Size)
        {
            if (_image.Source is not VideoFrame frame || !ReferenceEquals(frame.Bitmap, bitmap) || frame.Size != size)
                _image.Source = new VideoFrame(bitmap, size);
        }
        else _image.Source = bitmap;
    }

    private SoftwareVideoSurface(Image image) : this(image, TimeProvider.System) { }

    private SoftwareVideoSurface(Image image, TimeProvider clock)
    {
        _image = image;
        _clock = clock;
        _format = Format;
        _cleanup = Cleanup;
        _lock = Lock;
        _unlock = (_, _, _) => { };
        _display = (opaque, _) => Capture(opaque);
    }

    internal SoftwareVideoSurface(Image image, MediaPlayer player, int maximumWidth = 3840, int maximumHeight = 2160,
        long maximumSourcePixels = 80_000_000, Action? sourceTooLarge = null) : this(image)
    {
        _maximumWidth = maximumWidth;
        _maximumHeight = maximumHeight;
        _maximumSourcePixels = maximumSourcePixels;
        _sourceTooLarge = sourceTooLarge;
        // Keep delegates and unmanaged buffers alive independently until native
        // MediaPlayer.Dispose has joined every callback (see Dispose contract).
        _root = GCHandle.Alloc(this);
        try
        {
            NativeVideoRuntime.SetMemoryVideoCallbacks(player, _format, _cleanup, _lock, _unlock, _display);
        }
        catch { _root.Free(); throw; } // Playback has not started; no callbacks can run yet.
    }

    private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        try
        {
            if (width == 0 || height == 0) return 0;
            if ((ulong)width * height > (ulong)_maximumSourcePixels)
            {
                _sourceTooLarge?.Invoke();
                return 0;
            }
            double scale = Math.Min(1, Math.Min((double)_maximumWidth / width, (double)_maximumHeight / height));
            width = (uint)Math.Max(1, (int)(width * scale));
            height = (uint)Math.Max(1, (int)(height * scale));
            pitches = (width * 4 + 31) & ~31u;
            lines = (height + 31) & ~31u;
            lock (_allocations)
            {
                if (_allocations.Count >= 4 || Volatile.Read(ref _disposed) != 0) return 0;
                FrameBuffer buffer = Allocate((int)width, (int)height, (int)pitches, checked((int)(pitches * lines) + 31));
                _allocations.Add(buffer);
                // Each native vout keeps its own format/buffer, including during
                // resolution changes. Never share a new buffer with an old vout.
                opaque = GCHandle.ToIntPtr(buffer.Root);
            }
            Marshal.Copy(new byte[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
            return 1;
        }
        catch { return 0; } // No exception crosses the unmanaged ABI.
    }

    private static FrameBuffer Allocate(int width, int height, int pitch, int length)
    {
        IntPtr allocation = IntPtr.Zero;
        FrameBuffer? buffer = null;
        try
        {
            allocation = Marshal.AllocHGlobal(length);
            buffer = new FrameBuffer(allocation, new IntPtr((allocation.ToInt64() + 31) & ~31L), width, height, pitch);
            buffer.Root = GCHandle.Alloc(buffer);
            return buffer;
        }
        catch
        {
            if (buffer != null && buffer.Root.IsAllocated) buffer.Root.Free();
            Marshal.FreeHGlobal(allocation);
            throw;
        }
    }

    private IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        try { Marshal.WriteIntPtr(planes, Resolve(opaque).Pixels); }
        catch { }
        return IntPtr.Zero;
    }

    private void Cleanup(IntPtr opaque)
    {
        try
        {
            FrameBuffer buffer = (FrameBuffer)GCHandle.FromIntPtr(opaque).Target!;
            lock (_allocations)
            {
                // VLC's vmem Close calls cleanup after this vout's final display.
                // The pending copy and displayed bitmap outlive the native format.
                // EOF and format changes must leave the last frame on the stage.
                Volatile.Write(ref buffer.Retired, 1);
                buffer.Latest = buffer.Spare = null;
                if (_allocations.Remove(buffer))
                {
                    Marshal.FreeHGlobal(buffer.Allocation);
                    buffer.Root.Free();
                }
            }
        }
        catch { } // The callback ABI cannot carry managed exceptions.
    }

    private static FrameBuffer Resolve(IntPtr opaque) => (FrameBuffer)GCHandle.FromIntPtr(opaque).Target!;

    private void Capture(IntPtr opaque)
    {
        // VLC 3 redisplays its current picture while paused. The idle callback
        // returns before taking a lock, touching pixels or waking the UI.
        if (!_captureEnabled) return;
        lock (_allocations)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (!_playing && !_awaitingFirstPausedFrame
                && (_pausedRefreshUntil == 0 || _clock.GetTimestamp() >= _pausedRefreshUntil))
            {
                _pausedRefreshUntil = 0;
                _captureEnabled = false;
                return;
            }
            try
            {
                FrameBuffer buffer = Resolve(opaque);
                if (Volatile.Read(ref buffer.Retired) != 0) return;
                int length = checked(buffer.Pitch * buffer.Height);
                byte[]? latest = buffer.Latest;
                // During playback reuse the latest copy unless the UI is painting it.
                // An explicit paused update needs both the candidate and the baseline.
                byte[] bytes = _playing && latest != null && !ReferenceEquals(latest, _presenting)
                    ? latest : buffer.Spare ?? GC.AllocateUninitializedArray<byte>(length);
                if (ReferenceEquals(bytes, buffer.Spare)) buffer.Spare = null;
                Marshal.Copy(buffer.Pixels, bytes, 0, length);
                if (!_playing && latest != null && bytes.AsSpan().SequenceEqual(latest))
                {
                    buffer.Spare = bytes;
                    return;
                }
                if (latest != null && !ReferenceEquals(latest, bytes) && !ReferenceEquals(latest, _presenting))
                    buffer.Spare = latest;
                buffer.Latest = bytes;
                _awaitingFirstPausedFrame = false;
                if (!_playing && _pausedRefreshUntil == 0) _captureEnabled = false;
                if (Volatile.Read(ref _blackProbe) == 1 && HasVisiblePixels(bytes, buffer))
                    Volatile.Write(ref _blackProbe, 2);
                Interlocked.Increment(ref _captured);
                _pending = (bytes, buffer);
                if (!_presentationQueued)
                {
                    _presentationQueued = true;
                    Dispatcher.UIThread.Post(PresentPending, DispatcherPriority.Render);
                }
            }
            catch { } // No exception crosses the unmanaged ABI.
        }
    }

    private static bool HasVisiblePixels(byte[] bytes, FrameBuffer buffer)
    {
        for (int row = 0; row < buffer.Height; row += Math.Max(1, buffer.Height / 24))
            for (int column = 0; column < buffer.Width; column += Math.Max(1, buffer.Width / 24))
            {
                int offset = row * buffer.Pitch + column * 4;
                if (Math.Max(bytes[offset], Math.Max(bytes[offset + 1], bytes[offset + 2])) > VideoStartupProbe.BlackLevel)
                    return true;
            }
        return false;
    }

    private void PresentPending()
    {
        (byte[] Bytes, FrameBuffer Buffer)? pending;
        lock (_allocations)
        {
            pending = _pending;
            _pending = null;
            _presentationQueued = false;
            _presenting = pending?.Bytes;
        }
        if (pending is { } frame) Present(frame.Bytes, frame.Buffer);
    }

    private void Present(byte[] bytes, FrameBuffer buffer)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            int width = buffer.Width, height = buffer.Height, pitch = buffer.Pitch;
            if (_bitmap == null || _bitmap.PixelSize != new PixelSize(width, height))
            {
                DisposeBitmap();
                // Detaching the old source can notify the owner synchronously.
                if (Volatile.Read(ref _disposed) != 0) return;
                _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (ILockedFramebuffer frame = _bitmap.Lock())
            {
                if (pitch == frame.RowBytes && pitch == width * 4)
                    Marshal.Copy(bytes, 0, frame.Address, checked(pitch * height));
                else
                    for (int row = 0; row < height; row++)
                        Marshal.Copy(bytes, row * pitch, IntPtr.Add(frame.Address, row * frame.RowBytes), width * 4);
            }
            PublishBitmap();
            _image.InvalidateVisual();
            Interlocked.Increment(ref _invalidated);
            // Evidence counts only bytes actually copied into the visible Avalonia
            // surface, independently of VLC's native displayed-picture statistics.
            if (_image.IsEffectivelyVisible && _image.Bounds.Width > 0 && _image.Bounds.Height > 0)
            {
                Interlocked.Increment(ref _presented);
                for (int row = 0; row < height && Volatile.Read(ref _nonUniform) == 0; row += Math.Max(1, height / 64))
                    for (int column = 0; column < width; column += Math.Max(1, width / 64))
                    {
                        int offset = row * pitch + column * 4;
                        if (bytes[offset] != bytes[0] || bytes[offset + 1] != bytes[1] || bytes[offset + 2] != bytes[2])
                        { Volatile.Write(ref _nonUniform, 1); break; }
                    }
            }
        }
        finally
        {
            lock (_allocations)
            {
                _presenting = null;
                if (_disposed == 0 && buffer.Retired == 0 && !ReferenceEquals(bytes, buffer.Latest))
                    buffer.Spare = bytes;
            }
        }
    }

    private void DisposeBitmap()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_bitmap is not null && ReferenceEquals(GetBitmap(_image.Source), _bitmap)) _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    // Only after the native player was successfully released. If release fails
    // the owner retains this rooted object rather than freeing live callbacks.
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_allocations)
        {
            _captureEnabled = false;
            _pending = null;
            foreach (FrameBuffer buffer in _allocations)
            {
                buffer.Latest = buffer.Spare = null;
                Marshal.FreeHGlobal(buffer.Allocation);
                buffer.Root.Free();
            }
            _allocations.Clear();
        }
        if (_root.IsAllocated) _root.Free();
        // An in-flight render and bitmap retirement are serialized by the UI thread.
        if (Dispatcher.UIThread.CheckAccess()) DisposeBitmap();
        else Dispatcher.UIThread.Post(DisposeBitmap);
        GC.KeepAlive(_format); GC.KeepAlive(_cleanup); GC.KeepAlive(_lock); GC.KeepAlive(_unlock); GC.KeepAlive(_display);
    }
}
