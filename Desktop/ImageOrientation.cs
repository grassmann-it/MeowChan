using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.Desktop;

/// <summary>
/// The one place where the encoded orientation of a still image (JPEG/WebP/PNG EXIF Orientation, 1-8) is applied. Avalonia's own
/// decoders (<c>new Bitmap(stream)</c>, <c>Bitmap.DecodeToWidth</c>) and the gallery's Skia path keep the stored pixel order, so a
/// phone photo taken upright arrives sideways. Every local image decode (gallery original and fit, archive/media/sidebar/filmstrip
/// thumbnails, reader attachments, Booru previews) goes through this class and so shows and measures the image as it is meant to be
/// seen. The orientation is read by Skia's codec from the image header it opens anyway (the EXIF segment sits before the pixel data,
/// the codec stops at the first scan, malformed EXIF yields <see cref="SKEncodedOrigin.TopLeft"/>): no second read of the file and no
/// parser of our own. An unrotated image takes the exact path it always took.
/// </summary>
internal static class ImageOrientation
{
    /// <summary>Whether the origin rotates by a quarter turn, so the displayed width is the stored height (EXIF 5-8).</summary>
    internal static bool SwapsAxes(SKEncodedOrigin origin) =>
        origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>Whether pixels have to move at all: only the eight defined origins other than "upright" do.</summary>
    internal static bool NeedsTransform(SKEncodedOrigin origin) => origin is >= SKEncodedOrigin.TopRight and <= SKEncodedOrigin.LeftBottom;

    /// <summary>The size the image is shown at: the stored size, width and height exchanged for a quarter turn.</summary>
    internal static PixelSize DisplaySize(SKCodec codec) => DisplaySize(codec.Info.Width, codec.Info.Height, codec.EncodedOrigin);

    internal static PixelSize DisplaySize(int storedWidth, int storedHeight, SKEncodedOrigin origin) =>
        SwapsAxes(origin) ? new PixelSize(storedHeight, storedWidth) : new PixelSize(storedWidth, storedHeight);

    /// <summary>
    /// The orientation filter's name for a shown size: "square", "landscape" or "portrait"; "unknown" for an empty size. Takes the
    /// shown size, so a quarter-turn EXIF origin (5-8) exchanges the two shapes and a half turn (3) keeps them.
    /// </summary>
    internal static string Classify(PixelSize shown) =>
        shown.Width <= 0 || shown.Height <= 0 ? "unknown" : shown.Width == shown.Height ? "square" : shown.Width > shown.Height ? "landscape" : "portrait";

    // Keep the original ceiling for other callers. The gallery can opt into a separately bounded limit (at most 480 MB per
    // 32-bit pixel buffer); all stride/index arithmetic still fits in a signed Int32.
    internal const long MaximumPixels = Config.GalleryImageMegapixelsDefault * 1_000_000L;

    /// <summary>
    /// <paramref name="source"/> shown upright. The very instance when nothing has to move; otherwise a new bitmap that the caller
    /// disposes (the caller also keeps disposing <paramref name="source"/>). Decode paths instead write straight into their final buffer.
    /// </summary>
    internal static SKBitmap Apply(SKBitmap source, SKEncodedOrigin origin)
    {
        if (!NeedsTransform(origin)) return source;
        ValidateSize(new PixelSize(source.Width, source.Height));
        if (source.BytesPerPixel != 4) throw new ArgumentException("Orientation is applied to 32-bit pixels only.", nameof(source));
        PixelSize shown = DisplaySize(source.Width, source.Height, origin);
        SKBitmap target = new(new SKImageInfo(shown.Width, shown.Height, source.ColorType, source.AlphaType));
        try { Apply(source, target, origin); return target; }
        catch { target.Dispose(); throw; }
    }

