using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly VerifiedFileMemo _orientationVerification = new();
    // P-059: header shapes outlive one presentation; a changed file (other identity, length or digest) is read again.
    private readonly ImageShapeMemo _orientationShapes = new();

    /// <summary>
    /// Files whose headers the orientation term reads at the same time: the configured folder source hashing parallelism (Settings,
    /// "Files hashed at the same time"), the existing budget for reading local media files. Unset: that setting's default.
    /// </summary>
    internal Func<int>? OrientationProbeParallelismSource { get; set; }

    private MediaOrientationFilter? CaptureOrientationFilter()
    {
        if (Included(MediaFilterField.Orientation) is not { Value: string wanted }) return null;
        int parallelism = OrientationProbeParallelismSource?.Invoke() ?? FolderSourceHasher.DefaultParallelism;
        return new MediaOrientationFilter(wanted, _orientationShapes, ResolveOrientationSourceAsync, parallelism, MeasureBackgroundReads);
    }

    // Only the background presentation calls this, after projecting the current content boundary.
    private async Task<MediaOrientationSource?> ResolveOrientationSourceAsync(MediaLibraryEntry entry, string directory, CancellationToken token)
    {
        MediaAssetSnapshot manifest = await OpenManifestAsync(directory, token).ConfigureAwait(false);
        if (MediaTileThumbnails.Matching(manifest, entry) is not { } asset) return null;
        token.ThrowIfCancellationRequested();
        return new MediaOrientationSource(asset.Path, asset.Length, asset.Sha256,
            cancel => manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _orientationVerification, cancel));
    }

    internal static string? ReadImageOrientation(Stream bytes, CancellationToken token) => ImageOrientation.ReadShape(bytes, token).Orientation;

    private Task<double?> ReadPanelImageAspectAsync(GalleryEntry entry, CancellationToken token) =>
        Task.Run<double?>(async () =>
        {
            ImageHeaderShape shape = await _orientationShapes.GetOrReadAsync(entry.Asset.Path, entry.Asset.Length,
                entry.Asset.Sha256, cancel => GallerySidebarOriginal.OpenAsync(entry, cancel), token).ConfigureAwait(false);
            return shape.Readable ? MediaLibraryEntry.AspectOf(shape.DisplaySize.Width, shape.DisplaySize.Height) : null;
        }, token);
}

/// <summary>The file behind one library entry: where it is, what the manifest says its bytes are, and how to open them verified.</summary>
internal sealed record MediaOrientationSource(string Path, long Length, string Sha256, Func<CancellationToken, Task<Stream>> Open);

/// <summary>
/// One presentation's orientation term. Before the entries are matched, <see cref="Prefetch"/> settles every asset that is not known yet:
/// the session's <see cref="ImageShapeMemo"/> answers unchanged files without opening them, the rest are read asynchronously with at most
/// the configured number of header reads at the same time. The rows and the text tally can name the same saved asset through different
/// occurrences; it is settled once per presentation. An unreadable or vanished file counts as "unknown" (and is tried again next time).
/// </summary>
internal sealed class MediaOrientationFilter
{
    private readonly record struct AssetKey(string Directory, string AssetId, string Sha256, long Length);

    private readonly string _wanted;
    private readonly ImageShapeMemo _shapes;
    private readonly Func<MediaLibraryEntry, string, CancellationToken, Task<MediaOrientationSource?>> _resolve;
    private readonly Func<IntegrityReadMeter.Scope>? _measureBackgroundReads;
    private readonly ConcurrentDictionary<AssetKey, string?> _orientations = new();

    internal MediaOrientationFilter(string wanted, ImageShapeMemo shapes,
        Func<MediaLibraryEntry, string, CancellationToken, Task<MediaOrientationSource?>> resolve, int parallelism,
        Func<IntegrityReadMeter.Scope>? measureBackgroundReads = null)
    {
        _wanted = wanted ?? throw new ArgumentNullException(nameof(wanted));
        _shapes = shapes ?? throw new ArgumentNullException(nameof(shapes));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _measureBackgroundReads = measureBackgroundReads;
        Parallelism = Math.Clamp(parallelism, FolderSourceHasher.MinimumParallelism, FolderSourceHasher.ParallelismCeiling);
    }

    /// <summary>Most header reads at the same time.</summary>
    internal int Parallelism { get; }

    /// <summary>
    /// Settles the orientation of every not yet known asset among <paramref name="entries"/>, at most <see cref="Parallelism"/> at a
    /// time. Blocks the calling (background) thread until done; cancellation ends it with <see cref="OperationCanceledException"/>.
    /// </summary>
    internal void Prefetch(IEnumerable<MediaLibraryEntry> entries, CancellationToken token)
    {
        List<(AssetKey Key, MediaLibraryEntry Entry)> missing = new();
        HashSet<AssetKey> seen = new();
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (Probed(entry, out AssetKey key) && !_orientations.ContainsKey(key) && seen.Add(key)) missing.Add((key, entry));
        }
        if (missing.Count == 0) return;
        using IntegrityReadMeter.Scope? readBudget = _measureBackgroundReads?.Invoke();
        ParallelOptions options = new() { MaxDegreeOfParallelism = Parallelism, CancellationToken = token };
        Parallel.ForEachAsync(missing, options, async (item, cancel) =>
        {
            string? orientation = await ProbeAsync(item.Entry, item.Key.Directory, cancel).ConfigureAwait(false);
            _orientations.TryAdd(item.Key, orientation);
        }).GetAwaiter().GetResult();
    }

    internal bool Matches(MediaLibraryEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Presence != MediaLibraryPresence.Present || MediaLibraryFilterEngine.KindOf(entry) != MediaLibraryKindFilter.Image)
            return false;
        if (!Probed(entry, out AssetKey key)) return _wanted == "unknown";
        if (!_orientations.TryGetValue(key, out string? orientation))
        {
            // Not prefetched (a caller that matches directly): settle this one alone.
            using var readBudget = _measureBackgroundReads?.Invoke();
            orientation = ProbeAsync(entry, key.Directory, token).GetAwaiter().GetResult();
            orientation = _orientations.GetOrAdd(key, orientation);
        }
        return string.Equals(orientation, _wanted, StringComparison.Ordinal);
    }

    private static bool Probed(MediaLibraryEntry entry, out AssetKey key)
    {
        key = default;
        if (entry.Presence != MediaLibraryPresence.Present || MediaLibraryFilterEngine.KindOf(entry) != MediaLibraryKindFilter.Image)
            return false;
        if (entry.Directory == null || entry.AssetId == null || entry.Sha256 == null || entry.Length is not long length) return false;
        key = new AssetKey(entry.Directory, entry.AssetId, entry.Sha256, length);
        return true;
    }

    private async Task<string?> ProbeAsync(MediaLibraryEntry entry, string directory, CancellationToken token)
    {
        try
        {
            if (await _resolve(entry, directory, token).ConfigureAwait(false) is not { } source) return "unknown";
            ImageHeaderShape shape = await _shapes.GetOrReadAsync(source.Path, source.Length, source.Sha256, source.Open, token)
                .ConfigureAwait(false);
            return shape.Orientation;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException or NotSupportedException)
        {
            return "unknown";
        }
    }
}
