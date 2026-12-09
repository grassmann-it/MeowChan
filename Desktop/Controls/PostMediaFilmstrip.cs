using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Shared horizontal filmstrip of all media belonging to one post (shown from two media up).
/// Renders lightweight preview thumbnails plus a centered play badge on videos (never an inline video player or transport bar),
/// highlights the currently selected medium, supports horizontal wheel/scrollbar/keyboard navigation, and virtualizes thumbnail
/// decoding to the visible viewport plus a small preload window through <see cref="PreviewPixelBudget"/>.
/// </summary>
public sealed class PostMediaFilmstrip : ListBox
{
    private sealed class Tile
    {
        internal required int Index;
        internal required bool IsVideo;
        internal required ListBoxItem Item;
        internal required Border Frame;
        internal required Image Picture;
        internal required Border Placeholder;
        internal VideoPlayMarkView? PlayMark;
        internal LocalPreviewBinding? LocalBinding;
        internal LocalPreviewPresentation? LocalPreview;
    }

    private readonly List<Tile> _tiles = new();
    private readonly Dictionary<int, (Bitmap Bitmap, Action<Bitmap> Release)> _bitmaps = new();
    private ScrollViewer? _scrollViewer;
    private double _tileHeight = InspectorPostMediaLayout.FilmstripHeightDefault;
    private int _count;
    private int _current;
    private (int Start, int Count) _visibleWindow;
    private bool _syncing;

    protected override Type StyleKeyOverride => typeof(ListBox);

