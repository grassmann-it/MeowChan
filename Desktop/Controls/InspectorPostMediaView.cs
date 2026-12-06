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
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// MR-02: every image of one opened post in the full width of the details panel (see <see cref="InspectorPostMediaLayout"/>).
/// Only an opened row owns one with entries; a collapsed or recycled row releases every bitmap, so the virtualized list keeps its cost.
/// </summary>
internal sealed class InspectorPostMediaView : Panel
{
    private readonly List<Slot> _slots = new();
    private IReadOnlyList<GalleryEntry> _entries = Array.Empty<GalleryEntry>();
    private IReadOnlyList<InspectorMediaCell> _cells = Array.Empty<InspectorMediaCell>();
    private ThumbnailDecodeGate? _gate;
    private Func<(double MaxHeight, int Strip)>? _limits;
    private bool _paused = true;

    internal int SlotCount => _slots.Count;
    internal IReadOnlyList<InspectorMediaCell> Cells => _cells;

    internal void Configure(ThumbnailDecodeGate? gate, Func<(double MaxHeight, int Strip)> limits)
    {
        _gate = gate;
        _limits = limits;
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
            Slot slot = new(this, _entries[i], i, _entries.Count);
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
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i < _cells.Count) _slots[i].Measure(_cells[i].Bounds.Size);
            else _slots[i].Measure(default);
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
        private readonly Image _image = new()
        {
            Stretch = Stretch.Uniform, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        private CancellationTokenSource? _pending;
        private Bitmap? _lease;
        private bool _disposed;

        internal double? BitmapAspect => _lease is { Size: { Width: > 0, Height: > 0 } size } ? size.Width / size.Height : null;

        internal Slot(InspectorPostMediaView owner, GalleryEntry entry, int index, int total)
        {
            _owner = owner;
            _entry = entry;
            ClipToBounds = true;
            IsHitTestVisible = false;
            this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Background");
            this[!CornerRadiusProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Workspace.Radius.Control");
            Child = _image;
            AutomationProperties.SetName(this, Texts.T("detail.postImage", index + 1, total));
        }

        internal void Refresh(bool paused)
        {
            if (_disposed || paused || _lease != null || _pending != null || _owner._gate is not { } gate) return;
            _pending = new CancellationTokenSource();
            CancellationToken token = _pending.Token;
            GalleryEntry entry = _entry;
            OpenActions.Start(() => LoadAsync(entry, gate, token), "inspector.post-media");
        }

        private async Task LoadAsync(GalleryEntry entry, ThumbnailDecodeGate gate, CancellationToken token)
        {
            try
            {
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(entry.Manifest, entry.Asset),
                    posterCacheDirectory: null, token, gate, lowPriority: true), token);
                if (bitmap == null) return;
                if (token.IsCancellationRequested || _disposed) { MediaTileThumbnails.Release(bitmap); return; }
                _lease = bitmap;
                _image.Source = bitmap;
                _owner.InvalidateMeasure();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load an opened post image ({FailureType}).", error.GetType().Name);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _image.Source = null;
            if (_lease != null) MediaTileThumbnails.Release(_lease);
            _lease = null;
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
