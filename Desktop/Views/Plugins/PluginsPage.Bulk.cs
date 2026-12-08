using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class PluginsPage
{
    private sealed record ListChange(PluginListRow Row, string? PluginId, string? PluginName, string? SourceId,
        PluginActionTarget? Target, string? Blocked, IReadOnlyList<(string Id, string Name)> Sites, bool AlsoChangesPlugin);

    internal Func<string, PluginCatalogEntry?>? ResolveSourcePlugin { get; set; }

    private string? ListChangeBlockReason(PluginSelectionList list, PluginListRow row, bool enabled, PluginCatalogEntry? entry)
    {
        if (!IsLiveInventoryReady) return "plugins.early.waitLiveInventory";
        if (_services == null || entry?.PluginId == null || entry.Activation == null || row.Enabled == null
            || list == _sourceList && _services.SetSourceEnabledAsync == null)
            return "plugins.reason.noActivation";
        if (row.Enabled == enabled) return enabled ? "plugins.reason.alreadyEnabled" : "plugins.reason.alreadyDisabled";
        return enabled ? EnableReviewBlockReason(entry) : null;
    }

    private ListChange PlanListChange(PluginSelectionList list, PluginListRow row, bool enabled)
    {
        PluginCatalogEntry? entry = ListActionEntry(list, row);
        var activation = entry?.Activation;
        string? pluginId = entry?.PluginId;
        string? blocked = ListChangeBlockReason(list, row, enabled, entry);
        PluginActionTarget? target = entry != null && _catalog != null ? PluginActionTarget.Capture(entry, _catalog.Profile.Revision) : null;
        string? sourceId = list == _sourceList ? row.Id : null;
        bool? siteSwitch = sourceId != null && pluginId != null ? _services?.GetSourceSiteEnabled?.Invoke(pluginId, sourceId) : null;
        bool changesPlugin = activation != null && activation.Enabled != enabled && (enabled || siteSwitch == null);
        IEnumerable<SourceDescription> affected = entry?.Description?.Sources ?? [];
        if (changesPlugin && activation != null)
        {
            var scheduled = activation.Pending?.Description ?? activation.Pinned?.Description
                ?? activation.Candidates.FirstOrDefault(candidate => candidate.CandidateId == activation.StartupCandidateId)?.Description;
            affected = (scheduled?.Sources ?? affected).Concat(activation.Active?.Description.Sources ?? []);
        }
        (string Id, string Name)[] sites = changesPlugin
            ? affected.DistinctBy(site => site.SourceId, StringComparer.Ordinal)
                 .Where(site => site.SourceId == sourceId || pluginId == null
                    || _services?.GetSourceSiteEnabled?.Invoke(pluginId, site.SourceId) != false)
                .Select(site => (site.SourceId, site.Name)).ToArray()
            : [];
        if (sourceId != null && !sites.Any(site => site.Id == sourceId)) sites = [.. sites, (sourceId, row.Name)];
        return new(row, pluginId, entry?.Name, sourceId, target, blocked, sites, changesPlugin);
    }

    private Task ToggleListRowAsync(PluginSelectionList list, PluginListRow row, Control origin)
    {
        if (row.Enabled is not bool enabled || !CanUseLists() || list != ActiveList || !list.IsEffectivelyVisible)
            return Task.CompletedTask;
        if (list == PluginList)
        {
            if (_catalog == null || ListActionEntry(list, row) is not { } entry || list.Realized(row.Id) is not { } item)
                return Task.CompletedTask;
            var target = PluginActionTarget.Capture(entry, _catalog.Profile.Revision);
            var action = CapturePluginActionInvocation(enabled ? "plugins.disable" : "plugins.enable", target)
                with { ListContext = new(list, row.Id, item) };
            return ExecutePluginActionAsync(action, origin);
        }
        var change = PlanListChange(list, row, !enabled);
        bool family = change.SourceId != null && change.AlsoChangesPlugin && change.Sites.Any(site => site.Id != change.SourceId);
        return ExecuteListChangesAsync(list, [change], !enabled, confirm: family, originId: row.Id);
    }

    private void OnListEnable(object? sender, RoutedEventArgs e) => RunBulk(true);
    private void OnListDisable(object? sender, RoutedEventArgs e) => RunBulk(false);
    private void RunBulk(bool enabled)
    {
        var list = ActiveList;
        if (!_bulkMode) return;
        OpenActions.Start(() => ExecuteListChangesAsync(list, list.Matches.Where(row => row.Marked)
            .Select(row => PlanListChange(list, row, enabled)).ToArray(), enabled, confirm: true), "plugins.list.bulk");
    }

    private async Task ExecuteListChangesAsync(PluginSelectionList list, IReadOnlyList<ListChange> changes,
        bool enabled, bool confirm, string? originId = null)
    {
        if (changes.Count == 0 || !CanUseLists() || _services is not { } services || _catalog is not { } catalog
            || !CommandRouter.IsRoutingContextActive(this, this)) return;
        if (!IsLiveInventoryReady) { ErrorLocalized("plugins.early.waitLiveInventory"); return; }
        var owner = TopLevel.GetTopLevel(this);
        long operationGeneration = _operationGeneration;
        var runnable = changes.Where(change => change.Blocked == null).ToArray();
        var blocked = changes.Where(change => change.Blocked != null).Select(change => change.Row.Name + " · " + RulesPluginsEarlyCatalog.T(change.Blocked!)).ToArray();
        string action = Texts.T(enabled ? "plugins.list.enable" : "plugins.list.disable", runnable.Length);
        string message = Texts.T("plugins.list.scope", runnable.Where(change => change.AlsoChangesPlugin).Select(change => change.PluginId).Distinct().Count(),
            runnable.SelectMany(change => change.Sites).Select(site => site.Id).Distinct(StringComparer.Ordinal).Count());
        if (confirm)
        {
            var scope = runnable.Where(change => change.Sites.Count != 0).GroupBy(change => change.PluginId, StringComparer.Ordinal)
                .Select(plugin =>
                {
                    var sites = plugin.SelectMany(change => change.Sites).DistinctBy(site => site.Id, StringComparer.Ordinal);
                    return "\n\n" + plugin.First().PluginName + " · " + plugin.Key + "\n"
                        + string.Join("\n", sites.Select(site => site.Name + " · " + site.Id));
                });
            message += string.Concat(scope);
        }
        if (blocked.Length > 0) message += "\n\n" + Texts.T("plugins.list.blocked", blocked.Length) + "\n" + string.Join("\n", blocked);
        if (runnable.Length == 0)
        {
            Error(message);
            return;
        }
        if (confirm)
        {
            if (owner is not Window window) return;
            var prompt = DialogPrompt.Build(action, message, action, Texts.T("plugins.cancel"), danger: !enabled,
                automationId: "PluginListConfirmation");
            Task<bool> answer = prompt.Window.ShowDialog<bool>(window);
            // Some window managers leave native focus on the now-disabled owner.
            prompt.Window.Activate();
            if (!await answer) return;
        }
        if (!CanUseLists() || !ReferenceEquals(services, _services) || !ReferenceEquals(list, ActiveList)
            || !IsEffectivelyVisible || !list.IsEffectivelyVisible || !ReferenceEquals(owner, TopLevel.GetTopLevel(this))
            || operationGeneration != _operationGeneration) return;
        var current = list.Matches.Where(row => originId == null ? row.Marked : row.Id == originId)
            .Select(row => PlanListChange(list, row, enabled)).ToArray();
        if (catalog.Profile.Revision != _catalog?.Profile.Revision || changes.Count != current.Length
            || !changes.Zip(current).All(pair => SameListChange(pair.First, pair.Second)))
        {
            ErrorLocalized("plugins.list.conflict");
            return;
        }
        (long generation, CancellationToken token) = BeginOperation();
        long revision = catalog.Profile.Revision;
        int saved = 0, attempted = 0;
        var notices = new List<string>();
        try
        {
            foreach (var target in runnable)
            {
                token.ThrowIfCancellationRequested();
                attempted++;
                if (target.SourceId is { } sourceId)
                {
                    var result = await services.SetSourceEnabledAsync!(target.PluginId!, sourceId, enabled, revision, token);
                    if (result.ProfileRevision is { } next)
                    {
                        if (result.Succeeded || result.NeedsRestart || next != revision) saved++;
                        revision = next;
                    }
                    if (result.ErrorMessage != null) notices.Add(target.Row.Name + " · " + result.ErrorMessage);
                }
                else
                {
                    var result = await services.SetPluginEnabledAsync(target.PluginId!, enabled, revision, token);
                    revision = result.Revision;
                    saved++;
                }
            }
        }
        catch (PluginProfileConflictException) { notices.Add(Texts.T("plugins.list.conflict")); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { notices.Add(Texts.T("plugins.error.change") + " " + error.Message); }
        finally
        {
            bool restoreFocus = false;
            try
            {
                if (!_ended && ReferenceEquals(services, _services))
                {
                    if (generation == _operationGeneration)
                    {
                        await RefreshAsync(generation);
                        if (!_ended && generation == _operationGeneration && ReferenceEquals(services, _services))
                        {
                            RowStatusChanged?.Invoke(this, EventArgs.Empty);
                            _bulkMarks.Clear();
                            ProjectActiveList();
                            if (confirm || notices.Count > 0 || saved != runnable.Length)
                            {
                                SetTestStatus("plugins.list.result", saved, blocked.Length, attempted - saved, runnable.Length - attempted);
                                if (notices.Count > 0) Error(string.Join("\n", notices));
                            }
                            restoreFocus = originId != null && ReferenceEquals(list, ActiveList);
                        }
                        else if (saved > 0)
                        {
                            InvalidateCatalog();
                        }
                    }
                    else if (saved > 0)
                    {
                        InvalidateCatalog();
                    }
                }
            }
            finally
            {
                FinishOperation(generation);
            }
            if (!_ended && generation == _operationGeneration && ReferenceEquals(services, _services)
                && ReferenceEquals(list, ActiveList) && list.IsEffectivelyVisible)
            {
                if (restoreFocus) list.FocusId(originId!, "PluginRowSwitch");
                else if (originId == null && !C<Button>("PluginListMatch").Focus()) FocusListOrFilter();
            }
        }
    }

    private static bool SameListChange(ListChange expected, ListChange current) =>
        expected.Row.Id == current.Row.Id && expected.Row.Target == current.Row.Target
        && expected.Target == current.Target && expected.SourceId == current.SourceId && expected.Blocked == current.Blocked
        && expected.AlsoChangesPlugin == current.AlsoChangesPlugin && expected.Sites.SequenceEqual(current.Sites);
}
