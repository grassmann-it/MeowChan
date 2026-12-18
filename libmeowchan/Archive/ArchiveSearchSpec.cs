using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MeowChan.Interfaces;

namespace MeowChan.Archive;

public enum ArchiveWorkFilter { All, Watching, Followup, Intervention, Completed, Stopped }

/// <summary>A null source explicitly means this board name in every source.</summary>
public sealed record ArchiveBoardConstraint(string? Source, string Board);

/// <summary>Validated, immutable, canonical search definition. Work membership belongs to the desktop.</summary>
public sealed class ArchiveSearchSpec : IEquatable<ArchiveSearchSpec>
{
    /// <summary>Creates a definition from new input; source and board identifiers are trimmed.</summary>
    public ArchiveSearchSpec(string text = "", IEnumerable<string>? sources = null,
        IEnumerable<ArchiveBoardConstraint>? boards = null, IEnumerable<ThreadSourceState>? sourceStates = null,
        bool? captureEnabled = null, bool? hasPosts = null, ArchiveThreadSort sort = ArchiveThreadSort.LatestCapture,
        ArchiveWorkFilter workFilter = ArchiveWorkFilter.All, ArchiveDateRange? dateRange = null, int schemaVersion = 1)
        : this(true, text, sources, boards, sourceStates, captureEnabled, hasPosts, sort, workFilter, dateRange, schemaVersion) { }

    // Persisted, legacy and selected catalog identities are authoritative, not fresh text input.
    // Keep all validation/canonical set handling shared, without changing their identity through Trim().
    internal static ArchiveSearchSpec FromExactIdentities(string text = "", IEnumerable<string>? sources = null,
        IEnumerable<ArchiveBoardConstraint>? boards = null, IEnumerable<ThreadSourceState>? sourceStates = null,
        bool? captureEnabled = null, bool? hasPosts = null, ArchiveThreadSort sort = ArchiveThreadSort.LatestCapture,
        ArchiveWorkFilter workFilter = ArchiveWorkFilter.All, ArchiveDateRange? dateRange = null, int schemaVersion = 1)
        => new(false, text, sources, boards, sourceStates, captureEnabled, hasPosts, sort, workFilter, dateRange, schemaVersion);

    private ArchiveSearchSpec(bool normalizeIdentities, string text, IEnumerable<string>? sources,
        IEnumerable<ArchiveBoardConstraint>? boards, IEnumerable<ThreadSourceState>? sourceStates,
        bool? captureEnabled, bool? hasPosts, ArchiveThreadSort sort, ArchiveWorkFilter workFilter,
        ArchiveDateRange? dateRange, int schemaVersion)
    {
        if (schemaVersion != 1) throw new ArgumentOutOfRangeException(nameof(schemaVersion), "Unsupported search schema version.");
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 512 || text.Contains('\0')) throw new ArgumentException("Search text must contain at most 512 characters and no NUL.", nameof(text));
        if (!Enum.IsDefined(sort)) throw new ArgumentOutOfRangeException(nameof(sort));
        if (!Enum.IsDefined(workFilter)) throw new ArgumentOutOfRangeException(nameof(workFilter));
        string[] sourceValues = (sources ?? []).Take(129).Select(value => Identity(value, nameof(sources), normalizeIdentities)).ToArray();
        ArchiveBoardConstraint[] boardValues = (boards ?? []).Take(129).Select(value => value == null
            ? throw new ArgumentException("A board selector cannot be null.", nameof(boards))
            : new ArchiveBoardConstraint(value.Source == null ? null : Identity(value.Source, nameof(boards), normalizeIdentities), Identity(value.Board, nameof(boards), normalizeIdentities))).ToArray();
        if (sourceValues.Length > 128) throw new ArgumentException("At most 128 sources are supported.", nameof(sources));
        if (boardValues.Length > 128) throw new ArgumentException("At most 128 board selectors are supported.", nameof(boards));
        ThreadSourceState[] stateValues = (sourceStates ?? []).ToArray();
        if (stateValues.Any(value => !Enum.IsDefined(value))) throw new ArgumentOutOfRangeException(nameof(sourceStates));
        Text = text;
        Sources = Array.AsReadOnly(sourceValues.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        Boards = Array.AsReadOnly(boardValues.Distinct().OrderBy(value => value.Source, StringComparer.Ordinal).ThenBy(value => value.Board, StringComparer.Ordinal).ToArray());
        SourceStates = Array.AsReadOnly(stateValues.Distinct().Order().ToArray());
        CaptureEnabled = captureEnabled;
        HasPosts = hasPosts;
        Sort = sort;
        WorkFilter = workFilter;
        DateRange = dateRange is { StartDate: null, EndDate: null } ? null : dateRange;
    }

    // Copy with a different tag filter and text scope. Every other member is already validated and canonical.
    private ArchiveSearchSpec(ArchiveSearchSpec other, ArchiveTagFilter? tags, ArchiveSearchScope scope)
    {
        Text = other.Text; Sources = other.Sources; Boards = other.Boards; SourceStates = other.SourceStates;
        CaptureEnabled = other.CaptureEnabled; HasPosts = other.HasPosts; Sort = other.Sort;
        WorkFilter = other.WorkFilter; DateRange = other.DateRange;
        Tags = tags;
        Scope = scope;
    }

    /// <summary>
    /// The same definition with this own-tag filter (null removes it). Like the work filter, tag
    /// membership is profile data evaluated outside SQL; a request must be bound to a tag snapshot.
    /// </summary>
    internal ArchiveSearchSpec WithTags(ArchiveTagFilter? tags) => Equals(Tags, tags) ? this : new(this, tags, Scope);

