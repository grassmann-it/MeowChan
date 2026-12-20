using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.PluginHost.Secrets;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Runtime;

namespace MeowChan;

public partial class MainWindow
{
    private async Task ReviewStartupPluginRepairsAsync()
    {
        if (_isClosing) return;
        if (!_restoreCompleted)
        {
            ShowNotification(Texts.T("plugins.repair.review"), Texts.T("booru.ui.repair.notReady"),
                NotificationType.Warning, operation: "plugins.repair.review");
            return;
        }
        EnsureSourcesPage();
        SourcesPage sources = _sourcesPage!;
        PluginsPage plugins = _pluginsPage!;
        string? reason = plugins.BundledReviewBlockReasonKey();
        if (reason is null && NavigateWorkspace(WorkspacePage.Sources))
        {
            await sources.ActivateAsync(SourcesPluginsFilter.AllPlugins);
            if (_isClosing || _selectedPage != WorkspacePage.Sources || !ReferenceEquals(_pluginsPage, plugins)) return;
            if (await plugins.ReviewBundledBuildsAsync()) return;
            reason = plugins.BundledReviewBlockReasonKey();
        }
        ShowNotification(Texts.T("plugins.repair.review"), Texts.T(reason ?? "booru.ui.repair.notReady"),
            NotificationType.Warning, operation: "plugins.repair.review");
    }

    // Reuse the local lists behind the Downloads tab, including all instances of the source.
    private int? SourceWatcherCount(string sourceId)
    {
        int? count = null;
        foreach (var source in _downloadsWatcherSources.Values)
        {
            if (source.Services.Search.ProviderId != sourceId) continue;
            var view = source.Model.View;
            if (view.Status is not (BooruWatcherListStatus.Ready or BooruWatcherListStatus.Empty)) return null;
            count = (count ?? 0) + view.Rows.Count(row => row.Watcher.Status != BooruWatcherStatus.Removed);
        }
        return count;
    }

    private void InitializePluginPage()
    {
        _pluginsPage = _sourcesPage!.PluginManagement;
        _pluginsPage.GetManagementServices = CreatePluginManagementServices;
        _pluginsPage.AttachSplitStore(ReadSplitPreference, SaveSplitPreferenceAsync);
        _pluginsPage.GetEditorOptions = () => new PluginEditorOptions(_config.PluginEditorExecutable, _config.PluginEditorArguments);
        _pluginsPage.SaveEditorOptionsAsync = options => _session.SaveViewPreferencesAsync(config =>
        {
            config.PluginEditorExecutable = options.Executable;
            config.PluginEditorArguments = options.Arguments.ToArray();
        });
        _pluginsPage.ApplyWorkView(ConfiguredWorkView, viewChanged: true);
        _sourcesPage.GetSourceMediaIntegrityPolicies = _session.GetSourceMediaIntegrityPolicies;
        _sourcesPage.SetSourceMediaIntegrityPermission = _session.SetSourceMediaIntegrityPermissionAsync;
        _sourcesPage.IsBooruSourceActive = _session.IsBooruSourceActive;
        _sourcesPage.GetBooruWatcherCount = SourceWatcherCount;
        _sourcesPage.ResolveBooruAccountScope = ResolveBooruAccountScope;
        _sourcesPage.OpenBooruAccount = OpenBooruAccount;
        _pluginsPage.ResolveBooruAccountScope = ResolveBooruAccountScope;
        _pluginsPage.OpenBooruAccount = OpenBooruAccount;
        _sourcesPage.GetSourceSiteEnabled = _session.GetSourceSiteEnabled;
        _sourcesPage.SetSourceSiteEnabled = _session.SetSourceSiteEnabledAsync;
        _pluginsPage.CatalogChanged += (_, _) =>
        {
            if (_session.PluginsReady && _pluginsPage?.HasPluginInventory == true)
                StartupTimingRegistry.Current?.MarkNamed("plugins-list-bound");
        };
        if (CreatePluginManagementServices() is { } services) _pluginsPage.Attach(services);
    }
    internal Func<IReadOnlyList<BooruAccountManagement>>? BooruAccountsForTests { get; set; }

    private IReadOnlyList<BooruAccountManagement> GetBooruAccounts() =>
        BooruAccountsForTests?.Invoke() ?? _session.Plugins?.GetBooruAccounts() ?? [];

    private BooruAccountScope? ResolveBooruAccountScope(string owner, string sourceId) =>
        GetBooruAccounts().FirstOrDefault(entry => entry.Scope.PluginId == owner && entry.Scope.SourceId == sourceId)?.Scope;

    private void OpenBooruAccount(BooruAccountScope scope) => OpenBooruAccount(scope, null);

    private void OpenBooruAccount(BooruAccountScope scope, Func<bool>? stillRequested)
    {
        var session = _session;
        bool ScopeCurrent() => ReferenceEquals(session, _session) && GetBooruAccounts().Any(entry => entry.Scope == scope);
        if (!ScopeCurrent()) return;
        long watcherNavigation = _downloadsWatcherNavigationRevision;
        int? navigation = null;
        OpenSettingsWithAction(
            editor =>
            {
                if (_isClosing || !ReferenceEquals(session, _session) || _selectedPage != WorkspacePage.Settings
                    || (navigation.HasValue && navigation.Value != _mediaPageNavigationRevision) || !ScopeCurrent()
                    || (stillRequested is not null && (watcherNavigation != _downloadsWatcherNavigationRevision || !stillRequested())))
                    return false;
                editor.RevealBooruAccount(scope);
                return true;
            },
            onOpened: () => navigation = _mediaPageNavigationRevision);
    }

