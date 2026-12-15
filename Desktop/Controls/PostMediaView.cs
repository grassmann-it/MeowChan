using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// Reusable view for a post's media across Downloads Mini-Reader/Detail-Dock, Archive/Media Reader contexts, and Gallery post context.
/// Shows one large medium across the post width (with full image preview, animated GIF, and inline video playback) and, from two media up,
/// a horizontal scrollable virtualized filmstrip of all media in the post (including the first) beneath it.
/// Selecting a filmstrip thumbnail swaps it into the large field, stops/pauses any previous video or GIF, moves the selection marker,
/// and starts video/GIF playback directly when <see cref="AutoplayOnSwap"/> is enabled. Filmstrip thumbnails show only preview + play badge,
/// never inline player controls.
/// </summary>
public sealed class PostMediaView : Panel
{
    public const double FilmstripHeightDefault = InspectorPostMediaLayout.FilmstripHeightDefault;
    public const double FilmstripHeightMinimum = InspectorPostMediaLayout.FilmstripHeightMinimum;
    public const double FilmstripHeightMaximum = InspectorPostMediaLayout.FilmstripHeightMaximum;

    private readonly PostMediaFilmstrip _filmstrip = new() { Name = "PostMediaFilmstrip", IsVisible = false };
    private readonly ContextMenuTarget _filmstripMenuTarget;
    private readonly Dictionary<int, CancellationTokenSource> _stripLoads = new();
    private readonly List<LargeSlot> _largeSlots = new(1);
    private MediaStageBar? _stageBar;
    private IReadOnlyList<GalleryEntry> _entries = Array.Empty<GalleryEntry>();
    private IReadOnlyList<InspectorMediaCell> _cells = Array.Empty<InspectorMediaCell>();
    private ThumbnailDecodeGate? _previewGate;
    private Func<(double MaxHeight, int Strip)>? _limits;
    private Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? _takePreload;
    private int _selectedIndex;
    private bool _autoplayOnSwap = true;
    private bool _showLargeField = true;
    private Size _measuredSize;
    private bool _paused = true;
    private bool _inViewport = true;
    private int _maximumPreviewPixels = Config.SidebarPreviewMaximumPixelsDefault;
    private PreviewOwner _pixelOwner = PreviewOwner.InspectorInline;

    private LargeSlot? Large => _largeSlots.Count > 0 ? _largeSlots[0] : null;

    public PostMediaView()
    {
        _filmstripMenuTarget = new ContextMenuTarget(_filmstrip);
        ContextMenuHost.InstallForMedia(_filmstrip, BuildFilmstripContextMenu);
        _filmstrip.ItemSelected += (_, index) => Select(index, autoplay: AutoplayOnSwap, fromPointer: true);
        _filmstrip.CurrentActivated += (_, index) => OnFilmstripCurrentActivated(index);
        _filmstrip.ItemDoubleClicked += (_, index) => OpenEntryAt(index);
        _filmstrip.ViewportWindowChanged += (_, _) => RefreshFilmstripThumbnails();
        _filmstrip.CanRevealLocalPicture = (index, identity) => !_paused && _inViewport && (uint)index < (uint)_entries.Count
            && LocalPreviewIdentity.FromEntry(_entries[index]) == identity && PreviewAllowed?.Invoke(_entries[index]) != false;
        AddHandler(TappedEvent, OnLargeFieldTapped, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnMediaDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        AttachedToVisualTree += (_, _) => { Texts.Changed += OnLanguageChanged; LocalizeFilmstrip(); };
        DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
        LocalizeFilmstrip();
    }

    // ---- public contract ----

    /// <summary>Media entries belonging to this post (in post order).</summary>
    public IReadOnlyList<GalleryEntry> Items
    {
        get => _entries;
        set => SetEntries(value);
    }

    /// <summary>Zero-based index of the currently selected medium (shown large and marked in the filmstrip).</summary>
    public int SelectedIndex
    {
        get => _entries.Count == 0 ? 0 : _selectedIndex;
        set => Select(value, autoplay: false, fromPointer: false);
    }

    /// <summary>Whether swapping to another medium from the filmstrip immediately starts video/GIF playback in the large field.</summary>
    public bool AutoplayOnSwap
    {
        get => _autoplayOnSwap;
        set => _autoplayOnSwap = value;
    }

    /// <summary>Height of the horizontal filmstrip thumbnails in DIPs (clamped to [<see cref="FilmstripHeightMinimum"/>, <see cref="FilmstripHeightMaximum"/>]).</summary>
    public double FilmstripHeight
    {
        get => _filmstrip.TileHeight;
        set
        {
            double clamped = InspectorPostMediaLayout.ClampFilmstripHeight(value);
            if (_filmstrip.TileHeight == clamped) return;
            _filmstrip.TileHeight = clamped;
            InvalidateMeasure();
        }
    }

    /// <summary>Raised when the user requests opening a medium in the gallery.</summary>
    public event Action<GalleryEntry>? OpenGalleryRequested;

    /// <summary>Raised when the user requests opening the post/medium in the reader.</summary>
    public event Action<GalleryEntry>? OpenReaderRequested;

    /// <summary>Raised when <see cref="SelectedIndex"/> changes.</summary>
    public event Action<int>? SelectedIndexChanged;

    /// <summary>Selects the medium at <paramref name="index"/>, optionally triggering autoplay on swap.</summary>
    public void SelectIndex(int index, bool? autoplay = null) =>
        Select(index, autoplay: autoplay ?? AutoplayOnSwap, fromPointer: false);

    // ---- internal host wiring & diagnostics ----

    internal event Action<GalleryEntry>? OpenRequested;
    internal event Action? CurrentChanged;

    internal Action<MediaStageBar, GalleryEntry?, Func<bool>>? PresentStageDecisions { get; set; }
    internal Func<GalleryEntry, Control, Func<bool>, Task>? OpenStageTagsAsync { get; set; }

    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }
    internal InspectorVideoPosters? VideoPosters { get; set; }
    internal ReaderInlineVideoController? VideoController { get; set; }
    internal Action<InspectorPreviewAction, GalleryEntry>? MediaAction { get; set; }
    internal Func<GalleryEntry, bool>? CanCopyPostLink { get; set; }
    internal Func<GalleryEntry, Control, Func<bool>, Action, Action?, ContextMenu?>? MediaMenuFactory { get; set; }
    internal Func<GalleryEntry, Control, Func<bool>, ContextMenu?>? ContextMenuFactory { get; set; }
    internal string? PosterCacheDirectory { get; set; }
    internal string ShortcutContext { get; set; } = "downloads";

