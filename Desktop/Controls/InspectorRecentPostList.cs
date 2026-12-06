using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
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

internal sealed class InspectorRecentPostList : ListBox
{
    private readonly HashSet<Row> _realized = new();
    private IReadOnlyList<InspectorRecentPost>? _posts;
    private IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>>? _thumbnails;
    private int _mediaHeightPercent = Config.InspectorMediaHeightPercentDefault, _mediaStrip = Config.InspectorMediaStripDefault;
    private ThumbnailDecodeGate? _gate;
    // MR-03: panel-sized previews have their own two-slot gate, shared by the opened post and its next-post preload.
    private readonly ThumbnailDecodeGate _previewGate = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
    private CancellationTokenSource? _preload;
    private InspectorPostMediaPreload? _preloaded;
    // The row visual can be recycled while the same reply remains expanded.
    private string? _expandedPost;
    private bool _paused = true;
    // MR-04 follow mode: while the list's own arrow navigation runs for one key, a moved selection takes the opening with it.
    private bool _followSelection;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal event Action<InspectorRecentPost, ListBoxItem>? OpenRequested;
    /// <summary>The list scrolled or a reply opened or closed (the details header shrinks accordingly).</summary>
    internal event Action? StateChanged;
    /// <summary>A quote in an opened reply was clicked (the owner opens the reader there).</summary>
    internal event Action<ReaderQuoteInvokedEventArgs, ListBoxItem>? QuoteInvoked;
    internal event Action<ReaderLinkInvokedEventArgs, ListBoxItem>? LinkInvoked;
    /// <summary>MR-04: an image of the opened reply is to be shown in the gallery, at exactly this image.</summary>
    internal event Action<GalleryEntry, ListBoxItem>? MediaOpenRequested;
    /// <summary>
    /// MR-04: Tab leaves the list toward the tabs of the panel. It answers false when nothing took the focus, so the key keeps its own route.
    /// </summary>
    internal Func<bool>? TabOut { get; set; }
    private ScrollViewer? _outerScroll;
    private ReaderSpoilerMode _spoilers = ReaderSpoilerMode.Hide;

