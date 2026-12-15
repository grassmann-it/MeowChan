using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The second view of the tagging page (TG1): the same entries as a grid of thumbnails next to the list. Both are multi-select ListBoxes
// over the same rows and answer the same commands (menu, keys, selection bar); only one is bound and shown at a time. The switch is
// "List | Grid" in the toolbar and is saved per profile. The grid's panel and cell width are the media page's (one tile size): Ctrl+wheel and
// Ctrl+Plus / Minus / 0 over the grid change that one setting (the same input as on the media page), so both pages always show the same size.
public sealed partial class TaggingPage
{
    private readonly ListBox _grid = new TaggingResultList() { Name = "TaggingGrid", SelectionMode = SelectionMode.Multiple, Classes = { "workspace-selection-bar" }, IsVisible = false };
    private readonly TwoWayToggle _viewSwitch = new() { Name = "TaggingViewSwitch" };
    private TaggingViewMode _viewMode = TaggingViewMode.List;
    private ContextMenuHost? _gridMenuHost;
    private bool _rendering;
    private MediaTileAppearance _tileAppearance = MediaTileMetrics.StandardTagging;
    private MediaTileSize _currentTileSize = MediaTileSize.Medium;

    internal MediaTileAppearance TileAppearance => _tileAppearance;

    /// <summary>The tile size both pages share (the media page's setting); the default keeps the page usable in tests and before the shell wires it.</summary>
    internal Func<MediaTileSize>? ReadMediaTileSize { get; set; }
    /// <summary>Applies and saves a tile size the person chose over the grid (the shell: the media page's setting); false when it was not taken.</summary>
    internal Func<MediaTileSize, bool>? ChooseMediaTileSize { get; set; }
    private TileSizeInput? _tileSizeInput;
    /// <summary>The grid's tile size input (tests and smokes).</summary>
    internal TileSizeInput? MediaTileSizeInput => _tileSizeInput;

    /// <summary>The view the person picked: the shell saves it for the profile.</summary>
    internal Action<TaggingViewMode>? SaveViewMode { get; set; }
    internal TaggingViewMode ViewMode => _viewMode;
    internal TwoWayToggle ViewSwitch => _viewSwitch;
    internal ToggleButton ListViewAction => _viewSwitch.First;
    internal ToggleButton GridViewAction => _viewSwitch.Second;
    internal ListBox TileGrid => _grid;
    /// <summary>The list that shows the entries now: the table in the list view, the tile grid in the grid view.</summary>
    internal ListBox ShownList => ActiveList;

    private ListBox ActiveList => _viewMode == TaggingViewMode.Grid ? _grid : _list;
    private ContextMenuHost? ActiveMenuHost => _viewMode == TaggingViewMode.Grid ? _gridMenuHost : _menuHost;

