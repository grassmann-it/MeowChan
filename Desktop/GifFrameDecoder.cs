using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Storage;
using Serilog;
using SkiaSharp;
using DecoderLimits = MeowChan.Config.MediaDecoderOptions;

namespace MeowChan.Desktop;

/// <summary>A presentation-owned pixel copy. No codec/canvas/native pointer leaves the decoder.</summary>
internal sealed class GifDecodedFrame : IDisposable
{
    private byte[]? _pixels;
    private readonly Action<byte[]>? _recycle;
    internal byte[] Pixels => Volatile.Read(ref _pixels) ?? throw new ObjectDisposedException(nameof(GifDecodedFrame));
    internal int Width { get; }
    internal int Height { get; }
    internal int RowBytes { get; }
    internal int Index { get; }
    internal int DurationMs { get; }
    internal int PixelLength => checked(RowBytes * Height);

    /// <param name="recycle">P-087: hands the pixel buffer back to the decoder that made it (one spare buffer per player) instead of
    /// clearing it into the shared pool; null returns it to the pool as before.</param>
    internal GifDecodedFrame(byte[] pixels, int width, int height, int rowBytes, int index, int durationMs, Action<byte[]>? recycle = null)
    {
        _pixels = pixels; Width = width; Height = height; RowBytes = rowBytes; Index = index; DurationMs = durationMs;
        _recycle = recycle;
    }
    public void Dispose()
    {
        byte[]? pixels = Interlocked.Exchange(ref _pixels, null);
        if (pixels == null) return;
        if (_recycle != null) _recycle(pixels);
        else ArrayPool<byte>.Shared.Return(pixels, clearArray: true);
    }
}

/// <summary>
/// One bounded animation canvas. Verified source is copied once and closed;
/// owned encoded bytes/stream/codec/canvas remain alive until actual noncancelable work drains.
/// </summary>
internal sealed class GifFrameDecoder : IGifFrameDecoder
{
    internal const long MaximumBytes = Config.GalleryAnimationFileMiBDefault * 1048576L;
    internal const long MaximumPixels = Config.GalleryAnimationMegapixelsDefault * 1_000_000L;
    internal const int MaximumFrames = Config.GalleryAnimationFramesDefault;
    private static readonly SemaphoreSlim GlobalGifGate = new(1, 1);
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly object _state = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _retirement;
    private bool _closed;
    private int _pending;
    private MemoryStream? _encoded;
    private SKManagedStream? _managed;
    private SKCodec? _codec;
    private SKBitmap? _canvas;
    private SKBitmap? _preview;
    private readonly SKCodecFrameInfo[]? _frames;
    private ApngAnimation? _apng;
    private readonly SKImageInfo _output;
    private int _lastFrame = -1;
    // P-087: the pixel buffer of the last presented frame, reused for the next one (every byte is overwritten by the copy).
    private byte[]? _spare;

