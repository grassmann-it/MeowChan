using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MeowChan.Gallery;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.Desktop;

internal sealed record GalleryImageInfo(int Width, int Height, string Format, bool StillFrame)
{
    internal long Pixels => (long)Width * Height;
}

internal sealed class GalleryPreviewTooLargeException() : IOException(Localization.Texts.T("archive.tooLarge"));

internal abstract record GalleryDecodeRequest
{
    internal sealed record Fit(double PhysicalWidth, double PhysicalHeight, bool Fill = false) : GalleryDecodeRequest;
    internal sealed record Original : GalleryDecodeRequest;
}

internal static class GalleryFitTarget
{
    internal const long MaximumPixels = 16_000_000;

    // Round the long axis down and the other axis up. The conservative bounds
    // also cover the codec's aspect-ratio rounding, including very thin images.
    internal static PixelSize Calculate(GalleryImageInfo source, GalleryDecodeRequest.Fit viewport)
    {
        double width = double.IsFinite(viewport.PhysicalWidth) ? Math.Max(1, viewport.PhysicalWidth) : 1;
        double height = double.IsFinite(viewport.PhysicalHeight) ? Math.Max(1, viewport.PhysicalHeight) : 1;
        double widthRatio = width / source.Width;
        double heightRatio = height / source.Height;
        double ratio = Math.Min(1, viewport.Fill ? Math.Max(widthRatio, heightRatio) : Math.Min(widthRatio, heightRatio));
        ratio = Math.Min(ratio, Math.Sqrt((double)MaximumPixels / source.Pixels));
        bool wide = source.Width >= source.Height;
        int major = wide ? source.Width : source.Height;
        int minor = wide ? source.Height : source.Width;
        int length = Math.Max(1, (int)Math.Floor(major * ratio + 1e-8));
        int other = Math.Max(1, (int)Math.Ceiling((double)length * minor / major));
        if ((long)length * other > MaximumPixels)
        {
            int low = 1, high = length;
            while (low < high)
            {
                int candidate = low + (high - low + 1) / 2;
                int shortAxis = Math.Max(1, (int)Math.Ceiling((double)candidate * minor / major));
                if ((long)candidate * shortAxis <= MaximumPixels) low = candidate;
                else high = candidate - 1;
            }
            length = low;
            other = Math.Max(1, (int)Math.Ceiling((double)length * minor / major));
        }
        return wide ? new PixelSize(length, other) : new PixelSize(other, length);
    }

    internal static bool Covers(PixelSize buffer, PixelSize target) =>
        buffer.Width >= target.Width && buffer.Height >= target.Height;
}

/// <summary>Only verified manifest handles enter this decoder. No path/filename cache or network access.</summary>
internal static class GalleryImageDecoder
{
    internal const long MaximumBytes = Config.GalleryImageFileMiBDefault * 1048576L; // fixed for sidebar previews
    private static readonly object UserVisibleLimit = new();
    // A canceled waiter leaves immediately; a noncancelable codec holds just this single worker.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static Action<GalleryDecodeRequest>? DecodeStarted { get; set; }

