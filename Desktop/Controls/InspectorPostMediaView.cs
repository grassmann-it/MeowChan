using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// MR-02: every image of one opened post in the full width of the details panel (see <see cref="InspectorPostMediaLayout"/>).
/// Only an opened row owns one with entries; a collapsed or recycled row releases every bitmap, so the virtualized list keeps its cost.
/// MR-03: the small archive thumbnail is the placeholder; large cells are then decoded at their physical panel size.
/// MR-04: one image is the current one (the first, or wherever Left and Right moved it): Space and a click open it in the gallery, and from
/// three images on it is the one shown large.
/// </summary>
internal sealed class InspectorPostMediaView : Panel
{
    private readonly List<Slot> _slots = new();
    private IReadOnlyList<GalleryEntry> _entries = Array.Empty<GalleryEntry>();
    private IReadOnlyList<InspectorMediaCell> _cells = Array.Empty<InspectorMediaCell>();
    private ThumbnailDecodeGate? _thumbnailGate;
    private ThumbnailDecodeGate? _previewGate;
    private Func<(double MaxHeight, int Strip)>? _limits;
    private Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? _takePreload;
    private int _current;
    private Size _measuredSize;
    private bool _paused = true;

    private int _maximumPreviewPixels = Config.SidebarPreviewMaximumPixelsDefault;
    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }

    internal void SetMaximumPreviewPixels(int maximumPixels)
    {
        if (_maximumPreviewPixels == maximumPixels) return;
        _maximumPreviewPixels = maximumPixels;
        foreach (Slot slot in _slots) slot.ResetLargePreview();
    }

    /// <summary>A click on an image: the owner opens the gallery at exactly this image.</summary>
    internal event Action<GalleryEntry>? OpenRequested;
    /// <summary>The current image changed (Left and Right).</summary>
    internal event Action? CurrentChanged;

    internal ThumbnailDecodeGate? PreviewGate => _previewGate;
    internal int SlotCount => _slots.Count;
    internal int ImageCount => _entries.Count;
    internal int CurrentPosition => _entries.Count == 0 ? 0 : _current + 1;
    internal bool FillPane { get; set; }
    internal IReadOnlyList<InspectorMediaCell> Cells => _cells;
    /// <summary>The image Space opens in the gallery.</summary>
    internal GalleryEntry? Current => _entries.Count == 0 ? null : _entries[Math.Clamp(_current, 0, _entries.Count - 1)];

    public InspectorPostMediaView() => AddHandler(TappedEvent, OnImageTapped, RoutingStrategies.Tunnel);

    internal void Configure(ThumbnailDecodeGate? thumbnailGate, ThumbnailDecodeGate? previewGate,
        Func<(double MaxHeight, int Strip)> limits, Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? takePreload)
    {
        _thumbnailGate = thumbnailGate;
        _previewGate = previewGate;
        _limits = limits;
        _takePreload = takePreload;
        foreach (Slot slot in _slots) slot.Refresh(_paused);
    }

    /// <summary>
    /// Shows <paramref name="entries"/> (null: none). A paused view only parks its images (the gallery covers the panel): the cells go, the
    /// current image stays. A collapsed or detached row forgets them.
    /// </summary>
    internal void SetEntries(IReadOnlyList<GalleryEntry>? entries)
    {
        entries ??= Array.Empty<GalleryEntry>();
        if (SameEntries(entries))
        {
            // The same images come back after a pause: the cells are rebuilt around the image that stayed current.
            if (_slots.Count == 0 && entries.Count > 0) Rebuild();
            return;
        }
        if (_paused && entries.Count == 0)
        {
            ClearSlots();
            return;
        }
        _entries = entries;
        _current = 0;
        Rebuild();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        foreach (Slot slot in _slots) slot.Refresh(_paused);
    }

    /// <summary>A collapsed row keeps nothing: bitmaps go back, decodes stop, the images are forgotten.</summary>
    internal void Release()
    {
        _entries = Array.Empty<GalleryEntry>();
        _current = 0;
        ClearSlots();
    }

    private bool SameEntries(IReadOnlyList<GalleryEntry> next)
    {
        if (ReferenceEquals(next, _entries)) return true;
        if (next.Count != _entries.Count) return false;
        for (int i = 0; i < next.Count; i++)
            if (next[i].EntryKey != _entries[i].EntryKey || next[i].Asset != _entries[i].Asset) return false;
        return true;
    }

    private int VisibleCount(int strip) => !FillPane && _entries.Count < 3
        ? _entries.Count : 1 + Math.Min(_entries.Count - 1, strip);

    /// <summary>
    /// The display order of <paramref name="count"/> images while image <paramref name="current"/> is the current one (MR-04): the current
    /// image first, the others after it around the end of the post. So the large cell (from three images on) always shows the current image
    /// and the strip the rest. In a post row, two images are shown alike and the current one carries the bar.
    /// </summary>
    internal static int[] DisplayOrder(int count, int current, bool singleLargeImage = false)
    {
        int[] order = new int[Math.Max(0, count)];
        int start = count <= 0 || (count < 3 && !singleLargeImage) ? 0 : Math.Clamp(current, 0, count - 1);
        for (int i = 0; i < order.Length; i++) order[i] = (start + i) % order.Length;
        return order;
    }

    /// <summary>Left and Right: the previous or the next image of the post becomes the current one, around the ends.</summary>
    internal bool Step(int delta)
    {
        if (_entries.Count < 2 || delta == 0) return false;
        int next = ((_current + Math.Sign(delta)) % _entries.Count + _entries.Count) % _entries.Count;
        if (next == _current) return false;
        SetCurrent(next);
        return true;
    }

    private void SetCurrent(int index)
    {
        if (_entries.Count == 0) return;
        index = Math.Clamp(index, 0, _entries.Count - 1);
        if (index == _current) return;
        // Two equally large images only move the bar; from three on another image is the large one and the cells are rebuilt.
        if (!FillPane && _entries.Count == 2 && _slots.Count == 2)
        {
            _slots[_current].Mark(false);
            _current = index;
            _slots[_current].Mark(true);
        }
        else
        {
            _current = index;
            Rebuild();
        }
        CurrentChanged?.Invoke();
    }

    // A click on an image opens the gallery there (the header of the row above still folds and unfolds the post).
    private void OnImageTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<Slot>(includeSelf: true) is not { } slot) return;
        e.Handled = true;
        GalleryEntry entry = slot.Entry;
        SetCurrent(slot.Index);
        OpenRequested?.Invoke(entry);
    }

    private void ClearSlots()
    {
        foreach (Slot slot in _slots) slot.Dispose();
        _slots.Clear();
        Children.Clear();
        _cells = Array.Empty<InspectorMediaCell>();
        IsVisible = false;
        InvalidateMeasure();
    }

    private void Rebuild()
    {
        ClearSlots();
        if (_entries.Count == 0) return;
        int strip = _limits?.Invoke().Strip ?? Config.InspectorMediaStripDefault;
        int visible = VisibleCount(strip);
        int[] order = DisplayOrder(_entries.Count, _current, FillPane);
        int largeCount = FillPane ? 1 : InspectorPostMedia.LargeSlotCount(_entries.Count);
        for (int position = 0; position < visible; position++)
        {
            int index = order[position];
            Slot slot = new(this, _entries[index], index, _entries.Count, position < largeCount);
            _slots.Add(slot);
            Children.Add(slot);
            slot.Refresh(_paused);
        }
        if (!FillPane && _entries.Count == 2) _slots[_current].Mark(true);
        if (_entries.Count >= 3 && _entries.Count > visible) _slots[^1].ShowMoreBadge(_entries.Count - visible);
        IsVisible = true;
        InvalidateMeasure();
    }

    internal void RefreshStripLimit()
    {
        if (_entries.Count > 0 && _slots.Count != VisibleCount(_limits?.Invoke().Strip ?? Config.InspectorMediaStripDefault))
            Rebuild();
    }

    private IReadOnlyList<InspectorMediaCell> ComputeCells(Size available)
    {
        (double maxHeight, int strip) = _limits?.Invoke() ?? (480, Config.InspectorMediaStripDefault);
        if (FillPane) return InspectorPostMediaLayout.ArrangeInPane(_entries.Count, available, strip);
        List<double?> aspects = new(_entries.Count);
        // A decoded bitmap knows its real shape when the capture did not record one.
        foreach (Slot slot in _slots)
            aspects.Add(InspectorPostMediaLayout.Aspect(slot.Entry.Attachment?.Width, slot.Entry.Attachment?.Height) ?? slot.BitmapAspect);
        // The layout counts every image of the post (the "+n" of the last strip tile); the hidden ones need no shape.
        while (aspects.Count < _entries.Count) aspects.Add(null);
        return InspectorPostMediaLayout.Arrange(aspects, available.Width, maxHeight, strip);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.DownloadsInspectorDockWidthDefault;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : 480;
        _measuredSize = new Size(width, height);
        MeasureSlots(_measuredSize);
        return new Size(width, InspectorPostMediaLayout.Height(_cells));
    }

    private void MeasureSlots(Size size)
    {
        _cells = _slots.Count == 0 ? Array.Empty<InspectorMediaCell>() : ComputeCells(size);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i < _cells.Count) _slots[i].Relayout(_cells[i].Bounds.Size, scale);
            else _slots[i].Relayout(default, scale);
            _slots[i].Measure(i < _cells.Count ? _cells[i].Bounds.Size : default);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (FillPane && finalSize != _measuredSize) MeasureSlots(finalSize);
        for (int i = 0; i < _slots.Count; i++)
            _slots[i].Arrange(i < _cells.Count ? _cells[i].Bounds : default);
        return finalSize;
    }

    /// <summary>Owner height changed (the visible list grew or shrank): the large image follows.</summary>
    internal void Relayout() => InvalidateMeasure();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    private sealed class Slot : Border, IDisposable
    {
        private readonly InspectorPostMediaView _owner;
        private readonly bool _decodePreview;
        private readonly Image _image = new()
        {
            Stretch = Stretch.Uniform, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        // "+n": how many images of the post stay behind the last strip tile. It lies on arbitrary pictures, so it takes the media
        // scrim and its text colour of the theme instead of fixed colours.
        private readonly Border _more = new()
        {
            IsHitTestVisible = false, IsVisible = false,
            Child = new TextBlock
            {
                Classes = { "tnum" }, FontWeight = FontWeight.SemiBold, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        // MR-04: the current one of two equally large images.
        private readonly Border _mark = new()
        {
            Height = 2, Margin = new Thickness(WorkspaceMetrics.Space4, 0, WorkspaceMetrics.Space4, WorkspaceMetrics.Space4),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Radius.Badge"),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = false, IsHitTestVisible = false
        };
        private readonly InspectorPostMediaLease<Bitmap> _placeholder = new(MediaTileThumbnails.Release);
        private readonly InspectorPostMediaLease<Bitmap> _preview = new(GalleryImageCache.Shared.Release);
        private CancellationTokenSource? _placeholderPending;
        private CancellationTokenSource? _previewPending;
        private GalleryImageInfo? _previewInfo;
        private Size _cellSize;
        private double _scaling = 1;
        private bool _previewRefreshQueued;
        private bool _disposed;

        internal GalleryEntry Entry { get; }
        /// <summary>The place of the image in its post (the large cell shows another one after Left and Right).</summary>
        internal int Index { get; }
        internal double? BitmapAspect => (_preview.Value ?? _placeholder.Value) is { Size: { Width: > 0, Height: > 0 } size }
            ? size.Width / size.Height : null;

        internal Slot(InspectorPostMediaView owner, GalleryEntry entry, int index, int total, bool decodePreview)
        {
            _owner = owner;
            Entry = entry;
            Index = index;
            _decodePreview = decodePreview && entry.Kind == SavedMediaKind.Image;
            ClipToBounds = true;
            Cursor = PointerCursors.Hand;
            this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Elevation.E0");
            this[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Control");
            // Flächen statt Linien: the accent bar marks the current image, nothing frames the cell.
            _mark[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Accent");
            _more[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.MediaScrim");
            ((TextBlock)_more.Child)[!TextBlock.ForegroundProperty] =
                new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Media.PlaceholderText");
            Panel frame = new() { Children = { _image, _more, _mark } };
            if (entry.Kind == SavedMediaKind.Video)
            {
                Border badge = new()
                {
                    Classes = { "inspector-video-badge" }, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4),
                    Child = CommandBindings.NamedIcon("play", 18)
                };
                badge[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.MediaScrim");
                badge[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Shape.Radius.Control");
                badge[!TextElement.ForegroundProperty] =
                    new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Media.PlaceholderText");
                frame.Children.Add(badge);
            }
            Child = frame;
            AutomationProperties.SetName(this, entry.Kind == SavedMediaKind.Video ? Texts.T("reader.video")
                : Texts.T("detail.postImage", index + 1, total));
            AutomationProperties.SetHelpText(this, InspectorPostKeys.ImageHelp(total));
        }

        /// <summary>The bar of the current image (only two equally large images need it: the large cell is obviously the current one).</summary>
        internal void Mark(bool current) => _mark.IsVisible = current;

        internal void Refresh(bool paused)
        {
            if (_disposed) return;
            if (paused || _owner.PreviewAllowed?.Invoke(Entry) == false)
            {
                CancelPlaceholder();
                CancelPreview();
                return;
            }
            if (_placeholder.Value == null && _preview.Value == null && _placeholderPending == null
                && _owner._thumbnailGate is { } thumbnailGate)
            {
                _placeholderPending = new CancellationTokenSource();
                CancellationToken token = _placeholderPending.Token;
                OpenActions.Start(() => LoadPlaceholderAsync(thumbnailGate, token), "inspector.post-media-placeholder");
            }
            RefreshPreview();
        }

        internal void Relayout(Size size, double scaling)
        {
            _cellSize = size;
            _scaling = scaling;
            ApplyImageSize();
            if (_previewRefreshQueued) return;
            _previewRefreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _previewRefreshQueued = false;
                if (!_disposed) RefreshPreview();
            }, DispatcherPriority.Loaded);
        }

        internal void ResetLargePreview()
        {
            CancelPreview();
            _image.Source = _placeholder.Value;
            _previewInfo = null;
            _preview.Clear();
            RefreshPreview();
        }

        private void RefreshPreview()
        {
            if (!_decodePreview || _disposed || _owner._paused || _owner.PreviewAllowed?.Invoke(Entry) == false || _owner._previewGate is not { } gate
                || _cellSize.Width <= 0 || _cellSize.Height <= 0 || _previewPending != null) return;
            if (_preview.Value is { } shown && _previewInfo is { } info
                && InspectorPostMedia.Covers(shown.PixelSize, info, _cellSize, _scaling))
            {
                ApplyImageSize();
                return;
            }
            if (_owner._takePreload?.Invoke(Entry, _cellSize, _scaling) is { } preloaded)
            {
                AcceptPreview(preloaded.Bitmap, preloaded.Info);
                return;
            }
            _previewPending = new CancellationTokenSource();
            CancellationToken token = _previewPending.Token;
            OpenActions.Start(() => LoadPreviewAsync(gate, token), "inspector.post-media");
        }

        private async Task LoadPlaceholderAsync(ThumbnailDecodeGate gate, CancellationToken token)
        {
            CancellationTokenSource? request = _placeholderPending;
            bool handled = false;
            try
            {
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(Entry.Manifest, Entry.Asset),
                    posterCacheDirectory: null, token, gate), token);
                if (bitmap == null) return;
                handled = true;
                if (token.IsCancellationRequested || _disposed || _preview.Value != null || _owner.PreviewAllowed?.Invoke(Entry) == false)
                {
                    MediaTileThumbnails.Release(bitmap);
                    return;
                }
                _image.Source = null;
                _placeholder.Set(bitmap);
                _image.Source = bitmap;
                ApplyImageSize();
                _owner.InvalidateMeasure();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load an opened post placeholder ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (ReferenceEquals(_placeholderPending, request))
                {
                    _placeholderPending?.Dispose();
                    _placeholderPending = null;
                    if (handled) Refresh(_owner._paused);
                }
            }
        }

        private async Task LoadPreviewAsync(ThumbnailDecodeGate gate, CancellationToken token)
        {
            CancellationTokenSource? request = _previewPending;
            bool decoded = false;
            try
            {
                GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(_cellSize, _scaling);
                (Bitmap bitmap, GalleryImageInfo info) = await gate.RunAsync(ThumbnailDecodePriority.Image,
                    () => GalleryImageDecoder.DecodePreviewAsync(Entry, fit, _owner._maximumPreviewPixels,
                        static () => { }, token), token);
                if (token.IsCancellationRequested || _disposed || _owner.PreviewAllowed?.Invoke(Entry) == false)
                {
                    GalleryImageCache.Shared.Release(bitmap);
                    return;
                }
                AcceptPreview(bitmap, info);
                decoded = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not decode an opened post image ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (ReferenceEquals(_previewPending, request))
                {
                    _previewPending?.Dispose();
                    _previewPending = null;
                    if (decoded) Refresh(_owner._paused);
                }
            }
        }

        private void AcceptPreview(Bitmap bitmap, GalleryImageInfo info)
        {
            _image.Source = null;
            _previewInfo = info;
            _preview.Set(bitmap);
            _image.Source = bitmap;
            ApplyImageSize();
            _owner.InvalidateMeasure();
        }

        private void ApplyImageSize()
        {
            Bitmap? bitmap = _preview.Value ?? _placeholder.Value;
            if (bitmap == null)
            {
                _image.Width = double.NaN;
                _image.Height = double.NaN;
                return;
            }
            Size shown = InspectorPostMedia.DisplaySize(bitmap.PixelSize, _cellSize, _scaling);
            _image.Width = shown.Width;
            _image.Height = shown.Height;
        }

        private void CancelPlaceholder()
        {
            _placeholderPending?.Cancel();
            _placeholderPending?.Dispose();
            _placeholderPending = null;
        }

        private void CancelPreview()
        {
            _previewPending?.Cancel();
            _previewPending?.Dispose();
            _previewPending = null;
        }

        public void Dispose()
        {
            _disposed = true;
            CancelPlaceholder();
            CancelPreview();
            _image.Source = null;
            _preview.Clear();
            _placeholder.Clear();
            _previewInfo = null;
        }

        internal void ShowMoreBadge(int hidden)
        {
            if (hidden <= 0) return;
            ((TextBlock)_more.Child!).Text = "+" + hidden;
            _more.IsVisible = true;
            AutomationProperties.SetHelpText(this, Texts.T("detail.moreMedia", hidden));
        }
    }
}
