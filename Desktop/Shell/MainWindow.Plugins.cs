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
        if (_isClosing || _sourcesPage is not { } sources || _pluginsPage is not { } plugins) return;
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
        AttachPluginServices();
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

    private void AttachPluginServices()
    {
        if (_diagnosticsPage != null)
        {
            _diagnosticsPage.GetTargetWaitStates = _session.GetTargetWaitStates;
            _diagnosticsPage.CheckTargetsAsync = () => _session.CheckTargetsAsync();
        }
        if (_session.Plugins is not { } plugins || _pluginsPage == null) return;
        PluginManagementServices services = new(plugins.ProfileStore, plugins.CompilationService, plugins.Inventory,
            plugins.PluginDirectory, plugins.DescribeTestAsync, plugins.StartTestWorkerAsync, PluginProbe.ReadAsync)
        {
            Marketplace = DesktopFeatureFlags.MarketplaceEnabled ? plugins.Marketplace : null,
            LocalTaggerModels = DesktopFeatureFlags.LocalTaggerEnabled ? plugins.LocalTaggerModels : null,
            GetWorkerSnapshots = plugins.Runtime.GetSnapshots,
            GetProductionWorkerSnapshots = plugins.GetProductionWorkerSnapshots,
            HasSdkMismatch = plugins.SdkMismatches.Has,
            SetPluginEnabledAsync = plugins.SetPluginEnabledAsync,
            SetSourceEnabledAsync = _session.SetSourceEnabledAtRevisionAsync,
            GetSourceSiteEnabled = _session.GetSourceSiteEnabled,
            GetRuleScopes = () => _session.MediaRules.Rules.Select(rule => rule.Scope).ToArray()
        };
        _pluginsPage.Attach(services);
        _rulesPage?.AttachPluginServices(services);
    }
}
