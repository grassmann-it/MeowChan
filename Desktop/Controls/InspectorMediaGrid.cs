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
using Avalonia.Controls.Primitives;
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

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The menu host closes on visual detach and lives with this grid's input handlers.")]
internal sealed class InspectorMediaGrid : ListBox
{
    private readonly AvaloniaList<GalleryEntry> _entries = new();
    private readonly HashSet<Tile> _realized = new();
    private readonly MediaTilePanel _panel = new() { AppendWithoutReset = true };
    private readonly TileHoverPreview _largePreview = new();
    private readonly ContextMenuTarget _menuTarget;
    private readonly ContextMenuHost _tileMenu;
    private Func<bool>? _allowsLargePreview;
    private Func<bool>? _allowsHover;
    private ThumbnailDecodeGate? _gate;
    private bool _paused = true;
    private GalleryEntryKey? _pendingFocus;
    private bool _singleRow;
    private double _stripCellSize;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal event Action<GalleryEntry, ListBoxItem>? OpenRequested;
    internal event Action<InspectorPreviewAction, GalleryEntry, ListBoxItem>? ActionRequested;
    internal Func<string, bool>? CanCopyPostLink { get; set; }
    internal Func<GalleryEntry, bool>? InspectPostRequested { get; set; }
    internal ReaderInlineVideoController? VideoController { get; set; }
    internal Panel? VideoTransportHost { get; set; }

    public InspectorMediaGrid()
    {
        AutoScrollToSelectedItem = false;
        ItemsSource = _entries;
        ItemsPanel = new FuncTemplate<Panel?>(() => _panel);
        ItemTemplate = new FuncDataTemplate<GalleryEntry>((_, _) => new Tile(this), supportsRecycling: true);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (_singleRow && !e.Handled && e.KeyModifiers == KeyModifiers.None
                && this.FindDescendantOfType<ScrollViewer>() is { } viewer
                && StripWheel.TryScroll(viewer, e.Delta, _stripCellSize)) e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ContainerPrepared += (_, e) =>
        {
            SetTileName(e.Container, e.Index);
            SizeStripCell(e.Container);
            if (_pendingFocus is { } key && (uint)e.Index < (uint)_entries.Count && _entries[e.Index].EntryKey == key)
                Dispatcher.UIThread.Post(() => FinishTileFocus(e.Index, key), DispatcherPriority.Loaded);
        };
        _menuTarget = new ContextMenuTarget(this, preferRequestSource: true);
        _tileMenu = ContextMenuHost.ForMedia(this, BuildTileMenu, resolveOrigin: () => (Control?)_menuTarget.Find<ListBoxItem>() ?? this,
            acceptSource: source => !ItemActivation.IsOwnedByInteractivePart(source, this)
                || source is Visual visual && _realized.Any(tile => tile.IsVideoSource(visual)),
            allowItemControls: true);
        ContainerClearing += (_, e) =>
        {
            if (_tileMenu.OpenMenu is { } menu && ReferenceEquals(e.Container.ContextMenu, menu)) _tileMenu.Close();
        };
        AddHandler(KeyDownEvent, OnTileKey, RoutingStrategies.Tunnel);
        AddHandler(TappedEvent, OnTileTapped, RoutingStrategies.Bubble);
        AddHandler(DoubleTappedEvent, OnTileDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        SelectionChanged += (_, _) => _largePreview.Clear();
        LostFocus += (_, _) =>
        {
            if (_largePreview.IsKeyboardPreview) _largePreview.Clear();
        };
        GotFocus += (_, e) =>
        {
            if (ReferenceEquals(e.Source, this)) FocusItem(Math.Max(0, SelectedIndex));
        };
    }

    internal void EnableLargePreview(Func<bool> allowsPreview, Func<bool> allowsHover)
    {
        _allowsLargePreview = allowsPreview;
        _allowsHover = allowsHover;
        _largePreview.Configure(true);
    }

    /// <summary>The shell applies the profile's hover limits here (f-H3), including after a settings save.</summary>
    internal void ConfigureLargePreview(int delayMilliseconds, int maximumEdgePixels)
        => _largePreview.Configure(true, delayMilliseconds, maximumEdgePixels);

    internal void DismissLargePreview() => _largePreview.Clear();

    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }

