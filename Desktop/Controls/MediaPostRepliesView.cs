using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop.Controls;

/// <summary>The Mini-Reader's post rows and quote preview with a visit scoped to one open image post.</summary>
[SuppressMessage("Design", "CA1001", Justification = "The view can reattach. Clear disposes the visit source and cancels the load on selection changes and visual detach. LoadAsync disposes its request source when the load ends.")]
internal sealed class MediaPostRepliesView : Grid
{
    internal const int FollowDelayMs = 120;
    private const string OpeningKey = "opening";
    private readonly InspectorRecentPostList _posts = new()
    {
        Name = "MediaPostReplies", CompactReplies = true, FocusAdorner = null, Classes = { "inspector-recent-posts", "media-post-replies" }
    };
    private readonly MiniReaderQuotePreview _quote = new();
    private readonly TextBlock _notice = new() { Classes = { "workspace-meta" }, IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _caption = new() { Classes = { "workspace-meta" },
        Margin = new Thickness(0, 0, 0, WorkspaceMetrics.Space4), IsVisible = false };
    private readonly StackPanel _skeleton = new() { Spacing = WorkspaceMetrics.Space8, IsVisible = false };
    private CancellationTokenSource? _request, _visit;
    private ArchivePostId? _target;
    private MediaPostReadingOptions? _options;
    private MediaPostReplies? _content;

    internal MediaPostRepliesView(bool includeOpening)
    {
        IncludeOpening = includeOpening;
        _posts.SetExcerptLines(2);
        ScrollViewer.SetHorizontalScrollBarVisibility(_posts, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_posts, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        Avalonia.Input.KeyboardNavigation.SetTabNavigation(_posts, Avalonia.Input.KeyboardNavigationMode.Once);
        _posts.PreviewAllowed = entry => _content != null && AllowsMedia?.Invoke(entry) != false;
        _quote.Media.AllowsMedia = entry => _content != null && AllowsMedia?.Invoke(entry) != false;
        _posts.OpenRequested += (post, _) =>
        {
            if (post.Id == OpeningKey && _content is { } content) ReadRequested?.Invoke(content.Post);
            else if (_content?.Targets.GetValueOrDefault(post.Id) is { } reply) ReadRequested?.Invoke(reply);
        };
        _posts.PostNumberLink = (post, current) =>
        {
            if (_content is not { } content) return null;
            MediaPostCapture? capture = post.Id == OpeningKey ? content.Post : content.Targets.GetValueOrDefault(post.Id);
            if (capture == null) return null;
            ResourceId thread = capture.Thread.Summary.Id;
            string id = capture.Post.PostId;
            return OriginLinkMenus.PostNumber(id, (thread, id, capture.Thread.Summary.Revision), Texts.T("media.link.post"),
                () => current() && ReferenceEquals(_content, content) && Options?.Invoke() == _options,
                _ => ReadRequested?.Invoke(capture), () => PostMenuText.Link(thread, capture.Thread.Summary.Url, id));
        };
        _posts.MediaOpenRequested += (entry, _) =>
        {
            if (_content != null && AllowsMedia?.Invoke(entry) != false) MediaRequested?.Invoke(entry);
        };
        _posts.QuotePreviewDismissed += _quote.Hide;
        _posts.QuoteHovered += (e, anchor) =>
        {
            e.Handled = true;
            if (e.Quote?.Quote.Target is not { } target) { _quote.Leave(anchor); return; }
            if (_content == null || Reader == null || _options is not { } options || e.Quote.IsDead) return;
            _quote.Request(anchor, e.Area, TimeSpan.FromMilliseconds(PreviewDelayMs), PreviewLines,
                token => Reader.PreviewAsync(target, options, PreviewLines, _posts.PreviewGate, token));
        };
        _posts.QuoteInvoked += (e, _) =>
        {
            e.Handled = true;
            _quote.Hide();
            if (e.Quote.IsDead || e.Quote.Quote.Target is not { } id || _content is not { } content) return;
            foreach (var (key, reply) in content.Targets)
                if (reply.Thread.Summary.Id == id.Thread && reply.Post.PostId == id.PostId && _posts.TryRevealPost(key))
                {
                    _posts.FocusPosts(WorkspaceFocusInput.Current);
                    return;
                }
            OpenActions.Start(() => OpenQuoteAsync(id, content), "media.post.quote");
        };
        _posts.LinkInvoked += (e, _) => e.Handled = true;
        _posts.ExtentChanged += () =>
        {
            _posts.InvalidateMeasure();
            InvalidateMeasure();
            ExtentChanged?.Invoke();
        };
        for (int row = 0; row < 2; row++)
        {
            Grid placeholder = new() { ColumnDefinitions = new("64,*"), ColumnSpacing = WorkspaceMetrics.Space8 };
            StackPanel lines = new() { Spacing = WorkspaceMetrics.Space8, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            placeholder.Children.Add(SkeletonBlock(64, 64));
            Grid.SetColumn(lines, 1);
            lines.Children.AddRange([SkeletonBlock(112, 12), SkeletonBlock(160, 12), SkeletonBlock(84, 12)]);
            placeholder.Children.Add(lines);
            _skeleton.Children.Add(placeholder);
        }
        RowDefinitions = new("Auto,*");
        SetRow(_posts, 1);
        SetRow(_notice, 1);
        SetRow(_skeleton, 1);
        Children.Add(_caption);
        Children.Add(_posts);
        Children.Add(_notice);
        Children.Add(_skeleton);
        Children.Add(_quote);
        DetachedFromVisualTree += (_, _) => Clear();
    }

    private bool IncludeOpening { get; }
    internal MediaPostReader? Reader { get; init; }
    internal Func<GalleryEntry, bool>? AllowsMedia { get; init; }
    internal Func<MediaPostReadingOptions?>? Options { get; init; }
    internal Action<GalleryEntry>? MediaRequested { get; init; }
    internal Action<MediaPostCapture>? ReadRequested { get; init; }
    internal int PreviewDelayMs { get; set; } = 300;
    internal int PreviewLines { get; set; } = 4;
    internal MediaPostCapture? Opening => _content?.Post;
    internal int? VisibleReplies => _content?.Rows.Count;
    private int? _automaticLimit;
    internal void SetPostNumbersExposed(bool exposed) => _posts.SetPostNumbersExposed(exposed);
    internal Action? Loaded { get; init; }
    internal event Action? ExtentChanged;
    internal Task? LoadTask { get; private set; }
    internal bool FoldReply()
    {
        if (_quote.IsOpen) { _quote.Hide(); return true; }
        return _posts.FoldOpenPost();
    }

    internal ArchivedThreadView? ThreadFor(ResourceId id)
    {
        if (_content is not { } content) return null;
        return content.Post.Thread.Summary.Id == id ? content.Post.Thread
            : content.Targets.Values.FirstOrDefault(capture => capture.Thread.Summary.Id == id)?.Thread;
    }

    internal void FocusPost(NavigationMethod method = NavigationMethod.Tab) => _posts.FocusPosts(method);

    private static Border SkeletonBlock(double width, double height) => new()
    {
        Height = height, Width = width, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Raised"),
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Micro")
    };

    internal void Select(ArchivePostId? target, int? automaticLimit = null)
    {
        MediaPostReadingOptions? options = target != null ? Options?.Invoke() : null;
        if (_target == target && _options == options && _automaticLimit == automaticLimit) return;
        Clear();
        if (target == null) return;
        _target = target;
        _automaticLimit = automaticLimit;
        _options = options;
        if (Reader == null || options == null)
        {
            Notice(Reader == null ? "media.post.unavailable" : "detail.postsLoading");
            return;
        }
        _visit = new CancellationTokenSource();
        _skeleton.IsVisible = true;
        CancellationTokenSource request = _request = new();
        LoadTask = OpenActions.StartObserved(() => LoadAsync(target, options, request, automaticLimit), "media.post.load");
    }

    internal void Clear()
    {
        _visit?.Cancel();
        _visit?.Dispose();
        _visit = null;
        _request?.Cancel();
        _request = null;
        _target = null;
        _options = null;
        _content = null;
        _quote.Hide();
        _posts.SetDecodePaused(true);
        _posts.SetThumbnails(null);
        _posts.SetPosts(null);
        _notice.IsVisible = _skeleton.IsVisible = _caption.IsVisible = false;
    }

    private async Task LoadAsync(ArchivePostId id, MediaPostReadingOptions options, CancellationTokenSource request, int? automaticLimit)
    {
        CancellationToken token = request.Token;
        try
        {
            await Task.Delay(FollowDelayMs, token);
            MediaPostReplies? content = await Task.Run(() => Reader!.ReadAsync(id, options, token, automaticLimit), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_request, request) || Options?.Invoke() != options) return;
            _skeleton.IsVisible = false;
            if (content == null) { Notice("media.post.unavailable"); return; }
            _content = content;
            string heading = Texts.Count("media.post.replyCount", content.Rows.Count);
            if (!IncludeOpening && content.Rows.Count == 0) return;
            _caption.Text = heading;
            _caption.IsVisible = !IncludeOpening;
            _posts.ReplyHeading = heading;
            _posts.SetSpoilerMode(options.Spoilers);
            var opening = IncludeOpening
                ? InspectorPostProjection.ReplyRow(content.Post.Thread, content.Post.Verdicts, content.Post.Post, OpeningKey, options.Dates, options.Spoilers)
                : null;
            IReadOnlyList<InspectorRecentPost> posts = opening == null ? content.Rows : [opening, .. content.Rows];
            _posts.SetPosts(posts, opening?.Id);
            _posts.SetThumbnails(content.Media);
            _posts.SetDecodePaused(false);
            Loaded?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (ReferenceEquals(_request, request) && !token.IsCancellationRequested)
            {
                Serilog.Log.Debug("Could not read local media post ({FailureType}).", error.GetType().Name);
                Notice("detail.postsError");
            }
        }
        finally
        {
            if (ReferenceEquals(_request, request)) _request = null;
            request.Dispose();
        }
    }

    private void Notice(string key)
    {
        _skeleton.IsVisible = false;
        _notice.Text = Texts.T(key);
        _notice.IsVisible = true;
        InvalidateMeasure();
        ExtentChanged?.Invoke();
    }

    private async Task OpenQuoteAsync(ArchivePostId target, MediaPostReplies content)
    {
        if (_options is not { } options || Reader == null || _visit is not { } visit) return;
        CancellationToken token = visit.Token;
        try
        {
            if (await Reader.FindAsync(target, options, token) is { } capture
                && ReferenceEquals(_content, content) && Options?.Invoke() == options)
                ReadRequested?.Invoke(capture);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
