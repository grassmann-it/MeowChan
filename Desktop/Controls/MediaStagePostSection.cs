using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>The Media page's existing post reader inside the stage's disclosure section.</summary>
internal sealed class MediaStagePostSection : Decorator
{
    private readonly MediaInfoSection _post;
    private readonly StackPanel _body;
    private readonly TextBlock _automaticText = new()
    {
        Name = "MediaStagePostText", Classes = { "workspace-body-text" }, TextWrapping = TextWrapping.Wrap, IsVisible = false
    };
    private readonly Func<Control> _build;
    private readonly InlineLinkText _postLink = new(), _boardLink = new(), _threadLink = new();
    private readonly Grid _links = new() { ColumnDefinitions = new("Auto,Auto,*"), ColumnSpacing = WorkspaceMetrics.Space4 };
    private string? _number;
    private int? _replyCount;
    private bool _automatic;
    internal MediaPostCapture? AutomaticCapture { get; private set; }

    internal MediaStagePostSection(ReaderMediaSidebar sidebar, Control picture, MediaPostRepliesView replies)
    {
        Replies = replies;
        // The reply list is itself a bounded viewport inside the section.
        Replies.MaxHeight = 440;
        Grid.SetColumn(_boardLink, 1);
        Grid.SetColumn(_threadLink, 2);
        _links.Children.AddRange([_postLink, _boardLink, _threadLink]);
        _body = new StackPanel { Spacing = WorkspaceMetrics.Space4, Children = { _links, _automaticText, Replies, Read } };
        _build = () => _body;
        _post = sidebar.CreatePostSection();
        _post.Header.Name = "MediaPostDisclosure";
        Child = sidebar.PlaceStageSections(picture, StageBar, _post, horizontalInfo: true);
        ((MediaStageLayout)Child).Sections.PresentationChanged += () => ExpandedChanged?.Invoke(_post.Expanded);
        Localize();
        Clear();
    }

    internal MediaStageBar StageBar { get; } = new("MediaPostStageBar", "MediaStage");
    internal Button Read { get; } = new() { Name = "MediaPostRead", Height = WorkspaceMetrics.InputHeight, Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal MediaPostRepliesView Replies { get; }
    internal DisclosureButton Disclosure => _post.Header;
    internal Action<bool>? ExpandedChanged { get; set; }
    internal bool HasPost => _number != null && _post.HasContent;
    internal bool IsExpanded => _post.Expanded;
    internal bool IsPostFocused => _post.IsKeyboardFocusWithin;
    internal bool OwnsPostSource(object? source) => source is Visual visual && _post.IsVisualAncestorOf(visual);

    internal void SetExpanded(bool expanded)
    {
        ((MediaStageLayout)Child!).Sections.Restore(expanded,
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
        _automatic = automatic;
        AutomaticCapture = capture;
        _automaticText.Text = text;
        RefreshPostBody();
        if (_number != null) Present();
        if (bodyChanged) _post.InvalidateBodyMeasure();
    }

    internal void RefreshPostBody()
    {
        bool summary = !string.IsNullOrWhiteSpace(_automaticText.Text) && (_automatic || Replies.Opening == null);
        _automaticText.IsVisible = summary;
        Replies.IsVisible = !_automatic && !summary;
    }

    private void Present()
    {
        _post.Present(_build, _replyCount is { } count
            ? "#" + _number + " · " + Texts.Count("media.post.replyCount", count)
            : "#" + _number, autoReady: _automatic && AutomaticCapture != null);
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
        _automaticText.Text = null;
        _automaticText.IsVisible = false;
        AutomaticCapture = null;
        _post.Clear();
        Replies.Clear();
        Read.IsEnabled = false;
    }

    internal void Localize()
    {
        Read.Content = Texts.T("media.post.read");
        if (_number != null) Present();
    }

}
