using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan;

/// <summary>
/// The tag list of the media page's Booru mode. One virtualized list (one stop of the Tab key) holds both groups,
/// their headings and their "Show all" rows (MediaTagList.Arrange). Above it: the title with the order switch (count | name) and a search
/// box over the tag names; below the title a polite status line ("Counting…"). A click on a tag shows only media with it, Alt+click (or
/// Shift+click) hides them; Enter and Shift+Enter do the same from the keyboard, Delete takes the tag out of the filter, and the Menu key,
/// Shift+F10 or a right-click open the row's menu (include, exclude, show only this, copy the name, remove). Enter or a click on a heading
/// collapses or opens its group (Left/Right too), on "Show all" it lists the rest. The page does the filtering; this control only says what
/// the user asked for. Every row has a name with its count and state for a screen reader.
/// </summary>
internal sealed class MediaTagSidebar : UserControl
{
    /// <summary>The default width of the column in dip (MP5: the user's width is a setting, <see cref="MeowChan.Config.MediaTagListWidthMinimum"/> to <see cref="MeowChan.Config.MediaTagListWidthMaximum"/>; the page's body row sets it).</summary>
    internal const double ColumnWidth = MeowChan.Config.MediaTagListWidthDefault;

    /// <summary>
    /// The head width in dip under which the order box leaves the title's row and takes a full line of its own: the default 256 dip list
    /// (232 dip of head) stays on one line, the 180–210 dip range cannot hold the title and the widest order box ("Anzahl | Name",
    /// RU "Количество | Имя") side by side.
    /// </summary>
    private const double SharedHeadWidth = 224;
    private const double MaximumHorizontalHeadWidth = 320;