    /// <summary>Move the pixels into an already allocated, distinct destination, respecting both row strides. No pixel allocation.</summary>
    internal static void Apply(SKBitmap source, SKBitmap target, SKEncodedOrigin origin, long maximumPixels = MaximumPixels)
    {
        ValidateSize(new PixelSize(source.Width, source.Height), maximumPixels);
        if (source.BytesPerPixel != 4 || target.BytesPerPixel != 4 || source.ColorType != target.ColorType || source.AlphaType != target.AlphaType)
            throw new ArgumentException("Orientation requires matching 32-bit pixel formats.");
        if (new PixelSize(target.Width, target.Height) != DisplaySize(source.Width, source.Height, origin))
            throw new ArgumentException("Orientation destination has the wrong dimensions.", nameof(target));
        if (source.GetPixels() == IntPtr.Zero || target.GetPixels() == IntPtr.Zero || source.GetPixels() == target.GetPixels())
            throw new ArgumentException("Orientation requires distinct, allocated pixel buffers.");
        if (source.RowBytes % 4 != 0 || target.RowBytes % 4 != 0 ||
            (long)source.RowBytes * source.Height > int.MaxValue || (long)target.RowBytes * target.Height > int.MaxValue)
            throw new ArgumentException("Orientation requires addressable, 32-bit-aligned row strides.");
        Span<uint> from = MemoryMarshal.Cast<byte, uint>(source.GetPixelSpan());
        Span<uint> to = MemoryMarshal.Cast<byte, uint>(target.GetPixelSpan());
        int w = source.Width, h = source.Height;
        int fromStride = source.RowBytes / 4, toStride = target.RowBytes / 4;
        (int origin0, int xStep, int yStep) = DestinationOffsets(w, h, toStride, origin);
        for (int y = 0; y < h; y++)
            CopyRow(from.Slice(y * fromStride, w), to, origin0 + y * yStep, xStep);
    }

    private static void CopyRow(ReadOnlySpan<uint> row, Span<uint> target, int at, int step)
    {
        for (int x = 0; x < row.Length; x++, at += step) target[at] = row[x];
    }

