using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal readonly record struct InspectorVideoPoster(Bitmap? Bitmap, TimeSpan? Duration)
{
    internal static string PlaceholderText(GalleryEntry entry, TimeSpan? duration = null)
    {
        string format = Path.GetExtension(entry.Asset.PreviewFileName).TrimStart('.').ToUpperInvariant();
        return format + " · " + (duration is { } time ? MediaBadgeLayout.FormatDuration(time) : "–:–");
    }
}

/// <summary>Verified video stills for the Downloads post list and its split preview.</summary>
internal sealed class InspectorVideoPosters
{
    internal static readonly MediaThumbnailCache<Bitmap> Cache = new(MediaTileThumbnails.BitmapBytes,
        budgetBytes: Config.InspectorPosterCacheMiBDefault * 1048576L);
    internal const int ResizeDelayMilliseconds = 120;
    private readonly ThumbnailDecodeGate _posterReads = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
    private readonly ThumbnailDecodeGate _bitmapDecodes;
    private readonly Func<GalleryEntry, PixelSize, CancellationToken, Task<InspectorVideoPoster>>? _read;

    internal InspectorVideoPosters(ThumbnailDecodeGate gate,
        Func<GalleryEntry, PixelSize, CancellationToken, Task<InspectorVideoPoster>>? read = null)
    {
        _bitmapDecodes = gate;
        _read = read;
    }

    internal static void Configure(int mib) =>
        Cache.BudgetBytes = Math.Clamp(mib, Config.InspectorPosterCacheMiBMinimum, Config.InspectorPosterCacheMiBMaximum) * 1048576L;

    internal static void Release(Bitmap bitmap) => Cache.Release(bitmap);

    internal static PixelSize Target(Size field, double scaling)
    {
        GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(field, scaling);
        return new((int)Math.Min(fit.PhysicalWidth, VideoPosterDecoder.PosterMaximumWidth),
            (int)Math.Min(fit.PhysicalHeight, VideoPosterDecoder.PosterMaximumHeight));
    }

    internal Task<InspectorVideoPoster> LoadAsync(GalleryEntry entry, PixelSize size, ThumbnailDecodePriority priority, CancellationToken token) =>
        _posterReads.RunAsync(priority, () => Task.Run(() => _read?.Invoke(entry, size, token)
            ?? ReadAsync(entry, size, prioritizeInput: priority == ThumbnailDecodePriority.Image, token), token), token);

    private async Task<InspectorVideoPoster> ReadAsync(GalleryEntry entry, PixelSize size, bool prioritizeInput, CancellationToken token)
    {
        long durationMs = 0;
        string? key = MediaTileThumbnails.PosterKey(entry.Asset, size.Width, size.Height);
        Bitmap? bitmap = await MediaTileThumbnails.KeepVerifiedPosterAsync(Cache, key,
            cancellation => VideoPosterCache.GetPngAsync(entry.Manifest, entry.Asset, null, cancellation, MediaTileThumbnails.Verified,
                durationObserved: length => Interlocked.Exchange(ref durationMs, length), joinWorker: true),
            (png, cancellation) => VideoPosterCache.DecodeBitmapAsync(png, entry.Asset.AssetId, size.Width, size.Height, cancellation),
            token, _bitmapDecodes, verifiedOriginal: cancellation => VideoPosterCache.VerifyOriginalForWarmHitAsync(
                entry.Manifest, entry.Asset, MediaTileThumbnails.Verified, cancellation),
            boundInput: true, prioritizeInput: prioritizeInput).ConfigureAwait(false);
        long length = Interlocked.Read(ref durationMs);
        return new(bitmap, length > 0 && length <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond
            ? TimeSpan.FromTicks(length * TimeSpan.TicksPerMillisecond) : null);
    }
}