    internal GalleryImageInfo Info { get; }
    internal int FrameCount => DurationsMs.Count;
    internal int RepetitionCount { get; }
    internal IReadOnlyList<int> DurationsMs { get; }
    internal int DurationMs(int index)
    {
        if ((uint)index >= (uint)FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
        return DurationsMs[index];
    }
    // Deterministic unit barrier inside the owned operation, before the real native call.
    // No pointer/codec is provided and production presentation does not use this seam.
    internal Action? BeforeNativeDecode { get; set; }

    private GifFrameDecoder(MemoryStream encoded, SKManagedStream managed, SKCodec codec, SKBitmap canvas, SKBitmap? preview,
        GalleryImageInfo info, SKCodecFrameInfo[] frames, int repetitionCount)
    {
        _encoded = encoded; _managed = managed; _codec = codec; _canvas = canvas; _preview = preview; _frames = frames;
        _output = canvas.Info;
        Info = info;
        RepetitionCount = repetitionCount;
        int[] durations = new int[frames.Length];
        bool gif = codec.EncodedFormat == SKEncodedImageFormat.Gif;
        for (int index = 0; index < frames.Length; index++)
            durations[index] = gif ? NormalizeDuration(frames[index].Duration) : frames[index].Duration;
        DurationsMs = Array.AsReadOnly(durations);
    }

    private GifFrameDecoder(ApngAnimation apng, SKBitmap canvas)
    {
        _apng = apng;
        _canvas = canvas;
        _output = canvas.Info;
        Info = new(apng.Width, apng.Height, "APNG", StillFrame: false);
        RepetitionCount = apng.Repetitions;
        int[] durations = new int[apng.Count];
        for (int index = 0; index < durations.Length; index++) durations[index] = apng.Duration(index);
        DurationsMs = Array.AsReadOnly(durations);
    }

    GalleryImageInfo IGifFrameDecoder.Info => Info;
    int IGifFrameDecoder.FrameCount => FrameCount;
    int IGifFrameDecoder.RepetitionCount => RepetitionCount;
    int IGifFrameDecoder.DurationMs(int index) => DurationMs(index);
    Task<GifDecodedFrame> IGifFrameDecoder.DecodeAsync(int index, CancellationToken token) => DecodeAsync(index, token);

    internal static int NormalizeDuration(int durationMs) => durationMs < 20 ? 100 : durationMs;
    internal static void ValidateLimits(long bytes, int width, int height, int frames, DecoderLimits? options = null)
    {
        DecoderLimits limits = options ?? DecoderLimits.Current;
        ValidateSourceLength(bytes, limits);
        if (width <= 0 || height <= 0 || (long)width * height > limits.AnimationPixels)
            throw GalleryImageDecoder.LimitError("gallery.animation.pixelLimit", limits.AnimationMP);
        if (frames <= 0 || frames > limits.AnimationFrames)
            throw GalleryImageDecoder.LimitError("gallery.animation.frameLimit", limits.AnimationFrames);
    }

    internal static bool ExceedsPlaybackLimits(long pixels, int frames, DecoderLimits limits) =>
        pixels > limits.AnimationPixels || frames > limits.AnimationFrames;

    internal static void LogStillFallback(long pixels, DecoderLimits limits) =>
        Log.Information("Still frame instead of animation: {Reason}", pixels > limits.AnimationPixels
            ? Texts.T("gallery.animation.pixelLimit", limits.AnimationMP) : Texts.T("gallery.animation.frameLimit", limits.AnimationFrames));

    internal static bool HasGifHeader(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8);

    private static bool HasWebpHeader(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8);

    private static long ValidateWebpLength(ReadOnlySpan<byte> header, long length)
    {
        // Skia can report the complete frames from a partial WebP. Reject a truncated RIFF
        // before a shortened animation or its first frame can be published.
        long declared = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
        if (declared > length)
            throw new InvalidDataException("WebP data is incomplete.");
        return declared;
    }

    private static async Task<bool> NeedsWebpFrameCountAsync(Stream source, CancellationToken token, BandwidthLimiter? limit = null)
    {
        const int extendedHeaderLength = 30;
        byte[] header = new byte[(int)Math.Min(source.Length, extendedHeaderLength)];
        if (limit == null)
            await source.ReadExactlyAsync(header.AsMemory(), token).ConfigureAwait(false);
        else
        {
            int offset = 0;
            while (offset < header.Length)
            {
                int read = await GalleryImageDecoder.ReadBudgetedAsync(source, header.AsMemory(offset), limit, token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }
        if (!HasWebpHeader(header)) return false;
        long declared = ValidateWebpLength(header, source.Length);
        ReadOnlySpan<byte> chunk = header.AsSpan(12);
        if (chunk.StartsWith("VP8 "u8) || chunk.StartsWith("VP8L"u8)) return false;
        // Leave unrecognized chunk layouts to the codec.
        if (!chunk.StartsWith("VP8X"u8)) return true;
        if (header.Length < extendedHeaderLength || declared < extendedHeaderLength
            || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)) != 10)
            throw new InvalidDataException("WebP extended header is incomplete or invalid.");
        const byte animationFlag = 0x02;
        return (header[20] & animationFlag) != 0;
    }

    internal static SKEncodedImageFormat? AnimationFormat(GalleryEntry entry)
    {
        string extension = Path.GetExtension(entry.Asset.OriginalFileName ?? entry.Asset.Path);
        if (string.Equals(extension, ".gif", StringComparison.OrdinalIgnoreCase)) return SKEncodedImageFormat.Gif;
        if (string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase)) return SKEncodedImageFormat.Webp;
        return null;
    }