    private static (int Origin, int XStep, int YStep) DestinationOffsets(int w, int h, int stride, SKEncodedOrigin origin)
    {
        // Destination (dx, dy) = (dx0 + dxx * x + dxy * y, dy0 + dyx * x + dyy * y) for the stored pixel (x, y).
        (int dx0, int dxx, int dxy, int dy0, int dyx, int dyy) = origin switch
        {
            SKEncodedOrigin.TopRight => (w - 1, -1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => (w - 1, -1, 0, h - 1, 0, -1),
            SKEncodedOrigin.BottomLeft => (0, 1, 0, h - 1, 0, -1),
            SKEncodedOrigin.LeftTop => (0, 0, 1, 0, 1, 0),
            SKEncodedOrigin.RightTop => (h - 1, 0, -1, 0, 1, 0),
            SKEncodedOrigin.RightBottom => (h - 1, 0, -1, w - 1, -1, 0),
            SKEncodedOrigin.LeftBottom => (0, 0, 1, w - 1, -1, 0),
            _ => (0, 1, 0, 0, 0, 1),
        };
        return (dy0 * stride + dx0, dyx * stride + dxx, dyy * stride + dxy);
    }

    /// <summary>
    /// Write straight into Avalonia's final pixel buffer. The SKBitmap view borrows the locked framebuffer: InstallPixels allocates
    /// no pixels and does not own/free them. Dispose the view and lock before publishing the Bitmap; dispose the Bitmap on failure.
    /// The whole-buffer fallback needs only decoded + displayed, not decoded + rotated + Avalonia's copied display buffer.
    /// </summary>
    internal static Bitmap CopyUpright(SKBitmap source, SKEncodedOrigin origin, long maximumPixels = MaximumPixels)
    {
        if (!NeedsTransform(origin)) return CopyPixels(source);
        return FillDisplayBuffer(DisplaySize(source.Width, source.Height, origin), target =>
        {
            Apply(source, target, origin, maximumPixels);
            return true;
        }, maximumPixels) ?? throw Unsupported();
    }

    // JPEG originals can be oriented one scanline at a time. No full stored-order bitmap is needed, even at 100% zoom.
    // Other codecs, unsupported scanline modes and incomplete input take the bounded whole-buffer fallback exactly once.
    internal static Bitmap? TryDecodeScanlines(SKCodec codec, long maximumPixels = MaximumPixels)
    {
        ValidateSize(new PixelSize(codec.Info.Width, codec.Info.Height), maximumPixels);
        if (codec.EncodedFormat != SKEncodedImageFormat.Jpeg) return null;
        SKImageInfo info = new(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.StartScanlineDecode(info) != SKCodecResult.Success ||
            codec.ScanlineOrder is not (SKCodecScanlineOrder.TopDown or SKCodecScanlineOrder.BottomUp)) return null;
        return FillDisplayBuffer(DisplaySize(codec), target =>
        {
            using SKBitmap row = new(info.Width, 1, info.ColorType, info.AlphaType);
            if (row.GetPixels() == IntPtr.Zero) throw Unsupported();
            Span<uint> from = MemoryMarshal.Cast<byte, uint>(row.GetPixelSpan()).Slice(0, info.Width);
            Span<uint> to = MemoryMarshal.Cast<byte, uint>(target.GetPixelSpan());
            (int origin0, int xStep, int yStep) = DestinationOffsets(info.Width, info.Height, target.RowBytes / 4, codec.EncodedOrigin);
            for (int y = 0; y < info.Height; y++)
            {
                int outputY = codec.GetOutputScanline(y);
                if ((uint)outputY >= (uint)info.Height) throw Unsupported();
                if (codec.GetScanlines(row.GetPixels(), 1, row.RowBytes) != 1) return false;
                CopyRow(from, to, origin0 + outputY * yStep, xStep);
            }
            return true;
        }, maximumPixels);
    }

    private static Bitmap? FillDisplayBuffer(PixelSize shown, Func<SKBitmap, bool> fill, long maximumPixels)
    {
        ValidateSize(shown, maximumPixels);
        WriteableBitmap bitmap = new(shown, new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Premul);
        try
        {
            bool complete;
            {
                using ILockedFramebuffer framebuffer = bitmap.Lock();
                using SKBitmap target = new();
                if (!target.InstallPixels(new SKImageInfo(shown.Width, shown.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    framebuffer.Address, framebuffer.RowBytes)) throw Unsupported();
                if (target.RowBytes % 4 != 0 || (long)target.RowBytes * target.Height > int.MaxValue) throw Unsupported();
                complete = fill(target);
            }
            if (complete) return bitmap;
            bitmap.Dispose();
            return null;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private static void ValidateSize(PixelSize size, long maximumPixels = MaximumPixels)
    {
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > maximumPixels)
            throw PixelLimit();
    }

    private static InvalidDataException PixelLimit() => new(Localization.Texts.T("gallery.image.error.pixelLimit"));

    /// <summary>
    /// The still image of <paramref name="stream"/> at its stored size, upright. Rotated images and WebP reuse the opened Skia
    /// codec. JPEG can decode one stored scanline at a time into the final display buffer.
    /// </summary>
    internal static Bitmap DecodeOriginal(Stream stream, long maximumPixels = MaximumPixels)
    {
        stream.Position = 0;
        using SKCodec codec = OpenCodec(stream);
        return DecodeOriginal(stream, codec, maximumPixels);
    }

    internal static Bitmap DecodeOriginal(Stream stream, SKCodec codec, long maximumPixels)
    {
        SKEncodedOrigin origin = codec.EncodedOrigin;
        if (!NeedsTransform(origin) && codec.EncodedFormat != SKEncodedImageFormat.Webp)
        {
            stream.Position = 0;
            return new Bitmap(stream);
        }
        ValidateSize(new PixelSize(codec.Info.Width, codec.Info.Height), maximumPixels);
        Bitmap? scanlines = TryDecodeScanlines(codec, maximumPixels);
        if (scanlines != null) return scanlines;
        using SKBitmap decoded = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            ?? throw Unsupported();
        return CopyUpright(decoded, origin, maximumPixels);
    }

    /// <summary>A still image decoded to <paramref name="displayWidth"/> pixels wide as shown (<c>Bitmap.DecodeToWidth</c> for upright files).</summary>
    internal static Bitmap DecodeToWidth(Stream stream, int displayWidth)
    {
        displayWidth = Math.Max(1, displayWidth);
        stream.Position = 0;
        using SKCodec codec = OpenCodec(stream);
        if (NeedsTransform(codec.EncodedOrigin) || codec.EncodedFormat == SKEncodedImageFormat.Webp)
            return DecodeToWidth(codec, displayWidth);
        stream.Position = 0;
        return Bitmap.DecodeToWidth(stream, displayWidth);
    }

    /// <summary>
    /// P-063: like <see cref="DecodeToWidth(Stream, int)"/> on a codec the caller already opened (and inspected) for this decode, so
    /// probe, orientation and pixels share one codec instead of three. The codec picks its native sampling step (JPEG 1/2, 1/4, 1/8)
    /// before the exact resize; the orientation comes from the same header.
    /// </summary>
    internal static Bitmap DecodeToWidth(SKCodec codec, int displayWidth) => DecodeScaled(codec, DisplayTargetForWidth(codec, displayWidth));

    /// <summary>The displayed target of <see cref="DecodeToWidth(SKCodec, int)"/>: the width given, the height in proportion.</summary>
    internal static PixelSize DisplayTargetForWidth(SKCodec codec, int displayWidth)
    {
        displayWidth = Math.Max(1, displayWidth);
        PixelSize shown = DisplaySize(codec);
        if (shown.Width <= 0 || shown.Height <= 0) throw PixelLimit();
        double height = Math.Max(1, Math.Round((double)displayWidth * shown.Height / shown.Width));
        if (height > int.MaxValue || displayWidth * height > MaximumPixels) throw PixelLimit();
        return new PixelSize(displayWidth, (int)height);
    }

    /// <summary>
    /// Native pixel bytes a <see cref="DecodeScaled"/> to <paramref name="displayTarget"/> holds at its peak: the codec's natively scaled
    /// buffer (source-sized for codecs without native scaling, such as PNG) plus the resized and the published buffer. Used to admit
    /// decodes by memory (<see cref="PixelDecodeAdmission"/>); no pixels are decoded.
    /// </summary>
    internal static long EstimateScaledDecodeBytes(SKCodec codec, PixelSize displayTarget)
    {
        PixelSize target = SwapsAxes(codec.EncodedOrigin) ? new PixelSize(displayTarget.Height, displayTarget.Width) : displayTarget;
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0 || target.Width <= 0 || target.Height <= 0) return 0;
        SKSizeI supported = codec.GetScaledDimensions(Math.Min((float)target.Width / codec.Info.Width,
            (float)target.Height / codec.Info.Height));
        long decoded = Math.Max(0L, (long)supported.Width * supported.Height) * 4;
        long final = (long)target.Width * target.Height * 4;
        return decoded + 2 * final;
    }

    /// <summary>
    /// <paramref name="codec"/> decoded to exactly <paramref name="displayTarget"/> as shown. The codec scales natively where it can;
    /// the rest is a resize of the stored pixels, which are moved last so the move touches the smaller image.
    /// </summary>
    internal static Bitmap DecodeScaled(SKCodec codec, PixelSize displayTarget, long maximumPixels = MaximumPixels)
    {
        ValidateSize(new PixelSize(codec.Info.Width, codec.Info.Height), maximumPixels);
        ValidateSize(displayTarget, maximumPixels);
        SKEncodedOrigin origin = codec.EncodedOrigin;
        PixelSize target = SwapsAxes(origin) ? new PixelSize(displayTarget.Height, displayTarget.Width) : displayTarget;
        SKSizeI supported = codec.GetScaledDimensions(Math.Min((float)target.Width / codec.Info.Width,
            (float)target.Height / codec.Info.Height));
        ValidateSize(new PixelSize(supported.Width, supported.Height), maximumPixels);
        using SKBitmap decoded = SKBitmap.Decode(codec,
            new SKImageInfo(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul)) ?? throw Unsupported();
        if (decoded.Width == target.Width && decoded.Height == target.Height)
            return CopyUpright(decoded, origin, maximumPixels);
        using SKBitmap scaled = decoded.Resize(new SKImageInfo(target.Width, target.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell)) ?? throw Unsupported();
        // The source-sized codec buffer is no longer needed when the final buffer is allocated (not every codec scales natively).
        decoded.Dispose();
        return CopyUpright(scaled, origin, maximumPixels);
    }

    /// <summary>The encoded origin of an image (upright when the format has none, the data is not an image or the EXIF is malformed).</summary>
    internal static SKEncodedOrigin ReadOrigin(Stream stream)
    {
        stream.Position = 0;
        using SKCodec? codec = CreateCodec(stream);
        return codec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft;
    }

    /// <summary>
    /// What the header of <paramref name="bytes"/> says about the image's shape: stored size and EXIF origin of a still image,
    /// <see cref="ImageHeaderShape.Animation"/> for an animated one (APNG, GIF, several frames), <see cref="ImageHeaderShape.Unreadable"/>
    /// when no codec recognizes it. Reads at most <see cref="ReaderPreviewReservation.HeaderReadCeilingBytes"/>, decodes no pixels.
    /// </summary>
    internal static ImageHeaderShape ReadShape(Stream bytes, CancellationToken token) => ReadShape(bytes, token, out _);

    internal static ImageHeaderShape ReadShape(Stream bytes, CancellationToken token, out long bytesRead)
    {
        bytesRead = 0;
        using ReaderPreviewHeaderProbe.HeaderWindowStream header = new(bytes, ReaderPreviewReservation.HeaderReadCeilingBytes);
        // The APNG probe rewinds its eight signature bytes. Reuse that prefix rather than reading it twice
        // before the bounded WebP copy, so the total disk reads stay within the header ceiling.
        using BufferedStream input = new(header, 12);
        try
        {
            if (ApngAnimation.HasAnimationControl(input, token)) return ImageHeaderShape.Animation;
            token.ThrowIfCancellationRequested();
            using SKCodec? codec = CreateCodec(input, token);
            if (codec == null) return ImageHeaderShape.Unreadable;
            if (codec.EncodedFormat == SKEncodedImageFormat.Gif || codec.FrameCount > 1) return ImageHeaderShape.Animation;
            return new ImageHeaderShape(codec.Info.Width, codec.Info.Height, codec.EncodedOrigin, Animated: false, Readable: true);
        }
        finally { bytesRead = header.BytesRead; }
    }

    internal static SKCodec OpenCodec(Stream stream, CancellationToken token = default) =>
        CreateCodec(stream, token) ?? throw Unsupported();

    internal static SKCodec? CreateCodec(Stream stream, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!stream.CanSeek) return CreateStreamCodec(stream);

        long start = stream.Position;
        Span<byte> header = stackalloc byte[12];
        int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        token.ThrowIfCancellationRequested();
        if (read != header.Length || !GifFrameDecoder.HasWebpHeader(header))
        {
            stream.Position = start;
            return CreateStreamCodec(stream);
        }

        // Skia m119 dereferences a null SkData when its WebP stream copy gets a short read.
        // Fill one owned native buffer in managed code so cancellation and partial reads are handled here.
        long length = stream.Length - start;
        if (length < header.Length || length > int.MaxValue) return null;
        using SKData? data = SKData.Create(length);
        if (data == null) return null;
        Span<byte> bytes = data.Span;
        header.CopyTo(bytes);
        for (int offset = header.Length; offset < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            read = stream.Read(bytes.Slice(offset, Math.Min(64 * 1024, bytes.Length - offset)));
            if (read == 0)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
            offset += read;
        }
        token.ThrowIfCancellationRequested();
        return SKCodec.Create(data);
    }

    [SuppressMessage("Reliability", "CA2000", Justification = "SKCodec.Create takes ownership of the wrapper, including when native codec creation returns null. The caller owns the underlying stream.")]
    private static SKCodec? CreateStreamCodec(Stream stream) =>
        SKCodec.Create(new SKManagedStream(stream, disposeManagedStream: false));

    internal static Bitmap CopyPixels(SKBitmap bitmap) => new(PixelFormats.Bgra8888, AlphaFormat.Premul,
        bitmap.GetPixels(), new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), bitmap.RowBytes);

