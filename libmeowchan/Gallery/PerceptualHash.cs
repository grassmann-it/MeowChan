using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace MeowChan.Gallery;

internal enum PhotoHashSearchStatus { Ready, Indexing, Disabled, SourceUnavailable, IndexUnavailable, NoPoster, VideoPostersDisabled }
internal sealed record PhotoHashMatch(MediaLibraryEntry Entry, int Distance, int OccurrenceCount)
{
    internal PhotoHashKey Key { get; init; }
}
internal sealed record VideoPosterCoverage(int Indexed, int WithPoster, int WithoutPoster);
internal sealed record PhotoHashSearchResult(PhotoHashSearchStatus Status, long ContentGeneration,
    IReadOnlyList<PhotoHashMatch> Matches, int IndexedCount, int EligibleCount, VideoPosterCoverage? VideoPosters = null);

internal readonly record struct PhotoHashKey(string Sha256, long Length, string? PosterSha256 = null) : IComparable<PhotoHashKey>
{
    public int CompareTo(PhotoHashKey other)
    {
        int sha = string.CompareOrdinal(Sha256, other.Sha256);
        if (sha != 0) return sha;
        int length = Length.CompareTo(other.Length);
        return length != 0 ? length : string.CompareOrdinal(PosterSha256, other.PosterSha256);
    }

    internal static PhotoHashKey? Of(MediaLibraryEntry entry, long maxBytes, SavedMediaKind kind = SavedMediaKind.Image) =>
        !entry.Historical && entry.Presence == MediaLibraryPresence.Present && entry.Variant == "original"
        && !entry.IsPreviewOnly && entry.Kind == kind && entry.Directory != null && !string.IsNullOrEmpty(entry.AssetId)
        && entry.Length is long length && length > 0 && length <= maxBytes
        && entry.Sha256 is { Length: 64 } sha && sha.All(Uri.IsHexDigit)
            ? new(sha.ToLowerInvariant(), length) : null;
}

internal static class PerceptualHash
{
    internal const string Algorithm = "photo-dct-v1";
    internal const int Side = 32;
    private static readonly (int X, int Y)[] Frequencies = Zigzag().Take(64).ToArray();
    private static readonly int[,] Basis = MakeBasis();

    private static IEnumerable<(int, int)> Zigzag()
    {
        // First AC is (1,0); even diagonals traverse in increasing x in y-down image coordinates.
        for (int diagonal = 1; diagonal < Side; diagonal++)
            for (int i = 0; i <= diagonal; i++)
                yield return diagonal % 2 == 0 ? (i, diagonal - i) : (diagonal - i, i);
    }

    private static int[,] MakeBasis()
    {
        int[,] basis = new int[Side, Side];
        for (int f = 0; f < Side; f++)
            for (int n = 0; n < Side; n++)
                basis[f, n] = (int)Math.Round((1 << 20) * (f == 0 ? Math.Sqrt(0.5) : 1)
                    * Math.Cos(Math.PI * (2 * n + 1) * f / (2 * Side)), MidpointRounding.AwayFromZero);
        return basis;
    }

    internal static ulong Compute(ReadOnlySpan<byte> luma)
    {
        if (luma.Length != Side * Side) throw new ArgumentException("Expected 32 by 32 luma samples.", nameof(luma));
        int xCount = Frequencies.Max(f => f.X) + 1;
        Span<long> horizontal = stackalloc long[Side * xCount];
        for (int y = 0; y < Side; y++)
            for (int u = 0; u < xCount; u++)
            {
                long sum = 0;
                for (int x = 0; x < Side; x++) sum += luma[y * Side + x] * Basis[u, x];
                horizontal[y * xCount + u] = sum;
            }

        Span<long> coefficients = stackalloc long[64];
        for (int i = 0; i < coefficients.Length; i++)
        {
            (int u, int v) = Frequencies[i];
            long sum = 0;
            for (int y = 0; y < Side; y++) sum += horizontal[y * xCount + u] * Basis[v, y];
            coefficients[i] = sum;
        }
        Span<long> sorted = stackalloc long[64];
        coefficients.CopyTo(sorted);
        sorted.Sort();
        long doubledMedian = sorted[31] + sorted[32];
        ulong hash = 0;
        for (int i = 0; i < coefficients.Length; i++)
            if (2 * coefficients[i] > doubledMedian) hash |= 1UL << i;
        return hash;
    }

    internal static IReadOnlyList<PhotoHashMatch> Rank(ulong source, int threshold, int limit,
        IEnumerable<(PhotoHashKey Key, ulong Hash, MediaLibraryEntry Entry, int Count)> candidates, CancellationToken token)
    {
        var best = new PriorityQueue<PhotoHashMatch, (int, PhotoHashKey)>(
            Comparer<(int, PhotoHashKey)>.Create((a, b) => b.CompareTo(a)));
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            int distance = BitOperations.PopCount(source ^ candidate.Hash);
            if (distance > threshold) continue;
            var priority = (distance, candidate.Key);
            if (best.Count == limit)
            {
                if (best.TryPeek(out _, out var worst) && priority.CompareTo(worst) >= 0) continue;
                best.Dequeue();
            }
            best.Enqueue(new(candidate.Entry, distance, candidate.Count) { Key = candidate.Key }, priority);
        }
        PhotoHashMatch[] ordered = new PhotoHashMatch[best.Count];
        for (int i = ordered.Length - 1; i >= 0; i--) ordered[i] = best.Dequeue();
        return Array.AsReadOnly(ordered);
    }

    // The usual search selects just top-K. Only if one of those fails verification do we
    // heapify the tail in linear time and pop additional matches, without rescanning per miss.
    internal static IEnumerable<PhotoHashMatch> RankAfter(ulong source, int threshold, (int, PhotoHashKey) after,
        IEnumerable<(PhotoHashKey Key, ulong Hash, MediaLibraryEntry Entry, int Count)> candidates, CancellationToken token)
    {
        IEnumerable<(PhotoHashMatch Element, (int, PhotoHashKey) Priority)> Tail()
        {
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                int distance = BitOperations.PopCount(source ^ candidate.Hash);
                var priority = (distance, candidate.Key);
                if (distance <= threshold && priority.CompareTo(after) > 0)
                    yield return (new(candidate.Entry, distance, candidate.Count) { Key = candidate.Key }, priority);
            }
        }

        var remaining = new PriorityQueue<PhotoHashMatch, (int, PhotoHashKey)>(Tail());
        while (remaining.TryDequeue(out var match, out _))
        {
            token.ThrowIfCancellationRequested();
            yield return match;
        }
    }
}
