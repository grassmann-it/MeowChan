using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Plugins;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.Desktop;

// The plugin-runtime half of the Danbooru composition. A post-search source is never a chan board adapter
// (see StartCoreAsync); instead its plugin's worker is started with booru host services, and the same
// services instance is handed to the desktop composition so the host-side search service and the worker
// share one job registry and one bounded metadata transport.
internal sealed partial class PluginSession
{
    private readonly Dictionary<string, BooruHostServices> _booruServices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BooruProviderBinding> _booruSources = new(StringComparer.Ordinal);
    private BooruPreviewBodies? _booruPreviewBodies;
    private readonly Dictionary<string, (long Revision, TaskCompletionSource Ended)> _booruSiteGenerations = new(StringComparer.Ordinal);
    private BooruProviderBinding? _booru;
    private BooruAccountBinding? _booruAccounts;
    private Func<Task>? _redactSavedTabAccountsAsync;
    private readonly Dictionary<string, BooruAccountManagement> _booruAccountEntries = new(StringComparer.Ordinal);

    internal BooruAccountBinding? LocalBooruAccounts => _booruAccounts;
    internal DanbooruUserAgentPreference DanbooruUserAgent { get; }
    internal long BooruCachedPreviewBytes
    {
        get
        {
            BooruPreviewBodies? bodies;
            lock (_state) bodies = _booruPreviewBodies;
            return bodies?.Bytes ?? 0;
        }
    }

    internal void ConfigureBooruAccounts(ProfileLease lease, Func<IBooruSecretStore>? secretStoreFactory = null)
    {
        _booruAccounts = new BooruAccountBinding(lease, secretStoreFactory?.Invoke() ?? NativeBooruSecretStore.Create());
        _redactSavedTabAccountsAsync = () => RedactSavedTabAccountsAsync(lease);
        _booruAccounts.SelectionChanged += OnBooruAccessChanged;
    }

    // Account changes are rare; every composed source drops previews of the old access (P-081/P-082).
    private void OnBooruAccessChanged()
    {
        BooruProviderBinding[] bindings;
        lock (_state) bindings = [.. _booruSources.Values];
        foreach (BooruProviderBinding binding in bindings) binding.RaiseAccessChanged();
    }

    private Task RedactSavedTabAccountsAsync(ProfileLease lease) => Task.Run(() =>
    {
        // Also process tabs on disk if no Booru page has been opened. A queued page save uses the
        // same evidence requirement, so it cannot put the old rows back after revocation.
        try { _ = CreateBooruSearchTabStore(lease).Read(migrateLegacy: false); }
        catch (Exception error) when (BooruSearchTabStore.IsStoreError(error))
        {
            _logger.Warning("Could not redact unverified local Booru search tabs after an account change");
        }
    });

    internal BooruSearchTabStore CreateBooruSearchTabStore(ProfileLease lease, BooruCatalogStore? sessionCatalog = null)
    {
        IReadOnlyDictionary<string, BooruProviderBinding> sources = BooruSources;
        return new(lease, _logger, target =>
        {
            if (!sources.TryGetValue(target.Source, out BooruProviderBinding? binding)) return true;
            BooruAccountOperations operation = target.PostId is null ? BooruAccountOperations.Search : BooruAccountOperations.ReadPost;
            return binding.Source.Account is { Access: BooruAccountAccess.Optional or BooruAccountAccess.Required } account
                && account.Operations.HasFlag(operation);
        }, sessionCatalog);
    }

    /// <summary>The Danbooru binding, when an active plugin declares the Danbooru post-search source; otherwise null.</summary>
    internal BooruProviderBinding? Booru { get { lock (_state) return _booru; } }

    /// <summary>
    /// Every composed post-search source by source id (Danbooru included). Each plugin's sources share one booru host
    /// services instance: one job registry and one bounded metadata transport with source or family pacing and cooldown. The
    /// sources with the workbench's search and cursor contract can also be composed by the desktop session.
    /// </summary>
    internal IReadOnlyDictionary<string, BooruProviderBinding> BooruSources
    {
        get { lock (_state) return new Dictionary<string, BooruProviderBinding>(_booruSources, StringComparer.Ordinal); }
    }

