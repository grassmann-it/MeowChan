using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Tags;

namespace MeowChan.Desktop;

/// <summary>
/// One tile of the tagging page's grid (TG1): the preview (the media page's thumbnail path), the shared media badges on the corners of the
/// tile's slot (<see cref="TaggingTileBadges"/>, MB1b; the same place on every tile of a row, the play mark on the picture), a selection check and, under the picture, the file name and the entry's number (semibold with a mark where the
/// walk continues). Built once per container and filled from the <see cref="TaggingQueueRow"/> it is given. The tile's
/// name for assistive technology and its tooltip are <see cref="TaggingQueueRow.TileName"/> (the badges' sentence is part of it; the badge
/// view itself is not in the accessibility tree and takes no focus); the selection is the list item's (the check only repeats it, never colour alone).
/// </summary>
internal sealed class TaggingQueueTileView : Border
{
    private readonly Func<TagQueueItem, (int? Tags, bool Favorite, int? Rating)> _readBadges;
    private readonly TaggingThumbnail _preview;
    private readonly TaggingTileBadges _badges = new(fixedSlot: true);
    private readonly Border _selected = WorkspaceChips.CreateSelectionCheck("TaggingTileSelected", keepLayout: true);
    private readonly Grid _imageHost;
    private readonly TranslateTransform _checkOffset = new();
    // r92: the name shows its full text as a tip only while it is shortened; the tile itself has no tip (the long row sentence is its accessible name).
    private readonly TextBlock _name = new TrimTipTextBlock { MaxLines = 1, TextTrimming = MediaFileNameTrimming.Instance };
    // The number is a caption (MB1b): "#3", semibold and marked where "continue" starts.
    private readonly TextBlock _number = new() { MaxLines = 1, Margin = new Thickness(WorkspaceMetrics.Space4, 0, 0, 0), Classes = { "tnum" } };
    private readonly TaggingQueueNextMarker _next = new();
    private readonly TextBlock _group = new() { MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "muted" } };
    /// <summary>The space the selection check keeps from the slot's right edge when no badge sits in that corner (dip).</summary>
    internal const double CheckInset = 6, CheckGap = WorkspaceMetrics.Space4;
    private IDisposable? _selection;

    internal TaggingQueueTileView(TaggingThumbnails thumbnails, MediaTileAppearance appearance,
        Func<TagQueueItem, (int? Tags, bool Favorite, int? Rating)> readBadges, double lineHeight)
    {
        AutomationProperties.SetAutomationId(this, "TaggingQueueTile");
        AutomationProperties.SetAutomationId(_badges.View, "TaggingTileBadges");
        _readBadges = readBadges;
        _name.LineHeight = _number.LineHeight = _group.LineHeight = lineHeight;
        _name.Height = _number.Height = _group.Height = lineHeight;
        Classes.Add("tagging-tile");
        _preview = new TaggingThumbnail(showText: true) { Source = thumbnails };
        _imageHost = new Grid { Height = appearance.PreviewHeight, Children = { _preview, _badges.View, _selected } };
        AutomationProperties.SetAccessibilityView(_preview, AccessibilityView.Raw);
        _selected.HorizontalAlignment = HorizontalAlignment.Right;
        _selected.VerticalAlignment = VerticalAlignment.Top;
        _selected.Margin = new Thickness(0, CheckInset, CheckInset, 0);
        _preview[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0");
        _selected.RenderTransform = _checkOffset;
        AutomationProperties.SetAccessibilityView(_number, AccessibilityView.Raw);
        _badges.View.PlanChanged += PlaceCheck; // other badge limits can move the badges, and the check keeps clear of them
        _preview.PictureChanged += PlaceBadges;
        _preview.PreviewExposureChanged += RefreshBadges;
        _preview.PropertyChanged += (_, change) =>
        {
            if (change.Property == LocalPreviewPolicy.ActiveProperty) _preview.RefreshLocalPreviewPrivacy();
        };
        DockPanel.SetDock(_number, Dock.Right);
        DockPanel.SetDock(_next, Dock.Right);
        DockPanel caption = new() { Children = { _number, _next, _name } };
        Grid.SetRow(caption, 1);
        Grid.SetRow(_group, 2);
        AutomationProperties.SetAutomationId(_group, "TaggingTileGroup");
        Border selection = WorkspaceChips.CreateTileFrame();
        selection.Classes.Add("tile-container-selection");
        selection.Classes.Add("tile-grid-outline");
        Child = new Grid
        {
            Margin = new Thickness(WorkspaceMetrics.Space4), RowSpacing = WorkspaceMetrics.Space4,
            RowDefinitions = new RowDefinitions
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(lineHeight, GridUnitType.Pixel),
                new RowDefinition(lineHeight, GridUnitType.Pixel)
            },
            Children = { _imageHost, selection, caption, _group }
        };
        AttachedToVisualTree += (_, _) => { _selection?.Dispose(); _selection = WorkspaceChips.ObserveSelection(this, _selected, keepLayout: true); };
        DetachedFromVisualTree += (_, _) =>
        {
            _selection?.Dispose();
            _selection = null;
            WorkspaceChips.ShowSelection(_selected, false, keepLayout: true);
        };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width))
            _imageHost.Height = MediaTileMetrics.ImageHeight(availableSize.Width - WorkspaceMetrics.Space8);
        return base.MeasureOverride(availableSize);
    }

    internal TaggingQueueRow? Row { get; private set; }
    internal TaggingThumbnail Preview => _preview;
    internal TaggingTileBadges Badges => _badges;
    /// <summary>The number caption under the picture (smokes).</summary>
    internal TextBlock NumberText => _number;
    /// <summary>The selection check (tests and smokes).</summary>
    internal Border SelectedMark => _selected;
    /// <summary>The name line under the picture (smokes).</summary>
    internal TextBlock NameText => _name;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Show(DataContext as TaggingQueueRow);
    }

    internal void Show(TaggingQueueRow? row)
    {
        Row = row;
        _preview.Item = row?.Item;
        _number.Text = row == null ? null : "#" + row.NumberText;
        _number.FontWeight = row?.Next == true ? FontWeight.SemiBold : FontWeight.Normal;
        _next.Show(row?.Next == true);
        RefreshBadges();
    }

    internal void RefreshBadges()
    {
        TaggingQueueRow? row = Row;
        bool exposed = _preview.MetadataExposed;
        _name.Text = exposed ? row?.Name : row?.KindText;
        _group.Text = exposed ? row?.GroupName : null;
        (int? tags, bool favorite, int? rating) = row == null || !exposed ? default : _readBadges(row.Item);
        _badges.Show(row, tags, _preview.PictureSize, _preview.Bounds.Size, favorite, rating);
        // The row's sentence plus the badges' sentence (kept by the badges until the state or the language changes).
        string description = _badges.Description;
        string? name = row == null ? null : description.Length == 0 ? row.AccessibleName : row.AccessibleName + ", " + description;
        if (!exposed) name = row?.KindText;
        AutomationProperties.SetName(this, name);
        if (this.FindAncestorOfType<ListBoxItem>() is { } item) AutomationProperties.SetName(item, name);
    }

    private void PlaceBadges()
    {
        _badges.Place(_preview.PictureSize, _preview.Bounds.Size);
    }

    private void PlaceCheck()
    {
        Rect frame = MediaBadgeLayout.TileFrame(_preview.Bounds.Size, _preview.PictureSize);
        double reach = TaggingTileBadges.TopRightReach(_badges.View.Plan, frame.Right);
        double inset = reach > 0 ? reach + CheckGap : CheckInset;
        _checkOffset.X = frame.Right - _preview.Bounds.Width + CheckInset - inset;
        _checkOffset.Y = frame.Top;
    }
}
