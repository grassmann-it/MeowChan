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

namespace MeowChan;

public partial class MainWindow
{
    private async Task ReviewStartupPluginRepairsAsync()
    {
        if (_isClosing) return;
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
            NotificationType.Information);
    }

    private void InitializePluginPage()
    {
        _pluginsPage = _sourcesPage!.PluginManagement;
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
        _sourcesPage.ResolveBooruAccountScope = ResolveBooruAccountScope;
        _sourcesPage.OpenBooruAccount = OpenBooruAccount;
        _pluginsPage.ResolveBooruAccountScope = ResolveBooruAccountScope;
        _pluginsPage.OpenBooruAccount = OpenBooruAccount;
        _sourcesPage.GetSourceSiteEnabled = _session.GetSourceSiteEnabled;
        _sourcesPage.SetSourceSiteEnabled = _session.SetSourceSiteEnabledAsync;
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
        if (!ScopeCurrent() || !NavigateWorkspace(WorkspacePage.Settings)) return;
        int navigation = _mediaPageNavigationRevision;
        long watcherNavigation = _downloadsWatcherNavigationRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosing && ReferenceEquals(session, _session) && _selectedPage == WorkspacePage.Settings
                && navigation == _mediaPageNavigationRevision && ScopeCurrent()
                && (stillRequested is null || (watcherNavigation == _downloadsWatcherNavigationRevision && stillRequested())))
                _settingsEditor?.RevealBooruAccount(scope);
        }, DispatcherPriority.Loaded);
    }

    private PluginManagementServices? CreatePluginManagementServices()
    {
        if (_session.Plugins is not { } plugins) return null;
        return new PluginManagementServices(plugins.ProfileStore, plugins.CompilationService, plugins.Inventory,
            plugins.PluginDirectory, plugins.DescribeTestAsync, plugins.StartTestWorkerAsync, PluginProbe.ReadAsync)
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
            GetRuleScopes = () => _session.MediaRules.Rules.Select(rule => rule.Scope).ToArray()
        };
    }

    private readonly object _pluginRecoveryGate = new();
    private PluginSession? _pluginRecoverySource;
    private bool _pluginRecoveryPosted;
    private Dictionary<string, PluginProductionWorkerSnapshot> _pendingPluginRecovery = new(StringComparer.Ordinal);
    private Dictionary<string, (long Registration, long Restarts, bool Blocked)> _seenPluginRecovery = new(StringComparer.Ordinal);

    private void StartPluginRecoveryNotices()
    {
        if (_session.Plugins is not { } plugins) return;
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource != null) return;
            _pluginRecoverySource = plugins;
            plugins.ProductionRecoveryChanged += QueuePluginRecoveryNotices;
        }
        QueuePluginRecoveryNotices(plugins, plugins.GetProductionWorkerSnapshots()); // Include outcomes that preceded the restore barrier.
    }

    private void StopPluginRecoveryNotices()
    {
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource is { } plugins) plugins.ProductionRecoveryChanged -= QueuePluginRecoveryNotices;
            _pluginRecoverySource = null;
            _pluginRecoveryPosted = false;
            _pendingPluginRecovery.Clear();
        }
        _seenPluginRecovery.Clear();
    }

    private void QueuePluginRecoveryNotices(PluginSession plugins, PluginProductionWorkerSnapshot snapshot) =>
        QueuePluginRecoveryNotices(plugins, [snapshot]);

    private void QueuePluginRecoveryNotices(PluginSession plugins, IEnumerable<PluginProductionWorkerSnapshot> snapshots)
    {
        lock (_pluginRecoveryGate)
        {
            if (_pluginRecoverySource != plugins) return;
            foreach (var snapshot in snapshots) _pendingPluginRecovery[snapshot.PluginId] = snapshot;
            if (_pluginRecoveryPosted) return;
            _pluginRecoveryPosted = true;
        }
        // Coalesce notifications already pending on the dispatcher, with no periodic wakeup. The snapshots were
        // captured by the transition event, so a worker exiting before this callback cannot erase its success.
        Dispatcher.UIThread.Post(() =>
        {
            Dictionary<string, PluginProductionWorkerSnapshot> pending;
            lock (_pluginRecoveryGate)
            {
                if (_pluginRecoverySource != plugins) return;
                pending = _pendingPluginRecovery;
                _pendingPluginRecovery = new(StringComparer.Ordinal);
                _pluginRecoveryPosted = false;
            }
            ShowPluginRecoveryNotices(pending.Values);
        }, DispatcherPriority.Background);
    }

    private void ShowPluginRecoveryNotices(IEnumerable<PluginProductionWorkerSnapshot> snapshots)
    {
        if (_isClosing) return;
        List<string> restarted = [], blocked = [];
        foreach (var item in snapshots)
        {
            var before = _seenPluginRecovery.GetValueOrDefault(item.PluginId);
            if (before.Registration != item.RegistrationId) before = default;
            bool needsIntervention = item.Worker.State == "intervention-required";
            _seenPluginRecovery[item.PluginId] = (item.RegistrationId, item.Worker.RecoveryCount, needsIntervention);
            string name = item.Name ?? item.PluginId;
            if (needsIntervention && !before.Blocked) blocked.Add(name);
            else if (!needsIntervention && item.Worker.RecoveryCount > before.Restarts) restarted.Add(name);
        }
        List<string> lines = [];
        if (blocked.Count > 0) lines.Add(Texts.T("plugins.worker.pausedNotice", string.Join(", ", blocked.Distinct())));
        if (restarted.Count > 0) lines.Add(Texts.T("plugins.worker.restartedNotice", string.Join(", ", restarted.Distinct())));
        if (lines.Count > 0)
            ShowNotification(Texts.T("notification.session"), string.Join("\n", lines),
                blocked.Count > 0 ? NotificationType.Warning : NotificationType.Information, operation: "plugins.worker.recovery");
    }
}
