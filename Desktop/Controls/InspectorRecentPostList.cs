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
    private IReadOnlyDictionary<string, GalleryEntry>? _thumbnails;
    private ThumbnailDecodeGate? _gate;
    // The row visual can be recycled while the same reply remains expanded.
    private string? _expandedPost;
    private bool _paused = true;

    protected override Type StyleKeyOverride => typeof(ListBox);
    internal event Action<InspectorRecentPost, ListBoxItem>? OpenRequested;
    /// <summary>The list scrolled or a reply opened or closed (the details header shrinks accordingly).</summary>
    internal event Action? StateChanged;
    private ScrollViewer? _outerScroll;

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

    private void OnOuterScrollChanged(object? sender, ScrollChangedEventArgs e) => StateChanged?.Invoke();

    public InspectorRecentPostList()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        ItemTemplate = new FuncDataTemplate<InspectorRecentPost>((_, _) => new Row(this), supportsRecycling: true);
        ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is InspectorRecentPost post) SetRowAutomation(e.Container, post);
        };
        AddHandler(KeyDownEvent, OnRecentKey, RoutingStrategies.Tunnel);
    }

    internal void UseDecodeGate(ThumbnailDecodeGate gate) => _gate = gate;

    internal void SetPosts(IReadOnlyList<InspectorRecentPost>? posts)
    {
        if (ReferenceEquals(ItemsSource, posts)) return;
        string? selected = (SelectedItem as InspectorRecentPost)?.Id;
        bool hadFocus = IsKeyboardFocusWithin;
        bool hadOpen = _expandedPost != null;
        if (_expandedPost != null && posts?.Any(post => post.Id == _expandedPost) != true) _expandedPost = null;
        ItemsSource = posts;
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

    internal void SetThumbnails(IReadOnlyDictionary<string, GalleryEntry>? thumbnails)
    {
        if (ReferenceEquals(_thumbnails, thumbnails)) return;
        _thumbnails = thumbnails;
        foreach (Row row in _realized) row.RefreshImage();
    }

    internal void SetDecodePaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        foreach (Row row in _realized) row.RefreshImage();
    }

    private void SetRowAutomation(Control owner, InspectorRecentPost post)
    {
        AutomationProperties.SetName(owner, post.AccessibleName);
        AutomationProperties.SetHelpText(owner, Texts.T(post.Id == _expandedPost ? "detail.collapseRecentPost" : "detail.expandRecentPost"));
        ToolTip.SetTip(owner, post.PostedFull);
    }

    private void TogglePost(InspectorRecentPost post, ListBoxItem item)
    {
        string? previous = _expandedPost;
        _expandedPost = previous == post.Id ? null : post.Id;
        SelectedItem = post;
        item.Focus();
        foreach (Row row in _realized)
            if (row.DataContext is InspectorRecentPost reply && (reply.Id == post.Id || reply.Id == previous)) row.RefreshExpansion();
        StateChanged?.Invoke();
    }

    private void OpenPost(InspectorRecentPost post, ListBoxItem item)
    {
        SelectedItem = post;
        OpenRequested?.Invoke(post, item);
    }

    private void OnRecentKey(object? sender, KeyEventArgs e)
    {
        if (e.Source is ListBoxItem { DataContext: InspectorRecentPost post } item)
        {
            switch (e.Key, e.KeyModifiers)
            {
                case (Key.Space, KeyModifiers.None):
                    e.Handled = true;
                    TogglePost(post, item);
                    return;
                case (Key.Enter, KeyModifiers.None):
                    e.Handled = true;
                    OpenPost(post, item);
                    return;
                case (Key.Tab, KeyModifiers.None) when _expandedPost == post.Id:
                    if (item.GetVisualDescendants().OfType<Row>().FirstOrDefault() is { } current)
                        e.Handled = (current.OverflowingText ?? (Control)current.ReadButton).Focus(NavigationMethod.Tab);
                    return;
            }
        }
        if (e.Source == this && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None
            && SelectedItem is InspectorRecentPost selected && ContainerFromItem(selected) is ListBoxItem origin)
        {
            e.Handled = true;
            OpenPost(selected, origin);
        }
        else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift && e.Source is Button button
            && button.FindAncestorOfType<ListBoxItem>() is { } parent && button.FindAncestorOfType<Row>() is { } row
            && button == row.ReadButton)
        {
            e.Handled = (row.OverflowingText ?? (Control)parent).Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
        else if (e.Source is ScrollViewer scroll && scroll.FindAncestorOfType<Row>() is { } reply
            && scroll == reply.OverflowingText)
        {
            e.Handled = reply.HandleTextKey(e.Key, e.KeyModifiers);
        }
    }

    private sealed class Row : Grid, IDisposable
    {
        private const int ThumbnailSize = 44;
        private const int ExpandedImageSize = 104;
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
        private readonly SelectableTextBlock _body = new() { TextWrapping = TextWrapping.Wrap, Focusable = false };
        private readonly ScrollViewer _scroll = new()
        {
            Name = "RecentPostTextScroll", Classes = { "inspector-post-text" },
            MaxHeight = 144, Focusable = true, IsTabStop = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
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
            AutomationProperties.SetLabeledBy(_scroll, _metadata);

            _scroll.Content = _body;
            _details = new StackPanel
            {
                Name = "RecentPostDetails", Margin = new Thickness(0, 4, 0, 2), Spacing = 4, IsVisible = false,
                Children = { _scroll, ReadButton }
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
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_owner._realized.Contains(this)) RefreshPost();
        }

        private ListBoxItem? Item => this.FindAncestorOfType<ListBoxItem>();
        internal ScrollViewer? OverflowingText => _scroll.IsVisible && _scroll.Viewport.Height > 0
            && _scroll.Extent.Height > _scroll.Viewport.Height ? _scroll : null;

        internal bool HandleTextKey(Key key, KeyModifiers modifiers)
        {
            if (key == Key.Tab && modifiers == KeyModifiers.Shift)
                return Item?.Focus(NavigationMethod.Tab, modifiers) == true;
            if (modifiers != KeyModifiers.None) return false;
            switch (key)
            {
                case Key.Tab: return ReadButton.Focus(NavigationMethod.Tab);
                case Key.Enter:
                    if (DataContext is not InspectorRecentPost post || Item is not { } item) return false;
                    _owner.OpenPost(post, item);
                    return true;
                case Key.Up: _scroll.LineUp(); return true;
                case Key.Down: _scroll.LineDown(); return true;
                case Key.PageUp: _scroll.PageUp(); return true;
                case Key.PageDown: _scroll.PageDown(); return true;
                case Key.Home: _scroll.ScrollToHome(); return true;
                case Key.End: _scroll.ScrollToEnd(); return true;
                default: return false;
            }
        }

        private void RefreshPost()
        {
            ReadButton.Content = Texts.T("detail.openRecentPost");
            InspectorRecentPost? post = DataContext as InspectorRecentPost;
            _metadata.Text = post == null ? null : post.Metadata + " · " + post.MediaCount;
            _excerpt.Text = post?.Excerpt;
            _scroll.Offset = default;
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
            _body.Text = expanded ? post!.ExpandedText : null;
            _scroll.IsVisible = _body.Text?.Length > 0;
            if (!expanded) _scroll.Offset = default;
            bool showLargerImage = expanded && !_scroll.IsVisible;
            _thumbnail.Width = _thumbnail.Height = showLargerImage ? ExpandedImageSize : ThumbnailSize;
            _thumbnail.Stretch = showLargerImage ? Stretch.Uniform : Stretch.UniformToFill;
            if (post != null && Item is { } item) _owner.SetRowAutomation(item, post);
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
            GalleryEntry? next = !_owner._paused && DataContext is InspectorRecentPost post
                ? _owner._thumbnails?.GetValueOrDefault(post.Id) : null;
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

        public void Dispose() => ReleaseImage();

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
