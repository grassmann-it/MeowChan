using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace MeowChan.Desktop.Theming;

/// <summary>Detached pixel sample captured on the UI thread for background quantization.</summary>
internal sealed record MediaAccentPixelSample(int Width, int Height, int RowBytes, byte[] Pixels, bool IsRgba);

/// <summary>
/// FX-06 media accent quantizer: downsamples an image or video poster to a 32×32 miniature and runs deterministic
/// farthest-point-seeded k-Means clustering on chromatic pixels to select a dominant, vibrant accent seed.
/// Returns <c>null</c> for achromatic / monochrome media so the base theme accent stays intact.
/// </summary>
internal static class MediaAccentQuantizer
{
    internal const int SampleSide = 32;
    private const int ClusterCount = 5;
    private const int MaxIterations = 12;
    private const byte MinAlpha = 128;
    private const double MinPixelSaturation = 0.08;
    private const double MinPixelLightness = 0.06;
    private const double MaxPixelLightness = 0.94;
    private const double MinWinningSaturation = 0.12;

    /// <summary>
    /// Captures a detached pixel sample from an Avalonia <see cref="Bitmap"/> on the UI thread.
    /// For <see cref="WriteableBitmap"/>, subsamples at most 32×32 directly from the locked framebuffer.
    /// </summary>
    internal static MediaAccentPixelSample? CaptureSample(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        PixelSize size = bitmap.PixelSize;
        if (size.Width <= 0 || size.Height <= 0) return null;

        if (bitmap is WriteableBitmap writeable)
            return CaptureWriteableSubsample(writeable);

        // Regular (decoded) bitmap: never copy the full frame on the UI thread. Read at most 32 evenly spaced
        // scanlines one row at a time and keep at most 32 evenly spaced columns, i.e. a bounded 32×32 miniature.
        int targetW = Math.Min(SampleSide, size.Width);
        int targetH = Math.Min(SampleSide, size.Height);
        int outRowBytes = checked(targetW * 4);
        int sourceRowBytes = checked(size.Width * 4);
        byte[] output = new byte[checked(targetH * outRowBytes)];
        byte[] line = new byte[sourceRowBytes];
        GCHandle pin = GCHandle.Alloc(line, GCHandleType.Pinned);
        try
        {
            IntPtr lineAddress = pin.AddrOfPinnedObject();
            for (int row = 0; row < targetH; row++)
            {
                int sourceY = Math.Clamp((int)((row + 0.5) * size.Height / targetH), 0, size.Height - 1);
                bitmap.CopyPixels(new PixelRect(0, sourceY, size.Width, 1), lineAddress, sourceRowBytes, sourceRowBytes);
                for (int col = 0; col < targetW; col++)
                {
                    int sourceX = Math.Clamp((int)((col + 0.5) * size.Width / targetW), 0, size.Width - 1);
                    Buffer.BlockCopy(line, sourceX * 4, output, row * outRowBytes + col * 4, 4);
                }
            }
        }
        finally { pin.Free(); }
        return new MediaAccentPixelSample(targetW, targetH, outRowBytes, output, IsRgba: false);
    }

