using System.Collections.Generic;
using Avalonia.Input;
using Avalonia.Threading;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

// Work views (plan AP5, WV6, §1.10). Approval and activation flows (enable, candidate choice, SDK transition, the draft
// footer with its reasons, recovery) and every problem or error stay in all views. Refresh and the plugin folder
// move to More only if their localized labels do not fit. Developer details remain reachable through the plugin's More actions.
public partial class PluginsPage
{
    private const double CompactDetailPageHeight = 400;

    private readonly double _headerStackBelowWidth;

    // A page without a main window (fixtures, tests) shows everything, as before work views; the window sets its own view.
    private WorkView _workView = WorkView.Advanced;
    private bool _developerRevealed;
    private bool _filterRevealed;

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

    private Button[] HeaderMovableActions() => [C<Button>("PluginsRefresh"), C<Button>("PluginsFolder")];

    private bool _headerActionsOverflow;

    private void ApplyHeaderFit(bool overflow)
    {
        if (_headerActionsOverflow == overflow) return;
        Button more = C<Button>("PluginsMoreButton");
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool moveFocus = overflow ? HeaderMovableActions().Any(button => button.IsKeyboardFocusWithin)
            : more.IsKeyboardFocusWithin;
        _headerActionsOverflow = overflow;
        C<Border>("PluginsRefreshSlot").IsVisible = !overflow;
        C<Border>("PluginsFolderSlot").IsVisible = !overflow;
        PopupToggle.Close(more);
        WorkViewMoreSurface.Configure(more, HeaderMoreEntries().Count());
        if (moveFocus) Dispatcher.UIThread.Post(() =>
        {
            object? current = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (current == null || ReferenceEquals(current, focused))
                (C<Border>("PluginsRefreshSlot").IsVisible ? C<Button>("PluginsRefresh") : more).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void RefreshWorkViewPresentation(bool viewChanged = false)
    {
        if (_ended) return;
        WorkView view = _workView;
        FitHeaderActions();
        RefreshListToolsWorkView();
        // The developer area: a build error, candidate diagnostics, a probe result or any problem of the plugin keeps it on the page (R6).
        WorkViewGate.Apply(C<Expander>("PluginDeveloperExpander"), view, nonDefaultState: _developerRevealed || DeveloperAreaNeedsAttention());
    }

    private void FitHeaderActions()
    {
        // The list toolbar can take several rows. On a short single-pane Minimal detail,
        // Back returns to those actions while the detail keeps room for its form and fixed footer.
        bool compactDetail = _workView == WorkView.Barebones && _narrow && Bounds.Height <= CompactDetailPageHeight
            && C<Border>("PluginDetailCard").IsVisible;
        WrapPanel actions = C<WrapPanel>("PluginsHeaderActions");
        C<Button>("PluginsAdd").IsVisible = !C<WorkspaceEmptyState>("PluginsEmptyState").IsEffectivelyVisible
            || !C<Button>("PluginsEmptyAdd").IsVisible;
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
        WorkViewMoreSurface.Configure(C<Button>("PluginsMoreButton"), HeaderMoreEntries().Count());
    }

    private IEnumerable<WorkViewMoreSurface.Entry> HeaderMoreEntries()
    {
        if (_headerActionsOverflow)
            foreach (var item in WorkViewMoreSurface.ForButtons(HeaderMovableActions(), _workView, _ => _headerActionsOverflow)) yield return item;
        if (_workView == WorkView.Barebones && !C<ComboBox>("PluginListFilter").IsVisible)
            yield return new(25, "plugins.list.filter", () => CommandCatalog.Label("plugins.list.filter"), () =>
            {
                _filterRevealed = true;
                RefreshListToolsWorkView();
                C<ComboBox>("PluginListFilter").Focus();
            }, CanUseLists);
        if (_workView == WorkView.Barebones && !_bulkMode)
            yield return new(30, "plugins.list.selection", () => CommandCatalog.Label("plugins.list.selection"),
                () => OnListSelectMode(this, new RoutedEventArgs()), CanUseLists);
    }

    private void OnPluginsMoreClick(object? sender, RoutedEventArgs e) =>
        WorkViewMoreSurface.Open(C<Button>("PluginsMoreButton"), HeaderMoreEntries());
}
