using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// MR-02: every image of one opened post in the full width of the details panel (see <see cref="InspectorPostMediaLayout"/>).
/// Only an opened row owns one with entries; a collapsed or recycled row releases every bitmap, so the virtualized list keeps its cost.
/// MR-03: the small archive thumbnail is the placeholder; large cells are then decoded at their physical panel size.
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
    private bool _paused = true;

    internal int SlotCount => _slots.Count;
    internal IReadOnlyList<InspectorMediaCell> Cells => _cells;

    internal void Configure(ThumbnailDecodeGate? thumbnailGate, ThumbnailDecodeGate? previewGate,
        Func<(double MaxHeight, int Strip)> limits, Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? takePreload)
    {
        _thumbnailGate = thumbnailGate;
        _previewGate = previewGate;
        _limits = limits;
        _takePreload = takePreload;
        foreach (Slot slot in _slots) slot.Refresh(_paused);
    }

    internal void SetEntries(IReadOnlyList<GalleryEntry>? entries)
    {
        entries ??= Array.Empty<GalleryEntry>();
        if (SameEntries(entries)) return;
        _entries = entries;
        Rebuild();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        foreach (Slot slot in _slots) slot.Refresh(_paused);
    }

    /// <summary>A collapsed row keeps nothing: bitmaps go back, decodes stop.</summary>
    internal void Release()
    {
        _entries = Array.Empty<GalleryEntry>();
        Rebuild();
    }

    private bool SameEntries(IReadOnlyList<GalleryEntry> next)
    {
        if (ReferenceEquals(next, _entries)) return true;
        if (next.Count != _entries.Count) return false;
        for (int i = 0; i < next.Count; i++)
            if (next[i].EntryKey != _entries[i].EntryKey || next[i].Asset != _entries[i].Asset) return false;
        return true;
    }

    private int VisibleCount(int strip) => _entries.Count < 3 ? _entries.Count : 1 + Math.Min(_entries.Count - 1, strip);

    private void Rebuild()
    {
        foreach (Slot slot in _slots) slot.Dispose();
        _slots.Clear();
        Children.Clear();
        _cells = Array.Empty<InspectorMediaCell>();
        int strip = _limits?.Invoke().Strip ?? Config.InspectorMediaStripDefault;
        int visible = VisibleCount(strip);
        for (int i = 0; i < visible; i++)
        {
            Slot slot = new(this, _entries[i], i, _entries.Count, i < InspectorPostMedia.LargeSlotCount(_entries.Count));
            _slots.Add(slot);
            Children.Add(slot);
            slot.Refresh(_paused);
        }
        if (_entries.Count >= 3 && _entries.Count > visible) _slots[^1].ShowMoreBadge(_entries.Count - visible);
        IsVisible = visible > 0;
        InvalidateMeasure();
    }

    private IReadOnlyList<InspectorMediaCell> ComputeCells(double width)
    {
        (double maxHeight, int strip) = _limits?.Invoke() ?? (480, Config.InspectorMediaStripDefault);
        List<double?> aspects = new(_entries.Count);
        foreach (GalleryEntry entry in _entries)
            aspects.Add(InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height));
        // A decoded bitmap knows its real shape when the capture did not record one.
        for (int i = 0; i < _slots.Count; i++)
            if (aspects[i] == null && _slots[i].BitmapAspect is { } real) aspects[i] = real;
        return InspectorPostMediaLayout.Arrange(aspects, width, maxHeight, strip);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 320;
        _cells = _slots.Count == 0 ? Array.Empty<InspectorMediaCell>() : ComputeCells(width);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i < _cells.Count) _slots[i].Relayout(_cells[i].Bounds.Size, scale);
            else _slots[i].Relayout(default, scale);
            _slots[i].Measure(i < _cells.Count ? _cells[i].Bounds.Size : default);
        }
        return new Size(width, InspectorPostMediaLayout.Height(_cells));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < _slots.Count; i++)
            if (i < _cells.Count) _slots[i].Arrange(_cells[i].Bounds);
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
        private readonly GalleryEntry _entry;
        private readonly bool _decodePreview;
        private readonly Image _image = new()
        {
            Stretch = Stretch.Uniform, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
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

        internal double? BitmapAspect => (_preview.Value ?? _placeholder.Value) is { Size: { Width: > 0, Height: > 0 } size }
            ? size.Width / size.Height : null;

        internal Slot(InspectorPostMediaView owner, GalleryEntry entry, int index, int total, bool decodePreview)
        {
            _owner = owner;
            _entry = entry;
            _decodePreview = decodePreview;
            ClipToBounds = true;
            IsHitTestVisible = false;
            this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Background");
            this[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Radius.Control");
            Child = _image;
            AutomationProperties.SetName(this, Texts.T("detail.postImage", index + 1, total));
        }

        internal void Refresh(bool paused)
        {
            if (_disposed) return;
            if (paused)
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

        private void RefreshPreview()
        {
            if (!_decodePreview || _disposed || _owner._paused || _owner._previewGate is not { } gate
                || _cellSize.Width <= 0 || _cellSize.Height <= 0 || _previewPending != null) return;
            if (_preview.Value is { } shown && _previewInfo is { } info
                && InspectorPostMedia.Covers(shown.PixelSize, info, _cellSize, _scaling))
            {
                ApplyImageSize();
                return;
            }
            if (_owner._takePreload?.Invoke(_entry, _cellSize, _scaling) is { } preloaded)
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
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(_entry.Manifest, _entry.Asset),
                    posterCacheDirectory: null, token, gate, lowPriority: true), token);
                if (bitmap == null) return;
                handled = true;
                if (token.IsCancellationRequested || _disposed || _preview.Value != null)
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
                    () => GalleryImageDecoder.DecodePreviewAsync(_entry, fit, (int)ImageOrientation.MaximumPixels,
                        static () => { }, token), token);
                if (token.IsCancellationRequested || _disposed)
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
            Child = null;
            Child = new Panel
            {
                Children =
                {
                    _image,
                    new Border
                    {
                        Background = new SolidColorBrush(Colors.Black, .55), IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = "+" + hidden, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            AutomationProperties.SetHelpText(this, Texts.T("detail.moreMedia", hidden));
        }
    }
}
