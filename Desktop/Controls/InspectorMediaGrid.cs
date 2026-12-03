using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal sealed class InspectorMediaGrid : ListBox
{
    private readonly AvaloniaList<GalleryEntry> _entries = new();
    private readonly HashSet<Tile> _realized = new();
    private readonly MediaTilePanel _panel = new() { AppendWithoutReset = true };
    private ThumbnailDecodeGate? _gate;
    private bool _paused = true;
    private GalleryEntryKey? _pendingFocus;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal event Action<GalleryEntry, ListBoxItem>? OpenRequested;

    public InspectorMediaGrid()
    {
        AutoScrollToSelectedItem = false;
        ItemsSource = _entries;
        ItemsPanel = new FuncTemplate<Panel?>(() => _panel);
        ItemTemplate = new FuncDataTemplate<GalleryEntry>((_, _) => new Tile(this), supportsRecycling: true);
        ContainerPrepared += (_, e) =>
        {
            SetTileName(e.Container, e.Index);
            if (_pendingFocus is { } key && (uint)e.Index < (uint)_entries.Count && _entries[e.Index].EntryKey == key)
                Dispatcher.UIThread.Post(() => FinishTileFocus(e.Index, key), DispatcherPriority.Loaded);
        };
        AddHandler(KeyDownEvent, OnTileKey, RoutingStrategies.Tunnel);
        AddHandler(TappedEvent, OnTileTapped, RoutingStrategies.Bubble);
        GotFocus += (_, e) =>
        {
            if (ReferenceEquals(e.Source, this)) FocusItem(Math.Max(0, SelectedIndex));
        };
    }

    internal void UseDecodeGate(ThumbnailDecodeGate gate) => _gate = gate;

    internal void FitSquareCellsToViewport() => _panel.FitSquareCells = true;

    internal void SetTileSize(int size)
    {
        _panel.ColumnWidth = size + 4;
        if (!_panel.FitSquareCells) _panel.ItemHeight = size + 4;
    }

    internal void SetEntries(IReadOnlyList<GalleryEntry> entries, int count)
    {
        int prefix = 0;
        while (prefix < count && prefix < _entries.Count
            && _entries[prefix].EntryKey == entries[prefix].EntryKey && _entries[prefix].Asset == entries[prefix].Asset) prefix++;
        if (prefix < _entries.Count)
        {
            // Preserve the keyboard cursor when a changed capture actually replaces the preview sequence.
            GalleryEntryKey? selected = (SelectedItem as GalleryEntry)?.EntryKey;
            ClearEntries();
            _entries.AddRange(entries.Take(count));
            if (selected != null)
                for (int i = 0; i < count; i++)
                    if (_entries[i].EntryKey == selected) { SelectedIndex = i; break; }
        }
        else if (prefix < count)
            _entries.AddRange(entries.Skip(prefix).Take(count - prefix));
        RefreshTileNames();
    }

    internal void ClearEntries()
    {
        _pendingFocus = null;
        _entries.Clear();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        foreach (Tile tile in _realized) tile.Refresh();
    }

    internal void RefreshTileNames()
    {
        foreach (Control container in GetRealizedContainers())
            SetTileName(container, IndexFromContainer(container));
    }

    private void SetTileName(Control container, int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        GalleryEntry entry = _entries[index];
        string fileName = entry.Asset.OriginalFileName ?? Path.GetFileName(entry.Asset.Path);
        string label = Texts.T(entry.Kind == SavedMediaKind.Video ? "detail.videoTile" : "detail.imageTile", index + 1, _entries.Count, fileName);
        AutomationProperties.SetName(container, label);
        ToolTip.SetTip(container, fileName);
    }

    private void FocusItem(int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        SelectedIndex = index;
        _panel.RequestCellInView(index);
        if (ContainerFromIndex(index) is { } known)
        {
            _pendingFocus = null;
            known.Focus(NavigationMethod.Directional);
        }
        else _pendingFocus = _entries[index].EntryKey;
    }

    private void FinishTileFocus(int index, GalleryEntryKey key)
    {
        if (_pendingFocus != key || SelectedIndex != index || SelectedItem is not GalleryEntry selected || selected.EntryKey != key)
            return;
        _pendingFocus = null;
        if (IsEffectivelyVisible && IsKeyboardFocusWithin)
            ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }

    private void OnTileKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        NavigationDirection? direction = e.Key switch
        {
            Key.Home => NavigationDirection.First,
            Key.End => NavigationDirection.Last,
            Key.Left => NavigationDirection.Left,
            Key.Right => NavigationDirection.Right,
            Key.Up => NavigationDirection.Up,
            Key.Down => NavigationDirection.Down,
            Key.PageUp => NavigationDirection.PageUp,
            Key.PageDown => NavigationDirection.PageDown,
            _ => null
        };
        if (direction is { } target)
        {
            int index = _panel.NavigationIndex(target, Math.Max(0, SelectedIndex));
            if (index >= 0) FocusItem(index);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && SelectedItem is GalleryEntry entry
            && ContainerFromIndex(SelectedIndex) is ListBoxItem origin)
        {
            e.Handled = true;
            OpenRequested?.Invoke(entry, origin);
        }
    }

    private void OnTileTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual visual || visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } origin) return;
        int index = IndexFromContainer(origin);
        if (index < 0 || index >= _entries.Count) return;
        e.Handled = true;
        OpenRequested?.Invoke(_entries[index], origin);
    }

    private sealed class Tile : Border, IDisposable
    {
        private readonly InspectorMediaGrid _owner;
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        private readonly Control _placeholder = CommandBindings.NamedIcon("image", 20);
        private readonly Border _video = new()
        {
            Classes = { "inspector-video-badge" },
            Child = CommandBindings.NamedIcon("play", 12),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        private CancellationTokenSource? _pending;
        private Bitmap? _lease;

        internal Tile(InspectorMediaGrid owner)
        {
            _owner = owner;
            Classes.Add("inspector-preview-tile");
            ClipToBounds = true;
            Child = new Grid { Children = { _placeholder, _image, _video } };
            _placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            _placeholder.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _owner._realized.Add(this);
            Refresh();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _owner._realized.Remove(this);
            Release();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_owner._realized.Contains(this)) Refresh();
        }

        internal void Refresh()
        {
            Release();
            if (DataContext is not GalleryEntry entry) return;
            _video.IsVisible = entry.Kind == SavedMediaKind.Video;
            if (_owner._paused || _owner._gate is not { } gate) return;
            _pending = new CancellationTokenSource();
            CancellationToken token = _pending.Token;
            OpenActions.Start(() => LoadAsync(entry, gate, token), "inspector.thumbnail");
        }

        private async Task LoadAsync(GalleryEntry entry, ThumbnailDecodeGate gate, CancellationToken token)
        {
            try
            {
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(
                    new ArchiveAssetRow(entry.Manifest, entry.Asset),
                    Path.Combine(Config.GetConfigDirectory(), "cache", "video-posters-v1"), token, gate, lowPriority: true), token);
                if (bitmap == null) return;
                if (token.IsCancellationRequested) { MediaTileThumbnails.Release(bitmap); return; }
                _lease = bitmap;
                _image.Source = bitmap;
                _placeholder.IsVisible = false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a Downloads inspector thumbnail ({FailureType}).", error.GetType().Name);
            }
        }

        public void Dispose() => Release();

        private void Release()
        {
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _image.Source = null;
            _placeholder.IsVisible = true;
            if (_lease != null) MediaTileThumbnails.Release(_lease);
            _lease = null;
        }
    }
}
