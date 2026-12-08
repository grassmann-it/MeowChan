using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>
/// Local, verified tile previews of the media page. Images are decoded from their verified file; videos use the
/// same derived poster the thread reader shows (<see cref="VideoPosterCache"/>, keyed by the verified bytes).
/// Nothing is fetched from the network and nothing new is generated beyond what the reader would generate.
/// </summary>
internal static class MediaTileThumbnails
{
    internal const int MaximumPosterCandidates = 4;
    internal const int PosterWidth = 170, PosterHeight = 125;
    /// <summary>Verified files kept per preview in the memory set: a file whose check is remembered is not hashed again this session.</summary>
    internal const int VerifiedFilesPerPreview = 32;

    /// <summary>Decoded previews of this session, shared by every media page (see <see cref="MediaThumbnailCache"/>).</summary>
    internal static MediaThumbnailCache<Bitmap> Cache { get; } = new(BitmapBytes,
        MediaThumbnailCache.DefaultCapacity, MediaThumbnailCache.DefaultBudgetBytes, boundLiveBytes: true);
    /// <summary>Files fully verified for a preview in this session and unchanged since (see <see cref="VerifiedFileMemo"/>).</summary>
    internal static VerifiedFileMemo Verified { get; } = new(MediaThumbnailCache.DefaultCapacity * VerifiedFilesPerPreview);

    /// <summary>Applies the independent count and byte limits, preserving any active leases.</summary>
    internal static void Configure(int tiles, int cacheMiB)
    {
        int effectiveTiles = Math.Clamp(tiles, Config.ThumbnailCacheTilesMinimum, Config.ThumbnailCacheTilesMaximum);
        Cache.BudgetBytes = MediaThumbnailCache.ByteBudget(cacheMiB);
        Cache.Capacity = effectiveTiles;
        Verified.Capacity = effectiveTiles * VerifiedFilesPerPreview;
    }

    /// <summary>Decoded storage charged to a bitmap: Avalonia's 32-bit pixel buffer dimensions, not its compressed source size.</summary>
    internal static long BitmapBytes(Bitmap bitmap) => BitmapBytes(bitmap.PixelSize.Width, bitmap.PixelSize.Height);

    internal static long BitmapBytes(int width, int height)
    {
        if (width <= 0 || height <= 0) return 0;
        long pixels = (long)width * height;
        return pixels > long.MaxValue / 4 ? long.MaxValue : pixels * 4;
    }

    /// <summary>
    /// An image preview leased to the caller (give it back with <see cref="Release"/>). Videos deliberately have no synchronous
    /// shortcut: even a warm poster must pass the current local-original check in <see cref="LoadAsync"/> first.
    /// </summary>
    internal static Bitmap? TryGetCached(MediaLibraryTile tile) =>
        tile.Entry.Presence == MediaLibraryPresence.Present
            ? TryGetCached(tile.Entry.Kind, tile.Entry.Sha256, tile.Entry.Length) : null;

    internal static Bitmap? TryGetCached(SavedMediaKind kind, string? sha256, long? length) =>
        kind == SavedMediaKind.Image && !string.IsNullOrEmpty(sha256) && length is long bytes
            ? Cache.TryAcquire(sha256.ToLowerInvariant() + ":" + bytes) : null;

    /// <summary>
    /// The key of a preview of a saved file in <see cref="Cache"/>: the same bytes identity as <see cref="MediaLibraryGrouping"/> (hash and
    /// length), so the archive tiles, the reader and the media page share one decoded preview; <paramref name="size"/> names a
    /// preview made at another size than the tile default. Null when the file has no hash.
    /// </summary>
    internal static string? ByteKey(MediaAssetReference asset, string size = "") =>
        string.IsNullOrEmpty(asset.Sha256) ? null : asset.Sha256.ToLowerInvariant() + ":" + asset.Length + size;

    /// <summary>
    /// The kept preview under <paramref name="key"/>, leased to the caller, or the one <paramref name="decode"/> makes, kept under it.
    /// Give the result back with <see cref="Release"/>. Without a key nothing is kept.
    /// </summary>
    internal static async Task<Bitmap?> KeepAsync(string? key, Func<Task<Bitmap?>> decode)
    {
        if (key != null && Cache.TryAcquire(key) is { } hit) return hit;
        Bitmap? bitmap = await decode().ConfigureAwait(false);
        return bitmap != null && key != null ? Cache.Keep(key, bitmap) : bitmap;
    }

