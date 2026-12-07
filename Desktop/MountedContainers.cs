using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using MeowChan.Desktop.Controls;

namespace MeowChan.Desktop;

/// <summary>The mounted generated containers of a single virtualizing panel.</summary>
internal sealed class MountedContainers(Action<Control> add, Action<Control> remove)
{
    internal readonly record struct Entry(Control Control, bool Generated, object? Key);

    private readonly Dictionary<int, Entry> _bound = new();
    private readonly Stack<Entry> _spare = new();

    internal (int Bound, int Spare) Counts => (_bound.Count, _spare.Count);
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
