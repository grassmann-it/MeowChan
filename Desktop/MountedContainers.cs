using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

/// <summary>The mounted generated containers of a single virtualizing panel.</summary>
internal sealed class MountedContainers(Action<Control> add, Action<Control> remove)
{
    internal readonly record struct Entry(Control Control, bool Generated, object? Key);

    private readonly Dictionary<int, Entry> _bound = new();
    private readonly Stack<Entry> _spare = new();

    internal (int Bound, int Spare) Counts => (_bound.Count, _spare.Count);
    internal (int First, int Last) IndexBounds
    {
        get
        {
            if (_bound.Count == 0) return (-1, -1);
            int first = int.MaxValue, last = int.MinValue;
            foreach (int index in _bound.Keys)
            {
                if (index < first) first = index;
                if (index > last) last = index;
            }
            return (first, last);
        }
    }
    internal Dictionary<int, Entry>.ValueCollection Values => _bound.Values;
    internal Control? At(int index) => _bound.TryGetValue(index, out Entry entry) ? entry.Control : null;

    internal int IndexOf(Control control)
    {
        foreach (var (index, entry) in _bound)
            if (ReferenceEquals(control, entry.Control)) return index;
        return -1;
    }

    internal Control Realize(MountedListBox owner, int index, object? row)
    {
        if (At(index) is { } current) return current;

        var generator = owner.ItemContainerGenerator;
        bool generated = generator.NeedsContainer(row, index, out object? key);
        Entry entry;
        bool reused = generated && key is not null && _spare.TryPeek(out Entry spare) && Equals(key, spare.Key)
            && owner.ItemTemplate is { } template && template.Match(row);
        if (reused) entry = _spare.Pop();
        else entry = new(generated ? generator.CreateContainer(row, index, key) : (Control)row!, generated, key);
        Control container = entry.Control;
        _bound.Add(index, entry);
        generator.PrepareItemContainer(container, row, index);
        if (!reused) add(container);
        container.SetCurrentValue(Visual.IsVisibleProperty, true);
        generator.ItemContainerPrepared(container, row, index);
        return container;
    }

    internal int? RecycleOutside(MountedListBox owner, IScrollAnchorProvider? anchors, int first, int last)
    {
        int? focused = null;
        foreach (var (index, entry) in _bound)
        {
            if (index >= first && index <= last) continue;
            if (entry.Control.IsKeyboardFocusWithin)
            {
                focused = index;
                anchors?.UnregisterAnchorCandidate(entry.Control);
                continue;
            }
            Recycle(index, entry, owner, anchors, rebind: true);
        }
        return focused;
    }

    private void Recycle(int index, Entry entry, MountedListBox owner, IScrollAnchorProvider? anchors, bool rebind)
    {
        _bound.Remove(index);
        Control container = entry.Control;
        anchors?.UnregisterAnchorCandidate(container);
        if (KeyboardNavigation.GetTabOnceActiveElement(owner) == container)
            KeyboardNavigation.SetTabOnceActiveElement(owner, null);
        if (entry.Generated)
        {
            bool keepMounted = entry.Key is not null && container is ListBoxItem { Content: Control content } item
                && RecycledListContent.IsRetained(item, content)
                && container.ContextMenu is not { IsOpen: true } && !container.IsKeyboardFocusWithin
                && (content is MediaLibraryTileView media ? !media.HasActiveAffordance : !container.IsPointerOver);
            owner.ClearGeneratedContainer(container, rebind && keepMounted);
            if (keepMounted)
            {
                _spare.Push(entry);
                return;
            }
        }
        remove(container);
    }

    internal void Reindex(MountedListBox owner, IScrollAnchorProvider? anchors, Dictionary<object, int> indices)
    {
        var retained = new List<(Entry Entry, int From, int To)>();
        foreach (var (index, entry) in _bound.ToArray())
        {
            if (entry.Control.DataContext is { } row && indices.TryGetValue(row, out int next))
            {
                retained.Add((entry, index, next));
                _bound.Remove(index);
            }
            else Recycle(index, entry, owner, anchors, rebind: true);
        }
        foreach (var position in retained) _bound.Add(position.To, position.Entry);
        foreach (var (entry, from, to) in retained)
            if (from != to) owner.ItemContainerGenerator.ItemContainerIndexChanged(entry.Control, from, to);
    }

