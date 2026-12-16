using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

internal sealed class InspectorRecentPostList : MountedListBox
{
    private readonly HashSet<Row> _realized = new();
    private readonly PostCollection _items = new();
    private IReadOnlyList<InspectorRecentPost>? _posts;
    private IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>>? _actionEntries;
    private IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>>? _thumbnails;
    private int _mediaHeightPercent = Config.InspectorMediaHeightPercentDefault, _mediaStrip = Config.InspectorMediaStripDefault;
    // Visible post media and the next-post preload share two decode slots.
    private readonly ThumbnailDecodeGate _previewGate = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
    private CancellationTokenSource? _preload;
    private InspectorPostMediaPreload? _preloaded;
    // The opening post stays expanded independently of the one expanded reply.
    private string? _openingPostId;
    private string? _expandedReply;
    private bool _paused = true;
    // MR-04 follow mode: while the list's own arrow navigation runs for one key, a moved selection takes the opening with it.
    private bool _followSelection;
    private bool _splitMode;
    private bool _settingPosts;
    private bool _postNumbersExposed = true;
    private int _excerptLines = Config.InspectorExcerptLinesDefault;
    // Each open row has its own reply links. The list shows one compact quoted post at a time.
    private readonly HashSet<string> _visibleAutomaticReplies = new(StringComparer.Ordinal);
    private string? _manuallyExpandedReply;
    private string _replyExpansion = Config.ReaderRepliesFocus;
    private int _automaticReplyLimit = Config.ReaderAutomaticReplyLimitDefault;

    internal void SetReplyExpansion(string mode, int limit)
    {
        if (_replyExpansion == mode && _automaticReplyLimit == limit) return;
        _visibleAutomaticReplies.Clear();
        _replyExpansion = mode;
        _automaticReplyLimit = limit;
        foreach (Row row in _realized) row.RefreshExpansion();
        UpdateReplyViewport();
    }

    private bool _replyViewportQueued;

