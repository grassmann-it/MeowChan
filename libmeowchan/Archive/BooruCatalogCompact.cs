using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MeowChan.Archive;

/// <summary>
/// Store-scoped vocabulary of low-cardinality catalog strings (source/instance ids, ratings, media extensions,
/// download roots, watcher ids/queries/states). Lives only with the loaded catalog cache and never interns globally.
/// </summary>
internal sealed class BooruCatalogVocabulary
{
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);

    internal string Intern(string value)
    {
        if (_values.TryGetValue(value, out string? existing)) return existing;
        _values.Add(value);
        return value;
    }

    internal string? InternOptional(string? value) => value is null ? null : Intern(value);

    internal bool TryGetExisting(string value, out string existing)
    {
        if (_values.TryGetValue(value, out string? found))
        {
            existing = found;
            return true;
        }
        existing = value;
        return false;
    }

    internal string? InternExistingOnly(string? value) =>
        value is not null && _values.TryGetValue(value, out string? existing) ? existing : value;
}

/// <summary>
/// Immutable, snapshot-scoped deduplicated tag dictionary plus a flat value-type index arena shared by all
/// <see cref="BooruCompactTagList"/> slices in a loaded catalog. Keeps tag order exact per post while replacing
/// per-post object-reference arrays with packed 16-bit (or 32-bit fallback) indices that the GC does not scan.
/// </summary>
internal sealed class BooruTagTable
{
    private readonly BooruPostClaimTag[] _tags;
    private readonly ushort[]? _indices16;
    private readonly int[]? _indices32;

    private BooruTagTable(BooruPostClaimTag[] tags, ushort[]? indices16, int[]? indices32)
    {
        _tags = tags;
        _indices16 = indices16;
        _indices32 = indices32;
    }

    internal int UniqueCount => _tags.Length;
    internal bool UsesCompactIndices => _indices16 is not null;

    internal BooruPostClaimTag GetTag(int arenaIndex) =>
        _tags[_indices16 is not null ? _indices16[arenaIndex] : _indices32![arenaIndex]];

    /// <summary>
    /// Finds an equal immutable tag already stored in this table using binary search (zero extra index memory).
    /// </summary>
    internal bool TryGetExisting(BooruPostClaimTag candidate, out BooruPostClaimTag existing)
    {
        int low = 0;
        int high = _tags.Length - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            BooruPostClaimTag current = _tags[mid];
            int comparison = CompareTag(current, candidate);
            if (comparison == 0)
            {
                existing = current;
                return true;
            }
            if (comparison < 0) low = mid + 1;
            else high = mid - 1;
        }
        existing = candidate;
        return false;
    }

    internal static void Build(IReadOnlyList<BooruPostRecord> posts, out BooruTagTable? table,
        out IReadOnlyList<BooruPostClaimTag>[] frozenLists)
    {
        frozenLists = new IReadOnlyList<BooruPostClaimTag>[posts.Count];
        long totalSlots = 0;
        for (int i = 0; i < posts.Count; i++)
            totalSlots += posts[i].Post.Tags.Count;

        if (totalSlots == 0 || totalSlots > Array.MaxLength)
        {
            table = null;
            if (totalSlots == 0)
            {
                for (int i = 0; i < posts.Count; i++)
                    frozenLists[i] = ReadOnlyCollection<BooruPostClaimTag>.Empty;
                return;
            }
            // Theoretical overflow safeguard: fall back to deduplicated per-post arrays without failing valid data.
            HashSet<BooruPostClaimTag> fallbackTags = new();
            HashSet<string> fallbackNames = new(StringComparer.Ordinal);
            for (int i = 0; i < posts.Count; i++)
            {
                IReadOnlyList<BooruPostClaimTag> source = posts[i].Post.Tags;
                if (source.Count == 0)
                {
                    frozenLists[i] = ReadOnlyCollection<BooruPostClaimTag>.Empty;
                    continue;
                }
                BooruPostClaimTag[] copy = new BooruPostClaimTag[source.Count];
                for (int j = 0; j < source.Count; j++)
                    copy[j] = DeduplicateTag(source[j], fallbackTags, fallbackNames);
                frozenLists[i] = Array.AsReadOnly(copy);
            }
            return;
        }

        // These temporary sets die with the load; only the sorted unique array and flat index arena survive.
        HashSet<BooruPostClaimTag> uniqueSet = new();
        HashSet<string> seenNames = new(StringComparer.Ordinal);
        for (int i = 0; i < posts.Count; i++)
        {
            IReadOnlyList<BooruPostClaimTag> tags = posts[i].Post.Tags;
            for (int j = 0; j < tags.Count; j++)
                DeduplicateTag(tags[j], uniqueSet, seenNames);
        }

        BooruPostClaimTag[] uniqueTags = new BooruPostClaimTag[uniqueSet.Count];
        uniqueSet.CopyTo(uniqueTags);
        Array.Sort(uniqueTags, CompareTag);

        Dictionary<BooruPostClaimTag, int> lookup = new(uniqueTags.Length);
        for (int i = 0; i < uniqueTags.Length; i++)
            lookup.Add(uniqueTags[i], i);

        ushort[]? indices16 = uniqueTags.Length <= ushort.MaxValue + 1 ? new ushort[(int)totalSlots] : null;
        int[]? indices32 = indices16 is null ? new int[(int)totalSlots] : null;
        table = new BooruTagTable(uniqueTags, indices16, indices32);

        int offset = 0;
        for (int i = 0; i < posts.Count; i++)
        {
            IReadOnlyList<BooruPostClaimTag> tags = posts[i].Post.Tags;
            int count = tags.Count;
            if (count == 0)
            {
                frozenLists[i] = ReadOnlyCollection<BooruPostClaimTag>.Empty;
                continue;
            }
            if (indices16 is not null)
            {
                for (int j = 0; j < count; j++)
                    indices16[offset + j] = (ushort)lookup[tags[j]];
            }
            else
            {
                for (int j = 0; j < count; j++)
                    indices32![offset + j] = lookup[tags[j]];
            }
            frozenLists[i] = new BooruCompactTagList(table, offset, count);
            offset += count;
        }
    }

    private static BooruPostClaimTag DeduplicateTag(BooruPostClaimTag tag,
        HashSet<BooruPostClaimTag> uniqueSet, HashSet<string> seenNames)
    {
        if (uniqueSet.TryGetValue(tag, out BooruPostClaimTag? existing)) return existing;
        string name = tag.Name;
        if (seenNames.TryGetValue(name, out string? existingName))
        {
            if (!ReferenceEquals(existingName, name)) tag = tag with { Name = existingName };
        }
        else seenNames.Add(name);
        uniqueSet.Add(tag);
        return tag;
    }

    internal static int CompareTag(BooruPostClaimTag left, BooruPostClaimTag right)
    {
        int name = string.CompareOrdinal(left.Name, right.Name);
        return name != 0 ? name : ((int)left.Category).CompareTo((int)right.Category);
    }
}