    internal PreviewOwner PixelOwner
    {
        get => _pixelOwner;
        set { _pixelOwner = value; _filmstrip.PixelOwner = value; }
    }

    internal bool ShowLargeField
    {
        get => _showLargeField;
        set
        {
            if (_showLargeField == value) return;
            _showLargeField = value;
            Rebuild();
        }
    }

    internal bool FillPane { get; set; }
    internal bool FitInlineWidth { get; set; }
    internal double InlinePictureMaximum { get; set; } = double.PositiveInfinity;
    internal double InlineRowWidth { get; set; } = double.PositiveInfinity;
    internal ThumbnailDecodeGate? PreviewGate => _previewGate;
    internal PostMediaFilmstrip Filmstrip => _filmstrip;
    internal bool IsFilmstripVisible => _filmstrip.IsVisible;
    internal int SlotCount => (_largeSlots.Count > 0 ? 1 : 0) + (_filmstrip.IsVisible ? _filmstrip.Count : 0);
    internal int ImageCount => _entries.Count;
    internal int CurrentPosition => _entries.Count == 0 ? 0 : _selectedIndex + 1;
    internal IReadOnlyList<InspectorMediaCell> Cells => _cells;
    internal GalleryEntry? Current => _entries.Count == 0 ? null : _entries[Math.Clamp(_selectedIndex, 0, _entries.Count - 1)];
    internal ReaderInlineVideoSlot? ActiveVideoSlot => Large?.Video;
    internal bool IsGifActive => Large?.IsGifActive == true;
    internal double InlineChromeHeight => (Large?.TransportHeight ?? 0)
        + (_stageBar?.Parent == this ? MediaStageBar.Height40 : _filmstrip.IsVisible ? InspectorPostMediaLayout.Gap + _filmstrip.BandHeight : 0);

    internal void UseStageBar()
    {
        if (_stageBar != null) return;
        MediaStageBar bar = _stageBar = new("RecentPostStageBar")
        {
            Step = delta => Select(_selectedIndex + delta, autoplay: false, fromPointer: false)
        };
        bar.BindPositionJump(this, number => Select(number - 1, autoplay: false, fromPointer: false));
        bar.Attach(MediaStageSlot.More, MediaStageBar.MoreButton("RecentPostStageMore", anchor =>
        {
            if (Current is not { } entry || _paused || !_inViewport || PreviewAllowed?.Invoke(entry) == false) return null;
            bool CurrentEntry() => !_paused && _inViewport && ReferenceEquals(Current, entry) && PreviewAllowed?.Invoke(entry) != false;
            ContextMenu? menu = BuildContextMenu(entry, anchor, CurrentEntry, () => { if (CurrentEntry()) OpenEntryAt(_selectedIndex); });
            return menu == null ? null : bar.PrependOverflow(menu, CurrentEntry);
        }));
        bar.Attach(MediaStageSlot.Enlarge, MediaStageBar.Action("RecentPostStageEnlarge", "maximize-2", "gallery.open",
            () => OpenEntryAt(_selectedIndex)));
        if (PresentStageDecisions != null)
        {
            ArchiveFavoriteButton favorite = new() { Name = "RecentPostStageFavorite", KeyContext = ShortcutContext };
            AutomationProperties.SetAutomationId(favorite, favorite.Name);
            bar.Attach(MediaStageSlot.Favorite, favorite);
            bar.EnableRating();
        }
        if (OpenStageTagsAsync != null)
        {
            Button? tags = null;
            tags = MediaStageBar.Action("RecentPostStageTags", "tag", "media.rating.edit", () =>
            {
                if (Large is not { } slot || OpenStageTagsAsync is not { } open || tags == null) return;
                bool CurrentEntry() => ReferenceEquals(Large, slot) && slot.CanEditStageMedium;
                if (!CurrentEntry()) return;
                Control anchor = bar.ActionAnchor(MediaStageSlot.Rate, tags);
                OpenActions.Start(() => open(slot.Entry, anchor, CurrentEntry), "media.rating.edit");
            });
            bar.Attach(MediaStageSlot.Rate, tags);
        }
    }

