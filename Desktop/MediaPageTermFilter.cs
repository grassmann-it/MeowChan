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
    // TA-01: one byte per arena slot, a bit set of the categories the provider reported for that tag on that post (bit = CategoryBit).
    // Filled in the same single pass as the names (no second pass, no per-tile or per-keystroke work); null when no tag was reported with a category.
    private readonly byte[]? _categories;

    private MediaSourceTagIndex(BooruCatalogSnapshot? catalog, Dictionary<BooruPostKey, TagSlice> byPost,
        string[] tagTable, ushort[]? indices16, int[]? indices32, byte[]? categories = null)
    {
        _categories = categories;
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

    /// <summary>The bit of a reported category in the arena (Unknown has none: it never matches a category term).</summary>
    private static byte CategoryBit(BooruPostClaimTagCategory category) =>
        MediaFilterTerm.SourceCategoryKey(category) == null ? (byte)0 : (byte)(1 << (int)category);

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
        List<byte> flatCategories = new();
        Dictionary<int, int> postSlot = new();

        // Keep a single foreach pass over catalog.Posts (CountingPosts contract).
        foreach (BooruPostRecord record in catalog.Posts)
        {
            if (!catalog.CheckContent(record.Post).IsAllowed) continue;
            int start = flatIndices.Count;
            postSlot.Clear();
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
                if (tagId < 0) continue;
                byte bit = CategoryBit(tags[i].Category);
                if (postSlot.TryGetValue(tagId, out int slot)) flatCategories[slot] |= bit; // the same name in two categories keeps both
                else
                {
                    postSlot.Add(tagId, flatIndices.Count);
                    flatIndices.Add(tagId);
                    flatCategories.Add(bit);
                }
            }
            if (!artistsOnly || start != flatIndices.Count)
                byPost[record.Identity] = new TagSlice(start, flatIndices.Count - start);
        }

        return Pack(catalog, byPost, tagTable, flatIndices, flatCategories);
    }

    /// <summary>Test seam: an index over fixed post tags.</summary>
    internal static MediaSourceTagIndex Of(IReadOnlyDictionary<string, string[]> posts) =>
        Of(posts.ToDictionary(pair => pair.Key, pair => pair.Value.Select(name => (name, BooruPostClaimTagCategory.Unknown)).ToArray()));

    /// <summary>Test seam: an index over fixed post tags with the categories the provider reported.</summary>
    internal static MediaSourceTagIndex Of(IReadOnlyDictionary<string, (string Name, BooruPostClaimTagCategory Category)[]> posts)
    {
        Dictionary<BooruPostKey, TagSlice> byPost = new(posts.Count);
        Dictionary<string, int> normalizedIds = new(StringComparer.Ordinal);
        List<string> tagTable = new();
        List<int> flatIndices = new();
        List<byte> flatCategories = new();
        Dictionary<int, int> postSlot = new();

        foreach (var pair in posts)
        {
            int start = flatIndices.Count;
            postSlot.Clear();
            foreach ((string raw, BooruPostClaimTagCategory category) in pair.Value)
            {
                string lower = MediaFilterTerm.SourceTagValue(raw);
                if (!normalizedIds.TryGetValue(lower, out int tagId))
                {
                    tagId = tagTable.Count;
                    tagTable.Add(lower);
                    normalizedIds.Add(lower, tagId);
                }
                byte bit = CategoryBit(category);
                if (postSlot.TryGetValue(tagId, out int slot)) flatCategories[slot] |= bit;
                else
                {
                    postSlot.Add(tagId, flatIndices.Count);
                    flatIndices.Add(tagId);
                    flatCategories.Add(bit);
                }
            }
            byPost[BooruPostKey.FromLegacy(BooruMediaIdentity.Source, pair.Key)] = new TagSlice(start, flatIndices.Count - start);
        }

        return Pack(null, byPost, tagTable, flatIndices, flatCategories);
    }

    private static MediaSourceTagIndex Pack(BooruCatalogSnapshot? catalog, Dictionary<BooruPostKey, TagSlice> byPost,
        List<string> tagTable, List<int> flatIndices, List<byte> flatCategories)
    {
        if (flatIndices.Count == 0)
            return new MediaSourceTagIndex(catalog, byPost, Array.Empty<string>(), null, null);
        byte[]? categories = flatCategories.Any(bits => bits != 0) ? flatCategories.ToArray() : null;
        string[] table = tagTable.ToArray();
        if (table.Length <= ushort.MaxValue + 1)
        {
            ushort[] indices16 = new ushort[flatIndices.Count];
            for (int i = 0; i < indices16.Length; i++) indices16[i] = (ushort)flatIndices[i];
            return new MediaSourceTagIndex(catalog, byPost, table, indices16, null, categories);
        }
        return new MediaSourceTagIndex(catalog, byPost, table, null, flatIndices.ToArray(), categories);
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

    /// <summary>
    /// TA-01: whether the occurrence carries every included (category, name) and none of the excluded ones, <b>as that category</b>. A hidden
    /// provider post (the catalog's content rule kept it out of the index) never matches, included or excluded: it is no result and no count.
    /// A medium that is no provider medium carries nothing, so it passes an exclude-only list like it does for <c>-booru:</c>.
    /// </summary>
    internal bool MatchesSourceCategories(MediaLibraryEntry entry, (string Category, string Name)[] include, (string Category, string Name)[] exclude)
    {
        if (entry.BooruIdentity is not { } post) return include.Length == 0;
        if (!_byPost.TryGetValue(post, out TagSlice slice)) return false;
        for (int i = 0; i < exclude.Length; i++)
            if (SliceHasCategory(slice, exclude[i])) return false;
        for (int i = 0; i < include.Length; i++)
            if (!SliceHasCategory(slice, include[i])) return false;
        return true;
    }

    private bool SliceHasCategory(TagSlice slice, (string Category, string Name) wanted)
    {
        if (_categories is null || MediaFilterTerm.SourceCategoryOf(wanted.Category) is not { } category) return false;
        byte bit = CategoryBit(category);
        int end = slice.Offset + slice.Count;
        for (int i = slice.Offset; i < end; i++)
            if ((_categories[i] & bit) != 0 && string.Equals(TagAt(i), wanted.Name, StringComparison.Ordinal)) return true;
        return false;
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
    private readonly bool? _inQueue;
    private readonly string[] _include;
    private readonly string[] _exclude;
    private readonly (string Category, string Name)[] _includeCategory;
    private readonly (string Category, string Name)[] _excludeCategory;
    private readonly (PrivateTagKind Kind, bool Exclude)[] _kinds;

    private MediaPageTermFilter(bool? inQueue, string[] include, string[] exclude,
        (string Category, string Name)[] includeCategory, (string Category, string Name)[] excludeCategory,
        (PrivateTagKind Kind, bool Exclude)[] kinds)
    {
        _inQueue = inQueue;
        _include = include;
        _exclude = exclude;
        _includeCategory = includeCategory;
        _excludeCategory = excludeCategory;
        _kinds = kinds;
    }

    internal static MediaPageTermFilter? From(IEnumerable<MediaFilterTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        bool? inQueue = null;
        HashSet<string> include = new(StringComparer.Ordinal), exclude = new(StringComparer.Ordinal);
        HashSet<(string, string)> includeCategory = [], excludeCategory = [];
        HashSet<(PrivateTagKind, bool)> kinds = [];
        foreach (MediaFilterTerm term in terms)
            switch (term.Field)
            {
                case MediaFilterField.Queue: inQueue = !term.Exclude; break;
                case MediaFilterField.SourceTag: (term.Exclude ? exclude : include).Add(MediaFilterTerm.SourceTagValue(term.Value)); break;
                case MediaFilterField.SourceCategory:
                    (term.Exclude ? excludeCategory : includeCategory).Add((term.Scope ?? string.Empty, MediaFilterTerm.SourceTagValue(term.Value)));
                    break;
                case MediaFilterField.Kind:
                    if (PrivateTagKind.TryParse(term.Value, out PrivateTagKind kind)) kinds.Add((kind, term.Exclude));
                    break;
            }
        if (inQueue is null && include.Count == 0 && exclude.Count == 0 && includeCategory.Count == 0
            && excludeCategory.Count == 0 && kinds.Count == 0) return null;
        return new MediaPageTermFilter(inQueue, [.. include], [.. exclude], [.. includeCategory], [.. excludeCategory], [.. kinds]);
    }

    internal bool NeedsQueue => _inQueue != null;
    private bool HasSourceCategories => _includeCategory.Length > 0 || _excludeCategory.Length > 0;
    internal bool NeedsSourceTags => _include.Length > 0 || _exclude.Length > 0 || HasSourceCategories;

    internal IReadOnlyList<MediaLibraryEntry> Apply(IReadOnlyList<MediaLibraryEntry> passing, IReadOnlySet<TagQueueKey>? queue,
        MediaSourceTagIndex? sourceTags, MediaLibraryUserData? userData = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(passing);
        if (NeedsQueue && queue == null) throw new MediaPageTermException("media.filter.error.queue");
        if (NeedsSourceTags && sourceTags == null) throw new MediaPageTermException("media.filter.error.sourceTags");
        if (_kinds.Length != 0 && userData?.TagSnapshot == null)
            throw new MediaLibraryFilterException(MediaLibraryFilterError.TagsUnavailable);
        (IReadOnlySet<Guid> Ids, bool Exclude)[] kinds = _kinds.Length == 0 ? [] : _kinds.Select(term =>
            (userData!.TagSnapshot!.TagIdsOfKind(term.Kind), term.Exclude)).ToArray();
        List<MediaLibraryEntry> kept = new(passing.Count);
        foreach (MediaLibraryEntry entry in passing)
        {
            token.ThrowIfCancellationRequested();
            if (_inQueue is bool wanted && (TagQueueKeys.Of(entry) is { } key && queue!.Contains(key)) != wanted) continue;
            if (HasSourceCategories && !sourceTags!.MatchesSourceCategories(entry, _includeCategory, _excludeCategory)) continue;
            if ((_include.Length > 0 || _exclude.Length > 0) && !sourceTags!.MatchesSourceTags(entry, _include, _exclude)) continue;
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
