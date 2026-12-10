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
    private const double CompactHeaderWidth = 1000;
    private const double TightHeaderWidth = 520;
    private readonly TextBlock _addLabel = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private static bool IsCompactHeaderAt(double width) => width is > 0 and <= CompactHeaderWidth;
    private static bool IsTightHeaderAt(double width) => width is > 0 and <= TightHeaderWidth;
    private bool IsCompactHeader => IsCompactHeaderAt(Bounds.Width);
    private bool IsTightHeader => IsTightHeaderAt(Bounds.Width);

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
            ReloadSplitSize();
        }
        RefreshWorkViewPresentation(changed);
        if (Selected is { } entry) PopulateOpenSections(entry);
        RefreshPluginActions();
    }

    private ContextMenu? _pluginSurfaceMenu;
    internal ContextMenu? PluginSurfaceMenu => _pluginSurfaceMenu;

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
        // In a short Minimal detail view, keep the page menu and help reachable.
        // Back returns to Add in the inventory.
        bool compactDetail = _workView == WorkView.Barebones && _narrow && Bounds.Height <= CompactDetailPageHeight
            && C<Border>("PluginDetailCard").IsVisible;
        WrapPanel actions = C<WrapPanel>("PluginsHeaderActions");
        Button add = C<Button>("PluginsAdd");
        Button emptyAdd = C<Button>("PluginsEmptyAdd");
        bool detail = C<Border>("PluginDetailCard").IsVisible || _sourceDetailVisible;
        bool sourceEmpty = _sourceList != null && ActiveList == _sourceList && _sourceRows.Count == 0;
        add.IsVisible = !(C<WorkspaceEmptyState>("PluginsEmptyState").IsEffectivelyVisible && emptyAdd.IsVisible) && !sourceEmpty;
        _addLabel.IsVisible = !IsTightHeader;
        add.Classes.Set(WorkspaceIcons.SquareClass, IsTightHeader);
        bool inventoryPrimary = !detail && !_bulkMode && CanUseLists();
        add.Classes.Set("primary", inventoryPrimary);
        emptyAdd.Classes.Set("primary", inventoryPrimary);
        C<Button>("PluginsRefresh").IsEnabled = CanUseLists() && _services != null;
        C<Button>("PluginsFolder").IsEnabled = CanUseLists() && _services != null;
        bool canManageInventory = CanUseLists() && _services != null && IsLiveInventoryReady;
        C<Button>("PluginsMarketplace").IsEnabled = canManageInventory && _services?.Marketplace != null;
        C<Button>("PluginsLocalTagger").IsEnabled = canManageInventory && _services?.LocalTaggerModels != null;
        RefreshListToolsWorkView();
        RefreshPluginsMoreButton();
        if (actions.IsVisible == !compactDetail) return;
        bool hadFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
            && actions.IsVisualAncestorOf(focused);
        actions.IsVisible = !compactDetail;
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
        C<ComboBox>("PluginCategory").IsVisible = !IsCompactHeader;
        WorkViewGate.Apply(C<ComboBox>("PluginListFilter"), _workView, stateVisible: !IsCompactHeader,
            nonDefaultState: _filterRevealed || ListFilter != Desktop.Plugins.PluginListFilter.All);
        WorkViewGate.Apply(C<Button>("PluginListSelect"), _workView, stateVisible: !IsCompactHeader, nonDefaultState: _bulkMode);
        C<Button>("PluginListReset").IsVisible = !IsTightHeader && ListResetAvailable;
        C<Button>("PluginListMatch").IsVisible = !IsCompactHeader && _bulkMode;
    }

    private bool CanUseHeaderListTools() => CanUseLists() && C<Grid>("PluginListTools").IsEffectivelyVisible;

    private void AddListActions(ContextMenuBuilder menu)
    {
        if (!C<Grid>("PluginListTools").IsVisible) return;
        ComboBox status = C<ComboBox>("PluginListFilter");
        Button select = C<Button>("PluginListSelect");
        if (IsCompactHeader)
        {
            AddFilterChoices(menu, C<ComboBox>("PluginCategory"), "plugins.list.type", "filter");
            AddFilterChoices(menu, status, "plugins.list.status", CommandCatalog.Get("plugins.list.filter").Icon);
        }
        else if (!status.IsVisible)
            menu.Command("plugins.list.filter", () =>
            {
                _filterRevealed = true;
                FitHeaderActions();
                status.Focus();
            }, availableWhen: CanUseHeaderListTools);
        if (!select.IsVisible)
        {
            string action = _bulkMode ? "plugins.list.done" : "plugins.list.selection";
            menu.Command(action, () =>
            {
                OnListSelectMode(this, new RoutedEventArgs());
                if (select.IsVisible) select.Focus();
            }, entryId: "plugins.list.selection", label: Texts.T(action), availableWhen: CanUseHeaderListTools);
        }
        if (IsCompactHeader && _bulkMode)
            menu.Command("selection.select-all", () => OnListSelectMatches(this, new RoutedEventArgs()),
                label: Texts.T("plugins.list.selectMatches"), entryId: "plugins.list.selectMatches",
                showShortcut: false, availableWhen: CanUseHeaderListTools);
        if (IsTightHeader && ListResetAvailable)
            menu.Command("media.filter.reset-all", () => OnListReset(this, new RoutedEventArgs()),
                label: Texts.T("plugins.list.reset"), entryId: "plugins.list.reset",
                showShortcut: false, availableWhen: CanUseHeaderListTools);
    }

    private void AddFilterChoices(ContextMenuBuilder menu, ComboBox filter, string id, string icon)
    {
        var choices = new ContextMenuBuilder();
        for (int index = 0; index < filter.Items.Count; index++)
        {
            int choice = index;
            choices.Radio(id, id + "." + choice, (string)filter.Items[choice]!, filter.SelectedIndex == choice, () =>
            {
                if (CanUseHeaderListTools()) filter.SelectedIndex = choice;
            });
        }
        menu.Submenu(id, Texts.T(id), choices.ToModel(), icon: icon, tooltip: filter.SelectedItem as string);
    }

    private void RefreshPluginsMoreButton()
    {
        Button origin = C<Button>("PluginsMoreButton");
        WorkViewMoreSurface.Apply(origin, Texts.T("workview.pageActions", C<PageHeader>("PluginsPageHeader").PageName));
        origin.IsEnabled = CanUseLists();
    }

    private void OnPluginsMoreClick(object? sender, RoutedEventArgs e)
    {
        if (!CanUseLists()) return;
        Button origin = C<Button>("PluginsMoreButton");
        OpenPluginSurfaceMenu(origin, PluginsMoreMenu(origin));
    }

    private ContextMenuBuilder PluginsMoreMenu(Button origin)
    {
        var menu = new ContextMenuBuilder().Named(Texts.T("workview.more"));
        AddListActions(menu);
        menu.Section();
        foreach (var entry in WorkViewMoreSurface.ForButtons([C<Button>("PluginsRefresh"), C<Button>("PluginsFolder")], _workView))
        {
            string? Reason() => entry.CanRun() ? null : Texts.T("plugins.unavailable");
            menu.Command(entry.CommandId!, entry.Run, entry.CanRun(), Reason(), entry.Label(),
                availableWhen: entry.CanRun, reasonWhen: Reason, keyContext: "plugins");
        }
        menu.Section();
        Func<string?> liveInventoryReason = () => IsLiveInventoryReady ? null : "plugins.early.waitLiveInventory";
        AddPageAction("PluginsMarketplace", "marketplace.title", CommandCatalog.Get("navigation.sources").Icon, liveInventoryReason);
        AddPageAction("PluginsLocalTagger", "localTagger.title", CommandCatalog.Get("navigation.tagging").Icon, liveInventoryReason);
        menu.Section();
        AddPageAction("PluginsReviewRepairs", "plugins.repair.review", "check", BundledReviewBlockReasonKey);
        return menu;

        void AddPageAction(string controlName, string labelKey, string icon, Func<string?>? blockReason = null)
        {
            Button button = C<Button>(controlName);
            if (!button.IsVisible) return;
            string? Reason()
            {
                if (blockReason?.Invoke() is { } key) return RulesPluginsEarlyCatalog.T(key);
                if (!CanUseLists() || !button.IsEnabled) return Texts.T("plugins.unavailable");
                return null;
            }
            menu.Item(labelKey, Texts.T(labelKey), () =>
            {
                if (controlName == "PluginsReviewRepairs")
                {
                    // The review admits input only after the menu has released the owner window.
                    ClosePluginSurfaceMenu();
                    OpenActions.Start(() => RunRepairReviewAsync(null, origin), "plugins.bundled.review");
                }
                else CommandBindings.InvokeAction(button);
            },
                Reason() == null, Reason(), () => Reason() == null, Reason, icon: icon);
        }
    }
}