    private static InvalidDataException Unsupported() => new(Localization.Texts.T("gallery.image.error.unsupported"));
}

/// <summary>
/// The shape an image header declares: the stored size and the EXIF origin of a still image, or that the image is animated or
/// unreadable. The displayed axes follow <see cref="ImageOrientation.DisplaySize(int, int, SKEncodedOrigin)"/>: width and height
/// are exchanged for the quarter turns (EXIF 5-8).
/// </summary>
internal readonly record struct ImageHeaderShape(int StoredWidth, int StoredHeight, SKEncodedOrigin Origin, bool Animated, bool Readable)
{
    internal static ImageHeaderShape Unreadable => new(0, 0, SKEncodedOrigin.TopLeft, Animated: false, Readable: false);
    internal static ImageHeaderShape Animation => new(0, 0, SKEncodedOrigin.TopLeft, Animated: true, Readable: true);

    internal PixelSize DisplaySize => ImageOrientation.DisplaySize(StoredWidth, StoredHeight, Origin);

    /// <summary>The media filter's orientation value: landscape, portrait or square; "unknown" when unreadable; null when animated.</summary>
    internal string? Orientation => Animated ? null : Readable ? ImageOrientation.Classify(DisplaySize) : "unknown";
}

/// <summary>
/// Image header shapes of local files, kept for the session so that sorting or filtering by orientation again does not open the same
/// files again (P-059). An entry belongs to the file's path, the manifest's length and SHA-256 and the file identity
/// (<see cref="RegularProfileFile.TryGetIdentity(string)"/>: device, inode, size, modification and change time, or the Windows
/// equivalents). It is used only while all of them are unchanged, so an exchanged or rewritten file is read again and its new shape
/// replaces the old one. A shape is remembered only when the identity was readable, matched the expected length and was the same
/// before and after the header was read; a read that fails or is cancelled leaves nothing behind. Nothing is written to disk: a
/// new session (or an upgrade) simply reads the headers again. Thread-safe.
/// </summary>
internal sealed class ImageShapeMemo
{
    /// <summary>
    /// Technical memory guard like <c>VerifiedFileMemo</c>'s, not a product limit: an entry holds the path and digest strings the
    /// manifest view already holds plus a few numbers, so even a full memo stays in the low tens of MiB. Beyond this many files the
    /// oldest entries give way; larger libraries still work, their oldest headers are simply read again.
    /// </summary>
    internal const int DefaultCapacity = 65_536;

