using System;
using System.IO;
using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace MeowChan.Desktop.Effects;

/// <summary>
/// FX-05 blurred-medium generator: downscales the source to at most 64 px on its longest side,
/// applies a clamped Skia Gaussian blur once, and outputs a tiny cached Avalonia Bitmap (~16 KiB max)
/// that the viewer draws upscaled in the letterbox behind the opaque medium.
/// </summary>
internal static class ViewerBlurredBackdropRenderer
{
    /// <summary>Longest edge of the cached blurred bitmap (concept Section 4: ~64 px).</summary>
    internal const int MaximumDimension = 64;

    /// <summary>Gaussian blur sigma in 64-px space (produces a smooth, detail-free wash when upscaled).</summary>
    internal const float BlurSigma = 4.5f;

    /// <summary>Preserves aspect ratio while capping the longest edge at <see cref="MaximumDimension"/> (at least 1×1).</summary>
    internal static PixelSize TargetSize(PixelSize source)
    {
        if (source.Width <= 0 || source.Height <= 0) return new PixelSize(1, 1);
        int longest = Math.Max(source.Width, source.Height);
        if (longest <= MaximumDimension) return source;
        double scale = (double)MaximumDimension / longest;
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return new PixelSize(width, height);
    }

    /// <summary>
    /// Snapshots <paramref name="source"/> down to at most 64 px on the calling (UI) thread.
    /// Allocates at most 16 KiB so the caller never copies a full-resolution image buffer on the UI thread.
    /// </summary>
    internal static GalleryFramePixels? CaptureDownscaledPixels(Bitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);
        PixelSize pixelSize = source.PixelSize;
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0) return null;
        PixelSize target = TargetSize(pixelSize);
        if (target == pixelSize)
            return GalleryFramePng.Capture(source);
        using Bitmap scaled = source.CreateScaledBitmap(target, BitmapInterpolationMode.LowQuality);
        return GalleryFramePng.Capture(scaled);
    }

    /// <summary>
    /// Blurs already-downscaled premultiplied BGRA pixels on a worker thread, applying the viewer's
    /// clockwise rotation (0/90/180/270) and horizontal flip so the backdrop aligns with the medium.
    /// </summary>
    internal static Bitmap? BlurPixels(GalleryFramePixels pixels, int rotationDegrees = 0, bool flipped = false)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Width <= 0 || pixels.Height <= 0 || pixels.Bgra.Length < pixels.RowBytes * pixels.Height) return null;
        SKImageInfo info = new(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKImage image = SKImage.FromPixelCopy(info, pixels.Bgra, pixels.RowBytes);
        if (image == null) return null;
        using SKBitmap source = SKBitmap.FromImage(image);
        if (source == null) return null;
        return BlurBitmap(source, rotationDegrees, flipped);
    }

    /// <summary>
    /// Decodes an encoded image (such as a verified cached video poster PNG) directly to &lt;= 64 px
    /// in upright display orientation (respecting EXIF origin). Caller owns and disposes the result.
    /// Shared by FX-05 blurred media and FX-07 ambient glow renderers.
    /// </summary>
    internal static SKBitmap? DecodeDownscaledEncoded(byte[] encodedBytes)
    {
        if (encodedBytes == null || encodedBytes.Length == 0) return null;
        using MemoryStream stream = new(encodedBytes, writable: false);
        using SKManagedStream managed = new(stream, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return null;
        SKEncodedOrigin origin = codec.EncodedOrigin;
        PixelSize shown = ImageOrientation.DisplaySize(codec);
        PixelSize displayTarget = TargetSize(shown);
        PixelSize storedTarget = ImageOrientation.SwapsAxes(origin)
            ? new PixelSize(displayTarget.Height, displayTarget.Width)
            : displayTarget;
        SKSizeI supported = codec.GetScaledDimensions(Math.Min(
            (float)storedTarget.Width / codec.Info.Width,
            (float)storedTarget.Height / codec.Info.Height));
        if (supported.Width <= 0 || supported.Height <= 0) return null;
        SKBitmap? decoded = SKBitmap.Decode(codec,
            new SKImageInfo(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (decoded == null) return null;
        SKBitmap? resized = null;
        try
        {
            bool needsResize = decoded.Width != storedTarget.Width || decoded.Height != storedTarget.Height;
            if (needsResize)
            {
                resized = decoded.Resize(
                    new SKImageInfo(storedTarget.Width, storedTarget.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                if (resized == null) return null;
            }
            SKBitmap candidate = resized ?? decoded;
            if (ImageOrientation.NeedsTransform(origin))
                return ImageOrientation.Apply(candidate, origin);
            SKBitmap result = candidate;
            if (ReferenceEquals(result, resized)) resized = null;
            else decoded = null;
            return result;
        }
        finally
        {
            resized?.Dispose();
            decoded?.Dispose();
        }
    }

    /// <summary>
    /// Decodes an encoded image (such as a verified cached video poster PNG) directly to &lt;= 64 px
    /// (respecting EXIF orientation), blurs it with clamped edges, and returns an Avalonia Bitmap.
    /// </summary>
    internal static Bitmap? BlurEncodedImage(byte[] encodedBytes, int rotationDegrees = 0, bool flipped = false)
    {
        using SKBitmap? upright = DecodeDownscaledEncoded(encodedBytes);
        return upright == null ? null : BlurBitmap(upright, rotationDegrees, flipped);
    }

    internal static Bitmap? BlurBitmap(SKBitmap source, int rotationDegrees = 0, bool flipped = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width <= 0 || source.Height <= 0) return null;

        int normalizedRotation = GalleryRotation.Normalize(rotationDegrees);
        PixelSize downscaled = TargetSize(new PixelSize(source.Width, source.Height));
        bool needsResize = source.Width != downscaled.Width || source.Height != downscaled.Height || source.ColorType != SKColorType.Bgra8888;
        using SKBitmap? resized = needsResize
            ? source.Resize(
                new SKImageInfo(downscaled.Width, downscaled.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            : null;
        if (needsResize && resized == null) return null;
        SKBitmap input = resized ?? source;

        bool swap = GalleryRotation.IsQuarterTurn(normalizedRotation);
        int outputWidth = swap ? input.Height : input.Width;
        int outputHeight = swap ? input.Width : input.Height;

        using SKBitmap blurred = new(new SKImageInfo(outputWidth, outputHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (blurred.GetPixels() == IntPtr.Zero) return null;

        using SKCanvas canvas = new(blurred);
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        // Match GalleryViewer's transform order: rotation first, horizontal reflection after.
        canvas.Translate(outputWidth / 2f, outputHeight / 2f);
        if (flipped) canvas.Scale(-1f, 1f);
        if (normalizedRotation != 0) canvas.RotateDegrees(normalizedRotation);
        canvas.Translate(-input.Width / 2f, -input.Height / 2f);

        using SKImageFilter blur = SKImageFilter.CreateBlur(BlurSigma, BlurSigma, SKShaderTileMode.Clamp);
        using SKPaint paint = new() { ImageFilter = blur, IsAntialias = true };
        canvas.DrawBitmap(input, 0f, 0f, paint);
        canvas.Restore();
        canvas.Flush();

        return ImageOrientation.CopyPixels(blurred);
    }
}
