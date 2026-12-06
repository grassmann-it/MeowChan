using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.Desktop;

internal static class PhotoHashDecoder
{
    private static readonly PixelSize Target = new(PerceptualHash.Side, PerceptualHash.Side);

    internal static async Task<ulong?> DecodeAsync(BudgetedMediaReadStream source, long maxPixels, long maxBytes,
        Func<long, CancellationToken, Task<IDisposable>> acquire, CancellationToken token,
        Func<CancellationToken, Task>? afterPixelAdmission = null, bool foreground = false)
    {
        if (ApngAnimation.HasAnimationControl(source, token, includeSingleFrame: true)) return null;
        source.CheckRead();
        using SKManagedStream managed = new(source, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        source.CheckRead();
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0
            || (long)codec.Info.Width * codec.Info.Height > maxPixels || codec.EncodedFormat == SKEncodedImageFormat.Gif)
            return null;

        SKSizeI supported = codec.GetScaledDimensions(Math.Min((float)Target.Width / codec.Info.Width, (float)Target.Height / codec.Info.Height));
        if (supported.Width <= 0 || supported.Height <= 0) return null;
        // Count the sampled source and both small output/orientation buffers before
        // allocating pixels. Decode uses the exact same native sampling dimensions.
        long bytes = ((long)supported.Width * supported.Height + 2L * Target.Width * Target.Height) * 4;
        if (bytes > maxBytes) return null;
        using IDisposable admission = await acquire(bytes, token).ConfigureAwait(false);
        using IDisposable shared = await PixelDecodeAdmission.Shared.AcquireAsync(bytes, token, foreground).ConfigureAwait(false);
        if (afterPixelAdmission != null) await afterPixelAdmission(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        int frames = codec.FrameCount;
        source.CheckRead();
        if (frames > 1) return null;
        ulong? hash = Decode(codec, supported, token);
        source.CheckRead();
        token.ThrowIfCancellationRequested();
        return hash;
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
