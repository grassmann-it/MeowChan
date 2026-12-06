using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.Threading;
using MeowChan.Gallery;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// S3: the media toolbar is one row in three groups. Left: the file name search, which fills the free width of the row up to a fixed cap
// (MediaToolbarLayout.SearchMaxWidth; at least 240 dip), directly followed by the filter toggle (MediaToolbarQuery). Tom 16.11.2026: the order
// (MediaToolbarSort: "Shuffle again" while the order is random, the criterion with its muted "Sort" prefix inside the box, and the direction right
// beside it) sits on the right above the grid and ends at the grid's right edge. Right: "Refresh", "Layout", focus mode, the combined
// sidebar switches and "More" (⋯). The free space between the filter toggle and the order is the spacer,
// at least the group gap (24 dip). UX review 17.11.2026: nothing of the row depends on the selection line under it. M1: the shuffle and
// the refresh are drawn icons in square buttons (name as tooltip and accessible name), so the only text in the query group is the criterion;
// Export all and the saved-ratings manager always sit under More. When the row runs short, the other view tools move under More and the
// sidebar switches stay visible (MediaToolbarLayout).
public sealed partial class MediaPage
{
    // The one item gap of every toolbar row (design language, UX-LEDGER-01): the ActionToolBar's own 8 dip, not a local literal.
    private const double ToolbarGap = ActionToolBarPanel.ItemGap;
    private MediaToolbarLayout.Level _toolbarLevel = MediaToolbarLayout.Level.Wide;
    private readonly HashSet<Control> _headerActionsMovedByWidth = new();
    private double _headerRowWidth;
    private bool _headerFitPosted;
    private Grid? _toolbar;
    private bool _collectionsFit = true;
    private Control? _headerResizeFocus;
    private readonly Dictionary<MenuItem, Control> _headerMenuSources = new();
    private readonly SidebarToggleGroup _sidebarToggles = new() { Name = "MediaSidebarToggles" };
    private Func<bool>? _canOpenBooru;
    private Action? _openBooru;
    private readonly Button _booruOpen = new() { Name = "MediaBooruOpen", IsVisible = false };
    // QW-A #1: "Media folders…" under More (the settings group of the read-only folder sources); an entry like the queue walk, never a header button.
    private readonly Button _mediaFolders = new() { Name = "MediaFolders", IsVisible = false };

    /// <summary>The width class the toolbar row is laid out for (tests and smokes).</summary>
    internal MediaToolbarLayout.Level ToolbarLevel => _toolbarLevel;

    internal IReadOnlyCollection<Control> HeaderActionsMovedByWidth => _headerActionsMovedByWidth;

    /// <summary>The toolbar row (smokes).</summary>
    internal Grid ToolbarRow => _toolbar!;

    private Panel? _moreToolbarParent;

    private void PlaceHeaderMore(bool emptyLibrary)
    {
        Panel? destination = emptyLibrary ? _emptyActions : _moreToolbarParent;
        if (destination == null || _more.Parent is not Panel current || ReferenceEquals(current, destination)) return;
        current.Children.Remove(_more);
        destination.Children.Add(_more);
        RefreshWorkView();
    }

    /// <summary>Attaches the optional action to the ordinary registered work-view overflow surface.</summary>
    internal void AttachBooruOverflow(Func<bool> canOpen, Action open)
    {
        ArgumentNullException.ThrowIfNull(canOpen);
        ArgumentNullException.ThrowIfNull(open);
        _canOpenBooru = canOpen;
        _openBooru = open;
        LocalizeBooruOverflow();
        RefreshWorkView();
    }

    private void LocalizeBooruOverflow()
    {
        _booruOpen.Content = Texts.T("media.toolbar.booru");
        CommandBindings.EnsureIconBeforeText(_booruOpen, CommandCatalog.Get("booru.open").Icon);
        AutomationProperties.SetName(_booruOpen, Texts.T("media.toolbar.booru"));
        ToolTip.SetTip(_booruOpen, Texts.T("media.toolbar.booruTip"));
    }

