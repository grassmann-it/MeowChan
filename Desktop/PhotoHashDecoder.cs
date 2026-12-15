using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.Desktop;

internal readonly record struct PhotoHashDecodeResult(ulong? Hash, string? SkipReason);

internal static class PhotoHashDecoder
{
    private static readonly PixelSize Target = new(PerceptualHash.Side, PerceptualHash.Side);

    internal static async Task<ulong?> DecodeAsync(BudgetedMediaReadStream source, long maxPixels, long maxBytes,
        Func<long, CancellationToken, Task<IDisposable>> acquire, CancellationToken token,
        Func<CancellationToken, Task>? afterPixelAdmission = null, bool foreground = false) =>
        (await DecodeWithReasonAsync(source, maxPixels, maxBytes, acquire, token, afterPixelAdmission, foreground)
            .ConfigureAwait(false)).Hash;

    internal static async Task<PhotoHashDecodeResult> DecodeWithReasonAsync(BudgetedMediaReadStream source, long maxPixels, long maxBytes,
        Func<long, CancellationToken, Task<IDisposable>> acquire, CancellationToken token,
        Func<CancellationToken, Task>? afterPixelAdmission = null, bool foreground = false)
    {
        if (ApngAnimation.HasAnimationControl(source, token, includeSingleFrame: true))
            return new(null, "apng");
        source.CheckRead();
        SKCodec? codec = null;
        try
        {
            try
            {
                codec = ImageOrientation.CreateCodec(source, token);
                source.CheckRead();
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or FormatException or OverflowException or OutOfMemoryException or InvalidDataException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                source.CheckRead();
                return new(null, $"codec-error({error.GetType().Name})");
            }
            if (codec == null) return new(null, "unsupported-codec");
            if (codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return new(null, "invalid-dimensions");
            if (codec.EncodedFormat == SKEncodedImageFormat.Gif)
                return new(null, "gif");
            long pixels = (long)codec.Info.Width * codec.Info.Height;
            if (pixels > maxPixels)
                return new(null, string.Create(CultureInfo.InvariantCulture,
                    $"megapixels-limit({codec.Info.Width}x{codec.Info.Height}>{maxPixels / 1_000_000.0:0.##}MP)"));

            SKSizeI supported = codec.GetScaledDimensions(Math.Min((float)Target.Width / codec.Info.Width, (float)Target.Height / codec.Info.Height));
            if (supported.Width <= 0 || supported.Height <= 0)
                return new(null, "invalid-scaled-dimensions");
            // Count the sampled source and both small output/orientation buffers before
            // allocating pixels. Decode uses the exact same native sampling dimensions.
            long bytes = ((long)supported.Width * supported.Height + 2L * Target.Width * Target.Height) * 4;
            if (bytes > maxBytes)
                return new(null, string.Create(CultureInfo.InvariantCulture,
                    $"decode-buffer-limit({bytes}>{maxBytes})"));
            using IDisposable admission = await acquire(bytes, token).ConfigureAwait(false);
            using IDisposable shared = await PixelDecodeAdmission.Shared.AcquireAsync(bytes, token, foreground).ConfigureAwait(false);
            if (afterPixelAdmission != null) await afterPixelAdmission(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            int frames;
            try
            {
                frames = codec.FrameCount;
                source.CheckRead();
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or FormatException or OverflowException or OutOfMemoryException or InvalidDataException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                source.CheckRead();
                return new(null, $"frame-count-error({error.GetType().Name})");
            }
            if (frames > 1)
                return new(null, string.Create(CultureInfo.InvariantCulture,
                    $"animated({codec.EncodedFormat},{frames}f)"));
            ulong? hash;
            try
            {
                hash = Decode(codec, supported, token);
                source.CheckRead();
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or FormatException or OverflowException or OutOfMemoryException or InvalidDataException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                source.CheckRead();
                return new(null, $"decode-error({error.GetType().Name})");
            }
            token.ThrowIfCancellationRequested();
            return hash is { } value
                ? new(value, null)
                : new(null, string.Create(CultureInfo.InvariantCulture,
                    $"decode-failed({codec.EncodedFormat},{codec.Info.Width}x{codec.Info.Height})"));
        }
        finally
        {
            codec?.Dispose();
        }
    }

    private static ulong? Decode(SKCodec codec, SKSizeI supported, CancellationToken token)
    {
        SKImageInfo info = new(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap decoded = new(info);
        if (decoded.GetPixels() == IntPtr.Zero || codec.GetPixels(info, decoded.GetPixels()) != SKCodecResult.Success) return null;
        FlattenOnWhite(decoded, token);
        if (decoded.Width == Target.Width && decoded.Height == Target.Height) return HashUpright(decoded, codec.EncodedOrigin);
        using SKBitmap? scaled = decoded.Resize(new SKImageInfo(Target.Width, Target.Height, info.ColorType, info.AlphaType),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (scaled == null) return null;
        decoded.Dispose();
        return HashUpright(scaled, codec.EncodedOrigin);
    }

    private static void FlattenOnWhite(SKBitmap bitmap, CancellationToken token)
    {
        Span<byte> pixels = bitmap.GetPixelSpan();
        for (int y = 0; y < bitmap.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            Span<byte> row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (int i = 0; i < row.Length; i += 4)
            {
                int white = 255 - row[i + 3];
                if (white == 0) continue;
                row[i] = (byte)Math.Min(255, white + row[i]);
                row[i + 1] = (byte)Math.Min(255, white + row[i + 1]);
                row[i + 2] = (byte)Math.Min(255, white + row[i + 2]);
                row[i + 3] = 255;
            }
        }
    }

    private static ulong HashUpright(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        // A square output exchanges the two axes without changing the scaled size. Do the
        // EXIF move on those pixels, not in another source-sized buffer.
        using SKBitmap? upright = ImageOrientation.NeedsTransform(origin) ? ImageOrientation.Apply(bitmap, origin) : null;
        SKBitmap shown = upright ?? bitmap;
        ReadOnlySpan<byte> pixels = shown.GetPixelSpan();
        Span<byte> luma = stackalloc byte[PerceptualHash.Side * PerceptualHash.Side];
        for (int y = 0; y < PerceptualHash.Side; y++)
            for (int x = 0; x < PerceptualHash.Side; x++)
            {
                int i = y * shown.RowBytes + x * 4;
                // Integer BT.601 luma, nearest byte.
                luma[y * PerceptualHash.Side + x] = (byte)((29 * pixels[i] + 150 * pixels[i + 1] + 77 * pixels[i + 2] + 128) / 256);
            }
        return PerceptualHash.Compute(luma);
    }
}
