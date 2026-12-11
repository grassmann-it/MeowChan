using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Automation;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public sealed partial class MediaPage
{
    // The one item gap of every toolbar row (design language, UX-LEDGER-01): the ActionToolBar's own 8 dip, not a local literal.
    private const double ToolbarGap = ActionToolBarPanel.ItemGap;
    private MediaToolbarLayout.Level _toolbarLevel = MediaToolbarLayout.Level.Wide;
    private double _toolbarWidth;
    private double _fittedToolbarWidth;
    private double _preferredToolbarQueryWidth = double.PositiveInfinity;
    private bool _headerFitPosted;
    private TopLevel? _toolbarScaleOwner;
    private Grid? _toolbar;
    private Border _viewDivider = null!;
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

    internal IReadOnlyCollection<Control> HeaderActionsMovedByWidth => HeaderOverflow()
        .Where(tool => WorkViewGate.Visible(tool, _workView)).ToArray();

    /// <summary>The one header row above the raster: search, filter, order, Layout, page menu and panel switches (smokes).</summary>
    internal Grid ToolbarRow => _toolbar!;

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

    // One row above the raster: search, filter and order start it; Layout, the page menu and the joined panel switches end it.
    private Grid BuildToolbar()
    {
        _nameFilter.ScopeChip = _searchScope;
        _nameFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        _nameFilter.MinWidth = 0;
        _nameFilter.MaxWidth = MediaToolbarLayout.SearchMaxWidth;
        _nameFilter.VerticalAlignment = VerticalAlignment.Center;
        Grid tools = new MediaToolbarGrid(this)
        {
            Name = "MediaToolbar",
            [!HeightProperty] = new DynamicResourceExtension(WorkspaceTokens.SizeInput)
        };
        _toolbar = tools;

        var query = new StackPanel
        {
            Name = "MediaToolbarQuery", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = ToolbarGap,
            Margin = new Thickness(ToolbarGap, 0, 0, 0), Children = { _filters }
        };
        var order = new StackPanel
        {
            Name = "MediaToolbarSort", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true, Children = { _sort, _sortDirection, _shuffle }
        };
        _viewDivider = new Border
        {
            Width = 1, Margin = new Thickness(0, WorkspaceMetrics.Space8), IsHitTestVisible = false,
            [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.ControlBorder")
        };
        var view = new StackPanel
        {
            Name = "MediaToolbarEnd", Orientation = Orientation.Horizontal, Spacing = ToolbarGap,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _viewDivider, _layoutButton }
        };
        foreach (Button button in new Button[] { _filters, _shuffle, _sortDirection, _layoutButton })
            StyleToolbarButton(button);
        _sidebarToggles.Children.AddRange([_booruMode, _panelToggle]);
        _mediaTitleQuery.Children.AddRange([_nameFilter, query]);
        Avalonia.Controls.Grid.SetColumn(query, 1);
        Control titleBar = BuildMediaTitleBar();
        titleBar.ClipToBounds = true;
        // The view tools close the page-action slot, directly before the page menu.
        _mediaHeaderActions.Children.Add(view);
        foreach (Control group in new Control[] { query, order, _sidebarToggles })
            group.SizeChanged += (_, e) => { if (e.WidthChanged) ScheduleHeaderFit(); };
        // The child order is the keyboard order of the row.
        tools.Children.AddRange([_mediaTitleQuery, order, titleBar, _sidebarToggles]);
        UpdateSidebarTogglePlacement();
        InstallToolbarAlignment(query, order, view);
        AttachToolbarCustomizer(tools);
        void InvalidateWidths()
        {
            InvalidateToolbarLabelNeeds();
            InvalidateFitWidths();
        }
        tools.ActualThemeVariantChanged += (_, _) => InvalidateWidths();
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(tools, InvalidateWidths);
        tools.AttachedToVisualTree += (_, _) =>
        {
            _toolbarScaleOwner = TopLevel.GetTopLevel(tools);
            if (_toolbarScaleOwner != null) _toolbarScaleOwner.ScalingChanged += OnToolbarScaleChanged;
            InvalidateWidths();
        };
        tools.DetachedFromVisualTree += (_, _) =>
        {
            if (_toolbarScaleOwner != null) _toolbarScaleOwner.ScalingChanged -= OnToolbarScaleChanged;
            _toolbarScaleOwner = null;
        };
        return tools;

        void OnToolbarScaleChanged(object? sender, EventArgs e) => InvalidateWidths();
    }

    private void UpdateSidebarTogglePlacement()
    {
        // The tag list sits outside the media panel when both use the same side.
        Control first = _layout.TagListSide == MediaTagListSide.Right ? _panelToggle : _booruMode;
        if (_sidebarToggles.Children[0] != first) _sidebarToggles.Children.Move(1, 0);
    }

    // The row places its four groups itself: search with filter, order, the page-action header and the panel switches.
    // Optional actions overflow horizontally so the selection row always starts at the same height.
    private sealed class MediaToolbarGrid(MediaPage page) : Grid
    {
        protected override Type StyleKeyOverride => typeof(Grid);
        private double _searchWidth, _orderWidth, _toggleWidth, _headerMinimum, _orderGap;

        protected override Size MeasureOverride(Size availableSize)
        {
            page.ApplyToolbarWidth(availableSize.Width);
            page.ApplyToolbarLabels(availableSize.Width);
            if (page._toolbarOrder is not { } order) return base.MeasureOverride(availableSize);
            Control search = page._mediaTitleQuery, header = page._mediaTitleBar, toggles = page._sidebarToggles;
            Size natural = new(double.PositiveInfinity, availableSize.Height);
            order.Measure(natural);
            toggles.Measure(natural);
            _orderGap = search.IsVisible && order.IsVisible ? ToolbarGap : 0;
            _headerMinimum = page._more.IsVisible ? MenuButtonWidth(page._more) + header.Margin.Left : 0;
            _toggleWidth = Math.Min(toggles.DesiredSize.Width, Math.Max(0, availableSize.Width - _headerMinimum));
            double leadingRoom = Math.Max(0, availableSize.Width - _toggleWidth - _headerMinimum - _orderGap);
            double filterRoom = search.IsVisible && page._toolbarQuery is { } query ? NaturalWidth(query) : 0;
            _orderWidth = Math.Min(order.DesiredSize.Width, Math.Max(0, leadingRoom - filterRoom));
            order.Measure(new Size(_orderWidth, availableSize.Height));
            double queryWidth = Math.Min(page._preferredToolbarQueryWidth, leadingRoom - _orderWidth);
            search.Width = double.IsFinite(queryWidth) ? queryWidth : double.NaN;
            search.Measure(new Size(queryWidth, availableSize.Height));
            _searchWidth = search.DesiredSize.Width;
            double side = _orderWidth + _orderGap + _toggleWidth;
            header.Measure(new Size(Math.Max(0, availableSize.Width - side - _searchWidth), availableSize.Height));
            return new Size(_searchWidth + side + header.DesiredSize.Width,
                Math.Max(Math.Max(search.DesiredSize.Height, order.DesiredSize.Height),
                    Math.Max(header.DesiredSize.Height, toggles.DesiredSize.Height)));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (page._toolbarOrder is not { } order) return base.ArrangeOverride(finalSize);
            Control search = page._mediaTitleQuery, header = page._mediaTitleBar, toggles = page._sidebarToggles;
            double height = finalSize.Height;
            double togglesWidth = Math.Min(_toggleWidth, Math.Max(0, finalSize.Width - _headerMinimum));
            double leadingRoom = Math.Max(0, finalSize.Width - togglesWidth - _headerMinimum - _orderGap);
            double left = Math.Min(_searchWidth, leadingRoom);
            double orderWidth = Math.Min(_orderWidth, leadingRoom - left);
            search.Arrange(new Rect(0, 0, left, height));
            order.Arrange(new Rect(left + _orderGap, 0, orderWidth, height));
            left += _orderGap + orderWidth;
            toggles.Arrange(new Rect(finalSize.Width - togglesWidth, 0, togglesWidth, height));
            header.Arrange(new Rect(left, 0, Math.Max(0, finalSize.Width - togglesWidth - left), height));
            return finalSize;
        }

    }

    private static void StyleToolbarButton(Button button)
    {
        button[!Layoutable.MinHeightProperty] = new DynamicResourceExtension("Workspace.Size.Input");
        button.VerticalAlignment = VerticalAlignment.Center;
        if (button is not ToggleButton) button.Classes.Add("bar-flat");
    }

    private void AttachToolbarCustomizer(Control host) =>
        ToolbarCustomizer.Attach(host, ToolbarCustomizer.MediaBarKey, () => _workView, HeaderCustomizationActions);

    private IEnumerable<(string Id, Control Control)> HeaderCustomizationActions() =>
        CustomizableHeaderTools().Select(control => (WorkViewElement.GetId(control)!, control));

    private void ApplyToolbarWidth(double width)
    {
        if (_lifetime.IsCancellationRequested || !double.IsFinite(width) || width == _toolbarWidth) return;
        _toolbarWidth = width;
        ScheduleHeaderFit();
    }

    private void ScheduleHeaderFit()
    {
        if (_headerFitPosted || _lifetime.IsCancellationRequested) return;
        _headerFitPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _headerFitPosted = false;
            RefreshWorkView();
        }, DispatcherPriority.Loaded);
    }

    // Width of a group without the gap its margin adds in the row.
    private static double GroupWidth(Control group) =>
        group.IsVisible ? Math.Max(0, NaturalWidth(group) - group.Margin.Left - group.Margin.Right) : 0;

    // The room of the page-action header (count, placed actions, Layout, page menu) while the search keeps its least width.
    private double HeaderRoom()
    {
        double room = _toolbarWidth;
        if (_sidebarToggles.IsVisible) room -= GroupWidth(_sidebarToggles) + ToolbarGap;
        if (!_mediaTitleQuery.IsVisible || _toolbarOrder is not { } order || _toolbarQuery is not { } query) return room;
        if (order.IsVisible) room -= GroupWidth(order) + ToolbarGap;
        return room - MediaToolbarLayout.SearchMinWidth - NaturalWidth(query) - _mediaTitleBar.Spacing;
    }

    private double HeaderActionsRoom(double headerWidth, bool menu) =>
        _mediaTitleBar.ToolbarActionsRoom(Math.Max(0, headerWidth), menu ? MenuButtonWidth(_more) : 0,
            hasContext: _mediaHeaderContext.IsVisible, hasMore: menu, contextWidth: NaturalWidth(_mediaHeaderContext));

    private void FitViewTools()
    {
        if (_toolbarView is not { } view || _toolbarOrder is not { } order) return;
        bool body = _headerBody.IsVisible;
        order.IsVisible = body;
        SetLayoutLabelVisible(true);
        ApplySortPrefix(MediaToolbarLayout.ShowsSortLabel(_toolbarLevel), _toolbarLevel);
        view.IsVisible = _viewDivider.IsVisible = _layoutButton.IsVisible;
        if (_toolbarWidth > 0 && body)
        {
            // Each step gives the search more room. Layout and optional page actions can move into the menu.
            // An action the view or the person placed on the row keeps its place (as a symbol) before the row gives one up.
            double placed = 0;
            foreach (Button tool in PageHeaderTools())
                if (tool.IsVisible) placed += ToolbarActionWidths(tool).Compact + ToolbarGap;
            bool Fits() => placed + (view.IsVisible ? NaturalWidth(view) : 0)
                <= HeaderActionsRoom(HeaderRoom(), HasHeaderOverflow);
            if (!Fits()) ApplySortPrefix(false, _toolbarLevel);
            if (!Fits()) SetLayoutLabelVisible(false);
            if (!Fits()) _sort.MaxWidth = _sort.MinWidth;
            if (!Fits()) view.IsVisible = _viewDivider.IsVisible = _layoutButton.IsVisible = false;
            // Only the page menu must still fit beside the compact order group. Other actions can overflow.
            if (HeaderRoom() < MenuButtonWidth(_more))
            {
                _sort.IsDropDownOpen = false;
                order.IsVisible = false;
                _shuffle.IsVisible = false;
            }
        }
        ApplyToolbarAlignment();
    }

    private void ApplySortPrefix(bool show, MediaToolbarLayout.Level level)
    {
        _sort.ShowsPrefix = show;
        _sort.MinWidth = PrefixedComboBox.MinWidthFor(MediaToolbarLayout.SortMin(level), show, _sort.PrefixRoom);
        _sort.MaxWidth = Math.Max(240, _sort.MinWidth);
    }

    private void SetLayoutLabelVisible(bool visible) => _layoutLabel.IsVisible = visible;

    private static double NaturalWidth(Control control)
    {
        control.Measure(Size.Infinity);
        return control.DesiredSize.Width;
    }

    private static double MenuButtonWidth(Button button) =>
        double.IsFinite(button.Width) ? button.Width : WorkspaceMetrics.InputHeight;

    private (double Width, double Context, double Query, int Offered, bool NeedsMenu, int Customization, int Measurements)? _titleFitKey;
    private int _titleInline, _titleLabels;

    private void FitTitleActions()
    {
        if (!double.IsFinite(_toolbarWidth) || _toolbarWidth <= 0) return;
        // The header's width while the search keeps its least width: placed actions that do not fit there go to the page menu.
        double width = Math.Max(0, HeaderRoom());
        Button[] tools = PageHeaderTools();
        int offered = 0;
        for (int i = 0; i < tools.Length; i++)
        {
            if (!tools[i].IsVisible) continue;
            ToolbarActionWidths(tools[i]);
            offered |= 1 << i;
        }
        bool needsMenu = HasHeaderOverflow;
        double context = NaturalWidth(_mediaHeaderContext);
        // Layout keeps its place at the end of the slot before a placed page action gets one.
        double view = _toolbarView is { IsVisible: true } viewTools ? NaturalWidth(viewTools) : 0;
        double viewRoom = view > 0 ? view + ToolbarGap : 0;
        double Room(bool menu) => HeaderActionsRoom(width, menu);
        double ActionsRoom(bool menu) => Math.Max(0, Room(menu) - viewRoom);
        var key = (width, context, viewRoom, offered, needsMenu, ToolbarCustomization.Revision, _toolbarWidthRevision);
        if (_titleFitKey != key)
        {
            int returning = (_titleFitKey?.Offered ?? 0) & ~_titleInline;
            _titleFitKey = key;
            _titleInline = _titleLabels = offered;
            int[] order = Enumerable.Range(0, tools.Length).Where(i => (offered & (1 << i)) != 0)
                .OrderBy(i => ToolbarCustomization.OrderOf(WorkViewElement.GetId(tools[i])!)).ToArray();
            double labelledWidth = 0, compactWidth = 0;
            foreach (int i in order)
            {
                var widths = ToolbarActionWidths(tools[i]);
                labelledWidth += widths.Labelled;
                compactWidth += widths.Compact;
            }
            double gaps = Math.Max(0, order.Length - 1) * ToolbarGap;
            double clearance = returning != 0 ? ToolbarLabelTiers.OverflowReturnRoom : 0;
            if (labelledWidth + gaps + clearance > ActionsRoom(needsMenu))
            {
                double available = ActionsRoom(needsMenu || compactWidth + gaps + clearance > ActionsRoom(false));
                double gap = 0;
                foreach (int i in order)
                {
                    double cost = ToolbarActionWidths(tools[i]).Compact + gap;
                    double returnRoom = (returning & (1 << i)) != 0 ? ToolbarLabelTiers.OverflowReturnRoom : 0;
                    if (cost + returnRoom > available) _titleInline &= ~(1 << i);
                    else
                    {
                        available -= cost;
                        gap = ToolbarGap;
                    }
                }
                foreach (int i in order)
                {
                    if ((_titleInline & (1 << i)) == 0) continue;
                    var widths = ToolbarActionWidths(tools[i]);
                    double extra = widths.Labelled - widths.Compact;
                    if (extra > available) _titleLabels &= ~(1 << i);
                    else available -= extra;
                }
            }
        }

        double inlineWidth = 0;
        for (int i = 0; i < tools.Length; i++)
        {
            if ((offered & (1 << i)) == 0) continue;
            bool labelled = (_titleLabels & (1 << i)) != 0;
            SetToolbarActionLabel(tools[i], show: labelled);
            tools[i].IsVisible = (_titleInline & (1 << i)) != 0;
            if (!tools[i].IsVisible) continue;
            var widths = ToolbarActionWidths(tools[i]);
            inlineWidth += (labelled ? widths.Labelled : widths.Compact) + (inlineWidth > 0 ? ToolbarGap : 0);
        }
        if (!_mediaTitleQuery.IsVisible || _toolbarQuery is not { } query) return;
        // What the header does not need goes to the search, up to its preferred width; the count takes the rest.
        double used = inlineWidth > 0 ? inlineWidth + viewRoom : view;
        double spare = Math.Max(0, Room(needsMenu || _titleInline != offered) - used);
        double least = MediaToolbarLayout.SearchMinWidth + NaturalWidth(query);
        double preferred = Math.Min(least + spare, MediaToolbarLayout.SearchMaxWidth + NaturalWidth(query));
        if (_preferredToolbarQueryWidth == preferred) return;
        _preferredToolbarQueryWidth = preferred;
        _toolbar?.InvalidateMeasure();
    }

    private Control? HeaderFocusedAction()
    {
        if (_more.Flyout?.IsOpen == true)
            return _headerMenuSources.FirstOrDefault(pair => pair.Key.IsKeyboardFocusWithin).Value;
        if (_more.IsKeyboardFocusWithin) return _headerResizeFocus;
        if (_layoutFlyout.IsOpen) return _layoutButton;
        if (_sort.IsKeyboardFocusWithin || _sort.IsDropDownOpen) return _sort;
        if (_sortDirection.IsKeyboardFocusWithin) return _sortDirection;
        return CustomizableHeaderTools().FirstOrDefault(tool => tool.IsKeyboardFocusWithin);
    }

    private void RestoreHeaderFocus(Control? action, IReadOnlyList<Control> items, NavigationMethod method)
    {
        bool menuChanged = !_openingHeaderMenu && _more.Flyout?.IsOpen == true
            && !_headerMenuSources.Values.SequenceEqual(items);
        if (menuChanged) _more.Flyout!.Hide();
        if (_layoutFlyout.IsOpen && !_layoutButton.IsEffectivelyVisible) _layoutFlyout.Hide();
        if (action == null || _more.Flyout?.IsOpen == true || _focusMode) return;
        if (action.IsEffectivelyVisible)
        {
            if (!action.IsKeyboardFocusWithin && !action.Focus(method) && _more.IsEffectivelyVisible)
                _more.Focus(method);
            _headerResizeFocus = null;
        }
        else if (items.Contains(action == _sortDirection ? _sort : action) && _more.Focus(method))
            _headerResizeFocus = action;
        else if (!_filters.IsEffectivelyVisible || !_filters.Focus(method))
            FocusGrid(method: method);
    }
}