    private readonly object _gate = new();
    private readonly Dictionary<string, Stamp> _files = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly int _capacity;
    private readonly Func<string, RegularProfileFileIdentity?> _identity;
    private int _headerReads;

    private readonly record struct Stamp(RegularProfileFileIdentity Identity, long Length, string Sha256, ImageHeaderShape Shape);

    /// <param name="capacity">Most files remembered.</param>
    /// <param name="identity">Reads a file's identity; the real <see cref="RegularProfileFile.TryGetIdentity(string)"/> by default.</param>
    internal ImageShapeMemo(int capacity = DefaultCapacity, Func<string, RegularProfileFileIdentity?>? identity = null)
    {
        _capacity = Math.Max(1, capacity);
        _identity = identity ?? RegularProfileFile.TryGetIdentity;
    }

    internal int Count { get { lock (_gate) return _files.Count; } }

    /// <summary>Headers actually opened and read so far (the probe counter the tests assert on).</summary>
    internal int HeaderReads => Volatile.Read(ref _headerReads);

    /// <summary>
    /// The header shape of the file at <paramref name="path"/>, remembered when its identity, length and digest are unchanged, else read
    /// through <paramref name="open"/> (which verifies the bytes against <paramref name="length"/> and <paramref name="sha256"/>).
    /// </summary>
    internal async Task<ImageHeaderShape> GetOrReadAsync(string path, long length, string sha256,
        Func<CancellationToken, Task<Stream>> open, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(sha256);
        ArgumentNullException.ThrowIfNull(open);
        token.ThrowIfCancellationRequested();
        RegularProfileFileIdentity? before = _identity(path);
        if (TryGet(path, before, length, sha256, out ImageHeaderShape known)) return known;
        Interlocked.Increment(ref _headerReads);
        long bytesRead = 0;
        ImageHeaderShape shape;
        try
        {
            using Stream bytes = await open(token).ConfigureAwait(false);
            shape = ImageOrientation.ReadShape(bytes, token, out bytesRead);
        }
        finally
        {
            if (bytesRead > 0) IntegrityReadMeter.Add(bytesRead);
        }
        // A cancelled read may have seen a cut-off header; it is neither remembered nor reported.
        token.ThrowIfCancellationRequested();
        if (shape.Readable && before is { } stable && stable.Size == length && _identity(path) == stable)
            Remember(path, new Stamp(stable, length, sha256, shape));
        if (bytesRead > 0 && IntegrityReadMeter.ReadLimit is { } readLimit)
            await readLimit.ThrottleAsync((int)Math.Min(bytesRead, int.MaxValue), token).ConfigureAwait(false);
        return shape;
    }

    private bool TryGet(string path, RegularProfileFileIdentity? identity, long length, string sha256, out ImageHeaderShape shape)
    {
        shape = default;
        if (identity is not { } current) return false;
        lock (_gate)
        {
            if (!_files.TryGetValue(path, out Stamp stamp) || stamp.Identity != current || stamp.Length != length
                || !string.Equals(stamp.Sha256, sha256, StringComparison.OrdinalIgnoreCase)) return false;
            shape = stamp.Shape;
            return true;
        }
    }

    private void Remember(string path, Stamp stamp)
    {
        lock (_gate)
        {
            // A changed file overwrites its old entry in place, so the order queue holds every path at most once.
            if (!_files.ContainsKey(path)) _order.Enqueue(path);
            _files[path] = stamp;
            while (_files.Count > _capacity && _order.Count > 0) _files.Remove(_order.Dequeue());
        }
    }

    internal void Clear()
    {
        lock (_gate) { _files.Clear(); _order.Clear(); }
    }
}
