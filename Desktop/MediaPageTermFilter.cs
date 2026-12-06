using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>The key of the tagging queue a media index entry would have (the fields <see cref="TagQueueItem.From(MediaLibraryEntry, DateTimeOffset)"/> uses).</summary>
internal static class TagQueueKeys
{
    /// <summary>The queue key of the occurrence, or null when it has no saved asset to be queued.</summary>
    internal static TagQueueKey? Of(MediaLibraryEntry entry) =>
        entry.Directory is { } directory && entry.AssetId is { } asset
            ? TagQueueKey.From(entry.Thread, directory, asset, entry.PostId, entry.Position, entry.ImportItemId, entry.BooruPostId)
            : null;

    /// <summary>The keys of every entry of a queue snapshot (all states: a finished entry is still in the queue until it is removed).</summary>
    internal static IReadOnlySet<TagQueueKey> Set(TagQueueSnapshot snapshot) => snapshot.Items.Select(item => item.Key).ToHashSet();
}

/// <summary>
/// MP4: the provider's tags of the downloaded Booru media, by post id, read from one catalog snapshot (read-only, no network). Names are
/// kept in lower case, the way <see cref="MediaFilterTerm.SourceTag"/> spells them. An entry that is no provider medium has none.
/// Stored as a deduplicated lowercase tag table plus a packed flat index arena so large catalogs avoid per-post string arrays and never
/// pin the source <see cref="BooruCatalogSnapshot"/> strongly.
/// </summary>
internal sealed class MediaSourceTagIndex
{
    private readonly record struct TagSlice(int Offset, int Count);

    private readonly WeakReference<BooruCatalogSnapshot>? _catalog;
    private readonly Dictionary<BooruPostKey, TagSlice> _byPost;
    private readonly string[] _tagTable;
    private readonly ushort[]? _indices16;
    private readonly int[]? _indices32;

    private MediaSourceTagIndex(BooruCatalogSnapshot? catalog, Dictionary<BooruPostKey, TagSlice> byPost,
        string[] tagTable, ushort[]? indices16, int[]? indices32)
    {
        _catalog = catalog is null ? null : new WeakReference<BooruCatalogSnapshot>(catalog);
        _byPost = byPost;
        _tagTable = tagTable;
        _indices16 = indices16;
        _indices32 = indices32;
    }

    internal static MediaSourceTagIndex Empty { get; } = new(null, new Dictionary<BooruPostKey, TagSlice>(),
        Array.Empty<string>(), null, null);

    /// <summary>The snapshot this index was made from while it is still alive (null for <see cref="Empty"/> or once collected).</summary>
    internal BooruCatalogSnapshot? Catalog =>
        _catalog is not null && _catalog.TryGetTarget(out BooruCatalogSnapshot? target) ? target : null;

    internal bool IsFor(BooruCatalogSnapshot catalog) =>
        _catalog is not null && _catalog.TryGetTarget(out BooruCatalogSnapshot? target) && ReferenceEquals(target, catalog);

    internal int PostCount => _byPost.Count;
    internal int UniqueTagCount => _tagTable.Length;

    internal static MediaSourceTagIndex From(BooruCatalogSnapshot catalog, bool artistsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Dictionary<BooruPostKey, TagSlice> byPost = new(artistsOnly ? 0 : catalog.Posts.Count);
        Dictionary<string, int> normalizedIds = new(StringComparer.Ordinal);
        Dictionary<string, int> rawToNormalizedId = new(StringComparer.Ordinal);
        List<string> tagTable = new();
        List<int> flatIndices = new();
        HashSet<int> postSeen = new();

        // Keep a single foreach pass over catalog.Posts (CountingPosts contract).
        foreach (BooruPostRecord record in catalog.Posts)
        {
            if (!catalog.CheckContent(record.Post).IsAllowed) continue;
            int start = flatIndices.Count;
            postSeen.Clear();
            IReadOnlyList<BooruPostClaimTag> tags = record.Post.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                if (artistsOnly && tags[i].Category != BooruPostClaimTagCategory.Artist) continue;
                string raw = tags[i].Name ?? string.Empty;
                if (!rawToNormalizedId.TryGetValue(raw, out int tagId))
                {
                    string trimmed = raw.Trim();
                    if (!MediaFilterTerm.IsSourceTagName(trimmed)) tagId = -1;
                    else
                    {
                        string lower = trimmed.ToLowerInvariant();
                        if (!normalizedIds.TryGetValue(lower, out tagId))
                        {
                            tagId = tagTable.Count;
                            tagTable.Add(lower);
                            normalizedIds.Add(lower, tagId);
                        }
                    }
                    rawToNormalizedId.Add(raw, tagId);
                }
                if (tagId >= 0 && postSeen.Add(tagId)) flatIndices.Add(tagId);
            }
            if (!artistsOnly || start != flatIndices.Count)
                byPost[record.Identity] = new TagSlice(start, flatIndices.Count - start);
        }