    internal static Task<GifFrameDecoder?> OpenAnimationAsync(GalleryEntry entry, CancellationToken cancellationToken,
        bool allowStillFallback = false)
    {
        DecoderLimits limits = DecoderLimits.Current;
        return AnimationFormat(entry) switch
        {
            SKEncodedImageFormat.Webp => Task.Run(() => OpenWebpAnimationAsync(entry, limits, cancellationToken, allowStillFallback), cancellationToken),
            SKEncodedImageFormat.Gif => OpenAsync(token => ReadVerifiedAsync(entry, limits, token), limits, limits.AnimationPixels,
                viewport: null, cancellationToken, SKEncodedImageFormat.Gif, allowStillFallback),
            _ => Task.FromResult<GifFrameDecoder?>(null)
        };
    }

    // The verified still-image inspection has already found a multi-frame animation control.
    internal static Task<GifFrameDecoder?> OpenApngAsync(GalleryEntry entry, CancellationToken token)
    {
        DecoderLimits limits = DecoderLimits.Current;
        return OpenAsync(cancellation => ReadVerifiedAsync(entry, limits, cancellation), limits, limits.AnimationPixels,
            viewport: null, token, SKEncodedImageFormat.Png, allowStillFallback: true);
    }

    private static async Task<GifFrameDecoder?> OpenWebpAnimationAsync(GalleryEntry entry, DecoderLimits limits, CancellationToken token, bool allowStillFallback)
    {
        // Still WebP follows the image file limit; only animations are subject to the playback limit.
        // Keep the bounded header probe ahead of the limit choice so an oversized still image is
        // reported by the image decoder with its own configured limit.
        if (entry.Asset.Length < 0) ValidateSourceLength(entry.Asset.Length, limits);
        bool gateHeld = false;
        try
        {
            byte[] bytes;
            await using (Stream raw = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token).ConfigureAwait(false))
            {
                using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(raw);
                Stream source = metered ?? raw;
                if (!await NeedsWebpFrameCountAsync(source, token).ConfigureAwait(false)) return null;
                ValidateSourceLength(entry.Asset.Length, limits);
                await GlobalGifGate.WaitAsync(token).ConfigureAwait(false);
                gateHeld = true;
                source.Position = 0;
                bytes = await CopyVerifiedAsync(source, entry.Asset.Length, token).ConfigureAwait(false);
            }
            return OpenCore(bytes, limits, limits.AnimationPixels, viewport: null, SKEncodedImageFormat.Webp, token, allowStillFallback);
        }
        finally { if (gateHeld) GlobalGifGate.Release(); }
    }

    internal static async Task<bool> IsAnimatedWebpAsync(GalleryEntry entry, CancellationToken token)
    {
        if (AnimationFormat(entry) != SKEncodedImageFormat.Webp) return false;
        GalleryImageDecoder.RequireImageLength(entry, DecoderLimits.Current);
        await using Stream raw = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token).ConfigureAwait(false);
        using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(raw);
        Stream source = metered ?? raw;
        BandwidthLimiter? limit = IntegrityReadMeter.ReadLimit;
        if (!await NeedsWebpFrameCountAsync(source, token, limit).ConfigureAwait(false)) return false;
        source.Position = 0;
        using MemoryStream? buffered = limit == null ? null : new(
            await GalleryImageDecoder.BufferBudgetedSourceAsync(source, entry.Asset.Length, limit, token).ConfigureAwait(false), writable: false);
        await GlobalGifGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            using SKManagedStream managed = new(buffered ?? source, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managed);
            bool animated = codec is { EncodedFormat: SKEncodedImageFormat.Webp, FrameCount: > 1 };
            token.ThrowIfCancellationRequested();
            return animated;
        }
        finally { GlobalGifGate.Release(); }
    }

    internal static Task<GifFrameDecoder?> OpenAsync(GalleryEntry entry, CancellationToken cancellationToken, PixelSize? viewport = null)
    {
        DecoderLimits limits = DecoderLimits.Current;
        return OpenAsync(token => ReadVerifiedAsync(entry, limits, token), limits, limits.AnimationPixels, viewport, cancellationToken);
    }

    // Booru display variants have already been fetched through the bounded preview/sample port.
    internal static Task<GifFrameDecoder?> OpenPreviewAsync(byte[] bytes, int maximumPixels, PixelSize viewport,
        CancellationToken cancellationToken) =>
        OpenAsync(_ => Task.FromResult(bytes), DecoderLimits.Default, Math.Min(maximumPixels, MaximumPixels), viewport, cancellationToken);

    private static async Task<byte[]> ReadVerifiedAsync(GalleryEntry entry, DecoderLimits limits, CancellationToken token)
    {
        ValidateSourceLength(entry.Asset.Length, limits);
        await using Stream raw = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, token).ConfigureAwait(false);
        using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(raw);
        return await CopyVerifiedAsync(metered ?? raw, entry.Asset.Length, token).ConfigureAwait(false);
    }

    private static void ValidateSourceLength(long length, DecoderLimits limits)
    {
        if (length < 0 || length > limits.AnimationBytes)
            throw GalleryImageDecoder.LimitError("gallery.animation.fileLimit", limits.AnimationMiB);
    }

    private static async Task<byte[]> CopyVerifiedAsync(Stream source, long length, CancellationToken token)
    {
        byte[] bytes = new byte[checked((int)length)];
        await source.ReadExactlyAsync(bytes.AsMemory(), token).ConfigureAwait(false);
        byte[] extra = new byte[1];
        if (await source.ReadAsync(extra.AsMemory(), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Verified media length changed while copying the animation source.");
        return bytes;
    }

    private static Task<GifFrameDecoder?> OpenAsync(Func<CancellationToken, Task<byte[]>> read, DecoderLimits limits, long maximumPixels,
        PixelSize? viewport, CancellationToken cancellationToken, SKEncodedImageFormat? expectedAnimation = null,
        bool allowStillFallback = false) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GlobalGifGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[] bytes = await read(cancellationToken).ConfigureAwait(false);
            return OpenCore(bytes, limits, maximumPixels, viewport, expectedAnimation, cancellationToken, allowStillFallback);
        }
        finally { GlobalGifGate.Release(); }
    }, CancellationToken.None); // The worker owns cleanup once scheduled.

    private static GifFrameDecoder? OpenCore(byte[] bytes, DecoderLimits limits, long maximumPixels, PixelSize? viewport,
        SKEncodedImageFormat? expectedAnimation, CancellationToken cancellationToken, bool allowStillFallback)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSourceLength(bytes.LongLength, limits);
        if (expectedAnimation == SKEncodedImageFormat.Png)
        {
            ApngAnimation? apng = null;
            SKBitmap? apngCanvas = null;
            try
            {
                try { apng = ApngAnimation.Parse(bytes, cancellationToken, limits); }
                catch (ApngFrameDataException) when (allowStillFallback) { return null; }
                if (apng == null) return null;
                cancellationToken.ThrowIfCancellationRequested();
                apngCanvas = new(new SKImageInfo(apng.Width, apng.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (apngCanvas.GetPixels() == IntPtr.Zero) throw new InvalidDataException("Animation canvas allocation failed.");
                GifFrameDecoder decoder = new(apng, apngCanvas);
                apngCanvas = null;
                apng = null;
                return decoder;
            }
            finally
            {
                try { apngCanvas?.Dispose(); }
                finally { apng?.Dispose(); }
            }
        }
        bool webp = HasWebpHeader(bytes);
        if (!webp && !HasGifHeader(bytes)) return null;
        SKEncodedImageFormat format = webp ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Gif;
        if (expectedAnimation is { } expected && expected != format) return null;
        if (webp) ValidateWebpLength(bytes, bytes.LongLength);

        MemoryStream? encoded = null;
        SKManagedStream? managed = null;
        SKCodec? codec = null;
        SKBitmap? canvas = null;
        SKBitmap? preview = null;
        bool releasing = false;
        try
        {
            try
            {
                encoded = new MemoryStream(bytes, writable: false);
                managed = new SKManagedStream(encoded, disposeManagedStream: false);
                codec = SKCodec.Create(managed) ?? throw new InvalidDataException("Unsupported or damaged animation.");
                if (codec.EncodedFormat != format) throw new InvalidDataException("Animation header/codec format mismatch.");
                int count = Math.Max(1, codec.FrameCount); // Skia may report zero for a single-frame image.
                if (count == 1 && webp) return null;
                SKImageInfo source = codec.Info;
                // The gallery can display the first frame of an animation outside the playback budget.
                if (allowStillFallback && count > 1 && source.Width > 0 && source.Height > 0
                    && ExceedsPlaybackLimits((long)source.Width * source.Height, count, limits))
                {
                    LogStillFallback((long)source.Width * source.Height, limits);
                    return null;
                }
                ValidateLimits(bytes.LongLength, source.Width, source.Height, count, limits);
                if ((long)source.Width * source.Height > maximumPixels)
                    throw new InvalidDataException("Animation canvas exceeds the preview pixel limit.");
                if (count == 1 && expectedAnimation.HasValue) return null;
                SKCodecFrameInfo[] frames = codec.FrameInfo;
                if (frames.Length == 0 && count == 1)
                    frames = [new SKCodecFrameInfo { Duration = 100, RequiredFrame = -1,
                        DisposalMethod = SKCodecAnimationDisposalMethod.Keep, FullyRecieved = true }];
                if (frames.Length != count) throw new InvalidDataException("Animation frame metadata is incomplete.");
                for (int index = 0; index < frames.Length; index++)
                    if (!frames[index].FullyRecieved || frames[index].RequiredFrame < -1 || frames[index].RequiredFrame >= index)
                        throw new InvalidDataException("Animation contains incomplete or invalid frame dependencies.");
                int repetitions = count == 1 ? 0 : codec.RepetitionCount;
                if (repetitions < -1) throw new InvalidDataException("Animation repetition metadata is invalid.");
                cancellationToken.ThrowIfCancellationRequested();
                GalleryImageInfo info = new(source.Width, source.Height, webp ? "WEBP" : "GIF", StillFrame: false);
                canvas = new(new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (canvas.GetPixels() == IntPtr.Zero) throw new InvalidDataException("Animation canvas allocation failed.");
                if (viewport is { } box)
                {
                    PixelSize size = GalleryFitTarget.Calculate(info, new(box.Width, box.Height));
                    if (size.Width != canvas.Width || size.Height != canvas.Height)
                    {
                        preview = new(new SKImageInfo(size.Width, size.Height, canvas.ColorType, canvas.AlphaType));
                        if (preview.GetPixels() == IntPtr.Zero) throw new InvalidDataException("Animation preview allocation failed.");
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                GifFrameDecoder decoder = new(encoded, managed, codec, canvas, preview, info, frames, repetitions);
                preview = null;
                canvas = null;
                codec = null;
                managed = null;
                encoded = null;
                return decoder;
            }
            finally
            {
                releasing = true;
                preview?.Dispose();
                canvas?.Dispose();
                codec?.Dispose();
                managed?.Dispose();
                encoded?.Dispose();
                releasing = false;
            }
        }
        catch (Exception cleanup) when (releasing)
        {
            // Retain the stream owners if disposal of their codec failed.
            throw new GifRetirementException(new object?[] { preview, canvas, codec, managed, encoded }, cleanup);
        }
    }

    internal Task<GifDecodedFrame> DecodeAsync(int index, CancellationToken cancellationToken) =>
        DecodeOwnedAsync(index, BeginDecode(index, cancellationToken));

    private async Task<GifDecodedFrame> DecodeOwnedAsync(int index, CancellationTokenSource linked)
    {
        try
        {
            using (linked)
            {
                return await Task.Run(async () =>
                {
                    await _operations.WaitAsync(linked.Token).ConfigureAwait(false);
                    try
                    {
                        await GlobalGifGate.WaitAsync(linked.Token).ConfigureAwait(false);
                        try
                        {
                            linked.Token.ThrowIfCancellationRequested();
                            return DecodeCore(index, linked.Token);
                        }
                        finally { GlobalGifGate.Release(); }
                    }
                    finally { _operations.Release(); }
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally { EndDecode(); }
    }

    private CancellationTokenSource BeginDecode(int index, CancellationToken cancellationToken)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if ((uint)index >= (uint)FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
            CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            _pending++;
            return linked;
        }
    }

    private void EndDecode()
    {
        lock (_state)
        {
            _pending--;
            if (_closed && _pending == 0) _drained.TrySetResult();
        }
    }

    private GifDecodedFrame DecodeCore(int index, CancellationToken token)
    {
        SKBitmap canvas = _canvas!;
        byte[]? pixels = null;
        try
        {
            if (_apng is { } apng)
            {
                BeforeNativeDecode?.Invoke();
                apng.Render(index, canvas, token);
            }
            else
            {
                SKCodecFrameInfo[] frames = _frames!;
                int required = frames[index].RequiredFrame;
                // Skia XML: any non-RestorePrevious frame in [RequiredFrame, index) is usable.
                // Otherwise PriorFrame=-1 asks the codec to composite all required dependencies.
                int prior = required >= 0 && _lastFrame >= required && _lastFrame < index
                    && frames[_lastFrame].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious ? _lastFrame : -1;
                if (prior == -1 || index == 0 || required == -1) canvas.Erase(SKColors.Transparent);
                var options = new SKCodecOptions(index, prior) { ZeroInitialized = SKZeroInitialized.Yes };
                BeforeNativeDecode?.Invoke();
                SKCodecResult decoded = _codec!.GetPixels(_output, canvas.GetPixels(), canvas.RowBytes, options);
                if (decoded != SKCodecResult.Success)
                    throw new InvalidDataException("Animation frame decode failed: " + decoded + ".");
                _lastFrame = index;
            }
            token.ThrowIfCancellationRequested();
            SKBitmap output = canvas;
            if (_preview is { } preview)
            {
                if (!canvas.ScalePixels(preview, new SKSamplingOptions(SKFilterMode.Linear)))
                    throw new InvalidDataException("Animation preview scaling failed.");
                output = preview;
            }
            int length = checked(output.RowBytes * output.Height);
            pixels = TakeBuffer(length);
            Marshal.Copy(output.GetPixels(), pixels, 0, length);
            token.ThrowIfCancellationRequested();
            GifDecodedFrame frame = new(pixels, output.Width, output.Height, output.RowBytes, index, DurationsMs[index], Recycle);
            pixels = null;
            return frame;
        }
        catch
        {
            _lastFrame = -1; // Never reuse a failed/canceled/partially overwritten canvas.
            _apng?.Reset();
            throw;
        }
        finally { if (pixels != null) ArrayPool<byte>.Shared.Return(pixels, clearArray: true); }
    }

    // P-087: a player alternates between two frames (the one shown and the one decoded next), so one spare buffer avoids a rent
    // and a full clear per frame. A buffer of another size, or one arriving after close, goes back to the shared pool as before.
    private byte[] TakeBuffer(int length)
    {
        byte[]? spare;
        lock (_state) { spare = _spare; _spare = null; }
        if (spare != null && spare.Length >= length) return spare;
        if (spare != null) ArrayPool<byte>.Shared.Return(spare, clearArray: true);
        return ArrayPool<byte>.Shared.Rent(length);
    }

    private void Recycle(byte[] pixels)
    {
        bool kept = false;
        lock (_state)
        {
            if (!_closed && _spare == null)
            {
                _spare = pixels;
                kept = true;
            }
        }
        if (!kept) ArrayPool<byte>.Shared.Return(pixels, clearArray: true);
    }

    /// <summary>Whether a recycled frame buffer is held (tests).</summary>
    internal bool HasSpareBuffer { get { lock (_state) return _spare != null; } }

    public ValueTask DisposeAsync()
    {
        lock (_state)
        {
            if (_retirement == null)
            {
                _closed = true;
                if (_pending == 0) _drained.TrySetResult();
                _retirement = RetireAsync();
            }
            return new(_retirement);
        }
    }

    private async Task RetireAsync()
    {
        try
        {
            try
            {
                _shutdown.Cancel(); // Wake waiters while the native operation still owns the canvas.
                await _drained.Task.ConfigureAwait(false);
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                await GlobalGifGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    _apng?.Dispose(); _apng = null;
                    byte[]? spare;
                    lock (_state) { spare = _spare; _spare = null; }
                    if (spare != null) ArrayPool<byte>.Shared.Return(spare, clearArray: true);
                    _preview?.Dispose(); _preview = null;
                    _canvas?.Dispose(); _canvas = null;
                    _codec?.Dispose(); _codec = null;
                    _managed?.Dispose(); _managed = null;
                    _encoded?.Dispose(); _encoded = null;
                }
                finally { GlobalGifGate.Release(); }
            }
            finally { _operations.Dispose(); _shutdown.Dispose(); }
        }
        catch (Exception error) { throw new GifRetirementException(this, error); }
    }

}