    private void InvokeBooruOverflow()
    {
        // A menu may remain open across a profile/composition or visibility change. Recheck at invocation.
        if (!_lifetime.IsCancellationRequested && _canOpenBooru?.Invoke() == true)
            _openBooru?.Invoke();
    }

    private Grid BuildToolbar()
    {
        _nameFilter.ScopeChip = _searchScope; // inside the field, as in Archive and the reader (S5)
        // Search | the filter toggle | free space | the order | the view tools. The search column takes the free width first (1000* against 1*: no
        // visible gap until its maximum is reached) up to the fixed cap SearchMaxWidth. The free-space column keeps at least the group gap, so the
        // search gives up its width (down to its minimum) before the filter toggle comes closer to the order. The order sits in its own column on the
        // right and ends at the grid's right edge (MediaPage.ToolbarAlignment.cs), the view tools stay above the media panel at the page edge. The
        // filter toggle and the view tools lead with an 8 dip margin, the order with the free-space column (no ColumnSpacing: it would double them).
        Grid tools = new() { Name = "MediaToolbar", ColumnDefinitions = new ColumnDefinitions("1000*,Auto,*,Auto,Auto") };
        tools.ColumnDefinitions[0].MaxWidth = MediaToolbarLayout.SearchMaxWidth;
        tools.ColumnDefinitions[2].MinWidth = MediaToolbarLayout.GroupGap;
        _toolbar = tools;
        // R15: "Customize toolbar…" on the header row (which tools stand on it or under More, and their order under More).
        ToolbarCustomizer.Attach(tools, ToolbarCustomizer.MediaBarKey, () => _workView, () => CustomizableHeaderTools()
            .Select(control => (Id: WorkViewElement.GetId(control)!, Control: control)).Where(pair => pair.Id != null));
        // A later Tab or click on More is a new choice. Only a resize that actually sends focus there records a return action.
        _more.GotFocus += (_, e) => { if (ReferenceEquals(e.Source, _more)) _headerResizeFocus = null; };
        _nameFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        tools.Children.Add(_nameFilter);
        // The tools under More stay in the tree (hidden): their handlers, names and shortcuts keep working, the menu entries forward to them.
        // The filter toggle is the first tool after the search and never moves. The order (shuffle, criterion, direction) is the group on the right;
        // criterion and direction stand side by side with the group's 8 dip, one unit.
        StackPanel query = new() { Name = "MediaToolbarQuery", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(ToolbarGap, 0, 0, 0) };
        StackPanel order = new() { Name = "MediaToolbarSort", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center };
        // Right-aligned in its column: the column can be wider than the tools (it keeps the room of the media panel below, MediaPage.ToolbarAlignment.cs).
        StackPanel right = new() { Name = "MediaToolbarEnd", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(ToolbarGap, 0, 0, 0) };
        _moreToolbarParent = right;
        _sidebarToggles.Children.Add(_booruMode);
        _sidebarToggles.Children.Add(_panelToggle);
        // Keep the independent switches together, after the focus-mode button.
        foreach (Control control in new Control[] { _filters, _shuffle, _sort, _sortDirection, _refresh, _layoutButton, _focus, _sidebarToggles, _exportAll, _manageRatings, _sizeOverviewTool, _booruOpen, _collections, _albums,
            _queueWalk, _taggingPageOpen, _queueAll, _tagAllMatches, _stampAllMatches, _mediaFolders, _more })
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            // Buttons match the 32 dip combo box beside them (Workspace.Size.Input) instead of sitting 1 dip inside its edges at 30 (G3).
            if (control is Button button)
            {
                button.MinHeight = 32;
                if (button is not ToggleButton) button.Classes.Add("bar-flat");
            }
            (control == _filters ? query : control == _shuffle || control == _sort || control == _sortDirection ? order : right).Children.Add(control);
        }
        AttachRejectsToolbarControl(query);
        _nameFilter.VerticalAlignment = VerticalAlignment.Center;
        tools.Children.Add(query); Avalonia.Controls.Grid.SetColumn(query, 1);
        tools.Children.Add(order); Avalonia.Controls.Grid.SetColumn(order, 3);
        tools.Children.Add(right); Avalonia.Controls.Grid.SetColumn(right, 4);
        InstallToolbarAlignment(tools, query, order, right);
        InstallToolbarLabels(tools);
        ApplyToolbarMinWidths();
        tools.SizeChanged += (_, e) => ApplyToolbarWidth(e.NewSize.Width);
        return tools;
    }

    /// <summary>Fits the tools beside the search and sorting controls at this row's width.</summary>
    internal void ApplyToolbarWidth(double width)
    {
        if (_lifetime.IsCancellationRequested || width == _headerRowWidth) return;
        _headerRowWidth = width;
        _toolbarLevel = MediaToolbarLayout.For(width);
        _collectionsFit = MediaToolbarLayout.ShowsCollections(width);
        ApplyToolbarMinWidths();
        // The size notification precedes layout of the new filter labels and sort minimum.
        // Coalesce adjacent resizes and use their settled control widths before moving keyboard focus.
        if (_headerFitPosted) return;
        _headerFitPosted = true;
        Dispatcher.UIThread.Post(FitResizedHeader, DispatcherPriority.Loaded);
    }

    private void FitResizedHeader()
    {
        _headerFitPosted = false;
        if (_lifetime.IsCancellationRequested) return;
        MenuFlyout menu = (MenuFlyout)_more.Flyout!;
        var oldItems = menu.IsOpen ? _headerMenuSources.Values.ToHashSet() : null;
        Control? menuAction = menu.IsOpen ? _headerMenuSources.FirstOrDefault(pair => pair.Key.IsKeyboardFocusWithin).Value : null;
        bool moreHadFocus = _more.IsKeyboardFocusWithin;
        bool rejectsHadFocus = _rejectsFilterToggle.IsKeyboardFocusWithin;
        Control? action = menuAction ?? (moreHadFocus ? _headerResizeFocus
            : _layoutFlyout.IsOpen ? _layoutButton
            : new Control[] { _focus, _refresh, _layoutButton, _shuffle, _collections }.FirstOrDefault(tool => tool.IsKeyboardFocusWithin));
        RefreshWorkView();
        if (rejectsHadFocus && !_rejectsFilterToggle.IsEffectivelyVisible)
            _filters.Focus(NavigationMethod.Tab);
        var items = HeaderOverflow();
        bool menuChanged = oldItems != null && !oldItems.SetEquals(items);
        if (menuChanged) menu.Hide();
        if (_layoutFlyout.IsOpen && !_layoutButton.IsEffectivelyVisible) _layoutFlyout.Hide();
        if (action == null || (menu.IsOpen && !menuChanged)) return;
        if (action.IsEffectivelyVisible)
        {
            if (moreHadFocus || menuAction != null) action.Focus(NavigationMethod.Tab);
            _headerResizeFocus = null;
        }
        else if (items.Contains(action))
        {
            if (_more.Focus(NavigationMethod.Tab)) _headerResizeFocus = action;
        }
    }

    private void ApplyToolbarMinWidths()
    {
        _nameFilter.MinWidth = MediaToolbarLayout.SearchMin(_toolbarLevel);
        if (_toolbar is { } row) row.ColumnDefinitions[0].MinWidth = _nameFilter.MinWidth;
        ApplySortPrefix();
    }

    // The "Sort" prefix inside the criterion box (N6: it goes with the Compact stage, and before that whenever the row has no room for it,
    // MediaToolbarLayout.ShowsSortPrefix). The box keeps its value area's minimum and gets the prefix's room on top, so the prefix never cuts the value.
    private void ApplySortPrefix()
    {
        double room = _sort.PrefixRoom;
        bool shows = _toolbar is { } row && _toolbarQuery is { } query && _toolbarOrder is { } order && _toolbarEnd is { } end && row.Bounds.Width > 0
            ? MediaToolbarLayout.ShowsSortPrefix(_toolbarLevel, row.Bounds.Width, query.DesiredSize.Width,
                order.DesiredSize.Width - (_sort.ShowsPrefix && _sort.IsVisible ? room : 0), end.DesiredSize.Width, room)
            : MediaToolbarLayout.ShowsSortLabel(_toolbarLevel);
        if (_sort.ShowsPrefix != shows) _sort.ShowsPrefix = shows;
        double minimum = PrefixedComboBox.MinWidthFor(MediaToolbarLayout.SortMin(_toolbarLevel), shows, room);
        if (Math.Abs(_sort.MinWidth - minimum) >= 0.5) _sort.MinWidth = minimum;
    }

    // After the work view decided: what the width moves under More is hidden like what the view moves (its state still wants it, so
    // HeaderOverflow lists it and its shortcut keeps working).
    private void ApplyToolbarLevel()
    {
        if (CollectionsMovedUnderMore) _collections.IsVisible = false;
        if (MediaToolbarLayout.IsMovedUnderMore(_toolbarLevel, "media.toolbar.shuffle")) _shuffle.IsVisible = false;
        UpdateRejectsToolbarVisibility();
        FitHeaderActions();
    }

    private void FitHeaderActions()
    {
        _headerActionsMovedByWidth.Clear();
        if (!double.IsFinite(_headerRowWidth) || _headerRowWidth <= 0 || _toolbarQuery is not { } query || _toolbarOrder is not { } order || _toolbarEnd is not { } end)
            return;
        // The work-view gate has just made every applicable candidate visible. Measure the original controls at their
        // inline size, independent of the last result. The optional Sort prefix can yield before any action does.
        query.Measure(Size.Infinity);
        order.Measure(Size.Infinity);
        double used = _nameFilter.MinWidth + MediaToolbarLayout.GroupGap + query.DesiredSize.Width
            + order.DesiredSize.Width - (_sort.IsVisible && _sort.ShowsPrefix ? _sort.PrefixRoom : 0)
            + end.Margin.Left + end.Margin.Right;
        bool fixedMenu = HeaderOverflow().Count > 0;
        int shown = 0;
        foreach (Control child in end.Children)
        {
            if (ReferenceEquals(child, _more) || !child.IsVisible) continue;
            child.Measure(Size.Infinity);
            used += child.DesiredSize.Width + (shown++ > 0 ? end.Spacing : 0);
        }
        double moreWidth = _more.Width;
        if (_more.IsVisible)
        {
            _more.Measure(Size.Infinity);
            moreWidth = _more.DesiredSize.Width;
        }
        if (!double.IsFinite(moreWidth)) moreWidth = Math.Max(_more.MinWidth, WorkspaceMetrics.InputHeight);
        double MenuSlot() => ReferenceEquals(_more.Parent, end) ? moreWidth + (shown > 0 ? end.Spacing : 0) : 0;
        bool needsMenu = fixedMenu;
        foreach (Control tool in new Control[] { _focus, _refresh, _layoutButton })
        {
            if (used + (needsMenu ? MenuSlot() : 0) <= _headerRowWidth) break;
            if (!tool.IsVisible) continue;

            used -= tool.DesiredSize.Width + (shown > 1 ? end.Spacing : 0);
            shown--;
            needsMenu = true;
            _headerActionsMovedByWidth.Add(tool);
            tool.IsVisible = false;
        }
        if (_rejectsFilterToggle.IsVisible && used + (needsMenu ? MenuSlot() : 0) > _headerRowWidth)
            _rejectsFilterToggle.IsVisible = false;
    }
}
