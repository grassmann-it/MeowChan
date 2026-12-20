using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>
/// One row of the tagging page's queue list: #, preview, type, file, thread or source, own tags,
/// state. Built once per container and filled from the <see cref="TaggingQueueRow"/> it is given, so a recycled container never shows
/// the previous entry. The entry where the walk continues is marked by a semibold number and a "next" glyph, and the state is an icon plus
/// its word, never colour alone.
/// </summary>
internal sealed class TaggingQueueRowView : Grid
{
    internal static readonly AttachedProperty<bool> CompactColumnsProperty =
        AvaloniaProperty.RegisterAttached<TaggingQueueRowView, Control, bool>("CompactColumns", inherits: true);
    private static readonly StyledProperty<bool> CompactDensityProperty =
        AvaloniaProperty.Register<TaggingQueueRowView, bool>("CompactDensity");

    /// <summary>The gap between two columns, in the header and in every row, with or without the preview column.</summary>
    internal const double ColumnGap = WorkspaceMetrics.Space12;
    /// <summary>Layout limits of the table's columns (the file and source widths stand in a 3 : 2 ratio between them).</summary>
    internal const double FileMinWidth = 120, SourceMinWidth = 120, SourceMaxWidth = 420;
    /// <summary>The compact table keeps every column but gives the text columns less room before they start trimming.</summary>
    internal const double CompactFileMinWidth = 72, CompactSourceMinWidth = 56, CompactSourceMaxWidth = 240;
    private const double RatingWidth = 76, CompactRatingWidth = 60;
    private const double CompactKindWidth = 48, CompactGroupWidth = 64, CompactTagsWidth = 40, CompactStateWidth = 96;
    /// <summary>The page's list surface and its header each have 12 dip margins on both sides.</summary>
    internal const double TableViewportInset = 48;

    /// <summary>
    /// The one definition of the columns of the header and of the rows: # · preview (0 wide when hidden) · type · file (3*) · thread or
    /// source (2*, at most <see cref="SourceMaxWidth"/>) · group · tags · state · rating. A fresh set per call (a definition belongs to one grid).
    /// Both grids use these same widths and the same <see cref="ColumnGap"/>, so a scroll bar that narrows the rows moves nothing apart.
    /// </summary>
    internal static ColumnDefinitions BuildColumns(bool showPreview, bool compact = false, bool showKind = true, bool showGroup = true)
    {
        // A grid puts its gap on both sides of a 0 wide column: the column in front of a hidden run gives up one gap per hidden column, and the
        // cells of that column (NumberMargin, TagsMargin) reach into the gaps, so the next visible column still stands one ColumnGap after it.
        double number = NumberWidth - (showPreview ? 0 : ColumnGap) - (!showPreview && !showKind ? ColumnGap : 0);
        double preview = showPreview ? PreviewColumnWidth - (showKind ? 0 : ColumnGap) : 0;
        double tags = (compact ? CompactTagsWidth : 60) - (showGroup ? 0 : ColumnGap);
        return new ColumnDefinitions
        {
            new ColumnDefinition(number, GridUnitType.Pixel),
            new ColumnDefinition(preview, GridUnitType.Pixel),
            new ColumnDefinition(showKind ? (compact ? CompactKindWidth : 64) : 0, GridUnitType.Pixel),
            new ColumnDefinition(3, GridUnitType.Star) { MinWidth = compact ? CompactFileMinWidth : FileMinWidth },
            new ColumnDefinition(2, GridUnitType.Star)
            {
                MinWidth = compact ? CompactSourceMinWidth : SourceMinWidth,
                MaxWidth = compact ? CompactSourceMaxWidth : SourceMaxWidth
            },
            new ColumnDefinition(showGroup ? (compact ? CompactGroupWidth : 104) : 0, GridUnitType.Pixel),
            new ColumnDefinition(tags, GridUnitType.Pixel),
            new ColumnDefinition(compact ? CompactStateWidth : 112, GridUnitType.Pixel),
            new ColumnDefinition(compact ? CompactRatingWidth : RatingWidth, GridUnitType.Pixel)
        };
    }

    /// <summary>The width of the preview column (the picture is <see cref="PreviewSize"/> wide inside it).</summary>
    internal const double PreviewColumnWidth = 64;

    /// <summary>Returns the minimum width needed to keep all nine columns in the table, including their eight gaps.</summary>
    internal static double MinimumTableWidth(bool showPreview, bool compact)
    {
        double file = compact ? CompactFileMinWidth : FileMinWidth;
        double source = compact ? CompactSourceMinWidth : SourceMinWidth;
        double fixedColumns = (showPreview ? NumberWidth : NumberWidth - ColumnGap) + (showPreview ? PreviewColumnWidth : 0) + (compact ? CompactKindWidth : 64) + file + source
            + (compact ? CompactGroupWidth : 104) + (compact ? CompactTagsWidth : 60) + (compact ? CompactStateWidth : 112);
        return fixedColumns + (compact ? CompactRatingWidth : RatingWidth) + ColumnGap * 8;
    }