    /// <summary>
    /// Like <see cref="KeepAsync"/> for a page that bounds its decodes with a <see cref="ThumbnailDecodeGate"/>: a kept preview is leased at once,
    /// without a slot and without a thread hop. Only a real decode waits for a slot (and looks again once it has one, since another view may
    /// have stored the same bytes while it was queued).
    /// </summary>
    internal static async Task<T?> KeepGatedAsync<T>(MediaThumbnailCache<T> cache, ThumbnailDecodeGate gate, ThumbnailDecodePriority priority,
        string? key, Func<Task<T?>> decode, CancellationToken token) where T : class, IDisposable
    {
        if (key != null && cache.TryAcquire(key) is { } hit) return hit;
        return await gate.RunAsync(priority, async () =>
        {
            if (key != null && cache.TryAcquire(key) is { } stored) return stored;
            T? decoded = await decode().ConfigureAwait(false);
            return decoded != null && key != null ? cache.Keep(key, decoded) : decoded;
        }, token).ConfigureAwait(false);
    }

    internal static Task<Bitmap?> KeepGatedAsync(ThumbnailDecodeGate gate, ThumbnailDecodePriority priority, string? key,
        Func<Task<Bitmap?>> decode, CancellationToken token) => KeepGatedAsync(Cache, gate, priority, key, decode, token);

    /// <summary>Running decodes of <see cref="Cache"/>, one per key (P-063).</summary>
    internal static ThumbnailInflight<Bitmap> Inflight { get; } = new(Cache);