    private void UpdateReplyViewport()
    {
        if (_replyViewportQueued) return;
        _replyViewportQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _replyViewportQueued = false;
            if (!Classes.Contains("downloads-posts")) return;
            string[] visible = !_paused ? _replyExpansion switch
            {
                Config.ReaderRepliesAlways => _realized.Where(row => row.InViewport)
                    .Select(row => row.FindAncestorOfType<ReaderPostItem>()).OfType<ReaderPostItem>()
                    .OrderBy(item => IndexFromContainer(item)).Select(item => item.DataContext)
                    .OfType<InspectorRecentPost>().Select(post => post.Id)
                    .Where(id => !_visibleAutomaticReplies.Contains(id))
                    .Take(Math.Max(0, _automaticReplyLimit - _visibleAutomaticReplies.Count)).ToArray(),
                Config.ReaderRepliesFocus when SelectedItem is InspectorRecentPost selected => [selected.Id],
                _ => []
            } : [];
            if (_replyExpansion != Config.ReaderRepliesAlways)
                foreach (string id in _visibleAutomaticReplies.Except(visible).ToArray())
                {
                    _visibleAutomaticReplies.Remove(id);
                    RefreshHost(id);
                }
            foreach (string id in visible)
                if (_visibleAutomaticReplies.Add(id)) RefreshHost(id);
            foreach (string id in _visibleAutomaticReplies) RequestReplies(id);
            if (_manuallyExpandedReply is { } manual) RequestReplies(manual);
        }, DispatcherPriority.Background);
    }

    internal bool CanShowReplies(string id) => _visibleAutomaticReplies.Contains(id) || _manuallyExpandedReply == id
        || !Classes.Contains("downloads-posts") && IsPostExpanded(id);

    private readonly Dictionary<string, InspectorReplyList> _replies = new(StringComparer.Ordinal);
    private readonly HashSet<string> _requestedReplies = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedReplyHosts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedReplyGroups = new(StringComparer.Ordinal);
    private readonly HashSet<(string HostId, string ReplyId)> _expandedReplyTexts = new();
    private DownloadsPostsLayoutSettings _postsLayout = new();
    private int _replyUiVersion;

    internal void SetPostsLayout(DownloadsPostsLayoutSettings settings)
    {
        DownloadsPostsLayoutSettings next = settings ?? new DownloadsPostsLayoutSettings();
        if (_postsLayout == next) return;
        bool rebuildReplies = _postsLayout.ReplyPreviewMaxLines != next.ReplyPreviewMaxLines
            || _postsLayout.InitialVisibleReplies != next.InitialVisibleReplies;
        _postsLayout = next;
        if (rebuildReplies) _replyUiVersion++;
        foreach (Row row in _realized)
        {
            if (rebuildReplies) row.RefreshExpansion(updateAutomation: false);
            row.InvalidatePostLayout();
        }
    }

    internal bool AreRepliesCollapsed(string hostId) => _collapsedReplyHosts.Contains(hostId);
    internal bool AreAllRepliesShown(string hostId) => _expandedReplyGroups.Contains(hostId);
    internal bool IsReplyTextExpanded(string hostId, string replyId) => _expandedReplyTexts.Contains((hostId, replyId));

    internal bool IsRepliesBeside(string postId) =>
        _realized.FirstOrDefault(row => row.DataContext is InspectorRecentPost post && post.Id == postId)?.RepliesBeside == true;

    private void ToggleRepliesCollapsed(string hostId)
    {
        if (!_collapsedReplyHosts.Add(hostId)) _collapsedReplyHosts.Remove(hostId);
        _replyUiVersion++;
        if (Classes.Contains("downloads-posts")) KeepSelectedViewportPosition();
        RefreshHost(hostId);
    }

    private void ToggleReplyGroupExpanded(string hostId)
    {
        if (!_expandedReplyGroups.Add(hostId)) _expandedReplyGroups.Remove(hostId);
        _replyUiVersion++;
        if (Classes.Contains("downloads-posts")) KeepSelectedViewportPosition();
        RefreshHost(hostId);
    }

    private void ToggleReplyTextExpanded(string hostId, string replyId)
    {
        if (!_expandedReplyTexts.Add((hostId, replyId))) _expandedReplyTexts.Remove((hostId, replyId));
        _replyUiVersion++;
        if (Classes.Contains("downloads-posts")) KeepSelectedViewportPosition();
        RefreshHost(hostId);
    }

    private void RequestReplies(string id)
    {
        if (!_paused && !_replies.ContainsKey(id) && _requestedReplies.Add(id))
            PostOpened?.Invoke(id);
    }
    private (string HostId, InspectorNestedPost Post)? _nested;
    private int _quoteLines = Config.InspectorQuoteLinesDefault;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal bool CompactReplies { get; init; }
    internal string? ReplyHeading { get; set; }
    internal event Action<InspectorRecentPost, ListBoxItem>? OpenRequested;
    /// <summary>The list scrolled or a reply opened or closed (the details header shrinks accordingly).</summary>
    internal event Action? StateChanged;
    /// <summary>The scroll extent height changed after rows were realized, measured or expanded.</summary>
    internal event Action? ExtentChanged;
    /// <summary>A quote in the body of an expanded or compact post was clicked.</summary>
    internal event Action<ReaderQuoteInvokedEventArgs, ListBoxItem>? QuoteInvoked;
    internal event Action<ReaderLinkInvokedEventArgs, ListBoxItem>? LinkInvoked;
    /// <summary>MR-05: the compact quoted post is to be read in the reader (id of that post).</summary>
    internal event Action<string, ListBoxItem>? NestedReaderRequested;
    /// <summary>MR-04: an image of the opened reply is to be shown in the gallery, at exactly this image.</summary>
    internal event Action<GalleryEntry, ListBoxItem>? MediaOpenRequested;
    internal event Action<InspectorPreviewAction, string, GalleryEntry?, ListBoxItem>? ActionRequested;
    internal Func<string, bool>? CanCopyPostLink { get; set; }
    internal Func<InspectorRecentPost, Func<bool>, InlineLinkTarget?>? PostNumberLink { get; set; }

    internal void SetPostNumbersExposed(bool exposed)
    {
        if (_postNumbersExposed == exposed) return;
        _postNumbersExposed = exposed;
        foreach (ListBoxItem item in GetRealizedContainers().OfType<ListBoxItem>())
            RowOf(item)?.PresentPostNumber();
    }
    internal InspectorMediaMenuFactory? MediaMenuFactory { get; set; }
    internal Action<ArchiveFavoriteButton, GalleryEntry, Func<bool>>? PresentThumbnailFavorite { get; set; }
    internal event Action<InspectorRecentPost?, IReadOnlyList<GalleryEntry>>? CurrentPostChanged;
    internal ThumbnailDecodeGate PreviewGate => _previewGate;
    internal InspectorVideoPosters VideoPosters { get; set; }
    internal ReaderInlineVideoController? VideoController { get; set; }
    internal Func<bool>? SplitMediaToggleVideo { get; set; }
    internal Func<int, bool>? SplitMediaStep { get; set; }
    internal Func<GalleryEntry?>? SplitMediaCurrent { get; set; }
    internal Func<Size>? SplitMediaViewport { get; set; }

    internal bool SplitMode
    {
        get => _splitMode;
        set
        {
            if (_splitMode == value) return;
            _splitMode = value;
            CancelPreload();
            foreach (Row row in _realized) row.RefreshExpansion();
            if (value) SelectSplitPost(SelectedItem as InspectorRecentPost ?? _items.FirstOrDefault());
            else UpdatePreload();
        }
    }
    /// <summary>
    /// MR-04: Tab leaves the list toward the tabs of the panel. It answers false when nothing took the focus, so the key keeps its own route.
    /// </summary>
    internal Func<bool>? TabOut { get; set; }
    /// <summary>MR-05: a reply opened (the owner reads who answers it, which needs the whole thread).</summary>
    internal event Action<string>? PostOpened;
    /// <summary>A "Replies" entry opens a compact answer inside its host post (host id, answer id).</summary>
    internal event Action<string, string, ListBoxItem>? NestedRequested;
    /// <summary>The pointer entered or left an inline quote in an expanded or compact post.</summary>
    internal event Action<ReaderQuoteHoverEventArgs, Control>? QuoteHovered;
    internal event Action<string?, Control>? ReplyHovered;
    internal event Action? QuotePreviewDismissed;
    internal readonly record struct ViewportAnchor(string Id, double Top, string? Focused);
    internal readonly record struct PostPlacement(string? Selected, string? Reply, ViewportAnchor? Anchor, double Offset);
    private ViewportAnchor? _pendingAnchor;
    private (string PostId, GalleryEntryKey? Media)? _revealedTarget;
    // Keep the selected attachment when a revealed inline row is recycled or its thumbnails are refreshed.
    private GalleryEntryKey? _inlineMediaSelection;
    private bool _revealingPost;
    internal int AnchorCorrections { get; private set; }

    private ScrollViewer? _outerScroll;
    private double _listHeightConstraint = double.PositiveInfinity;
    private ReaderSpoilerMode _spoilers = ReaderSpoilerMode.Hide;

    internal bool DecodePaused => _paused;
    internal string? OpenPostId => _expandedReply ?? _openingPostId;
    internal bool IsOpeningPost(string id) => id == _openingPostId;
    internal bool IsPostExpanded(string id) => IsOpeningPost(id) || id == _expandedReply;
    /// <summary>The post shown compactly inside the opened reply, or null.</summary>
    internal string? NestedPostId => _nested?.Post.Id;
    internal string? NestedHostId => _nested?.HostId;
    internal double ScrollOffset => _outerScroll?.Offset.Y ?? 0;
    internal double ScrollExtent => _outerScroll?.Extent.Height ?? 0;
    internal double ScrollViewport => _outerScroll?.Viewport.Height ?? 0;
    private double VisibleHeight
    {
        get
        {
            double height = ScrollViewport > 0 ? ScrollViewport : Bounds.Height;
            return height > 0 ? Math.Min(height, _listHeightConstraint)
                : double.IsFinite(_listHeightConstraint) ? _listHeightConstraint : 0;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // The scroll presenter reports the new viewport after layout. Honor a shrinking constraint in this pass.
        if (_listHeightConstraint != availableSize.Height)
        {
            _listHeightConstraint = availableSize.Height;
            foreach (Row row in _realized) row.RelayoutMedia();
        }
        return base.MeasureOverride(availableSize);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        CancelViewportRestore();
        base.OnApplyTemplate(e);
        if (_outerScroll != null) _outerScroll.ScrollChanged -= OnOuterScrollChanged;
        _outerScroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        if (_outerScroll != null)
        {
            ReaderPostList.DisableFocusScrolling(_outerScroll);
            _outerScroll.ScrollChanged += OnOuterScrollChanged;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdatePreload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelPreload();
        CancelViewportRestore();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnOuterScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // A taller or shorter visible list moves the share an opened image may take.
        if (e.ViewportDelta.Y != 0 && OpenPostId != null)
            foreach (Row row in _realized) row.RelayoutMedia();
        if (e.ExtentDelta.Y != 0)
            ExtentChanged?.Invoke();
        if (e.OffsetDelta.Y != 0)
        {
            if (e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0 && !_settingPosts && !_revealingPost)
            {
                CancelViewportRestore();
                // ScrollIntoView can report its offset after the layout pass, when
                // _revealingPost is already false. Keep the requested attachment until
                // its thumbnails arrive, unless the user navigates away.
                if (_revealedTarget?.Media == null) _revealedTarget = null;
            }
            HideQuotePreview();
        }
        StateChanged?.Invoke();
    }

    /// <summary>The height an opened post's large image may take (a share of the visible list) and the thumbnails in its strip.</summary>
    private (double MaxHeight, int Strip) MediaLimits(double headerHeight) =>
        (InspectorPostMediaLayout.InlineHeight(VisibleHeight, headerHeight, _mediaHeightPercent), _mediaStrip);

    internal Func<GalleryEntry, bool>? PreviewAllowed { get; set; }
    private int _maximumPreviewPixels = Config.SidebarPreviewMaximumPixelsDefault;

    internal void SetMaximumPreviewPixels(int maximumPixels)
    {
        if (_maximumPreviewPixels == maximumPixels) return;
        _maximumPreviewPixels = maximumPixels;
        CancelPreload();
        foreach (Row row in _realized) row.Media?.SetMaximumPreviewPixels(maximumPixels);
        UpdatePreload();
    }

    private int _thumbnailWidth = Config.ReaderThumbnailWidthDefault;
    private int _openingMediaWidth = Config.ReaderOpeningMediaWidthDefault;

    private int _compactThumbnailBelow = Config.InspectorCompactThumbnailBelowDefault;

    internal void SetPostThumbnailSizes(int thumbnailWidth, int openingMediaWidth, int compactBelow)
    {
        if ((_thumbnailWidth, _openingMediaWidth, _compactThumbnailBelow) == (thumbnailWidth, openingMediaWidth, compactBelow)) return;
        (_thumbnailWidth, _openingMediaWidth, _compactThumbnailBelow) = (thumbnailWidth, openingMediaWidth, compactBelow);
        foreach (Row row in _realized) row.InvalidatePostLayout();
    }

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

    /// <summary>MR-05: lines of a quoted post's text inside the opened reply (clamped to the setting's range).</summary>
    internal void SetQuoteLines(int lines)
    {
        lines = Math.Clamp(lines, Config.InspectorQuoteLinesMinimum, Config.InspectorQuoteLinesMaximum);
        if (lines == _quoteLines) return;
        _quoteLines = lines;
        foreach (Row row in _realized) row.RefreshExpansion();
    }

    internal void SetExcerptLines(int lines)
    {
        lines = Math.Clamp(lines, Config.InspectorExcerptLinesMinimum, Config.InspectorExcerptLinesMaximum);
        if (_excerptLines == lines) return;
        _excerptLines = lines;
        foreach (Row row in _realized) row.RefreshExcerptLines();
    }

    internal void SetSpoilerMode(ReaderSpoilerMode spoilers)
    {
        if (_spoilers == spoilers) return;
        _spoilers = spoilers;
        foreach (Row row in _realized) row.RefreshExpansion();
    }


    public InspectorRecentPostList()
    {
        VideoPosters = new(_previewGate);
        Styles.Add(new Style(selector => selector.OfType<Border>().Class("inspector-nested-post"))
        {
            Setters = { new Setter(Border.BorderThicknessProperty, new Thickness(2, 0, 0, 0)) }
        });
        Styles.Add(new Style(selector => selector.Is<TopLevel>().Class("high-contrast").Descendant().OfType<Border>().Class("inspector-nested-post"))
        {
            Setters = { new Setter(Border.BorderThicknessProperty, new Thickness(2)) }
        });
        AutoScrollToSelectedItem = false;
        ItemsPanel = new FuncTemplate<Panel?>(static () => new MountedStackPanel(56));
        ItemsSource = _items;
        ItemTemplate = new FuncDataTemplate<InspectorRecentPost>((_, _) => new Row(this), supportsRecycling: true);
        RecycledListContent.Install(this);
        ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is InspectorRecentPost post) SetRowAutomation(e.Container, post);
        };
        AddHandler(KeyDownEvent, OnRecentKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnRecentKeyDone, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnRecentPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, _) => _revealedTarget = null, RoutingStrategies.Tunnel);
        SelectionChanged += OnRecentSelectionChanged;
        GotFocus += (_, e) =>
        {
            // Keyboard entry puts focus on a row so the arrow keys work immediately.
            if (ReferenceEquals(e.Source, this) && e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
                FocusPosts();
        };
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new ReaderPostItem();

    private void OnRecentSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, this)) return;
        foreach (InspectorRecentPost post in e.RemovedItems.OfType<InspectorRecentPost>().Concat(e.AddedItems.OfType<InspectorRecentPost>()))
            if (IsPostExpanded(post.Id) && ContainerFromItem(post) is ListBoxItem item) RowOf(item)?.InvalidatePostLayout();
        if (_settingPosts) return;
        if (Classes.Contains("downloads-posts"))
        {
            KeepSelectedViewportPosition();
            foreach (Row row in _realized) row.RefreshActions();
            NotifyCurrentPost();
        }
        UpdateReplyViewport();
        string? selectedId = (SelectedItem as InspectorRecentPost)?.Id;
        if (_revealedTarget is { } target && selectedId != target.PostId) _revealedTarget = null;
        if (_inlineMediaSelection is { } media && selectedId != media.PostId) _inlineMediaSelection = null;
        if (SplitMode)
        {
            SelectSplitPost(SelectedItem as InspectorRecentPost ?? _items.FirstOrDefault());
            return;
        }
        // Follow mode (MR-04): the arrow keys moved the selection while a reply was open; the opening moves with it.
        if (_followSelection && e.AddedItems.OfType<InspectorRecentPost>().FirstOrDefault() is { } selected)
            Expand(selected, reveal: true);
    }

    private void SelectSplitPost(InspectorRecentPost? post)
    {
        if (post != null && !ReferenceEquals(SelectedItem, post))
        {
            // The ensuing selection change opens the post and notifies the media pane.
            SelectedItem = post;
            return;
        }
        Expand(post?.Id == _openingPostId ? null : post);
        if (!Classes.Contains("downloads-posts")) NotifyCurrentPost();
    }

    private void NotifyCurrentPost()
    {
        InspectorRecentPost? post = SelectedItem as InspectorRecentPost;
        CurrentPostChanged?.Invoke(post, post != null && _thumbnails?.GetValueOrDefault(post.Id) is { } entries
            ? entries : Array.Empty<GalleryEntry>());
    }

    internal PostPlacement SavePostPlacement()
    {
        string? selected = (SelectedItem as InspectorRecentPost)?.Id;
        string? focused = (GetContainerFromEventSource(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement())
            ?.DataContext as InspectorRecentPost)?.Id;
        ViewportAnchor? anchor = ScrollPresenter() is { } viewport
            ? FindViewportAnchor(viewport, _items.Select(post => post.Id).ToHashSet(StringComparer.Ordinal), focused) : null;
        return new(selected, _expandedReply, _pendingAnchor ?? anchor, ScrollOffset);
    }

    internal bool SelectedPostHasPreview => SelectedItem is InspectorRecentPost post
        && _thumbnails?.GetValueOrDefault(post.Id)?.Any(entry => PreviewAllowed?.Invoke(entry) != false) == true;

    internal void KeepSelectedViewportPosition()
    {
        if (_pendingAnchor != null || _revealingPost || _revealedTarget != null
            || SelectedItem is not InspectorRecentPost post || ScrollPresenter() is not { IsEffectivelyVisible: true } viewport
            || ContainerFromItem(post) is not Control row || !IsInViewport(row, viewport)
            || row.TranslatePoint(default, viewport) is not { } position) return;
        QueueViewportAnchor(new(post.Id, position.Y, null));
    }

    internal void RestoreDockViewport(ViewportAnchor anchor)
    {
        if (_pendingAnchor == null) QueueViewportAnchor(anchor);
    }

    internal void SetPosts(IReadOnlyList<InspectorRecentPost>? posts, string? openingPostId = null,
        PostPlacement? restore = null)
    {
        if (ReferenceEquals(_posts, posts) && _openingPostId == openingPostId && restore == null) return;
        string? previousOpening = _openingPostId;
        string? previousReply = _expandedReply;
        _posts = posts;
        posts ??= Array.Empty<InspectorRecentPost>();
        HashSet<string> ids = posts.Select(post => post.Id).ToHashSet(StringComparer.Ordinal);
        ScrollContentPresenter? viewport = ScrollPresenter();
        string? selected = restore?.Selected ?? (SelectedItem as InspectorRecentPost)?.Id;
        string? focused = (GetContainerFromEventSource(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement())
            ?.DataContext as InspectorRecentPost)?.Id;
        if (restore is { } placement)
        {
            CancelViewportRestore();
            if (placement.Anchor is { } anchor && ids.Contains(anchor.Id)) QueueViewportAnchor(anchor);
            _expandedReply = placement.Reply;
        }
        else if (_pendingAnchor is not { } pending || !ids.Contains(pending.Id))
        {
            CancelViewportRestore();
            if (viewport is { IsEffectivelyVisible: true } && ScrollOffset > 0)
                CaptureViewportAnchor(viewport, ids, focused);
        }
        _openingPostId = openingPostId;
        if (_revealedTarget is { } revealed && !ids.Contains(revealed.PostId)) _revealedTarget = null;
        if (_inlineMediaSelection is { PostId: { } mediaPost } && !ids.Contains(mediaPost)) _inlineMediaSelection = null;
        if (_expandedReply != null && (_expandedReply == _openingPostId || !ids.Contains(_expandedReply))) _expandedReply = null;
        if (previousOpening != openingPostId || _manuallyExpandedReply != _expandedReply) _manuallyExpandedReply = null;
        if (posts.Count == 0 && openingPostId == null || (previousOpening != null && openingPostId != null && previousOpening != openingPostId))
        {
            _collapsedReplyHosts.Clear();
            _expandedReplyGroups.Clear();
            _expandedReplyTexts.Clear();
            _replyUiVersion++;
        }
        // A new read of the thread: who answers and what was opened inside are asked for again.
        _replies.Clear();
        _requestedReplies.Clear();
        _visibleAutomaticReplies.Clear();
        UpdateReplyViewport();
        _nested = null;
        HideQuotePreview();
        // Keep measured heights by post ID through inserts and replacements, including rows above the viewport.
        var panel = ItemsPanelRoot as MountedStackPanel;
        double[]? heights = _items.Count > 0 ? panel?.CaptureRowHeights() : null;
        Dictionary<string, int>? oldIndexes = heights == null ? null : new(_items.Count, StringComparer.Ordinal);
        if (oldIndexes != null)
            for (int i = 0; i < _items.Count; i++) oldIndexes[_items[i].Id] = i;
        _settingPosts = true;
        try
        {
            if (_items.Count == 0)
            {
                if (posts.Count > 0) _items.Reset(posts);
            }
            else
            {
                for (int i = _items.Count - 1; i >= 0; i--)
                    if (!ids.Contains(_items[i].Id)) _items.RemoveAt(i);
                for (int i = 0; i < posts.Count; i++)
                {
                    // Only the latest projection owns the lazy body documents.
                    InspectorRecentPost next = posts[i] with { Body = null };
                    if (i == _items.Count || _items[i].Id != next.Id)
                    {
                        int from = FindIndex(next.Id, i + 1);
                        if (from < 0) _items.Insert(i, next);
                        else _items.Move(from, i);
                    }
                    if (_items[i] != next) _items[i] = next;
                }
            }
            int index = FindIndex(selected);
            SelectedIndex = index >= 0 ? index : FindIndex(_openingPostId);
            if (panel != null && heights != null && oldIndexes != null)
                panel.RestoreRowHeights(_items.Select(post => oldIndexes.TryGetValue(post.Id, out int oldIndex)
                    ? heights[oldIndex] : 0));
        }
        finally { _settingPosts = false; }

        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost post
                && (post.Id == previousOpening || post.Id == previousReply || IsPostExpanded(post.Id))) row.RefreshExpansion();
        if (SplitMode)
            SelectSplitPost(SelectedItem as InspectorRecentPost ?? _items.FirstOrDefault());
        else UpdatePreload();
        if (Classes.Contains("downloads-posts")) NotifyCurrentPost();
        if (previousOpening != _openingPostId || previousReply != _expandedReply) StateChanged?.Invoke();
        if (restore is { Offset: > 0 } saved && _pendingAnchor == null && _outerScroll is { } scroll)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(posts, _posts) && scroll.IsEffectivelyVisible)
                    scroll.Offset = new Vector(scroll.Offset.X, saved.Offset);
            }, DispatcherPriority.Loaded);
        }
        if (_pendingAnchor == null && focused != null && viewport != null && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() == null)
        {
            Control? row = ContainerFromIndex(FindIndex(focused));
            if (row != null && IsInViewport(row, viewport)) row.Focus();
        }
    }

    private ScrollContentPresenter? ScrollPresenter() =>
        _outerScroll?.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();

    private static bool IsInViewport(Control item, Control viewport) =>
        item.TranslatePoint(default, viewport) is { } at && at.Y < viewport.Bounds.Height && at.Y + item.Bounds.Height > 0;

    private void CaptureViewportAnchor(Control viewport, HashSet<string> ids, string? focused)
    {
        if (FindViewportAnchor(viewport, ids, focused) is { } anchor) QueueViewportAnchor(anchor);
    }

    private ViewportAnchor? FindViewportAnchor(Control viewport, HashSet<string> ids, string? focused)
    {
        double top = double.PositiveInfinity;
        string? anchor = null;
        foreach (Control row in GetRealizedContainers())
        {
            if (row.DataContext is not InspectorRecentPost post || !ids.Contains(post.Id)
                || row.TranslatePoint(default, viewport) is not { } point || point.Y >= top
                || point.Y >= viewport.Bounds.Height || point.Y + row.Bounds.Height <= 0) continue;
            anchor = post.Id;
            top = point.Y;
        }
        return anchor == null ? null : new ViewportAnchor(anchor, top, focused);
    }

    private void QueueViewportAnchor(ViewportAnchor anchor)
    {
        _pendingAnchor = anchor;
        LayoutUpdated += RestoreViewport;
    }

    private void CancelViewportRestore()
    {
        if (_pendingAnchor == null) return;
        _pendingAnchor = null;
        LayoutUpdated -= RestoreViewport;
    }

    private void RestoreViewport(object? sender, EventArgs e)
    {
        if (_pendingAnchor is not { } anchor) return;
        CancelViewportRestore();
        if (_outerScroll is not { } scroll || ScrollPresenter() is not { IsEffectivelyVisible: true } viewport) return;
        int index = FindIndex(anchor.Id);
        if (index < 0) return;
        double? top = ContainerFromIndex(index)?.TranslatePoint(default, viewport)?.Y;
        if (top == null && ItemsPanelRoot is MountedStackPanel panel && panel.GetRowTop(index) is { } y)
            top = panel.TranslatePoint(new Point(0, y), viewport)?.Y;
        if (top is { } actual && Math.Abs(actual - anchor.Top) > 0.5)
        {
            AnchorCorrections++;
            scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + actual - anchor.Top);
        }
        if (anchor.Focused is not { } focusId) return;
        var posts = _posts;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(posts, _posts) || !viewport.IsEffectivelyVisible
                || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() != null) return;
            if (ContainerFromIndex(FindIndex(focusId)) is { } focused && IsInViewport(focused, viewport))
                focused.Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The media of the nearest post with media before (-1) or after (+1) the selected one (stage ‹ ›, r87).</summary>
    internal IReadOnlyList<GalleryEntry>? MediaPostEntries(int direction, out string? postId)
    {
        postId = null;
        if (direction == 0) return null;
        int start = SelectedIndex;
        for (int i = start + Math.Sign(direction); i >= 0 && i < _items.Count; i += Math.Sign(direction))
        {
            if (_thumbnails?.GetValueOrDefault(_items[i].Id) is not { Count: > 0 } entries) continue;
            postId = _items[i].Id;
            return entries;
        }
        return null;
    }

    internal bool HasMediaPost(int direction) => MediaPostEntries(direction, out _) != null;

    internal bool TryRevealPost(string id, GalleryEntryKey? media = null)
    {
        CancelViewportRestore();
        int index = FindIndex(id);
        if (index < 0) return false;
        _revealedTarget = (id, media);
        _inlineMediaSelection = media;
        InspectorRecentPost post = _items[index];
        if (SplitMode) SelectSplitPost(post);
        else
        {
            SelectedItem = post;
            if (post.Id != _openingPostId) Expand(post, reveal: true);
            if (!_replies.ContainsKey(post.Id)) PostOpened?.Invoke(post.Id);
        }
        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost realized && realized.Id == post.Id)
            {
                row.ApplyRevealedMedia();
                row.RefreshActions();
            }
        RevealPostAtIndex(index, post.Id);
        return true;
    }

    private void RevealPostAtIndex(int index, string postId)
    {
        _revealingPost = true;
        try { ScrollIntoView(index); }
        finally { _revealingPost = false; }
        QueueRevealedPostCheck(postId);
    }

    private void QueueRevealedPostCheck(string postId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_revealedTarget is not { } target || target.PostId != postId || !IsEffectivelyVisible) return;
            int current = FindIndex(postId);
            if (current < 0) return;
            _revealingPost = true;
            try
            {
                if (ContainerFromIndex(current) is not ListBoxItem { IsEffectivelyVisible: true }
                    || ScrollPresenter() is { } checkViewport && ContainerFromIndex(current) is ListBoxItem checkItem
                        && !IsInViewport(checkItem, checkViewport))
                    ScrollIntoView(current);
                if (_outerScroll is { } scroll && ScrollPresenter() is { } viewport
                    && ContainerFromIndex(current) is ListBoxItem { IsEffectivelyVisible: true } item
                    && item.TranslatePoint(default, viewport) is { } top)
                {
                    double bottom = top.Y + item.Bounds.Height;
                    if (top.Y < -0.5 || (top.Y > 0.5 && bottom > scroll.Viewport.Height + 0.5))
                        scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, scroll.Offset.Y + top.Y));
                }
            }
            finally { _revealingPost = false; }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Saved media are action targets. Only images and videos get inline previews.</summary>
    internal void SetThumbnails(IReadOnlyDictionary<string, IReadOnlyList<GalleryEntry>>? entries)
    {
        if (ReferenceEquals(_actionEntries, entries)) return;
        _actionEntries = entries;
        _thumbnails = entries?.ToDictionary(pair => pair.Key, pair => pair.Value.All(IsPreview)
            ? pair.Value : pair.Value.Where(IsPreview).ToArray(), StringComparer.Ordinal);
        foreach (Row row in _realized) row.RefreshImage();
        if (SplitMode || Classes.Contains("downloads-posts")) NotifyCurrentPost();
        if (entries != null && _revealedTarget is { } revealed) QueueRevealedPostCheck(revealed.PostId);
        if (entries == null) CancelPreload();
        else UpdatePreload();

        static bool IsPreview(GalleryEntry entry) => entry.Kind is SavedMediaKind.Image or SavedMediaKind.Video;
    }

    internal void LocalizeActions()
    {
        foreach (Row row in _realized) row.LocalizeActions();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (paused) _requestedReplies.Clear();
        UpdateReplyViewport();
        foreach (Row row in _realized) row.RefreshImage();
        UpdatePreload();
    }

    // MR-03: only the post after the opened one is preloaded, and only its first image. The bitmap is handed to that
    // post's media slot when it opens; selection changes, collapse and detach release it without touching the list virtualization.
    internal void PreloadAfterSplitFollow() => Dispatcher.UIThread.Post(UpdatePreload, DispatcherPriority.Loaded);

    private void UpdatePreload()
    {
        if (CompactReplies) return;
        CancelPreload(keepReady: SplitMode && !_paused);
        if (_paused || OpenPostId is not { } open || _posts is not { } posts) return;
        int index = -1;
        for (int i = 0; i < posts.Count; i++)
            if (posts[i].Id == open) { index = i; break; }
        if (index < 0 || index + 1 >= posts.Count) return;
        InspectorRecentPost next = posts[index + 1];
        if (_thumbnails?.GetValueOrDefault(next.Id) is not { Count: > 0 } entries) return;
        if (entries[0].Kind != SavedMediaKind.Image || PreviewAllowed?.Invoke(entries[0]) == false) return;
        (Size box, double scaling) = PreloadBox(entries);
        CancellationTokenSource request = new();
        _preload = request;
        OpenActions.Start(() => PreloadNextAsync(entries[0], box, scaling, request), "inspector.post-media-preload");
    }

    private (Size Box, double Scaling) PreloadBox(IReadOnlyList<GalleryEntry> entries)
    {
        if (SplitMode && SplitMediaViewport?.Invoke() is { Width: > 0, Height: > 0 } viewport)
            return (viewport, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        (double maxHeight, int strip) = MediaLimits(WorkspaceMetrics.InputHeight);
        double width = Bounds.Width > 0 && double.IsFinite(Bounds.Width) ? Bounds.Width : Config.DownloadsInspectorDockWidthDefault;
        double?[] aspects = entries.Select(entry => InspectorPostMediaLayout.Aspect(entry.Attachment?.Width, entry.Attachment?.Height)).ToArray();
        if (InspectorPostMediaLayout.InlineAspect(aspects[0], video: false) > 1)
            width = InspectorPostMediaLayout.PostLandscapeWidth(width);
        IReadOnlyList<InspectorMediaCell> cells = InspectorPostMediaLayout.ArrangeInline(aspects, width, maxHeight, strip,
            index => entries[index].Kind == SavedMediaKind.Video);
        Size box = cells.Count > 0 ? cells[0].Bounds.Size : new Size(width, maxHeight);
        return (box, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private async Task PreloadNextAsync(GalleryEntry entry, Size box, double scaling, CancellationTokenSource request)
    {
        CancellationToken token = request.Token;
        try
        {
            GalleryDecodeRequest.Fit fit = InspectorPostMedia.Request(box, scaling);
            int maximumPixels = _maximumPreviewPixels;
            (Bitmap bitmap, GalleryImageInfo info) = await _previewGate.RunAsync(ThumbnailDecodePriority.Prefetch,
                () => Task.Run(() => GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry, fit, maximumPixels, token), token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_preload, request) || PreviewAllowed?.Invoke(entry) == false
                || !PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.InspectorInline, direct: PreviewPixelBudget.IsDirect(bitmap)))
            {
                GalleryImageCache.Shared.Release(bitmap);
                return;
            }
            if (_preloaded is { } previous) ReleasePreloaded(previous);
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
            ReleasePreloaded(preloaded);
            _preloaded = null;
            return null;
        }
        PreviewPixelBudget.Shared.Withdraw(preloaded.Bitmap, PreviewOwner.InspectorInline);
        _preloaded = null;
        return preloaded;
    }

    private void CancelPreload(bool keepReady = false)
    {
        _preload?.Cancel();
        _preload?.Dispose();
        _preload = null;
        if (keepReady || _preloaded == null) return;
        ReleasePreloaded(_preloaded);
        _preloaded = null;
    }

    private static void ReleasePreloaded(InspectorPostMediaPreload preload)
    {
        PreviewPixelBudget.Shared.Withdraw(preload.Bitmap, PreviewOwner.InspectorInline);
        GalleryImageCache.Shared.Release(preload.Bitmap);
    }

    private int ImageCount(InspectorRecentPost post) => _thumbnails?.GetValueOrDefault(post.Id)?.Count ?? 0;

    private void SetRowAutomation(Control owner, InspectorRecentPost post)
    {
        owner.Classes.Set("media-post-opening", CompactReplies && post.Id == _openingPostId);
        AutomationProperties.SetName(owner, post.AccessibleName);
        // MR-04: rows carry no tooltip (it covered the list while reading). Screen readers get the keys and the full date as help text.
        int images = ImageCount(post);
        if (!SplitMode && Classes.Contains("downloads-posts")) images = Math.Min(images, 1);
        string help = CompactReplies
            ? IsPostExpanded(post.Id) ? Texts.T("media.post.read") : Texts.T("detail.replyShow", post.ReplyNumber?.TrimStart('#'))
            : post.Id == _openingPostId ? InspectorPostKeys.OpeningRowHelp(images)
            : SplitMode ? InspectorPostKeys.SplitRowHelp(images) : InspectorPostKeys.RowHelp(IsPostExpanded(post.Id), images);
        if (post.PostedFull.Length > 0) help += " · " + post.PostedFull;
        AutomationProperties.SetHelpText(owner, help);
    }

    private int FindIndex(string? id, int start = 0)
    {
        if (id == null) return -1;
        for (int i = start; i < _items.Count; i++)
            if (_items[i].Id == id) return i;
        return -1;
    }

    private InspectorRecentPost? Find(string? id) => FindIndex(id) is int index && index >= 0 ? _items[index] : null;

    private static Row? RowOf(ListBoxItem item) => item.Content as Row;

    /// <summary>
    /// The one opened reply (null or the opening post folds it). An opened reply is selected too, the rows of the old and new reply are refreshed,
    /// and an opened reply is scrolled to the top of the visible list when it would otherwise reach past an edge.
    /// </summary>
    private void Expand(InspectorRecentPost? post, bool reveal = false, bool manual = false)
    {
        string? previous = _expandedReply;
        string? next = post?.Id == _openingPostId ? null : post?.Id;
        if (next == previous) return;
        _expandedReply = next;
        _manuallyExpandedReply = manual ? next : null;
        if (_nested is { } nested && nested.HostId == previous) _nested = null;
        HideQuotePreview();
        if (post != null && !ReferenceEquals(SelectedItem, post)) SelectedItem = post;
        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost reply && (reply.Id == next || reply.Id == previous)) row.RefreshExpansion();
        if (reveal && post != null && ContainerFromItem(post) is ListBoxItem item) RevealOpenPost(item);
        StateChanged?.Invoke();
        if (!SplitMode) Dispatcher.UIThread.Post(UpdatePreload, DispatcherPriority.Loaded);
        if (next != null && CanShowReplies(next)) RequestReplies(next);
    }

    /// <summary>MR-05: keep replies for the current projection even if the host has since folded.</summary>
    internal void SetReplies(string postId, InspectorReplyList replies)
    {
        if (FindIndex(postId) < 0) return;
        if (CanShowReplies(postId) && Classes.Contains("downloads-posts")) KeepSelectedViewportPosition();
        _replies[postId] = replies;
        RefreshHost(postId);
        if (_revealedTarget is { } revealed && revealed.PostId == postId) QueueRevealedPostCheck(postId);
    }

    /// <summary>
    /// MR-05: shows <paramref name="post"/> compactly inside the opened reply <paramref name="hostId"/>; the same post again, or null, closes it.
    /// Ignored when that reply is not open any more.
    /// </summary>
    internal void SetNested(string hostId, InspectorNestedPost? post)
    {
        if (!IsPostExpanded(hostId)) return;
        string? previous = _nested?.HostId;
        bool same = post != null && _nested is { } current && current.HostId == hostId && current.Post.Id == post.Id;
        _nested = post == null || same ? null : (hostId, post);
        HideQuotePreview();
        if (previous != null && previous != hostId) RefreshHost(previous);
        RefreshHost(hostId);
        if (_nested != null && Find(hostId) is { } host && ContainerFromItem(host) is ListBoxItem item) RevealOpenPost(item);
    }

    private void RefreshHost(string hostId)
    {
        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost reply && reply.Id == hostId) row.RefreshExpansion();
        StateChanged?.Invoke();
    }

    private void HideQuotePreview() => QuotePreviewDismissed?.Invoke();

    private void TogglePost(InspectorRecentPost post, ListBoxItem item)
    {
        if (SplitMode || post.Id == _openingPostId) SelectedItem = post;
        else
        {
            bool open = !IsPostExpanded(post.Id);
            Expand(open ? post : null, reveal: open, manual: open);
        }
        item.Focus();
    }

    /// <summary>Space opens a closed reply, toggles its current video or opens its current image in the gallery.</summary>
    private void Activate(InspectorRecentPost post, ListBoxItem item)
    {
        if (CompactReplies && post.Id != _openingPostId)
        {
            OpenPost(post, item);
            return;
        }
        bool split = SplitMode;
        if (!IsPostExpanded(post.Id)) TogglePost(post, item);
        else if (split ? SplitMediaToggleVideo?.Invoke() == true : RowOf(item)?.Media?.TryToggleCurrentVideo() == true) return;
        else if ((split ? SplitMediaCurrent?.Invoke() : RowOf(item)?.KeyboardMediaEntry(post)) is { } entry)
            MediaOpenRequested?.Invoke(entry, item);
    }

    internal bool FoldNestedPost()
    {
        if (!IsEffectivelyVisible || _nested is not { HostId: { } open }) return false;
        bool hadFocus = IsKeyboardFocusWithin;
        SetNested(open, null);
        if (hadFocus && Find(open) is { } post && ContainerFromItem(post) is ListBoxItem item) item.Focus();
        return true;
    }

    /// <summary>
    /// MR-04: Esc folds the opened reply (one step back) before the shell closes the details panel. False when no reply is open or the
    /// list is not in view.
    /// </summary>
    internal bool FoldOpenPost()
    {
        if (FoldNestedPost()) return true;
        if (!IsEffectivelyVisible || _expandedReply is not { } open || SplitMode) return false;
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
    internal bool FocusPosts(NavigationMethod method = NavigationMethod.Tab)
    {
        if (!IsEffectivelyVisible || ItemCount == 0) return false;
        int index = SelectedIndex >= 0 && SelectedIndex < ItemCount ? SelectedIndex : 0;
        SelectedIndex = index;
        IInputElement? origin = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (ScrollPresenter() is { } viewport && ContainerFromIndex(index) is ListBoxItem { IsEffectivelyVisible: true } row
            && IsInViewport(row, viewport) && row.Focus(method)) return true;
        // Bring an offscreen row into view before giving it the keyboard focus.
        _revealingPost = true;
        try { ScrollIntoView(index); }
        finally { _revealingPost = false; }
        Dispatcher.UIThread.Post(() =>
        {
            // The person moved on in the meantime: the focus is not taken away a second time.
            IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (!IsEffectivelyVisible || !(focused is null or TopLevel || ReferenceEquals(focused, origin)
                || focused is Visual inner && origin is Visual outer && outer.IsVisualAncestorOf(inner))
                || ContainerFromIndex(SelectedIndex) is not ListBoxItem late) return;
            late.Focus(method);
        }, DispatcherPriority.Loaded);
        return true;
    }

    /// <summary>The opened post scrolls to the top of the visible list, but only when it would otherwise reach past an edge.</summary>
    private void RevealOpenPost(ListBoxItem item)
    {
        if (item.DataContext is not InspectorRecentPost requested) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_outerScroll is not { } scroll || ScrollPresenter() is not { } viewport
                || !ReferenceEquals(item.DataContext, requested) || !IsPostExpanded(requested.Id)
                || !item.IsEffectivelyVisible || item.TranslatePoint(default, viewport) is not { } top) return;
            double bottom = top.Y + item.Bounds.Height;
            if (bottom <= 0 || top.Y >= scroll.Viewport.Height || (top.Y >= 0 && bottom <= scroll.Viewport.Height)) return;
            scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, scroll.Offset.Y + top.Y));
        }, DispatcherPriority.Loaded);
    }

    private void OpenPost(InspectorRecentPost post, ListBoxItem item)
    {
        SelectedItem = post;
        OpenRequested?.Invoke(post, item);
    }

    // MR-05: Tab through the stops of an opened reply (the row, then its own buttons), out of the list after the last one.
    private bool StepStop(Row row, ListBoxItem item, object? source, int direction)
    {
        IReadOnlyList<Control> stops = row.TabStops();
        int at = -1;
        for (int i = 0; i < stops.Count; i++)
        {
            if (ReferenceEquals(stops[i], source)
                || (source is Visual visual && stops[i] is ListBoxItem && stops[i].FindAncestorOfType<PostMediaFilmstrip>() is { } strip
                    && (ReferenceEquals(visual, strip) || strip.IsVisualAncestorOf(visual))))
                at = i;
        }
        if (direction > 0)
        {
            for (int i = at + 1; i < stops.Count; i++)
                if (FocusStop(stops[i], KeyModifiers.None)) return true;
            return TabOut?.Invoke() == true;
        }
        for (int i = at - 1; i >= 0; i--)
            if (FocusStop(stops[i], KeyModifiers.Shift)) return true;
        return FocusStop(item, KeyModifiers.Shift);
    }

    private static bool FocusStop(Control control, KeyModifiers modifiers)
    {
        if (!control.Focus(NavigationMethod.Tab, modifiers)) return false;
        control.BringIntoView();
        return true;
    }

    private void OnRecentKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || MediaStageBar.IsPositionEditor(e.Source) && e.Key != Key.Tab) return;
        _revealedTarget = null;
        HideQuotePreview();
        // The follow flag belongs to one key (it is cleared again when this key's route ends).
        _followSelection = false;
        if (e.Source is Visual source && source.FindAncestorOfType<ReaderPostItem>(includeSelf: true) is { } item
            && item.DataContext is InspectorRecentPost post)
        {
            bool open = IsPostExpanded(post.Id);
            bool opening = post.Id == _openingPostId;
            bool inFilmstrip = source.FindAncestorOfType<PostMediaFilmstrip>(includeSelf: true) != null;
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
                case (Key.Escape, KeyModifiers.None) when _nested?.HostId == post.Id || open && !opening && !SplitMode:
                    e.Handled = true;
                    if (_nested?.HostId == post.Id) SetNested(post.Id, null);
                    else Expand(null);
                    item.Focus();
                    return;
                // Left and Right switch between the images of the opened reply (MR-04).
                case (Key.Left, KeyModifiers.None) when (open || SplitMode) && onRow:
                case (Key.Right, KeyModifiers.None) when (open || SplitMode) && onRow:
                    e.Handled = true;
                    int delta = e.Key == Key.Right ? 1 : -1;
                    if (SplitMode) SplitMediaStep?.Invoke(delta);
                    else RowOf(item)?.Media?.Step(delta);
                    return;
                case (Key.Tab, KeyModifiers.None):
                    // MR-04/05: Tab steps through the opened reply's own stops (quoted post's close button, "Replies", the reader button) and
                    // leaves the list from the last one toward the tabs of the panel. A closed row offers its thumbnail before leaving.
                    if (!open && RowOf(item) is { } closed && !closed.HasVisibleReplies)
                        e.Handled = onRow && closed.NumberFocusTarget is { } number && FocusStop(number, KeyModifiers.None)
                            || !ReferenceEquals(e.Source, closed.ThumbnailFocusTarget)
                            && closed.ThumbnailFocusTarget is { } thumbnail && FocusStop(thumbnail, KeyModifiers.None)
                            || TabOut?.Invoke() == true;
                    else if (RowOf(item) is { } opened) e.Handled = StepStop(opened, item, e.Source, 1);
                    return;
                case (Key.Tab, KeyModifiers.Shift) when !onRow && RowOf(item) is { } back:
                    e.Handled = StepStop(back, item, e.Source, -1);
                    return;
            }
            // Home and End stay with the post filmstrip while it holds keyboard focus.
            if (inFilmstrip && e.Key is Key.Home or Key.End) return;
            // Follow mode (MR-04): the list's own navigation moves the selection; OnRecentSelectionChanged moves the opening with it.
            if (!CompactReplies && _expandedReply != null && e.KeyModifiers == KeyModifiers.None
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
    }

    // The end of the key's route, after the list's own navigation ran: the follow flag never outlives its key.
    private void OnRecentKeyDone(object? sender, KeyEventArgs e) => _followSelection = false;

    // A click moves the selection on its own (the header of a row folds and unfolds); it never follows a stale flag.
    private void OnRecentPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _revealedTarget = null;
        _followSelection = false;
        HideQuotePreview();
    }

    private sealed class Row : Panel, IDisposable
    {
        private const int CompactThumbnailSize = 44;
        private int _thumbnailSize;
        private int ThumbnailSize => _thumbnailSize;
        private bool IsOpeningPost => DataContext is InspectorRecentPost post && _owner.IsOpeningPost(post.Id);
        private const double Space2 = WorkspaceMetrics.Space2;
        private readonly InspectorRecentPostList _owner;
        private readonly TextBlock _date = DateText();
        private static TextBlock DateText() => new()
        {
            Classes = { "workspace-meta", "media-post-small", "tnum" },
            TextWrapping = TextWrapping.NoWrap, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, IsVisible = false
        };

        private static void ShowDate(TextBlock date, string? text, string? full)
        {
            date.Text = text;
            date.IsVisible = !string.IsNullOrEmpty(text);
            ToolTip.SetTip(date, string.IsNullOrEmpty(full) ? null : full);
        }

        private readonly TextBlock _metadata = new() { TextWrapping = TextWrapping.NoWrap, Classes = { "workspace-meta", "inspector-recent-meta" }, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly InlineLinkText _number = new()
        {
            Name = "RecentPostNumber", TextWrapping = TextWrapping.NoWrap, MaxLines = 1, Classes = { "workspace-status-active", "media-post-small" }, FontWeight = FontWeight.SemiBold
        };
        private readonly TextBlock _excerpt = new() { Name = "RecentPostExcerpt", TextWrapping = TextWrapping.Wrap, MaxLines = Config.InspectorExcerptLinesDefault, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _thumbnailFrame = new()
        {
            ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, IsVisible = false
        };
        private readonly ImageBrush _thumbnail = new() { Stretch = Stretch.UniformToFill };
        private readonly Border _thumbnailPicture;
        private readonly Grid _thumbnailHost = new();
        private ArchiveFavoriteButton? _thumbnailFavorite;
        private Panel? _thumbnailPixels;
        private LocalPreviewPresentation? _localPreview;
        private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
        private readonly Panel _disclosure = new()
        {
            Name = "RecentPostDisclosure", VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        private readonly PostSummary _summary;
        private readonly StackPanel _summaryText;
        private readonly Control _summaryHeader;
        private InspectorReplyList? _shownReplies;
        private string? _shownRepliesHostId;
        private int _shownRepliesVersion = -1;
        private string? _shownRepliesLanguage;
        private Button? _repliesToggle;
        private Button? _repliesMoreButton;
        private PostDetails? _details;
        private readonly Action _resetThumbnailViewport;
        private double TextInset => DownloadsPosts && _thumbnailFrame.IsVisible ? ThumbnailSize + WorkspaceMetrics.Space12 : 0;
        private bool FlowRepliesBesideImage => TextInset > 0 && _details is { Nested.IsVisible: false } && Media?.IsVisible != true
            && _owner._postsLayout.SideRepliesEnabled
            && _textWidth >= _owner._postsLayout.SidePostTextMinWidth + _owner._postsLayout.SideReplyMinWidth
            && _textWidth - TextInset >= _owner._postsLayout.SidePostTextMinWidth;
        private bool _beside;
        private bool _repliesBeside;
        private double _mediaWidth, _textWidth, _detailsTop, _detailsBottom, _postChrome;
        private double _leftColumnWidth, _repliesColumnWidth, _repliesColumnLeft;
        internal bool RepliesBeside => _repliesBeside || _details?.Replies.HasReplyBeside == true;
        internal bool HasVisibleReplies => _details?.Replies.IsVisible == true;
        private double TextLeft => _mediaWidth + InspectorPostMediaLayout.PostColumnGap;
        private string? _actionsLanguage;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213", Justification = "LoadThumbnailAsync disposes the request after the decode has left its gate.")]
        private CancellationTokenSource? _pending;
        private GalleryEntry? _entry;
        private bool _inViewport, _thumbnailRequested;
        internal bool InViewport => _inViewport;
        private bool DownloadsPosts => _owner.Classes.Contains("downloads-posts");
        private bool ShowsInlineMedia => !DownloadsPosts && !_owner.SplitMode && DataContext is InspectorRecentPost post
            && _owner.IsPostExpanded(post.Id);
        private bool SharesSplitHeader => (_owner.SplitMode || DownloadsPosts)
            && DataContext is InspectorRecentPost post && _owner.IsPostExpanded(post.Id) && !ShowsInlineMedia;

        internal Row(InspectorRecentPostList owner)
        {
            _owner = owner;
            _thumbnailSize = owner.CompactReplies ? CompactThumbnailSize : WorkspaceMetrics.PostThumbnailEdge;
            Control summaryMeta = _metadata;
            _thumbnailFrame.Width = _thumbnailFrame.Height = ThumbnailSize;
            if (owner.CompactReplies) _thumbnailFrame.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
            if (owner.CompactReplies || owner.Classes.Contains("downloads-posts"))
            {
                _metadata.Classes.Add("media-post-small");
                _excerpt.Classes.Add("workspace-body-text");
                Grid meta = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4,
                    Children = { _number, _metadata, _date } };
                Grid.SetColumn(_date, 2);
                Grid.SetColumn(_metadata, 1);
                summaryMeta = meta;
            }
            var summaryText = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { summaryMeta, _excerpt } };
            _disclosure.Children.Add(_chevron);
            _summaryText = summaryText;
            _summaryHeader = summaryMeta;
            _thumbnailFrame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
            _thumbnailFrame[!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
            _thumbnailPicture = new() { Name = "RecentPostThumbnail", Background = _thumbnail, IsHitTestVisible = false };
            _thumbnailHost.Children.Insert(0, _thumbnailPicture);
            _thumbnailFrame.Child = _thumbnailHost;
            _summary = new PostSummary(this)
            {
                Name = "RecentPostSummary",
                ColumnDefinitions = owner.CompactReplies || DownloadsPosts ? new("Auto,*,Auto") :
                    new ColumnDefinitions { new ColumnDefinition(new GridLength(ThumbnailSize)), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                Background = Brushes.Transparent,
                ColumnSpacing = owner.CompactReplies ? WorkspaceMetrics.IconTextGap : WorkspaceMetrics.Space12, Cursor = PointerCursors.Hand,
                Children = { _thumbnailFrame, summaryText, _disclosure }
            };
            Grid.SetColumn(summaryText, 1);
            Grid.SetColumn(_disclosure, 2);
            _summary.Tapped += OnSummaryTapped;
            _summary.DoubleTapped += OnSummaryDoubleTapped;
            if (owner.CompactReplies || DownloadsPosts)
            {
                _thumbnailFrame.IsHitTestVisible = true;
                _thumbnailFrame.Tapped += (_, e) =>
                {
                    if (e.Handled || _entry is not { } entry || e.Source is Visual source
                        && (_thumbnailFavorite?.IsVisualAncestorOf(source) == true || ReferenceEquals(source, _thumbnailFavorite))) return;
                    e.Handled = true;
                    OpenThumbnail(entry);
                };
            }
            _metadata[!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.LineHeight.Small");
            _excerpt[!TextBlock.LineHeightProperty] = new DynamicResourceExtension("Workspace.LineHeight.Body");
            _metadata.PropertyChanged += (_, e) => { if (e.Property == TextBlock.LineHeightProperty) RefreshSummaryHeight(); };
            _excerpt.PropertyChanged += (_, e) => { if (e.Property == TextBlock.LineHeightProperty) RefreshSummaryHeight(); };
            AutomationProperties.SetAccessibilityView(_disclosure, AccessibilityView.Raw);
            _resetThumbnailViewport = ThumbnailViewport.Track(this, visible =>
            {
                if (_inViewport == visible) return;
                _inViewport = visible;
                Media?.SetInViewport(visible);
                _owner.UpdateReplyViewport();
                RefreshThumbnail();
            });

            bool ThumbnailCurrent(GalleryEntry entry) => !_owner._paused && ReferenceEquals(_entry, entry)
                && _thumbnailFrame.IsEffectivelyVisible && _owner.PreviewAllowed?.Invoke(entry) != false;
            void OpenThumbnail(GalleryEntry entry)
            {
                if (ThumbnailCurrent(entry) && _owner.PreviewAllowed?.Invoke(entry) != false && Item is { } item)
                    _owner.MediaOpenRequested?.Invoke(entry, item);
            }
            _thumbnailFrame.Focusable = true;
            _thumbnailFrame.KeyDown += (_, e) =>
            {
                if (!ItemActivation.IsPrimaryKey(e) || _entry is not { } entry) return;
                e.Handled = true;
                OpenThumbnail(entry);
            };
            ContextMenuHost.InstallForMedia(_thumbnailFrame, () => _entry is { } entry
                ? _owner.MediaMenuFactory?.Invoke(entry, _thumbnailFrame, () => ThumbnailCurrent(entry),
                    () => OpenThumbnail(entry), Item is { DataContext: InspectorRecentPost post } item ? () => _owner.OpenPost(post, item) : null)
                    ?? InspectorPreviewActions.MediaMenu(entry, _thumbnailFrame, () => ThumbnailCurrent(entry), () => OpenThumbnail(entry))
                : null);
            _thumbnailFrame.AddHandler(DoubleTappedEvent, (_, e) =>
            {
                if (_entry is not { } entry) return;
                e.Handled = true;
                OpenThumbnail(entry);
            }, RoutingStrategies.Bubble);
            Children.Add(_summary);
        }

        private PostDetails CreateDetails()
        {
            Button read = InspectorPreviewActions.Button("RecentPostRead", InspectorPreviewAction.Reader, () =>
            {
                if (DataContext is InspectorRecentPost post && Item is { } item) _owner.OpenPost(post, item);
            });
            Button gallery = InspectorPreviewActions.Button("RecentPostGallery", InspectorPreviewAction.Gallery,
                () => InvokeAction(InspectorPreviewAction.Gallery));
            Button queue = InspectorPreviewActions.Button("RecentPostQueue", InspectorPreviewAction.Queue,
                () => InvokeAction(InspectorPreviewAction.Queue));
            PostDetails details = new(this)
            {
                Name = "RecentPostDetails", Spacing = WorkspaceMetrics.Space8, IsVisible = false,
                Read = read, Gallery = gallery, Queue = queue
            };
            if (_owner.CompactReplies || DownloadsPosts) details.Body.Classes.Add("workspace-body-text");
            AutomationProperties.SetLabeledBy(details.Body, _metadata);
            ReaderBodyTextBlock.SetFoldThresholdLines(details.Body, ReaderDisplayLimits.FoldLinesMaximum);
            details.Body.QuoteInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.QuoteInvoked?.Invoke(e, item);
            };
            details.Body.LinkInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.LinkInvoked?.Invoke(e, item);
            };
            details.Body.QuoteHover += (_, e) => _owner.QuoteHovered?.Invoke(e, details.Body);
            ReaderBodyTextBlock.SetFoldThresholdLines(details.NestedBody, ReaderDisplayLimits.FoldLinesMaximum);
            details.NestedBody.QuoteInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.QuoteInvoked?.Invoke(e, item);
            };
            details.NestedBody.QuoteHover += (_, e) => _owner.QuoteHovered?.Invoke(e, details.NestedBody);
            details.NestedBody.LinkInvoked += (_, e) =>
            {
                if (Item is { } item) _owner.LinkInvoked?.Invoke(e, item);
            };
            details.NestedOpen.Click += (_, e) =>
            {
                e.Handled = true;
                if (_owner._nested is { } shown && Item is { } item) _owner.NestedReaderRequested?.Invoke(shown.Post.Id, item);
            };
            details.NestedClose.Click += (_, e) =>
            {
                e.Handled = true;
                if (DataContext is InspectorRecentPost post && Item is { } item)
                {
                    _owner.SetNested(post.Id, null);
                    item.Focus();
                }
            };
            details.Nested.Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space2, 0, WorkspaceMetrics.Space2);
            details.Nested.BorderThickness = new Thickness(WorkspaceMetrics.Space2, 0, 0, 0);
            details.Nested[!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Accent");
            details.NestedMeta.Classes.Add("tnum");
            var nestedHeader = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = WorkspaceMetrics.Space4,
                Children = { details.NestedMeta, details.NestedOpen, details.NestedClose }
            };
            Grid.SetColumn(details.NestedOpen, 1);
            Grid.SetColumn(details.NestedClose, 2);
            details.Nested.Child = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { nestedHeader, details.NestedBody } };
            AutomationProperties.SetLabeledBy(details.NestedBody, details.NestedMeta);
            details.Children.Add(details.Subject);
            if (!DownloadsPosts)
            {
                PostMediaView media = new()
                {
                    Name = "RecentPostMedia", IsVisible = false, FitInlineWidth = true,
                    AutoplayOnSwap = !_owner.CompactReplies
                };
                details.Media = media;
                media.SetInViewport(_inViewport);
                // MR-04: a click on an image of the opened reply shows the gallery at that image.
                media.OpenGalleryRequested += entry =>
                {
                    if (Item is { } item) _owner.MediaOpenRequested?.Invoke(entry, item);
                };
                media.OpenReaderRequested += _ =>
                {
                    if (DataContext is InspectorRecentPost post && Item is { } item) _owner.OpenPost(post, item);
                };
                media.MediaAction = (action, entry) =>
                {
                    if (Item is { DataContext: InspectorRecentPost post } item)
                        _owner.ActionRequested?.Invoke(action, post.Id, entry, item);
                };
                media.CanCopyPostLink = entry => entry.Post is { } post && _owner.CanCopyPostLink?.Invoke(post.PostId) == true;
                media.MediaMenuFactory = (entry, origin, current, openGallery, showInThread) =>
                    _owner.MediaMenuFactory?.Invoke(entry, origin, current, openGallery, showInThread);
                media.CurrentChanged += RefreshActions;
                media.SelectedIndexChanged += _ =>
                {
                    if (_owner._inlineMediaSelection is { } selected && media.Current is { } current
                        && selected.PostId == current.EntryKey.PostId)
                        _owner._inlineMediaSelection = current.EntryKey;
                };
                details.Children.Add(media);
            }
            details.MoreMenu = new ContextMenuHost(details.More, BuildMoreMenu, toggle: true);
            details.More.Click += (_, e) =>
            {
                e.Handled = true;
                if (DataContext is not InspectorRecentPost post || Item is not { } item || !_owner.IsPostExpanded(post.Id)) return;
                GalleryEntry? entry = ActionEntry(post);
                bool canCopy = _owner.CanCopyPostLink?.Invoke(post.Id) == true;
                if (InspectorPreviewActions.SingleSecondary(canCopy, entry != null) is { } action)
                    _owner.ActionRequested?.Invoke(action, post.Id, entry, item);
                else details.MoreMenu.Activate();
            };
            // Label priority follows child order (K1 Reader, K2 Gallery, K3 Queue, More icon only).
            details.Actions = new()
            {
                Name = "RecentPostActions", IsVisible = false,
                Children = { details.Read, details.Gallery, details.Queue, details.More }
            };
            details.Children.Add(details.Body);
            details.Children.Add(details.Nested);
            details.Children.Add(details.Replies);
            details.Children.Add(details.Actions);
            details.Children.Add(details.ReplyHeading);
            return details;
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
            ReleaseThumbnail();
            _entry = null;
            Media?.Release();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            _details?.MoreMenu.Close();
            if (!_owner._realized.Contains(this)) return;
            _owner.HideQuotePreview();
            _resetThumbnailViewport();
            RefreshPost();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.PostRowMeasure);
            double width = availableSize.Width;
            UpdateThumbnailSize(width);
            if (_details is not { IsVisible: true } details)
            {
                if (_beside || _repliesBeside) _summary.InvalidateMeasure();
                _beside = _repliesBeside = false;
                _textWidth = width;
                _summary.Measure(availableSize.WithHeight(double.PositiveInfinity));
                return _summary.DesiredSize;
            }

            PostMediaView? media = details.Media;
            var previous = (_beside, _repliesBeside, _mediaWidth, _textWidth, _leftColumnWidth, _repliesColumnWidth, _repliesColumnLeft, _postChrome);
            bool beside = !_owner.SplitMode && media is { IsVisible: true } && ReferenceEquals(DataContext, _owner.SelectedItem)
                && InspectorPostMediaLayout.PostTextBeside(width, _beside);
            if (beside != _beside) _summary.InvalidateMeasure();
            _beside = beside;
            if (media != null) media.InlineRowWidth = width;
            _mediaWidth = beside ? media!.InlineColumnWidth(InspectorPostMediaLayout.PostMediaColumnLimit(width),
                _owner.VisibleHeight) : width;

            bool repliesBeside = false;
            double leftColumnWidth = width;
            double replyColumnWidth = 0;
            double replyColumnLeft = 0;
            if (DownloadsPosts && TextInset == 0 && !beside && details.Replies.IsVisible && DataContext is InspectorRecentPost post)
            {
                bool hasSubject = details.Subject.IsVisible;
                SideReplyPlacement candidate = DownloadsPostsLayoutRules.EvaluateSideReplies(
                    width,
                    TextInset,
                    _owner._openingMediaWidth,
                    post.ExpandedText,
                    hasSubject,
                    hasReplies: true,
                    hasNested: details.Nested.IsVisible,
                    showsInlineMedia: media?.IsVisible == true,
                    _owner._postsLayout);
                if (candidate.Allowed)
                {
                    _summary.Measure(new Size(candidate.LeftColumnWidth, double.PositiveInfinity));
                    bool headerFits = HeaderFitsSingleLine(candidate.LeftTextWidth);
                    int renderedLines = 0;
                    bool bodyOverflows = false;
                    if (hasSubject)
                    {
                        details.Subject.Measure(new Size(candidate.LeftTextWidth, double.PositiveInfinity));
                        if (details.Subject.DesiredSize.Width > candidate.LeftTextWidth + 0.5) bodyOverflows = true;
                    }
                    if (details.Body.IsVisible)
                    {
                        details.Body.Measure(new Size(candidate.LeftTextWidth, double.PositiveInfinity));
                        renderedLines = Math.Max(details.Body.LineCount, details.Body.TextLayout.TextLines.Count);
                        if (details.Body.DesiredSize.Width > candidate.LeftTextWidth + 0.5) bodyOverflows = true;
                    }
                    else if (_excerpt.IsVisible)
                    {
                        bool collapsed = _excerpt.TextLayout.TextLines.Any(line => line.HasCollapsed);
                        renderedLines = _excerpt.TextLayout.TextLines.Count + (collapsed ? 1 : 0);
                        if (_excerpt.DesiredSize.Width > candidate.LeftTextWidth + 0.5) bodyOverflows = true;
                    }
                    if (DownloadsPostsLayoutRules.FitsSidePostMeasurement(renderedLines, hasSubject, bodyOverflows, headerFits, _owner._postsLayout))
                    {
                        repliesBeside = true;
                        leftColumnWidth = candidate.LeftColumnWidth;
                        replyColumnWidth = candidate.ReplyColumnWidth;
                        replyColumnLeft = candidate.ReplyColumnLeft;
                    }
                }
            }
            if (repliesBeside != _repliesBeside) _summary.InvalidateMeasure();
            _repliesBeside = repliesBeside;
            _leftColumnWidth = leftColumnWidth;
            _repliesColumnWidth = replyColumnWidth;
            _repliesColumnLeft = replyColumnLeft;

            _textWidth = beside ? Math.Min(width - TextLeft, InspectorPostMediaLayout.PostReadingWidth(details.Body.FontSize))
                : repliesBeside ? leftColumnWidth : width;
            bool compactOpening = _owner.CompactReplies && !_summary.IsVisible;
            if (!repliesBeside)
                _summary.Measure(new Size(_textWidth, double.PositiveInfinity));
            double stackedGap = DownloadsPosts && details.Replies.IsVisible && !SharesSplitHeader
                ? DownloadsPostsLayoutRules.StackedReplyTopGap
                : WorkspaceMetrics.Space8;
            _detailsTop = repliesBeside ? 0
                : SharesSplitHeader ? _summaryHeader.DesiredSize.Height + _summaryText.Spacing
                : FlowRepliesBesideImage && details.Replies.IsVisible ? _summaryText.DesiredSize.Height + WorkspaceMetrics.Space8
                : beside ? 0 : _summary.DesiredSize.Height + (!compactOpening ? stackedGap : 0);
            _detailsBottom = !compactOpening && !SharesSplitHeader && !repliesBeside ? Space2 : 0;
            ListBoxItem? item = Item;
            _postChrome = (beside || repliesBeside ? _summary.DesiredSize.Height : _detailsTop) + _detailsBottom
                + (item?.Padding.Top ?? 0) + (item?.Padding.Bottom ?? 0)
                + (item?.BorderThickness.Top ?? 0) + (item?.BorderThickness.Bottom ?? 0);
            if (previous != (_beside, _repliesBeside, _mediaWidth, _textWidth, _leftColumnWidth, _repliesColumnWidth, _repliesColumnLeft, _postChrome))
                details.InvalidateMeasure();
            details.Measure(new Size(width, double.PositiveInfinity));
            double contentHeight = Math.Max(_summary.DesiredSize.Height, _detailsTop + details.DesiredSize.Height);
            return new Size(Math.Max(_summary.DesiredSize.Width, details.DesiredSize.Width), contentHeight + _detailsBottom);
        }

        private bool HeaderFitsSingleLine(double leftTextWidth)
        {
            if (leftTextWidth <= 0) return false;
            double lineHeight = double.IsFinite(_metadata.LineHeight) && _metadata.LineHeight > 0 ? _metadata.LineHeight : 18;
            if (_summaryHeader.DesiredSize.Height > lineHeight * 1.5) return false;
            if (_number.TextLayout.TextLines.Count > 1 || _number.TextLayout.TextLines.Any(line => line.HasCollapsed)) return false;
            if (_date.IsVisible && (_date.TextLayout.TextLines.Count > 1 || _date.TextLayout.TextLines.Any(line => line.HasCollapsed))) return false;
            double fixedWidth = _number.DesiredSize.Width
                + (_date.IsVisible ? _date.DesiredSize.Width + WorkspaceMetrics.Space4 : 0)
                + (!string.IsNullOrEmpty(_metadata.Text) ? WorkspaceMetrics.Space4 + 24 : 0);
            return fixedWidth <= leftTextWidth + 0.5;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double headerHeight = _summary.DesiredSize.Height;
            double summaryX = _beside ? TextLeft : 0;
            double summaryWidth = _beside ? _textWidth : _repliesBeside ? _leftColumnWidth : finalSize.Width;
            _summary.Arrange(new Rect(summaryX, 0, summaryWidth, headerHeight));
            if (_details is { IsVisible: true } details)
                details.Arrange(new Rect(0, _detailsTop, finalSize.Width, details.DesiredSize.Height));
            return finalSize;
        }

        // The metadata keeps the thumbnail inset in the list. Beside an open image it starts at the text column.
        private void UpdateThumbnailSize(double width)
        {
            if (_owner.CompactReplies) return;
            int edge = DownloadsPosts && width < _owner._compactThumbnailBelow
                ? WorkspaceMetrics.PostThumbnailEdge
                : ReaderDisplayPreferences.PostPreviewEdge(IsOpeningPost ? _owner._openingMediaWidth : _owner._thumbnailWidth, width, 220);
            _thumbnail.Stretch = IsOpeningPost ? Stretch.Uniform : Stretch.UniformToFill;
            if (edge == ThumbnailSize) return;
            _thumbnailSize = edge;
            _thumbnailFrame.Width = _thumbnailFrame.Height = edge;
            if (!DownloadsPosts) _summary.ColumnDefinitions[0].Width = new GridLength(edge);
            RefreshSummaryHeight();
            ReleaseThumbnail();
            if (_inViewport && _entry != null) Dispatcher.UIThread.Post(RefreshThumbnail, DispatcherPriority.Background);
        }

        private sealed class PostSummary(Row row) : Grid
        {
            protected override Size MeasureOverride(Size availableSize)
            {
                if (!row._beside) return base.MeasureOverride(availableSize);
                Control text = Children[1];
                row._disclosure.Measure(availableSize);
                double disclosureWidth = row._disclosure.DesiredSize.Width;
                double gap = row._disclosure.IsVisible ? ColumnSpacing : 0;
                text.Measure(new Size(Math.Max(0, availableSize.Width - disclosureWidth - gap), availableSize.Height));
                return new Size(text.DesiredSize.Width + gap + disclosureWidth,
                    Math.Max(text.DesiredSize.Height, row._disclosure.DesiredSize.Height));
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                if (!row._beside) return base.ArrangeOverride(finalSize);
                double disclosureWidth = row._disclosure.DesiredSize.Width;
                double gap = row._disclosure.IsVisible ? ColumnSpacing : 0;
                double disclosureLeft = Math.Max(0, finalSize.Width - disclosureWidth);
                Children[1].Arrange(new Rect(0, 0, Math.Max(0, disclosureLeft - gap), finalSize.Height));
                row._disclosure.Arrange(new Rect(disclosureLeft, 0, disclosureWidth, finalSize.Height));
                return finalSize;
            }
        }

        private sealed class PostDetails(Row row) : StackPanel
        {
            internal readonly TextBlock ReplyHeading = new()
            {
                Classes = { "workspace-meta" }, Margin = new Thickness(0, WorkspaceMetrics.Space12, 0, 0), IsVisible = false
            };
            // The text of an opened reply is the reader's own block: quotes are links, spoilers follow the display setting.
            // It never scrolls inside the row (the list scrolls), so an opened post is complete.
            internal readonly TextBlock Subject = new()
            {
                Name = "RecentPostSubject", Classes = { "card-title" }, TextWrapping = TextWrapping.Wrap, IsVisible = false
            };
            internal readonly ReaderBodyTextBlock Body = new() { Name = "RecentPostText", TextWrapping = TextWrapping.Wrap, Focusable = false, IsVisible = false };
            internal PostMediaView? Media { get; set; }
            internal readonly Button More = new() { Name = "RecentPostMore", Classes = { "panel-action" } };
            // MR-05: "Replies" (one button per answering post) and the one compact quoted post, both between the text and the reader button.
            internal readonly PostReplies Replies = new()
            {
                Name = "RecentPostReplies", IsVisible = false, Spacing = WorkspaceMetrics.Space8
            };
            internal readonly Border Nested = new() { Name = "RecentPostNested", IsVisible = false };
            internal readonly TextBlock NestedMeta = new() { Classes = { "workspace-meta" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            internal readonly ReaderBodyTextBlock NestedBody = new() { Name = "RecentPostNestedText", TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Focusable = false };
            internal Button NestedOpen { get; } = new() { Name = "RecentPostNestedOpen", Classes = { "ghost", "icon-only" }, Content = CommandBindings.NamedIcon("external-link", 14) };
            internal Button NestedClose { get; } = new() { Name = "RecentPostNestedClose", Classes = { "ghost", "icon-only" }, Content = CommandBindings.NamedIcon("x", 14) };
            internal required Button Read { get; init; }
            internal required Button Gallery { get; init; }
            internal required Button Queue { get; init; }
            internal ActionLabelRow Actions { get; set; } = null!;
            internal ContextMenuHost MoreMenu { get; set; } = null!;

            private double TextTop => row._beside && row._summary.IsVisible ? row._summary.DesiredSize.Height + Spacing : 0;

            private bool UsesFullWidth(Control child) => ReferenceEquals(child, Actions) || ReferenceEquals(child, Replies);
            private double Inset(Control child) =>
                row._beside || UsesFullWidth(child) || ReferenceEquals(child, Media) || ReferenceEquals(child, ReplyHeading)
                    ? 0 : row.TextInset;

            private double ChildGap(Control child, double gap) =>
                gap > 0 && row.DownloadsPosts && ReferenceEquals(child, Replies) && !row.FlowRepliesBesideImage
                    ? DownloadsPostsLayoutRules.StackedReplyTopGap
                    : gap;

            private double ChildTop(Control child, double top)
            {
                if (!UsesFullWidth(child) || row.TextInset <= 0) return top;
                if (row.FlowRepliesBesideImage && ReferenceEquals(child, Replies)) return top;
                double thumbGap = row.DownloadsPosts && ReferenceEquals(child, Replies)
                    ? DownloadsPostsLayoutRules.StackedReplyTopGap
                    : WorkspaceMetrics.Space8;
                return Math.Max(top, row.ThumbnailSize + thumbGap - row._detailsTop);
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                if (row._repliesBeside)
                {
                    Replies.SetImageFlow(0, 0);
                    double leftY = row.SharesSplitHeader
                        ? row._summaryHeader.DesiredSize.Height + row._summaryText.Spacing
                        : row._summary.DesiredSize.Height + Spacing;
                    double leftTextWidth = Math.Max(0, row._leftColumnWidth - row.TextInset);
                    double leftGap = 0;
                    bool hasLeftChild = false;
                    foreach (Control child in Children)
                    {
                        if (!child.IsVisible || ReferenceEquals(child, Replies)
                            || ReferenceEquals(child, Actions) || ReferenceEquals(child, Media))
                            continue;
                        hasLeftChild = true;
                        child.Measure(new Size(leftTextWidth, double.PositiveInfinity));
                        leftY += leftGap + child.DesiredSize.Height;
                        leftGap = Spacing;
                    }
                    double leftHeight = hasLeftChild
                        ? Math.Max(row._summary.DesiredSize.Height, leftY)
                        : row._summary.DesiredSize.Height;
                    Replies.Measure(new Size(Math.Max(0, row._repliesColumnWidth), double.PositiveInfinity));
                    double columnsHeight = Math.Max(leftHeight, Replies.DesiredSize.Height);
                    double totalHeight = columnsHeight;
                    if (Actions.IsVisible)
                    {
                        Actions.Measure(new Size(Math.Max(0, availableSize.Width), double.PositiveInfinity));
                        totalHeight = columnsHeight + Spacing + Actions.DesiredSize.Height;
                    }
                    return new Size(availableSize.Width, totalHeight);
                }

                // Measure the text and actions first so a stacked image can leave room for a short post.
                double width = 0, textHeight = TextTop, gap = 0;
                foreach (Control child in Children)
                {
                    if (!child.IsVisible || ReferenceEquals(child, Media)) continue;
                    double inset = Inset(child);
                    double top = ChildTop(child, textHeight + ChildGap(child, gap));
                    if (ReferenceEquals(child, Replies))
                        Replies.SetImageFlow(row.FlowRepliesBesideImage ? row.TextInset : 0,
                            Math.Max(0, row.ThumbnailSize - row._detailsTop - top));
                    child.Measure(new Size(Math.Max(0, row._textWidth - inset), double.PositiveInfinity));
                    width = Math.Max(width, inset + child.DesiredSize.Width);
                    textHeight = top + child.DesiredSize.Height;
                    gap = Spacing;
                }
                if (Media is not { IsVisible: true } media) return new Size(width, textHeight);

                double viewport = Math.Max(0, row._owner.VisibleHeight - row._postChrome);
                // Divide the picture and text space only after reserving the stage and transport.
                // Otherwise those controls can consume the whole stacked half and erase the video.
                double chrome = media.InlineChromeHeight;
                double pictureRoom = Math.Max(0, viewport - chrome);
                if (!row._beside) pictureRoom = InspectorPostMediaLayout.StackedMediaRoom(pictureRoom, textHeight + gap);
                media.InlinePictureMaximum = row.IsOpeningPost && !row._owner.CompactReplies
                    ? row.ThumbnailSize : double.PositiveInfinity;
                media.Measure(new Size(row._mediaWidth, chrome + pictureRoom));
                if (row._beside)
                    return new Size(availableSize.Width, Math.Max(textHeight, media.DesiredSize.Height));
                return new Size(Math.Max(width, media.DesiredSize.Width), textHeight + gap + media.DesiredSize.Height);
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                if (row._repliesBeside)
                {
                    double leftY = row.SharesSplitHeader
                        ? row._summaryHeader.DesiredSize.Height + row._summaryText.Spacing
                        : row._summary.DesiredSize.Height + Spacing;
                    double leftTextWidth = Math.Max(0, row._leftColumnWidth - row.TextInset);
                    double leftGap = 0;
                    bool hasLeftChild = false;
                    foreach (Control child in Children)
                    {
                        if (!child.IsVisible || ReferenceEquals(child, Replies)
                            || ReferenceEquals(child, Actions) || ReferenceEquals(child, Media))
                            continue;
                        hasLeftChild = true;
                        double top = leftY + leftGap;
                        child.Arrange(new Rect(row.TextInset, top, leftTextWidth, child.DesiredSize.Height));
                        leftY = top + child.DesiredSize.Height;
                        leftGap = Spacing;
                    }
                    double leftHeight = hasLeftChild
                        ? Math.Max(row._summary.DesiredSize.Height, leftY)
                        : row._summary.DesiredSize.Height;
                    double replyWidth = Math.Max(0, Math.Min(row._repliesColumnWidth, finalSize.Width - row._repliesColumnLeft));
                    Replies.Arrange(new Rect(row._repliesColumnLeft, 0, replyWidth, Replies.DesiredSize.Height));
                    if (Actions.IsVisible)
                    {
                        double actionsTop = Math.Max(leftHeight, Replies.DesiredSize.Height) + Spacing;
                        Actions.Arrange(new Rect(0, actionsTop, finalSize.Width, Actions.DesiredSize.Height));
                    }
                    return finalSize;
                }

                double y = TextTop, gap = 0;
                foreach (Control child in Children)
                {
                    if (!child.IsVisible) continue;
                    if (row._beside && ReferenceEquals(child, Media))
                    {
                        child.Arrange(new Rect(0, 0, row._mediaWidth, child.DesiredSize.Height));
                        continue;
                    }
                    double inset = Inset(child);
                    double x = row._beside ? row.TextLeft : inset;
                    double width = row._beside ? row._textWidth : Math.Max(0, finalSize.Width - inset);
                    double top = ChildTop(child, y + ChildGap(child, gap));
                    child.Arrange(new Rect(x, top, width, child.DesiredSize.Height));
                    y = top + child.DesiredSize.Height;
                    gap = Spacing;
                }
                return finalSize;
            }
        }

        private sealed class PostReplies : StackPanel
        {
            private double _inset, _room;
            private int _besideCount;
            internal bool HasReplyBeside => IsVisible && _besideCount >= 2;

            internal void SetImageFlow(double inset, double room)
            {
                if (_inset == inset && _room == room) return;
                _inset = inset;
                _room = room;
                InvalidateMeasure();
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                _besideCount = 0;
                if (_inset == 0) return base.MeasureOverride(availableSize);

                Control[] visible = Children.Where(child => child.IsVisible).ToArray();
                double besideHeight = 0;
                foreach (Control child in visible)
                {
                    child.Measure(new Size(availableSize.Width - _inset, double.PositiveInfinity));
                    double next = besideHeight + (_besideCount == 0 ? 0 : Spacing) + child.DesiredSize.Height;
                    if (next > _room) break;
                    besideHeight = next;
                    _besideCount++;
                }
                // Keep the heading with the first answer. A collapsed group has only its heading.
                if (_besideCount == 1 && visible.Length > 1)
                {
                    _besideCount = 0;
                    besideHeight = 0;
                }
                double height = besideHeight;
                for (int i = _besideCount; i < visible.Length; i++)
                {
                    Control child = visible[i];
                    child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                    height = i == _besideCount
                        ? Math.Max(height, _room) + DownloadsPostsLayoutRules.StackedReplyTopGap + child.DesiredSize.Height
                        : height + Spacing + child.DesiredSize.Height;
                }
                return new Size(availableSize.Width, height);
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                if (_inset == 0) return base.ArrangeOverride(finalSize);
                double y = 0;
                int index = 0;
                foreach (Control child in Children)
                {
                    if (!child.IsVisible) continue;
                    double left = index < _besideCount ? _inset : 0;
                    if (index == _besideCount) y = Math.Max(y - Spacing, _room) + DownloadsPostsLayoutRules.StackedReplyTopGap;
                    child.Arrange(new Rect(left, y, Math.Max(0, finalSize.Width - left), child.DesiredSize.Height));
                    y += child.DesiredSize.Height + Spacing;
                    index++;
                }
                return finalSize;
            }
        }

        private (double MaxHeight, int Strip) MediaLimits() =>
            _owner.MediaLimits(_postChrome);

        private ListBoxItem? Item => this.FindAncestorOfType<ReaderPostItem>();
        internal PostMediaView? Media => _details?.Media;
        internal void InvalidatePostLayout()
        {
            _details?.InvalidateMeasure();
            InvalidateMeasure();
        }

        internal void RelayoutMedia()
        {
            if (Media is not { IsVisible: true } media) return;
            media.Relayout();
            InvalidatePostLayout();
        }
        internal void RefreshExcerptLines()
        {
            _excerpt.MaxLines = _owner._excerptLines;
            RefreshSummaryHeight();
        }

        private void RefreshSummaryHeight()
        {
            _details?.Body.SetLineHeightOverride(SharesSplitHeader && double.IsFinite(_excerpt.LineHeight) ? _excerpt.LineHeight : null);
            // Reserve the configured lines once. A poster, a wrap or a late decode cannot resize a video summary.
            _summary.Height = _thumbnailFrame.IsVisible && _entry?.Kind == SavedMediaKind.Video
                ? Math.Max(ThumbnailSize, (double.IsFinite(_metadata.LineHeight) ? _metadata.LineHeight : 16)
                    + (_excerpt.IsVisible ? _excerpt.MaxLines * (double.IsFinite(_excerpt.LineHeight) ? _excerpt.LineHeight : 18) : 0))
                : double.NaN;
        }

        private void RefreshPost()
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            bool separateSummaryNumber = _owner.Classes.Contains("downloads-posts");
            PresentPostNumber();
            ShowDate(_date, separateSummaryNumber ? post?.SummaryDate : null, post?.PostedFull);
            _metadata.Text = separateSummaryNumber && post?.SummaryAuthor != null ? post.SummaryAuthor
                : _owner.CompactReplies || post == null ? post?.Metadata : post.Metadata + " · " + post.MediaCount;
            _excerpt.Text = post?.Excerpt;
            _excerpt.MaxLines = _owner._excerptLines;
            RefreshExpansion(updateAutomation: false);
        }

        internal void PresentPostNumber()
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            string? number = !_owner._postNumbersExposed ? null
                : _owner.Classes.Contains("downloads-posts") ? post?.SummaryNumber : post?.ReplyNumber;
            InlineLinkTarget? link = post == null || string.IsNullOrEmpty(number) ? null
                : _owner.PostNumberLink?.Invoke(post, () => ReferenceEquals(DataContext, post) && _number.IsEffectivelyVisible);
            _number.Present(link, number);
            _number.Classes.Set("workspace-status-active", !_number.IsLink);
        }

        internal void RefreshExpansion(bool updateAutomation = true)
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            bool expanded = post != null && _owner.IsPostExpanded(post.Id);
            bool opening = post != null && post.Id == _owner._openingPostId;
            _summary.IsVisible = !_owner.CompactReplies || !opening;
            _summary.Cursor = opening ? null : PointerCursors.Hand;
            _chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
            _disclosure.IsVisible = !_owner.CompactReplies && !opening && !_owner.SplitMode;
            _disclosure.VerticalAlignment = expanded ? VerticalAlignment.Top : VerticalAlignment.Center;
            // The full body replaces the excerpt below the same header. Keep the collapsed footprint through the swap.
            _excerpt.IsVisible = !expanded && post?.Excerpt.Length > 0;
            InspectorReplyList? replies = post != null && _owner.CanShowReplies(post.Id)
                ? _owner._replies.GetValueOrDefault(post.Id) : null;
            if (_details == null && (expanded || replies is { Shown.Count: > 0 }))
            {
                _details = CreateDetails();
                Children.Add(_details);
            }
            if (_details is { } details)
            {
                if (!expanded) details.MoreMenu.Close();
                details.ReplyHeading.Text = _owner.ReplyHeading;
                details.ReplyHeading.IsVisible = _owner.CompactReplies && opening && !string.IsNullOrEmpty(_owner.ReplyHeading);
                if (expanded || details.IsVisible)
                {
                    details.Subject.Text = post?.Subject;
                    details.Subject.IsVisible = expanded && !string.IsNullOrEmpty(details.Subject.Text);
                    bool hasText = expanded && post!.ExpandedText.Length > 0;
                    details.Body.IsVisible = hasText;
                    details.Body.Expanded = _owner.CompactReplies || opening || _owner.SplitMode;
                    details.Body.Classes.Set("workspace-post-body", SharesSplitHeader);
                    ReaderBodyTextBlock.SetSpoilerMode(details.Body, _owner._spoilers);
                    if (!hasText) { details.Body.Document = null; details.Body.Text = null; }
                    else if (_owner._posts?.FirstOrDefault(latest => latest.Id == post!.Id)?.Body is { } document)
                        details.Body.Document = document.Value;
                    else { details.Body.Document = null; details.Body.Text = post!.ExpandedText; }
                    RefreshNested(details, expanded && _owner._nested is { } nested && nested.HostId == post!.Id ? nested.Post : null);
                }
                RefreshReplies(details, replies);
                details.IsVisible = expanded || details.Replies.IsVisible;
            }
            RefreshImage(updateAutomation);
        }

        private void RefreshNested(PostDetails details, InspectorNestedPost? post)
        {
            details.Nested.IsVisible = post != null;
            if (post == null)
            {
                details.NestedBody.Document = null;
                details.NestedBody.Text = null;
                return;
            }
            details.NestedMeta.Text = post.MediaCount.Length > 0 ? post.Metadata + " · " + post.MediaCount : post.Metadata;
            ToolTip.SetTip(details.NestedMeta, post.PostedFull.Length > 0 ? post.PostedFull : null);
            AutomationProperties.SetName(details.Nested, Texts.T("detail.nestedLabel", post.Id));
            AutomationProperties.SetName(details.NestedOpen, Texts.T("detail.nestedOpen"));
            AutomationProperties.SetName(details.NestedClose, Texts.T("detail.nestedClose"));
            ToolTip.SetTip(details.NestedOpen, Texts.T("detail.nestedOpen"));
            ToolTip.SetTip(details.NestedClose, Texts.T("detail.nestedClose"));
            details.NestedBody.MaxLines = Math.Min(2, _owner._quoteLines);
            ReaderBodyTextBlock.SetSpoilerMode(details.NestedBody, _owner._spoilers);
            details.NestedBody.IsVisible = post.Body.Text.Length > 0;
            details.NestedBody.Document = post.Body;
        }

        // The "Replies" section: header with count/toggle in Downloads Posts, one row per answering post, and inline expand controls (D28/D30/D51).
        private void RefreshReplies(PostDetails details, InspectorReplyList? list, bool forceRebuild = false)
        {
            string hostId = (DataContext as InspectorRecentPost)?.Id ?? string.Empty;
            if (!forceRebuild && ReferenceEquals(list, _shownReplies) && _shownRepliesHostId == hostId
                && _shownRepliesVersion == _owner._replyUiVersion && _shownRepliesLanguage == Texts.Language)
                return;
            _shownReplies = list;
            _shownRepliesHostId = hostId;
            _shownRepliesVersion = _owner._replyUiVersion;
            _shownRepliesLanguage = Texts.Language;
            _repliesToggle = null;
            _repliesMoreButton = null;
            details.Replies.Children.Clear();
            details.Replies.IsVisible = list is { Shown.Count: > 0 };
            if (list is not { Shown.Count: > 0 })
            {
                InvalidatePostLayout();
                return;
            }

            bool downloadsPosts = DownloadsPosts;
            bool collapsed = downloadsPosts && _owner.AreRepliesCollapsed(hostId);
            bool showAll = !downloadsPosts || _owner.AreAllRepliesShown(hostId);
            int initialLimit = _owner._postsLayout.InitialVisibleReplies;
            int maxLines = downloadsPosts ? _owner._postsLayout.ReplyPreviewMaxLines : Math.Min(3, _owner._quoteLines);

            if (downloadsPosts)
            {
                IconGlyph chevron = WorkspaceIcons.CreateChevron(collapsed ? WorkspaceIcons.ChevronRight : WorkspaceIcons.ChevronDown, compact: true);
                StackPanel toggleContent = new()
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = WorkspaceMetrics.Space4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = Texts.T("detail.repliesLabel"), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock
                        {
                            Text = list.TotalCount.ToString("N0", Texts.Culture),
                            Classes = { "workspace-meta", "tnum" },
                            FontWeight = FontWeight.Normal,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        chevron
                    }
                };
                Button toggle = new()
                {
                    Name = "RecentPostRepliesToggle",
                    Classes = { "ghost", "inspector-reply-toggle" },
                    Content = toggleContent,
                    Cursor = PointerCursors.Hand
                };
                AutomationProperties.SetName(toggle, Texts.Count("detail.repliesToggle", list.TotalCount));
                toggle.Click += (_, e) =>
                {
                    e.Handled = true;
                    _owner.ToggleRepliesCollapsed(hostId);
                };
                _repliesToggle = toggle;
                details.Replies.Children.Add(new Border { Name = "RecentPostRepliesHeader", Child = toggle });
            }
            else
            {
                details.Replies.Children.Add(new TextBlock
                {
                    Text = Texts.T("detail.repliesLabel"), Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0)
                });
            }

            if (!collapsed)
            {
                int visibleCount = showAll ? list.Shown.Count : Math.Min(list.Shown.Count, initialLimit);
                for (int i = 0; i < visibleCount; i++)
                {
                    InspectorReplyRef reply = list.Shown[i];
                    bool textExpanded = downloadsPosts && _owner.IsReplyTextExpanded(hostId, reply.Id);
                    bool usesFullText = downloadsPosts && !string.IsNullOrEmpty(reply.FullText);
                    string displayText = usesFullText ? reply.FullText : reply.Excerpt;
                    TextBlock number = new()
                    {
                        Text = "#" + reply.Id, TextWrapping = TextWrapping.NoWrap, MaxLines = 1, Classes = { "media-post-small", "tnum" }, FontWeight = FontWeight.SemiBold,
                        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent")
                    };
                    TextBlock meta = new()
                    {
                        Text = reply.Metadata, TextWrapping = TextWrapping.NoWrap, MaxLines = 1, Classes = { "media-post-small", "workspace-meta" },
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(meta, 1);
                    TextBlock date = DateText();
                    ShowDate(date, reply.Posted, reply.PostedFull);
                    Grid.SetColumn(date, 2);
                    Grid header = new() { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4, Children = { number, meta, date } };
                    TextBlock excerpt = new()
                    {
                        Text = displayText, IsVisible = displayText.Length > 0, Classes = { "workspace-body-text" },
                        TextWrapping = TextWrapping.Wrap,
                        MaxLines = textExpanded ? 0 : maxLines,
                        TextTrimming = textExpanded ? TextTrimming.None : TextTrimming.WordEllipsis
                    };
                    Control moreControl;
                    if (downloadsPosts)
                    {
                        string moreText = Texts.T(textExpanded ? "detail.replyCollapse" : "detail.replyExpand");
                        Button moreButton = new()
                        {
                            Name = "RecentPostReplyMore",
                            Classes = { "link", "inspector-reply-more" },
                            Content = moreText,
                            Cursor = PointerCursors.Hand,
                            IsVisible = textExpanded
                        };
                        AutomationProperties.SetName(moreButton, moreText);
                        string replyId = reply.Id;
                        moreButton.Click += (_, e) =>
                        {
                            e.Handled = true;
                            _owner.ToggleReplyTextExpanded(hostId, replyId);
                        };
                        moreControl = moreButton;
                    }
                    else
                    {
                        moreControl = new TextBlock
                        {
                            Text = Texts.T("settings.disclosure.more"), Classes = { "workspace-meta" },
                            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent")
                        };
                    }
                    Button button = new()
                    {
                        Classes = { "ghost", "inspector-reply-row" }, Tag = reply.Id,
                        Content = new ReplyPreview(excerpt, moreControl, reply.ExcerptShortened, textExpanded, usesFullText)
                        {
                            Children = { header, excerpt, moreControl }
                        },
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space2, 0, WorkspaceMetrics.Space2),
                        BorderThickness = new Thickness(WorkspaceMetrics.Space2, 0, 0, 0),
                        CornerRadius = default, MinHeight = 0
                    };
                    button[!BorderBrushProperty] = new DynamicResourceExtension("Workspace.Accent");
                    AutomationProperties.SetName(button, Texts.T("detail.replyShow", reply.Id));
                    button.Click += OnReplyClicked;
                    MenuItem inline = new()
                    {
                        Header = Texts.T("detail.replyShow", reply.Id), Icon = CommandBindings.NamedIcon("message-square")
                    };
                    inline.Click += (_, _) =>
                    {
                        if (DataContext is InspectorRecentPost post && Item is { } item)
                            _owner.NestedRequested?.Invoke(post.Id, reply.Id, item);
                    };
                    button.ContextMenu = new ContextMenu { Items = { inline } };
                    button.PointerEntered += (_, _) => _owner.ReplyHovered?.Invoke(reply.Id, button);
                    button.PointerExited += (_, _) => _owner.ReplyHovered?.Invoke(null, button);
                    details.Replies.Children.Add(button);
                }

                int hiddenLoaded = list.Shown.Count - visibleCount;
                int totalHidden = hiddenLoaded + list.More;
                if (downloadsPosts && !showAll && hiddenLoaded > 0)
                {
                    string expandText = Texts.Count("detail.repliesMoreCount", totalHidden);
                    Button expandButton = new()
                    {
                        Name = "RecentPostRepliesExpand",
                        Classes = { "link", "inspector-reply-more" },
                        Content = expandText,
                        Cursor = PointerCursors.Hand,
                        Margin = new Thickness(WorkspaceMetrics.Space12 + WorkspaceMetrics.Space2, 0, 0, 0)
                    };
                    AutomationProperties.SetName(expandButton, expandText);
                    expandButton.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _owner.ToggleReplyGroupExpanded(hostId);
                    };
                    _repliesMoreButton = expandButton;
                    details.Replies.Children.Add(new Border { Name = "RecentPostRepliesMore", Child = expandButton });
                }
                else if (downloadsPosts && showAll && list.Shown.Count > initialLimit)
                {
                    StackPanel footer = new()
                    {
                        Spacing = WorkspaceMetrics.Space4,
                        Margin = new Thickness(WorkspaceMetrics.Space12 + WorkspaceMetrics.Space2, 0, 0, 0)
                    };
                    if (list.More > 0)
                        footer.Children.Add(new TextBlock
                        {
                            Text = Texts.T("detail.repliesMore", list.More), Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center
                        });
                    string collapseText = Texts.T("detail.repliesFewer");
                    Button collapseButton = new()
                    {
                        Name = "RecentPostRepliesCollapse",
                        Classes = { "link", "inspector-reply-more" },
                        Content = collapseText,
                        Cursor = PointerCursors.Hand
                    };
                    AutomationProperties.SetName(collapseButton, collapseText);
                    collapseButton.Click += (_, e) =>
                    {
                        e.Handled = true;
                        _owner.ToggleReplyGroupExpanded(hostId);
                    };
                    _repliesMoreButton = collapseButton;
                    footer.Children.Add(collapseButton);
                    details.Replies.Children.Add(new Border { Name = "RecentPostRepliesMore", Child = footer });
                }
                else if (list.More > 0)
                {
                    details.Replies.Children.Add(new TextBlock
                    {
                        Text = Texts.T("detail.repliesMore", list.More), Classes = { "workspace-meta" }, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(WorkspaceMetrics.Space12 + WorkspaceMetrics.Space2, 0, 0, 0)
                    });
                }
            }
            InvalidatePostLayout();
        }

        private sealed class ReplyPreview(TextBlock excerpt, Control more, bool shortened, bool expanded, bool usesFullText) : StackPanel
        {
            protected override Size MeasureOverride(Size availableSize)
            {
                if (expanded)
                {
                    more.IsVisible = true;
                }
                else
                {
                    excerpt.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                    more.IsVisible = (!usesFullText && shortened) || excerpt.TextLayout.TextLines.Any(line => line.HasCollapsed);
                }
                return base.MeasureOverride(availableSize);
            }
        }

        private void OnReplyClicked(object? sender, RoutedEventArgs e)
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is { } inner && !ReferenceEquals(inner, sender))
                return;
            e.Handled = true;
            if (sender is Button { Tag: string target } && Item is { } item)
                _owner.NestedReaderRequested?.Invoke(target, item);
        }

        /// <summary>The keyboard stops inside an opened reply, in order: the quoted post's buttons, the reply buttons, the reader button.</summary>
        internal Control? ThumbnailFocusTarget => _thumbnailFrame.IsEffectivelyVisible ? _thumbnailFrame : null;
        internal Control? NumberFocusTarget => _number.IsLink && _number.IsEffectivelyVisible ? _number : null;

        internal IReadOnlyList<Control> TabStops()
        {
            List<Control> stops = new(8);
            if (NumberFocusTarget is { } number) stops.Add(number);
            if (_thumbnailFrame.IsEffectivelyVisible) stops.Add(_thumbnailFrame);
            if (_details is not { } details) return stops;
            if (details.Media is { } media) stops.AddRange(media.MediaTabStops());
            if (details.Nested.IsVisible) { stops.Add(details.NestedOpen); stops.Add(details.NestedClose); }
            if (details.Replies.IsVisible)
            {
                if (DownloadsPosts && _repliesToggle is { IsEffectivelyVisible: true }
                    && DataContext is InspectorRecentPost post && _owner.AreRepliesCollapsed(post.Id))
                    stops.Add(_repliesToggle);
                foreach (Button replyButton in details.Replies.Children.OfType<Button>())
                {
                    if (!replyButton.IsEffectivelyVisible) continue;
                    stops.Add(replyButton);
                    if (replyButton.Content is Panel preview)
                    {
                        foreach (Button more in preview.Children.OfType<Button>())
                            if (more.IsEffectivelyVisible) stops.Add(more);
                    }
                }
                if (_repliesMoreButton is { IsEffectivelyVisible: true }) stops.Add(_repliesMoreButton);
            }
            if (details.Actions.IsVisible)
            {
                stops.Add(details.Read);
                if (details.Gallery.IsVisible) stops.Add(details.Gallery);
                if (details.Queue.IsVisible && details.Queue.IsEnabled) stops.Add(details.Queue);
                if (details.More.IsVisible) stops.Add(details.More);
            }
            return stops;
        }

        private void OnSummaryTapped(object? sender, TappedEventArgs e)
        {
            if (InlineLinkText.Owns(e.Source)) return;
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return;
            e.Handled = true;
            if (_owner.CompactReplies) _owner.OpenPost(post, item);
            else _owner.TogglePost(post, item);
        }

        private void OnSummaryDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_owner.CompactReplies || InlineLinkText.Owns(e.Source)) return;
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return;
            e.Handled = true;
            _owner.OpenPost(post, item);
        }

        internal void LocalizeActions()
        {
            _actionsLanguage = null;
            RefreshActions();
            if (_details is { } details && _shownReplies != null) RefreshReplies(details, _shownReplies, forceRebuild: true);
        }

        internal GalleryEntry? KeyboardMediaEntry(InspectorRecentPost post) => DownloadsPosts ? ActionEntry(post) : Media?.Current;

        private GalleryEntry? ActionEntry(InspectorRecentPost post)
        {
            if (_owner._paused || !_owner.IsPostExpanded(post.Id)) return null;
            IReadOnlyList<GalleryEntry>? entries = _owner._actionEntries?.GetValueOrDefault(post.Id);
            GalleryEntry? entry = Media?.Current;
            if (entry == null && DownloadsPosts && _owner._inlineMediaSelection is { } target && target.PostId == post.Id)
                entry = entries?.FirstOrDefault(candidate => candidate.EntryKey == target);
            entry ??= entries?.FirstOrDefault();
            return entry != null && _owner.PreviewAllowed?.Invoke(entry) != false ? entry : null;
        }

        internal void RefreshActions()
        {
            if (_details is not { } details) return;
            details.Actions.IsVisible = DataContext is InspectorRecentPost candidate && _owner.IsPostExpanded(candidate.Id)
                && (!DownloadsPosts || ReferenceEquals(candidate, _owner.SelectedItem))
                && (!_owner.SplitMode || DownloadsPosts && !_owner.SelectedPostHasPreview)
                && (!_owner.CompactReplies || !_owner.IsOpeningPost(candidate.Id));
            if (!details.Actions.IsVisible || DataContext is not InspectorRecentPost post)
            {
                details.MoreMenu.Close();
                return;
            }
            if (_actionsLanguage != Texts.Language)
            {
                _actionsLanguage = Texts.Language;
                InspectorPreviewActions.Localize(details.Read, InspectorPreviewAction.Reader);
                InspectorPreviewActions.Localize(details.Gallery, InspectorPreviewAction.Gallery);
            }
            GalleryEntry? entry = ActionEntry(post);
            details.Gallery.IsVisible = !_owner.CompactReplies && entry != null;
            string? blocked = entry == null ? null : TagQueueActions.BlockedReason(entry);
            details.Queue.IsVisible = details.Gallery.IsVisible && blocked == null;
            InspectorPreviewActions.Localize(details.Queue, InspectorPreviewAction.Queue, blocked);
            bool canCopy = _owner.CanCopyPostLink?.Invoke(post.Id) == true;
            details.More.IsVisible = !_owner.CompactReplies && (entry != null || canCopy);
            InspectorPreviewAction? single = InspectorPreviewActions.SingleSecondary(canCopy, entry != null);
            if (!details.More.IsVisible || single != null) details.MoreMenu.Close();
            if (details.More.IsVisible) InspectorPreviewActions.PresentSecondary(details.More, single);
        }

        private void InvokeAction(InspectorPreviewAction action)
        {
            if (DataContext is InspectorRecentPost post && Item is { } item && ActionEntry(post) is { } entry)
                _owner.ActionRequested?.Invoke(action, post.Id, entry, item);
        }

        private ContextMenuBuilder? BuildMoreMenu()
        {
            if (DataContext is not InspectorRecentPost post || Item is not { } item) return null;
            GalleryEntry? entry = ActionEntry(post);
            if (entry == null || _owner.CanCopyPostLink?.Invoke(post.Id) != true) return null;
            return InspectorPreviewActions.Menu(primary: false, hasPost: true, canCopy: true,
                entry, action => _owner.ActionRequested?.Invoke(action, post.Id, entry, item),
                () => ReferenceEquals(DataContext, post) && _owner.IsPostExpanded(post.Id)
                    && (entry == null || ActionEntry(post)?.EntryKey == entry.EntryKey));
        }

        internal void ApplyRevealedMedia()
        {
            if (_owner._paused || DataContext is not InspectorRecentPost post
                || _owner._inlineMediaSelection is not { } targetMedia || targetMedia.PostId != post.Id
                || Media is not { ImageCount: > 0 } media) return;
            IReadOnlyList<GalleryEntry> items = media.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].EntryKey != targetMedia) continue;
                media.SelectedIndex = i;
                if (_owner._revealedTarget is { } target && target.PostId == post.Id)
                    _owner._revealedTarget = (post.Id, null);
                break;
            }
        }

        internal void RefreshImage(bool updateAutomation = true)
        {
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            IReadOnlyList<GalleryEntry>? images = post == null ? null : _owner._thumbnails?.GetValueOrDefault(post.Id);
            bool showsInlineMedia = ShowsInlineMedia;
            if (showsInlineMedia && Media is { } media)
            {
                media.PreviewAllowed = _owner.PreviewAllowed;
                media.VideoPosters = _owner.VideoPosters;
                media.VideoController = _owner.VideoController;
                media.SetMaximumPreviewPixels(_owner._maximumPreviewPixels);
                media.Configure(_owner._previewGate, MediaLimits, _owner.TakePreloaded);
                media.SetDecodePaused(_owner._paused);
                media.SetEntries(_owner._paused ? null : images);
                ApplyRevealedMedia();
            }
            else if (Media is { ImageCount: > 0 } previous) previous.Release();
            if (updateAutomation && post != null && Item is { } item) _owner.SetRowAutomation(item, post);
            GalleryEntry? next = images?.FirstOrDefault();
            if (next != null && _owner.PreviewAllowed?.Invoke(next) == false) next = null;
            if (!ReferenceEquals(next, _entry) && (next?.EntryKey != _entry?.EntryKey || next?.Asset != _entry?.Asset))
            {
                ReleaseThumbnail();
                _entry = next;
            }
            _thumbnailFrame.IsVisible = next != null && !showsInlineMedia;
            if (DownloadsPosts)
            {
                _summary.ColumnSpacing = _thumbnailFrame.IsVisible ? WorkspaceMetrics.Space12 : 0;
                _summaryText.Margin = !_thumbnailFrame.IsVisible && _disclosure.IsVisible
                    ? new Thickness(0, 0, WorkspaceMetrics.Space8, 0) : default;
            }
            if (DownloadsPosts && next != null && _thumbnailFrame.IsVisible && _thumbnailFavorite == null)
            {
                _thumbnailFavorite = new()
                {
                    Name = "RecentPostThumbnailFavorite", KeyContext = "downloads",
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
                };
                _thumbnailHost.Children.Add(_thumbnailFavorite);
            }
            if (_thumbnailFavorite is { } favorite)
            {
                favorite.IsVisible = next != null && _thumbnailFrame.IsVisible;
                if (next != null) _owner.PresentThumbnailFavorite?.Invoke(favorite, next, () => !_owner._paused
                    && ReferenceEquals(_entry, next) && _thumbnailFrame.IsEffectivelyVisible && _owner.PreviewAllowed?.Invoke(next) != false);
                else favorite.Configure(null, null, null);
            }
            if (next != null) AutomationProperties.SetName(_thumbnailFrame,
                CommandCatalog.Label("gallery.open") + " · " + (next.Asset.OriginalFileName ?? next.Asset.RequestedFileName));
            RefreshSummaryHeight();
            RefreshThumbnail();
            RefreshActions();
        }

        private void RefreshThumbnail()
        {
            if (!_inViewport || _owner._paused || _entry is not { } entry)
            {
                ReleaseThumbnail();
                return;
            }
            // Keep the existing lease when switching to inline media. Start a request only for a visible thumbnail.
            if (_thumbnailRequested || !_thumbnailFrame.IsVisible) return;
            _thumbnailRequested = true;
            double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            PixelSize size = InspectorVideoPosters.Target(new Size(ThumbnailSize, ThumbnailSize), scaling);
            ArchiveAssetRow row = new(entry.Manifest, entry.Asset);
            if (entry.Kind == SavedMediaKind.Image && ArchiveListThumbnails.TryGetCachedImage(row, size) is { } cached)
            {
                ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
                PresentThumbnail(entry, cached, CancellationToken.None);
                return;
            }

            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailRequest);
            ThumbnailDecodePriority priority = ReferenceEquals(DataContext, _owner.SelectedItem)
                ? ThumbnailDecodePriority.Image : ThumbnailDecodePriority.Poster;
            CancellationTokenSource request = _pending = new();
            OpenActions.Start(() => LoadThumbnailAsync(entry, row, size, priority, request), "inspector.recent-thumbnail");
        }

        private async Task LoadThumbnailAsync(GalleryEntry entry, ArchiveAssetRow row, PixelSize size,
            ThumbnailDecodePriority priority, CancellationTokenSource request)
        {
            CancellationToken token = request.Token;
            try
            {
                Bitmap? bitmap = entry.Kind == SavedMediaKind.Video
                    ? (await _owner.VideoPosters.LoadAsync(entry, size, priority, token)).Bitmap
                    : await ArchiveListThumbnails.LoadAsync(row, posterCacheDirectory: null, token,
                        _owner._previewGate, target: size, imagePriority: priority);
                if (bitmap != null) PresentThumbnail(entry, bitmap, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Serilog.Log.Debug("Could not load a Downloads post thumbnail ({FailureType}).", error.GetType().Name);
            }
            finally
            {
                if (ReferenceEquals(_pending, request)) _pending = null;
                request.Dispose();
            }
        }

        private void PresentThumbnail(GalleryEntry entry, Bitmap bitmap, CancellationToken token)
        {
            using var phase = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailPresent);
            bool admitted = false, presented = false;
            try
            {
                if (token.IsCancellationRequested || !_inViewport || _owner._paused || !ReferenceEquals(_entry, entry)
                    || _owner.PreviewAllowed?.Invoke(entry) == false) return;
                admitted = PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.InspectorInline,
                    direct: PreviewPixelBudget.IsDirect(bitmap));
                if (!admitted) return;
                BindLocalThumbnail(entry);
                _thumbnail.Source = bitmap;
                presented = true;
            }
            finally
            {
                if (!presented)
                {
                    if (admitted) PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.InspectorInline);
                    ReturnThumbnail(entry, bitmap);
                }
            }
        }

        public void Dispose()
        {
            _details?.MoreMenu.Dispose();
            ReleaseThumbnail();
            Media?.Release();
        }

        private void ReleaseThumbnail()
        {
            _pending?.Cancel();
            _pending = null;
            _thumbnailRequested = false;
            if (_thumbnail.Source is Bitmap bitmap && _entry is { } entry)
            {
                _thumbnail.Source = null;
                PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.InspectorInline);
                ReturnThumbnail(entry, bitmap);
            }
            ClearLocalThumbnail();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == LocalPreviewPolicy.ActiveProperty && _thumbnail?.Source is Bitmap && _entry is { } entry)
                BindLocalThumbnail(entry);
        }

        private void BindLocalThumbnail(GalleryEntry entry)
        {
            LocalPreviewPolicy? privacy = LocalPreviewPolicy.Get(this);
            if (privacy is null)
            {
                ClearLocalThumbnail();
                return;
            }
            if (_thumbnailPixels is null)
            {
                _thumbnailHost.Children.Remove(_thumbnailPicture);
                _thumbnailPixels = new Panel { Children = { _thumbnailPicture } };
                _thumbnailHost.Children.Insert(0, _thumbnailPixels);
            }
            LocalPreviewBinding binding = new(LocalPreviewIdentity.FromEntry(entry),
                BooruPreviewTreatment.Show, () => _inViewport && !_owner._paused && ReferenceEquals(_entry, entry)
                    && _owner.PreviewAllowed?.Invoke(entry) != false);
            _localPreview = LocalPreviewPresentation.Bind(_localPreview, privacy, binding, _thumbnailPixels,
                _thumbnailPicture, _summary, _thumbnailFrame, BooruPreviewHint.Badge);
        }

        private void ClearLocalThumbnail()
        {
            if (_thumbnailPixels is null) return;
            _localPreview?.Dispose();
            _localPreview = null;
            _thumbnailPixels.Children.Remove(_thumbnailPicture);
            _thumbnailHost.Children.Remove(_thumbnailPixels);
            _thumbnailPixels = null;
            _thumbnailHost.Children.Insert(0, _thumbnailPicture);
        }

        private static void ReturnThumbnail(GalleryEntry entry, Bitmap bitmap)
        {
            if (entry.Kind == SavedMediaKind.Video) InspectorVideoPosters.Release(bitmap);
            else MediaTileThumbnails.Release(bitmap);
        }
    }

    private sealed class PostCollection : ObservableCollection<InspectorRecentPost>
    {
        private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
        private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");
        private static readonly NotifyCollectionChangedEventArgs ResetChanged = new(NotifyCollectionChangedAction.Reset);

        internal void Reset(IReadOnlyList<InspectorRecentPost> items)
        {
            CheckReentrancy();
            Items.Clear();
            if (Items is List<InspectorRecentPost> list) list.EnsureCapacity(items.Count);
            for (int i = 0; i < items.Count; i++)
                // Only the latest projection owns the lazy body documents.
                Items.Add(items[i] with { Body = null });
            OnPropertyChanged(CountChanged);
            OnPropertyChanged(IndexerChanged);
            OnCollectionChanged(ResetChanged);
        }
    }
}
