using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The Media page's existing post reader inside the stage's disclosure section.</summary>
internal sealed class MediaStagePostSection : Decorator
{
    private readonly MediaInfoSection _post;
    private readonly StackPanel _body;
    private readonly TextBlock _automaticText = new()
    {
        Name = "MediaStagePostText", Classes = { "workspace-body-text" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, MaxLines = 4
    };
    private readonly Func<Control> _build;
    private readonly InlineLinkText _postLink = new(), _boardLink = new(), _threadLink = new();
    private readonly Grid _links = new() { ColumnDefinitions = new("Auto,Auto,*"), ColumnSpacing = WorkspaceMetrics.Space4 };
    private string? _number;
    private int? _replyCount;
    private bool _automatic;
    private double _automaticRoom;
    private bool _useReplyPreview, _previewEmpty, _roomQueued;
    private MediaInfoSections? _sections;
    internal MediaPostCapture? AutomaticCapture { get; private set; }

    internal MediaStagePostSection(ReaderMediaSidebar sidebar, Control picture, MediaPostRepliesView replies,
        bool deferHiddenChrome = false)
        : this(sidebar, replies)
    {
        if (deferHiddenChrome) StageBar.IsVisible = false;
        var layout = sidebar.PlaceStageSections(picture, StageBar, _post, horizontalInfo: true, compactTabs: true,
            deferHiddenChrome: deferHiddenChrome);
        layout.FitMediaSideStage = true;
        layout.PictureChromeHeight = sidebar.MediaSidePictureChromeHeight;
        sidebar.UseResponsiveMediaPicture();
        Child = layout;
        AttachSections(layout.Sections);
    }

    internal MediaStagePostSection(ReaderMediaSidebar sidebar, MediaPostRepliesView replies)
    {
        Replies = replies;
        // The reply list is itself a bounded viewport inside the section.
        Replies.MaxHeight = 440;
        Grid.SetColumn(_boardLink, 1);
        Grid.SetColumn(_threadLink, 2);
        _links.Children.AddRange([_postLink, _boardLink, _threadLink]);
        _body = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _links, _automaticText, Replies } };
        _build = () => _body;
        _post = sidebar.CreatePostSection();
        _post.Header.Name = "MediaPostDisclosure";
        _post.AttachHeaderAction(Read);
        Replies.ExtentChanged += () =>
        {
            if (_post.Expanded && Replies.IsVisible) _post.InvalidateBodyMeasure();
        };
        _post.AutomaticRoomChanged = room =>
        {
            if (_automaticRoom == room) return;
            _automaticRoom = room;
            if (_roomQueued) return;
            _roomQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _roomQueued = false;
                ExpandedChanged?.Invoke(_post.Expanded);
            }, DispatcherPriority.Background);
        };
        Localize();
        Clear();
    }

    internal MediaInfoSection Section => _post;
    internal void AttachSections(MediaInfoSections sections)
    {
        _sections = sections;
        sections.PresentationChanged += () => ExpandedChanged?.Invoke(_post.Expanded);
    }

    internal void UpdateReading(ArchivePostId id, bool automatic, MediaTagDockPreferences? preferences)
    {
        bool forced = automatic && _sections?.IsForcedOpen(_post) == true;
        bool preview = preferences != null && automatic && !forced && !_previewEmpty && _replyCount is > 0
            && (_automaticRoom >= preferences.RepliesHeight || Replies.IsKeyboardFocusWithin);
        bool showReader = forced || !automatic && IsExpanded || preview;
        bool modeChanged = _useReplyPreview != preview || _automatic != (automatic && !forced);
        _automatic = automatic && !forced;
        _automaticText.MaxLines = _automatic && preferences is not null && _automaticRoom > preferences.ShortPostHeight * 2 ? 8 : 4;
        _useReplyPreview = preview;
        Read.Content = Texts.T(preview ? "media.post.allReplies" : "media.post.read");
        if (preferences != null && showReader)
            Replies.MaxHeight = preview
                ? Math.Min(preferences.ReaderHeight, Math.Max(preferences.RepliesHeight, _automaticRoom) - WorkspaceMetrics.Space12)
                : preferences.ReaderHeight;
        if (showReader) Replies.Select(id, preview ? preferences!.ReplyLimit : null);
        else Replies.Clear();
        Read.IsVisible = Read.IsEnabled = CanReadPost;
        bool bodyChanged = RefreshPostBody();
        if (modeChanged || bodyChanged) _post.InvalidateBodyMeasure();
        Present();
    }

    private bool CanReadPost => _automatic || !IsExpanded
        ? AutomaticCapture != null || Replies.Opening != null
        : Replies.Opening != null;

    internal void OnRepliesLoaded()
    {
        if (_useReplyPreview && Replies.VisibleReplies == 0)
        {
            _previewEmpty = true;
            ExpandedChanged?.Invoke(_post.Expanded);
            return;
        }
        RefreshPostBody();
        Read.IsVisible = Read.IsEnabled = CanReadPost;
        _post.InvalidateBodyMeasure();
    }

    internal MediaStageBar StageBar { get; } = new("MediaPostStageBar", "MediaStage");
    internal Button Read { get; } = new() { Name = "MediaPostRead", Height = 28, MinHeight = 28, Classes = { "ghost", "link" }, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal MediaPostRepliesView Replies { get; }
    internal DisclosureButton Disclosure => _post.Header;
    internal Action<bool>? ExpandedChanged { get; set; }
    internal bool HasPost => _number != null && _post.HasContent;
    internal bool IsExpanded => _post.Expanded;
    internal bool IsPostFocused => _post.IsKeyboardFocusWithin;
    internal bool OwnsPostSource(object? source) => source is Visual visual && _post.IsVisualAncestorOf(visual);

    internal void SetExpanded(bool expanded)
    {
        _sections!.Restore(expanded,
            expanded ? MediaInfoSectionKind.Post : MediaInfoSectionKind.None, horizontalHidden: !expanded);
    }

    internal void Describe(string? postId)
    {
        _number = postId;
        if (postId == null) Clear();
        else Present();
    }

    internal void SetSummary(int? count)
    {
        _replyCount = count;
        if (_number != null) Present();
    }

    internal void PresentAutomaticText(bool automatic, string? text, MediaPostCapture? capture)
    {
        bool bodyChanged = !string.Equals(_automaticText.Text, text, StringComparison.Ordinal);
        _automatic = automatic && _sections?.IsForcedOpen(_post) != true;
        AutomaticCapture = capture;
        _automaticText.Text = text;
        if (RefreshPostBody()) bodyChanged = true;
        if (_number != null) Present();
        if (bodyChanged) _post.InvalidateBodyMeasure();
    }

    internal static bool HasAutomaticBodyText(string? text, MediaPostCapture? capture) =>
        HasAutomaticBodyText(text, capture?.Thread.Summary.Id.Board, capture?.Thread.Summary.Title,
            capture?.Post.PostId, capture?.Post.Subject);

    internal static bool HasAutomaticBodyText(string? text, string? board, string? threadTitle, string? postId, string? subject)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        string? cleanTitle = threadTitle?.Trim();
        if (!string.IsNullOrEmpty(cleanTitle) && string.Equals(trimmed, cleanTitle, StringComparison.OrdinalIgnoreCase))
            return false;
        string? cleanSubject = subject?.Trim();
        if (!string.IsNullOrEmpty(cleanSubject) && string.Equals(trimmed, cleanSubject, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(postId))
        {
            string number = "#" + postId.Trim();
            if (string.Equals(trimmed, number, StringComparison.OrdinalIgnoreCase)) return false;
            string? cleanBoard = string.IsNullOrWhiteSpace(board) ? null : "/" + board.Trim('/') + "/";
            string headerLine = string.Join(" ", new[] { number, cleanBoard, cleanTitle }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            if (string.Equals(trimmed, headerLine, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(cleanBoard))
            {
                string numberAndBoard = number + " " + cleanBoard;
                if (string.Equals(trimmed, numberAndBoard, StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return true;
    }

    internal bool RefreshPostBody()
    {
        bool summary = _automatic && HasAutomaticBodyText(_automaticText.Text, AutomaticCapture)
            && (!_useReplyPreview || Replies.Opening == null);
        bool replies = !_automatic || _useReplyPreview && Replies.Opening != null;
        bool changed = _automaticText.IsVisible != summary || Replies.IsVisible != replies;
        _automaticText.IsVisible = summary;
        Replies.IsVisible = replies;
        return changed;
    }

    private void Present()
    {
        _post.Present(_build, _replyCount is { } count
            ? "#" + _number + " · " + Texts.Count("media.post.replyCount", count)
            : "#" + _number, autoReady: _automatic && AutomaticCapture != null && (_automaticText.IsVisible || _useReplyPreview && Replies.Opening != null));
    }

    internal void PresentLinks(InlineLinkTarget? number, InlineLinkTarget? board, InlineLinkTarget? title)
    {
        _postLink.Present(number);
        _boardLink.Present(board);
        _threadLink.Present(title);
        _links.IsVisible = number != null || board != null || title != null;
    }

    internal void Clear()
    {
        PresentLinks(null, null, null);
        _number = null;
        _replyCount = null;
        _useReplyPreview = _previewEmpty = false;
        _automaticRoom = 0;
        _automaticText.Text = null;
        _automaticText.IsVisible = false;
        AutomaticCapture = null;
        _post.Clear();
        Replies.Clear();
        Read.IsVisible = Read.IsEnabled = false;
    }

    internal void Localize()
    {
        Read.Content = Texts.T(_useReplyPreview ? "media.post.allReplies" : "media.post.read");
        if (_number != null) Present();
    }

}