    // Narrow-window sweep: the title shares the head with the order box in a list that can be 180 dip narrow; trimmed, its full text is the tooltip.
    private readonly TextBlock _title = new TrimTipTextBlock { Name = "MediaTagSidebarTitle", Classes = { "section-title" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TwoWayToggle _sort = new() { Name = "MediaTagSidebarSort", VerticalAlignment = VerticalAlignment.Center };
    private readonly SearchBox _search = new() { Name = "MediaTagSidebarSearch", Debounce = TimeSpan.FromMilliseconds(150), MaxLength = MediaFilterTerm.MaximumSourceTagLength };
    private readonly TextBlock _status = new() { Name = "MediaTagSidebarStatus", Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly WorkspaceEmptyState _empty = WorkspaceEmptyState.Create("MediaTagSidebarEmpty", string.Empty, iconRole: "tag");
    private readonly MountedListBox _list = new() { Name = "MediaTagSidebarList", SelectionMode = SelectionMode.Single };
    private readonly PanelCloseButton _close = new("MediaTagSidebarClose") { IsVisible = false };
    private static readonly ITemplate<Panel?> SidePanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
    private static readonly ITemplate<Panel?> ColumnsPanel = new FuncTemplate<Panel?>(() => new MediaTagColumnsPanel());
    /// <summary>The title and search occupy the first two toolbar lines. The narrow sort selector is below both.</summary>
    private readonly Grid _head = new()
    {
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"),
        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
        ColumnSpacing = WorkspaceMetrics.Space8
    };
    private readonly Border _searchGap = ToolbarGap();
    private readonly Border _narrowSortGap = ToolbarGap();
    private readonly Border _body;
    private readonly Grid _layout = new()
    {
        RowDefinitions = new RowDefinitions("Auto,Auto,*"),
        [!Grid.RowSpacingProperty] = new DynamicResourceExtension(DesignTokenKeys.LayoutSpaceControlGap)
    };
    private readonly Panel _listArea;
    private readonly HashSet<MediaTagGroup> _showAll = new();
    private readonly HashSet<MediaTagGroup> _collapsed = new();
    private MediaTagCountResult? _counts;
    private IReadOnlyList<MediaFilterTerm> _terms = Array.Empty<MediaFilterTerm>();
    private IReadOnlyList<MediaTagListItem> _items = Array.Empty<MediaTagListItem>();
    private ContextMenuTarget? _menuTarget;
    private bool _localizing, _counting, _horizontal;

    /// <summary>Called for a gesture on a tag row: the row's term (included polarity) and the change the gesture makes.</summary>
    internal Action<MediaFilterTerm, MediaTagListChange>? Changed { get; set; }
    /// <summary>"Show only this" from a row's menu: the tag included, every other tag of its group out of the filter.</summary>
    internal Action<MediaFilterTerm>? ShowOnly { get; set; }
    /// <summary>Copies a tag's name.</summary>
    internal Action<string>? CopyName { get; set; }
    /// <summary>The order changed by the user (the page saves it).</summary>
    internal Action<MediaTagListSort>? SortChanged { get; set; }
    /// <summary>The name of an own tag by id (null: deleted).</summary>
    internal Func<Guid, string?> OwnName { get; set; } = _ => null;
    /// <summary>The top-N of each group (a setting, read at every rebuild).</summary>
    internal Func<int> Top { get; set; } = () => MeowChan.Config.MediaTagListTopDefault;

    internal event Action? CloseRequested;
    internal event Action? HorizontalExtentChanged;

    internal (double HeadHeight, double ContentWidth, double Inset) HorizontalExtent(double width)
    {
        Thickness padding = _body.Padding;
        double contentWidth = Math.Max(0, width - padding.Left - padding.Right);
        Size max = new(Math.Min(contentWidth, MaximumHorizontalHeadWidth), double.PositiveInfinity);
        _head.Measure(max);
        _status.Measure(new Size(_head.DesiredSize.Width, double.PositiveInfinity));
        _close.Measure(new Size(contentWidth, double.PositiveInfinity));
        double gap = _layout.ColumnSpacing;
        return (Math.Max(_close.DesiredSize.Height, _head.DesiredSize.Height
                + (_status.IsVisible ? _layout.RowSpacing + _status.DesiredSize.Height : 0)),
            Math.Max(0, contentWidth - _head.DesiredSize.Width - _close.DesiredSize.Width - 2 * gap),
            padding.Top + padding.Bottom);
    }

    internal ListBox List => _list;
    internal Control HeaderRow => _head;
    internal SearchBox Search => _search;
    internal TwoWayToggle SortSwitch => _sort;
    internal TextBlock Status => _status;
    /// <summary>The rows shown now (tests and smokes).</summary>
    internal IReadOnlyList<MediaTagListItem> Items => _items;
    internal MediaTagListSort Sort
    {
        get => _sort.SelectedIndex == 1 ? MediaTagListSort.Name : MediaTagListSort.Count;
        set
        {
            _localizing = true;
            try { _sort.SelectedIndex = value == MediaTagListSort.Name ? 1 : 0; }
            finally { _localizing = false; }
            Rebuild();
        }
    }

    internal MediaTagSidebar()
    {
        Name = "MediaTagSidebar";
        _search.ShowSearchIcon = true;
        _search.HorizontalAlignment = HorizontalAlignment.Stretch;
        _search[!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput);
        _head.Children.Add(new Border
        {
            IsHitTestVisible = false,
            [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput)
        });
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _head.Background = Brushes.Transparent;
        _head.Children.Add(_title);
        Grid.SetColumn(_sort, 1);
        _list.ItemsPanel = SidePanel;
        _list.ItemTemplate = new FuncDataTemplate<MediaTagListItem>((_, _) => new MediaTagListRowView(), supportsRecycling: true);
        RecycledListContent.Install(_list, content => ((MediaTagListRowView)content).Horizontal = true, enabled: () => _horizontal);
        _list.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < _items.Count) Describe(e.Container, _items[e.Index]);
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        // The search occupies the second row in both widths. The narrow sort selector moves below it.
        Grid.SetRow(_search, 2);
        Grid.SetColumnSpan(_search, 2);
        Grid.SetRow(_searchGap, 1);
        Grid.SetRow(_narrowSortGap, 3);
        _head.Children.Add(_searchGap);
        _head.Children.Add(_narrowSortGap);
        _head.Children.Add(_sort);
        _head.Children.Add(_search);
        _close.Click += (_, _) => CloseRequested?.Invoke();
        _close.VerticalAlignment = VerticalAlignment.Top;
        _layout.Children.Add(_head);
        _layout.Children.Add(_status); Grid.SetRow(_status, 1);
        _listArea = new Panel { Children = { _list, _empty } };
        Grid.SetRow(_listArea, 2);
        _layout.Children.Add(_listArea);
        _layout.Children.Add(_close);
        KeyboardNavigation.SetTabIndex(_sort, 0);
        KeyboardNavigation.SetTabIndex(_search, 1);
        KeyboardNavigation.SetTabIndex(_list, 2);
        KeyboardNavigation.SetTabIndex(_close, 3);
        _body = new Border
        {
            Child = _layout, Classes = { "workspace-section-flush" },
            [!Border.PaddingProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPage)
        };
        Content = _body;
        _sort.SelectionChanged += (_, _) =>
        {
            if (_localizing) return;
            Rebuild();
            SortChanged?.Invoke(Sort);
        };
        _search.QueryChanged += (_, _) => Rebuild();
        _list.AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble);
        _list.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) =>
        {
            ContextMenuHost.Install(_list, ComposeMenu, () => _list.Focus(NavigationMethod.Tab));
            // Tunnel handlers on this control run newest first. Capture before the host handles a key or a Ctrl+press.
            _menuTarget = new ContextMenuTarget(_list);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _menuTarget?.Detach();
            _menuTarget = null;
        };
        Localize();
    }