    internal static GalleryImageInfo Inspect(Stream stream, long maximumPixels = ImageOrientation.MaximumPixels, bool preview = false,
        bool inspectApng = false, CancellationToken token = default, int? configuredMegapixels = null)
    {
        using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(stream);
        Stream input = metered ?? stream;
        bool apng = inspectApng && ApngAnimation.HasAnimationControl(input, token);
        using SKManagedStream managed = new(input, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        if (codec == null) throw new InvalidDataException(Localization.Texts.T("gallery.image.error.unsupported"));
        PixelSize shown = ImageOrientation.DisplaySize(codec); // as displayed: width and height exchanged for a rotated photo
        if (shown.Width <= 0 || shown.Height <= 0)
            throw new InvalidDataException(Localization.Texts.T("gallery.image.error.pixelLimit"));
        if ((long)shown.Width * shown.Height > maximumPixels)
        {
            if (preview) throw new GalleryPreviewTooLargeException();
            throw configuredMegapixels is { } megapixels ? PixelLimit(megapixels)
                : new InvalidDataException(Localization.Texts.T("gallery.image.error.pixelLimit"));
        }
        if (apng && codec.EncodedFormat == SKEncodedImageFormat.Png) return new(shown.Width, shown.Height, "APNG", StillFrame: true);
        return new(shown.Width, shown.Height, codec.EncodedFormat.ToString(),
            codec.EncodedFormat == SKEncodedImageFormat.Gif || codec.FrameCount > 1);
    }

    // Foreground decodes (the shown image) waiting for the single decoder; background decodes (preloading) let them go first.
    private static int _foregroundWaiting;

    internal static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeAsync(GalleryEntry entry,
        GalleryDecodeRequest request, CancellationToken cancellationToken) => DecodeAsync(entry, request, cancellationToken, Config.MediaDecoderOptions.Current);

    internal static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeAsync(GalleryEntry entry,
        GalleryDecodeRequest request, CancellationToken cancellationToken, Config.MediaDecoderOptions limits) =>
        DecodeCoreAsync(entry, request, background: false, cancellationToken, limits);

    internal static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodePreviewAsync(GalleryEntry entry,
        GalleryDecodeRequest request, int maximumPixels, Action verified, CancellationToken cancellationToken) =>
        DecodeCoreAsync(entry, request, background: false, cancellationToken, Config.MediaDecoderOptions.Default, maximumPixels, verified);

    internal static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeBackgroundPreviewAsync(GalleryEntry entry,
        GalleryDecodeRequest request, int maximumPixels, CancellationToken cancellationToken) =>
        DecodeCoreAsync(entry, request, background: true, cancellationToken, Config.MediaDecoderOptions.Default, maximumPixels);

    /// <summary>
    /// A decode for the preloader: it starts only while no decode of the shown image is waiting, does not report to
    /// <see cref="DecodeStarted"/> and never queues ahead of a foreground decode. A decode already running is not interrupted.
    /// </summary>
    internal static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeBackgroundAsync(GalleryEntry entry,
        GalleryDecodeRequest request, CancellationToken cancellationToken) =>
        DecodeCoreAsync(entry, request, background: true, cancellationToken, Config.MediaDecoderOptions.Current);

    private static Task<(Bitmap Bitmap, GalleryImageInfo Info)> DecodeCoreAsync(GalleryEntry entry,
        GalleryDecodeRequest request, bool background, CancellationToken cancellationToken,
        Config.MediaDecoderOptions limits, int? previewMaximumPixels = null, Action? verified = null) => Task.Run(async () =>
    {
        // Skia pulls and seeks synchronously. Read the bounded encoded source in budgeted blocks
        // before taking the shared codec gate, so no budget wait can hold up the shown image.
        if (background && !previewMaximumPixels.HasValue && IntegrityReadMeter.ReadLimit is { } limit)
        {
            RequireImageLength(entry, limits);
            byte[] bytes;
            await using (Stream raw = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, cancellationToken).ConfigureAwait(false))
                bytes = await BufferBudgetedSourceAsync(raw, entry.Asset.Length, limit, cancellationToken).ConfigureAwait(false);
            using MemoryStream input = new(bytes, writable: false);
            await EnterGateAsync(entry, background, cancellationToken).ConfigureAwait(false);
            try { return DecodeVerified(input, entry, request, limits, previewMaximumPixels, cancellationToken); }
            finally { Gate.Release(); }
        }

        await EnterGateAsync(entry, background, cancellationToken).ConfigureAwait(false);
        try
        {
            if (!background) DecodeStarted?.Invoke(request);
            if (!previewMaximumPixels.HasValue) RequireImageLength(entry, limits);
            await using Stream raw = await (previewMaximumPixels.HasValue
                ? GallerySidebarOriginal.OpenAsync(entry, cancellationToken)
                : entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, cancellationToken)).ConfigureAwait(false);
            using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(raw);
            verified?.Invoke();
            if (previewMaximumPixels.HasValue && entry.Asset.Length > MaximumBytes) throw new GalleryPreviewTooLargeException();
            return DecodeVerified(metered ?? raw, entry, request, limits, previewMaximumPixels, cancellationToken);
        }
        finally { Gate.Release(); }
    }, cancellationToken);

    internal static void RequireImageLength(GalleryEntry entry, Config.MediaDecoderOptions limits)
    {
        if (entry.Asset.Length > limits.ImageBytes)
            throw LimitError("gallery.image.error.configuredFileLimit", limits.ImageMiB);
    }

    internal static InvalidDataException PixelLimit(int megapixels) =>
        LimitError("gallery.image.error.configuredPixelLimit", megapixels);

    // Preserve InvalidDataException for existing decoder callers. The viewer only shows details inline for
    // errors created here from a localized template and a configured number, not arbitrary codec errors.
    internal static InvalidDataException LimitError(string key, int value)
    {
        InvalidDataException error = new(Localization.Texts.T(key, value));
        error.Data[UserVisibleLimit] = true;
        return error;
    }

    internal static bool IsLimitError(Exception error) => error is InvalidDataException && error.Data.Contains(UserVisibleLimit);

    private static async Task EnterGateAsync(GalleryEntry entry, bool background, CancellationToken cancellationToken)
    {
        if (background)
        {
            while (Volatile.Read(ref _foregroundWaiting) > 0) await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
        else Interlocked.Increment(ref _foregroundWaiting);
        try
        {
            using (PerformanceDiagnostics.Measure("gallery.decoder.gate-wait", asset: entry.Asset.AssetId))
                await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { if (!background) Interlocked.Decrement(ref _foregroundWaiting); }
    }

    private static (Bitmap Bitmap, GalleryImageInfo Info) DecodeVerified(Stream stream, GalleryEntry entry,
        GalleryDecodeRequest request, Config.MediaDecoderOptions limits, int? previewMaximumPixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GalleryImageInfo info;
        using (PerformanceDiagnostics.Measure("gallery.decoder.inspect", asset: entry.Asset.AssetId))
            info = Inspect(stream, (long?)previewMaximumPixels ?? limits.ImagePixels, preview: previewMaximumPixels.HasValue,
                inspectApng: !previewMaximumPixels.HasValue, token: cancellationToken, configuredMegapixels: limits.ImageMP);
        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = 0;
        PixelSize target = request is GalleryDecodeRequest.Fit fit
            ? GalleryFitTarget.Calculate(info, fit) : new PixelSize(info.Width, info.Height);
        Bitmap bitmap;
        using (PerformanceDiagnostics.Measure(request is GalleryDecodeRequest.Original
            ? "gallery.decoder.original" : "gallery.decoder.fit", asset: entry.Asset.AssetId))
            bitmap = request is GalleryDecodeRequest.Original
                ? ImageOrientation.DecodeOriginal(stream, limits.ImagePixels) : DecodeFit(stream, target, limits.ImagePixels);
        PerformanceDiagnostics.Record("gallery.decoder.pixels", "decoded", asset: entry.Asset.AssetId,
            value: (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height);
        if (cancellationToken.IsCancellationRequested) { bitmap.Dispose(); cancellationToken.ThrowIfCancellationRequested(); }
        return (bitmap, info);
    }

    internal static async Task<byte[]> BufferBudgetedSourceAsync(Stream raw, long length, BandwidthLimiter limit, CancellationToken token)
    {
        using GalleryDiskReadStream? metered = GalleryDiskReadStream.TryWrapFile(raw);
        Stream stream = metered ?? raw;
        byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)length));
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = await ReadBudgetedAsync(stream, bytes.AsMemory(offset, Math.Min(64 * 1024, bytes.Length - offset)),
                limit, token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        if (await ReadBudgetedAsync(stream, new byte[1], limit, token).ConfigureAwait(false) != 0)
            throw new InvalidDataException(Localization.Texts.T("gallery.image.error.unsupported"));
        return bytes;
    }

    // The caller already metered the file stream; only charge the shared budget here.
    internal static async ValueTask<int> ReadBudgetedAsync(Stream stream, Memory<byte> buffer, BandwidthLimiter limit, CancellationToken token)
    {
        int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
        IntegrityReadMeter.Add(read);
        if (read > 0) await limit.ThrottleAsync(read, token).ConfigureAwait(false);
        return read;
    }

    // Avalonia's width/height convenience decoders truncate the other dimension
    // to zero on very thin images. Explicit dimensions keep the published Fit
    // buffer and adequacy checks on the same rounded target. Codecs without
    // native scaling (such as PNG) still need a source-sized temporary buffer.
    internal static Bitmap DecodeFit(Stream stream, PixelSize target) => DecodeFit(stream, target, ImageOrientation.MaximumPixels);

    private static Bitmap DecodeFit(Stream stream, PixelSize target, long maximumPixels)
    {
        using SKManagedStream managed = new(stream, disposeManagedStream: false);
        using SKCodec codec = ImageOrientation.OpenCodec(managed);
        return ImageOrientation.DecodeScaled(codec, target, maximumPixels); // target is displayed size; a rotated photo is moved upright
    }

}

