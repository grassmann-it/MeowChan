using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MeowChan.Gallery;

/// <summary>Favorite state across all saved occurrences of one tile's bytes. Unknown: favorites could not be read.</summary>
internal enum MediaLibraryFavoriteState { Unknown, None, Some, All }

/// <summary>
/// One tile of the media page: the occurrence the tile shows and every occurrence of the same bytes in
/// the index. Several occurrences exist only for saved files with equal SHA-256; a file without a hash
/// (captured but never saved) is always a tile of its own. The tile carries no tags, favorites or
/// ratings: those stay with each occurrence and are read per occurrence. Only the favorite summary
/// <paramref name="Favorite"/> is derived over all occurrences, also those a filter hid.
/// </summary>
internal sealed record MediaLibraryTile(MediaLibraryEntry Entry, IReadOnlyList<MediaLibraryEntry> Occurrences,
    MediaLibraryFavoriteState Favorite = MediaLibraryFavoriteState.Unknown)
{
    /// <summary>Distinct threads over all occurrences, not only the ones that passed a filter.</summary>
    internal int ThreadCount => Occurrences.Select(entry => entry.Thread).Distinct().Count();
    /// <summary>Distinct downloaded provider posts (Danbooru) among the occurrences; they are no chan threads.</summary>
    internal int ProviderPostCount => Occurrences.Where(entry => entry.BooruPostId != null).Select(entry => entry.Thread).Distinct().Count();
    /// <summary>Distinct archived threads among the occurrences, without provider posts.</summary>
    internal int ArchivedThreadCount => ThreadCount - ProviderPostCount;
    internal bool IsGroup => Occurrences.Count > 1;
}

