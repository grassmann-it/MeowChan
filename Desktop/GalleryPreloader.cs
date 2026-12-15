using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.Desktop;

/// <summary>
/// An immutable, bounded view of the gallery around the shown image. The shell creates it on the UI thread before starting
/// background work, so the preloader never observes the mutable live gallery list.
/// </summary>
internal sealed class GalleryPreloadWindow
{
    private GalleryPreloadWindow(IReadOnlyList<GalleryEntry> entries, int index, int ahead, int behind)
    {
        Entries = entries;
        Index = index;
        Ahead = ahead;
        Behind = behind;
    }

    internal IReadOnlyList<GalleryEntry> Entries { get; }
    internal int Index { get; }
    internal int Ahead { get; }
    internal int Behind { get; }

    /// <summary>Copies only the shown image and its configured neighbors, preserving their gallery order.</summary>
    internal static GalleryPreloadWindow Capture(IReadOnlyList<GalleryEntry> source, int index, int ahead, int behind)
    {
        ArgumentNullException.ThrowIfNull(source);
        int count = source.Count;
        int safeAhead = Math.Max(0, ahead);
        int safeBehind = Math.Max(0, behind);
        if (count == 0 || index < 0 || index >= count)
            return new(Array.AsReadOnly(Array.Empty<GalleryEntry>()), -1, safeAhead, safeBehind);

        int start = (int)Math.Max(0L, (long)index - safeBehind);
        int end = (int)Math.Min((long)count - 1, (long)index + safeAhead);
        GalleryEntry[] snapshot = new GalleryEntry[end - start + 1];
        for (int position = start; position <= end; position++) snapshot[position - start] = source[position];
        return new(Array.AsReadOnly(snapshot), index - start, safeAhead, safeBehind);
    }
}

/// <summary>
/// After the gallery shows an image, decodes the images around it (a number after it and a number before it, nearest first) into
/// the shared <see cref="GalleryImageCache"/> in the background, so stepping either way shows them at once. It works one image at a
/// time behind the decode of the shown image, skips videos, animations and other files, stays inside the memory budget
/// of the cache (it stops before the images around the shown one would not fit, so it never pushes out its own work) and is
/// cancelled as soon as the user moves on. Failures are ignored: the image is decoded normally when it is shown.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The gate never allocates a native wait handle and remains usable while a canceled run drains.")]
internal sealed class GalleryPreloader<T> where T : class, IDisposable
{
    internal delegate Task<(T Bitmap, GalleryImageInfo Info)> Decoder(GalleryEntry entry, Stream verifiedSource,
        GalleryDecodeRequest request, CancellationToken token);

    private readonly GalleryImageCache<T> _cache;
    private readonly Decoder _decode;
    private readonly TimeSpan _delay;
    private readonly PixelDecodeAdmission _originals;
    private CancellationTokenSource? _active;
    private readonly SemaphoreSlim _runs = new(1, 1);

    /// <param name="cache">Where the images go (the shared cache of the gallery in the application).</param>
    /// <param name="decode">The background decoder (<see cref="GalleryImageDecoder.DecodeBackgroundAsync"/> in the application).</param>
    /// <param name="delay">Quiet time after the shown image before the first decode starts (default 150 ms), so holding the arrow key preloads nothing.</param>
    /// <param name="originals">Admission shared with the reader by default.</param>
    internal GalleryPreloader(GalleryImageCache<T> cache, Decoder decode, TimeSpan? delay = null, PixelDecodeAdmission? originals = null)
    {
        _cache = cache;
        _decode = decode;
        _delay = delay ?? TimeSpan.FromMilliseconds(150);
        _originals = originals ?? GalleryImageDecoder.BackgroundOriginals;
    }

    /// <summary>Decodes finished (stored in the cache) since the preloader was made; tests and diagnostics.</summary>
    internal int Decoded => Volatile.Read(ref _decoded);
    private int _decoded;

    /// <summary>Cancels what is running. Call it when the viewer moves on or closes.</summary>
    internal void Cancel() => CancelRun(Interlocked.Exchange(ref _active, null));