        return Pack(catalog, byPost, tagTable, flatIndices);
    }

    /// <summary>Test seam: an index over fixed post tags.</summary>
    internal static MediaSourceTagIndex Of(IReadOnlyDictionary<string, string[]> posts)
    {
        Dictionary<BooruPostKey, TagSlice> byPost = new(posts.Count);
        Dictionary<string, int> normalizedIds = new(StringComparer.Ordinal);
        List<string> tagTable = new();
        List<int> flatIndices = new();
        HashSet<int> postSeen = new();

        foreach (var pair in posts)
        {
            int start = flatIndices.Count;
            postSeen.Clear();
            foreach (string raw in pair.Value)
            {
                string lower = MediaFilterTerm.SourceTagValue(raw);
                if (!normalizedIds.TryGetValue(lower, out int tagId))
                {
                    tagId = tagTable.Count;
                    tagTable.Add(lower);
                    normalizedIds.Add(lower, tagId);
                }
                if (postSeen.Add(tagId)) flatIndices.Add(tagId);
            }
            byPost[BooruPostKey.FromLegacy(BooruMediaIdentity.Source, pair.Key)] = new TagSlice(start, flatIndices.Count - start);
        }

        return Pack(null, byPost, tagTable, flatIndices);
    }

    private static MediaSourceTagIndex Pack(BooruCatalogSnapshot? catalog, Dictionary<BooruPostKey, TagSlice> byPost,
        List<string> tagTable, List<int> flatIndices)
    {
        if (flatIndices.Count == 0)
            return new MediaSourceTagIndex(catalog, byPost, Array.Empty<string>(), null, null);
        string[] table = tagTable.ToArray();
        if (table.Length <= ushort.MaxValue + 1)
        {
            ushort[] indices16 = new ushort[flatIndices.Count];
            for (int i = 0; i < indices16.Length; i++) indices16[i] = (ushort)flatIndices[i];
            return new MediaSourceTagIndex(catalog, byPost, table, indices16, null);
        }
        return new MediaSourceTagIndex(catalog, byPost, table, null, flatIndices.ToArray());
    }

    private string TagAt(int arenaIndex) =>
        _tagTable[_indices16 is not null ? _indices16[arenaIndex] : _indices32![arenaIndex]];

    /// <summary>The source tags of the occurrence (empty for anything that is not a downloaded provider medium, or a post the catalog lacks).</summary>
    internal IReadOnlyList<string> TagsOf(MediaLibraryEntry entry) =>
        entry.BooruIdentity is { } post && _byPost.TryGetValue(post, out TagSlice slice) && slice.Count > 0
            ? new TagSliceList(this, slice.Offset, slice.Count)
            : Array.Empty<string>();

    internal bool MatchesSourceTags(MediaLibraryEntry entry, string[] include, string[] exclude)
    {
        if (entry.BooruIdentity is not { } post || !_byPost.TryGetValue(post, out TagSlice slice) || slice.Count == 0)
            return include.Length == 0;
        for (int i = 0; i < exclude.Length; i++)
            if (SliceContains(slice, exclude[i])) return false;
        for (int i = 0; i < include.Length; i++)
            if (!SliceContains(slice, include[i])) return false;
        return true;
    }

    private bool SliceContains(TagSlice slice, string tag)
    {
        int end = slice.Offset + slice.Count;
        for (int i = slice.Offset; i < end; i++)
            if (string.Equals(TagAt(i), tag, StringComparison.Ordinal)) return true;
        return false;
    }

    private sealed class TagSliceList(MediaSourceTagIndex owner, int offset, int count) : IReadOnlyList<string>
    {
        public int Count => count;

        public string this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                return owner.TagAt(offset + index);
            }
        }

        public IEnumerator<string> GetEnumerator()
        {
            for (int i = 0; i < count; i++) yield return owner.TagAt(offset + i);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>Keeps the source tag index of the last catalog snapshot, so a filter change does not read the catalog's tags again. Thread-safe.</summary>
internal sealed class MediaSourceTagIndexCache(bool artistsOnly = false)
{
    private readonly object _sync = new();
    private MediaSourceTagIndex? _last;

    /// <summary>The index of <paramref name="catalog"/>; the same object while the store hands out the same snapshot.</summary>
    internal MediaSourceTagIndex For(BooruCatalogSnapshot? catalog)
    {
        if (catalog == null) return MediaSourceTagIndex.Empty;
        if (catalog.SourceStore is { HasObservationsInProgress: true })
        {
            lock (_sync) _last = null;
            return MediaSourceTagIndex.From(catalog, artistsOnly);
        }
        lock (_sync)
        {
            if (_last != null && _last.IsFor(catalog)) return _last;
            // The filter and tag count can request the same snapshot on different workers.
            return _last = MediaSourceTagIndex.From(catalog, artistsOnly);
        }
    }

    /// <summary>Forgets a failed read's derived view before an explicit page retry.</summary>
    internal void Clear()
    {
        lock (_sync) _last = null;
    }

    internal bool HasCachedIndex { get { lock (_sync) return _last != null; } }
}

/// <summary>Why the page-side terms could not be applied; the page then shows nothing instead of more (like the core filter's refusals).</summary>
internal sealed class MediaPageTermException(string textKey) : Exception(textKey)
{
    /// <summary>The text of the refusal (<c>media.filter.error.queue</c> or <c>media.filter.error.sourceTags</c>).</summary>
    internal string TextKey { get; } = textKey;
}

/// <summary>Applies queue, provider and private kind terms to the occurrences that pass the library filter.</summary>
internal sealed class MediaPageTermFilter
{
    private readonly record struct SourceTerms(string[] Include, string[] Exclude)
    {
        internal bool Active => Include.Length > 0 || Exclude.Length > 0;
        internal bool Keeps(MediaLibraryEntry entry, MediaSourceTagIndex? index) =>
            !Active || index!.MatchesSourceTags(entry, Include, Exclude);
    }

    private readonly bool? _inQueue;
    private readonly SourceTerms _tags;
    private readonly SourceTerms _artists;
    private readonly (PrivateTagKind Kind, bool Exclude)[] _kinds;

    private MediaPageTermFilter(bool? inQueue, SourceTerms tags, SourceTerms artists,
        (PrivateTagKind Kind, bool Exclude)[] kinds)
    {
        _inQueue = inQueue;
        _tags = tags;
        _artists = artists;
        _kinds = kinds;
    }

    internal static MediaPageTermFilter? From(IEnumerable<MediaFilterTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        bool? inQueue = null;
        List<string> include = [], exclude = [];
        List<string>? includeArtists = null, excludeArtists = null;
        List<(PrivateTagKind Kind, bool Exclude)>? kinds = null;
        foreach (MediaFilterTerm term in terms)
            switch (term.Field)
            {
                case MediaFilterField.Queue: inQueue = !term.Exclude; break;
                case MediaFilterField.SourceTag: (term.Exclude ? exclude : include).Add(MediaFilterTerm.SourceTagValue(term.Value)); break;
                case MediaFilterField.SourceArtist:
                    var artists = term.Exclude ? (excludeArtists ??= []) : (includeArtists ??= []);
                    artists.Add(MediaFilterTerm.SourceTagValue(term.Value));
                    break;
                case MediaFilterField.Kind:
                    if (PrivateTagKind.TryParse(term.Value, out PrivateTagKind kind)) (kinds ??= []).Add((kind, term.Exclude));
                    break;
            }
        if (inQueue is null && include.Count == 0 && exclude.Count == 0
            && includeArtists is null && excludeArtists is null && kinds is null) return null;
        return new MediaPageTermFilter(inQueue, new SourceTerms([.. include], [.. exclude]),
            new SourceTerms(includeArtists?.ToArray() ?? [], excludeArtists?.ToArray() ?? []), kinds?.ToArray() ?? []);
    }

    internal bool NeedsQueue => _inQueue != null;
    internal bool NeedsSourceTags => _tags.Active;
    internal bool NeedsSourceArtists => _artists.Active;
    internal bool NeedsBooruCatalog => NeedsSourceTags || NeedsSourceArtists;

    internal IReadOnlyList<MediaLibraryEntry> Apply(IReadOnlyList<MediaLibraryEntry> passing, IReadOnlySet<TagQueueKey>? queue,
        MediaSourceTagIndex? sourceTags, MediaSourceTagIndex? sourceArtists = null, MediaLibraryUserData? userData = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(passing);
        if (NeedsQueue && queue == null) throw new MediaPageTermException("media.filter.error.queue");
        if ((NeedsSourceTags && sourceTags == null) || (NeedsSourceArtists && sourceArtists == null))
            throw new MediaPageTermException("media.filter.error.sourceTags");
        if (_kinds.Length != 0 && userData?.TagSnapshot == null)
            throw new MediaLibraryFilterException(MediaLibraryFilterError.TagsUnavailable);
        (IReadOnlySet<Guid> Ids, bool Exclude)[] kinds = _kinds.Length == 0 ? [] : _kinds.Select(term =>
            (userData!.TagSnapshot!.TagIdsOfKind(term.Kind), term.Exclude)).ToArray();
        List<MediaLibraryEntry> kept = new(passing.Count);
        foreach (MediaLibraryEntry entry in passing)
        {
            token.ThrowIfCancellationRequested();
            if (_inQueue is bool wanted && (TagQueueKeys.Of(entry) is { } key && queue!.Contains(key)) != wanted) continue;
            if (!_tags.Keeps(entry, sourceTags) || !_artists.Keeps(entry, sourceArtists)) continue;
            bool matches = true;
            foreach (var (ids, exclude) in kinds)
            {
                if (userData!.CarriesAnyTag(entry, ids) != exclude) continue;
                matches = false;
                break;
            }
            if (matches) kept.Add(entry);
        }
        return kept;
    }
}