    private void RefreshStageDecisions()
    {
        if (_stageBar?.Parent != this) return;
        LargeSlot? slot = Large;
        bool CurrentEntry() => slot != null && ReferenceEquals(Large, slot) && slot.CanEditStageMedium;
        PresentStageDecisions?.Invoke(_stageBar, slot?.Entry, CurrentEntry);
        if (_stageBar.RateAndTag is { } tags)
        {
            MediaStageBar.LabelTags(tags, "media");
            tags.IsEnabled = CurrentEntry();
        }
    }

    internal double InlineColumnWidth(double limit, double height)
    {
        double aspect = InspectorPostMediaLayout.InlineAspect(Large?.Aspect, Current?.Kind == SavedMediaKind.Video);
        double controlsWidth = _stageBar?.Parent == this ? _stageBar.DesiredStageWidth
            : _filmstrip.IsVisible ? 2 * InspectorPostMediaLayout.FilmstripTilePitch(_filmstrip.TileHeight) : 0;
        return Math.Min(limit, Math.Max(controlsWidth, Math.Max(0, height - InlineChromeHeight) * aspect));
    }

    internal void SetMaximumPreviewPixels(int maximumPixels)
    {
        if (_maximumPreviewPixels == maximumPixels) return;
        _maximumPreviewPixels = maximumPixels;
        Large?.ResetLargePreview();
    }

    internal bool TryToggleCurrentVideo() => Large?.TryToggleVideo() == true;

    internal IEnumerable<Control> MediaTabStops()
    {
        if (Large is { } large)
        {
            foreach (Control stop in large.TabStops()) yield return stop;
        }
        if (_filmstrip.IsVisible && _filmstrip.FocusTarget is { } stripStop && stripStop.IsEffectivelyVisible)
            yield return stripStop;
        if (_stageBar?.Parent == this)
            foreach (Control control in _stageBar.VisibleControls())
                if (control.Focusable && control.IsTabStop && control.IsEffectivelyVisible && control.IsEffectivelyEnabled) yield return control;
    }

    internal void Configure(ThumbnailDecodeGate? previewGate,
        Func<(double MaxHeight, int Strip)>? limits, Func<GalleryEntry, Size, double, InspectorPostMediaPreload?>? takePreload)
    {
        _previewGate = previewGate;
        _limits = limits;
        _takePreload = takePreload;
        Large?.Refresh(_paused);
        RefreshFilmstripThumbnails();
    }

    /// <summary>
    /// Shows <paramref name="entries"/> (null: none). A paused view only parks its visuals (e.g., while the gallery covers the panel)
    /// and preserves the current selection. A collapsed or detached host calls <see cref="Release"/> to drop everything.
    /// </summary>
    internal void SetEntries(IReadOnlyList<GalleryEntry>? entries)
    {
        entries ??= Array.Empty<GalleryEntry>();
        if (SameEntries(entries))
        {
            bool hasVisual = _largeSlots.Count > 0 || _filmstrip.IsVisible;
            if (!hasVisual && entries.Count > 0) Rebuild();
            return;
        }
        if (_paused && entries.Count == 0)
        {
            ClearVisuals();
            return;
        }
        _entries = entries;
        _selectedIndex = 0;
        Rebuild();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        Large?.Refresh(_paused);
        RefreshFilmstripThumbnails();
    }

    internal void SetInViewport(bool visible)
    {
        if (_inViewport == visible) return;
        _inViewport = visible;
        Large?.Refresh(_paused);
        RefreshFilmstripThumbnails();
    }

    /// <summary>Releases every bitmap lease, cancels pending decodes, stops playback, and clears entries.</summary>
    internal void Release()
    {
        _entries = Array.Empty<GalleryEntry>();
        _selectedIndex = 0;
        ClearVisuals();
    }

    /// <summary>Steps to the previous or next medium of the post (wrapping around ends for keyboard navigation on post rows).</summary>
    internal bool Step(int delta)
    {
        if (_entries.Count < 2 || delta == 0) return false;
        int next = ((_selectedIndex + Math.Sign(delta)) % _entries.Count + _entries.Count) % _entries.Count;
        if (next == _selectedIndex) return false;
        Select(next, autoplay: AutoplayOnSwap, fromPointer: false);
        return true;
    }

    /// <summary>Returns the canonical display order for a post's filmstrip (all indices in post order).</summary>
    internal static int[] FilmstripOrder(int count)
    {
        int length = Math.Max(0, count);
        int[] order = new int[length];
        for (int i = 0; i < length; i++) order[i] = i;
        return order;
    }

    /// <summary>Owner height changed (the visible list grew or shrank): remeasure the large medium.</summary>
    internal void Relayout() => InvalidateMeasure();

    internal void RefreshStripLimit() => RefreshFilmstripThumbnails();

    // ---- selection & swap ----

    private void Select(int index, bool autoplay, bool fromPointer)
    {
        if (_entries.Count == 0) return;
        int next = Math.Clamp(index, 0, _entries.Count - 1);
        if (next == _selectedIndex)
        {
            if (autoplay) StartCurrentMediaPlayback(fromPointer);
            return;
        }
        _selectedIndex = next;
        if (_showLargeField) SwapLargeSlot(autoplay, fromPointer);
        if (_filmstrip.IsVisible) _filmstrip.SetCurrent(_selectedIndex);
        PresentStagePosition();
        InvalidateMeasure();
        SelectedIndexChanged?.Invoke(_selectedIndex);
        CurrentChanged?.Invoke();
    }

