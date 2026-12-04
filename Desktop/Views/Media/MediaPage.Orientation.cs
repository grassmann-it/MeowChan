using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly VerifiedFileMemo _orientationVerification = new();
    // P-059: what the header said, per byte identity, for the life of the page. The orientation is a function of the bytes alone and
    // a probe reads only bytes that proved the indexed SHA-256, so an answer stays true for every occurrence of the same bytes and
    // every later sort or filter pass. An exchanged file has another digest (another key); an unreadable one is not remembered.
    private readonly ImageOrientationMemo _orientationMemo = new();

    /// <summary>
    /// How many image headers the orientation filter may read at once: the existing hashing parallelism setting (both read whole
    /// local files' worth of disk). Unset: the hasher's default.
    /// </summary>
    internal Func<int>? OrientationProbeParallelism { get; set; }

    /// <summary>How many image headers the orientation filter has read in this page's life; lets a test see the memo work.</summary>
    internal int OrientationProbeCount => _orientationMemo.Probes;

    private Func<MediaLibraryEntry, CancellationToken, bool>? CaptureOrientationFilter()
    {
        if (Included(MediaFilterField.Orientation) is not { Value: string wanted }) return null;
        return (entry, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (entry.Presence != MediaLibraryPresence.Present || MediaLibraryFilterEngine.KindOf(entry) != MediaLibraryKindFilter.Image)
                return false;
            if (entry.Directory == null || entry.AssetId == null || entry.Sha256 == null || entry.Length == null)
                return wanted == "unknown";
            return string.Equals(OrientationOf(entry, token), wanted, StringComparison.Ordinal);
        };
    }

    /// <summary>
    /// Reads the headers the orientation filter will need for <paramref name="candidates"/> before it walks them: every image whose
    /// bytes have no answer yet, at most <see cref="OrientationProbeParallelism"/> at a time, off the UI thread (the background
    /// presentation calls this). Bytes already answered are not opened again.
    /// </summary>
    private Action<IReadOnlyList<MediaLibraryEntry>, CancellationToken>? CaptureOrientationPrefetch()
    {
        if (Included(MediaFilterField.Orientation) is null) return null;
        int budget = Math.Clamp(OrientationProbeParallelism?.Invoke() ?? FolderSourceHasher.DefaultParallelism,
            FolderSourceHasher.MinimumParallelism, FolderSourceHasher.ParallelismCeiling);
        return (candidates, token) => _orientationMemo.Prefetch(
            candidates.Where(entry => entry.Presence == MediaLibraryPresence.Present
                && MediaLibraryFilterEngine.KindOf(entry) == MediaLibraryKindFilter.Image),
            budget, entry => ProbeOrientation(entry, entry.Directory!, token), token);
    }

    // The answer for the entry's bytes: from the memo, else from its header (remembered unless it could not be read).
    private string? OrientationOf(MediaLibraryEntry entry, CancellationToken token) =>
        ImageOrientationMemo.KeyOf(entry) is { } key ? _orientationMemo.Get(key, () => ProbeOrientation(entry, entry.Directory!, token)) : "unknown";

    // Only the background presentation calls this, after projecting the current content boundary.
    private string? ProbeOrientation(MediaLibraryEntry entry, string directory, CancellationToken token)
    {
        try
        {
            MediaAssetSnapshot manifest = OpenManifestAsync(directory, token).GetAwaiter().GetResult();
            if (MediaTileThumbnails.Matching(manifest, entry) is not { } asset) return "unknown";
            token.ThrowIfCancellationRequested();
            using Stream bytes = manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _orientationVerification, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return ReadImageOrientation(bytes, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException or NotSupportedException)
        {
            return "unknown";
        }
    }

    internal static string? ReadImageOrientation(Stream bytes, CancellationToken token)
    {
        using ReaderPreviewHeaderProbe.HeaderWindowStream header = new(bytes, ReaderPreviewReservation.HeaderReadCeilingBytes);
        if (ApngAnimation.HasAnimationControl(header, token)) return null;
        using SKManagedStream managed = new(header, disposeManagedStream: false);
        using SKCodec? codec = SKCodec.Create(managed);
        if (codec == null) return "unknown";
        if (codec.EncodedFormat == SKEncodedImageFormat.Gif || codec.FrameCount > 1) return null;
        return ImageOrientation.Classify(ImageOrientation.DisplaySize(codec));
    }
}

/// <summary>
/// Orientation answers of image headers by byte identity (SHA-256 and length, see <see cref="MediaLibraryByteIdentity"/>), shared by
/// the sort and filter passes of one media page (P-059). Thread safe: the prefetch probes in parallel. A header that could not be
/// read ("unknown") is not remembered, so a file that becomes readable again is probed again; animations (null) and the three shapes
/// are. Bounded by the distinct images of the page's index.
/// </summary>
internal sealed class ImageOrientationMemo
{
    internal readonly record struct Key(MediaLibraryByteIdentity Bytes);

    private readonly ConcurrentDictionary<Key, string?> _answers = new();
    private int _probes;

    internal int Probes => Volatile.Read(ref _probes);
    internal int Count => _answers.Count;

    internal static Key? KeyOf(MediaLibraryEntry entry) =>
        entry.Directory != null && entry.AssetId != null && MediaLibraryByteIdentity.Of(entry) is { } bytes ? new Key(bytes) : null;

    internal bool Knows(Key key) => _answers.ContainsKey(key);

    internal string? Get(Key key, Func<string?> probe)
    {
        if (_answers.TryGetValue(key, out string? known)) return known;
        Interlocked.Increment(ref _probes);
        string? answer = probe();
        if (answer != "unknown") _answers.TryAdd(key, answer);
        return answer;
    }

    /// <summary>
    /// Probes every entry of <paramref name="candidates"/> whose bytes have no answer yet, each byte identity once, at most
    /// <paramref name="budget"/> at a time. Nothing to do for fewer than two: the filter reads a single header itself.
    /// </summary>
    internal void Prefetch(IEnumerable<MediaLibraryEntry> candidates, int budget, Func<MediaLibraryEntry, string?> probe, CancellationToken token)
    {
        Dictionary<Key, MediaLibraryEntry> missing = new();
        foreach (MediaLibraryEntry entry in candidates)
            if (KeyOf(entry) is { } key && !Knows(key)) missing.TryAdd(key, entry);
        if (missing.Count < 2) return;
        Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, budget), CancellationToken = token },
            pair => Get(pair.Key, () => probe(pair.Value)));
    }
}
