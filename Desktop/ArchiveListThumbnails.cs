using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>
/// Small previews in the archive's thread list. Videos use the same verified local poster as the reader;
/// no source thumbnail URL is fetched and a cached poster never substitutes for a missing original.
/// </summary>
internal static class ArchiveListThumbnails
{
    internal const int MaximumWidth = 160, MaximumHeight = 120;
    private static readonly ThumbnailInflight<Bitmap> PrefetchInflight = new(MediaTileThumbnails.Cache);

    internal static SavedMediaKind Kind(ArchiveAssetRow row) =>
        SavedMediaTypes.Classify(row.Asset.PreviewFileName);

    private static readonly PixelSize DefaultTarget = new(MaximumWidth, MaximumHeight);

    internal static string? CacheKey(ArchiveAssetRow row, PixelSize? target = null)
    {
        PixelSize size = target ?? DefaultTarget;
        return Kind(row) switch
        {
            SavedMediaKind.Image => MediaTileThumbnails.ByteKey(row.Asset, $"@{size.Width}x{size.Height}"),
            SavedMediaKind.Video => MediaTileThumbnails.PosterKey(row.Asset, size.Width, size.Height),
            _ => null
        };
    }

    // Images use the same bytes identity as the load below. Video posters must verify the current original first.
    internal static Bitmap? TryGetCachedImage(ArchiveAssetRow row, PixelSize? target = null) =>
        Kind(row) == SavedMediaKind.Image && CacheKey(row, target) is { } key ? MediaTileThumbnails.Cache.TryAcquire(key) : null;

    internal static async Task<Bitmap?> LoadAsync(ArchiveAssetRow row, string? posterCacheDirectory, CancellationToken token,
        ThumbnailDecodeGate? gate = null, Func<bool>? allowsMedia = null, bool lowPriority = false, PixelSize? target = null,
        bool verifyOccurrence = false, ThumbnailDecodePriority imagePriority = ThumbnailDecodePriority.Image)
    {
        token.ThrowIfCancellationRequested();
        PixelSize size = target ?? DefaultTarget;
        string? key = CacheKey(row, size);
        if (Kind(row) == SavedMediaKind.Video)
        {
            Task<Bitmap?> Poster(ThumbnailDecodeGate? decodeGate) => MediaTileThumbnails.LoadPosterAsync(row.Manifest, row.Asset, posterCacheDirectory,
                size.Width, size.Height, key, token, decodeGate, allowsMedia: allowsMedia, speculativeInput: lowPriority);
            return await (lowPriority && gate != null
                ? gate.RunAsync(ThumbnailDecodePriority.Prefetch, () => Poster(null), token)
                : Poster(gate)).ConfigureAwait(false);
        }
        if (Kind(row) != SavedMediaKind.Image) return null;
        if (verifyOccurrence)
        {
            // A warm tile from another occurrence cannot stand in for a missing or changed selected file.
            async Task<bool> VerifyAsync()
            {
                await using var source = await row.Manifest.OpenSessionVerifiedReadAsync(row.Asset.AssetId,
                    MediaTileThumbnails.Verified, allowsMedia, token).ConfigureAwait(false);
                return true;
            }
            Task<bool> Verify() => Dispatcher.UIThread.CheckAccess() ? Task.Run(VerifyAsync, token) : VerifyAsync();
            if (gate != null) await gate.RunAsync(imagePriority, Verify, token).ConfigureAwait(false);
            else await Verify().ConfigureAwait(false);
        }
        // P-063: rows missing the same key share one decode (each with its own lease); it uses the shared decode's token.
        Task<Bitmap?> Decode(CancellationToken decodeToken)
        {
            Task<Bitmap?> DecodeVerified() => ArchivePage.DecodeThumbnailAsync(row, decodeToken, size.Width, size.Height,
                MediaTileThumbnails.Verified, persistTile: !verifyOccurrence, allowsMedia: allowsMedia, hardDecodeBudget: lowPriority);
            // Shared flights and queued requests enter the gate before they need a worker.
            return Dispatcher.UIThread.CheckAccess() ? Task.Run(DecodeVerified, decodeToken) : DecodeVerified();
        }
        // A visible view cannot inherit a prefetch's hard limit through a shared flight.
        return await (lowPriority
            ? MediaTileThumbnails.KeepGatedAsync(MediaTileThumbnails.Cache, PrefetchInflight, gate, ThumbnailDecodePriority.Prefetch, key, Decode, token)
            : MediaTileThumbnails.KeepGatedAsync(gate, imagePriority, key, Decode, token)).ConfigureAwait(false);
    }

    // The byte path is also testable without Avalonia or a native decoder: a verified cached poster is enough.
    internal static Task<byte[]?> PosterPngAsync(ArchiveAssetRow row, string? posterCacheDirectory, CancellationToken token) =>
        VideoPosterCache.GetPngAsync(row.Manifest, row.Asset, posterCacheDirectory, token, MediaTileThumbnails.Verified);
}