    internal bool AllowsLargePreview => _allowsLargePreview?.Invoke() == true;

    internal bool TryDismissKeyboardPreview(object? source)
    {
        if (!_largePreview.IsKeyboardPreview || source is not ListBoxItem { IsFocused: true } item
            || !ReferenceEquals(item, ContainerFromIndex(SelectedIndex))) return false;
        _largePreview.Clear();
        return true;
    }

    internal void UseDecodeGate(ThumbnailDecodeGate gate) => _gate = gate;

    internal void FitSquareCellsToViewport() => _panel.FitSquareCells = true;

    internal void SetFilmstrip(bool singleRow, double contentHeight)
    {
        double cellSize = Math.Clamp(contentHeight - 8, 32, _panel.ColumnWidth);
        if (_singleRow == singleRow && (!singleRow || _stripCellSize == cellSize)) return;
        bool switchPanel = _singleRow != singleRow;
        bool hadFocus = IsKeyboardFocusWithin;
        int previous = SelectedIndex;
        _stripCellSize = cellSize;
        _singleRow = singleRow;
        if (switchPanel)
        {
            ItemsPanel = singleRow
                ? new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal })
                : new FuncTemplate<Panel?>(() => _panel);
            ScrollViewer.SetHorizontalScrollBarVisibility(this, singleRow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(this, singleRow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Visible);
            ScrollViewer.SetAllowAutoHide(this, singleRow);
        }
        foreach (Control container in GetRealizedContainers()) SizeStripCell(container);
        UpdateVideoTransportHeight();
        if (switchPanel && previous >= 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (_singleRow != singleRow || SelectedIndex != previous || !IsEffectivelyVisible) return;
                ScrollIntoView(previous);
                if (hadFocus && (IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null))
                    FocusItem(previous);
            }, DispatcherPriority.Loaded);
    }

    private void SizeStripCell(Control container)
    {
        container.Width = _singleRow ? _stripCellSize : double.NaN;
        container.Height = _singleRow ? _stripCellSize : double.NaN;
    }

    private void UpdateVideoTransportHeight()
    {
        if (VideoTransportHost is { } host)
            host.MinHeight = !_singleRow && VideoController != null
                && _entries.Any(entry => entry is { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false })
                ? ReaderInlineVideoSlot.ReservedTransportHeight : 0;
    }

    internal void SetTileSize(int size)
    {
        _panel.ColumnWidth = size + 4;
        if (!_panel.FitSquareCells) _panel.ItemHeight = size + 4;
    }

    internal void SetEntries(IReadOnlyList<GalleryEntry> entries, int count)
    {
        int prefix = 0;
        while (prefix < count && prefix < _entries.Count
            && _entries[prefix].EntryKey == entries[prefix].EntryKey && _entries[prefix].Asset == entries[prefix].Asset
            && _entries[prefix].Attachment?.Width == entries[prefix].Attachment?.Width
            && _entries[prefix].Attachment?.Height == entries[prefix].Attachment?.Height) prefix++;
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
        UpdateVideoTransportHeight();
        RefreshTileNames();
    }

    internal void ClearEntries()
    {
        _tileMenu.Close();
        _largePreview.Clear();
        _pendingFocus = null;
        foreach (Tile tile in _realized) tile.RetireVideo();
        _entries.Clear();
        if (VideoTransportHost is { } host)
        {
            host.Children.Clear();
            host.MinHeight = 0;
        }
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (paused)
        {
            _tileMenu.Close();
            _largePreview.Clear();
        }
        foreach (Tile tile in _realized) tile.Refresh();
    }

    internal void RefreshTileNames()
    {
        foreach (Control container in GetRealizedContainers())
            SetTileName(container, IndexFromContainer(container));
        foreach (Tile tile in _realized) tile.Localize();
    }

    private void SetTileName(Control container, int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        GalleryEntry entry = _entries[index];
        string fileName = entry.Asset.OriginalFileName ?? Path.GetFileName(entry.Asset.Path);
        string label = Texts.T(entry.Kind == SavedMediaKind.Video ? "detail.videoTile" : "detail.imageTile", index + 1, _entries.Count, fileName);
        AutomationProperties.SetName(container, label);
        string? previewHint = _allowsLargePreview != null && entry.Kind == SavedMediaKind.Image
            ? Texts.T("detail.imagePreviewKeys") : null;
        AutomationProperties.SetHelpText(container, previewHint);
        ToolTip.SetTip(container, previewHint == null ? fileName : fileName + Environment.NewLine + previewHint);
    }

    private void FocusItem(int index)
    {
        if ((uint)index >= (uint)_entries.Count) return;
        SelectedIndex = index;
        if (_singleRow) ScrollIntoView(index);
        else _panel.RequestCellInView(index);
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
        if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.None &&
            e.Source is ListBoxItem { IsFocused: true } focused &&
            ReferenceEquals(focused, ContainerFromIndex(SelectedIndex)) &&
            _realized.FirstOrDefault(tile => focused.IsVisualAncestorOf(tile)) is { } previewTile &&
            previewTile.ShowKeyboardPreview(focused))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && TryDismissKeyboardPreview(e.Source))
            e.Handled = true;
        _largePreview.Clear();
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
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
            int index = _singleRow ? FilmstripIndex(target) : _panel.NavigationIndex(target, Math.Max(0, SelectedIndex));
            if (index >= 0) FocusItem(index);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space
            && (ItemActivation.ContainerAt(e.Source, this) ?? ContainerFromIndex(SelectedIndex)) is ListBoxItem { DataContext: GalleryEntry entry } origin
            && !ItemActivation.IsOwnedByInteractivePart(e.Source, origin))
        {
            e.Handled = true;
            if (e.Key == Key.Space && _realized.FirstOrDefault(tile => origin.IsVisualAncestorOf(tile))?.TryToggleVideo() == true)
                return;
            OpenTile(entry, origin);
        }
    }

    private int FilmstripIndex(NavigationDirection direction)
    {
        if (_entries.Count == 0) return -1;
        int current = Math.Max(0, SelectedIndex);
        int page = Math.Max(1, (int)(Bounds.Width / _stripCellSize));
        return Math.Clamp(direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => _entries.Count - 1,
            NavigationDirection.Left => current - 1,
            NavigationDirection.Right => current + 1,
            NavigationDirection.PageUp => current - page,
            NavigationDirection.PageDown => current + page,
            _ => current
        }, 0, _entries.Count - 1);
    }

    private void OnTileTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual visual || visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } origin) return;
        if (visual.FindAncestorOfType<Button>(includeSelf: true) is { Name: "InspectorMediaTileMore" }) return;
        int index = IndexFromContainer(origin);
        if (index < 0 || index >= _entries.Count) return;
        e.Handled = true;
        if (_realized.FirstOrDefault(tile => origin.IsVisualAncestorOf(tile)) is { HasInlineVideo: true } tile)
        {
            if (!tile.IsVideoSource(visual)) tile.TryToggleVideo();
            return;
        }
        OpenTile(_entries[index], origin);
    }

    private void OnTileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: GalleryEntry entry } origin
            || source.FindAncestorOfType<Button>(includeSelf: true) is { Name: "InspectorMediaTileMore" }) return;
        e.Handled = true;
        OpenTile(entry, origin);
    }

    private bool TileIsCurrent(GalleryEntry entry, ListBoxItem origin) =>
        !_paused && IsEffectivelyVisible && ReferenceEquals(origin.DataContext, entry)
        && origin.IsAttachedToVisualTree() && this.IsVisualAncestorOf(origin) && PreviewAllowed?.Invoke(entry) != false;

    private void OpenTile(GalleryEntry entry, ListBoxItem origin)
    {
        if (TileIsCurrent(entry, origin)) OpenRequested?.Invoke(entry, origin);
    }

    private ContextMenu? BuildTileMenu()
    {
        if (_menuTarget.Find<ListBoxItem>() is not { DataContext: GalleryEntry entry } origin) return null;
        _largePreview.Clear();
        bool Current() => TileIsCurrent(entry, origin);
        return InspectorPreviewActions.MediaMenu(entry, origin, Current, blocked: !Current(), () => OpenTile(entry, origin),
            action =>
            {
                if (action != InspectorPreviewAction.Reader || InspectPostRequested?.Invoke(entry) != true)
                    ActionRequested?.Invoke(action, entry, origin);
            },
            entry.Post is { } post && CanCopyPostLink?.Invoke(post.PostId) == true);
    }

    private sealed class Tile : Border, IDisposable
    {
        private readonly InspectorMediaGrid _owner;
        private readonly TileLoadingSkeleton _loadingSkeleton = new();
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        private readonly Control _placeholder = CommandBindings.NamedIcon("image", 20);
        private readonly Grid _frame;
        private readonly ReaderMediaSidebar.VideoFrame _fittedFrame;
        private readonly Button _more = new()
        {
            Name = "InspectorMediaTileMore", Classes = { "media-info-action" }, Focusable = false, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(WorkspaceMetrics.Space4)
        };
        private ReaderInlineVideoSlot? _inlineVideo;
        private CancellationTokenSource? _pending;
        private Bitmap? _lease;
        private Rect _viewport;

        internal Tile(InspectorMediaGrid owner)
        {
            _owner = owner;
            Classes.Add("inspector-preview-tile");
            ClipToBounds = true;
            _frame = new Grid { ClipToBounds = true, Children = { _loadingSkeleton, _placeholder, _image } };
            _fittedFrame = new ReaderMediaSidebar.VideoFrame { Child = _frame };
            Child = new Panel { Children = { _fittedFrame, _more } };
            _more.Click += (_, e) =>
            {
                e.Handled = true;
                _owner._menuTarget.SetPointerTarget(this);
                _owner._tileMenu.Show();
            };
            _more.PointerEntered += (_, _) => _owner._largePreview.Clear(this);
            PointerEntered += (_, _) => _more.IsVisible = true;
            PointerExited += (_, _) => _more.IsVisible = false;
            _placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            _placeholder.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
            EffectiveViewportChanged += (_, e) =>
            {
                _viewport = e.EffectiveViewport;
                if (!InViewport) _owner._largePreview.Clear(this);
            };
        }

        private bool InViewport => new Rect(Bounds.Size).Intersects(_viewport);

        internal bool HasInlineVideo => _inlineVideo?.IsOffered == true;
        internal bool IsVideoSource(Visual source) => ReferenceEquals(source, _frame) || _frame.IsVisualAncestorOf(source);
        internal void RetireVideo() => _inlineVideo?.WithdrawPreview();

        internal bool TryToggleVideo()
        {
            if (_inlineVideo is not { IsOffered: true } video) return false;
            OpenActions.Start(video.ToggleAsync, "reader.video.toggle");
            return true;
        }

        private void OfferVideo(GalleryEntry entry)
        {
            if (_owner.VideoController == null || entry is not { Kind: SavedMediaKind.Video, Asset.PreviewOnly: false }) return;
            if (_inlineVideo == null)
            {
                _inlineVideo = new ReaderInlineVideoSlot(_frame, activatorWhenIdle: true, trackViewport: true, showPlayMark: true)
                {
                    ShortcutContext = "downloads",
                    PresentationChanged = UpdateVideoTransport
                };
            }
            bool Current() => !_owner._paused && ReferenceEquals(DataContext, entry) && _owner.PreviewAllowed?.Invoke(entry) != false;
            _inlineVideo.OfferSavedPreview(_owner.VideoController, entry, Current, () =>
            {
                if (Current() && this.FindAncestorOfType<ListBoxItem>() is { } origin) _owner.OpenRequested?.Invoke(entry, origin);
            });
        }

        private void UpdateVideoTransport()
        {
            if (_owner.VideoTransportHost is not { } host || _inlineVideo is not { } video) return;
            if (video.IsLive || video.ErrorText.Length != 0)
            {
                if (ReferenceEquals(video.Below.Parent, host)) return;
                host.Children.Clear();
                host.Children.Add(video.Below);
            }
            else host.Children.Remove(video.Below);
        }

        private bool CanPreview() => !_owner._paused && _lease != null && InViewport && IsEffectivelyVisible
            && DataContext is GalleryEntry { Kind: SavedMediaKind.Image }
            && _owner.AllowsLargePreview;

        private bool CanHover() => !_more.IsPointerOver && _owner._tileMenu.OpenMenu == null
            && _owner._allowsHover?.Invoke() == true && CanPreview();

        internal void Localize() => IconButtons.Apply(_more, "more-horizontal", Texts.T("detail.moreActions"));

        internal bool ShowKeyboardPreview(ListBoxItem origin)
        {
            if (DataContext is not GalleryEntry entry || _lease == null) return false;
            // A re-realized tile can finish decoding before its first effective viewport arrives.
            if (!InViewport) UpdateLayout();
            return _owner._largePreview.ShowKeyboard(this, () => _lease, () =>
                origin.IsFocused && origin.IsVisualAncestorOf(this) && ReferenceEquals(_owner.SelectedItem, entry)
                && ReferenceEquals(DataContext, entry) && CanPreview());
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.Pointer.Type == PointerType.Mouse && CanHover())
                _owner._largePreview.Track(this, e, () => _lease, CanHover);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _owner._realized.Add(this);
            Localize();
            Refresh();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _owner._realized.Remove(this);
            _more.IsVisible = false;
            _viewport = default;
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
            double? aspect = entry.Kind == SavedMediaKind.Video
                ? InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height) ?? InspectorPostMediaLayout.DefaultVideoAspect
                : null;
            if (_fittedFrame.Aspect != aspect)
            {
                _fittedFrame.Aspect = aspect;
                _fittedFrame.InvalidateMeasure();
            }
            OfferVideo(entry);
            if (_owner._paused || _owner._gate is not { } gate || _owner.PreviewAllowed?.Invoke(entry) == false) return;
            _pending = new CancellationTokenSource();
            CancellationToken token = _pending.Token;
            _loadingSkeleton.IsLoading = true;
            OpenActions.Start(() => LoadAsync(entry, gate, token), "inspector.thumbnail");
        }

        private async Task LoadAsync(GalleryEntry entry, ThumbnailDecodeGate gate, CancellationToken token)
        {
            try
            {
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(
                    new ArchiveAssetRow(entry.Manifest, entry.Asset),
                    posterCacheDirectory: null, token, gate, lowPriority: false), token);
                if (bitmap == null) return;
                if (token.IsCancellationRequested || _owner._paused || !ReferenceEquals(DataContext, entry)
                    || _owner.PreviewAllowed?.Invoke(entry) == false
                    || !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.InspectorGrid,
                        direct: MediaTileThumbnails.Cache.LeasesOf(bitmap) == 0))
                {
                    MediaTileThumbnails.Release(bitmap);
                    return;
                }
                _lease = bitmap;
                _image.Source = bitmap;
                _placeholder.IsVisible = false;
                _loadingSkeleton.IsLoading = false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a Downloads inspector thumbnail ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (_pending?.Token == token) _loadingSkeleton.IsLoading = false;
            }
        }

        public void Dispose() => Release();

        private void Release()
        {
            RetireVideo();
            _owner._largePreview.Clear(this);
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _loadingSkeleton.IsLoading = false;
            _image.Source = null;
            _placeholder.IsVisible = true;
            if (_lease != null)
            {
                PreviewPixelBudget.Shared.Withdraw(_lease, PreviewOwner.InspectorGrid);
                MediaTileThumbnails.Release(_lease);
            }
            _lease = null;
        }
    }
}
