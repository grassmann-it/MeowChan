using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Gallery;
using MeowChan.Diagnostics;
using MeowChan.Persistence;
using MeowChan.Storage;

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

    // A row carries its own occurrence proof through the dispatcher handoff, even when it shares a bitmap.
    internal sealed class ImageOccurrence : IDisposable
    {
        private readonly ArchiveAssetRow _row;
        private readonly RegularProfileFileIdentity? _original;
        private readonly string _manifestPath;
        private readonly string? _primaryPath;
        private readonly string? _reservationsPath;
        private readonly LegacyTrashStore.PreviewReservationState _reservations;
        private RegularProfileFileIdentity? _manifest;
        private FileStream? _manifestHandle;
        private Stream? _originalHandle;

        internal ImageOccurrence(ArchiveAssetRow row)
        {
            _row = row;
            _original = RegularProfileFile.TryGetIdentity(row.Asset.Path);
            var (name, identity) = row.Manifest.PhysicalManifest ?? throw new InvalidDataException();
            _manifestPath = Path.Combine(row.Manifest.Directory, name);
            _manifest = identity;
            if (row.Manifest.ProfileDirectory is { } profile)
            {
                _reservationsPath = Path.Combine(profile, LegacyTrashStore.FileName);
                _reservations = LegacyTrashStore.ReadPreviewReservationState(_reservationsPath);
            }
            _primaryPath = name == MediaStore.LegacyManifestFileName
                ? Path.Combine(row.Manifest.Directory, MediaStore.ManifestFileName) : null;
        }

        internal async Task VerifyManifestAsync(CancellationToken token)
        {
            if (_manifest != null) return;
            // Where a manifest handle has no reliable identity, hold it against Windows writers and compare its full generation.
            FileStream file = _manifestHandle = RegularProfileFile.OpenRead(_manifestPath);
            _manifest = RegularProfileFile.TryGetIdentity(_manifestPath);
            if (file.Length > MediaStore.MaximumManifestBytes || _manifest == null
                || !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)),
                    _row.Manifest.Generation, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
        }

        internal bool TryUseMemo()
        {
            // On Windows the session memo requires the opened handle and its USN.
            if (_manifest == null || OperatingSystem.IsWindows() || _original is not { } identity || identity.Size != _row.Asset.Length
                || !MediaTileThumbnails.Verified.IsVerified(_row.Asset.Path, identity, _row.Asset.Sha256)) return false;
            _row.Manifest.RequireReadableOriginal(_row.Asset.Path);
            PerformanceDiagnostics.Record("archive.list.preview", "remembered", asset: _row.Asset.AssetId);
            return true;
        }

        // The worker has just resolved the current post. Keep its occurrence proof through the UI handoff.
        internal Bitmap? TryGetCachedSized(PixelSize size)
        {
            if (OperatingSystem.IsWindows() || TryGetCachedImage(_row, size) is not { } hit) return null;
            bool verified = false;
            try
            {
                verified = TryUseMemo();
                if (verified) PerformanceDiagnostics.Record("archive.list.preview", "cached", asset: _row.Asset.AssetId);
                return verified ? hit : null;
            }
            finally
            {
                if (!verified) MediaTileThumbnails.Release(hit);
            }
        }

        internal void Retain(Stream source)
        {
            _originalHandle = source;
            if (_original is { } original && (!OperatingSystem.IsWindows() || RegularProfileFile.IsStableWindowsHandleIdentity(original))
                && source is FileStream file && RegularProfileFile.TryGetIdentity(file) != original)
                throw new IOException();
        }

        internal bool IsCurrent() => _original is { } original && original.Size == _row.Asset.Length
            && RegularProfileFile.TryGetIdentity(_row.Asset.Path) == original
            && (_primaryPath == null || !RegularProfileFile.TryGetEntryAttributes(_primaryPath, out _))
            && (_reservationsPath == null || LegacyTrashStore.ReadPreviewReservationState(_reservationsPath) == _reservations)
            && _manifest is { } manifest && RegularProfileFile.TryGetIdentity(_manifestPath) == manifest;

        public void Dispose()
        {
            _originalHandle?.Dispose();
            _manifestHandle?.Dispose();
        }
    }

    internal static async Task<Bitmap?> LoadAsync(ArchiveAssetRow row, string? posterCacheDirectory, CancellationToken token,
        ThumbnailDecodeGate? gate = null, Func<bool>? allowsMedia = null, bool lowPriority = false, PixelSize? target = null,
        bool verifyOccurrence = false, ThumbnailDecodePriority imagePriority = ThumbnailDecodePriority.Image,
        ImageOccurrence? imageOccurrence = null)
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
        if (verifyOccurrence && imageOccurrence?.TryUseMemo() != true)
        {
            // A warm tile from another occurrence cannot stand in for a missing or changed selected file.
            async Task<bool> VerifyAsync()
            {
                if (imageOccurrence != null)
                {
                    await imageOccurrence.VerifyManifestAsync(token).ConfigureAwait(false);
                }
                Stream source = await row.Manifest.OpenSessionVerifiedReadAsync(row.Asset.AssetId,
                    MediaTileThumbnails.Verified, allowsMedia, token).ConfigureAwait(false);
                if (imageOccurrence != null) imageOccurrence.Retain(source);
                else await source.DisposeAsync().ConfigureAwait(false);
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
                MediaTileThumbnails.Verified, persistTile: !verifyOccurrence || imageOccurrence != null, allowsMedia: allowsMedia, hardDecodeBudget: lowPriority);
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