/// <summary>
/// Read-only slice into a shared <see cref="BooruTagTable"/> arena. Preserves exact tag ordering and read-only
/// <see cref="IList{T}"/> / <see cref="IReadOnlyList{T}"/> semantics while avoiding per-post object arrays.
/// </summary>
internal sealed class BooruCompactTagList : IList<BooruPostClaimTag>, IReadOnlyList<BooruPostClaimTag>
{
    private readonly BooruTagTable _table;
    private readonly int _offset;
    private readonly int _count;

    internal BooruCompactTagList(BooruTagTable table, int offset, int count)
    {
        _table = table;
        _offset = offset;
        _count = count;
    }

    internal BooruTagTable Table => _table;

    public int Count => _count;
    public bool IsReadOnly => true;

    public BooruPostClaimTag this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _table.GetTag(_offset + index);
        }
    }

    BooruPostClaimTag IList<BooruPostClaimTag>.this[int index]
    {
        get => this[index];
        set => throw ReadOnly();
    }

    public bool Contains(BooruPostClaimTag item) => IndexOf(item) >= 0;

    public int IndexOf(BooruPostClaimTag item)
    {
        EqualityComparer<BooruPostClaimTag> comparer = EqualityComparer<BooruPostClaimTag>.Default;
        for (int i = 0; i < _count; i++)
            if (comparer.Equals(_table.GetTag(_offset + i), item)) return i;
        return -1;
    }

    public void CopyTo(BooruPostClaimTag[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < _count)
            throw new ArgumentException("Destination array is not long enough.", nameof(array));
        for (int i = 0; i < _count; i++)
            array[arrayIndex + i] = _table.GetTag(_offset + i);
    }

    public IEnumerator<BooruPostClaimTag> GetEnumerator() => new Enumerator(this);
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Add(BooruPostClaimTag item) => throw ReadOnly();
    public void Clear() => throw ReadOnly();
    public void Insert(int index, BooruPostClaimTag item) => throw ReadOnly();
    public bool Remove(BooruPostClaimTag item) => throw ReadOnly();
    public void RemoveAt(int index) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("Collection is read-only.");

    private sealed class Enumerator(BooruCompactTagList list) : IEnumerator<BooruPostClaimTag>
    {
        private int _index = -1;

        public BooruPostClaimTag Current => (uint)_index < (uint)list._count
            ? list._table.GetTag(list._offset + _index)
            : throw new InvalidOperationException("Enumeration has not started or has already finished.");

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            int next = _index + 1;
            if (next >= list._count)
            {
                _index = list._count;
                return false;
            }
            _index = next;
            return true;
        }

        public void Reset() => _index = -1;
        public void Dispose() { }
    }
}
