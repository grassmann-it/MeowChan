using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal sealed class InspectorKeyedMediaItem(DownloadsWatcherFinding finding, InspectorKeyedMediaPresentation presentation)
{
    internal BooruPostKey Key => Finding.Post;
    internal DownloadsWatcherFinding Finding { get; set; } = finding;
    internal InspectorKeyedMediaPresentation Presentation { get; set; } = presentation;
}

internal sealed record InspectorKeyedMediaPresentation(string Label, string StatusIcon, string StatusText,
    bool IsNew = false, bool Warning = false, GalleryEntry? Preview = null, bool Loading = false,
    BooruPreviewTreatment Treatment = BooruPreviewTreatment.Show);

internal sealed partial class InspectorMediaGrid
{
    internal event Action<BooruPostKey, ListBoxItem>? KeyedOpenRequested;
    internal event EventHandler? KeyedViewportChanged;
    internal Func<BooruPostKey, ListBoxItem, Func<bool>, ContextMenu?>? KeyedMenu { get; set; }
    internal BooruPostKey? SelectedPost => (SelectedItem as InspectorKeyedMediaItem)?.Key;

    internal bool UseKeyedItems { get; private set; }

    internal void EnableKeyedItems()
    {
        UseKeyedItems = true;
        RecycledListContent.Install(this);
        _panel.ViewportChanged += (_, _) => KeyedViewportChanged?.Invoke(this, EventArgs.Empty);
        EffectiveViewportChanged += (_, _) => KeyedViewportChanged?.Invoke(this, EventArgs.Empty);
        ContainerPrepared += (_, _) => KeyedViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    private object? RowAt(int index) => (uint)index < (uint)_entries.Count ? _entries[index] : null;

    private static object? EntryKey(object? item) => item switch
    {
        InspectorKeyedMediaItem keyed => keyed.Key,
        GalleryEntry entry => entry.EntryKey,
        InspectorDialogMediaItem dialogItem => dialogItem.Value,
        _ => null
    };

    internal IEnumerable<BooruPostKey> RealizedPosts => GetRealizedContainers()
        .Select(container => (RowAt(IndexFromContainer(container)) as InspectorKeyedMediaItem)?.Key)
        .OfType<BooruPostKey>();

    internal int FirstKeyedIndex => CaptureKeyedAnchor()?.Index ?? 0;

    private (int Index, double Offset)? CaptureKeyedAnchor()
    {
        if (!_singleRow) return _panel.CaptureAnchor();
        if (_entries.Count == 0 || this.FindDescendantOfType<ScrollContentPresenter>() is not { } presenter) return null;
        int index = Math.Min(_entries.Count - 1, (int)Math.Max(0, presenter.Offset.X / _stripCellSize));
        return (index, index * _stripCellSize - presenter.Offset.X);
    }

    internal void ScrollKeyedToStart() => RestoreKeyedAnchor(0, 0);

    private void RestoreKeyedAnchor(int index, double offset)
    {
        if (!_singleRow) _panel.RestoreAnchor(index, offset);
        else if (this.FindDescendantOfType<ScrollContentPresenter>() is { } presenter)
            presenter.SetCurrentValue(ScrollContentPresenter.OffsetProperty, new Vector(index * _stripCellSize - offset, 0));
    }

    internal void SelectPost(BooruPostKey key, bool focus)
    {
        int index = IndexOf(key);
        if (index < 0) return;
        if (focus)
        {
            UpdateLayout();
            // Realize the scroll destination before focusing. A buffered or newly mounted row
            // can otherwise receive focus against the old viewport.
            ScrollIntoView(index);
            UpdateLayout();
            if (IndexOf(key) != index) return;
            FocusItem(index);
            if (ContainerFromIndex(index) is not { IsFocused: true } && !IsKeyboardFocusWithin)
                Focus(NavigationMethod.Directional);
        }
        else
        {
            SelectedIndex = index;
            ScrollIntoView(index);
        }
    }

    private int IndexOf(BooruPostKey key)
    {
        for (int i = 0; i < _entries.Count; i++)
            if (_entries[i] is InspectorKeyedMediaItem row && row.Key == key) return i;
        return -1;
    }

    internal int ApplyKeyed(IReadOnlyList<InspectorKeyedMediaItem> items, bool keepAnchor)
    {
        var old = _entries.Cast<InspectorKeyedMediaItem>().ToDictionary(item => item.Key);
        var wanted = items.Select(item => item.Key).ToHashSet();
        var anchor = keepAnchor ? CaptureKeyedAnchor() : null;
        BooruPostKey? anchorKey = anchor is { } a ? (RowAt(a.Index) as InspectorKeyedMediaItem)?.Key : null;
        BooruPostKey? selection = SelectedPost;
        int previousIndex = SelectedIndex;
        bool hadFocus = IsKeyboardFocusWithin;
        bool changed = false;
        // An existing row object is the container identity. Patching its presentation emits no collection event.
        _panel.BeginKeyedUpdate();
        try
        {
            // Remove obsolete rows first when there is overlap, so a deletion does not move every survivor.
            // A disjoint replacement inserts the new rows before removing the old ones.
            if (wanted.Overlaps(old.Keys))
                for (int remove = _entries.Count - 1; remove >= 0; remove--)
                    if (_entries[remove] is InspectorKeyedMediaItem previous && !wanted.Contains(previous.Key))
                    {
                        _entries.RemoveAt(remove);
                        changed = true;
                    }

            int index = 0;
            foreach (var item in items)
            {
                if (!old.TryGetValue(item.Key, out var retained))
                {
                    _entries.Insert(index, item);
                    changed = true;
                }
                else
                {
                    if (!ReferenceEquals(_entries[index], retained))
                    {
                        _entries.Move(_entries.IndexOf(retained), index);
                        changed = true;
                    }
                    retained.Finding = item.Finding;
                    if (retained.Presentation != item.Presentation)
                    {
                        retained.Presentation = item.Presentation;
                        var tile = _realized.FirstOrDefault(tile => ReferenceEquals(tile.DataContext, retained));
                        tile?.Refresh(preservePreview: true);
                        if (tile?.FindAncestorOfType<ListBoxItem>() is { } container) SetTileName(container, index);
                    }
                }
                index++;
            }
            if (_entries.Count > index)
            {
                _entries.RemoveRange(index, _entries.Count - index);
                changed = true;
            }
        }
        finally { _panel.EndKeyedUpdate(); }

        if (!changed) return 0;
        int selected = selection is { } key ? IndexOf(key) : -1;
        if (selected < 0 && items.Count > 0) selected = Math.Clamp(previousIndex, 0, items.Count - 1);
        SelectedIndex = selected;
        if (anchor is { Index: > 0 } saved && anchorKey is { } top)
        {
            int index = IndexOf(top);
            RestoreKeyedAnchor(index >= 0 ? index : saved.Index, saved.Offset);
        }
        else if (anchor is not null && items.Count > 0) ScrollKeyedToStart();
        if (hadFocus && selected >= 0 && ContainerFromIndex(selected) is not { IsKeyboardFocusWithin: true })
        {
            if (ContainerFromIndex(selected) is { } container) container.Focus(NavigationMethod.Directional);
            else FocusItem(selected);
        }
        RefreshTileNames();
        return anchor is { Index: > 0 } && anchorKey is { } first
            ? items.TakeWhile(item => item.Key != first).Count(item => !old.ContainsKey(item.Key)) : 0;
    }
}
