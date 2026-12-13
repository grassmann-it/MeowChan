using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop.Controls;

namespace MeowChan;

/// <summary>
/// The behaviour of the settings search apart from its controls. Typing only produces a ranked list with the first hit
/// highlighted; moving the highlight (arrow keys, pointer) changes nothing on the page either. Only a commit (Enter, a
/// click on a hit) calls <see cref="Committed"/>, which is where the page switches, groups open and the row is marked.
/// </summary>
internal sealed class SettingsSearchSession
{
    /// <summary>
    /// The result list is computed this long after the last keystroke (QueryDebounce, trailing edge): fast typing costs one
    /// search instead of one per character. Between 120 and 150 ms the list still feels live.
    /// </summary>
    internal static readonly TimeSpan QueryDelay = TimeSpan.FromMilliseconds(130);

    private readonly Func<SettingsSearchIndex> _index;
    private readonly Action<SettingsSearchHit> _committed;

    internal SettingsSearchSession(Func<SettingsSearchIndex> index, Action<SettingsSearchHit> committed)
    {
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _committed = committed ?? throw new ArgumentNullException(nameof(committed));
    }

    internal IReadOnlyList<SettingsSearchHit> Hits { get; private set; } = Array.Empty<SettingsSearchHit>();

    /// <summary>The highlighted hit, or -1 without hits.</summary>
    internal int Highlight { get; private set; } = -1;

    internal int Searches { get; private set; }

    /// <summary>The search field delays its query by <see cref="QueryDelay"/>.</summary>
    internal static void Configure(SearchBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        box.Debounce = QueryDelay;
    }

    /// <summary>A new query: the list and the first hit's highlight; nothing else moves. A blank query empties the list.</summary>
    internal IReadOnlyList<SettingsSearchHit> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            Hits = Array.Empty<SettingsSearchHit>();
            Highlight = -1;
            return Hits;
        }
        Searches++;
        Hits = SettingsSearchMatcher.Search(_index(), query);
        Highlight = Hits.Count > 0 ? 0 : -1;
        return Hits;
    }

    /// <summary>Arrow keys: the highlight moves by <paramref name="delta"/> hits, clamped to the list. Returns whether it moved.</summary>
    internal bool Move(int delta)
    {
        if (Hits.Count == 0) return false;
        int next = Math.Clamp(Math.Max(Highlight, 0) + delta, 0, Hits.Count - 1);
        bool moved = next != Highlight;
        Highlight = next;
        return moved;
    }

    /// <summary>The pointer or a programmatic selection puts the highlight on a hit; this is no commit.</summary>
    internal void Select(int index)
    {
        if (index >= 0 && index < Hits.Count) Highlight = index;
    }

    /// <summary>Restores the highlight to the hit matching key, id, or label when results refresh in place.</summary>
    internal void RestoreHighlight(string? key, string? id, string? label)
    {
        if (Hits.Count == 0) return;
        int matched = -1;
        if (!string.IsNullOrEmpty(key))
            matched = FindHitIndex(hit => string.Equals(hit.Document.Key, key, StringComparison.Ordinal));
        if (matched < 0 && !string.IsNullOrEmpty(id))
            matched = FindHitIndex(hit => string.Equals(hit.Document.Id, id, StringComparison.Ordinal));
        if (matched < 0 && !string.IsNullOrEmpty(label))
            matched = FindHitIndex(hit => string.Equals(hit.Document.Label, label, StringComparison.Ordinal));
        if (matched >= 0) Highlight = matched;
    }

    private int FindHitIndex(Predicate<SettingsSearchHit> match)
    {
        for (int index = 0; index < Hits.Count; index++)
            if (match(Hits[index])) return index;
        return -1;
    }

    /// <summary>Enter: commits the highlighted hit (the first when none is). Returns false without hits.</summary>
    internal bool Commit()
    {
        if (Hits.Count == 0) return false;
        _committed(Hits[Highlight >= 0 ? Highlight : 0]);
        return true;
    }

    /// <summary>A click on a hit commits exactly that hit.</summary>
    internal void Commit(SettingsSearchHit hit) => _committed(hit);
}

/// <summary>Combines the editor's manual choice with temporary search and filter requests.</summary>
internal sealed class SettingsSearchGroups
{
    private sealed class State(bool expanded)
    {
        internal bool Base = expanded;
        internal bool Search;
        internal bool Filter;
        internal bool? FilterChoice;
    }

    private readonly Dictionary<Expander, State> _states = new();
    private bool _applying;

    internal int OpenedCount => _states.Values.Count(state => state.Search && !state.Base);
    internal bool IsOpenedBySearch(Expander group) =>
        _states.TryGetValue(group, out State? state) && state.Search && !state.Base;

    internal void Open(IReadOnlyList<Expander> groups)
    {
        foreach (Expander group in groups) GetState(group);
        var needed = new HashSet<Expander>(groups);
        foreach (var (group, state) in _states)
        {
            state.Search = needed.Contains(group);
            Apply(group, state);
        }
    }

    internal void SetFilter(IReadOnlySet<Expander> groups)
    {
        foreach (Expander group in groups) GetState(group);
        foreach (var (group, state) in _states)
        {
            bool needed = groups.Contains(group);
            if (needed != state.Filter) state.FilterChoice = null;
            state.Filter = needed;
            Apply(group, state);
        }
    }

    internal void SetBase(Expander group, bool expanded)
    {
        State state = GetState(group);
        state.Base = expanded;
        state.FilterChoice = null;
        Apply(group, state);
    }

    internal void NoteEdited(IEnumerable<Expander> containing)
    {
        foreach (Expander group in containing)
            if (IsOpenedBySearch(group)) SetBase(group, true);
    }

    internal int Release()
    {
        int closed = 0;
        foreach (var (group, state) in _states)
        {
            if (!state.Search) continue;
            bool expanded = group.IsExpanded;
            state.Search = false;
            Apply(group, state);
            if (expanded && !group.IsExpanded) closed++;
        }
        return closed;
    }

    internal void Detach()
    {
        foreach (Expander group in _states.Keys) group.PropertyChanged -= OnGroupChanged;
        _states.Clear();
    }

    private State GetState(Expander group)
    {
        if (_states.TryGetValue(group, out State? state)) return state;
        state = new(group.IsExpanded);
        _states.Add(group, state);
        group.PropertyChanged += OnGroupChanged;
        return state;
    }

    private void OnGroupChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_applying || e.Property != Expander.IsExpandedProperty || sender is not Expander group) return;
        State state = _states[group];
        if (state.Filter)
        {
            state.FilterChoice = group.IsExpanded;
            state.Search = false;
        }
        else
        {
            state.Base = group.IsExpanded;
            state.Search = false;
        }
    }

    private void Apply(Expander group, State state)
    {
        bool expanded = state.Search || (state.FilterChoice ?? (state.Base || state.Filter));
        if (expanded == group.IsExpanded) return;
        _applying = true;
        try { group.SetCurrentValue(Expander.IsExpandedProperty, expanded); }
        finally { _applying = false; }
    }
}