    public PostMediaFilmstrip()
    {
        Name = "PostMediaFilmstrip";
        SelectionMode = SelectionMode.Single;
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = InspectorPostMediaLayout.Gap
        });
        SelectionChanged += OnStripSelectionChanged;
        AddHandler(KeyDownEvent, OnStripKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnStripWheel, RoutingStrategies.Tunnel);
        DoubleTapped += OnStripDoubleTapped;
        SizeChanged += (_, _) => UpdateVisibleWindow();
    }

    /// <summary>Height of each thumbnail tile in DIPs (clamped to the supported range).</summary>
    public double TileHeight
    {
        get => _tileHeight;
        set
        {
            double clamped = InspectorPostMediaLayout.ClampFilmstripHeight(value);
            if (clamped == _tileHeight) return;
            _tileHeight = clamped;
            ApplyTileDimensions();
            UpdateVisibleWindow();
            InvalidateMeasure();
        }
    }

    internal double TileWidth => InspectorPostMediaLayout.FilmstripTileWidth(_tileHeight);
    internal double TilePitch => InspectorPostMediaLayout.FilmstripTilePitch(_tileHeight);
    internal double BandHeight => InspectorPostMediaLayout.FilmstripBandHeight(_tileHeight);

    /// <summary>Budget owner used when leasing and withdrawing decoded thumbnail bitmaps.</summary>
    internal PreviewOwner PixelOwner { get; set; } = PreviewOwner.InspectorInline;

    /// <summary>Prefix for thumbnail border names and automation IDs (1-based index appended).</summary>
    internal string TileNamePrefix { get; set; } = "PostMediaThumbnail";

    /// <summary>Optional guard validating a tile's tag before pointer/keyboard activation fires.</summary>
    internal Func<object?, bool>? TargetIsCurrent { get; set; }

    /// <summary>User selected another thumbnail (click, Enter on non-current item, or Left/Right/Home/End).</summary>
    internal event EventHandler<int>? ItemSelected;

    /// <summary>User pressed Enter on the already-current thumbnail.</summary>
    internal event EventHandler<int>? CurrentActivated;

    /// <summary>User double-clicked a thumbnail (opens that medium in the gallery).</summary>
    internal event EventHandler<int>? ItemDoubleClicked;

    /// <summary>The visible horizontal thumbnail window changed (scroll or resize): decode newly visible indices.</summary>
    internal event EventHandler? ViewportWindowChanged;

    internal int Count => _count;
    internal int CurrentIndex => _current;
    internal int HeldBitmapCount => _bitmaps.Count;
    internal (int Start, int Count) VisibleWindow => _visibleWindow;
    internal IReadOnlyList<int> AllIndexes => _tiles.ConvertAll(tile => tile.Index);

    /// <summary>Indices currently inside the visible horizontal viewport plus preload.</summary>
    internal IReadOnlyList<int> VisibleIndexes
    {
        get
        {
            if (_visibleWindow.Count <= 0 || _tiles.Count == 0) return Array.Empty<int>();
            int end = Math.Min(_count, _visibleWindow.Start + _visibleWindow.Count);
            int start = Math.Max(0, _visibleWindow.Start);
            if (end <= start) return Array.Empty<int>();
            List<int> indexes = new(end - start);
            for (int i = start; i < end; i++) indexes.Add(i);
            return indexes;
        }
    }

    internal bool HasPicture(int index) => _bitmaps.ContainsKey(index);

    internal bool IsInVisibleWindow(int index) =>
        _visibleWindow.Count > 0 && index >= _visibleWindow.Start && index < _visibleWindow.Start + _visibleWindow.Count;

    internal Control? FocusTarget =>
        _current >= 0 && _current < _tiles.Count ? _tiles[_current].Item
        : _tiles.Count > 0 ? _tiles[0].Item : null;

    internal ListBoxItem? ItemAt(int index) => index >= 0 && index < _tiles.Count ? _tiles[index].Item : null;

    internal int IndexOfItem(ListBoxItem? item)
    {
        if (item == null) return -1;
        for (int i = 0; i < _tiles.Count; i++)
            if (ReferenceEquals(_tiles[i].Item, item)) return _tiles[i].Index;
        return -1;
    }

    internal bool IsVideoTile(int index) => index >= 0 && index < _tiles.Count && _tiles[index].IsVideo;

    internal bool HasPlayMark(int index) => index >= 0 && index < _tiles.Count && _tiles[index].PlayMark is { IsVisible: true };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != LocalPreviewPolicy.ActiveProperty || _tiles is null) return;
        foreach (int index in _bitmaps.Keys) RefreshLocalPicture(_tiles[index]);
    }

    /// <summary>Bind the delivered asset of this index before calling SetPicture.</summary>
    internal bool BindLocalPicture(int index, LocalPreviewBinding? binding)
    {
        if (index < 0 || index >= _tiles.Count) return false;
        Tile tile = _tiles[index];
        bool released = false;
        if (tile.LocalBinding?.Identity != binding?.Identity && _bitmaps.Remove(index, out var old))
        {
            ClearTilePicture(tile);
            PreviewPixelBudget.Shared.Withdraw(old.Bitmap, PixelOwner);
            old.Release(old.Bitmap);
            released = true;
        }
        tile.LocalBinding = binding;
        if (_bitmaps.ContainsKey(index)) RefreshLocalPicture(tile);
        return released;
    }

    private void RefreshLocalPicture(Tile tile)
    {
        if (tile.LocalBinding is null && tile.LocalPreview is null) return;
        Panel content = (Panel)tile.Frame.Child!;
        tile.LocalPreview = LocalPreviewPresentation.Bind(tile.LocalPreview, LocalPreviewPolicy.Get(this), tile.LocalBinding,
            content, tile.Picture, content, tile.Item, hint: BooruPreviewHint.Badge);
    }

    private static void ClearTilePicture(Tile tile)
    {
        tile.Picture.Source = null;
        tile.Picture.IsVisible = false;
        tile.Placeholder.IsVisible = true;
        tile.LocalPreview?.Dispose();
        tile.LocalPreview = null;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_scrollViewer != null) _scrollViewer.ScrollChanged -= OnScrollChanged;
        base.OnApplyTemplate(e);
        _scrollViewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        if (_scrollViewer != null) _scrollViewer.ScrollChanged += OnScrollChanged;
        UpdateVisibleWindow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scrollViewer != null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Displays all <paramref name="count"/> media of a post when <paramref name="count"/> is at least 2,
    /// marking <paramref name="current"/>. Returns true when tiles were rebuilt or the visible window needs thumbnails.
    /// </summary>
    internal bool Show(int count, int current, Func<int, string> nameOf, bool samePost,
        Func<int, object?>? tagOf = null, Func<int, bool>? isVideoOf = null, Func<int, string>? labelOf = null,
        Func<int, LocalPreviewBinding?>? localPreviewOf = null)
    {
        if (!ReaderMediaMultiRules.ShowsStrip(count))
        {
            Clear();
            return false;
        }
        if (!samePost) ReleasePictures();
        samePost = samePost && _tiles.Count == count && _tiles.All(tile =>
            tile.Index < count
            && Equals(tile.Item.Tag, tagOf?.Invoke(tile.Index))
            && tile.IsVideo == (isVideoOf?.Invoke(tile.Index) == true));
        current = ReaderMediaSidebarRules.ClampIndex(current, count);
        bool rebuilt = !samePost || _tiles.Count != count;
        bool released = false;
        bool hadFocus = IsKeyboardFocusWithin;
        _syncing = true;
        try
        {
            if (rebuilt) Rebuild(count, nameOf, tagOf, isVideoOf, labelOf, localPreviewOf);
            else if (localPreviewOf is not null)
                for (int i = 0; i < count; i++)
                {
                    LocalPreviewBinding? binding = localPreviewOf(i);
                    if (_tiles[i].LocalBinding != binding) released |= BindLocalPicture(i, binding);
                }
            _count = count;
            _current = current;
            MarkCurrent();
            RecomputeVisibleWindow(notify: false);
            TrimOffscreenPictures();
        }
        finally { _syncing = false; }
        if (hadFocus && SelectedItem is Control selected) selected.Focus();
        return rebuilt || released;
    }

    /// <summary>Updates the marked thumbnail index without rebuilding existing tiles.</summary>
    internal void SetCurrent(int index)
    {
        if (_count <= 0) return;
        int clamped = ReaderMediaSidebarRules.ClampIndex(index, _count);
        if (clamped == _current && SelectedIndex == clamped) return;
        bool hadFocus = IsKeyboardFocusWithin;
        _syncing = true;
        try
        {
            _current = clamped;
            MarkCurrent();
        }
        finally { _syncing = false; }
        if (hadFocus && SelectedItem is Control selected) selected.Focus();
        UpdateVisibleWindow();
    }

    /// <summary>Refreshes localized accessible names and tooltips for all realized tiles.</summary>
    internal void RefreshLabels(Func<int, string> nameOf, Func<int, string>? labelOf = null)
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            Tile tile = _tiles[i];
            string label = labelOf != null ? labelOf(tile.Index) : DefaultLabel(tile.Index, _count, nameOf(tile.Index), tile.IsVideo);
            AutomationProperties.SetName(tile.Item, label);
            ToolTip.SetTip(tile.Item, label);
        }
    }

    /// <summary>Assigns a decoded thumbnail bitmap, enforcing the visible viewport window and <see cref="PreviewPixelBudget"/>.</summary>
    internal bool SetPicture(int index, Bitmap bitmap, Action<Bitmap> release)
    {
        Tile? tile = index >= 0 && index < _tiles.Count ? _tiles[index] : null;
        if (tile == null || !IsVisible || !IsInVisibleWindow(index) || _bitmaps.ContainsKey(index)
            || !PreviewPixelBudget.Shared.TryShow(bitmap, PixelOwner, direct: PreviewPixelBudget.IsDirect(bitmap)))
        {
            release(bitmap);
            return false;
        }
        _bitmaps[index] = (bitmap, release);
        RefreshLocalPicture(tile);
        tile.Picture.Source = bitmap;
        tile.Picture.IsVisible = true;
        tile.Placeholder.IsVisible = false;
        return true;
    }

    /// <summary>Releases decoded bitmaps for tiles that have scrolled outside the visible decode window.</summary>
    internal void TrimOffscreenPictures()
    {
        if (_bitmaps.Count == 0) return;
        List<int>? stale = null;
        foreach (int index in _bitmaps.Keys)
        {
            if (IsInVisibleWindow(index)) continue;
            stale ??= new();
            stale.Add(index);
        }
        if (stale == null) return;
        foreach (int index in stale)
        {
            if (!_bitmaps.Remove(index, out var lease)) continue;
            if (index >= 0 && index < _tiles.Count) ClearTilePicture(_tiles[index]);
            PreviewPixelBudget.Shared.Withdraw(lease.Bitmap, PixelOwner);
            lease.Release(lease.Bitmap);
        }
    }

    /// <summary>Releases every decoded thumbnail bitmap back to <see cref="PreviewPixelBudget"/> while keeping tiles intact.</summary>
    internal void ReleasePictures()
    {
        foreach (Tile tile in _tiles) ClearTilePicture(tile);
        foreach ((Bitmap bitmap, Action<Bitmap> release) in _bitmaps.Values)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, PixelOwner);
            release(bitmap);
        }
        _bitmaps.Clear();
    }

    /// <summary>Clears all tiles, releases all bitmap leases, and resets scroll position.</summary>
    internal void Clear()
    {
        ReleasePictures();
        _tiles.Clear();
        _syncing = true;
        try { Items.Clear(); }
        finally { _syncing = false; }
        _count = 0;
        _current = 0;
        _visibleWindow = default;
        if (_scrollViewer != null) _scrollViewer.Offset = default;
    }

    private void Rebuild(int count, Func<int, string> nameOf, Func<int, object?>? tagOf, Func<int, bool>? isVideoOf,
        Func<int, string>? labelOf, Func<int, LocalPreviewBinding?>? localPreviewOf)
    {
        LocalPreviewBinding?[]? bindings = localPreviewOf is null ? null : Enumerable.Range(0, count).Select(localPreviewOf).ToArray();
        // Retain leases only for indices whose identity stayed unchanged.
        foreach (Tile tile in _tiles)
        {
            int index = tile.Index;
            ClearTilePicture(tile);
            if (index < count && Equals(tile.Item.Tag, tagOf?.Invoke(index))
                && tile.LocalBinding?.Identity == bindings?[index]?.Identity) continue;
            if (!_bitmaps.Remove(index, out var lease)) continue;
            PreviewPixelBudget.Shared.Withdraw(lease.Bitmap, PixelOwner);
            lease.Release(lease.Bitmap);
        }
        Items.Clear();
        _tiles.Clear();

        double tileWidth = TileWidth;
        double tileHeight = _tileHeight;
        double playDiameter = VideoPlayMark.Diameter(new Size(tileWidth, tileHeight), VideoPlayMark.DenseRatio);
        for (int index = 0; index < count; index++)
        {
            bool video = isVideoOf?.Invoke(index) == true;
            Border placeholder = new() { IsHitTestVisible = false };
            placeholder[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder");
            Image picture = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false, IsVisible = false };
            Grid content = new() { ClipToBounds = true };
            content.Children.Add(placeholder);
            content.Children.Add(picture);
            VideoPlayMarkView? playMark = null;
            if (video)
            {
                // Filmstrip thumbnails show only the preview + play badge, never an inline video player or transport bar.
                playMark = new VideoPlayMarkView { Name = TileNamePrefix + "Play" + (index + 1), Diameter = playDiameter };
                content.Children.Add(playMark);
            }
            Border frame = new()
            {
                Name = TileNamePrefix + (index + 1),
                Width = tileWidth,
                Height = tileHeight,
                Child = content,
                ClipToBounds = true
            };
            frame[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Radius.Control");
            AutomationProperties.SetAutomationId(frame, frame.Name);

            string label = labelOf != null ? labelOf(index) : DefaultLabel(index, count, nameOf(index), video);
            ListBoxItem item = new()
            {
                Content = frame,
                Background = Brushes.Transparent,
                Padding = new Thickness(InspectorPostMediaLayout.FilmstripItemPadding),
                MinWidth = 0,
                MinHeight = 0,
                Cursor = PointerCursors.Hand,
                Tag = tagOf?.Invoke(index)
            };
            AutomationProperties.SetName(item, label);
            ToolTip.SetTip(item, label);
            Tile tile = new()
            {
                Index = index,
                IsVideo = video,
                Item = item,
                Frame = frame,
                Picture = picture,
                Placeholder = placeholder,
                PlayMark = playMark,
                LocalBinding = bindings?[index]
            };
            _tiles.Add(tile);
            if (_bitmaps.TryGetValue(index, out (Bitmap Bitmap, Action<Bitmap> Release) held))
            {
                RefreshLocalPicture(tile);
                picture.Source = held.Bitmap;
                picture.IsVisible = true;
                placeholder.IsVisible = false;
            }
            Items.Add(item);
        }
    }

    private void ApplyTileDimensions()
    {
        double tileWidth = TileWidth;
        double tileHeight = _tileHeight;
        double playDiameter = VideoPlayMark.Diameter(new Size(tileWidth, tileHeight), VideoPlayMark.DenseRatio);
        foreach (Tile tile in _tiles)
        {
            tile.Frame.Width = tileWidth;
            tile.Frame.Height = tileHeight;
            if (tile.PlayMark != null) tile.PlayMark.Diameter = playDiameter;
        }
    }

    private void MarkCurrent()
    {
        foreach (Tile tile in _tiles)
        {
            bool current = tile.Index == _current;
            tile.Frame.BorderThickness = new Thickness(current ? 2 : 1);
            tile.Frame[!Border.BorderBrushProperty] = new DynamicResourceExtension(current ? "Workspace.FocusRing" : "Workspace.CardEdge");
            tile.Item.Opacity = current ? 1 : 0.8;
        }
        int at = _current >= 0 && _current < _tiles.Count ? _current : -1;
        SelectedIndex = at;
        if (at >= 0) _tiles[at].Item.BringIntoView();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.X != 0 || e.ViewportDelta.X != 0 || e.ExtentDelta.X != 0)
            UpdateVisibleWindow();
    }

    private void UpdateVisibleWindow()
    {
        if (_count <= 0) return;
        RecomputeVisibleWindow(notify: true);
    }

    private void RecomputeVisibleWindow(bool notify)
    {
        double offset = _scrollViewer?.Offset.X ?? 0;
        double viewport = _scrollViewer is { Viewport.Width: > 0 } viewer ? viewer.Viewport.Width : Bounds.Width;
        var next = InspectorPostMediaLayout.VisibleFilmstripRange(_count, offset, viewport, _tileHeight, _current);
        if (next == _visibleWindow) return;
        _visibleWindow = next;
        TrimOffscreenPictures();
        if (notify) ViewportWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        ScrollViewer? viewer = _scrollViewer ?? this.FindDescendantOfType<ScrollViewer>();
        if (viewer == null || !StripWheel.TryScroll(viewer, e.Delta, TilePitch)) return;
        e.Handled = true;
    }

    private void OnStripSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || SelectedItem is not ListBoxItem item) return;
        int index = IndexOfItem(item);
        if (index < 0 || index == _current || TargetIsCurrent?.Invoke(item.Tag) == false) return;
        ItemSelected?.Invoke(this, index);
    }

    private void OnStripKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || !IsVisible || _count <= 0) return;
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End)
        {
            e.Handled = true;
            int target = ReaderMediaMultiRules.KeyTarget(_current, _count, e.Key);
            if (target == _current) return;
            if (SelectedItem is ListBoxItem selected && TargetIsCurrent?.Invoke(selected.Tag) == false) return;
            ItemSelected?.Invoke(this, target);
            return;
        }
        if (e.Key is Key.Enter or Key.Space && ItemActivation.ContainerAt(e.Source, this) is ListBoxItem origin)
        {
            int index = IndexOfItem(origin);
            if (index < 0) return;
            e.Handled = true;
            if (TargetIsCurrent?.Invoke(origin.Tag) == false) return;
            if (index != _current) ItemSelected?.Invoke(this, index);
            else if (e.Key == Key.Enter) CurrentActivated?.Invoke(this, index);
        }
    }

    private void OnStripDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || !IsVisible || !ItemActivation.IsItemDoubleClick(e, this)
            || ItemActivation.ContainerAt(e.Source, this) is not ListBoxItem item) return;
        int index = IndexOfItem(item);
        if (index < 0) return;
        e.Handled = true;
        if (TargetIsCurrent?.Invoke(item.Tag) == false) return;
        ItemDoubleClicked?.Invoke(this, index);
    }

    internal static string DefaultLabel(int index, int count, string fileName, bool video) =>
        Texts.T(video ? "postMedia.filmstripVideoItem" : "postMedia.filmstripItem",
            index + 1, count, fileName.Length > 0 ? fileName : "—");
}
