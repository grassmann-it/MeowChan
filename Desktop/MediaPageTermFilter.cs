using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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

    internal static MediaSourceTagIndex From(BooruCatalogSnapshot catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Dictionary<BooruPostKey, TagSlice> byPost = new(catalog.Posts.Count);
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
internal sealed class MediaSourceTagIndexCache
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
            return MediaSourceTagIndex.From(catalog);
        }
        lock (_sync)
        {
            if (_last != null && _last.IsFor(catalog)) return _last;
            // The filter and tag count can request the same snapshot on different workers.
            return _last = MediaSourceTagIndex.From(catalog);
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

/// <summary>
/// The terms of the media filter that the page applies after the core filter (<see cref="MediaFilterTerms.IsPageTerm"/>): membership in
/// the tagging queue (MP1) and the provider's source tags of downloaded Booru media (MP4). Pure: the queue keys and the source tags are
/// handed in. Every included source tag must be carried (like a booru search: the tags narrow), no excluded one may be; a medium that is
/// no provider medium carries no source tags. Unreadable data refuses the filter (it never silently shows more).
/// </summary>
internal sealed class MediaPageTermFilter
{
    private readonly bool? _inQueue;
    private readonly string[] _include;
    private readonly string[] _exclude;

    private MediaPageTermFilter(bool? inQueue, string[] include, string[] exclude)
    {
        _inQueue = inQueue;
        _include = include;
        _exclude = exclude;
    }

    /// <summary>The page-side part of the terms; null when there is none (the core filter is all).</summary>
    internal static MediaPageTermFilter? From(IEnumerable<MediaFilterTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        bool? inQueue = null;
        List<string> include = [], exclude = [];
        foreach (MediaFilterTerm term in terms)
            switch (term.Field)
            {
                case MediaFilterField.Queue: inQueue = !term.Exclude; break;
                case MediaFilterField.SourceTag: (term.Exclude ? exclude : include).Add(MediaFilterTerm.SourceTagValue(term.Value)); break;
            }
        return inQueue == null && include.Count == 0 && exclude.Count == 0 ? null
            : new MediaPageTermFilter(inQueue, include.Distinct(StringComparer.Ordinal).ToArray(), exclude.Distinct(StringComparer.Ordinal).ToArray());
    }

    internal bool NeedsQueue => _inQueue != null;
    internal bool NeedsSourceTags => _include.Length > 0 || _exclude.Length > 0;

    /// <summary>
    /// The entries of <paramref name="passing"/> (in order) the page-side terms keep. <paramref name="queue"/> null with a queue term, or
    /// <paramref name="sourceTags"/> null with a source tag term, throws <see cref="MediaPageTermException"/>.
    /// </summary>
    internal IReadOnlyList<MediaLibraryEntry> Apply(IReadOnlyList<MediaLibraryEntry> passing, IReadOnlySet<TagQueueKey>? queue, MediaSourceTagIndex? sourceTags)
    {
        ArgumentNullException.ThrowIfNull(passing);
        if (NeedsQueue && queue == null) throw new MediaPageTermException("media.filter.error.queue");
        if (NeedsSourceTags && sourceTags == null) throw new MediaPageTermException("media.filter.error.sourceTags");
        List<MediaLibraryEntry> kept = new(passing.Count);
        foreach (MediaLibraryEntry entry in passing)
            if (Keeps(entry, queue, sourceTags)) kept.Add(entry);
        return kept;
    }

    private bool Keeps(MediaLibraryEntry entry, IReadOnlySet<TagQueueKey>? queue, MediaSourceTagIndex? sourceTags)
    {
        if (_inQueue is bool wanted && (TagQueueKeys.Of(entry) is { } key && queue!.Contains(key)) != wanted) return false;
        if (!NeedsSourceTags) return true;
        return sourceTags!.MatchesSourceTags(entry, _include, _exclude);
    }
}