/// <summary>
/// Value form of <see cref="MediaLibraryGrouping.ByteKey"/>: the SHA-256 digest as four words plus the length, so grouping a large
/// library hashes and compares numbers instead of building a lowercased "hash:length" string per occurrence. Equal exactly when the
/// string keys are equal: a 64-digit hex hash in any case is parsed; anything else (never written by the archive, but possible in a
/// damaged or foreign cache row) keeps its lowercased text, so it still groups only with the same text and never with a digest.
/// </summary>
internal readonly struct MediaLibraryByteIdentity : IEquatable<MediaLibraryByteIdentity>
{
    private readonly ulong _a, _b, _c, _d;
    private readonly long _length;
    private readonly string? _text; // only for a hash that is not 64 hex digits

    private MediaLibraryByteIdentity(ulong a, ulong b, ulong c, ulong d, long length, string? text) =>
        (_a, _b, _c, _d, _length, _text) = (a, b, c, d, length, text);

    internal long Length => _length;

    /// <summary>The identity of an occurrence, or null exactly when <see cref="MediaLibraryGrouping.ByteKey"/> is null.</summary>
    internal static MediaLibraryByteIdentity? Of(MediaLibraryEntry entry) =>
        entry.Presence == MediaLibraryPresence.Present && !string.IsNullOrEmpty(entry.Sha256) && entry.Length is long length
            ? From(entry.Sha256!, length) : null;

    internal static MediaLibraryByteIdentity From(string sha256, long length)
    {
        ArgumentNullException.ThrowIfNull(sha256);
        ReadOnlySpan<char> hex = sha256;
        if (hex.Length == 64
            && ulong.TryParse(hex[..16], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong a)
            && ulong.TryParse(hex.Slice(16, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong b)
            && ulong.TryParse(hex.Slice(32, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong c)
            && ulong.TryParse(hex.Slice(48, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong d))
            return new(a, b, c, d, length, null);
        return new(0, 0, 0, 0, length, sha256.ToLowerInvariant());
    }

    /// <summary>The string key (<see cref="MediaLibraryGrouping.ByteKey"/>) for callers that store or show it.</summary>
    public override string ToString() => (_text ?? string.Create(64, this, static (span, key) =>
    {
        key._a.TryFormat(span[..16], out _, "x16", CultureInfo.InvariantCulture);
        key._b.TryFormat(span.Slice(16, 16), out _, "x16", CultureInfo.InvariantCulture);
        key._c.TryFormat(span.Slice(32, 16), out _, "x16", CultureInfo.InvariantCulture);
        key._d.TryFormat(span.Slice(48, 16), out _, "x16", CultureInfo.InvariantCulture);
    })) + ":" + _length.ToString(CultureInfo.InvariantCulture);

    public bool Equals(MediaLibraryByteIdentity other) => _a == other._a && _b == other._b && _c == other._c && _d == other._d
        && _length == other._length && string.Equals(_text, other._text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is MediaLibraryByteIdentity other && Equals(other);

    // Cached and foreign digests can share a prefix. Hash all words to keep lookups inexpensive for those rows.
    public override int GetHashCode() => _text == null
        ? HashCode.Combine(_a, _b, _c, _d, _length)
        : HashCode.Combine(StringComparer.Ordinal.GetHashCode(_text), _length);

    public static bool operator ==(MediaLibraryByteIdentity left, MediaLibraryByteIdentity right) => left.Equals(right);
    public static bool operator !=(MediaLibraryByteIdentity left, MediaLibraryByteIdentity right) => !left.Equals(right);
}

/// <summary>Pure query-time step of the media page that merges equal bytes into one tile. No IO, not part of the index.</summary>
internal static class MediaLibraryGrouping
{
    /// <summary>
    /// Tiles in page order. <paramref name="passing"/> are the occurrences that passed the filter; a tile is
    /// shown when at least one of its occurrences passed, so a group matches if any member matches. The
    /// tile is placed by its first passing occurrence in the chosen order, which is also the shown one.
    /// Its occurrence list holds every occurrence of <paramref name="all"/> with the same bytes, in thread order.
    /// <paramref name="isFavorite"/> (may throw <see cref="MediaLibraryFilterException"/> when favorites are unavailable)
    /// gives each tile its favorite state over all those occurrences; without it, or when it throws, the state is unknown.
    /// <paramref name="direction"/> mirrors the sort; <paramref name="userOrder"/> serves the tag count and rating sorts (a group counts its
    /// maximum, so all its occurrences share one key). Both only change where a tile stands, never which tiles there are.
    /// </summary>
    internal static IReadOnlyList<MediaLibraryTile> Build(IEnumerable<MediaLibraryEntry> all, IEnumerable<MediaLibraryEntry> passing,
        MediaLibrarySort sort, bool includeMissing, int seed = 0, Func<MediaLibraryEntry, bool>? isFavorite = null,
        MediaLibrarySortDirection direction = MediaLibrarySortDirection.Default, MediaLibraryUserOrder? userOrder = null)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(passing);
        ILookup<MediaLibraryByteIdentity, MediaLibraryEntry> byHash = ByIdentity(all);
        HashSet<MediaLibraryByteIdentity> seen = new();
        List<MediaLibraryTile> tiles = new();
        bool favoritesReadable = isFavorite != null;
        // "References" counts all occurrences of the bytes (what the tile lists), not only the ones that passed the filter.
        Func<MediaLibraryEntry, int>? references = sort == MediaLibrarySort.References ? OccurrenceCounter(byHash) : null;
        foreach (MediaLibraryEntry entry in MediaLibraryView.Select(passing, sort, includeMissing, seed, direction, references, userOrder))
        {
            if (MediaLibraryByteIdentity.Of(entry) is not { } key)
            {
                // One array serves as the tile's list and as the favorite input.
                MediaLibraryEntry[] single = [entry];
                tiles.Add(new MediaLibraryTile(entry, single, FavoriteOf(single, isFavorite, ref favoritesReadable)));
                continue;
            }
            if (!seen.Add(key)) continue;
            // The shown entry is always part of the list, even if the caller's "all" left it out.
            IEnumerable<MediaLibraryEntry> group = byHash[key];
            MediaLibraryEntry[] occurrences = MediaLibraryView.Select(group.Contains(entry) ? group : group.Append(entry),
                MediaLibrarySort.ByThread, includeMissing: true).ToArray();
            tiles.Add(new MediaLibraryTile(entry, occurrences, FavoriteOf(occurrences, isFavorite, ref favoritesReadable)));
        }
        return tiles;
    }

    /// <summary>
    /// How many saved occurrences of the same bytes an entry has among <paramref name="all"/>, the entry itself included; 1 for an entry
    /// without a provable byte identity. The same number as <c>MediaLibraryTile.Occurrences.Count</c> for that entry's tile.
    /// </summary>
    internal static Func<MediaLibraryEntry, int> OccurrenceCounter(IEnumerable<MediaLibraryEntry> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return OccurrenceCounter(ByIdentity(all));
    }

    private static ILookup<MediaLibraryByteIdentity, MediaLibraryEntry> ByIdentity(IEnumerable<MediaLibraryEntry> all) =>
        all.Select(entry => (Key: MediaLibraryByteIdentity.Of(entry), Entry: entry)).Where(pair => pair.Key != null)
            .ToLookup(pair => pair.Key!.Value, pair => pair.Entry);

    private static Func<MediaLibraryEntry, int> OccurrenceCounter(ILookup<MediaLibraryByteIdentity, MediaLibraryEntry> byHash)
    {
        // Per bytes key: what byHash holds, read once. The "+1" for an entry the caller's "all" left out is decided per
        // entry and never shared through the key, so the count of an entry does not depend on which entry was asked first (a permuted
        // "passing" must give the same order). Membership uses the same value equality as the tile's own occurrence list in Build.
        Dictionary<MediaLibraryByteIdentity, (int Count, HashSet<MediaLibraryEntry> Members)> groups = new();
        return entry =>
        {
            if (MediaLibraryByteIdentity.Of(entry) is not { } key) return 1;
            if (!groups.TryGetValue(key, out (int Count, HashSet<MediaLibraryEntry> Members) group))
            {
                MediaLibraryEntry[] members = byHash[key].ToArray();
                groups[key] = group = (members.Length, new HashSet<MediaLibraryEntry>(members));
            }
            return group.Count + (group.Members.Contains(entry) ? 0 : 1);
        };
    }

    /// <summary>Number of tiles the unfiltered index would give; for "x of y match" counts.</summary>
    internal static int CountTiles(IEnumerable<MediaLibraryEntry> all, bool includeMissing)
    {
        ArgumentNullException.ThrowIfNull(all);
        HashSet<MediaLibraryByteIdentity> hashes = new();
        int count = 0;
        foreach (MediaLibraryEntry entry in all)
        {
            if (entry.Presence != MediaLibraryPresence.Present && !includeMissing) continue;
            if (MediaLibraryByteIdentity.Of(entry) is not { } key || hashes.Add(key)) count++;
        }
        return count;
    }

    /// <summary>
    /// Bytes identity of an occurrence, or null when it cannot be proven: only saved files with a hash and a
    /// length group. Hash case does not matter; the same hash with another length is another group, and a
    /// missing attachment never groups with anything.
    /// </summary>
    internal static string? ByteKey(MediaLibraryEntry entry) =>
        entry.Presence == MediaLibraryPresence.Present && !string.IsNullOrEmpty(entry.Sha256) && entry.Length is long length
            ? entry.Sha256!.ToLowerInvariant() + ":" + length : null;

    internal static bool HasHash(MediaLibraryEntry entry) => entry.Presence == MediaLibraryPresence.Present
        && !string.IsNullOrEmpty(entry.Sha256) && entry.Length != null;

    // Unreadable favorites are "unknown", never "none": once one read fails the rest are not tried again.
    internal static MediaLibraryFavoriteState FavoriteOf(IReadOnlyList<MediaLibraryEntry> occurrences, Func<MediaLibraryEntry, bool>? isFavorite, ref bool readable)
    {
        if (!readable || isFavorite == null) return MediaLibraryFavoriteState.Unknown;
        try
        {
            int favorites = occurrences.Count(isFavorite);
            return favorites == 0 ? MediaLibraryFavoriteState.None : favorites == occurrences.Count ? MediaLibraryFavoriteState.All : MediaLibraryFavoriteState.Some;
        }
        catch (MediaLibraryFilterException) { readable = false; return MediaLibraryFavoriteState.Unknown; }
    }
}