    private void InitializeGrid()
    {
        ListViewAction.Name = "TaggingListView";
        GridViewAction.Name = "TaggingGridView";
        AutomationProperties.SetAutomationId(_viewSwitch, "TaggingViewSwitch");
        ApplyTileAppearance(force: true);
        ThemeRuntime.FollowApplied(this, () => ApplyTileAppearance());
        ActualThemeVariantChanged += (_, _) => ApplyTileAppearance();
        AttachedToVisualTree += (_, _) => ApplyTileAppearance();
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _grid.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(Layoutable.MarginProperty, new Thickness(0)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Stretch)
            }
        });
        RecycledListContent.Install(_grid);
        _grid.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem { Content: TaggingQueueTileView tile } item)
                AutomationProperties.SetName(item, AutomationProperties.GetName(tile));
        };
        _grid.ContainerClearing += (_, e) => e.Container.ClearValue(AutomationProperties.NameProperty);
        _gridMenuHost = ContextMenuHost.ForMedia(_grid, ComposeFocusedRowMenu, fallbackFocus: () => FocusContent());
        InstallRowContext(_grid);
        _grid.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        _grid.DoubleTapped += OnRowGalleryDoubleTapped;
        _grid.SelectionChanged += OnSelectionChanged;
        InstallMiddleClick(_grid);
        _tileSizeInput = TileSizeInput.Install(_grid, TileSizeCommands.Media, () => ReadMediaTileSize?.Invoke() ?? _currentTileSize,
            size =>
            {
                if (ChooseMediaTileSize?.Invoke(size) != true) return false;
                _currentTileSize = size;
                ApplyTileAppearance();
                return true;
            });
        _viewSwitch.SelectionChanged += (_, _) =>
            SetViewMode(_viewSwitch.SelectedIndex == 0 ? TaggingViewMode.List : TaggingViewMode.Grid, save: true);
        AutomationProperties.SetName(_grid, Texts.T("tagging.page.listName"));
    }

    private void ApplyTileAppearance(bool force = false)
    {
        double captionLineHeight = DesignTokenRuntime.Current(ActualThemeVariant).Typography.Small.LineHeightDip;
        MediaTileAppearance next = MediaTileMetrics.ForTagging(ReadMediaTileSize?.Invoke() ?? _currentTileSize, captionLineHeight);
        if (!force && next == _tileAppearance) return;
        // The row at the top of the view stays at the top of the view while the cells grow or shrink (the panel and the tiles are made again).
        (int Index, double Offset)? anchor = force ? null : _grid.GetVisualDescendants().OfType<MediaTilePanel>().FirstOrDefault()?.CaptureAnchor();
        _tileAppearance = next;
        _grid.ItemsPanel = new FuncTemplate<Panel?>(() =>
        {
            var panel = new MediaTilePanel { ColumnWidth = next.CellWidth, ItemHeight = next.CellHeight, NavigateAcrossRowEdges = true };
            panel.SetMediaGridGeometry(next.Gap, next.CaptionHeight);
            return panel;
        });
        _grid.ItemTemplate = new FuncDataTemplate<TaggingQueueRow>((_, _) =>
            new TaggingQueueTileView(_thumbnails, next, GridBadgeDataOf, captionLineHeight));
        _grid.InvalidateMeasure();
        if (anchor is { } kept)
            Dispatcher.UIThread.Post(() =>
            {
                if (_queueWork.Ended) return;
                _grid.GetVisualDescendants().OfType<MediaTilePanel>().FirstOrDefault()
                    ?.RestoreAnchor(kept.Index, -Math.Min(-kept.Offset, _tileAppearance.CellHeight - 1));
            }, DispatcherPriority.Background);
    }

    private (int? Tags, bool Favorite, int? Rating) GridBadgeDataOf(TagQueueItem item)
    {
        if (_userData is not { } data) return default;
        MediaLibraryEntry entry = EntryOf(item);
        return (data.OwnTagCount(MediaTagSubjects.Of(entry)),
            data.FavoritesAvailable && data.IsFavorite(entry), data.RatingsAvailable ? data.RatingOf(entry) : null);
    }

    private void RefreshGridDecisions()
    {
        _userData = ReadUserData?.Invoke();
        foreach (Control container in _grid.GetRealizedContainers())
        {
            if (container is not ListBoxItem { Content: TaggingQueueTileView tile }) continue;
            tile.RefreshBadges();
            AutomationProperties.SetName(container, AutomationProperties.GetName(tile));
        }
        UpdateActions();
        RefreshPanelActions();
    }

    private void LocalizeView()
    {
        AutomationProperties.SetName(_viewSwitch, Texts.T("tagging.page.view"));
        string list = Texts.T("tagging.page.view.list"), grid = Texts.T("tagging.page.view.grid");
        DescribeView(ListViewAction, list, Texts.T("tagging.page.view.list.hint"));
        DescribeView(GridViewAction, grid, Texts.T("tagging.page.view.grid.hint"));
        SetHeaderContent(ListViewAction, "list", list);
        SetHeaderContent(GridViewAction, "grid", grid);
        _header.InvalidateProjection();
        AutomationProperties.SetName(_grid, Texts.T("tagging.page.listName"));
    }

    private static void DescribeView(ToggleButton button, string name, string hint)
    {
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, hint);
        ToolTip.SetTip(button, hint);
    }

    /// <summary>Restores the saved view (the shell, when the page is built); nothing is saved back.</summary>
    internal void RestoreViewMode(TaggingViewMode mode) => SetViewMode(mode, save: false);

    /// <summary>
    /// Shows the entries as the table or as tiles. The selection and the lead entry stay (by key), the keyboard goes with them when it was
    /// in the list, and the choice is saved when it came from the person.
    /// </summary>
    internal void SetViewMode(TaggingViewMode mode, bool save)
    {
        if (mode == _viewMode) return;
        TagQueueKey[] keys = SelectedKeys();
        TagQueueKey? lead = Lead?.Key;
        bool focus = ActiveList.IsKeyboardFocusWithin;
        TagQueueKey? focused = FocusedResultKey();
        _viewMode = mode;
        _viewSwitch.SelectedIndex = mode == TaggingViewMode.Grid ? 1 : 0;
        Render(keys, lead);
        RefreshWorkView();
        if (save) SaveViewMode?.Invoke(mode);
        if (focus || lead != null)
            Dispatcher.UIThread.Post(() =>
            {
                if (_queueWork.Ended || !IsEffectivelyVisible) return;
                if (lead is { } key && _rows.FirstOrDefault(row => row.Key == key) is { } row) ActiveList.ScrollIntoView(row);
                if (focus) FocusContent(focused);
            }, DispatcherPriority.Input);
    }

    // The selection of either list: the commands, the selection bar and the count follow it (not while the rows are being replaced).
    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_rendering) return;
        RefreshCommandStates();
        UpdateSelectionBar();
    }
}