    private static MediaAccentPixelSample? CaptureWriteableSubsample(WriteableBitmap writeable)
    {
        using ILockedFramebuffer fb = writeable.Lock();
        if (fb.Address == IntPtr.Zero || fb.Size.Width <= 0 || fb.Size.Height <= 0) return null;
        if (fb.Format != PixelFormat.Bgra8888 && fb.Format != PixelFormat.Rgba8888)
        {
            GalleryFramePixels fallback = GalleryFramePng.Capture(writeable);
            return new MediaAccentPixelSample(fallback.Width, fallback.Height, fallback.RowBytes, fallback.Bgra, IsRgba: false);
        }

        bool isRgba = fb.Format == PixelFormat.Rgba8888;
        int targetW = Math.Min(SampleSide, fb.Size.Width);
        int targetH = Math.Min(SampleSide, fb.Size.Height);
        int outRowBytes = targetW * 4;
        byte[] output = new byte[targetH * outRowBytes];
        for (int y = 0; y < targetH; y++)
        {
            int sy = Math.Clamp((int)((y + 0.5) * fb.Size.Height / targetH), 0, fb.Size.Height - 1);
            IntPtr srcRow = IntPtr.Add(fb.Address, sy * fb.RowBytes);
            int dstRowOffset = y * outRowBytes;
            for (int x = 0; x < targetW; x++)
            {
                int sx = Math.Clamp((int)((x + 0.5) * fb.Size.Width / targetW), 0, fb.Size.Width - 1);
                int pixel = Marshal.ReadInt32(srcRow, sx * 4);
                int dst = dstRowOffset + x * 4;
                output[dst] = (byte)(pixel & 0xFF);
                output[dst + 1] = (byte)((pixel >> 8) & 0xFF);
                output[dst + 2] = (byte)((pixel >> 16) & 0xFF);
                output[dst + 3] = (byte)((pixel >> 24) & 0xFF);
            }
        }
        return new MediaAccentPixelSample(targetW, targetH, outRowBytes, output, isRgba);
    }