    private PluginManagementServices? CreatePluginManagementServices()
    {
        if (_session.Plugins is not { } plugins) return null;
        return new PluginManagementServices(plugins.ManagementProfileStore, plugins.ManagementCompilationService, plugins.Inventory,
            plugins.PluginDirectory, plugins.DescribeForManagementAsync, plugins.StartTestWorkerAsync, PluginProbe.ReadAsync)
        {
            Marketplace = DesktopFeatureFlags.MarketplaceEnabled ? plugins.Marketplace : null,
            LocalTaggerModels = DesktopFeatureFlags.LocalTaggerEnabled ? plugins.LocalTaggerModels : null,
            GetWorkerSnapshots = plugins.Runtime.GetSnapshots,
            GetProductionWorkerSnapshots = plugins.GetProductionWorkerSnapshots,
            RetryProductionWorkerAsync = plugins.RetryProductionWorkerAsync,
            GetSharedPluginsPerWorker = () => plugins.SharedPluginsPerWorkerLimit,
            HasSdkMismatch = plugins.SdkMismatches.Has,
            SetPluginEnabledAsync = plugins.SetPluginEnabledAsync,
            SetSourceEnabledAsync = _session.SetSourceEnabledAtRevisionAsync,
            GetSourceSiteEnabled = _session.GetSourceSiteEnabled,
            GetRuleScopes = () => _session.TryGetConfirmedMediaRules()?.Rules.Select(rule => rule.Scope).ToArray() ?? []
        };
    }

    private readonly object _pluginRecoveryGate = new();
    private PluginSession? _pluginRecoverySource;
    private bool _pluginRecoveryPosted;
    private Dictionary<string, PluginWorkerRecoveryOutcome> _seenPluginRecovery = new(StringComparer.Ordinal);

    private void StartPluginRecoveryNotices()
    {
        if (_session.Plugins is not { } plugins) return;
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource != null) return;
            _pluginRecoverySource = plugins;
            plugins.ProductionRecoveryChanged += QueuePluginRecoveryNotices;
        }
        QueuePluginRecoveryNotices(plugins); // Include outcomes that preceded session restore.
    }

    private void StopPluginRecoveryNotices()
    {
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource is { } plugins) plugins.ProductionRecoveryChanged -= QueuePluginRecoveryNotices;
            _pluginRecoverySource = null;
            _pluginRecoveryPosted = false;
        }
        _seenPluginRecovery.Clear();
    }

    private void QueuePluginRecoveryNotices(PluginSession plugins)
    {
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource != plugins || _pluginRecoveryPosted) return;
            _pluginRecoveryPosted = true;
        }
        // Coalesce outcomes already waiting on the dispatcher, including those from a shared process.
        Dispatcher.UIThread.Post(() =>
        {
            lock (_pluginRecoveryGate)
            {
                if (_pluginRecoverySource != plugins) return;
                _pluginRecoveryPosted = false;
            }
            ShowPluginRecoveryNotices(plugins);
        }, DispatcherPriority.Background);
    }

    private void ShowPluginRecoveryNotices(PluginSession plugins)
    {
        if (_isClosing) return;
        var (current, restarted, blocked) = SamplePluginRecovery(plugins.GetProductionRecoveryOutcomes(), _seenPluginRecovery);
        _seenPluginRecovery = current;
        List<string> lines = [];
        if (blocked.Count > 0) lines.Add(Texts.T("plugins.worker.pausedNotice", string.Join(", ", blocked.Distinct())));
        if (restarted.Count > 0) lines.Add(Texts.T("plugins.worker.restartedNotice", string.Join(", ", restarted.Distinct())));
        if (lines.Count > 0)
            ShowNotification(Texts.T("notification.session"), string.Join("\n", lines),
                blocked.Count > 0 ? NotificationType.Warning : NotificationType.Success, operation: "plugins.worker.recovery");
    }

    internal static (Dictionary<string, PluginWorkerRecoveryOutcome> Seen, List<string> Restarted, List<string> Blocked)
        SamplePluginRecovery(IEnumerable<(string PluginId, string Name, PluginWorkerRecoveryOutcome Outcome)> outcomes,
            IReadOnlyDictionary<string, PluginWorkerRecoveryOutcome> seen)
    {
        Dictionary<string, PluginWorkerRecoveryOutcome> current = new(StringComparer.Ordinal);
        List<string> restarted = [], blocked = [];
        // The outcome was captured on the worker transition. Live process state can already have changed.
        foreach (var (pluginId, name, outcome) in outcomes)
        {
            var before = seen.GetValueOrDefault(pluginId);
            if (before?.RegistrationId != outcome.RegistrationId) before = null;
            current[pluginId] = outcome;
            if (outcome.RequiresIntervention)
            {
                if (before?.RequiresIntervention != true) blocked.Add(name);
            }
            else if (outcome.RecoveryCount > (before?.RecoveryCount ?? 0)) restarted.Add(name);
        }
        return (current, restarted, blocked);
    }
}
