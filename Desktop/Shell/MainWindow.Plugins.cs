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
        QueuePluginRecoveryNotices(plugins); // Include outcomes that preceded the restore barrier.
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
        // Coalesce notifications already pending on the dispatcher, with no periodic wakeup.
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
        var (current, restarted, blocked) = SamplePluginRecovery(plugins.GetProductionWorkerSnapshots(), _seenPluginRecovery);
        _seenPluginRecovery = current;
        List<string> lines = [];
        if (blocked.Count > 0) lines.Add(Texts.T("plugins.worker.pausedNotice", string.Join(", ", blocked.Distinct())));
        if (restarted.Count > 0) lines.Add(Texts.T("plugins.worker.restartedNotice", string.Join(", ", restarted.Distinct())));
        if (lines.Count > 0)
            ShowNotification(Texts.T("notification.session"), string.Join("\n", lines),
                blocked.Count > 0 ? NotificationType.Warning : NotificationType.Information, operation: "plugins.worker.recovery");
    }

    internal static (Dictionary<string, (long Registration, long Restarts, bool Blocked)> Seen, List<string> Restarted, List<string> Blocked)
        SamplePluginRecovery(IEnumerable<PluginProductionWorkerSnapshot> snapshots,
            IReadOnlyDictionary<string, (long Registration, long Restarts, bool Blocked)> seen)
    {
        Dictionary<string, (long Registration, long Restarts, bool Blocked)> current = new(StringComparer.Ordinal);
        List<string> restarted = [], blocked = [];
        foreach (var item in snapshots)
        {
            var before = seen.GetValueOrDefault(item.PluginId);
            if (before.Registration != item.RegistrationId) before = default;
            bool needsIntervention = item.Worker.State == "intervention-required";
            bool showRestart = !needsIntervention && item.Worker.ProcessId != null && item.Worker.State != "unavailable"
                && item.Worker.RecoveryCount > before.Restarts;
            string name = item.Name ?? item.PluginId;
            if (needsIntervention && !before.Blocked) blocked.Add(name);
            if (showRestart) restarted.Add(name);
            // A temporarily unobservable restart is still pending, not already shown.
            // Intervention supersedes older successful restarts, even if its warning was already shown.
            current[item.PluginId] = (item.RegistrationId, needsIntervention || showRestart ? item.Worker.RecoveryCount : before.Restarts, needsIntervention);
        }
        return (current, restarted, blocked);
    }
}
