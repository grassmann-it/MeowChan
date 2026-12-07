using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using MeowChan.Archive;

namespace MeowChan.Gallery;

// The first three properties are the persisted v1 row. Warnings are session-local.
internal sealed record ArchiveThreadBlock(ArchiveThreadSummary Summary, MediaLibraryThreadState? State, MediaLibraryEntry[] Entries)
{
    internal IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    internal bool Complete => State?.Complete == true;

    internal ArchiveThreadBlock ReuseIfEqual(ArchiveThreadBlock? prior) =>
        prior != null && Summary == prior.Summary && (State == prior.State
            || State != null && prior.State != null && State.Complete == prior.State.Complete
                && State.Manifests.SequenceEqual(prior.State.Manifests))
            && Warnings.SequenceEqual(prior.Warnings) && Entries.SequenceEqual(prior.Entries) ? prior : this;
}

internal sealed class ArchiveIndexProjection
{
    internal ArchiveIndexProjection(ImmutableDictionary<ResourceId, ArchiveThreadBlock> byId)
    {
        ById = byId;
        ArchiveThreadBlock[] ordered = byId.Values.ToArray();
        Array.Sort(ordered, CompareCaptureOrder);
        Blocks = ordered;
        Snapshot = MediaLibrarySnapshot.FromSharedEntries(
            new SegmentedMediaEntries(ordered.Select(block => block.Entries)),
            Array.AsReadOnly(ordered.Select(block => block.State).OfType<MediaLibraryThreadState>().ToArray()),
            Array.AsReadOnly(ordered.SelectMany(block => block.Warnings).ToArray()),
            ordered.All(block => block.Complete), Array.Empty<MediaLibraryManifestState>(),
            Array.AsReadOnly(ordered.Select(block => block.Summary).ToArray()));
    }

    internal ImmutableDictionary<ResourceId, ArchiveThreadBlock> ById { get; }
    internal IReadOnlyList<ArchiveThreadBlock> Blocks { get; }
    internal MediaLibrarySnapshot Snapshot { get; }

    private static int CompareCaptureOrder(ArchiveThreadBlock left, ArchiveThreadBlock right)
    {
        ArchiveThreadSummary a = left.Summary, b = right.Summary;
        int order = (b.LastCapturedAt ?? b.FirstSeenAt).CompareTo(a.LastCapturedAt ?? a.FirstSeenAt);
        if (order != 0) return order;
        order = CompareSqliteText(a.Id.Source, b.Id.Source);
        if (order != 0) return order;
        order = CompareSqliteText(a.Id.Board, b.Id.Board);
        return order != 0 ? order : CompareSqliteText(a.Id.Thread!, b.Id.Thread!);
    }

    // SQLite orders UTF-8 bytes. Ordinal UTF-16 differs when a supplementary character
    // and a high BMP character occur at the first differing position.
    private static int CompareSqliteText(string left, string right)
    {
        int length = Math.Min(left.Length, right.Length);
        int i = 0;
        while (i < length && left[i] == right[i]) i++;
        if (i == length) return left.Length.CompareTo(right.Length);
        bool leftHigh = char.IsHighSurrogate(left[i]), rightHigh = char.IsHighSurrogate(right[i]);
        if (leftHigh != rightHigh) return leftHigh ? 1 : -1;
        return left[i].CompareTo(right[i]);
    }
}

/// <summary>One read-only view over shared entry arrays, with indexed access and linear enumeration.</summary>
internal sealed class SegmentedMediaEntries : IReadOnlyList<MediaLibraryEntry>
{
    private const int BucketSize = 16;
    private readonly IReadOnlyList<MediaLibraryEntry>[] _segments;
    private readonly int[] _ends;
    private readonly int[] _buckets;

    internal SegmentedMediaEntries(IEnumerable<IReadOnlyList<MediaLibraryEntry>> segments)
    {
        _segments = segments.Where(segment => segment.Count > 0).ToArray();
        _ends = new int[_segments.Length];
        for (int i = 0; i < _segments.Length; i++)
            _ends[i] = Count = checked(Count + _segments[i].Count);
        // Media sorting does random indexed reads. Locate the first segment for
        // each bucket once, then cross at most BucketSize segments per access.
        _buckets = _segments.Length <= 2 ? [] : new int[(Count - 1) / BucketSize + 1];
        int segment = 0;
        for (int i = 0; i < _buckets.Length; i++)
        {
            while (_ends[segment] <= i * BucketSize) segment++;
            _buckets[i] = segment;
        }
    }

    public int Count { get; }
    public MediaLibraryEntry this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            int segment = _buckets.Length == 0 ? 0 : _buckets[index / BucketSize];
            while (_ends[segment] <= index) segment++;
            return _segments[segment][index - (segment == 0 ? 0 : _ends[segment - 1])];
        }
    }

    public IEnumerator<MediaLibraryEntry> GetEnumerator()
    {
        foreach (var segment in _segments)
            foreach (var entry in segment) yield return entry;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