    /// <summary>
    /// P-063: like <see cref="KeepGatedAsync{T}(MediaThumbnailCache{T}, ThumbnailDecodeGate, ThumbnailDecodePriority, string?, Func{Task{T}}, CancellationToken)"/>,
    /// but views that miss the same key at the same time share one decode. <paramref name="decode"/> gets the shared decode's token
    /// (cancelled only when the last waiting view left) and must use it instead of a view's own token. Each view gets its own
    /// lease; a later view with a higher priority moves a still queued decode forward. Without a key nothing is shared or kept.
    /// </summary>
    internal static async Task<T?> KeepGatedAsync<T>(MediaThumbnailCache<T> cache, ThumbnailInflight<T> inflight, ThumbnailDecodeGate? gate,
        ThumbnailDecodePriority priority, string? key, Func<CancellationToken, Task<T?>> decode, CancellationToken token) where T : class, IDisposable
    {
        token.ThrowIfCancellationRequested();
        if (key == null)
            return gate == null ? await decode(token).ConfigureAwait(false)
                : await gate.RunAsync(priority, () => decode(token), token).ConfigureAwait(false);
        if (cache.TryAcquire(key) is { } hit) return hit;
        return await inflight.RunAsync(key, priority, async (ticket, decodeToken) =>
        {
            async Task<T?> Produce()
            {
                // Another view may have stored the same bytes while this decode was queued.
                if (cache.TryAcquire(key) is { } stored) return stored;
                T? decoded = await decode(decodeToken).ConfigureAwait(false);
                if (decoded != null && decodeToken.IsCancellationRequested) { decoded.Dispose(); decodeToken.ThrowIfCancellationRequested(); }
                return decoded == null ? null : cache.Keep(key, decoded);
            }
            return gate == null ? await Produce().ConfigureAwait(false)
                : await gate.RunAsync(ticket.Priority, Produce, decodeToken, ticket).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    internal static Task<Bitmap?> KeepGatedAsync(ThumbnailDecodeGate? gate, ThumbnailDecodePriority priority, string? key,
        Func<CancellationToken, Task<Bitmap?>> decode, CancellationToken token) =>
        KeepGatedAsync(Cache, Inflight, gate, priority, key, decode, token);

    internal static string? PosterKey(MediaAssetReference asset, int width, int height) =>
        ByteKey(asset, $"@poster{width}x{height}");

    /// <summary>Checks the original on a worker before leasing a decoded poster, even on a memory-cache hit.</summary>
    internal static Task<Bitmap?> LoadPosterAsync(MediaAssetSnapshot manifest, MediaAssetReference asset, string? posterCacheDirectory,
        int maximumWidth, int maximumHeight, string? key, CancellationToken token, ThumbnailDecodeGate? gate = null,
        bool useFailureBackoff = true, Func<bool>? allowsMedia = null, bool prioritizeInput = false, bool speculativeInput = false,
        bool joinWorker = false) =>
        Task.Run(() => KeepVerifiedPosterAsync(Cache, key,
            cancellation => allowsMedia?.Invoke() == false ? Task.FromResult<byte[]?>(null)
                : VideoPosterCache.GetPngAsync(manifest, asset, posterCacheDirectory, cancellation, Verified, useFailureBackoff: useFailureBackoff,
                    joinWorker: joinWorker),
            (png, cancellation) => allowsMedia?.Invoke() == false ? Task.FromResult<Bitmap?>(null)
                : VideoPosterCache.DecodeBitmapAsync(png, asset.AssetId, maximumWidth, maximumHeight, cancellation), token, gate,
            verifiedOriginal: cancellation => allowsMedia?.Invoke() == false ? Task.FromResult(false)
                : VideoPosterCache.VerifyOriginalForWarmHitAsync(manifest, asset, Verified, cancellation),
            boundInput: true, prioritizeInput: prioritizeInput, speculativeInput: speculativeInput), token);

    // The lease ordering is independent of Avalonia so warm-cache/integrity/cancellation cases can be exercised without a GUI.
    // The identity check (verifiedPoster) always comes first and is bounded by the poster cache itself; a page gate, when given,
    // only bounds the bitmap decode after a memory miss, at poster priority, so a memory hit never waits for a slot.
    // P-064: with verifiedOriginal, a preview already kept in memory is leased after the current original verified (session memo)
    // and the media gate allowed it, without reading and checking the derived poster PNG at all; the decoded preview is keyed by the
    // verified bytes, so the original check alone authorizes it. A failed check shows no poster. When the preview is pushed out in
    // the meantime, the regular path (poster PNG, then decode) runs.
    internal static async Task<T?> KeepVerifiedPosterAsync<T>(MediaThumbnailCache<T> cache, string? key,
        Func<CancellationToken, Task<byte[]?>> verifiedPoster, Func<byte[], CancellationToken, Task<T?>> decode,
        CancellationToken token, ThumbnailDecodeGate? gate = null, Func<CancellationToken, Task<bool>>? verifiedOriginal = null,
        bool boundInput = false, bool prioritizeInput = false, bool speculativeInput = false)
        where T : class, IDisposable
    {
        token.ThrowIfCancellationRequested();
        if (verifiedOriginal != null && key != null && cache.Contains(key))
        {
            if (!await verifiedOriginal(token).ConfigureAwait(false)) return null;
            token.ThrowIfCancellationRequested();
            if (cache.TryAcquire(key) is { } warm) return warm;
        }
        // Prefetch may already own a slot of the same view that a foreground decode needs.
        // A speculative request with no input space returns its placeholder without blocking that slot.
        using IDisposable? input = boundInput
            ? await VideoPosterCache.ReservePreviewInputAsync(prioritizeInput, speculativeInput, token).ConfigureAwait(false)
            : null;
        if (boundInput && input == null) return null;
        byte[]? png = await verifiedPoster(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (png == null) return null;
        if (key != null && cache.TryAcquire(key) is { } hit) return hit;
        T? preview = gate == null
            ? await decode(png, token).ConfigureAwait(false)
            : await gate.RunAsync(ThumbnailDecodePriority.Poster, () => decode(png, token), token).ConfigureAwait(false);
        if (token.IsCancellationRequested) { preview?.Dispose(); token.ThrowIfCancellationRequested(); }
        return preview != null && key != null ? cache.Keep(key, preview) : preview;
    }

    /// <summary>Gives back a preview from <see cref="TryGetCached"/>, <see cref="LoadPosterAsync"/> or <see cref="LoadAsync"/>.</summary>
    internal static void Release(Bitmap bitmap) => Cache.Release(bitmap);

    /// <summary>Opens the manifest of an entry's media directory.</summary>
    internal delegate Task<MediaAssetSnapshot> ManifestOpener(string directory, CancellationToken token);

    /// <summary>
    /// The entries of a tile that may supply a video poster: the representative first, then a few other saved
    /// occurrences of the same bytes, in page order. A video moves on when the poster of one occurrence cannot be
    /// produced (for example its file no longer verifies); an image only ever uses the representative.
    /// </summary>
    internal static IReadOnlyList<MediaLibraryEntry> Candidates(MediaLibraryTile tile) =>
        new[] { tile.Entry }.Concat(tile.Occurrences.Where(entry => entry != tile.Entry))
            .Where(entry => entry.Presence == MediaLibraryPresence.Present && entry.Directory != null && entry.AssetId != null)
            .Take(MaximumPosterCandidates).ToArray();

    /// <summary>Loads and leases a preview. The caller releases it once; do not add an already leased result to the cache again.</summary>
    internal static async Task<Bitmap?> LoadAsync(MediaLibraryTile tile, ManifestOpener openManifest, string? posterCacheDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        MediaLibraryEntry entry = tile.Entry;
        // Do not open only the representative first: if that directory disappeared, another verified occurrence can still supply the poster.
        if (entry.Kind == SavedMediaKind.Video)
            return await LoadLibraryPosterAsync(tile, openManifest, posterCacheDirectory, token).ConfigureAwait(false);
        if (entry.Directory == null || entry.AssetId == null) return null;
        MediaAssetSnapshot manifest = await openManifest(entry.Directory, token).ConfigureAwait(false);
        MediaAssetReference? asset = Matching(manifest, entry);
        if (asset == null) return null;
        if (SavedMediaTypes.Classify(asset.PreviewFileName) == SavedMediaKind.Video)
            return await LoadLibraryPosterAsync(tile, openManifest, posterCacheDirectory, token).ConfigureAwait(false);
        return await KeepGatedAsync(null, ThumbnailDecodePriority.Image, MediaLibraryGrouping.ByteKey(entry), decodeToken =>
            ArchivePage.DecodeThumbnailAsync(new ArchiveAssetRow(manifest, asset), decodeToken, verifiedFiles: Verified, persistTile: true), token).ConfigureAwait(false);
    }

    private static async Task<Bitmap?> LoadLibraryPosterAsync(MediaLibraryTile tile, ManifestOpener openManifest,
        string? posterCacheDirectory, CancellationToken token)
    {
        string? key = MediaLibraryGrouping.ByteKey(tile.Entry) is { } bytes ? bytes + $"@poster{PosterWidth * 2}x{PosterHeight * 2}" : null;
        string assetId = tile.Entry.AssetId ?? string.Empty;
        return await KeepVerifiedPosterAsync(Cache, key, async cancellation =>
        {
            var poster = await PosterPngAsync(tile, openManifest, posterCacheDirectory, cancellation).ConfigureAwait(false);
            if (poster == null) return null;
            assetId = poster.Value.AssetId;
            return poster.Value.Png;
        }, (png, cancellation) => VideoPosterCache.DecodeBitmapAsync(png, assetId, PosterWidth * 2, PosterHeight * 2, cancellation),
            token, verifiedOriginal: async cancellation =>
            {
                await foreach (var (manifest, asset) in PosterSources(tile, openManifest, cancellation).ConfigureAwait(false))
                    if (await VideoPosterCache.VerifyOriginalForWarmHitAsync(manifest, asset, Verified, cancellation).ConfigureAwait(false))
                        return true;
                return false;
            }, boundInput: true).ConfigureAwait(false);
    }

    /// <summary>The verified local poster of the first occurrence that can supply one, or null.</summary>
    internal static async Task<(byte[] Png, string AssetId)?> PosterPngAsync(MediaLibraryTile tile, ManifestOpener openManifest,
        string? posterCacheDirectory, CancellationToken token)
    {
        await foreach (var (manifest, asset) in PosterSources(tile, openManifest, token).ConfigureAwait(false))
        {
            byte[]? png = await VideoPosterCache.GetPngAsync(manifest, asset, posterCacheDirectory, token, Verified).ConfigureAwait(false);
            if (png != null) return (png, asset.AssetId);
        }
        return null;
    }

    private static async IAsyncEnumerable<(MediaAssetSnapshot Manifest, MediaAssetReference Asset)> PosterSources(
        MediaLibraryTile tile, ManifestOpener openManifest, [EnumeratorCancellation] CancellationToken token)
    {
        foreach (MediaLibraryEntry entry in Candidates(tile))
        {
            token.ThrowIfCancellationRequested();
            MediaAssetSnapshot manifest;
            try { manifest = await openManifest(entry.Directory!, token).ConfigureAwait(false); }
            catch (Exception exception) when (exception is not OperationCanceledException) { continue; }
            if (Matching(manifest, entry) is { } asset) yield return (manifest, asset);
        }
    }

    // The index is derived data: only bytes that still match it are shown. A folder source file indexed before it was hashed
    // has no digest yet: a tile never reads it for that (its preview manifest is missing until the gallery, a user action or the
    // background pass hashed it); an index entry from before that digest still matches the hashed manifest, checked by the read below.
    internal static MediaAssetReference? Matching(MediaAssetSnapshot manifest, MediaLibraryEntry entry) =>
        manifest.FindById(entry.AssetId!) is { } asset && asset.Length == entry.Length
        && (entry.FolderItemId != null && entry.Sha256 == null || string.Equals(asset.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)) ? asset : null;

    /// <summary>
    /// Loads and leases a verified local image preview bound to one concrete occurrence and its live authorization check.
    /// Unlike <see cref="LoadAsync"/>, a cache miss never joins the byte-keyed <see cref="Inflight"/> table with another
    /// view's token: cancelling <paramref name="token"/> or failing <paramref name="allowsOccurrence"/> stops the decode
    /// before the occurrence's file is opened, even while another view waits on identical bytes.
    /// </summary>
    internal static Task<Bitmap?> LoadAuthorizedImageAsync(
        MediaLibraryEntry entry,
        ManifestOpener openManifest,
        Func<bool> allowsOccurrence,
        CancellationToken token) =>
        LoadAuthorizedImageAsync(
            Cache,
            entry,
            openManifest,
            allowsOccurrence,
            (manifest, asset, decodeToken) => ArchivePage.DecodeThumbnailAsync(
                new ArchiveAssetRow(manifest, asset),
                decodeToken,
                verifiedFiles: Verified,
                persistTile: true,
                allowsMedia: allowsOccurrence,
                hardDecodeBudget: true),
            token);

    internal static async Task<T?> LoadAuthorizedImageAsync<T>(
        MediaThumbnailCache<T> cache,
        MediaLibraryEntry entry,
        ManifestOpener openManifest,
        Func<bool> allowsOccurrence,
        Func<MediaAssetSnapshot, MediaAssetReference, CancellationToken, Task<T?>> decode,
        CancellationToken token) where T : class, IDisposable
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(openManifest);
        ArgumentNullException.ThrowIfNull(allowsOccurrence);
        ArgumentNullException.ThrowIfNull(decode);

        token.ThrowIfCancellationRequested();
        if (!allowsOccurrence() || entry.Kind != SavedMediaKind.Image
            || entry.Directory == null || entry.AssetId == null)
            return null;

        MediaAssetSnapshot manifest = await openManifest(entry.Directory, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!allowsOccurrence() || manifest.Status != MediaManifestStatus.Available)
            return null;

        MediaAssetReference? asset = Matching(manifest, entry);
        if (asset == null || asset.PreviewOnly
            || SavedMediaTypes.Classify(asset.PreviewFileName) != SavedMediaKind.Image
            || ((entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread))
                && (entry.BooruIdentity is not { } booruIdentity
                    || !BooruMediaProjection.IsTheOriginalOf(asset, booruIdentity)
                    || asset.IsCurrent == entry.Historical)))
            return null;

        string? key = MediaLibraryGrouping.ByteKey(entry);
        if (key != null)
        {
            token.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) return null;
            if (cache.TryAcquire(key) is { } cached)
            {
                if (token.IsCancellationRequested || !allowsOccurrence())
                {
                    cache.Release(cached);
                    token.ThrowIfCancellationRequested();
                    return null;
                }
                return cached;
            }
        }

        token.ThrowIfCancellationRequested();
        if (!allowsOccurrence()) return null;

        T? decoded = await decode(manifest, asset, token).ConfigureAwait(false);
        if (decoded == null) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!allowsOccurrence()) return null;
            T result = key != null ? cache.Add(key, decoded) : decoded;
            decoded = null;
            return result;
        }
        finally
        {
            decoded?.Dispose();
        }
    }
}