    private static void CancelRun(CancellationTokenSource? source)
    {
        try { source?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Replaces the running preload with the immutable bounded window. The returned task ends when the work is done or cancelled
    /// and never throws.
    /// </summary>
    internal Task Schedule(GalleryPreloadWindow window, GalleryDecodeRequest.Fit fit, Func<GalleryEntry, bool>? allowsMedia = null,
        Func<IntegrityReadMeter.Scope>? measureBackgroundReads = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        if ((window.Ahead <= 0 && window.Behind <= 0) || _cache.BudgetBytes <= 0
            || window.Index < 0 || window.Index >= window.Entries.Count)
        {
            Cancel();
            return Task.CompletedTask;
        }
        CancellationTokenSource source = new();
        CancelRun(Interlocked.Exchange(ref _active, source));
        // RunAsync may reach identity/stat/hash work before its first await when the delay is zero or an await completes inline.
        // Queue the whole runner explicitly: Task.Yield would resume on the caller's context, while this keeps every filesystem
        // operation below on the pool even for a completed delay/verification task.
        return Task.Run(() => RunAsync(window, fit, source, allowsMedia, measureBackgroundReads), CancellationToken.None);
    }

    /// <summary>
    /// Compatibility seam for callers that already have a complete list. It snapshots only the configured neighborhood before
    /// handing work to the background runner; the runner never receives the caller's potentially mutable list.
    /// </summary>
    internal Task Schedule(IReadOnlyList<GalleryEntry> entries, int index, GalleryDecodeRequest.Fit fit,
        int? ahead = null, int? behind = null)
    {
        int after = ahead ?? GalleryImageCache.PreloadAhead, before = behind ?? GalleryImageCache.PreloadBehind;
        return Schedule(GalleryPreloadWindow.Capture(entries, index, after, before), fit);
    }

    private async Task<long> TouchVerifiedAsync(GalleryEntry entry, GalleryDecodeRequest.Fit fit, CancellationToken token)
    {
        string? key = GalleryImageCache.KeyOf(entry);
        if (key == null || !_cache.HasCandidate(key, fit)) return -1;
        GalleryImageCache.FileValidity? validity = GalleryImageCache.Capture(entry, _cache.IdentityOf);
        if (!await GalleryImageCache.VerifyForCacheAsync(_cache, entry, validity, token).ConfigureAwait(false))
            return -1;
        token.ThrowIfCancellationRequested();
        return _cache.Touch(key, fit, validity!);
    }

    private async Task RunAsync(GalleryPreloadWindow preloadWindow, GalleryDecodeRequest.Fit fit, CancellationTokenSource source,
        Func<GalleryEntry, bool>? allowsMedia, Func<IntegrityReadMeter.Scope>? measureBackgroundReads)
    {
        CancellationToken token = source.Token;
        bool entered = false;
        try
        {
            await _runs.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            token.ThrowIfCancellationRequested();
            if (_delay > TimeSpan.Zero) await Task.Delay(_delay, token).ConfigureAwait(false);
            using IntegrityReadMeter.Scope? reads = measureBackgroundReads?.Invoke();
            long budget = _cache.BudgetBytes;
            // The memory of the window: the shown image plus what was kept or decoded for its neighbors. Upper bound of an image
            // not decoded yet: the whole viewport.
            long viewportBytes = (long)Math.Ceiling(Math.Max(1, fit.PhysicalWidth) * Math.Max(1, fit.PhysicalHeight)) * 4;
            long window = Math.Max(0, await TouchVerifiedAsync(preloadWindow.Entries[preloadWindow.Index], fit, token).ConfigureAwait(false));
            foreach (int position in GalleryPreload.Plan(preloadWindow.Entries.Count, preloadWindow.Index,
                preloadWindow.Ahead, preloadWindow.Behind))
            {
                token.ThrowIfCancellationRequested();
                GalleryEntry entry = preloadWindow.Entries[position];
                if (!GalleryPreload.Eligible(entry) || GalleryImageCache.KeyOf(entry) is not { } key) continue;
                if (allowsMedia?.Invoke(entry) == false) continue;
                if (window + viewportBytes > budget)
                {
                    // A kept bitmap can be smaller than the viewport estimate. If it cannot be
                    // reused, stop instead of pushing out the nearer ones. No new decode here.
                    long kept = await TouchVerifiedAsync(entry, fit, token).ConfigureAwait(false);
                    if (kept < 0) break;
                    window += kept;
                    continue;
                }
                bool hasCandidate = _cache.HasCandidate(key, fit);
                GalleryImageCache.FileValidity? validity = GalleryImageCache.Capture(entry, _cache.IdentityOf); // before the decode reads the file
                if (validity == null) { _cache.InvalidateSource(key, entry.Asset.Path); continue; }
                (T bitmap, GalleryImageInfo info) decoded;
                try
                {
                    // Charge every rented segment until the verified stream returns it.
                    using IDisposable? input = await _originals.AcquireWithinBudgetAsync(PooledMediaSource.BufferBytes(entry.Asset.Length), token)
                        .ConfigureAwait(false);
                    if (input == null)
                    {
                        if (hasCandidate)
                        {
                            long kept = await TouchVerifiedAsync(entry, fit, token).ConfigureAwait(false);
                            if (kept >= 0) window += kept;
                        }
                        continue;
                    }
                    // A kept bitmap needs only the stable handle proof. A cold decode still receives one buffered,
                    // verified snapshot; a remembered handle is loaded without a second hash in that case.
                    MediaAssetSnapshot.PreloadVerifiedRead read = await entry.Manifest.OpenPreloadVerifiedReadAsync(
                        entry.Asset.AssetId, Config.MediaDecoderOptions.Current.ImageBytes, _cache.VerifiedFiles, requireBuffered: !hasCandidate,
                        token).ConfigureAwait(false);
                    using Stream verified = read.Source;
                    // The candidate can become invalid or be evicted while verifying. A fallback decode
                    // uses the same verified bytes, not a second pass over the original.
                    if (!validity.IsCurrent()) continue;
                    if (hasCandidate)
                    {
                        long kept = _cache.Touch(key, fit, validity);
                        if (kept >= 0) { window += kept; continue; }
                    }
                    // A remembered handle carried no bytes. If its candidate disappeared meanwhile, leave the
                    // decode to the next preload instead of reading the original a second time.
                    if (!read.IsBuffered) continue;
                    // No I/O or budget waits on the codec gate. The RIFF probe and Skia only seek in memory.
                    if (GifFrameDecoder.IsAnimatedWebp(verified, token)) continue;
                    decoded = await _decode(entry, verified, fit, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    if (hasCandidate) _cache.InvalidateSource(key, entry.Asset.Path);
                    continue;
                }
                try { token.ThrowIfCancellationRequested(); }
                catch
                {
                    decoded.bitmap.Dispose();
                    throw;
                }
                // A replacement during decode is not a cacheable proof. The decoder's result is not shown by the preloader.
                if (decoded.info.StillFrame || !validity.IsCurrent()) { decoded.bitmap.Dispose(); continue; }
                // The manifest reader already remembered the exact verified handle. Do not replace that stable
                // proof with the weaker path identity captured before the open.
                // Keep it (the lease of Add is not needed: nobody shows it yet) and let go of it.
                T stored = _cache.Add(key, decoded.bitmap, decoded.info, validity);
                window += _cache.BytesOf(stored);
                Interlocked.Increment(ref _decoded);
                _cache.Release(stored);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            Interlocked.CompareExchange(ref _active, null, source);
            source.Dispose();
            if (entered) _runs.Release();
        }
    }
}

/// <summary>Which images the gallery preloads and in which order.</summary>
internal static class GalleryPreload
{
    /// <summary>
    /// Whether an entry can be considered for preloading. WebP is checked for animation before decoding.
    /// </summary>
    internal static bool Eligible(GalleryEntry entry) =>
        entry.Kind is SavedMediaKind.Image or SavedMediaKind.Unknown
        && GifFrameDecoder.AnimationFormat(entry) != SKEncodedImageFormat.Gif
        && entry.Asset.Length <= Config.MediaDecoderOptions.Current.ImageBytes;

    /// <summary>
    /// Positions to preload, nearest first, alternating the directions while both have images left: index+1, index-1, index+2, ...
    /// Never the index itself and never outside 0..count-1.
    /// </summary>
    internal static IEnumerable<int> Plan(int count, int index, int ahead, int behind)
    {
        int next = 1, previous = 1;
        while (next <= ahead || previous <= behind)
        {
            if (next <= ahead)
            {
                if (index + next < count) yield return index + next;
                next++;
            }
            if (previous <= behind)
            {
                if (index - previous >= 0) yield return index - previous;
                previous++;
            }
        }
    }
}