    /// <summary>
    /// The list region's outer margins and table inset leave 48 dip less for the header. The compact geometry
    /// applies when the standard preview table cannot fit in that region.
    /// </summary>
    internal static bool UseCompactColumns(double listWidth) => double.IsFinite(listWidth) && listWidth > 0
        && MinimumTableWidth(showPreview: true, compact: false) > Math.Max(0, listWidth - TableViewportInset);

    private const double NumberWidth = 48;

    /// <summary>The margin of the number cell (header and rows): it reaches into the gap that the hidden preview column would double.</summary>
    internal static Thickness NumberMargin(bool showPreview, bool showKind = true) =>
        new(0, 0, (showPreview ? 0 : -ColumnGap) + (!showPreview && !showKind ? -ColumnGap : 0), 0);

    /// <summary>The margin of the tags cell (header and rows): it reaches into the gap that the hidden group column would double.</summary>
    internal static Thickness TagsMargin(bool showGroup) => new(showGroup ? 0 : -ColumnGap, 0, 0, 0);

    /// <summary>The preview's edge in the normal and in the compact density (inside the row's own padding).</summary>
    internal const double PreviewSize = 48, CompactPreviewSize = 24;

    private readonly Func<TagQueueItem, int?>? _tagCount;
    private readonly bool _showGroup;
    private readonly Func<TagQueueItem, (bool Favorite, int? Rating, string? Description)>? _decisionOf;
    private readonly TextBlock _number = Cell(TextAlignment.Right);
    private readonly TaggingQueueNextMarker _next = new();
    private readonly TaggingThumbnail _preview;
    private readonly TextBlock _kind = Cell(TextAlignment.Left, muted: true);
    private readonly TextBlock _name = new TrimTipTextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = MediaFileNameTrimming.Instance };
    private readonly ContentControl _favoriteMark = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _ratingMark = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _ratingValue = Cell(TextAlignment.Left, muted: true);
    private readonly TextBlock _source = Cell(TextAlignment.Left, muted: true);
    private readonly TextBlock _group = Cell(TextAlignment.Left, muted: true);
    private readonly TextBlock _tags = Cell(TextAlignment.Right, muted: true);
    private readonly ContentControl _stateIcon = new() { VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly TextBlock _state = Cell(TextAlignment.Left);
    private string? _shownIcon;
    private readonly ThreadTitleSlot _threadTitle;
    private int? _shownTagCount;
    internal Func<TagQueueItem, System.Threading.CancellationToken, System.Threading.Tasks.Task<string?>>? LoadThreadTitle { get; init; }

    internal TaggingQueueRowView(TaggingThumbnails? thumbnails = null, Func<TagQueueItem, int?>? tagCount = null,
        bool showPreview = true, bool compactTable = false, bool showKind = true, bool showGroup = true,
        Func<TagQueueItem, (bool Favorite, int? Rating, string? Description)>? decisionOf = null)
    {
        AutomationProperties.SetAutomationId(this, "TaggingQueueRow");
        AutomationProperties.SetAutomationId(_ratingValue, "TaggingQueueRowRating");
        AutomationProperties.SetAutomationId(_favoriteMark, "TaggingQueueRowFavorite");
        AutomationProperties.SetAutomationId(_tags, "TaggingQueueRowTags");
        AutomationProperties.SetAutomationId(_state, "TaggingQueueRowState");
        _tagCount = tagCount;
        _showGroup = showGroup;
        _decisionOf = decisionOf;
        _threadTitle = new(this, PresentSource);
        showGroup &= !compactTable;
        ColumnDefinitions = BuildColumns(showPreview, compactTable, showKind, showGroup);
        ColumnSpacing = ColumnGap;
        _preview = new TaggingThumbnail(showText: false) { Source = thumbnails, IsVisible = showPreview, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center };
        ApplyDensity(compact: false);
        this[!CompactDensityProperty] = new DynamicResourceExtension("Workspace.Layout.IsCompact");
        AutomationProperties.SetAccessibilityView(_preview, AccessibilityView.Raw);
        StackPanel number = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _next, _number } };
        AutomationProperties.SetAccessibilityView(_stateIcon, AccessibilityView.Raw);
        number.Margin = NumberMargin(showPreview, showKind);
        _kind.IsVisible = showKind;
        _group.IsVisible = showGroup;
        _tags.Margin = TagsMargin(showGroup);
        Children.Add(number);
        StackPanel decisions = new() { Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space4, Children = { _favoriteMark, _ratingMark, _ratingValue } };
        AutomationProperties.SetAccessibilityView(decisions, AccessibilityView.Raw);
        Add(decisions, 8);
        Add(_preview, 1); Add(_kind, 2); Add(_name, 3); Add(_source, 4); Add(_group, 5); Add(_tags, 6);
        Grid state = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = WorkspaceMetrics.Space8, VerticalAlignment = VerticalAlignment.Center };
        SetColumn(_state, 1);
        state.Children.Add(_stateIcon);
        state.Children.Add(_state);
        Add(state, 7);
        _number.Classes.Add("tnum");
        _tags.Classes.Add("tnum");
        _ratingValue.Classes.Add("tnum");
    }

    private void ApplyDensity(bool compact)
    {
        _preview.Width = _preview.Height = compact ? CompactPreviewSize : PreviewSize;
        bool wrap = _preview.IsVisible && !compact;
        _name.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _name.MaxLines = wrap ? 2 : 1;
    }

    internal TaggingQueueRow? Row { get; private set; }
    /// <summary>The preview of this row (test seam).</summary>
    internal TaggingThumbnail Preview => _preview;
    internal TextBlock FileName => _name;

    private void Add(Control control, int column)
    {
        SetColumn(control, column);
        Children.Add(control);
    }

    private static TextBlock Cell(TextAlignment alignment, bool muted = false)
    {
        TrimTipTextBlock text = new() { TextAlignment = alignment, VerticalAlignment = VerticalAlignment.Center };
        if (muted) text.Classes.Add("muted");
        return text;
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        Show(DataContext as TaggingQueueRow);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CompactColumnsProperty)
        {
            bool compact = change.GetNewValue<bool>();
            _group.IsVisible = _showGroup && !compact;
            _tags.Margin = TagsMargin(_group.IsVisible);
            ColumnDefinitions = BuildColumns(_preview.IsVisible, compact, _kind.IsVisible, _group.IsVisible);
        }
        else if (change.Property == CompactDensityProperty)
            ApplyDensity(change.GetNewValue<bool>());
    }

    internal void Show(TaggingQueueRow? row)
    {
        Row = row;
        _number.Text = row?.NumberText;
        _number.FontWeight = row?.Next == true ? FontWeight.SemiBold : FontWeight.Normal;
        _next.Show(row?.Next == true);
        _preview.Item = row?.Item;
        _kind.Text = row?.KindText;
        _name.Text = row?.Name;
        _group.Text = row?.GroupText;
        // TQ5: a known zero reads "0", an unknown count (tags unavailable, or a medium that cannot carry tags) reads "–" (the row's help text says "unknown", AccessibleDetails).
        int? tagCount = row == null ? null : _tagCount?.Invoke(row.Item);
        _shownTagCount = tagCount;
        var load = LoadThreadTitle;
        _threadTitle.Bind(row != null && load != null ? token => load(row.Item, token) : null);
        _tags.Text = row == null ? null : tagCount is { } count ? count.ToString("N0", Localization.Texts.Culture) : "–";
        string? icon = row?.StateIcon;
        if (icon != _shownIcon) { _shownIcon = icon; _stateIcon.Content = icon == null ? null : CommandBindings.IconFromKey(icon, 14); }
        _state.Text = row?.StateText;
        (bool favorite, int? rating, _) = row != null && _decisionOf != null ? _decisionOf(row.Item) : default;
        _favoriteMark.IsVisible = favorite;
        _ratingMark.IsVisible = _ratingValue.IsVisible = rating.HasValue;
        if (favorite) _favoriteMark.Content ??= CommandBindings.TintedIcon("heart-filled", 12, FavoriteStar.Token);
        if (rating.HasValue) _ratingMark.Content ??= CommandBindings.TintedIcon("star-half", 12, RatingStar.Token);
        _ratingValue.Text = rating?.ToString(Localization.Texts.Culture);
        // r92: no tip of its own: the name cell (TrimTipTextBlock) shows the full name only while it is shortened; the decisions are in the row's help text.
    }

    internal void RefreshThreadTitle() => _threadTitle.Restart();

    private void PresentSource(string? title)
    {
        _source.Text = Row is { } row ? TaggingQueueView.SourceText(row.Item, title) : null;
        if (Row is not { } current || this.FindAncestorOfType<ListBoxItem>() is not { } item) return;
        (_, _, string? decisions) = _decisionOf?.Invoke(current.Item) ?? default;
        string details = current.AccessibleDetails(_shownTagCount, _source.Text);
        AutomationProperties.SetHelpText(item, decisions == null ? details : details + " · " + decisions);
    }
}
