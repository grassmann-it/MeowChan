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
    private Grid? _toolbar;
    private Border _viewDivider = null!;
    private Control? _headerResizeFocus;
    private readonly Dictionary<MenuItem, Control> _headerMenuSources = new();
    private readonly SidebarToggleGroup _leadingSidebarToggles = new() { Name = "MediaLeadingSidebarToggles" };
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
        _nameFilter.MinWidth = MediaToolbarLayout.SearchMinWidth;
        _nameFilter.VerticalAlignment = VerticalAlignment.Center;
        Grid tools = new MediaToolbarGrid(this) { Name = "MediaToolbar", ColumnDefinitions = new("Auto,1000*,Auto,Auto,*,Auto"), RowDefinitions = new("Auto,Auto,Auto") };
        _toolbar = tools;
        tools.ColumnDefinitions[1].MinWidth = MediaToolbarLayout.SearchMinWidth;
        tools.ColumnDefinitions[1].MaxWidth = MediaToolbarLayout.SearchMaxWidth;

        var query = new StackPanel
        {
            Name = "MediaToolbarQuery", Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = ToolbarGap,
            Margin = new Thickness(ToolbarGap, 0, 0, 0), Children = { _filters }
        };
        var order = new StackPanel
        {
            Name = "MediaToolbarSort", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(ToolbarGap, 0, 0, 0),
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
            Children = { _viewDivider, _layoutButton, _sidebarToggles }
        };
        foreach (Button button in new Button[] { _filters, _shuffle, _sortDirection, _layoutButton })
            StyleToolbarButton(button);
        tools.Children.AddRange([_leadingSidebarToggles, _nameFilter, query, order, view]);
        Avalonia.Controls.Grid.SetColumn(_nameFilter, 1);
        Avalonia.Controls.Grid.SetColumn(query, 2);
        UpdateSidebarTogglePlacement();
        InstallToolbarAlignment(query, order, view);
        AttachToolbarCustomizer(tools);
        tools.ActualThemeVariantChanged += (_, _) => InvalidateToolbarLabelNeeds();
        MeowChan.Desktop.Theming.ThemeRuntime.FollowApplied(tools, InvalidateToolbarLabelNeeds);
        return tools;
    }

    private void UpdateSidebarTogglePlacement()
    {
        Place(_booruMode, _layout.TagListSide == MediaTagListSide.Left);
        Place(_panelToggle, _layout.PanelSide == MediaPanelSide.Left);
        foreach (SidebarToggleGroup group in new[] { _sidebarToggles, _leadingSidebarToggles })
            if (group.Children.Count == 2 && group.Children[0] != _booruMode) group.Children.Move(1, 0);
        _leadingSidebarToggles.Margin = new Thickness(0, 0, ToolbarGap, 0);

        void Place(ToggleButton button, bool left)
        {
            SidebarToggleGroup group = left ? _leadingSidebarToggles : _sidebarToggles;
            if (ReferenceEquals(button.Parent, group)) return;
            (button.Parent as SidebarToggleGroup)?.Children.Remove(button);
            group.Children.Add(button);
        }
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
        if (_toolbarView is not { } view || _toolbarQuery is not { } query || _toolbarOrder is not { } order) return;
        SetLayoutLabelVisible(true);
        ApplySortPrefix(MediaToolbarLayout.ShowsSortLabel(_toolbarLevel), _toolbarLevel);
        bool measured = double.IsFinite(_toolbarWidth) && _toolbarWidth > 0;
        bool stacked = false, splitQuery = false;
        if (measured && _headerBody.IsVisible)
        {
            double queryRoom = _toolbarWidth - NaturalWidth(_leadingSidebarToggles) - NaturalWidth(query);
            bool Fits() => MediaToolbarLayout.Fits(queryRoom, NaturalWidth(order), NaturalWidth(view));
            if (!Fits()) ApplySortPrefix(false, _toolbarLevel);
            if (!Fits()) SetLayoutLabelVisible(false);
            if (!Fits()) _sort.MaxWidth = _sort.MinWidth;
            if (!Fits()) _layoutButton.IsVisible = false;
            stacked = !Fits();
            splitQuery = queryRoom < MediaToolbarLayout.SearchMinWidth + NaturalWidth(order);
            double searchMin = splitQuery ? Math.Max(0, Math.Min(MediaToolbarLayout.SearchMinWidth, queryRoom))
                : MediaToolbarLayout.SearchMinWidth;
            if (_nameFilter.MinWidth != searchMin) _nameFilter.MinWidth = _toolbar!.ColumnDefinitions[1].MinWidth = searchMin;
        }
        _viewDivider.IsVisible = _layoutButton.IsVisible || _sidebarToggles.IsVisible;
        ApplyToolbarAlignment(stacked, splitQuery);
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

    private void FitTitleActions()
    {
        double width = _mediaTitleBar.Bounds.Width;
        if (!double.IsFinite(width) || width <= 0) return;
        Button[] tools = PageHeaderTools().Where(tool => tool.IsVisible)
            .OrderBy(tool => ToolbarCustomization.OrderOf(WorkViewElement.GetId(tool)!)).ToArray();
        bool needsMenu = HeaderOverflow().Count > 0;
        double context = NaturalWidth(_mediaHeaderContext);
        double Room(bool menu) => _mediaTitleBar.ToolbarActionsRoom(width, menu ? MenuButtonWidth(_more) : 0,
            hasMore: menu, contextWidth: context);
        double occupiedGaps = Math.Max(0, tools.Length - 1) * ToolbarGap;
        foreach (Button tool in tools) SetToolbarActionLabel(tool, show: true);
        double[] labelled = tools.Select(NaturalWidth).ToArray();
        if (labelled.Sum() + occupiedGaps <= Room(needsMenu)) return;

        foreach (Button tool in tools) SetToolbarActionLabel(tool, show: false);
        double[] compact = tools.Select(NaturalWidth).ToArray();
        double available = Room(needsMenu || compact.Sum() + occupiedGaps > Room(false));
        double gap = 0;
        for (int i = 0; i < tools.Length; i++)
        {
            double cost = compact[i] + gap;
            if (cost <= available)
            {
                available -= cost;
                gap = ToolbarGap;
            }
            else tools[i].IsVisible = false;
        }
        for (int i = 0; i < tools.Length; i++)
        {
            double extra = labelled[i] - compact[i];
            if (!tools[i].IsVisible || extra > available) continue;
            SetToolbarActionLabel(tools[i], show: true);
            available -= extra;
        }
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