    /// <summary>
    /// Decodes an encoded image or video poster PNG on a background thread into a 32×32 miniature and quantizes its accent seed.
    /// </summary>
    internal static Color? QuantizeEncoded(byte[] encoded, CancellationToken token = default)
    {
        if (encoded == null || encoded.Length == 0) return null;
        token.ThrowIfCancellationRequested();
        using MemoryStream stream = new(encoded, writable: false);
        using SKManagedStream managed = new(stream, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return null;
        if ((long)codec.Info.Width * codec.Info.Height > ImageOrientation.MaximumPixels) return null;

        float scale = Math.Min(1f, Math.Min((float)SampleSide / codec.Info.Width, (float)SampleSide / codec.Info.Height));
        SKSizeI supported = codec.GetScaledDimensions(scale);
        if (supported.Width <= 0 || supported.Height <= 0) return null;
        if ((long)supported.Width * supported.Height > GalleryFitTarget.MaximumPixels) return null;

        SKImageInfo decodeInfo = new(supported.Width, supported.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKBitmap decoded = new(decodeInfo);
        if (decoded.GetPixels() == IntPtr.Zero) return null;
        SKCodecResult result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        token.ThrowIfCancellationRequested();

        if (decoded.Width <= SampleSide && decoded.Height <= SampleSide)
            return QuantizeBgra(decoded.GetPixelSpan(), decoded.Width, decoded.Height, decoded.RowBytes, isRgba: false, token);

        int targetW = Math.Max(1, Math.Min(SampleSide, decoded.Width));
        int targetH = Math.Max(1, Math.Min(SampleSide, decoded.Height));
        using SKBitmap? scaled = decoded.Resize(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (scaled == null || scaled.GetPixels() == IntPtr.Zero) return null;
        return QuantizeBgra(scaled.GetPixelSpan(), scaled.Width, scaled.Height, scaled.RowBytes, isRgba: false, token);
    }

    internal static Color? QuantizeSample(MediaAccentPixelSample sample, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return QuantizeBgra(sample.Pixels, sample.Width, sample.Height, sample.RowBytes, sample.IsRgba, token);
    }

    /// <summary>
    /// Downsamples raw BGRA (or RGBA) premultiplied pixels to at most 32×32 and runs deterministic k-Means clustering.
    /// Pure CPU work; safe to invoke on any background thread.
    /// </summary>
    internal static Color? QuantizeBgra(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int rowBytes,
        bool isRgba = false,
        CancellationToken token = default)
    {
        if (width <= 0 || height <= 0 || rowBytes < width * 4 || pixels.Length < (height - 1) * rowBytes + width * 4)
            return null;

        int gridW = Math.Min(SampleSide, width);
        int gridH = Math.Min(SampleSide, height);
        int cellCount = gridW * gridH;
        var chromatic = new List<RgbSample>(cellCount);
        int opaqueCount = 0;

        for (int gy = 0; gy < gridH; gy++)
        {
            token.ThrowIfCancellationRequested();
            int y0 = gy * height / gridH;
            int y1 = Math.Max(y0 + 1, (gy + 1) * height / gridH);
            int yStep = Math.Max(1, (y1 - y0) / 4);

            for (int gx = 0; gx < gridW; gx++)
            {
                int x0 = gx * width / gridW;
                int x1 = Math.Max(x0 + 1, (gx + 1) * width / gridW);
                int xStep = Math.Max(1, (x1 - x0) / 4);

                long sumR = 0, sumG = 0, sumB = 0;
                int count = 0;

                for (int y = y0; y < y1; y += yStep)
                {
                    int rowOffset = y * rowBytes;
                    for (int x = x0; x < x1; x += xStep)
                    {
                        int offset = rowOffset + x * 4;
                        byte a = pixels[offset + 3];
                        if (a < MinAlpha) continue;
                        byte c0 = pixels[offset];
                        byte c1 = pixels[offset + 1];
                        byte c2 = pixels[offset + 2];
                        int r = isRgba ? c0 : c2;
                        int g = c1;
                        int b = isRgba ? c2 : c0;
                        if (a < 255)
                        {
                            // Unpremultiply premultiplied alpha so semi-transparent edges do not skew dark.
                            r = Math.Min(255, (r * 255 + a / 2) / a);
                            g = Math.Min(255, (g * 255 + a / 2) / a);
                            b = Math.Min(255, (b * 255 + a / 2) / a);
                        }
                        sumR += r;
                        sumG += g;
                        sumB += b;
                        count++;
                    }
                }

                if (count == 0) continue;
                opaqueCount++;
                double avgR = (double)sumR / count;
                double avgG = (double)sumG / count;
                double avgB = (double)sumB / count;
                (double s, double l) = SaturationAndLightness(avgR, avgG, avgB);
                if (s >= MinPixelSaturation && l >= MinPixelLightness && l <= MaxPixelLightness)
                    chromatic.Add(new RgbSample(avgR, avgG, avgB, s * (1.0 - Math.Abs(2.0 * l - 1.0))));
            }
        }

        if (opaqueCount == 0) return null;
        int minChromatic = Math.Max(1, Math.Min(4, opaqueCount));
        if (chromatic.Count < minChromatic || (opaqueCount >= 32 && chromatic.Count * 32 < opaqueCount))
            return null;

        int k = Math.Min(ClusterCount, chromatic.Count);
        double[] cR = new double[k];
        double[] cG = new double[k];
        double[] cB = new double[k];
        InitializeCentroids(chromatic, k, cR, cG, cB);

        double[] sumClusterR = new double[k];
        double[] sumClusterG = new double[k];
        double[] sumClusterB = new double[k];
        int[] clusterCounts = new int[k];

        for (int iteration = 0; iteration < MaxIterations; iteration++)
        {
            token.ThrowIfCancellationRequested();
            Array.Clear(sumClusterR);
            Array.Clear(sumClusterG);
            Array.Clear(sumClusterB);
            Array.Clear(clusterCounts);

            for (int i = 0; i < chromatic.Count; i++)
            {
                RgbSample sample = chromatic[i];
                int nearest = 0;
                double bestDistance = double.PositiveInfinity;
                for (int c = 0; c < k; c++)
                {
                    double dr = sample.R - cR[c];
                    double dg = sample.G - cG[c];
                    double db = sample.B - cB[c];
                    double dist = dr * dr + dg * dg + db * db;
                    if (dist < bestDistance)
                    {
                        bestDistance = dist;
                        nearest = c;
                    }
                }
                sumClusterR[nearest] += sample.R;
                sumClusterG[nearest] += sample.G;
                sumClusterB[nearest] += sample.B;
                clusterCounts[nearest]++;
            }

            double maxShiftSq = 0;
            for (int c = 0; c < k; c++)
            {
                if (clusterCounts[c] == 0) continue;
                double nextR = sumClusterR[c] / clusterCounts[c];
                double nextG = sumClusterG[c] / clusterCounts[c];
                double nextB = sumClusterB[c] / clusterCounts[c];
                double shiftSq = (nextR - cR[c]) * (nextR - cR[c])
                    + (nextG - cG[c]) * (nextG - cG[c])
                    + (nextB - cB[c]) * (nextB - cB[c]);
                if (shiftSq > maxShiftSq) maxShiftSq = shiftSq;
                cR[c] = nextR;
                cG[c] = nextG;
                cB[c] = nextB;
            }
            if (maxShiftSq <= 1.0) break;
        }

        double bestScore = -1;
        Color? winner = null;
        for (int c = 0; c < k; c++)
        {
            if (clusterCounts[c] == 0) continue;
            (double s, double l) = SaturationAndLightness(cR[c], cG[c], cB[c]);
            if (s < MinWinningSaturation) continue;
            double population = (double)clusterCounts[c] / chromatic.Count;
            double vibrancy = s * (1.0 - Math.Abs(2.0 * l - 1.0));
            double score = 0.70 * population + 0.30 * vibrancy;
            if (score > bestScore)
            {
                bestScore = score;
                winner = Color.FromRgb(ClampChannel(cR[c]), ClampChannel(cG[c]), ClampChannel(cB[c]));
            }
        }

        return winner;
    }

    private static void InitializeCentroids(List<RgbSample> samples, int k, double[] cR, double[] cG, double[] cB)
    {
        // Deterministic seed 0: most vivid mid-tone sample (ties broken by earliest index).
        int first = 0;
        double bestVivid = -1;
        for (int i = 0; i < samples.Count; i++)
        {
            if (samples[i].Vividness > bestVivid)
            {
                bestVivid = samples[i].Vividness;
                first = i;
            }
        }
        cR[0] = samples[first].R;
        cG[0] = samples[first].G;
        cB[0] = samples[first].B;

        // Deterministic farthest-point seeding for remaining centroids.
        double[] minDistSq = new double[samples.Count];
        Array.Fill(minDistSq, double.PositiveInfinity);
        for (int c = 1; c < k; c++)
        {
            int farthest = 0;
            double maxMinDist = -1;
            for (int i = 0; i < samples.Count; i++)
            {
                double dr = samples[i].R - cR[c - 1];
                double dg = samples[i].G - cG[c - 1];
                double db = samples[i].B - cB[c - 1];
                double distSq = dr * dr + dg * dg + db * db;
                if (distSq < minDistSq[i]) minDistSq[i] = distSq;
                if (minDistSq[i] > maxMinDist)
                {
                    maxMinDist = minDistSq[i];
                    farthest = i;
                }
            }
            cR[c] = samples[farthest].R;
            cG[c] = samples[farthest].G;
            cB[c] = samples[farthest].B;
        }
    }

    private static (double Saturation, double Lightness) SaturationAndLightness(double r, double g, double b)
    {
        double rn = r / 255.0;
        double gn = g / 255.0;
        double bn = b / 255.0;
        double max = Math.Max(rn, Math.Max(gn, bn));
        double min = Math.Min(rn, Math.Min(gn, bn));
        double delta = max - min;
        double lightness = (max + min) * 0.5;
        if (delta <= 1e-6) return (0, lightness);
        double denominator = 1.0 - Math.Abs(2.0 * lightness - 1.0);
        double saturation = denominator <= 1e-6 ? 0 : Math.Clamp(delta / denominator, 0, 1);
        return (saturation, lightness);
    }

    private static byte ClampChannel(double value) =>
        (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    private readonly record struct RgbSample(double R, double G, double B, double Vividness);
}
