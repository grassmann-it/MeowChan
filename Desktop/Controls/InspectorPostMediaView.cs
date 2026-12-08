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
/// Still images can use an archive thumbnail while the large cell decodes. Video fields reserve their size before the poster arrives.
/// MR-04: Left and Right select the current medium, shown large when there are at least three. Space activates the current medium.
/// Images open in the gallery and saved videos play in their own frame.
/// </summary>
internal sealed class InspectorPostMediaView : Panel
{
    private readonly List<Slot> _slots = new();
    private IReadOnlyList<GalleryEntry> _entries = Array.Empty<GalleryEntry>();
    private IReadOnlyList<InspectorMediaCell> _cells = Array.Empty<InspectorMediaCell>();
    private ThumbnailDecodeGate? _previewGate;
    private Func<(double MaxHeight, int Strip)>? _limits;
    private Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? _takePreload;
    private int _current;
    private Size _measuredSize;
    private double _stripOffset;
    private bool _paused = true;
    private bool _inViewport = true;

    private int _maximumPreviewPixels = Config.SidebarPreviewMaximumPixelsDefault;
    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }
    internal InspectorVideoPosters? VideoPosters { get; set; }
    internal ReaderInlineVideoController? VideoController { get; set; }

    internal void SetMaximumPreviewPixels(int maximumPixels)
    {
        if (_maximumPreviewPixels == maximumPixels) return;
        _maximumPreviewPixels = maximumPixels;
        foreach (Slot slot in _slots) slot.ResetLargePreview();
    }

    /// <summary>A click on an image: the owner opens the gallery at exactly this image.</summary>
    internal event Action<GalleryEntry>? OpenRequested;
    internal Action<InspectorPreviewAction, GalleryEntry>? MediaAction { get; set; }
    internal Func<GalleryEntry, bool>? CanCopyPostLink { get; set; }
    /// <summary>The current image changed (Left and Right).</summary>
    internal event Action? CurrentChanged;

    internal ThumbnailDecodeGate? PreviewGate => _previewGate;
    internal int SlotCount => _slots.Count;
    internal int ImageCount => _entries.Count;
    internal int CurrentPosition => _entries.Count == 0 ? 0 : _current + 1;
    internal bool FillPane { get; set; }
    internal bool FitInlineWidth { get; set; }
    internal IReadOnlyList<InspectorMediaCell> Cells => _cells;
    /// <summary>The medium selected for keyboard activation.</summary>
    internal GalleryEntry? Current => _entries.Count == 0 ? null : _entries[Math.Clamp(_current, 0, _entries.Count - 1)];

    internal bool TryToggleCurrentVideo()
    {
        return _slots.FirstOrDefault(slot => slot.Index == _current)?.TryToggleVideo() == true;
    }

    internal IEnumerable<Control> MediaTabStops() => _slots.SelectMany(slot => slot.TabStops());

    private void OpenTappedSlot(Slot slot)
    {
        if (!slot.CanInteract()) return;
        GalleryEntry entry = slot.Entry;
        SetCurrent(slot.Index);
        OpenRequested?.Invoke(entry);
    }

    public InspectorPostMediaView()
    {
        AddHandler(TappedEvent, OnImageTapped, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnMediaDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnMediaDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || e.Source is not Visual source || source.FindAncestorOfType<Slot>(includeSelf: true) is not { } slot
            || !slot.IsPictureSource(source)) return;
        e.Handled = true;
        slot.OpenGallery();
    }

    internal void Configure(ThumbnailDecodeGate? previewGate,
        Func<(double MaxHeight, int Strip)> limits, Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? takePreload)
    {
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

    internal void SetInViewport(bool visible)
    {
        if (_inViewport == visible) return;
        _inViewport = visible;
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
            if (next[i].EntryKey != _entries[i].EntryKey || next[i].Asset != _entries[i].Asset
                || next[i].Attachment?.Width != _entries[i].Attachment?.Width
                || next[i].Attachment?.Height != _entries[i].Attachment?.Height) return false;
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
        if (slot.CanOfferVideo) return;
        e.Handled = true;
        OpenTappedSlot(slot);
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
        // The slot keeps the same size before and after decoding. Missing dimensions use the layout's default aspect.
        foreach (Slot slot in _slots)
            aspects.Add(slot.Aspect);
        // The layout counts every image of the post (the "+n" of the last strip tile); the hidden ones need no shape.
        while (aspects.Count < _entries.Count) aspects.Add(null);
        bool IsVideo(int index) => _slots[index].Entry.Kind == SavedMediaKind.Video;
        return FitInlineWidth
            ? InspectorPostMediaLayout.ArrangeInline(aspects, available.Width, maxHeight, strip, IsVideo)
            : InspectorPostMediaLayout.Arrange(aspects, available.Width, maxHeight, strip, IsVideo);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.DownloadsInspectorDockWidthDefault;
        double availableHeight = double.IsFinite(availableSize.Height) ? availableSize.Height : 480;
        _measuredSize = new Size(width, availableHeight);
        MeasureSlots(_measuredSize);
        double height = 0, usedWidth = 0;
        for (int i = 0; i < _cells.Count; i++)
        {
            Rect bounds = SlotBounds(i);
            height = Math.Max(height, bounds.Bottom);
            usedWidth = Math.Max(usedWidth, bounds.Right);
        }
        return new Size(FitInlineWidth ? usedWidth : width, height);
    }

    private void MeasureSlots(Size size)
    {
        _cells = _slots.Count == 0 ? Array.Empty<InspectorMediaCell>() : ComputeCells(size);
        _stripOffset = 0;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (i < _cells.Count) _slots[i].Relayout(_cells[i].Bounds.Size, scale);
            else _slots[i].Relayout(default, scale);
            Size field = i < _cells.Count ? _cells[i].Bounds.Size : default;
            _slots[i].Measure(new Size(field.Width, double.PositiveInfinity));
            if (i < _cells.Count && _cells[i].Bounds.Y == 0)
                _stripOffset = Math.Max(_stripOffset, _slots[i].DesiredSize.Height - field.Height);
        }
    }

    private Rect SlotBounds(int index)
    {
        Rect field = _cells[index].Bounds;
        return new Rect(field.X, field.Y + (field.Y > 0 ? _stripOffset : 0), field.Width, _slots[index].DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (FillPane && finalSize != _measuredSize) MeasureSlots(finalSize);
        for (int i = 0; i < _slots.Count; i++)
            _slots[i].Arrange(i < _cells.Count ? SlotBounds(i) : default);
        return finalSize;
    }

    /// <summary>Owner height changed (the visible list grew or shrank): the large image follows.</summary>
    internal void Relayout() => InvalidateMeasure();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    private sealed class Slot : StackPanel, IDisposable
    {
        private readonly InspectorPostMediaView _owner;
        private readonly bool _decodePreview;
        private readonly Border _field;
        private readonly ContextMenuHost _mediaMenu;
        private readonly SavedMediaIntegrityBadge? _integrity;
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
        private readonly InspectorPostMediaLease<Bitmap> _placeholder = new(bitmap => ReleaseShown(bitmap, MediaTileThumbnails.Release));
        private readonly InspectorPostMediaLease<Bitmap> _preview = new(bitmap => ReleaseShown(bitmap, GalleryImageCache.Shared.Release));
        private readonly ImageBrush? _posterBrush;
        private readonly TextBlock? _videoFacts;
        private readonly Panel? _videoFrame;
        private readonly Panel? _transport;
        private readonly Button? _play;
        private Rect? _videoViewport;
        private PixelSize? _posterTarget;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "LoadPosterAsync disposes the request after the decode has left its gate.")]
        private CancellationTokenSource? _posterPending;
        private CancellationTokenSource? _placeholderPending;
        private CancellationTokenSource? _previewPending;
        private GalleryImageInfo? _previewInfo;
        private GalleryDecodeRequest.Fit? _attemptedFit;
        private bool _attemptedPlaceholder;
        private Size _cellSize;
        private double _scaling = 1;
        private bool _previewRefreshQueued;
        private IDisposable? _posterResize;
        private bool _disposed;

        internal GalleryEntry Entry { get; }
        internal double? Aspect => _previewInfo is { } info ? InspectorPostMediaLayout.Aspect(info.Width, info.Height)
            : InspectorPostMediaLayout.Aspect(Entry.Attachment?.Width, Entry.Attachment?.Height);
        internal ReaderInlineVideoSlot? Video { get; private set; }
        internal bool CanOfferVideo => _play != null && _owner.VideoController is { Options.Enabled: true } && CanPlayVideo();
        /// <summary>The place of the image in its post (the large cell shows another one after Left and Right).</summary>
        internal int Index { get; }

        internal Slot(InspectorPostMediaView owner, GalleryEntry entry, int index, int total, bool decodePreview)
        {
            _owner = owner;
            Entry = entry;
            Index = index;
            _decodePreview = decodePreview && entry.Kind == SavedMediaKind.Image;
            if (entry.IsDifferentSavedVersion)
            {
                _integrity = new("InspectorPostSavedMediaIntegrity") { HorizontalAlignment = HorizontalAlignment.Right };
                Children.Add(_integrity);
            }
            _field = new Border
            {
                Name = "InspectorPostMediaPicture", ClipToBounds = true, Focusable = true, Cursor = PointerCursors.Hand,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
            };
            Children.Add(_field);
            // Flächen statt Linien: the accent bar marks the current image, nothing frames the cell.
            _mark[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Accent");
            _more[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.MediaOverlayScrim");
            _more[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.MediaOverlayBorder");
            _more[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            _more.BorderThickness = new Thickness(1);
            ((TextBlock)_more.Child)[!TextBlock.ForegroundProperty] =
                new DynamicResourceExtension("Workspace.OnMediaOverlayScrim");
            Panel frame = new();
            if (entry.Kind == SavedMediaKind.Video)
            {
                _field[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder");
                _posterBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
                frame.Children.Add(new Border { Background = _posterBrush, IsHitTestVisible = false });
                _videoFacts = new TextBlock
                {
                    Classes = { "workspace-meta", "tnum" }, Text = InspectorVideoPoster.PlaceholderText(entry),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(WorkspaceMetrics.Space4), IsHitTestVisible = false
                };
                frame.Children.Add(_videoFacts);
                if (!entry.Asset.PreviewOnly && owner.VideoController != null)
                {
                    _videoFrame = frame;
                    frame.EffectiveViewportChanged += (_, e) => _videoViewport = e.EffectiveViewport;
                    frame.DetachedFromVisualTree += (_, _) => _videoViewport = null;
                    _transport = new Panel { MinHeight = ReaderInlineVideoSlot.ReservedTransportHeight };
                    Children.Add(_transport);
                    Button play = _play = ReaderInlineVideoSlot.CreateActivator();
                    ReaderInlineVideoSlot.AddPlayMark(frame, play);
                    void RefreshPlayLabel()
                    {
                        string name = Entry.Asset.OriginalFileName ?? Entry.Asset.RequestedFileName;
                        AutomationProperties.SetName(play, Texts.T("reader.video.play", name.Length > 0 ? name : Texts.T("reader.video.unnamed")));
                    }
                    void RefreshPlayHelp()
                    {
                        string hint = ReaderShortcutHelp.PlayHint("downloads");
                        AutomationProperties.SetHelpText(play, hint);
                        ToolTip.SetTip(play, hint);
                    }
                    void OnLanguageChanged(object? sender, EventArgs e)
                    {
                        if (Dispatcher.UIThread.CheckAccess()) RefreshPlayLabel();
                        else Dispatcher.UIThread.Post(RefreshPlayLabel);
                    }
                    play.AttachedToVisualTree += (_, _) =>
                    {
                        Texts.Changed += OnLanguageChanged;
                        ShortcutService.Changed += RefreshPlayHelp;
                        RefreshPlayLabel();
                        RefreshPlayHelp();
                    };
                    play.DetachedFromVisualTree += (_, _) =>
                    {
                        Texts.Changed -= OnLanguageChanged;
                        ShortcutService.Changed -= RefreshPlayHelp;
                    };
                    play.AddHandler(KeyDownEvent, (_, e) =>
                    {
                        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                        e.Handled = true;
                        OpenGallery();
                    }, RoutingStrategies.Tunnel);
                    play.Click += (_, e) =>
                    {
                        e.Handled = true;
                        if (GetVideoForActivation() is { } video)
                            OpenActions.Start(() => video.PlayAsync(muted: false, pointer: true), "reader.video.play");
                    };
                    frame.Children.Add(play);
                }
            }
            else frame.Children.Add(_image);
            frame.Children.Add(_more);
            frame.Children.Add(_mark);
            _field.Child = frame;
            _field.KeyDown += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, _field) || !ItemActivation.IsPrimaryKey(e)) return;
                e.Handled = true;
                OpenGallery();
            };
            _mediaMenu = ContextMenuHost.ForMedia(this, () => InspectorPreviewActions.MediaMenu(Entry, _field, IsCurrent,
                OpenGallery,
                _owner.MediaAction is { } action ? command => action(command, Entry) : null,
                _owner.CanCopyPostLink?.Invoke(Entry) == true),
                resolveOrigin: () => _field, acceptSource: IsPictureSource);
            string label = entry.Kind == SavedMediaKind.Video ? Texts.T("reader.video")
                : Texts.T("detail.postImage", index + 1, total);
            AutomationProperties.SetName(this, label);
            AutomationProperties.SetName(_field, label + " · " + CommandCatalog.Label("gallery.open"));
            AutomationProperties.SetHelpText(this, InspectorPostKeys.ImageHelp(total));
        }

        /// <summary>The bar of the current image (only two equally large images need it: the large cell is obviously the current one).</summary>
        internal void Mark(bool current) => _mark.IsVisible = current;

        internal void Refresh(bool paused)
        {
            if (_disposed) return;
            _integrity?.Describe(!paused && _owner._inViewport && _owner.PreviewAllowed?.Invoke(Entry) != false);
            if (_posterBrush != null)
            {
                if (Video is { } video) video.OfferSavedPreview(_owner.VideoController, Entry, CanPlayVideo, OpenGallery);
                else if (_play != null) _play.IsVisible = CanOfferVideo;
                RefreshPoster();
                return;
            }
            if (!_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false)
            {
                ReleasePicture();
                return;
            }
            if (paused)
            {
                CancelPlaceholder();
                CancelPreview();
                _attemptedFit = null;
                _attemptedPlaceholder = false;
                return;
            }
            if (!_attemptedPlaceholder && _placeholder.Value == null && _preview.Value == null && _placeholderPending == null
                && _owner._previewGate is { } previewGate)
            {
                _attemptedPlaceholder = true;
                _placeholderPending = new CancellationTokenSource();
                CancellationToken token = _placeholderPending.Token;
                OpenActions.Start(() => LoadPlaceholderAsync(previewGate, token), "inspector.post-media-placeholder");
            }
            RefreshPreview();
        }

        internal void Relayout(Size size, double scaling)
        {
            if (_cellSize == size && _scaling == scaling) return;
            _cellSize = size;
            _scaling = scaling;
            Width = size.Width;
            _field.Height = size.Height;
            ApplyImageSize();
            if (_previewRefreshQueued || (!_decodePreview && _posterBrush == null)) return;
            _previewRefreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _previewRefreshQueued = false;
                if (!_disposed)
                {
                    if (_posterBrush != null) RefreshPoster();
                    else RefreshPreview();
                }
            }, DispatcherPriority.Loaded);
        }

        private bool CanPlayVideo() => !_disposed && !_owner._paused && _owner._inViewport && _owner.PreviewAllowed?.Invoke(Entry) != false;

        private bool IsCurrent() => !_disposed && !_owner._paused && this.IsAttachedToVisualTree() && IsEffectivelyVisible;

        internal bool CanInteract() => IsCurrent() && _owner.PreviewAllowed?.Invoke(Entry) != false;

        internal IEnumerable<Control> TabStops()
        {
            if (!CanInteract()) yield break;
            yield return _field;
            if (Video is not { IsLive: true } video) yield break;
            foreach (Control control in video.Below.GetVisualDescendants().OfType<Control>())
                if ((control is Button or Slider) && control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable)
                    yield return control;
        }

        internal bool IsPictureSource(object? source) =>
            source is Visual visual && (ReferenceEquals(visual, _field) || _field.IsVisualAncestorOf(visual));

        internal void OpenGallery()
        {
            if (CanInteract()) _owner.OpenRequested?.Invoke(Entry);
        }

        internal bool TryToggleVideo()
        {
            if (GetVideoForActivation() is not { } video) return false;
            OpenActions.Start(video.ToggleAsync, "reader.video.toggle");
            return true;
        }

        private ReaderInlineVideoSlot? GetVideoForActivation()
        {
            if (!CanOfferVideo) return null;
            if (Video != null) return Video;
            if (_videoFrame is not { } frame || _transport is not { } transport) return null;
            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.VideoSlot);
            frame.Children.Remove(_play!);
            Video = new ReaderInlineVideoSlot(frame, activatorWhenIdle: true, trackViewport: true, showPlayMark: true,
                initialViewport: _videoViewport)
            {
                ShortcutContext = "downloads",
                PointerPlayFocus = () => this.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer)
            };
            transport.Children.Add(Video.Below);
            Video.OfferSavedPreview(_owner.VideoController, Entry, CanPlayVideo, OpenGallery);
            return Video;
        }

        private void RefreshPoster(bool resized = false)
        {
            if (_owner._paused || !_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false
                || _owner.VideoPosters is not { } posters || _cellSize.Width <= 0 || _cellSize.Height <= 0)
            {
                ClearPoster();
                return;
            }
            PixelSize target = InspectorVideoPosters.Target(_cellSize, _scaling);
            _posterResize?.Dispose();
            _posterResize = null;
            if (_posterTarget is { } current)
            {
                if (current.Width >= target.Width && current.Height >= target.Height) return;
                if (!resized)
                {
                    _posterResize = DispatcherTimer.RunOnce(() => RefreshPoster(resized: true),
                        TimeSpan.FromMilliseconds(InspectorVideoPosters.ResizeDelayMilliseconds));
                    return;
                }
            }
            _posterPending?.Cancel();
            _posterTarget = target;
            CancellationTokenSource request = _posterPending = new();
            OpenActions.Start(() => LoadPosterAsync(posters, target, request), "inspector.post-video-poster");
        }

        private async Task LoadPosterAsync(InspectorVideoPosters posters, PixelSize target, CancellationTokenSource request)
        {
            CancellationToken token = request.Token;
            try
            {
                InspectorVideoPoster poster = await posters.LoadAsync(Entry, target, ThumbnailDecodePriority.Image, token);
                if (token.IsCancellationRequested || _disposed || !_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false)
                {
                    if (poster.Bitmap is { } dropped) InspectorVideoPosters.Release(dropped);
                    return;
                }
                Bitmap? bitmap = poster.Bitmap;
                using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailPresent);
                Bitmap? previous = _posterBrush!.Source as Bitmap;
                if (bitmap != null && !TryShow(bitmap))
                {
                    InspectorVideoPosters.Release(bitmap);
                    return;
                }
                _posterBrush.Source = bitmap;
                if (previous != null) ReleaseShown(previous, InspectorVideoPosters.Release);
                _videoFacts!.Opacity = bitmap == null ? 1 : 0;
                if (poster.Duration is { } duration && bitmap == null)
                    _videoFacts.Text = InspectorVideoPoster.PlaceholderText(Entry, duration);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a Downloads post video poster ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (ReferenceEquals(_posterPending, request)) _posterPending = null;
                request.Dispose();
            }
        }

        private void ClearPoster()
        {
            _posterResize?.Dispose();
            _posterResize = null;
            _posterPending?.Cancel();
            _posterPending = null;
            _posterTarget = null;
            if (_posterBrush?.Source is Bitmap previous)
            {
                _posterBrush.Source = null;
                ReleaseShown(previous, InspectorVideoPosters.Release);
                _videoFacts!.Opacity = 1;
            }
        }

        internal void ResetLargePreview()
        {
            CancelPreview();
            _attemptedFit = null;
            _image.Source = _placeholder.Value;
            _previewInfo = null;
            _preview.Clear();
            RefreshPreview();
        }

        private void RefreshPreview()
        {
            if (!_decodePreview || _disposed || _owner._paused || !_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false || _owner._previewGate is not { } gate
                || _cellSize.Width <= 0 || _cellSize.Height <= 0 || _previewPending != null) return;
            if (_preview.Value is { } shown && _previewInfo is { } info
                && InspectorPostMedia.Covers(shown.PixelSize, info, _cellSize, _scaling))
            {
                ApplyImageSize();
                return;
            }
            GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(_cellSize, _scaling);
            if (_attemptedFit == fit) return;
            _attemptedFit = fit;
            if (_owner._takePreload?.Invoke(Entry, _cellSize, _scaling) is { } preloaded)
            {
                AcceptPreview(preloaded.Bitmap, preloaded.Info);
                return;
            }
            _previewPending = new CancellationTokenSource();
            CancellationToken token = _previewPending.Token;
            OpenActions.Start(() => LoadPreviewAsync(gate, fit, token), "inspector.post-media");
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
                if (token.IsCancellationRequested || _disposed || !_owner._inViewport || _preview.Value != null
                    || _owner.PreviewAllowed?.Invoke(Entry) == false || !TryShow(bitmap))
                {
                    MediaTileThumbnails.Release(bitmap);
                    return;
                }
                _image.Source = null;
                _placeholder.Set(bitmap);
                _image.Source = bitmap;
                ApplyImageSize();
                handled = true;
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

        private async Task LoadPreviewAsync(ThumbnailDecodeGate gate, GalleryDecodeRequest.Fit fit, CancellationToken token)
        {
            CancellationTokenSource? request = _previewPending;
            bool decoded = false;
            try
            {
                int maximumPixels = _owner._maximumPreviewPixels;
                (Bitmap bitmap, GalleryImageInfo info) = await gate.RunAsync(ThumbnailDecodePriority.Image,
                    () => Task.Run(() => GalleryImageDecoder.DecodePreviewAsync(Entry, fit, maximumPixels,
                        static () => { }, token), token), token);
                if (token.IsCancellationRequested || _disposed || !_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false)
                {
                    GalleryImageCache.Shared.Release(bitmap);
                    return;
                }
                decoded = AcceptPreview(bitmap, info);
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
                    if (decoded || fit != InspectorPostMedia.Request(_cellSize, _scaling)) Refresh(_owner._paused);
                }
            }
        }

        private bool AcceptPreview(Bitmap bitmap, GalleryImageInfo info)
        {
            if (ReferenceEquals(_preview.Value, bitmap) || !TryShow(bitmap))
            {
                GalleryImageCache.Shared.Release(bitmap);
                return false;
            }
            _image.Source = null;
            double? previousAspect = Aspect;
            _previewInfo = info;
            if (_owner.FitInlineWidth && Aspect != previousAspect) _owner.Relayout();
            _preview.Set(bitmap);
            _placeholder.Clear();
            _image.Source = bitmap;
            ApplyImageSize();
            return true;
        }

        private static bool TryShow(Bitmap bitmap) => PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.InspectorInline,
            direct: PreviewPixelBudget.IsDirect(bitmap));

        private static void ReleaseShown(Bitmap bitmap, Action<Bitmap> release)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.InspectorInline);
            release(bitmap);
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
            Size shown = _owner.FitInlineWidth
                ? InspectorPostMediaLayout.FitVideo(new Rect(_cellSize), InspectorPostMediaLayout.Aspect(bitmap.PixelSize.Width, bitmap.PixelSize.Height)).Size
                : InspectorPostMedia.DisplaySize(bitmap.PixelSize, _cellSize, _scaling);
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
            _mediaMenu.Dispose();
            Video?.WithdrawPreview();
            ClearPoster();
            ReleasePicture();
        }

        private void ReleasePicture()
        {
            CancelPlaceholder();
            CancelPreview();
            _image.Source = null;
            _preview.Clear();
            _placeholder.Clear();
            _previewInfo = null;
            _attemptedFit = null;
            _attemptedPlaceholder = false;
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
