using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class PluginsPage
{
    private const double CompactDetailPageHeight = 400;

    private readonly double _headerStackBelowWidth;

    // A page without a main window (fixtures, tests) shows everything, as before work views; the window sets its own view.
    private WorkView _workView = WorkView.Advanced;
    private bool _developerRevealed;
    private bool _filterRevealed;
    private bool _sourceDetailVisible;

    internal WorkView WorkView => _workView;

    /// <summary>The window applied <paramref name="view"/>: folded blocks return to their default for every plugin (R13); nothing is saved.</summary>
    internal void ApplyWorkView(WorkView view, bool viewChanged)
    {
        if (_ended) return;
        bool changed = viewChanged || view != _workView;
        _workView = view;
        if (changed)
        {
            _developerRevealed = _filterRevealed = false;
            _pluginExpansionStates.Clear();
            ResetSelectedPluginDisclosures();
        }
        RefreshWorkViewPresentation(changed);
        if (Selected is { } entry) PopulateOpenSections(entry);
        RefreshPluginActions();
    }

    private ContextMenu? _pluginSurfaceMenu;

    private static void PresentPluginSurfaceMenu(Button button, string scope)
    {
        string name = Texts.T("plugins.actionsFor", scope);
        WorkViewMoreSurface.Apply(button, name);
        ToolTip.SetTip(button, name);
    }

    internal bool ClosePluginSurfaceMenu()
    {
        if (_pluginSurfaceMenu is not { IsOpen: true } menu) return false;
        menu.Close();
        return true;
    }

    internal void OpenPluginSurfaceMenu(Button origin, ContextMenuBuilder builder)
    {
        if (PopupToggle.ConsumeActivation(origin) || !CanUseLists()) return;
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        if (builder.Build() is not { } menu) return;
        _pluginSurfaceMenu = menu;
        menu.PlacementTarget = origin;
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        menu.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && PopupToggle.CanToggleMenuFromKey(menu, e))
            {
                e.Handled = true;
                menu.Close();
            }
        }, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_pluginSurfaceMenu, menu)) return;
            _pluginSurfaceMenu = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_ended || _pluginSurfaceMenu != null || PluginActionMenu != null || !origin.IsEffectivelyVisible
                    || !origin.IsEffectivelyEnabled) return;
                var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                if (focused is null || ReferenceEquals(focused, origin) || focused is MenuItem or Avalonia.Controls.ContextMenu)
                    origin.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        };
        PopupToggle.Track(origin, menu);
        menu.Open(origin);
    }

    private void RefreshWorkViewPresentation(bool viewChanged = false)
    {
        if (_ended) return;
        WorkView view = _workView;
        WorkViewGate.Apply(C<Button>("PluginsRefresh"), view);
        WorkViewGate.Apply(C<Button>("PluginsFolder"), view);
        FitHeaderActions();
        if (viewChanged) ClosePluginSurfaceMenu();
        RefreshListToolsWorkView();
        // The developer area: a build error, candidate diagnostics, a probe result or any problem of the plugin keeps it on the page (R6).
        WorkViewGate.Apply(C<Expander>("PluginDeveloperExpander"), view, nonDefaultState: _developerRevealed || DeveloperAreaNeedsAttention());
    }

    internal void SetSourceDetailVisible(bool visible)
    {
        if (_sourceDetailVisible == visible) return;
        _sourceDetailVisible = visible;
        FitHeaderActions();
    }

    private void FitHeaderActions()
    {
        // The list toolbar can take several rows. On a short single-pane Minimal detail,
        // Back returns to those actions while the detail keeps room for its form and fixed footer.
        bool compactDetail = _workView == WorkView.Barebones && _narrow && Bounds.Height <= CompactDetailPageHeight
            && C<Border>("PluginDetailCard").IsVisible;
        WrapPanel actions = C<WrapPanel>("PluginsHeaderActions");
        Button add = C<Button>("PluginsAdd");
        Button emptyAdd = C<Button>("PluginsEmptyAdd");
        bool detail = C<Border>("PluginDetailCard").IsVisible || _sourceDetailVisible;
        bool sourceEmpty = _sourceList != null && ActiveList == _sourceList && _sourceRows.Count == 0;
        add.IsVisible = !(C<WorkspaceEmptyState>("PluginsEmptyState").IsEffectivelyVisible && emptyAdd.IsVisible) && !sourceEmpty;
        bool inventoryPrimary = !detail && !_bulkMode && CanUseLists();
        add.Classes.Set("primary", inventoryPrimary);
        emptyAdd.Classes.Set("primary", inventoryPrimary);
        C<Button>("PluginsRefresh").IsEnabled = CanUseLists() && _services != null;
        C<Button>("PluginsFolder").IsEnabled = CanUseLists() && _services != null;
        C<Button>("PluginsMoreButton").IsEnabled = CanUseLists();
        if (actions.IsVisible == !compactDetail) return;
        bool hadFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
            && actions.IsVisualAncestorOf(focused);
        actions.IsVisible = !compactDetail;
        C<PageHeader>("PluginsPageHeader").StackBelowWidth = compactDetail ? 0 : _headerStackBelowWidth;
        C<WorkspaceBanner>("PluginErrorBanner").Classes.Set("compact-detail", compactDetail);
        if (compactDetail && hadFocus) FocusPluginHeading();
    }

    private bool DeveloperAreaNeedsAttention() => Selected is { } entry
        && (entry.Diagnostics.Count > 0 || C<StackPanel>("PluginBuildDiagnostics").Children.Count > 0
            || !string.IsNullOrEmpty(C<TextBox>("PluginProbeResult").Text) || PluginAttentionReason(ListPresentation(entry)) != null);

    // What a disclosure of the selected plugin shows before the user touches it in this view.
    private bool DefaultOpen(string policyId) =>
        WorkViewPolicy.Resolve(policyId, _workView) is Presence.Direct or Presence.Required;

    private void ResetSelectedPluginDisclosures()
    {
        // Setting them is not the user's choice: nothing is remembered for the plugin.
        bool restoring = _restoringPluginTools;
        _restoringPluginTools = true;
        try
        {
            C<Expander>("PluginSettingsExpander").IsExpanded = false;
            C<Expander>("PluginInfoExpander").IsExpanded = DefaultOpen("plugins.detail.info");
            C<Expander>("PluginGrantExpander").IsExpanded = DefaultOpen("plugins.detail.grants");
            C<Expander>("PluginDeveloperExpander").IsExpanded = DefaultOpen("plugins.detail.developer");
        }
        finally { _restoringPluginTools = restoring; }
    }

    /// <summary>Shows the developer area in this view (until the view changes); <paramref name="expand"/> also opens it.</summary>
    internal void RevealDeveloperArea(bool expand = true)
    {
        if (_ended) return;
        _developerRevealed = true;
        RefreshWorkViewPresentation();
        if (expand) C<Expander>("PluginDeveloperExpander").IsExpanded = true;
    }

    private void RefreshListToolsWorkView()
    {
        WorkViewGate.Apply(C<ComboBox>("PluginListFilter"), _workView, nonDefaultState: _filterRevealed || ListFilter != Desktop.Plugins.PluginListFilter.All);
        WorkViewGate.Apply(C<Button>("PluginListSelect"), _workView, nonDefaultState: _bulkMode);
        Button more = C<Button>("PluginListMoreButton");
        more.IsVisible = _workView == WorkView.Barebones && (!_bulkMode || !C<ComboBox>("PluginListFilter").IsVisible);
        string scope = Filter switch
        {
            SourcesPluginsFilter.Sources => "plugins.sources",
            SourcesPluginsFilter.ImageFilters => "plugins.filters",
            _ => "plugins.all"
        };
        PresentPluginSurfaceMenu(more, Texts.T(scope));
    }

    private void OnPluginListMoreClick(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(C<Button>("PluginListMoreButton"))!);
        if (!C<ComboBox>("PluginListFilter").IsVisible)
            menu.Command("plugins.list.filter", () =>
            {
                _filterRevealed = true;
                RefreshListToolsWorkView();
                C<ComboBox>("PluginListFilter").Focus();
            }, availableWhen: CanUseLists);
        if (!_bulkMode)
            menu.Command("plugins.list.selection", () =>
            {
                OnListSelectMode(this, new RoutedEventArgs());
                C<Button>("PluginListSelect").Focus();
            }, availableWhen: CanUseLists);
        OpenPluginSurfaceMenu(C<Button>("PluginListMoreButton"), menu);
    }

    private void OnPluginsMoreClick(object? sender, RoutedEventArgs e)
    {
        Button origin = C<Button>("PluginsMoreButton");
        var menu = new ContextMenuBuilder().Named(AutomationProperties.GetName(origin)!);
        foreach (var entry in WorkViewMoreSurface.ForButtons([C<Button>("PluginsRefresh"), C<Button>("PluginsFolder")], _workView))
        {
            string? Reason() => entry.CanRun() ? null : Texts.T("plugins.unavailable");
            menu.Command(entry.CommandId!, entry.Run, entry.CanRun(), Reason(), entry.Label(),
                availableWhen: entry.CanRun, reasonWhen: Reason, keyContext: "plugins");
        }
        menu.Section();
        AddPageAction("PluginsMarketplace", "marketplace.title", CommandCatalog.Get("navigation.sources").Icon);
        AddPageAction("PluginsLocalTagger", "localTagger.title", CommandCatalog.Get("navigation.tagging").Icon);
        menu.Section();
        AddPageAction("PluginsReviewRepairs", "plugins.repair.review", "check", BundledReviewBlockReasonKey);
        OpenPluginSurfaceMenu(origin, menu);

        void AddPageAction(string controlName, string labelKey, string icon, Func<string?>? blockReason = null)
        {
            Button button = C<Button>(controlName);
            if (!button.IsVisible) return;
            string? Reason()
            {
                if (!CanUseLists() || !button.IsEnabled) return Texts.T("plugins.unavailable");
                return blockReason?.Invoke() is { } key ? Texts.T(key) : null;
            }
            menu.Item(labelKey, Texts.T(labelKey), () =>
            {
                if (controlName == "PluginsReviewRepairs") OpenActions.Start(() => RunRepairReviewAsync(null, origin), "plugins.bundled.review");
                else CommandBindings.InvokeAction(button);
            },
                Reason() == null, Reason(), () => Reason() == null, Reason, icon: icon);
        }
    }
}