    private void SwapLargeSlot(bool autoplay, bool fromPointer)
    {
        foreach (LargeSlot previous in _largeSlots)
        {
            // Stop/retire the previous video or GIF before mounting the newly chosen medium.
            Children.Remove(previous);
            previous.Dispose();
        }
        _largeSlots.Clear();
        if (_entries.Count == 0) return;
        GalleryEntry entry = _entries[_selectedIndex];
        LargeSlot slot = new(this, entry, _selectedIndex, _entries.Count, allowGifAutoplay: autoplay);
        _largeSlots.Add(slot);
        Children.Insert(0, slot);
        slot.Refresh(_paused);
        if (autoplay)
            Dispatcher.UIThread.Post(() =>
            {
                // The video frame needs an arranged size and an effective viewport before it can admit playback.
                if (ReferenceEquals(Large, slot)) StartCurrentMediaPlayback(fromPointer);
            }, DispatcherPriority.Loaded);
    }

    private void StartCurrentMediaPlayback(bool fromPointer)
    {
        if (Large is not { } large || _paused || !_inViewport) return;
        if (large.Entry.Kind == SavedMediaKind.Video) large.StartVideoPlayback(fromPointer);
    }

    private void OnFilmstripCurrentActivated(int index)
    {
        if (index < 0 || index >= _entries.Count) return;
        if (_showLargeField && Large is { Entry.Kind: SavedMediaKind.Video } videoSlot && videoSlot.CanOfferVideo)
        {
            videoSlot.TryToggleVideo();
            return;
        }
        OpenEntryAt(index);
    }

    private void OpenEntryAt(int index)
    {
        if (index < 0 || index >= _entries.Count || _paused) return;
        GalleryEntry entry = _entries[index];
        if (PreviewAllowed?.Invoke(entry) == false) return;
        NotifyOpenGallery(entry);
    }

    private void NotifyOpenGallery(GalleryEntry entry)
    {
        OpenGalleryRequested?.Invoke(entry);
        OpenRequested?.Invoke(entry);
    }

    private ContextMenu? BuildContextMenu(GalleryEntry entry, Control origin, Func<bool> isCurrent, Action openGallery)
    {
        if (ContextMenuFactory is { } factory) return factory(entry, origin, isCurrent);
        Action<InspectorPreviewAction>? actionHandler = MediaAction != null || OpenReaderRequested != null
            ? action =>
            {
                if (MediaAction is { } handler) handler(action, entry);
                else if (action == InspectorPreviewAction.Reader) OpenReaderRequested?.Invoke(entry);
            }
            : null;
        return MediaMenuFactory?.Invoke(entry, origin, isCurrent, openGallery,
                actionHandler == null ? null : () => actionHandler(InspectorPreviewAction.Reader))
            ?? InspectorPreviewActions.MediaMenu(entry, origin, isCurrent, openGallery, actionHandler,
            CanCopyPostLink?.Invoke(entry) == true);
    }

    private ContextMenu? BuildFilmstripContextMenu()
    {
        if (!_filmstrip.IsVisible || _paused) return null;
        ListBoxItem? item = _filmstripMenuTarget.Find<ListBoxItem>() ?? _filmstrip.SelectedItem as ListBoxItem;
        int index = _filmstrip.IndexOfItem(item);
        if (item == null || index < 0 || index >= _entries.Count) return null;
        GalleryEntry entry = _entries[index];
        if (PreviewAllowed?.Invoke(entry) == false) return null;
        bool Current() => !_paused && _inViewport && item.IsAttachedToVisualTree()
            && index < _entries.Count && ReferenceEquals(_entries[index], entry);
        return BuildContextMenu(entry, item, Current, () => { if (Current()) NotifyOpenGallery(entry); });
    }

    // ---- pointer handlers ----

