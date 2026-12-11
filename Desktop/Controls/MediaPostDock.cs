using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Allocates the post area without moving the stage or its video surface in the visual tree.</summary>
internal sealed class MediaPostDock : Panel
{
    internal const double HeaderHeight = DockStageMetrics.BandHeight;
    private const double BottomPostMinimum = DockStageMetrics.BottomPostMinimumWidth;
    private const double BottomStageMinimum = 296;
    private readonly Grid _stage;
    private readonly Grid _post = new() { RowDefinitions = new("Auto,*,Auto"), ClipToBounds = true };
    private readonly Grid _foot = new() { ColumnDefinitions = new("*,*"), ColumnSpacing = WorkspaceMetrics.Space8,
        Margin = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8, WorkspaceMetrics.Space12, WorkspaceMetrics.Space12) };
    private readonly Button _summary = new()
    {
        Name = "MediaPostDisclosure", Height = HeaderHeight, Classes = { "ghost", "media-post-disclosure" },
        Padding = new Thickness(WorkspaceMetrics.Space12, 0, WorkspaceMetrics.Space4, 0), HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly InlineLinkText _number = new() { Classes = { "media-post-small", "workspace-status-active" } };
    private readonly InlineLinkText _board = new() { Classes = { "workspace-meta", "media-post-small" } };
    private readonly InlineLinkText _title = new() { Classes = { "workspace-body-text" } };
    private readonly TextBlock _age = SingleLine("workspace-meta", "media-post-small");
    private readonly TextBlock _count = SingleLine("workspace-meta");
    private readonly Border _chip;
    private readonly Control _message = CommandBindings.NamedIcon("message-square");
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronUp);
    private (string? Id, string Board, string Title, string Age, int Occurrences)? _description;
    private int? _replyCount;
    private string? _excerpt;
    private bool _expanded, _bottom;
    private bool _exposed = true;
    private InlineLinkTarget? _numberLink, _boardLink, _titleLink;

    internal MediaPostDock(Control stage, MediaPostRepliesView replies)
    {
        Replies = replies;
        // The stage fills row 0 (Tom's R50 finding: a leftover Grid.Row=1 put the picture into the bar's row, the bar floated over
        // the picture and a gap stayed on top); the bar is its own 40 DIP row under the picture.
        Grid.SetRow(stage, 0);
        Grid.SetRowSpan(stage, 1);
        Grid.SetRow(StageBar, 1);
        _stage = new Grid { RowDefinitions = new("*,Auto"), Children = { stage, StageBar }, ClipToBounds = true };
        _post[!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel");
        _title.Classes.Add("media-post-title");
        _number.FontWeight = FontWeight.SemiBold;
        var chipContents = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4,
            VerticalAlignment = VerticalAlignment.Center, Children = { CommandBindings.NamedIcon("message-square", 12), _count } };
        _message.Classes.Add("media-post-glyph");
        _count[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        _chip = new Border { Height = WorkspaceMetrics.IconTitle, Padding = new Thickness(WorkspaceMetrics.Space8, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = chipContents, [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.ChipFill"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Pill") };
        Grid header = new() { ColumnDefinitions = new("Auto,Auto,Auto,*,Auto,Auto,Auto") };
        _message.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
        _number.Margin = _board.Margin = new Thickness(0, 0, WorkspaceMetrics.Space8, 0);
        _chip.Margin = _age.Margin = new Thickness(WorkspaceMetrics.Space8, 0, WorkspaceMetrics.Space4, 0);
        Add(header, _message, 0);
        Add(header, _number, 1);
        Add(header, _board, 2);
        Add(header, _title, 3);
        Add(header, _age, 4);
        Add(header, _chip, 5);
        _chevron.Width = DockStageMetrics.CompactControl;
        Add(header, _chevron, 6);
        _summary.Content = header;
        _summary.Click += (_, _) => ToggleRequested?.Invoke();
        Toggle.Click += (_, _) => ToggleRequested?.Invoke();
        Toggle.Content = CommandBindings.NamedIcon("message-square");
        var thread = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
            Children = { CommandBindings.NamedIcon("eye"), ThreadLabel } };
        Read.Content = thread;
        Add(_foot, Read, 0);
        Add(_foot, Occurrences, 1);
        Grid.SetRow(replies, 1);
        replies.Margin = new Thickness(WorkspaceMetrics.Space12, 0);
        Grid.SetRow(_foot, 2);
        _post.Children.AddRange([_summary, replies, _foot]);
        Read.Classes.Add("media-post-footer-action");
        Occurrences.Classes.Add("media-post-footer-action");
        Children.Add(_stage);
        Children.Add(_post);
        Describe(null, string.Empty, string.Empty, string.Empty, 0);
    }

    internal MediaStageBar StageBar { get; } = new("MediaPostStageBar", "MediaStage");
    internal ToggleButton Toggle { get; } = new()
    {
        Name = "MediaPostToggle", Classes = { "ghost", "media-post-stage-button", "icon-only" },
        Width = WorkspaceMetrics.InputHeight, Height = WorkspaceMetrics.InputHeight, MinWidth = 0, Padding = default, VerticalAlignment = VerticalAlignment.Center
    };
    internal Button Read { get; } = FooterButton("MediaPostRead");
    internal Button Occurrences { get; } = FooterButton("MediaPostOccurrences");
    private TextBlock ThreadLabel { get; } = SingleLine("workspace-body-text");
    internal MediaPostRepliesView Replies { get; }
    internal Action? ToggleRequested { get; init; }
    internal bool IsPostFocused => _post.IsKeyboardFocusWithin;
    internal bool OwnsPostSource(object? source) => source is Visual visual && _post.IsVisualAncestorOf(visual);
    internal bool HasPost => _description?.Id != null;
    internal bool IsExpanded => HasPost && _expanded;
    internal Button Disclosure => _summary;

    internal void SetBottom(bool bottom)
    {
        if (_bottom == bottom) return;
        _bottom = bottom;
        InvalidateMeasure();
    }

    internal void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;
        UpdateDisclosure();
        InvalidateMeasure();
    }

    internal void PresentLinks(InlineLinkTarget? number, InlineLinkTarget? board, InlineLinkTarget? title)
    {
        (_numberLink, _boardLink, _titleLink) = (number, board, title);
        UpdateDisclosure();
    }

    internal void SetContentExposed(bool exposed)
    {
        if (_exposed == exposed) return;
        _exposed = exposed;
        Replies.SetPostNumbersExposed(exposed);
        UpdateDisclosure();
    }

    internal void Describe(string? postId, string board, string title, string age, int occurrences)
    {
        var description = (postId, board, title, age, occurrences);
        if (_description == description) return;
        bool hadPost = HasPost;
        _description = description;
        Occurrences.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space8,
            Children = { CommandBindings.NamedIcon("copy"), SingleLine("workspace-body-text", text: occurrences.ToString("N0")) } };
        Localize();
        if (hadPost != HasPost) InvalidateMeasure();
    }

    internal void SetSummary(int? count, string? excerpt = null)
    {
        _replyCount = count;
        _excerpt = excerpt;
        UpdateDisclosure();
    }

    internal void Localize()
    {
        string hint = CommandBindings.Tooltip("media.post.toggle", keyContext: "media");
        ThreadLabel.Text = Texts.T("media.post.thread");
        AutomationProperties.SetName(Read, Texts.T("media.post.read"));
        ToolTip.SetTip(Read, Texts.T("media.post.read"));
        AutomationProperties.SetName(Occurrences, Texts.T("media.occurrences"));
        ToolTip.SetTip(Occurrences, Texts.T("media.occurrences"));
        ToolTip.SetTip(Toggle, hint);
        AutomationProperties.SetName(Toggle, CommandCatalog.Label("media.post.toggle"));
        UpdateDisclosure();
    }

    private void UpdateDisclosure()
    {
        _post.IsVisible = Toggle.IsVisible = HasPost && _exposed;
        bool expanded = IsExpanded;
        Replies.IsVisible = _foot.IsVisible = expanded;
        _number.Classes.Set("media-post-small", !expanded);
        _number.Classes.Set("media-post-number-open", expanded);
        string? title = expanded ? _description?.Title : CollapsedText(_excerpt, _description?.Title);
        _title.Present(_exposed && expanded ? _titleLink : null, _exposed ? title : null);
        _number.Present(_exposed ? _numberLink : null, _exposed && _description?.Id is { } id ? "#" + id : null);
        _number.Classes.Set("workspace-status-active", !_number.IsLink);
        _board.Present(_exposed && expanded ? _boardLink : null, _exposed ? _description?.Board : null);
        _age.Text = _exposed ? _description?.Age : null;
        _board.IsVisible = expanded;
        _age.IsVisible = expanded && !string.IsNullOrEmpty(_age.Text);
        _message.IsVisible = !expanded;
        _chip.IsVisible = !expanded && _replyCount.HasValue;
        _count.Text = _exposed ? _replyCount?.ToString("N0") : null;
        _chevron.Role = expanded ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronUp;
        Toggle.IsChecked = expanded;
        string label = string.Join(" · ", new[] { _number.Text, expanded ? _board.Text : null, _title.Text,
            _replyCount is { } count ? Texts.Count("media.post.replyCount", count) : null }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
        AutomationProperties.SetName(_summary, _exposed ? label : null);
        ToolTip.SetTip(_summary, _exposed ? label : null);
    }

    internal static string? CollapsedText(string? excerpt, string? title) =>
        excerpt == null || excerpt == title ? null : excerpt.Length == 0 ? title : excerpt;

    /// <summary>Uses the incoming constraint for both panes, independently of their contents.</summary>
    internal static Rect PostBounds(Size size, bool bottom, bool expanded, double? windowWidth = null)
    {
        if (!expanded) return new(0, Math.Max(0, size.Height - HeaderHeight), size.Width, Math.Min(size.Height, HeaderHeight));
        if (SplitBottom(size, bottom))
        {
            double width = Math.Min(size.Width - WorkspaceMetrics.Space8 - BottomStageMinimum,
                Math.Max(BottomPostMinimum, (windowWidth ?? size.Width) * DockStageMetrics.BottomPostWidthShare));
            return new(size.Width - width, 0, width, size.Height);
        }
        double height = Math.Floor(size.Height * DockStageMetrics.SidePostHeightShare);
        return new(0, size.Height - height, size.Width, height);
    }

    private static bool SplitBottom(Size size, bool bottom) => bottom
        && size.Width >= BottomPostMinimum + BottomStageMinimum + WorkspaceMetrics.Space8;

    private Rect StageBounds(Size size, Rect post) =>
        !HasPost ? new(size) : SplitBottom(size, _bottom) && IsExpanded
            ? new(0, 0, Math.Max(0, post.Left - WorkspaceMetrics.Space8), size.Height)
            : new(0, 0, size.Width, post.Top);

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = new(double.IsFinite(availableSize.Width) ? availableSize.Width : 420,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 320);
        Rect post = PostBounds(size, _bottom, IsExpanded, TopLevel.GetTopLevel(this)?.ClientSize.Width);
        _stage.Measure(StageBounds(size, post).Size);
        if (HasPost) _post.Measure(post.Size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Rect post = PostBounds(finalSize, _bottom, IsExpanded, TopLevel.GetTopLevel(this)?.ClientSize.Width);
        _stage.Arrange(StageBounds(finalSize, post));
        if (HasPost) _post.Arrange(post);
        return finalSize;
    }

    internal static void Add(Grid grid, Control control, int column)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static TextBlock SingleLine(string style, string? additional = null, string? text = null)
    {
        TextBlock block = new() { Text = text, Classes = { style }, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (additional != null) block.Classes.Add(additional);
        return block;
    }

    private static Button FooterButton(string name) => new()
    {
        Name = name, Height = WorkspaceMetrics.InputHeight, Classes = { "ghost" }, MinWidth = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
    };
}
