using System;
using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace MeowChan.Desktop.Effects;

/// <summary>
/// FX-07 ambient-glow generator (Section 4 &amp; Section 5): creates a tiny 64×64 (~16 KiB) directional
/// radial-faded color halo behind the opaque medium so the medium's edge colors radiate softly outward
/// into the letterbox and fade seamlessly to transparent before reaching the viewport borders.
/// Works on still images, animated images, and verified cached video posters (never live video frames).
/// </summary>
internal static class ViewerAmbientGlowRenderer
{
    /// <summary>Width and height of the cached ambient glow bitmap (≤ 16 KiB premultiplied BGRA).</summary>
    internal const int GlowDimension = ViewerBlurredBackdropRenderer.MaximumDimension;

    /// <summary>Wide Gaussian blur sigma in 64-px space so edge colors melt into a soft directional field.</summary>
    internal const float GlowBlurSigma = 9.0f;

    /// <summary>Luminance-preserving saturation lift so ambient halos glow with the medium's hue while keeping grays neutral.</summary>
    internal const float GlowSaturation = 1.35f;

    private static readonly float[] SaturationMatrix = CreateSaturationMatrix(GlowSaturation);

    // Alpha-only radial mask (DstIn): bright near the medium's edges, smoothly tapering to exact 0 alpha
    // at radius (GlowDimension - 2) / 2 so outer border pixels and corners never form a rectangular seam.
    private static readonly SKColor[] RadialMaskColors =
    [
        new(255, 255, 255, 255),
        new(255, 255, 255, 242),
        new(255, 255, 255, 140),
        new(255, 255, 255, 46),
        new(255, 255, 255, 0),
    ];

    private static readonly float[] RadialMaskStops = [0f, 0.55f, 0.78f, 0.92f, 1f];

    /// <summary>
    /// Renders an ambient glow bitmap from already-downscaled premultiplied BGRA pixels on a worker thread,
    /// applying clockwise rotation (0/90/180/270) and horizontal screen-axis flip to match the viewer.
    /// </summary>
    internal static Bitmap? RenderPixels(GalleryFramePixels pixels, int rotationDegrees = 0, bool flipped = false)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Width <= 0 || pixels.Height <= 0 || pixels.Bgra.Length < pixels.RowBytes * pixels.Height) return null;
        SKImageInfo info = new(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKImage? image = SKImage.FromPixelCopy(info, pixels.Bgra, pixels.RowBytes);
        if (image == null) return null;
        using SKBitmap? source = SKBitmap.FromImage(image);
        if (source == null) return null;
        return RenderBitmap(source, rotationDegrees, flipped);
    }

    /// <summary>
    /// Decodes an encoded image (such as a verified cached video poster PNG) to &lt;= 64 px
    /// (respecting EXIF orientation) and renders its radial-faded ambient glow bitmap.
    /// </summary>
    internal static Bitmap? RenderEncodedImage(byte[] encodedBytes, int rotationDegrees = 0, bool flipped = false)
    {
        using SKBitmap? upright = ViewerBlurredBackdropRenderer.DecodeDownscaledEncoded(encodedBytes);
        return upright == null ? null : RenderBitmap(upright, rotationDegrees, flipped);
    }

    internal static Bitmap? RenderBitmap(SKBitmap source, int rotationDegrees = 0, bool flipped = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width <= 0 || source.Height <= 0) return null;

        int normalizedRotation = GalleryRotation.Normalize(rotationDegrees);
        PixelSize downscaled = ViewerBlurredBackdropRenderer.TargetSize(new PixelSize(source.Width, source.Height));
        bool needsResize = source.Width != downscaled.Width
            || source.Height != downscaled.Height
            || source.ColorType != SKColorType.Bgra8888;
        using SKBitmap? resized = needsResize
            ? source.Resize(
                new SKImageInfo(downscaled.Width, downscaled.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
            : null;
        if (needsResize && resized == null) return null;
        SKBitmap input = resized ?? source;

        // Project the oriented source into a 64×64 color field matching GalleryViewer's transform order
        // (clockwise rotation first, horizontal screen-axis flip after), so every edge of the medium
        // aligns to the corresponding side of the viewport glow.
        using SKBitmap field = new(new SKImageInfo(GlowDimension, GlowDimension, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (field.GetPixels() == IntPtr.Zero) return null;
        using (SKCanvas fieldCanvas = new(field))
        {
            fieldCanvas.Clear(SKColors.Transparent);
            fieldCanvas.Save();
            bool swap = GalleryRotation.IsQuarterTurn(normalizedRotation);
            float orientedWidth = swap ? input.Height : input.Width;
            float orientedHeight = swap ? input.Width : input.Height;
            fieldCanvas.Translate(GlowDimension / 2f, GlowDimension / 2f);
            fieldCanvas.Scale(GlowDimension / orientedWidth, GlowDimension / orientedHeight);
            if (flipped) fieldCanvas.Scale(-1f, 1f);
            if (normalizedRotation != 0) fieldCanvas.RotateDegrees(normalizedRotation);
            fieldCanvas.Translate(-input.Width / 2f, -input.Height / 2f);
            using SKImage? inputImage = SKImage.FromBitmap(input);
            if (inputImage == null) return null;
            using SKPaint samplePaint = new() { IsAntialias = true };
            fieldCanvas.DrawImage(
                inputImage,
                0f,
                0f,
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                samplePaint);
            fieldCanvas.Restore();
            fieldCanvas.Flush();
        }

        using SKBitmap glow = new(new SKImageInfo(GlowDimension, GlowDimension, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (glow.GetPixels() == IntPtr.Zero) return null;
        using (SKCanvas glowCanvas = new(glow))
        {
            glowCanvas.Clear(SKColors.Transparent);
            using SKColorFilter colorFilter = SKColorFilter.CreateColorMatrix(SaturationMatrix);
            using SKImageFilter blurFilter = SKImageFilter.CreateBlur(GlowBlurSigma, GlowBlurSigma, SKShaderTileMode.Clamp);
            using SKPaint blurPaint = new()
            {
                ColorFilter = colorFilter,
                ImageFilter = blurFilter,
                IsAntialias = true
            };
            glowCanvas.DrawBitmap(field, 0f, 0f, blurPaint);

            using SKShader radialMask = SKShader.CreateRadialGradient(
                new SKPoint(GlowDimension / 2f, GlowDimension / 2f),
                (GlowDimension - 2) / 2f,
                RadialMaskColors,
                RadialMaskStops,
                SKShaderTileMode.Clamp);
            using SKPaint maskPaint = new()
            {
                Shader = radialMask,
                BlendMode = SKBlendMode.DstIn,
                IsAntialias = true
            };
            glowCanvas.DrawRect(new SKRect(0f, 0f, GlowDimension, GlowDimension), maskPaint);
            glowCanvas.Flush();
        }

        return ImageOrientation.CopyPixels(glow);
    }

    private static float[] CreateSaturationMatrix(float saturation)
    {
        float inv = 1f - saturation;
        float r = inv * 0.2126f;
        float g = inv * 0.7152f;
        float b = inv * 0.0722f;
        return
        [
            r + saturation, g,              b,              0f, 0f,
            r,              g + saturation, b,              0f, 0f,
            r,              g,              b + saturation, 0f, 0f,
            0f,             0f,             0f,             1f, 0f,
        ];
    }
}