    // Called from StartCoreAsync for each declared post-search source, in activation order.
    private void RegisterBooruSource(PluginActivationSnapshot activation, PluginDescription description, SourceDescription source,
        IReadOnlyList<(PluginActivationSnapshot Activation, PluginDescription Description)> descriptions, PluginProfileSnapshot activated)
    {
        string[] owners = descriptions.Where(item => item.Description.Sources.Any(value => value.SourceId == source.SourceId))
            .Select(item => item.Activation.PluginId).Distinct(StringComparer.Ordinal).ToArray();
        if (owners.Length > 1 && (!activated.SelectedSourceOwners.TryGetValue(source.SourceId, out string? selected)
            || selected != activation.PluginId)) return;
        string pluginId = activation.PluginId;
        bool danbooru = string.Equals(source.SourceId, DanbooruPostReference.ProviderId, StringComparison.Ordinal);
        BooruHostServices? services;
        lock (_state)
        {
            if (_booruSources.ContainsKey(source.SourceId) || danbooru && _booru != null) return;
            _booruServices.TryGetValue(pluginId, out services);
        }
        if (services is null)
        {
            // One transport per plugin. The e621 family budget follows the session policy, including separate builds.
            BooruHostHttp? booruHttp = new(_transport, _httpPolicy, description.Sources,
                maximumCooldownProvider: () => TimeSpan.FromHours(_config.BooruRetryAfterCooldownHours),
                sourceAdmission: new(_state, sourceId => EnabledBooruSourceGeneration(pluginId, sourceId), _lifetime.Token),
                protectCredentialTransport: !_usesTestTransport,
                danbooruUserIdProvider: pluginId == DanbooruPluginId ? () => DanbooruUserAgent.UserId : null);
            try
            {
                string? executionRevision = activation.Active?.ExecutionRevision;
                services = new(new HostServices(GetPluginHttp(description), _filterStages, pluginId), booruHttp,
                    _booruAccounts, declared => CreateBooruAccountScope(pluginId, executionRevision, declared));
                lock (_state)
                {
                    _services.Add(booruHttp);
                    booruHttp = null;
                    _booruServices[pluginId] = services;
                }
            }
            finally { booruHttp?.Dispose(); }
        }
        BooruProviderBinding binding = new(source, services, _transport, _httpPolicy,
            token => IsBooruSiteOn(pluginId, source.SourceId) ? ResolveBooruWorkerAsync(pluginId, token)
                : Task.FromResult<IPluginWorkerClient?>(null), () => IsBooruPluginEnabled(pluginId), _logger)
        {
            PluginId = pluginId,
            SourceEnabled = () => IsBooruSiteOn(pluginId, source.SourceId),
            SdkMismatchObserved = () => SdkMismatches.Record(pluginId, RunningExecutionRevision(pluginId)),
            PreviewCacheBytes = () => _config.BooruPreviewCacheMiB * 1024L * 1024,
            SharedPreviewBodies = GetBooruPreviewBodies()
        };
        lock (_state)
        {
            _booruSources[source.SourceId] = binding;
            if (_booruAccounts is { } accounts && source.Account is { } descriptor
                && CreateBooruAccountScope(pluginId, activation.Active?.ExecutionRevision, source) is { } scope)
                _booruAccountEntries[source.SourceId] = new(source, descriptor, scope, accounts, services)
                {
                    RedactSavedRowsAsync = _redactSavedTabAccountsAsync
                };
            if (ChanSiteSwitches.HasBooruSwitch(source.SourceId))
                _booruSiteGenerations.Add(source.SourceId, (0, new(TaskCreationOptions.RunContinuationsAsynchronously)));
            if (danbooru) _booru = binding;
        }
    }

    private BooruPreviewBodies GetBooruPreviewBodies()
    {
        lock (_state)
            return _booruPreviewBodies ??= new(() => _config.BooruPreviewCacheMiB * 1048576L);
    }

