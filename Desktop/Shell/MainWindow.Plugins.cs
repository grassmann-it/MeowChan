using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Plugins;

namespace MeowChan;

public partial class MainWindow
{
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
        _sourcesPage.GetSourceSiteEnabled = _session.GetSourceSiteEnabled;
        _sourcesPage.SetSourceSiteEnabled = _session.SetSourceSiteEnabledAsync;
        AttachPluginServices();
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
            Marketplace = plugins.Marketplace,
            LocalTaggerModels = plugins.LocalTaggerModels,
            GetWorkerSnapshots = plugins.Runtime.GetSnapshots,
            GetProductionWorkerSnapshots = plugins.GetProductionWorkerSnapshots,
            HasSdkMismatch = plugins.SdkMismatches.Has,
            SetPluginEnabledAsync = plugins.SetPluginEnabledAsync,
            GetRuleScopes = () => _session.MediaRules.Rules.Select(rule => rule.Scope).ToArray()
        };
        _pluginsPage.Attach(services);
        _rulesPage?.AttachPluginServices(services);
    }
}