    /// <summary>The same definition with this text scope (<see cref="ArchiveSearchScope.AllPosts"/> is the default).</summary>
    public ArchiveSearchSpec WithScope(ArchiveSearchScope scope)
    {
        if (!Enum.IsDefined(scope)) throw new ArgumentOutOfRangeException(nameof(scope));
        return Scope == scope ? this : new(this, Tags, scope);
    }

    internal ArchiveTagFilter? Tags { get; }

    /// <summary>
    /// The wire schema this definition needs, derived from its content so older definitions keep their bytes: 1 is the base,
    /// 2 adds a tag filter, 3 adds a text scope or the relevance order (with or without tags). An older reader refuses
    /// a newer schema visibly instead of silently widening or reordering the search.
    /// </summary>
    public int SchemaVersion => Scope != ArchiveSearchScope.AllPosts || Sort == ArchiveThreadSort.Relevance ? 3 : Tags == null ? 1 : 2;

    /// <summary>Where the search text has to occur; no effect without a text.</summary>
    public ArchiveSearchScope Scope { get; }

    /// <summary>True when the text is non-blank and the order is <see cref="ArchiveThreadSort.Relevance"/>: results carry match tiers.</summary>
    public bool RanksByMatchTier => Sort == ArchiveThreadSort.Relevance && Text.Trim().Length > 0;
    public string Text { get; }
    public IReadOnlyList<string> Sources { get; }
    public IReadOnlyList<ArchiveBoardConstraint> Boards { get; }
    public IReadOnlyList<ThreadSourceState> SourceStates { get; }
    public bool? CaptureEnabled { get; }
    public bool? HasPosts { get; }
    public ArchiveThreadSort Sort { get; }
    public ArchiveWorkFilter WorkFilter { get; }
    public ArchiveDateRange? DateRange { get; }

    public static ArchiveSearchSpec FromLegacy(ArchiveThreadQuery query, ArchiveWorkFilter workFilter = ArchiveWorkFilter.All)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        return FromExactIdentities(query.Text, query.Source == null ? [] : [query.Source],
            query.Board == null ? [] : [new ArchiveBoardConstraint(query.Source, query.Board)],
            query.SourceState.HasValue ? [query.SourceState.Value] : [], query.CaptureEnabled, query.HasPosts, query.Sort, workFilter);
    }

    /// <summary>UI indices are adapted explicitly; they are never persisted.</summary>
    internal static ArchiveWorkFilter WorkFilterFromIndex(int index) => index switch
    {
        0 => ArchiveWorkFilter.All, 1 => ArchiveWorkFilter.Watching, 2 => ArchiveWorkFilter.Followup,
        3 => ArchiveWorkFilter.Intervention, 4 => ArchiveWorkFilter.Completed, 5 => ArchiveWorkFilter.Stopped,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static int WorkFilterToIndex(ArchiveWorkFilter filter) => filter switch
    {
        ArchiveWorkFilter.All => 0, ArchiveWorkFilter.Watching => 1, ArchiveWorkFilter.Followup => 2,
        ArchiveWorkFilter.Intervention => 3, ArchiveWorkFilter.Completed => 4, ArchiveWorkFilter.Stopped => 5,
        _ => throw new ArgumentOutOfRangeException(nameof(filter))
    };

    public bool Equals(ArchiveSearchSpec? other) => Equals(other, serializedText: false);

    // The draft marker historically compares the wire values. JSON replaces unpaired UTF-16
    // surrogates with U+FFFD, including in exact catalog identities.
    internal bool HasSameSerializedValues(ArchiveSearchSpec? other) => Equals(other, serializedText: true);

    private bool Equals(ArchiveSearchSpec? other, bool serializedText) => other != null && SchemaVersion == other.SchemaVersion
        && (serializedText
            ? JsonTextEquals(Text, other.Text)
                && SameSequence(Sources, other.Sources, JsonTextEquals)
                && SameSequence(Boards, other.Boards, static (left, right) =>
                    JsonTextEquals(left.Source, right.Source) && JsonTextEquals(left.Board, right.Board))
            : Text == other.Text && Sources.SequenceEqual(other.Sources) && Boards.SequenceEqual(other.Boards))
        && SourceStates.SequenceEqual(other.SourceStates)
        && CaptureEnabled == other.CaptureEnabled && HasPosts == other.HasPosts && Sort == other.Sort
        && WorkFilter == other.WorkFilter && Equals(DateRange, other.DateRange) && Equals(Tags, other.Tags) && Scope == other.Scope;

    private static bool SameSequence<T>(IReadOnlyList<T> left, IReadOnlyList<T> right, Func<T, T, bool> same)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (!same(left[i], right[i])) return false;
        return true;
    }

    private static bool JsonTextEquals(string? left, string? right)
    {
        if (left == right) return true;
        if (left == null || right == null || left.Length != right.Length) return false;
        StringRuneEnumerator first = left.EnumerateRunes(), second = right.EnumerateRunes();
        while (first.MoveNext())
            if (!second.MoveNext() || first.Current != second.Current) return false;
        return !second.MoveNext();
    }
    public override bool Equals(object? obj) => obj is ArchiveSearchSpec other && Equals(other);
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(SchemaVersion); hash.Add(Text); hash.Add(CaptureEnabled); hash.Add(HasPosts); hash.Add(Sort); hash.Add(WorkFilter); hash.Add(DateRange); hash.Add(Tags); hash.Add(Scope);
        foreach (string source in Sources) hash.Add(source);
        foreach (ArchiveBoardConstraint board in Boards) hash.Add(board);
        foreach (ThreadSourceState state in SourceStates) hash.Add(state);
        return hash.ToHashCode();
    }

    private static string Identity(string value, string parameter, bool normalize)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\0')) throw new ArgumentException("An identity must be nonempty and cannot contain NUL.", parameter);
        return normalize ? value.Trim() : value;
    }
}
