using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;

namespace MeowChan.Gallery;

/// <summary>An exact local occurrence, not just a byte key. Several occurrences can share a hash.</summary>
internal readonly record struct PhotoHashOccurrence(ResourceId Thread, string? Directory, string? AssetId, string? Sha,
    long? Length, string? Post, int? Position, string? Revision)
{
    internal static PhotoHashOccurrence Of(MediaLibraryEntry entry) => new(entry.Thread, entry.Directory, entry.AssetId,
        entry.Sha256?.ToLowerInvariant(), entry.Length, entry.PostId, entry.Position, entry.AttachmentRevisionKey);

    internal static PhotoHashOccurrence Of(GalleryEntry entry) => new(entry.Key.Thread, entry.Manifest.Directory, entry.Asset.AssetId,
        entry.Asset.Sha256.ToLowerInvariant(), entry.Asset.Length, entry.Post?.PostId, entry.Attachment?.Position,
        entry.AttachmentResolution?.Binding?.Reference.RevisionKey);
}

/// <summary>One admitted library view. Cached rankings are candidates, never verified or display-authorized results.</summary>
internal sealed class PhotoHashReadView
{
    private readonly Dictionary<PhotoHashOccurrence, (MediaLibraryEntry Entry, PhotoHashKey Key)> _occurrences = new();
    private readonly Dictionary<PhotoHashKey, Group> _groups = new();
    private const int RankCapacity = 8;
    private readonly OrderedDictionary<(PhotoHashOccurrence Source, int Distance, int Limit), Ranking> _rankings = new();
    private Projection? _projection;

    internal PhotoHashReadView(IEnumerable<MediaLibraryEntry> entries, long maxBytes, Func<MediaLibraryEntry, bool> admits,
        CancellationToken token)
    {
        foreach (MediaLibraryEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (PhotoHashKey.Of(entry, maxBytes) is not { } key || !admits(entry)) continue;
            if (!_occurrences.TryAdd(PhotoHashOccurrence.Of(entry), (entry, key))) continue;
            if (!_groups.TryGetValue(key, out Group group)) _groups.Add(key, new(entry, null));
            else if (group.Others == null) _groups[key] = group with { Others = [entry] };
            else group.Others.Add(entry);
        }
    }

    private readonly record struct Group(MediaLibraryEntry First, List<MediaLibraryEntry>? Others)
    {
        internal int Count => 1 + (Others?.Count ?? 0);
    }

    internal bool TryGetSource(PhotoHashOccurrence source, out (MediaLibraryEntry Entry, PhotoHashKey Key) match) =>
        _occurrences.TryGetValue(source, out match);

    internal IEnumerable<MediaLibraryEntry> Occurrences(PhotoHashKey key, MediaLibraryEntry origin)
    {
        Group group = _groups[key];
        if (!ReferenceEquals(group.First, origin)) yield return group.First;
        if (group.Others != null)
            foreach (MediaLibraryEntry entry in group.Others)
                if (!ReferenceEquals(entry, origin)) yield return entry;
    }

    private sealed record Projection(ImmutableDictionary<PhotoHashKey, ulong> Hashes, ImmutableHashSet<PhotoHashKey> Skipped,
        List<(PhotoHashKey Key, ulong Hash, MediaLibraryEntry Entry, int Count)> Candidates, int Eligible);

    internal sealed record Ranking(IReadOnlyList<PhotoHashMatch> Matches, int Indexed, int Eligible);

    // Only foreground readers use the projection and LRU, under their own gate. Indexer commits
    // publish a new immutable hash map; readers never see half a SQLite batch.
    private Projection Project(ImmutableDictionary<PhotoHashKey, ulong> hashes, ImmutableHashSet<PhotoHashKey> skipped,
        CancellationToken token)
    {
        if (_projection is { } prior && ReferenceEquals(prior.Hashes, hashes) && ReferenceEquals(prior.Skipped, skipped)) return prior;
        var candidates = new List<(PhotoHashKey, ulong, MediaLibraryEntry, int)>(Math.Min(_groups.Count, hashes.Count));
        foreach (var (key, hash) in hashes)
        {
            token.ThrowIfCancellationRequested();
            if (_groups.TryGetValue(key, out var group) && !skipped.Contains(key))
                candidates.Add((key, hash, group.First, group.Count));
        }
        int eligible = _groups.Count;
        foreach (PhotoHashKey key in skipped)
        {
            token.ThrowIfCancellationRequested();
            if (_groups.ContainsKey(key)) eligible--;
        }
        _rankings.Clear();
        return _projection = new(hashes, skipped, candidates, eligible);
    }

    internal Ranking Rank(PhotoHashOccurrence source, MediaLibraryEntry origin, PhotoHashKey key, ulong hash,
        int distance, int limit, ImmutableDictionary<PhotoHashKey, ulong> hashes, ImmutableHashSet<PhotoHashKey> skipped,
        CancellationToken token)
    {
        Projection projection = Project(hashes, skipped, token);
        var cacheKey = (source, distance, limit);
        if (_rankings.Remove(cacheKey, out Ranking? ranking))
        {
            _rankings.Add(cacheKey, ranking);
            return ranking;
        }
        int exclude = _groups[key].Count == 1 ? 1 : 0;
        ranking = new(PerceptualHash.Rank(hash, distance, limit, Candidates(projection, origin, key), token),
            projection.Candidates.Count - exclude, projection.Eligible - exclude);
        if (_rankings.Count == RankCapacity) _rankings.RemoveAt(0);
        _rankings.Add(cacheKey, ranking);
        return ranking;
    }

    internal IEnumerable<PhotoHashMatch> RankAfter(MediaLibraryEntry origin, PhotoHashKey key, ulong hash, int distance,
        (int, PhotoHashKey) after, ImmutableDictionary<PhotoHashKey, ulong> hashes, ImmutableHashSet<PhotoHashKey> skipped,
        CancellationToken token) => PerceptualHash.RankAfter(hash, distance, after,
            Candidates(Project(hashes, skipped, token), origin, key), token);

    private IEnumerable<(PhotoHashKey Key, ulong Hash, MediaLibraryEntry Entry, int Count)> Candidates(
        Projection projection, MediaLibraryEntry origin, PhotoHashKey key)
    {
        foreach (var candidate in projection.Candidates)
        {
            if (candidate.Key != key) yield return candidate;
            else if (candidate.Count > 1)
            {
                var group = _groups[key];
                yield return (key, candidate.Hash, ReferenceEquals(group.First, origin) ? group.Others![0] : group.First, candidate.Count - 1);
            }
        }
    }
}
