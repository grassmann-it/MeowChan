using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using Ursa.Controls;

namespace MeowChan;

public partial class SourcesPage
{
    private IReadOnlyList<SourceRow> _registeredRows = Array.Empty<SourceRow>();
    internal PluginsPage PluginManagement => SourcePluginManagement;

    private void InitializeMergedSources()
    {
        Button more = this.FindControl<Button>("SourcePluginMore")!;
        WorkViewMoreSurface.PrepareKeyboardToggle(more);
        SourcePluginManagement.CatalogChanged += (_, _) => RefreshSourceRows();
        SourcePluginManagement.PresentationChanged += (_, _) => RenderSourcePluginBlock(select: false);
        SourcePluginManagement.SourcePluginPaneChanged += (_, _) => RenderDetails();
        SourcePluginManagement.BusyChanged += (_, _) => { RenderDetails(); BusyChanged?.Invoke(this, EventArgs.Empty); };
        SourcePluginManagement.SourceOverviewRequested += (_, _) =>
        {
            if (_ended) return;
            RenderDetails();
            SourcePluginManagement.FocusListOrFilter();
        };
        SourcePluginManagement.FocusSourceCard = FocusSelectedSource;
        SourcePluginManagement.FocusedSourcePluginKey = () => FocusInSourceDetails() ? Selected?.Plugin?.Key : null;
        SourcePluginManagement.OpenSourceWatches = SelectSource;
        SourcePluginManagement.RowStatusChanged += (_, _) => PresentSourceRows();
        SourcePluginManagement.SourceListProjected += (_, _) => RenderSourceOverview();
        SourcePluginManagement.ResolveSourcePlugin = id => _rows.FirstOrDefault(row => row.Id == id)?.Plugin;
        SourcePluginManagement.AttachSourceList(SourceList, () => TryReturnToSourceList());
        AutomationProperties.SetName(SourceList, Texts.T("plugins.sources"));
        SourceList.Opened += row => SelectSource(row.Id);
        SourceList.AddHandler(KeyDownEvent, OnSourceListKeyDown, RoutingStrategies.Tunnel);
        SourceList.AddHandler(PointerPressedEvent, OnSourceContextPointer, RoutingStrategies.Tunnel);
        SourceList.AddHandler(ContextRequestedEvent, (sender, e) => { if (e.TryGetPosition(SourceList, out _)) e.Handled = true; }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                e.Handled = TryDismissSourceDetail();
        }, RoutingStrategies.Bubble);
    }

    private bool FocusInSourceDetails() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Avalonia.Visual focused
        && focused.GetSelfAndVisualAncestors().Contains(this.FindControl<Border>("SourceDetailsPanel"));

    /// <summary>Focus lands on the detail heading when only the detail shows (narrow), else on the selected source's card; false when there is none.</summary>
    private bool FocusSelectedSource()
    {
        if (_ended) return false;
        if (this.FindControl<Button>("SourceBackButton")!.IsEffectivelyVisible)
        {
            FocusSourceControlAfterLayout(this.FindControl<TextBlock>("SourceHeading")!);
            return true;
        }
        return SourceList.IsEffectivelyEnabled && (SourceList.FocusId(_selectedId) || SourceList.FocusCursor());
    }

    internal bool TryDismissMergedLayer()
    {
        return SourcePluginManagement.TryDismissMergedLayer() || TryDismissSourceDetail();
    }

    private bool TryDismissSourceDetail() => !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen
        && FocusInSourceDetails() && TryReturnToSourceList();

    internal Task ActivateAsync(SourcesPluginsFilter filter = SourcesPluginsFilter.Sources) => SourcePluginManagement.ActivateMergedAsync(filter);
    internal async Task ShowPlugin(string sourceId, string? owner = null)
    {
        await SourcePluginManagement.ActivateMergedAsync();
        if (_ended) return;
        SelectSource(sourceId);
        if (Selected is { } row && row.Id == sourceId && (owner is null || row.Plugin?.PluginId == owner))
            OnPluginClick(this, new RoutedEventArgs());
    }

    private void RenderSourcePluginBlock(bool select = true)
    {
        if (_ended) return;
        var row = Selected;
        var plugin = row?.Plugin;
        if (SourcePluginManagement.ShowingSourcePluginDetails) return;
        this.FindControl<Border>("SourcePluginBlock")!.IsVisible = plugin != null;
        this.FindControl<Border>("SourcePluginBlock")!.IsEnabled = !IsBusy;
        if (plugin == null) return;
        plugin = SourcePluginManagement.RepresentativeOrSelf(plugin);
        if (select && SourcePluginManagement.Filter == SourcesPluginsFilter.Sources && SourcePluginManagement.Selected?.Key != plugin.Key)
            SourcePluginManagement.SelectSourcePlugin(plugin.Key);
        if (SourcePluginManagement.Selected?.Key != plugin.Key) return;
        SourcePluginManagement.CopySourcePluginPresentation(
            this.FindControl<TextBlock>("SourcePluginSummary")!, this.FindControl<WrapPanel>("SourcePluginSteps")!,
            this.FindControl<TextBlock>("SourcePluginNext")!, this.FindControl<TextBlock>("SourcePluginShared")!,
            this.FindControl<Button>("SourcePluginEnabled")!, this.FindControl<Button>("SourcePluginCandidate")!, this.FindControl<Button>("SourcePluginSdk")!, row!.Id,
            this.FindControl<Button>("SourcePluginReview"));
        var next = this.FindControl<TextBlock>("SourcePluginNext")!;
        if (next.Text == this.FindControl<TextBlock>("SourceAttentionReason")!.Text
            && this.FindControl<Desktop.Controls.WorkspaceBanner>("SourceAttentionBanner")!.IsVisible)
            next.IsVisible = false;
        ApplySiteSwitch(plugin, row);
        TextBlock workerText = this.FindControl<TextBlock>("SourcePluginWorker")!;
        string? workerSummary = SourcePluginManagement.WorkerHostSummaryForSource(plugin.PluginId, row!.Id);
        workerText.Text = workerSummary ?? string.Empty;
        workerText.IsVisible = !string.IsNullOrEmpty(workerSummary);
        AutomationProperties.SetName(workerText, workerText.Text);
        Button details = this.FindControl<Button>("SourcePluginButton")!;
        CommandBindings.ApplyLabeled(details, "plugins.details", Texts.T("sources.pluginDetails"));
        details.IsEnabled = !IsBusy;
        Button more = this.FindControl<Button>("SourcePluginMore")!;
        CommandBindings.Apply(more, "plugins.actions", iconOnly: true);
        AutomationProperties.SetName(more, Texts.T("plugins.actionsFor", plugin.Name));
        more.IsEnabled = !IsBusy;
    }

    private sealed record SiteToggle(string SourceId, bool Enabled);

    // A site of an engine-family plugin has its own switch while its plugin is on; with the plugin off, the copied
    // plugin button (which turns every site of the family on together) stays, so the master switch is reachable here.
    private void ApplySiteSwitch(Desktop.Plugins.PluginCatalogEntry plugin, SourceListRow row)
    {
        if (plugin.PluginId is not { } owner || plugin.Activation?.Enabled != true
            || GetSourceSiteEnabled?.Invoke(owner, row.Id) is not bool enabled) return;
        Button button = this.FindControl<Button>("SourcePluginEnabled")!;
        CommandBindings.ApplyLabeled(button, enabled ? "plugins.disable" : "plugins.enable",
            Texts.T(enabled ? "sources.site.disable" : "sources.site.enable"));
        // The copied master button carries "already enabled" while the family plugin is on; that is not true for this site.
        AutomationProperties.SetHelpText(button, string.Empty);
        ToolTip.SetTip(button, null);
        button.Tag = new SiteToggle(row.Id, !enabled);
        button.IsVisible = true;
        bool canSwitch = !IsBusy && SetSourceSiteEnabled != null && SourcePluginManagement.IsLiveInventoryReady && !_chanSourcesUnreadable;
        button.IsEnabled = canSwitch;
        if (!canSwitch && !IsBusy && SetSourceSiteEnabled != null)
        {
            string blockedTip = RulesPluginsEarlyCatalog.T(_chanSourcesUnreadable
                ? "plugins.early.chanSourcesUnreadable" : "plugins.early.waitLiveInventory");
            ToolTip.SetShowOnDisabled(button, true);
            ToolTip.SetTip(button, blockedTip);
            AutomationProperties.SetHelpText(button, blockedTip);
        }
        TextBlock shared = this.FindControl<TextBlock>("SourcePluginShared")!;
        shared.Text = Texts.T("sources.familySite", row.Name, plugin.Name);
        shared.IsVisible = true;
    }

    private async void OnSourcePluginEnabledClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SiteToggle toggle } && !IsBusy && SetSourceSiteEnabled is { } set)
        {
            if (!SourcePluginManagement.IsLiveInventoryReady)
            {
                SetActionError(RulesPluginsEarlyCatalog.T("plugins.early.waitLiveInventory"));
                return;
            }
            if (_chanSourcesUnreadable)
            {
                SetActionError(RulesPluginsEarlyCatalog.T("plugins.early.chanSourcesUnreadable"));
                return;
            }
            bool saved = false;
            string? failureMessage = null;
            _busy = true; BusyChanged?.Invoke(this, EventArgs.Empty); RenderDetails();
            try { saved = await set(toggle.SourceId, toggle.Enabled); }
            catch (PluginInventoryNotReadyException error) { failureMessage = RulesPluginsEarlyCatalog.T(error.ReasonKey); }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or IOException
                or UnauthorizedAccessException) { }
            finally
            {
                _busy = false;
                if (!_ended)
                {
                    SetActionError(saved ? null : failureMessage ?? Texts.T("sources.site.saveFailed"));
                    if (saved) RefreshSourceRows();
                    if (GetSourceMediaIntegrityPolicies?.Invoke() is { } current)
                        _rows = _rows.Select(item => item with { MediaIntegrityPolicy = SourcesSnapshot.FindPolicy(item.Id, current) }).ToArray();
                    BusyChanged?.Invoke(this, EventArgs.Empty); RenderDetails();
                }
            }
            return;
        }
        await ExecuteSourcePluginButton(sender);
    }
    private async void OnSourcePluginCandidateClick(object? sender, RoutedEventArgs e) => await ExecuteSourcePluginButton(sender);
    private Task ExecuteSourcePluginButton(object? sender) => sender is Button action && !IsBusy
        ? SourcePluginManagement.ExecuteSourcePluginActionAsync(action) : Task.CompletedTask;
    private void OnSourcePluginSdkClick(object? sender, RoutedEventArgs e) { if (!IsBusy) SourcePluginManagement.ApproveSourceSdk(); }
    private void OnSourcePluginReviewClick(object? sender, RoutedEventArgs e)
    { if (!IsBusy) SourcePluginManagement.ReviewSourceRepair((sender as Button)?.Tag as BundledChangeOffer); }
    private void OnSourcePluginMoreClick(object? sender, RoutedEventArgs e)
    {
        if (!IsBusy && Selected?.Plugin is { } plugin && sender is Button origin)
            SourcePluginManagement.OpenPluginActionMenu(plugin.Key, origin, details: true);
    }

    private void OnSourceListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || IsBusy || !Desktop.Controls.ContextClick.IsKey(e)) return;
        if (SourceList.Current is { IsGroup: false } row && SourceList.Realized(row.Id) is { } item)
        {
            OpenSourceContextMenu(item, row.Id);
            Desktop.Controls.ContextClick.ConsumeOpeningKeyRelease(item.ContextMenu, e.Key, SourceList);
        }
        e.Handled = true;
    }
}