    internal static BooruAccountScope? CreateBooruAccountScope(string pluginId, string? executionRevision, SourceDescription source) =>
        executionRevision is not null && BooruPostKey.IsToken(pluginId) && BooruPostKey.IsToken(executionRevision)
        && BooruPostKey.IsValidScope(source.SourceId, BooruPostKey.DefaultInstance)
        && source.Account is { Access: BooruAccountAccess.Optional or BooruAccountAccess.Required }
        && BooruEndpointPolicy.Resolve(source) is { } policy && BooruEndpointPolicy.MetadataOrigin(source) is { } origin
        && (source.SourceId switch
        {
            DanbooruPostReference.ProviderId => pluginId == DanbooruPluginId && origin.AbsoluteUri == "https://danbooru.donmai.us/",
            AIBooruSource.Id => pluginId == DanbooruPluginId && origin.AbsoluteUri == AIBooruSource.Origin
                && source.Account.Scheme == BooruAccountScheme.Basic,
            "gelbooru" => pluginId == "meowchan.official.gelbooru02" && origin.AbsoluteUri == "https://gelbooru.com/",
            DerpibooruRules.SourceId => pluginId == DerpibooruRules.PluginId && origin.AbsoluteUri == DerpibooruRules.Origin,
            _ => true
        })
            ? BooruAccountScope.Create(pluginId, executionRevision, source.SourceId, BooruPostKey.DefaultInstance, origin, policy)
            : null;

    internal IReadOnlyList<BooruAccountManagement> GetBooruAccounts()
    {
        lock (_state)
            return _booruAccountEntries.Values.OrderBy(entry => entry.Source.Name, StringComparer.CurrentCulture).ToArray();
    }

    // Read under the same lock that persists site switches and admits a transport start.
    private bool IsBooruSiteOn(string pluginId, string sourceId)
    {
        lock (_state) return SiteSwitches.IsBooruEnabled(sourceId, OptInOwner(pluginId, sourceId));
    }

    // Caller holds _state; scope this choice to the repaired family, not a global source alias.
    private string? OptInOwner(string pluginId, string sourceId) =>
        _active.TryGetValue(pluginId, out var activation) && activation.BundledSourceOptIn == sourceId ? pluginId : null;

    private BooruHostHttp.SourceGeneration? EnabledBooruSourceGeneration(string pluginId, string sourceId)
    {
        if (EnabledBooruRevision(pluginId) is not long pluginRevision
            || !_booruSources.TryGetValue(sourceId, out BooruProviderBinding? binding) || binding.PluginId != pluginId
            || !IsBooruSiteOn(pluginId, sourceId)) return null;
        var site = _booruSiteGenerations.GetValueOrDefault(sourceId);
        return new(pluginRevision, site.Revision, site.Ended?.Task);
    }

    internal bool? BooruSiteEnabled(string pluginId, string sourceId)
    {
        lock (_state)
            return !_disposed && ChanSiteSwitches.HasBooruSwitch(sourceId)
                && _booruSources.TryGetValue(sourceId, out BooruProviderBinding? binding)
                && binding.PluginId == pluginId && binding.SupportsWorkbench ? IsBooruSiteOn(pluginId, sourceId) : null;
    }

    internal bool SetBooruSiteEnabled(string sourceId, bool enabled)
    {
        EnsureLiveInventoryReady("sources.setBooruSiteEnabled");
        string? pluginId;
        lock (_state)
        {
            if (_disposed || !_booruSources.TryGetValue(sourceId, out BooruProviderBinding? binding)
                || !binding.SupportsWorkbench) return false;
            string? optInOwner = binding.PluginId is { } owner ? OptInOwner(owner, sourceId) : null;
            bool wasEnabled = SiteSwitches.IsBooruEnabled(sourceId, optInOwner);
            if (!SiteSwitches.SetBooruEnabled(sourceId, enabled, optInOwner)) return false;
            if (wasEnabled == enabled) return true;
            var previous = _booruSiteGenerations[sourceId];
            _booruSiteGenerations[sourceId] = (checked(previous.Revision + 1), new(TaskCreationOptions.RunContinuationsAsynchronously));
            previous.Ended.SetResult();
            pluginId = binding.PluginId;
        }
        if (pluginId is not null) NotifyBooruLifecycle(pluginId, sourceId);
        return true;
    }