    /// <summary>
    /// The title and sort share the first row when the width reaches <see cref="SharedHeadWidth"/>.
    /// In a narrower sidebar the sort moves below the search, which stays on the second line.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (_horizontal) return base.MeasureOverride(availableSize);
        bool shared = availableSize.Width - _body.Padding.Left - _body.Padding.Right >= SharedHeadWidth;
        Grid.SetRow(_sort, shared ? 0 : 4);
        Grid.SetColumn(_sort, shared ? 1 : 0);
        Grid.SetColumnSpan(_sort, shared ? 1 : 2);
        _sort.HorizontalAlignment = shared ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _narrowSortGap.IsVisible = !shared;
        // On its own line the box is the only content of the right column: zero it and span the title across both columns so the
        // title keeps the whole width including the column gap instead of losing ColumnSpacing to an empty second column.
        _head.ColumnDefinitions[1].Width = shared ? GridLength.Auto : new GridLength(0);
        Grid.SetColumnSpan(_title, shared ? 1 : 2);
        return base.MeasureOverride(availableSize);
    }

    internal void SetBelowTopDock(bool below) =>
        _body[!Border.PaddingProperty] = new DynamicResourceExtension(below ? WorkspaceTokens.InsetPageColumn : WorkspaceTokens.InsetPage);
    internal Control? FocusedControl() => IsKeyboardFocusWithin
        ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;

    internal void RestoreDockFocus(Control prior)
    {
        TopLevel? root = TopLevel.GetTopLevel(this);
        bool inList = prior == _list || RowAt(prior) != null;
        Dispatcher.UIThread.Post(() =>
        {
            if (root == null || TopLevel.GetTopLevel(this) != root || !IsEffectivelyVisible) return;
            object? current = root.FocusManager?.GetFocusedElement();
            if (current is not (null or TopLevel) && current != prior && current != _list) return;
            if (inList)
            {
                if (_list.SelectedIndex >= 0)
                {
                    _list.ScrollIntoView(_list.SelectedIndex);
                    if (_list.ContainerFromIndex(_list.SelectedIndex)?.Focus(NavigationMethod.Tab) == true) return;
                }
                _list.Focus(NavigationMethod.Tab);
            }
            else if (prior.IsEffectivelyVisible) prior.Focus(NavigationMethod.Tab);
            else _list.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    internal void SetHorizontal(bool horizontal)
    {
        if (_horizontal == horizontal) return;
        Control? focus = FocusedControl();
        _horizontal = horizontal;
        _list.ItemsPanel = horizontal ? ColumnsPanel : SidePanel;
        _title.Text = Texts.T(horizontal ? "media.toolbar.tagsLabel" : "media.tags.title");
        _close.IsVisible = horizontal;
        _narrowSortGap.IsVisible = false;
        _head.MaxWidth = horizontal ? MaximumHorizontalHeadWidth : double.PositiveInfinity;
        _head.ColumnDefinitions[0].Width = horizontal ? GridLength.Auto : GridLength.Star;
        _head.ColumnDefinitions[1].Width = GridLength.Auto;
        _search.MinWidth = horizontal ? ColumnWidth : 0;
        _sort.HorizontalAlignment = HorizontalAlignment.Right;
        _layout.ColumnDefinitions = horizontal ? new ColumnDefinitions("Auto,*,Auto") : new ColumnDefinitions();
        _layout.ColumnSpacing = horizontal ? WorkspaceMetrics.Space8 : 0;
        Grid.SetColumn(_listArea, horizontal ? 1 : 0);
        Grid.SetRow(_listArea, horizontal ? 0 : 2);
        Grid.SetRowSpan(_listArea, horizontal ? 3 : 1);
        Grid.SetColumn(_close, horizontal ? 2 : 0);
        Grid.SetRow(_sort, 0);
        Grid.SetColumn(_sort, 1);
        Grid.SetColumnSpan(_sort, 1);
        if (focus != null) RestoreDockFocus(focus);
        else if (_list.SelectedItem is MediaTagListItem selected)
            Dispatcher.UIThread.Post(() =>
            {
                if (IsEffectivelyVisible && _horizontal == horizontal && Equals(_list.SelectedItem, selected))
                    _list.ScrollIntoView(selected);
            }, DispatcherPriority.Loaded);
        InvalidateMeasure();
    }

    private static Border ToolbarGap() => new()
    {
        IsHitTestVisible = false,
        [!HeightProperty] = new DynamicResourceExtension(DesignTokenKeys.LayoutSpaceControlGap)
    };

    internal void Localize()
    {
        _localizing = true;
        try
        {
            _title.Text = Texts.T(_horizontal ? "media.toolbar.tagsLabel" : "media.tags.title");
            string close = Texts.T("media.layout.tagList.close");
            _close.Localize(close, close);
            _sort.SetItems(Texts.T("media.tags.sort.count"), Texts.T("media.tags.sort.name"));
            AutomationProperties.SetName(_sort, Texts.T("media.tags.sort"));
            _search.PlaceholderText = Texts.T("media.tags.search");
            AutomationProperties.SetName(_search, Texts.T("media.tags.search"));
            AutomationProperties.SetName(_list, Texts.T("media.tags.title"));
            string hint = Texts.T("media.tags.hint", PlatformKeyNames.Alt());
            AutomationProperties.SetHelpText(_list, hint);
            AutomationProperties.SetName(this, Texts.T("media.tags.title"));
        }
        finally { _localizing = false; }
        Rebuild();
    }

    /// <summary>The counts of the results now (null: none yet). <paramref name="counting"/> says a newer count is on its way.</summary>
    internal void SetCounts(MediaTagCountResult? counts, bool counting)
    {
        _counts = counts;
        SetCounting(counting);
        Rebuild();
    }

    internal void SetCounting(bool counting)
    {
        _counting = counting;
        UpdateEmptyState();
    }

    /// <summary>The terms of the filter now (which rows are held, and their polarity).</summary>
    internal void SetTerms(IReadOnlyList<MediaFilterTerm> terms)
    {
        _terms = terms.ToArray();
        Rebuild();
    }

    private void Rebuild()
    {
        MediaTagListOptions options = new(Sort, _search.Text, Math.Max(1, Top()), _showAll, _collapsed);
        IReadOnlyList<MediaTagListItem> items = MediaTagList.Arrange(_counts, _terms, options, OwnName);
        if (items.SequenceEqual(_items)) { UpdateEmptyState(); return; }
        string? selected = (_list.SelectedItem as MediaTagListItem)?.Identity;
        bool focused = _list.IsKeyboardFocusWithin;
        Control? focusedElement = focused ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;
        _items = items;
        _list.ItemsSource = items;
        UpdateEmptyState();
        HorizontalExtentChanged?.Invoke();
        if (selected == null) return;
        int index = IndexOf(selected);
        if (index < 0) return;
        _list.SelectedIndex = index;
        if (!focused) return;
        // The containers are replaced with the rows: keyboard focus goes back on the same row once it is laid out.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_list.IsEffectivelyVisible || _list.SelectedIndex != index
                || (_list.SelectedItem as MediaTagListItem)?.Identity != selected) return;
            object? current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (current is Control currentControl && !ReferenceEquals(currentControl, focusedElement)
                && !ReferenceEquals(currentControl, _list) && RowAt(currentControl)?.Identity != selected) return;
            _list.ScrollIntoView(index);
            (_list.ContainerFromIndex(index) ?? (Control)_list).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void UpdateEmptyState()
    {
        bool empty = _items.Count == 0;
        string? text = _counting ? Texts.T("media.tags.counting") : null;
        _status.Text = text;
        bool status = !empty && text != null;
        if (_status.IsVisible != status)
        {
            _status.IsVisible = status;
            HorizontalExtentChanged?.Invoke();
        }
        _empty.IsVisible = empty;
        _empty.IconRole = _counting ? "clock" : "tag";
        if (empty) _empty.Sentence!.Text = text ?? Texts.T("media.tags.none");
    }

    private int IndexOf(string identity)
    {
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Identity == identity) return i;
        return -1;
    }

    private void Describe(Control container, MediaTagListItem item)
    {
        AutomationProperties.SetName(container, item.AccessibleName);
        AutomationProperties.SetHelpText(container, item.Kind == MediaTagListKind.Header ? Texts.T("media.tags.group.hint") : null);
        if (_horizontal && container is ListBoxItem cell)
        {
            cell.MinHeight = 0;
            cell.Padding = new Thickness(4, 0, 8, 0);
            cell.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
    }

    internal static MediaTagListItem? RowAt(object? source) => source is Visual visual
        ? visual.GetSelfAndVisualAncestors().OfType<Control>().Select(control => control.DataContext).OfType<MediaTagListItem>().FirstOrDefault()
        : null;

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (RowAt(e.Source) is not { } row) return;
        bool exclude = e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (Activate(row, exclude ? MediaTagListGesture.Exclude : MediaTagListGesture.Include)) e.Handled = true;
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_list.SelectedItem is not MediaTagListItem row) return;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                if (Activate(row, e.KeyModifiers == KeyModifiers.Shift ? MediaTagListGesture.Exclude : MediaTagListGesture.Include)) e.Handled = true;
                break;
            case Key.Delete or Key.Back when e.KeyModifiers == KeyModifiers.None && row is { Kind: MediaTagListKind.Tag, Polarity: not 0, Term: { } held }:
                Changed?.Invoke(held, MediaTagListChange.Remove);
                e.Handled = true;
                break;
            case Key.Left or Key.Right when e.KeyModifiers == KeyModifiers.None && !_horizontal && row.Kind == MediaTagListKind.Header:
                bool collapse = e.Key == Key.Left;
                if (collapse != _collapsed.Contains(row.Group)) ToggleCollapsed(row.Group);
                e.Handled = true;
                break;
        }
    }

    /// <summary>What a click or Enter on a row does; false when the row does nothing (a note).</summary>
    internal bool Activate(MediaTagListItem row, MediaTagListGesture gesture)
    {
        switch (row.Kind)
        {
            case MediaTagListKind.Header:
                ToggleCollapsed(row.Group);
                return true;
            case MediaTagListKind.More:
                if (!_showAll.Remove(row.Group)) _showAll.Add(row.Group);
                Rebuild();
                return true;
            case MediaTagListKind.Tag when row.Term is { } term:
                MediaTagListChange change = MediaTagList.Resolve(row.Polarity, gesture);
                if (change != MediaTagListChange.None) Changed?.Invoke(term, change);
                return true;
            default:
                return false;
        }
    }

    private void ToggleCollapsed(MediaTagGroup group)
    {
        if (!_collapsed.Remove(group)) _collapsed.Add(group);
        Rebuild();
    }

    // The menu of a tag row: the row under the pointer of a right-click, else the selected one (the Menu key, Shift+F10).
    private ContextMenuBuilder? ComposeMenu()
    {
        MediaTagListItem? row = RowAt(_menuTarget?.Source);
        if (_menuTarget?.IsPointer != true) row ??= _list.SelectedItem as MediaTagListItem;
        if (row is not { Kind: MediaTagListKind.Tag, Term: { } term }) return null;
        ContextMenuBuilder menu = new ContextMenuBuilder().Named(row.AccessibleName);
        if (row.Polarity <= 0) menu.Command("tags.filter-include", () => Changed?.Invoke(term, MediaTagListChange.Include));
        if (row.Polarity >= 0) menu.Command("tags.filter-exclude", () => Changed?.Invoke(term, MediaTagListChange.Exclude));
        menu.Command("tags.filter-only", () => ShowOnly?.Invoke(term));
        menu.Section().Command("tags.copy-name", () => CopyName?.Invoke(row.Name));
        if (row.Polarity != 0) menu.Section().Command("archive.clear-filter", () => Changed?.Invoke(term, MediaTagListChange.Remove));
        return menu;
    }
}