    internal void RebindKeepView(MountedListBox owner, IScrollAnchorProvider? anchors, IReadOnlyList<object?> items, int previousCount)
    {
        if (_bound.Count == 0 || items.Count == 0)
        {
            foreach (var (index, entry) in _bound.ToArray())
                Recycle(index, entry, owner, anchors, rebind: true);
            return;
        }

        int delta = items.Count - previousCount;
        var current = _bound.OrderBy(pair => pair.Key).ToArray();
        var claimed = new HashSet<int>();
        var matched = new List<(Entry Entry, int From, int To, MediaLibraryTileRow OldRow, MediaLibraryTileRow NewRow)>(current.Length);
        List<(int OldIndex, Entry Entry, MediaLibraryTileRow OldRow, MediaLibraryTileKey Key)>? unresolved = null;

        static bool TryMatchAt(IReadOnlyList<object?> list, int candidate, MediaLibraryTileKey targetKey,
            HashSet<int> used, out MediaLibraryTileRow matchedRow)
        {
            if ((uint)candidate < (uint)list.Count && !used.Contains(candidate)
                && list[candidate] is MediaLibraryTileRow candidateRow
                && MediaLibraryTileKey.Of(candidateRow.Tile) == targetKey)
            {
                used.Add(candidate);
                matchedRow = candidateRow;
                return true;
            }
            matchedRow = null!;
            return false;
        }

        foreach (var (oldIndex, entry) in current)
        {
            if (entry.Control.DataContext is not MediaLibraryTileRow oldRow)
            {
                Recycle(oldIndex, entry, owner, anchors, rebind: true);
                continue;
            }
            MediaLibraryTileKey key = MediaLibraryTileKey.Of(oldRow.Tile);
            if (TryMatchAt(items, oldIndex, key, claimed, out var sameIndexRow))
            {
                matched.Add((entry, oldIndex, oldIndex, oldRow, sameIndexRow));
            }
            else if (delta != 0 && TryMatchAt(items, oldIndex + delta, key, claimed, out var shiftedRow))
            {
                matched.Add((entry, oldIndex, oldIndex + delta, oldRow, shiftedRow));
            }
            else
            {
                (unresolved ??= new()).Add((oldIndex, entry, oldRow, key));
            }
        }

        if (unresolved is { Count: > 0 })
        {
            var needed = new Dictionary<MediaLibraryTileKey, Queue<int>>();
            foreach (var pending in unresolved)
                if (!needed.ContainsKey(pending.Key))
                    needed.Add(pending.Key, new Queue<int>());
            int remaining = needed.Count;
            for (int i = 0; i < items.Count && remaining > 0; i++)
            {
                if (claimed.Contains(i) || items[i] is not MediaLibraryTileRow candidate) continue;
                MediaLibraryTileKey candidateKey = MediaLibraryTileKey.Of(candidate.Tile);
                if (needed.TryGetValue(candidateKey, out Queue<int>? positions))
                {
                    positions.Enqueue(i);
                    if (positions.Count == 1) remaining--;
                }
            }
            foreach (var (oldIndex, entry, oldRow, key) in unresolved)
            {
                if (needed.TryGetValue(key, out Queue<int>? positions) && positions.TryDequeue(out int nextIndex)
                    && claimed.Add(nextIndex) && items[nextIndex] is MediaLibraryTileRow nextRow)
                {
                    matched.Add((entry, oldIndex, nextIndex, oldRow, nextRow));
                }
                else
                {
                    Recycle(oldIndex, entry, owner, anchors, rebind: true);
                }
            }
        }

        _bound.Clear();
        foreach (var item in matched)
        {
            _bound.Add(item.To, item.Entry);
            if (item.Entry.Control is ListBoxItem listItem)
                listItem.ClearValue(ListBoxItem.IsSelectedProperty);
            if (!ReferenceEquals(item.OldRow, item.NewRow))
                RecycledListContent.RebindInPlace(item.Entry.Control, item.NewRow);
        }
        foreach (var item in matched)
            if (item.From != item.To)
                owner.ItemContainerGenerator.ItemContainerIndexChanged(item.Entry.Control, item.From, item.To);
    }

    internal void Reset(MountedListBox owner, IScrollAnchorProvider? anchors, int reserve)
    {
        foreach (var (index, entry) in _bound) Recycle(index, entry, owner, anchors, rebind: false);
        Trim(reserve);
    }

    internal void Trim(int capacity)
    {
        foreach (Entry spare in _spare)
        {
            RecycledListContent.Unbind(spare.Control);
            spare.Control.SetCurrentValue(Visual.IsVisibleProperty, false);
        }
        while (_spare.Count > capacity) remove(_spare.Pop().Control);
    }

    internal void Detach(MountedListBox owner, Avalonia.Controls.Controls children)
    {
        foreach (var (index, entry) in _bound)
        {
            _bound.Remove(index);
            if (entry.Generated) owner.ItemContainerGenerator.ClearItemContainer(entry.Control);
        }
        if (KeyboardNavigation.GetTabOnceActiveElement(owner) is Control active && children.Contains(active))
            KeyboardNavigation.SetTabOnceActiveElement(owner, null);
        foreach (Control child in children) owner.RemoveMountedLogicalChild(child);
        _spare.Clear();
    }
}