    private void OnLargeFieldTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || Large is not { } large || e.Source is not Visual source || !large.IsPictureSource(source)) return;
        if (large.CanOfferVideo) return;
        e.Handled = true;
        large.OpenGallery();
    }

    private void OnMediaDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || Large is not { } large || e.Source is not Visual source || !large.IsPictureSource(source)) return;
        e.Handled = true;
        large.OpenGallery();
    }

    // ---- visual tree & rebuild ----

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

    private void ClearVisuals()
    {
        CancelFilmstripLoads();
        _filmstrip.ContextMenu?.Close();
        _filmstrip.Clear();
        _filmstrip.IsVisible = false;
        foreach (LargeSlot slot in _largeSlots) slot.Dispose();
        _largeSlots.Clear();
        Children.Clear();
        _cells = Array.Empty<InspectorMediaCell>();
        IsVisible = false;
        InvalidateMeasure();
    }

    private void Rebuild()
    {
        ClearVisuals();
        if (_entries.Count == 0 || (!_showLargeField && _entries.Count < 2)) return;
        _selectedIndex = Math.Clamp(_selectedIndex, 0, _entries.Count - 1);
        if (_showLargeField)
        {
            LargeSlot slot = new(this, _entries[_selectedIndex], _selectedIndex, _entries.Count, allowGifAutoplay: true);
            _largeSlots.Add(slot);
            Children.Add(slot);
            slot.Refresh(_paused);
        }
        if (_stageBar != null && _showLargeField)
        {
            Children.Add(_stageBar);
            PresentStagePosition();
        }
        else if (_entries.Count >= 2)
        {
            _filmstrip.IsVisible = true;
            _filmstrip.Show(_entries.Count, _selectedIndex, EntryFileName, samePost: false,
                tagOf: index => _entries[index].EntryKey,
                isVideoOf: index => _entries[index].Kind == SavedMediaKind.Video);
            Children.Add(_filmstrip);
            LocalizeFilmstrip();
            RefreshFilmstripThumbnails();
        }
        IsVisible = true;
        InvalidateMeasure();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) LocalizeMediaControls();
        else Dispatcher.UIThread.Post(LocalizeMediaControls);
    }

    private void LocalizeMediaControls()
    {
        LocalizeFilmstrip();
        PresentStagePosition();
    }

    private void PresentStagePosition()
    {
        if (_stageBar?.Parent != this) return;
        bool exposed = Large?.IsLocalPreviewExposed != false && Current is { } entry && !_paused && _inViewport
            && PreviewAllowed?.Invoke(entry) != false;
        _stageBar.SetPosition(exposed ? CurrentPosition : 0, exposed ? ImageCount : 0, null, exposed ? Current : null);
        RefreshStageDecisions();
    }

    private void LocalizeFilmstrip()
    {
        string stripLabel = Texts.T("postMedia.filmstrip");
        AutomationProperties.SetName(_filmstrip, stripLabel);
        ToolTip.SetTip(_filmstrip, stripLabel);
        if (_entries.Count >= 2 && _filmstrip.IsVisible)
            _filmstrip.RefreshLabels(EntryFileName);
    }

    private string EntryFileName(int index) =>
        index >= 0 && index < _entries.Count
            ? _entries[index].Asset.OriginalFileName ?? _entries[index].Asset.RequestedFileName
            : string.Empty;

    // ---- virtualized filmstrip thumbnail loading ----

    private void CancelFilmstripLoads()
    {
        foreach (CancellationTokenSource request in _stripLoads.Values)
            try { request.Cancel(); } catch (ObjectDisposedException) { }
        _stripLoads.Clear();
    }

    private void RefreshFilmstripThumbnails()
    {
        if (!_filmstrip.IsVisible || _entries.Count < 2 || _paused || !_inViewport)
        {
            CancelFilmstripLoads();
            _filmstrip.ReleasePictures();
            return;
        }
        _filmstrip.TrimOffscreenPictures();
        // Cancel in-flight decodes for thumbnails that have scrolled out of the visible viewport window.
        List<int>? stale = null;
        foreach (int active in _stripLoads.Keys)
        {
            if (_filmstrip.IsInVisibleWindow(active)) continue;
            stale ??= new();
            stale.Add(active);
        }
        if (stale != null)
        {
            foreach (int index in stale)
            {
                if (!_stripLoads.TryGetValue(index, out CancellationTokenSource? cancelled)) continue;
                _stripLoads.Remove(index);
                // The in-flight decode owns and disposes its source.
                try { cancelled.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
        IReadOnlyList<int> visible = _filmstrip.VisibleIndexes;
        if (visible.Count == 0) return;
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        PixelSize target = InspectorVideoPosters.Target(new Size(_filmstrip.TileWidth, _filmstrip.TileHeight), scaling);
        foreach (int index in visible)
        {
            if (index < 0 || index >= _entries.Count || _filmstrip.HasPicture(index) || _stripLoads.ContainsKey(index))
                continue;
            GalleryEntry entry = _entries[index];
            if (PreviewAllowed?.Invoke(entry) == false) continue;
            OpenActions.Start(() => LoadFilmstripThumbnailAsync(index, entry, target), "post-media.filmstrip-thumbnail");
        }
    }

    private async Task LoadFilmstripThumbnailAsync(int index, GalleryEntry entry, PixelSize target)
    {
        using CancellationTokenSource request = new();
        _stripLoads[index] = request;
        CancellationToken token = request.Token;
        bool video = entry.Kind == SavedMediaKind.Video;
        Action<Bitmap> release = video ? InspectorVideoPosters.Release : MediaTileThumbnails.Release;
        try
        {
            Bitmap? bitmap = null;
            if (video)
            {
                if (VideoPosters is { } posters)
                    bitmap = (await posters.LoadAsync(entry, target, ThumbnailDecodePriority.Poster, token)).Bitmap;
            }
            else
            {
                bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(entry.Manifest, entry.Asset),
                    PosterCacheDirectory, token, _previewGate), token);
            }
            if (bitmap == null) return;
            if (token.IsCancellationRequested || _paused || !_inViewport || !_filmstrip.IsVisible
                || index >= _entries.Count || !ReferenceEquals(_entries[index], entry)
                || PreviewAllowed?.Invoke(entry) == false || !_filmstrip.IsInVisibleWindow(index))
            {
                release(bitmap);
                return;
            }
            _filmstrip.SetPicture(index, bitmap, release, ShortcutContext == "gallery" ? null : LocalPreviewIdentity.FromEntry(entry));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Serilog.Log.Debug("Could not load a post filmstrip thumbnail ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (_stripLoads.TryGetValue(index, out CancellationTokenSource? active) && ReferenceEquals(active, request))
                _stripLoads.Remove(index);
        }
    }

    // ---- layout ----

    private IReadOnlyList<InspectorMediaCell> ComputeCells(Size available)
    {
        if (!_showLargeField || Large is not { } large || _entries.Count == 0) return Array.Empty<InspectorMediaCell>();
        (double maxHeight, int strip) = _limits?.Invoke() ?? (480, Config.InspectorMediaStripDefault);
        if (FillPane) return InspectorPostMediaLayout.ArrangeInPane(_entries.Count, available, strip, _filmstrip.TileHeight);
        if (_stageBar != null) strip = 0;
        if (FitInlineWidth && double.IsFinite(available.Height))
            maxHeight = Math.Min(maxHeight, Math.Max(0, available.Height - InlineChromeHeight));
        double?[] aspects = new double?[_entries.Count];
        aspects[0] = large.Aspect;
        for (int i = 1; i < _entries.Count; i++)
            aspects[i] = InspectorPostMediaLayout.Aspect(_entries[i].Attachment?.Width, _entries[i].Attachment?.Height);
        bool IsVideo(int index) => index == 0 ? large.Entry.Kind == SavedMediaKind.Video : _entries[index].Kind == SavedMediaKind.Video;
        if (!FitInlineWidth)
            return InspectorPostMediaLayout.Arrange(aspects, available.Width, maxHeight, strip, IsVideo, _filmstrip.TileHeight);
        double width = InspectorPostMediaLayout.InlineAspect(large.Aspect, IsVideo(0)) > 1
            ? Math.Min(available.Width, InspectorPostMediaLayout.PostLandscapeWidth(InlineRowWidth)) : available.Width;
        return InspectorPostMediaLayout.ArrangeInline(aspects, Math.Min(width, InlinePictureMaximum),
            Math.Min(maxHeight, InlinePictureMaximum), strip, IsVideo, _filmstrip.TileHeight);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : Config.DownloadsInspectorDockWidthDefault;
        double availableHeight = FillPane && !double.IsFinite(availableSize.Height) ? 480 : availableSize.Height;
        _measuredSize = new Size(width, availableHeight);
        if (_entries.Count == 0 || (!_showLargeField && !_filmstrip.IsVisible))
        {
            _cells = Array.Empty<InspectorMediaCell>();
            return default;
        }
        if (!_showLargeField)
        {
            _cells = Array.Empty<InspectorMediaCell>();
            _filmstrip.Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, _filmstrip.DesiredSize.Height);
        }
        MeasureContent(_measuredSize);
        double largeHeight = Large?.DesiredSize.Height ?? 0;
        double largeWidth = _cells.Count > 0 ? _cells[0].Bounds.Right : 0;
        double height = largeHeight;
        if (_filmstrip.IsVisible) height += InspectorPostMediaLayout.Gap + _filmstrip.DesiredSize.Height;
        double resultWidth = FitInlineWidth && _entries.Count == 1 ? largeWidth : width;
        if (_stageBar?.Parent == this)
        {
            _stageBar.Measure(new Size(width, MediaStageBar.Height40));
            resultWidth = Math.Min(width, Math.Max(resultWidth, _stageBar.DesiredStageWidth));
            height += MediaStageBar.Height40;
        }
        return new Size(resultWidth, height);
    }

    private void MeasureContent(Size size)
    {
        _cells = ComputeCells(size);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (Large is { } large)
        {
            Size field = _cells.Count > 0 ? _cells[0].Bounds.Size : default;
            large.Relayout(field, scale);
            large.Measure(new Size(field.Width, double.PositiveInfinity));
        }
        if (_filmstrip.IsVisible)
            _filmstrip.Measure(new Size(size.Width, double.PositiveInfinity));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_showLargeField)
        {
            if (_filmstrip.IsVisible)
                _filmstrip.Arrange(new Rect(0, 0, finalSize.Width, _filmstrip.DesiredSize.Height));
            return finalSize;
        }
        if (FillPane && finalSize != _measuredSize) MeasureContent(finalSize);
        double y = 0;
        if (Large is { } large && (_cells.Count > 0 || FitInlineWidth))
        {
            Rect field = _cells.Count > 0 ? _cells[0].Bounds : default;
            double arrangedHeight = large.DesiredSize.Height;
            large.Arrange(new Rect(field.X, 0, field.Width, arrangedHeight));
            y = arrangedHeight;
        }
        if (_filmstrip.IsVisible)
            _filmstrip.Arrange(new Rect(0, y + InspectorPostMediaLayout.Gap, finalSize.Width, _filmstrip.DesiredSize.Height));
        if (_stageBar?.Parent == this)
            _stageBar.Arrange(new Rect(0, y, finalSize.Width, MediaStageBar.Height40));
        return finalSize;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    // ---- large media field ----

    private sealed class LargeSlot : StackPanel, IDisposable
    {
        private readonly PostMediaView _owner;
        private readonly bool _decodePreview;
        private readonly bool _allowGifAutoplay;
        private readonly Border _field;
        private readonly Panel _localPixelsFrame;
        private readonly Control _localPixels;
        private LocalPreviewPresentation? _localPreview;
        private readonly ContextMenuHost _mediaMenu;
        private readonly SavedMediaIntegrityBadge? _integrity;
        private readonly Image _image = new()
        {
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly SidebarGifPlayback? _gif;
        private readonly InspectorPostMediaLease<Bitmap> _placeholder;
        private readonly InspectorPostMediaLease<Bitmap> _preview;
        private readonly ImageBrush? _posterBrush;
        private readonly TextBlock? _videoFacts;
        private readonly Panel? _videoFrame;
        private readonly Panel? _transport;
        private readonly Button? _play;
        private Rect? _videoViewport;
        private PixelSize? _posterTarget;
        private double? _posterAspect;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "LoadPosterAsync disposes the request after the decode has left its gate.")]
        private CancellationTokenSource? _posterPending;
        private CancellationTokenSource? _placeholderPending;
        private CancellationTokenSource? _previewPending;
        private GalleryImageInfo? _previewInfo;
        private GalleryDecodeRequest.Fit? _attemptedFit;
        private bool _attemptedPlaceholder;
        private bool _gifActive;
        private Size _cellSize;
        private double _scaling = 1;
        private bool _previewRefreshQueued;
        private IDisposable? _posterResize;
        private bool _disposed;

        internal GalleryEntry Entry { get; }
        internal double? Aspect => _previewInfo is { } info ? InspectorPostMediaLayout.Aspect(info.Width, info.Height)
            : InspectorPostMediaLayout.Aspect(Entry.Attachment?.Width, Entry.Attachment?.Height) ?? _posterAspect;
        internal ReaderInlineVideoSlot? Video { get; private set; }
        internal double TransportHeight => _transport?.MinHeight ?? 0;
        internal bool CanOfferVideo => _play != null && _owner.VideoController is { Options.Enabled: true }
            && CanPlayVideo() && IsLocalPreviewExposed;
        internal bool IsGifActive => _gifActive;
        internal int Index { get; }

        internal LargeSlot(PostMediaView owner, GalleryEntry entry, int index, int total, bool allowGifAutoplay)
        {
            _owner = owner;
            Entry = entry;
            Index = index;
            _decodePreview = entry.Kind == SavedMediaKind.Image;
            _allowGifAutoplay = allowGifAutoplay;
            _placeholder = new(bitmap => ReleaseShown(bitmap, MediaTileThumbnails.Release));
            _preview = new(bitmap => ReleaseShown(bitmap, GalleryImageCache.Shared.Release));

            if (entry.IsDifferentSavedVersion)
            {
                _integrity = new("InspectorPostSavedMediaIntegrity") { HorizontalAlignment = HorizontalAlignment.Right };
                Children.Add(_integrity);
            }
            _field = new Border
            {
                Name = "PostMediaPicture",
                ClipToBounds = true,
                Focusable = true,
                Cursor = PointerCursors.Hand,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0"),
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
            };
            AutomationProperties.SetAutomationId(_field, "PostMediaPicture");
            Children.Add(_field);

            Panel frame = new();
            Control pixels = _image;
            if (entry.Kind == SavedMediaKind.Video)
            {
                _field[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.LoadingPlaceholder");
                _posterBrush = new ImageBrush { Stretch = owner.FitInlineWidth ? Stretch.Uniform : Stretch.UniformToFill };
                pixels = new Border { Background = _posterBrush, IsHitTestVisible = false };
                frame.Children.Add(pixels);
                _videoFacts = new TextBlock
                {
                    Classes = { "workspace-meta", "tnum" },
                    Text = InspectorVideoPoster.PlaceholderText(entry),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(WorkspaceMetrics.Space4),
                    IsHitTestVisible = false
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
                        string hint = ReaderShortcutHelp.PlayHint(_owner.ShortcutContext);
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
                        StartVideoPlayback(fromPointer: true);
                    };
                    frame.Children.Add(play);
                }
            }
            else
            {
                _gif = new SidebarGifPlayback(_image, CanAnimateGif);
                frame.Children.Add(_image);
            }

            _field.Child = frame;
            _localPixelsFrame = frame;
            _localPixels = pixels;
            _field.KeyDown += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, _field) || !ItemActivation.IsPrimaryKey(e)) return;
                e.Handled = true;
                OpenGallery();
            };
            _mediaMenu = ContextMenuHost.ForMedia(this, () => _owner.BuildContextMenu(Entry, _field, IsCurrent, OpenGallery),
                resolveOrigin: () => _field, acceptSource: IsPictureSource);
            string label = entry.Kind == SavedMediaKind.Video ? Texts.T("reader.video")
                : Texts.T("detail.postImage", index + 1, total);
            AutomationProperties.SetName(this, label);
            AutomationProperties.SetName(_field, label + " · " + CommandCatalog.Label("gallery.open"));
            AutomationProperties.SetHelpText(this, InspectorPostKeys.ImageHelp(total));
        }

        internal bool IsLocalPreviewExposed => _localPreview?.IsPictureExposed != false;
        internal bool CanEditStageMedium => IsCurrent() && CanPlayVideo() && IsLocalPreviewExposed
            && (_posterBrush != null ? !Entry.Asset.PreviewOnly : _previewInfo != null);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == LocalPreviewPolicy.ActiveProperty && _localPixelsFrame != null && !_disposed)
                RefreshLocalPreview();
        }

        private void RefreshLocalPreview()
        {
            LocalPreviewPolicy? privacy = LocalPreviewPolicy.Get(this);
            LocalPreviewBinding? binding = privacy is { Area: LocalPreviewArea.Downloads or LocalPreviewArea.Archive }
                ? new(LocalPreviewIdentity.FromEntry(Entry), BooruPreviewTreatment.Show, CanRevealLocalPicture)
                : null;
            if (_localPreview is not null) _localPreview.PictureExposureChanged -= OnLocalExposureChanged;
            _localPreview = LocalPreviewPresentation.Bind(_localPreview, privacy, binding, _localPixelsFrame,
                _localPixels, _field, _field);
            if (_localPreview is not null) _localPreview.PictureExposureChanged += OnLocalExposureChanged;
            OnLocalExposureChanged();
        }

        private bool CanRevealLocalPicture() => CanPlayVideo()
            && (_posterBrush != null ? _posterBrush.Source != null : _image.Source != null);

        private void OnLocalExposureChanged()
        {
            bool exposed = IsLocalPreviewExposed;
            if (!exposed) Video?.Player?.DismissScrubPreview();
            Video?.SetLocalPreviewExposure(exposed);
            if (_play != null && Video == null) _play.IsVisible = CanOfferVideo;
            _gif?.Refresh();
            if (ReferenceEquals(_owner.Large, this)) _owner.PresentStagePosition();
        }

        private bool CanAnimateGif() => !_disposed && _allowGifAutoplay && !_owner._paused && _owner._inViewport
            && _owner.PreviewAllowed?.Invoke(Entry) != false && IsLocalPreviewExposed;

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
                _gif?.Refresh();
                _attemptedFit = null;
                _attemptedPlaceholder = false;
                return;
            }
            _gif?.Refresh();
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
            if (CanInteract()) _owner.NotifyOpenGallery(Entry);
        }

        internal void StartVideoPlayback(bool fromPointer)
        {
            if (GetVideoForActivation() is { } video)
                OpenActions.Start(() => video.PlayAsync(muted: false, pointer: fromPointer), "reader.video.play");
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
                ShortcutContext = _owner.ShortcutContext,
                ContainVideoFrame = _owner.FitInlineWidth,
                PointerPlayFocus = () => this.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer)
            };
            transport.Children.Add(Video.Below);
            Video.SetLocalPreviewExposure(IsLocalPreviewExposed);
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
                if (_owner.FitInlineWidth && bitmap != null && Aspect == null)
                {
                    // Keep the first known aspect through later poster resizes.
                    _posterAspect = InspectorPostMediaLayout.Aspect(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                    _owner.Relayout();
                }
                if (previous != null) ReleaseShown(previous, InspectorVideoPosters.Release);
                _videoFacts!.Opacity = bitmap == null ? 1 : 0;
                if (poster.Duration is { } duration && bitmap == null)
                    _videoFacts.Text = InspectorVideoPoster.PlaceholderText(Entry, duration);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a post video poster ({FailureType}).", error.GetType().Name);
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
            _gif?.Clear();
            _gifActive = false;
            _attemptedFit = null;
            _image.Source = _placeholder.Value;
            _previewInfo = null;
            _preview.Clear();
            RefreshPreview();
        }

        private void RefreshPreview()
        {
            if (!_decodePreview || _disposed || _owner._paused || !_owner._inViewport || _owner.PreviewAllowed?.Invoke(Entry) == false
                || _owner._previewGate is not { } gate || _cellSize.Width <= 0 || _cellSize.Height <= 0 || _previewPending != null)
                return;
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
                    _owner.PosterCacheDirectory, token, gate), token);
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
            _gif?.Clear();
            _gifActive = false;
            _image.Source = null;
            double? previousAspect = Aspect;
            _previewInfo = info;
            _owner.RefreshStageDecisions();
            if (_owner.FitInlineWidth && Aspect != previousAspect) _owner.Relayout();
            _preview.Set(bitmap);
            _placeholder.Clear();
            _image.Source = bitmap;
            ApplyImageSize();
            if (_gif != null && string.Equals(info.Format, "GIF", StringComparison.OrdinalIgnoreCase))
            {
                PixelSize viewport = bitmap.PixelSize;
                _gifActive = true;
                _gif.Show(bitmap, async token => await GifFrameDecoder.OpenAsync(Entry, token, viewport));
            }
            return true;
        }

        private bool TryShow(Bitmap bitmap) => PreviewPixelBudget.Shared.TryShow(bitmap, _owner.PixelOwner,
            direct: PreviewPixelBudget.IsDirect(bitmap));

        private void ReleaseShown(Bitmap bitmap, Action<Bitmap> release)
        {
            PreviewPixelBudget.Shared.Withdraw(bitmap, _owner.PixelOwner);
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
            Size shown = _owner.FitInlineWidth && _owner._entries.Count == 1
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
            if (_localPreview != null) _localPreview.PictureExposureChanged -= OnLocalExposureChanged;
            _localPreview?.Dispose();
            _localPreview = null;
        }

        private void ReleasePicture()
        {
            CancelPlaceholder();
            CancelPreview();
            _gif?.Clear();
            _gifActive = false;
            _image.Source = null;
            _preview.Clear();
            _placeholder.Clear();
            _previewInfo = null;
            _attemptedFit = null;
            _attemptedPlaceholder = false;
        }
    }
}