/// <summary>One row of the tag list: a heading (chevron and group name), a tag (state mark, name, count), "Show all" or a note.</summary>
internal sealed class MediaTagListRowView : Border
{
    private const string IncludeMark = "M6,2 L6,10 M2,6 L10,6";
    private readonly IconGlyph _chevron = WorkspaceIcons.CreateChevron(WorkspaceIcons.ChevronRight);
    private readonly Avalonia.Controls.Shapes.Path _mark = new()
    {
        Name = "MediaTagRowMark", Width = 12, Height = 12, Stretch = Stretch.None, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };
    private readonly TextBlock _name = new() { Name = "MediaTagRowName", Classes = { "workspace-body-text" }, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { Name = "MediaTagRowCount", Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Grid _rowLayout;
    private WorkspaceEmptyState? _note;
    internal bool Horizontal { get; set; }
    private string? _geometry;
    private string? _markColorKey;

    public MediaTagListRowView()
    {
        _chevron.IsVisible = false;
        AutomationProperties.SetAccessibilityView(_mark, AccessibilityView.Raw);
        _mark.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetObservable(TextElement.ForegroundProperty));
        _rowLayout = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*,Auto"), ColumnSpacing = WorkspaceMetrics.Space4, MinHeight = WorkspaceMetrics.Space24 };
        _rowLayout.Children.Add(_mark);
        _rowLayout.Children.Add(_chevron);
        _rowLayout.Children.Add(_name); Grid.SetColumn(_name, 1);
        _rowLayout.Children.Add(_count); Grid.SetColumn(_count, 2);
        Child = _rowLayout;
        _mark.AttachedToVisualTree += (_, _) => ApplyMark();
        DataContextChanged += (_, _) => Present();
    }

    private void Present()
    {
        MediaTagListItem? row = DataContext as MediaTagListItem;
        if (!Horizontal && row is { Kind: MediaTagListKind.Note })
        {
            _note ??= WorkspaceEmptyState.Create("MediaTagGroupNote", string.Empty);
            _note.IconRole = "search";
            _note.IsError = row.Key == "unavailable";
            _note.Show(row.Name);
            Child = _note;
            ToolTip.SetTip(this, null);
            return;
        }
        Child = _rowLayout;
        _name.Text = row?.Name;
        _name.FontWeight = row is { Kind: MediaTagListKind.Header } or { Polarity: not 0 } ? FontWeight.SemiBold : FontWeight.Normal;
        _name.Classes.Set("link-text", row?.Kind == MediaTagListKind.More);
        _count.Text = row?.Kind == MediaTagListKind.Tag ? row.Count.ToString("N0", Texts.Culture) : null;
        _chevron.IsVisible = row?.Kind == MediaTagListKind.Header;
        _chevron.Role = row is { Kind: MediaTagListKind.Header, Collapsed: false } ? WorkspaceIcons.ChevronDown : WorkspaceIcons.ChevronRight;
        _geometry = row switch
        {
            { Kind: MediaTagListKind.Tag, Polarity: > 0 } => IncludeMark,
            { Kind: MediaTagListKind.Tag, Polarity: < 0 } => WorkspaceChips.MarkMissing,
            _ => null
        };
        ApplyMarkColor(row);
        ApplyMark();
        // The trimmed group heads carry the same full name as their screen reader text.
        ToolTip.SetTip(this, row?.Kind is MediaTagListKind.Tag or MediaTagListKind.Header or MediaTagListKind.Note ? row?.AccessibleName : null);
    }

    /// <summary>
    /// Colours the state mark by what the row says: an included tag in the accent colour and an excluded one in the error colour,
    /// so a long list scans by colour instead of by glyph; a row without a mark (note, "Show all") goes back to the row's text
    /// colour. Both bindings are local values on the stroke, so the last one wins and a theme change re-resolves the token.
    /// </summary>
    private void ApplyMarkColor(MediaTagListItem? row)
    {
        string? key = row switch
        {
            { Kind: MediaTagListKind.Tag, Polarity: > 0 } => "Workspace.Accent",
            { Kind: MediaTagListKind.Tag, Polarity: < 0 } => "Workspace.Error",
            _ => null
        };
        if (key == _markColorKey) return;
        _markColorKey = key;
        if (key is null)
            _mark.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetObservable(TextElement.ForegroundProperty));
        else
            _mark[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = new DynamicResourceExtension(key);
    }

    private void ApplyMark()
    {
        _mark.IsVisible = _geometry != null;
        if (!_mark.IsAttachedToVisualTree() || _geometry == null || Equals(_mark.Tag, _geometry)) return;
        _mark.Data = Geometry.Parse(_geometry);
        _mark.Tag = _geometry;
    }
}