    internal bool HasOpenPost => _expandedPost != null;
    internal double ScrollOffset => _outerScroll?.Offset.Y ?? 0;
    internal double ScrollExtent => _outerScroll?.Extent.Height ?? 0;
    internal double ScrollViewport => _outerScroll?.Viewport.Height ?? 0;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_outerScroll != null) _outerScroll.ScrollChanged -= OnOuterScrollChanged;
        _outerScroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        if (_outerScroll != null) _outerScroll.ScrollChanged += OnOuterScrollChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdatePreload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelPreload();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnOuterScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // A taller or shorter visible list moves the share an opened image may take.
        if (e.ViewportDelta.Y != 0 && _expandedPost != null)
            foreach (Row row in _realized) row.RelayoutMedia();
        StateChanged?.Invoke();
    }

    /// <summary>The height an opened post's large image may take (a share of the visible list) and the thumbnails in its strip.</summary>
    private (double MaxHeight, int Strip) MediaLimits() =>
        (InspectorPostMediaLayout.MaximumHeight(ScrollViewport, _mediaHeightPercent), _mediaStrip);

    internal void SetMediaLimits(int heightPercent, int strip)
    {
        heightPercent = Math.Clamp(heightPercent, Config.InspectorMediaHeightPercentMinimum, Config.InspectorMediaHeightPercentMaximum);
        strip = Math.Clamp(strip, Config.InspectorMediaStripMinimum, Config.InspectorMediaStripMaximum);
        if (heightPercent == _mediaHeightPercent && strip == _mediaStrip) return;
        _mediaHeightPercent = heightPercent;
        _mediaStrip = strip;
        foreach (Row row in _realized) row.RefreshExpansion();
        UpdatePreload();
    }

    internal void SetSpoilerMode(ReaderSpoilerMode spoilers)
    {
        if (_spoilers == spoilers) return;
        _spoilers = spoilers;
        foreach (Row row in _realized) row.RefreshExpansion();
    }


    public InspectorRecentPostList()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        ItemTemplate = new FuncDataTemplate<InspectorRecentPost>((_, _) => new Row(this), supportsRecycling: true);
        ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is InspectorRecentPost post) SetRowAutomation(e.Container, post);
        };
        AddHandler(KeyDownEvent, OnRecentKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnRecentKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnRecentPointerPressed, RoutingStrategies.Tunnel);
        GotFocus += (_, e) =>
        {
            // The list itself got the focus (Tab, its owner): a row takes it, the arrow keys need a focused row.
            if (ReferenceEquals(e.Source, this) && e.NavigationMethod != NavigationMethod.Pointer) FocusPosts();
        };
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        // Follow mode (MR-04): the arrow keys moved the selection while a reply was open; the opening moves with it.
        if (_followSelection && e.AddedItems.OfType<InspectorRecentPost>().FirstOrDefault() is { } selected) Expand(selected);
    }

    internal void UseDecodeGate(ThumbnailDecodeGate gate) => _gate = gate;

    internal void SetPosts(IReadOnlyList<InspectorRecentPost>? posts)
    {
        if (ReferenceEquals(ItemsSource, posts)) return;
        string? selected = (SelectedItem as InspectorRecentPost)?.Id;
        bool hadFocus = IsKeyboardFocusWithin;
        bool hadOpen = _expandedPost != null;
        if (_expandedPost != null && posts?.Any(post => post.Id == _expandedPost) != true) _expandedPost = null;
        _posts = posts;
        ItemsSource = posts;
        UpdatePreload();
        if (hadOpen && _expandedPost == null) StateChanged?.Invoke();
        if (posts == null || selected == null) return;
        for (int i = 0; i < posts.Count; i++)
        {
            if (posts[i].Id != selected) continue;
            SelectedIndex = i;
            if (hadFocus)
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsEffectivelyVisible && ReferenceEquals(ItemsSource, posts)
                        && SelectedItem is InspectorRecentPost item && item.Id == selected
                        && (IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() == null))
                        (ContainerFromItem(item) ?? this).Focus();
                }, DispatcherPriority.Loaded);
            break;
        }
    }

    internal void SetThumbnails(IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>>? thumbnails)
    {
        if (ReferenceEquals(_thumbnails, thumbnails)) return;
        _thumbnails = thumbnails;
        foreach (Row row in _realized) row.RefreshImage();
        UpdatePreload();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        foreach (Row row in _realized) row.RefreshImage();
        UpdatePreload();
    }

    // MR-03: only the post after the opened one is preloaded, and only its first image. The bitmap is handed to that
    // post's media slot when it opens; selection changes, collapse and detach release it without touching the list virtualization.
    private void UpdatePreload()
    {
        CancelPreload();
        if (_paused || _expandedPost == null || _posts is not { } posts) return;
        int index = -1;
        for (int i = 0; i < posts.Count; i++)
            if (posts[i].Id == _expandedPost) { index = i; break; }
        if (index < 0 || index + 1 >= posts.Count) return;
        InspectorRecentPost next = posts[index + 1];
        if (_thumbnails?.GetValueOrDefault(next.Id) is not { Count: > 0 } entries) return;
        (Size box, double scaling) = PreloadBox(entries);
        CancellationTokenSource request = new();
        _preload = request;
        OpenActions.Start(() => PreloadNextAsync(entries[0], box, scaling, request), "inspector.post-media-preload");
    }

    private (Size Box, double Scaling) PreloadBox(IReadOnlyList<GalleryEntry> entries)
    {
        (double maxHeight, int strip) = MediaLimits();
        double width = Bounds.Width > 0 && double.IsFinite(Bounds.Width) ? Bounds.Width : Config.DownloadsInspectorDockWidthDefault;
        double?[] aspects = entries.Select(entry => InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height)).ToArray();
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.Arrange(aspects, width, maxHeight, strip);
        Size box = cells.Count > 0 ? cells[0].Bounds.Size : new Size(width, maxHeight);
        return (box, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private async Task PreloadNextAsync(GalleryEntry entry, Size box, double scaling, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(box, scaling);
            (Bitmap bitmap, GalleryImageInfo info) = await _previewGate.RunAsync(ThumbnailDecodePriority.Prefetch,
                () => GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry, fit, (int)ImageOrientation.MaximumPixels, token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_preload, request))
            {
                GalleryImageCache.Shared.Release(bitmap);
                return;
            }
            _preloaded = new(entry.EntryKey, bitmap, info);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Serilog.Log.Debug("Could not preload the next Downloads post image ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_preload, request))
            {
                _preload = null;
                request.Dispose();
            }
        }
    }

    internal InspectorPostMediaPreload? TakePreloaded(GalleryEntry entry, Size box, double scaling)
    {
        if (_preloaded is not { } preloaded || preloaded.Entry != entry.EntryKey) return null;
        if (!preloaded.Covers(box, scaling))
        {
            GalleryImageCache.Shared.Release(preloaded.Bitmap);
            _preloaded = null;
            return null;
        }
        _preloaded = null;
        return preloaded;
    }

    private void CancelPreload()
    {
        _preload?.Cancel();
        _preload?.Dispose();
        _preload = null;
        if (_preloaded == null) return;
        GalleryImageCache.Shared.Release(_preloaded.Bitmap);
        _preloaded = null;
    }

    private int ImageCount(InspectorRecentPost post) => _thumbnails?.GetValueOrDefault(post.Id)?.Count ?? 0;

    private void SetRowAutomation(Control owner, InspectorRecentPost post)
    {
        AutomationProperties.SetName(owner, post.AccessibleName);
        // MR-04: rows carry no tooltip (it covered the list while reading). Screen readers get the keys and the full date as help text.
        string help = InspectorPostKeys.RowHelp(post.Id == _expandedPost, ImageCount(post));
        if (post.PostedFull.Length > 0) help += " · " + post.PostedFull;
        AutomationProperties.SetHelpText(owner, help);
    }

    private InspectorRecentPost? Find(string id) => _posts?.FirstOrDefault(post => post.Id == id);

    private static Row? RowOf(ListBoxItem item) => item.GetVisualDescendants().OfType<Row>().FirstOrDefault();

    /// <summary>
    /// The one opened reply (null folds it). An opened reply is selected too, the rows of the previous and of the new reply are refreshed,
    /// and an opened reply is scrolled to the top of the visible list when it would otherwise reach past an edge.
    /// </summary>
    private void Expand(InspectorRecentPost? post)
    {
        string? previous = _expandedPost;
        string? next = post?.Id;
        if (next == previous) return;
        _expandedPost = next;
        if (post != null && !ReferenceEquals(SelectedItem, post)) SelectedItem = post;
        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost reply && (reply.Id == next || reply.Id == previous)) row.RefreshExpansion();
        if (post != null && ContainerFromItem(post) is ListBoxItem item) RevealOpenPost(item);
        StateChanged?.Invoke();
        Dispatcher.UIThread.Post(UpdatePreload, DispatcherPriority.Loaded);
    }

    private void TogglePost(InspectorRecentPost post, ListBoxItem item)
    {
        bool open = _expandedPost != post.Id;
        Expand(open ? post : null);
        item.Focus();
    }

    /// <summary>Space (MR-04: the ladder): a closed reply opens, an opened one shows its current image in the gallery.</summary>
    private void Activate(InspectorRecentPost post, ListBoxItem item)
    {
        if (_expandedPost != post.Id) TogglePost(post, item);
        else if (RowOf(item)?.Media.Current is { } entry) MediaOpenRequested?.Invoke(entry, item);
    }

    /// <summary>
    /// MR-04: Esc folds the opened reply (one step back) before the shell closes the details panel. False when no reply is open or the
    /// list is not in view.
    /// </summary>
    internal bool FoldOpenPost()
    {
        if (_expandedPost is not { } open || !IsEffectivelyVisible) return false;
        // The focus that was inside the folded reply (its button) stays with the row.
        bool hadFocus = IsKeyboardFocusWithin;
        Expand(null);
        if (hadFocus && Find(open) is { } post && ContainerFromItem(post) is ListBoxItem item) item.Focus();
        return true;
    }

    /// <summary>
    /// MR-04: the list takes the keyboard focus on one of its rows (the selected one, else the newest post), so its keys work at once.
    /// False when there is nothing to focus.
    /// </summary>
    internal bool FocusPosts()
    {
        if (!IsEffectivelyVisible || ItemCount == 0) return false;
        int index = SelectedIndex >= 0 && SelectedIndex < ItemCount ? SelectedIndex : 0;
        SelectedIndex = index;
        IInputElement? origin = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (ContainerFromIndex(index) is ListBoxItem { IsEffectivelyVisible: true } row && row.Focus(NavigationMethod.Tab)) return true;
        // The row is not realized yet (scrolled out of the list): bring it in and focus it after the layout pass.
        ScrollIntoView(index);
        Dispatcher.UIThread.Post(() =>
        {
            // The person moved on in the meantime: the focus is not taken away a second time.
            IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (!IsEffectivelyVisible || !(ReferenceEquals(focused, origin)
                || focused is Visual inner && origin is Visual outer && outer.IsVisualAncestorOf(inner))
                || ContainerFromIndex(SelectedIndex) is not ListBoxItem late) return;
            late.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        return true;
    }

    /// <summary>The opened post scrolls to the top of the visible list, but only when it would otherwise reach past an edge.</summary>
    private void RevealOpenPost(ListBoxItem item) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_outerScroll is not { } scroll || item.DataContext is not InspectorRecentPost post || post.Id != _expandedPost
                || item.GetVisualRoot() == null || item.TranslatePoint(default, scroll) is not { } top) return;
            if (top.Y >= 0 && top.Y + item.Bounds.Height <= scroll.Viewport.Height) return;
            scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, scroll.Offset.Y + top.Y));
        }, DispatcherPriority.Loaded);

    private void OpenPost(InspectorRecentPost post, ListBoxItem item)
    {
        SelectedItem = post;
        OpenRequested?.Invoke(post, item);
    }

    private void OnRecentKey(object? sender, KeyEventArgs e)
    {
        // The follow flag belongs to one key (it is cleared again when this key's route ends).
        _followSelection = false;
        if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item
            && item.DataContext is InspectorRecentPost post)
        {
            bool open = _expandedPost == post.Id;
            // The row itself has the focus. (Inside an opened reply only its button is focusable; a button keeps its own Space and Enter.)
            bool onRow = ReferenceEquals(e.Source, item);
            switch (e.Key, e.KeyModifiers)
            {
                case (Key.Space, KeyModifiers.None) when onRow:
                    e.Handled = true;
                    Activate(post, item);
                    return;
                case (Key.Enter, KeyModifiers.None) when onRow:
                    e.Handled = true;
                    OpenPost(post, item);
                    return;
                // Esc folds the opened reply (MR-04); the shell closes the details panel only when no reply is open.
                case (Key.Escape, KeyModifiers.None) when open:
                    e.Handled = true;
                    Expand(null);
                    item.Focus();
                    return;
                // Left and Right switch between the images of the opened reply (MR-04).
                case (Key.Left, KeyModifiers.None) when open && onRow:
                case (Key.Right, KeyModifiers.None) when open && onRow:
                    e.Handled = true;
                    RowOf(item)?.Media.Step(e.Key == Key.Right ? 1 : -1);
                    return;
                case (Key.Tab, KeyModifiers.None):
                    // MR-04: Tab steps into the opened reply's button and leaves the list from there toward the tabs of the panel; a closed
                    // row leaves the list at once. The button below the list is never the next stop.
                    if (!open) e.Handled = TabOut?.Invoke() == true;
                    else if (RowOf(item) is { } opened)
                        e.Handled = ReferenceEquals(e.Source, opened.ReadButton) ? TabOut?.Invoke() == true
                            : opened.ReadButton.Focus(NavigationMethod.Tab);
                    return;
            }
            // Follow mode (MR-04): the list's own navigation moves the selection; OnSelectionChanged moves the opening with it.
            if (_expandedPost != null && e.KeyModifiers == KeyModifiers.None
                && e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            {
                // A control inside the opened reply had the focus: its row is where the navigation starts.
                if (!onRow) item.Focus();
                _followSelection = true;
                return;
            }
        }
        if (e.Source == this && e.KeyModifiers == KeyModifiers.None
            && SelectedItem is InspectorRecentPost selected && ContainerFromItem(selected) is ListBoxItem origin)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OpenPost(selected, origin);
            }
            else if (e.Key == Key.Space)
            {
                // The list itself has the focus: Space acts on the selected reply, it never reaches the shell.
                e.Handled = true;
                Activate(selected, origin);
            }
        }
        else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift && e.Source is Button button
            && button.FindAncestorOfType<ListBoxItem>() is { } parent && button.FindAncestorOfType<Row>() is { } row
            && button == row.ReadButton)
        {
            e.Handled = parent.Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
    }

    // The end of the key's route, after the list's own navigation ran: the follow flag never outlives its key.
    private void OnRecentKeyDone(object? sender, KeyEventArgs e) => _followSelection = false;

    // A click moves the selection on its own (the header of a row folds and unfolds); it never follows a stale flag.
    private void OnRecentPointerPressed(object? sender, PointerPressedEventArgs e) => _followSelection = false;

    private sealed class Row : Grid, IDisposable
    {
        private const int ThumbnailSize = 44;
        private readonly InspectorRecentPostList _owner;
        private readonly TextBlock _metadata = new() { Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _excerpt = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Image _thumbnail = new()
        {
            Width = ThumbnailSize, Height = ThumbnailSize, Margin = new Thickness(0, 0, 8, 0),
            Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, IsVisible = false
        };
        private readonly Control _expand = CommandBindings.NamedIcon("chevron-right", 14);
        private readonly Control _collapse = CommandBindings.NamedIcon("chevron-down", 14);
        // The text of an opened reply is the reader's own block: quotes are links, spoilers follow the display setting.
        // It never scrolls inside the row (the list scrolls), so an opened post is complete.
        private readonly ReaderBodyTextBlock _body = new() { Name = "RecentPostText", TextWrapping = TextWrapping.Wrap, Focusable = false };
        private readonly InspectorPostMediaView _media = new() { Name = "RecentPostMedia", IsVisible = false };
        internal Button ReadButton { get; } = new()
        {
            Name = "RecentPostRead", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Left
        };
        private readonly StackPanel _details;
        private CancellationTokenSource? _pending;
        private GalleryEntry? _entry;
        private Bitmap? _lease;

        internal Row(InspectorRecentPostList owner)
        {
            _owner = owner;
            RowDefinitions = new RowDefinitions("Auto,Auto");
            var summaryText = new StackPanel { Children = { _metadata, _excerpt } };
            var disclosure = new Panel { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Children = { _expand, _collapse } };
            var header = new Grid
            {
                Name = "RecentPostSummary", ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Background = Brushes.Transparent,
                ColumnSpacing = 4, Children = { _thumbnail, summaryText, disclosure }
            };
            SetColumn(summaryText, 1);
            SetColumn(disclosure, 2);
            header.Tapped += OnSummaryTapped;
            header.DoubleTapped += OnSummaryDoubleTapped;
            AutomationProperties.SetAccessibilityView(_thumbnail, AccessibilityView.Raw);
            AutomationProperties.SetAccessibilityView(disclosure, AccessibilityView.Raw);
            AutomationProperties.SetLabeledBy(_body, _metadata);

            ReaderBodyTextBlock.SetFoldThresholdLines(_body, ReaderDisplayLimits.FoldLinesMaximum);
            _body.QuoteInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.QuoteInvoked?.Invoke(e, item);
            };
            _body.LinkInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.LinkInvoked?.Invoke(e, item);
            };
            // MR-04: a click on an image of the opened reply shows the gallery at that image.
            _media.OpenRequested += entry =>
            {
                if (Item is { } item) _owner.MediaOpenRequested?.Invoke(entry, item);
            };
            _details = new StackPanel
            {
                Name = "RecentPostDetails", Margin = new Thickness(0, 8, 0, 2), Spacing = 8, IsVisible = false,
                Children = { _media, _body, ReadButton }
            };
            ReadButton.Click += OnReadClicked;
            SetRow(_details, 1);
            Children.Add(header);
            Children.Add(_details);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _owner._realized.Add(this);
            RefreshPost();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _owner._realized.Remove(this);
            ReleaseImage();
            _media.Release();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_owner._realized.Contains(this)) RefreshPost();
        }

        private ListBoxItem? Item => this.FindAncestorOfType<ListBoxItem>();
        internal InspectorPostMediaView Media => _media;
        internal void RelayoutMedia() => _media.Relayout();

        private void RefreshPost()
        {
            ReadButton.Content = Texts.T("detail.openRecentPost");
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            _metadata.Text = post == null ? null : post.Metadata + " · " + post.MediaCount;
            _excerpt.Text = post?.Excerpt;
            RefreshExpansion();
            RefreshImage();
        }

        internal void RefreshExpansion()
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            bool expanded = post != null && _owner._expandedPost == post.Id;
            _details.IsVisible = _collapse.IsVisible = expanded;
            _expand.IsVisible = !expanded;
            _excerpt.IsVisible = !expanded && post?.Excerpt.Length > 0;
            bool hasText = expanded && post!.ExpandedText.Length > 0;
            _body.IsVisible = hasText;
            ReaderBodyTextBlock.SetSpoilerMode(_body, _owner._spoilers);
            if (!hasText) { _body.Document = null; _body.Text = null; }
            else if (post!.Body is { } document) _body.Document = document.Value;
            else { _body.Document = null; _body.Text = post.ExpandedText; }
            if (post != null && Item is { } item) _owner.SetRowAutomation(item, post);
            RefreshImage();
        }

        private void OnSummaryTapped(object? sender, TappedEventArgs e)
        {
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return;
            e.Handled = true;
            _owner.TogglePost(post, item);
        }

        private void OnSummaryDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return;
            e.Handled = true;
            _owner.OpenPost(post, item);
        }

        private void OnReadClicked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return;
            e.Handled = true;
            _owner.OpenPost(post, item);
        }

        internal void RefreshImage()
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            bool expanded = post != null && _owner._expandedPost == post.Id;
            IReadOnlyList<GalleryEntry>? images = post == null ? null : _owner._thumbnails?.GetValueOrDefault(post.Id);
            // An opened post shows its images in the media area; only a closed row keeps the 44 px thumbnail of its first image.
            _media.Configure(_owner._gate, _owner._previewGate, _owner.MediaLimits, _owner.TakePreloaded);
            _media.SetDecodePaused(_owner._paused);
            _media.SetEntries(expanded && !_owner._paused ? images : null);
            // The help text of the opened reply names Space for its images; they can arrive after the reply opened.
            if (expanded && post != null && Item is { } item) _owner.SetRowAutomation(item, post);
            GalleryEntry? next = !_owner._paused && !expanded ? images?.FirstOrDefault() : null;
            if (next?.EntryKey == _entry?.EntryKey && next?.Asset == _entry?.Asset) return;
            ReleaseImage();
            if (next == null || _owner._gate is not { } gate) return;
            _entry = next;
            _pending = new CancellationTokenSource();
            CancellationToken token = _pending.Token;
            OpenActions.Start(() => LoadImageAsync(next, gate, token), "inspector.recent-thumbnail");
        }

        private async Task LoadImageAsync(GalleryEntry entry, ThumbnailDecodeGate gate, CancellationToken token)
        {
            try
            {
                Bitmap? bitmap = await Task.Run(() => ArchiveListThumbnails.LoadAsync(new(entry.Manifest, entry.Asset),
                    posterCacheDirectory: null, token, gate, lowPriority: true), token);
                if (bitmap == null) return;
                if (token.IsCancellationRequested) { MediaTileThumbnails.Release(bitmap); return; }
                _lease = bitmap;
                _thumbnail.Source = bitmap;
                _thumbnail.IsVisible = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a Downloads post thumbnail ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    _pending?.Dispose();
                    _pending = null;
                }
            }
        }

        public void Dispose()
        {
            ReleaseImage();
            _media.Release();
        }

        private void ReleaseImage()
        {
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _entry = null;
            _thumbnail.Source = null;
            _thumbnail.IsVisible = false;
            if (_lease != null) MediaTileThumbnails.Release(_lease);
            _lease = null;
        }
    }
}