/// <summary>Scale is physical display pixels per source pixel; pan is in device-independent units.</summary>
internal static class GalleryGeometry
{
    internal static double WheelFactor(double delta) => double.IsFinite(delta)
        ? Math.Exp(Math.Clamp(delta, -4, 4) * Math.Log(1.1)) : 1;
    internal static double ClampZoom(double requested, double fit) =>
        Math.Clamp(double.IsFinite(requested) ? requested : fit, fit, Math.Max(16, fit));
    /// <summary>
    /// The scale that fits the image into the viewport. <paramref name="maxUpscale"/> (physical pixels per source pixel, null =
    /// no limit) only caps an enlargement: it never reduces a fit that shrinks the image, and never goes below 1.
    /// </summary>
    internal static double Fit(int width, int height, double viewportWidth, double viewportHeight, double displayScale, double? maxUpscale = null)
    {
        double fit = Math.Min(Math.Max(1, viewportWidth) * displayScale / width, Math.Max(1, viewportHeight) * displayScale / height);
        return maxUpscale is { } cap && double.IsFinite(cap) ? Math.Min(fit, Math.Max(1, cap)) : fit;
    }
    internal static double Fill(int width, int height, double viewportWidth, double viewportHeight, double displayScale) =>
        Math.Max(Math.Max(1, viewportWidth) * displayScale / width, Math.Max(1, viewportHeight) * displayScale / height);

    internal static double Pan(double pan, int sourcePixels, double physicalZoom, double displayScale, double viewport) =>
        Math.Clamp(pan, -Math.Max(0, (sourcePixels * physicalZoom / displayScale - viewport) / 2),
            Math.Max(0, (sourcePixels * physicalZoom / displayScale - viewport) / 2));
}