    /// <summary>Session-scope sdk-mismatch observations of running plugin builds (presentation only).</summary>
    internal PluginSdkMismatchLedger SdkMismatches { get; } = new();

    /// <summary>The build this session runs for the plugin (fixed at startup), or null when none runs.</summary>
    internal string? RunningExecutionRevision(string pluginId)
    {
        lock (_state)
            return !_disposed && _active.TryGetValue(pluginId, out PluginActivationSnapshot? activation)
                ? activation.Active?.ExecutionRevision : null;
    }

    private bool TryGetBooruServices(string pluginId, out IPluginHostServices services)
    {
        lock (_state)
        {
            if (_booruServices.TryGetValue(pluginId, out BooruHostServices? booru)) { services = booru; return true; }
        }
        services = null!;
        return false;
    }

    private bool IsBooruPluginEnabled(string pluginId) => EnabledBooruRevision(pluginId).HasValue;

    internal bool IsBooruSourceDisabled(BooruProviderBinding binding)
    {
        lock (_state)
            return !_disposed && binding.PluginId is { } owner && _active.TryGetValue(owner, out var activation)
                && (!activation.Enabled || activation.Active is not null && !IsBooruSiteOn(owner, binding.Source.SourceId));
    }

    /// <summary>Audited presentation maturity for a Booru source; local in-memory lookup only, never starts a worker or network call.</summary>
    internal SourceWordingMaturity GetBooruSourceMaturity(string? pluginId, SourceDescription? source)
    {
        if (source is null) return SourceWordingMaturity.Unclassified;
        lock (_state)
        {
            if (!_disposed && pluginId is not null && _active.TryGetValue(pluginId, out PluginActivationSnapshot? activation)
                && activation.Active is { } release
                && release.Description.Sources.Any(description => ReferenceEquals(description, source))
                && SourceWordingEvidence.DisplayClassifications(release.Description, release.ExecutionRevision)
                    .FirstOrDefault(item => item.SourceId == source.SourceId) is { } classification)
                return classification.Maturity;
        }
        return source.Maturity == SourceMaturity.Experimental
            ? SourceWordingMaturity.Experimental : SourceWordingMaturity.Unclassified;
    }

    private long? EnabledBooruRevision(string pluginId)
    {
        lock (_state)
            return !_disposed && _active.TryGetValue(pluginId, out PluginActivationSnapshot? activation)
                && activation.Enabled && activation.Active != null ? activation.LifecycleRevision : null;
    }

    /// <summary>The running worker, started on demand; null while disabled, stopped or not startable.</summary>
    private async Task<IPluginWorkerClient?> ResolveBooruWorkerAsync(string pluginId, CancellationToken cancellationToken)
    {
        if (!IsBooruPluginEnabled(pluginId)) return null;
        try { return await GetWorkerAsync(pluginId, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is PluginWorkerException or OperationCanceledException or InvalidOperationException
            or IOException or UnauthorizedAccessException or ObjectDisposedException or System.ComponentModel.Win32Exception)
        {
            _logger.Warning(exception, "The booru plugin worker {Plugin} is not available", pluginId);
            return null;
        }
    }

    // Called after OnLifecycleChanged applied the new state, outside _state.
    private void NotifyBooruLifecycle(string pluginId, string? sourceId = null)
    {
        BooruProviderBinding[] bindings;
        lock (_state) bindings = _booruSources.Values.Where(binding => binding.PluginId == pluginId
            && (sourceId is null || binding.Source.SourceId == sourceId)).ToArray();
        foreach (BooruProviderBinding binding in bindings)
            if (CreateBooruAccountScope(pluginId, RunningExecutionRevision(pluginId), binding.Source) is { } scope)
                _booruAccounts?.InvalidateOperations(scope);
        foreach (BooruProviderBinding binding in bindings)
        {
            try { binding.RaiseAvailabilityChanged(); }
            catch (Exception exception) { _logger.Error(exception, "Booru availability observer failed for {Source}", binding.Source.SourceId); }
        }
    }
}
