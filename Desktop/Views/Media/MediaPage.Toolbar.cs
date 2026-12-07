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

    /// <summary>The toolbar row (smokes).</summary>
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

    private Grid BuildToolbar()
    {
        _nameFilter.ScopeChip = _searchScope;
        _nameFilter.HorizontalAlignment = HorizontalAlignment.Stretch;
        _nameFilter.MinWidth = 0;
        _nameFilter.MaxWidth = MediaToolbarLayout.SearchMaxWidth;
        _nameFilter.VerticalAlignment = VerticalAlignment.Center;
        Grid tools = new MediaToolbarGrid(this) { Name = "MediaToolbar", ColumnDefinitions = new("Auto,*,Auto,Auto"), RowDefinitions = new("Auto,Auto") };
        _toolbar = tools;

        var query = new StackPanel
        {
            Name = "MediaToolbarQuery", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = ToolbarGap,
            Margin = new Thickness(ToolbarGap, 0, 0, 0), Children = { _filters }
        };
        var order = new StackPanel
        {
            Name = "MediaToolbarSort", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center,
            Children = { _sort, _sortDirection, _shuffle }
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
        query.SizeChanged += (_, e) => { if (e.WidthChanged) ScheduleHeaderFit(); };
        tools.Children.AddRange([order, view, _sidebarToggles]);
        Avalonia.Controls.Grid.SetColumn(view, 2);
        Avalonia.Controls.Grid.SetColumn(_sidebarToggles, 3);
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

    private sealed class MediaToolbarGrid(MediaPage page) : Grid
    {
        protected override Type StyleKeyOverride => typeof(Grid);

        protected override Size MeasureOverride(Size availableSize)
        {
            page.ApplyToolbarWidth(availableSize.Width);
            page.ApplyToolbarLabels(availableSize.Width);
            return base.MeasureOverride(availableSize);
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
        _toolbarLevel = MediaToolbarLayout.For(width);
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

    private void FitViewTools()
    {
        if (_toolbarView is not { } view || _toolbarOrder is not { } order) return;
        SetLayoutLabelVisible(true);
        ApplySortPrefix(MediaToolbarLayout.ShowsSortLabel(_toolbarLevel), _toolbarLevel);
        _viewDivider.IsVisible = _layoutButton.IsVisible;
        bool stacked = false;
        if (_toolbarWidth > 0 && _headerBody.IsVisible)
        {
            double panelWidth = NaturalWidth(_sidebarToggles);
            bool Fits() => NaturalWidth(order) + NaturalWidth(view) + panelWidth + MediaToolbarLayout.GroupGap <= _toolbarWidth;
            if (!Fits()) ApplySortPrefix(false, _toolbarLevel);
            if (!Fits()) SetLayoutLabelVisible(false);
            if (!Fits()) _sort.MaxWidth = _sort.MinWidth;
            if (!Fits()) _viewDivider.IsVisible = _layoutButton.IsVisible = false;
            stacked = !Fits();
        }
        ApplyToolbarAlignment(stacked);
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
        double width = _mediaTitleBar.Bounds.Width;
        if (!double.IsFinite(width) || width <= 0) return;
        Button[] tools = PageHeaderTools();
        int offered = 0;
        for (int i = 0; i < tools.Length; i++)
        {
            if (!tools[i].IsVisible) continue;
            ToolbarActionWidths(tools[i]);
            offered |= 1 << i;
        }
        bool needsMenu = HeaderOverflow().Count > 0;
        double context = NaturalWidth(_mediaHeaderContext);
        double filterWidth = _toolbarQuery is { } filter ? NaturalWidth(filter) : 0;
        // Keep room for the search on the first row before projecting page actions into More.
        double query = _mediaTitleQuery.IsVisible
            ? Math.Min(MediaToolbarLayout.SearchMinWidth + filterWidth, width / 2) + _mediaTitleBar.Spacing : 0;
        double Room(bool menu) => _mediaTitleBar.ToolbarActionsRoom(width, menu ? MenuButtonWidth(_more) : 0,
            hasContext: _mediaHeaderContext.IsVisible, hasMore: menu, contextWidth: context);
        double ActionsRoom(bool menu) => Math.Max(0, Room(menu) - query);
        var key = (width, context, query, offered, needsMenu, ToolbarCustomization.Revision, _toolbarWidthRevision);
        if (_titleFitKey != key)
        {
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
            if (labelledWidth + gaps > ActionsRoom(needsMenu))
            {
                double available = ActionsRoom(needsMenu || compactWidth + gaps > ActionsRoom(false));
                double gap = 0;
                foreach (int i in order)
                {
                    double cost = ToolbarActionWidths(tools[i]).Compact + gap;
                    if (cost > available) _titleInline &= ~(1 << i);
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
        bool hasTrailing = inlineWidth > 0 || needsMenu || _titleInline != offered || _mediaHeaderContext.IsVisible;
        double queryRoom = Room(needsMenu || _titleInline != offered) - inlineWidth - (hasTrailing ? _mediaTitleBar.Spacing : 0);
        _mediaTitleQuery.Width = Math.Clamp(queryRoom, 0, MediaToolbarLayout.SearchMaxWidth + filterWidth);
    }

    private Control? HeaderFocusedAction()
    {
        if (_more.Flyout?.IsOpen == true)
            return _headerMenuSources.FirstOrDefault(pair => pair.Key.IsKeyboardFocusWithin).Value;
        if (_more.IsKeyboardFocusWithin) return _headerResizeFocus;
        if (_layoutFlyout.IsOpen) return _layoutButton;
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
        else if (items.Contains(action) && _more.Focus(method))
            _headerResizeFocus = action;
        else if (!_filters.IsEffectivelyVisible || !_filters.Focus(method))
            FocusGrid(method: method);
    }
}
