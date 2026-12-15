using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop;

/// <summary>
/// Thrown when a mutating plugin or source command runs before startup has verified the live
/// plugin inventory (<c>PluginsReady</c>). Leaves <c>state.json</c> and its revision untouched.
/// </summary>
internal sealed class PluginInventoryNotReadyException : InvalidOperationException
{
    internal const string DefaultReasonKey = "plugins.early.waitLiveInventory";

    internal string Operation { get; }
    internal string ReasonKey => DefaultReasonKey;

    internal PluginInventoryNotReadyException(string operation)
        : base($"{RulesPluginsEarlyCatalog.T(DefaultReasonKey)} ({operation})")
    {
        Operation = operation;
    }
}

internal sealed partial class PluginSession
{
    private bool _liveInventoryReady;
    private long? _startupCommittedRevision;
    private PluginProfileSnapshot? _cachedProfileSnapshot;

    /// <summary>True once <see cref="StartAsync"/> has committed bundled startup, retired superseded entries, and registered adapters.</summary>
    internal bool IsLiveInventoryReady
    {
        get
        {
            lock (_state) return _liveInventoryReady && !_disposed;
        }
    }

    /// <summary>Profile revision committed by startup, once <see cref="IsLiveInventoryReady"/> is true.</summary>
    internal long? StartupCommittedRevision
    {
        get
        {
            lock (_state) return _liveInventoryReady && !_disposed ? _startupCommittedRevision : null;
        }
    }

    /// <summary>Last observed profile snapshot (read-only cache cleared on lifecycle/grant changes).</summary>
    internal PluginProfileSnapshot? CachedProfileSnapshot => Volatile.Read(ref _cachedProfileSnapshot);

    /// <summary>Raised when <see cref="IsLiveInventoryReady"/> transitions to true.</summary>
    internal event Action<PluginSession>? LiveInventoryReadyChanged;

    /// <summary>Fenced profile store for management/UI/marketplace paths; rejects all writes before <see cref="IsLiveInventoryReady"/>.</summary>
    internal IPluginProfileStore ManagementProfileStore { get; }

    /// <summary>Fenced compilation service for management/UI paths; rejects builds and cache cleanup before <see cref="IsLiveInventoryReady"/>.</summary>
    internal IPluginCompilationService ManagementCompilationService { get; }

    internal void EnsureLiveInventoryReady(string operation)
    {
        lock (_state)
        {
            if (_liveInventoryReady && !_disposed) return;
        }
        throw new PluginInventoryNotReadyException(operation);
    }

    internal string? TryGetLiveInventoryBlockReasonKey() =>
        IsLiveInventoryReady ? null : PluginInventoryNotReadyException.DefaultReasonKey;

    private void MarkLiveInventoryReady(PluginProfileSnapshot activated)
    {
        bool becameReady = false;
        lock (_state)
        {
            if (_disposed) return;
            if (!_liveInventoryReady)
            {
                _liveInventoryReady = true;
                _startupCommittedRevision = activated.Revision;
                becameReady = true;
            }
            Volatile.Write(ref _cachedProfileSnapshot, activated);
        }
        if (becameReady)
            LiveInventoryReadyChanged?.Invoke(this);
    }

    internal void UpdateCachedProfileSnapshot(PluginProfileSnapshot snapshot)
    {
        lock (_state)
        {
            if (_disposed) return;
            PluginProfileSnapshot? current = Volatile.Read(ref _cachedProfileSnapshot);
            if (current is null || snapshot.Revision >= current.Revision)
                Volatile.Write(ref _cachedProfileSnapshot, snapshot);
        }
    }

    private void InvalidateCachedProfileSnapshot() => Volatile.Write(ref _cachedProfileSnapshot, null);

    /// <summary>Management/UI describe entry point gated behind the live-inventory fence.</summary>
    internal async Task<PluginDescription> DescribeForManagementAsync(PluginArtifact artifact, CancellationToken cancellationToken = default)
    {
        EnsureLiveInventoryReady("plugins.describe");
        return await Runtime.DescribeAsync(_launch, artifact, cancellationToken).ConfigureAwait(false);
    }

    internal Task<PluginBuildResult> BuildPluginSourceAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources = null,
        CancellationToken cancellationToken = default) =>
        ManagementCompilationService.BuildAsync(sourcePath, resources, cancellationToken);

    internal async Task<PluginFileImportResult> ImportPluginFileAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        EnsureLiveInventoryReady("plugins.import");
        return await PluginFileImport.ImportAsync(sourcePath, PluginDirectory, cancellationToken).ConfigureAwait(false);
    }

    internal Task<PluginProfileSnapshot> ObserveCandidateAsync(PluginCandidateObservation candidate, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ObserveCandidateAsync(candidate, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> SelectCandidateAsync(string pluginId, string candidateId, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.SelectCandidateAsync(pluginId, candidateId, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> SaveConfigurationAsync(string pluginId, string candidateId, PluginConfiguration configuration,
        long expectedRevision, CancellationToken cancellationToken = default) =>
        ManagementProfileStore.SaveConfigurationAsync(pluginId, candidateId, configuration, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> SelectRollbackAsync(string pluginId, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.SelectRollbackAsync(pluginId, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> SetGrantAsync(string pluginId, string filterKey, PluginGrantScope scope,
        FilterDataAccess access, long expectedRevision, CancellationToken cancellationToken = default) =>
        ManagementProfileStore.SetGrantAsync(pluginId, filterKey, scope, access, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ConfirmBundledRepairAsync(BundledCandidateRepair repair, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ConfirmBundledRepairAsync(repair, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ReauthorizeBundledRepairAsync(BundledCandidateRepair repair, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ReauthorizeBundledRepairAsync(repair, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ConfirmBundledChangeAsync(BundledCandidateRepair repair, PluginConfiguration configuration,
        bool acknowledgeChanges, bool authorizePermissions, long expectedRevision, CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ConfirmBundledChangeAsync(repair, configuration, acknowledgeChanges, authorizePermissions, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ConfirmBundledReselectionAsync(BundledCandidateReselection selection, long expectedRevision,
        CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ConfirmBundledReselectionAsync(selection, expectedRevision, cancellationToken);

    internal Task<PluginProfileSnapshot> ExplicitlyApproveSdkTransitionAsync(string pluginId, string executionRevision,
        long expectedRevision, CancellationToken cancellationToken = default) =>
        ManagementProfileStore.ExplicitlyApproveSdkTransitionAsync(pluginId, executionRevision, expectedRevision, cancellationToken);

    /// <summary>
    /// Decorator over <see cref="PluginProfileStore"/> that allows read-only inspection while blocking
    /// every mutating write until <see cref="PluginSession.IsLiveInventoryReady"/> becomes true.
    /// </summary>
    internal sealed class FencedPluginProfileStore : IPluginProfileStore
    {
        private readonly PluginSession _session;
        private readonly PluginProfileStore _inner;

        internal FencedPluginProfileStore(PluginSession session, PluginProfileStore inner)
        {
            _session = session;
            _inner = inner;
        }

        internal string StorePath => _inner.StorePath;
        internal bool IsLiveInventoryReady => _session.IsLiveInventoryReady;
        internal PluginProfileSnapshot? CachedSnapshot => _session.CachedProfileSnapshot;

        public event Action<PluginLifecycleChange>? LifecycleChanged
        {
            add => _inner.LifecycleChanged += value;
            remove => _inner.LifecycleChanged -= value;
        }

        public event Action<PluginGrantChange>? GrantChanged
        {
            add => _inner.GrantChanged += value;
            remove => _inner.GrantChanged -= value;
        }

        public async Task<PluginProfileSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        {
            PluginProfileSnapshot snapshot = await _inner.ReadAsync(cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public Task<BundledCandidateRepairPreview> PreviewBundledRepairsAsync(CancellationToken cancellationToken = default) =>
            _inner.PreviewBundledRepairsAsync(cancellationToken);

        public Task<BundledCandidateReselectionPreview> PreviewBundledReselectionsAsync(CancellationToken cancellationToken = default) =>
            _inner.PreviewBundledReselectionsAsync(cancellationToken);

        public async Task<PluginProfileSnapshot> ObserveCandidateAsync(PluginCandidateObservation candidate, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.observeCandidate");
            PluginProfileSnapshot snapshot = await _inner.ObserveCandidateAsync(candidate, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ApplyStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.applyStartup");
            PluginProfileSnapshot snapshot = await _inner.ApplyStartupAsync(candidates, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ApplyBundledStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates,
            IReadOnlyList<DeliveredCandidateProvenance> delivered, IReadOnlyList<string> restrictedSourceIds,
            long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.applyBundledStartup");
            PluginProfileSnapshot snapshot = await _inner.ApplyBundledStartupAsync(candidates, delivered, restrictedSourceIds, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ConfirmBundledRepairAsync(BundledCandidateRepair repair, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.confirmRepair");
            PluginProfileSnapshot snapshot = await _inner.ConfirmBundledRepairAsync(repair, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ReauthorizeBundledRepairAsync(BundledCandidateRepair repair, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.reauthorizeRepair");
            PluginProfileSnapshot snapshot = await _inner.ReauthorizeBundledRepairAsync(repair, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ConfirmBundledChangeAsync(BundledCandidateRepair repair, PluginConfiguration configuration,
            bool acknowledgeChanges, bool authorizePermissions, long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.confirmChange");
            PluginProfileSnapshot snapshot = await _inner.ConfirmBundledChangeAsync(repair, configuration, acknowledgeChanges, authorizePermissions, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ExplicitlyApproveSdkTransitionAsync(string pluginId, string executionRevision,
            long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.approveSdkTransition");
            PluginProfileSnapshot snapshot = await _inner.ExplicitlyApproveSdkTransitionAsync(pluginId, executionRevision, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ConfirmBundledReselectionAsync(BundledCandidateReselection selection, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.confirmReselection");
            PluginProfileSnapshot snapshot = await _inner.ConfirmBundledReselectionAsync(selection, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> SelectCandidateAsync(string pluginId, string candidateId, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.selectCandidate");
            PluginProfileSnapshot snapshot = await _inner.SelectCandidateAsync(pluginId, candidateId, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> SaveConfigurationAsync(string pluginId, string candidateId, PluginConfiguration configuration,
            long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.saveConfiguration");
            PluginProfileSnapshot snapshot = await _inner.SaveConfigurationAsync(pluginId, candidateId, configuration, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> SelectRollbackAsync(string pluginId, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.selectRollback");
            PluginProfileSnapshot snapshot = await _inner.SelectRollbackAsync(pluginId, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> SetEnabledAsync(string pluginId, bool enabled, long expectedRevision,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.setEnabled");
            PluginProfileSnapshot snapshot = await _inner.SetEnabledAsync(pluginId, enabled, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> SetGrantAsync(string pluginId, string filterKey, PluginGrantScope scope,
            FilterDataAccess access, long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.setGrant");
            PluginProfileSnapshot snapshot = await _inner.SetGrantAsync(pluginId, filterKey, scope, access, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }

        public async Task<PluginProfileSnapshot> ReportActivationFailureAsync(string pluginId, string executionRevision, string problem,
            long expectedRevision, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.reportActivationFailure");
            PluginProfileSnapshot snapshot = await _inner.ReportActivationFailureAsync(pluginId, executionRevision, problem, expectedRevision, cancellationToken).ConfigureAwait(false);
            _session.UpdateCachedProfileSnapshot(snapshot);
            return snapshot;
        }
    }

    /// <summary>
    /// Decorator over <see cref="IPluginCompilationService"/> that rejects management builds and cache cleanup
    /// before <see cref="PluginSession.IsLiveInventoryReady"/> is true.
    /// </summary>
    internal sealed class FencedPluginCompilationService : IPluginCompilationService
    {
        private readonly PluginSession _session;
        private readonly IPluginCompilationService _inner;

        internal FencedPluginCompilationService(PluginSession session, IPluginCompilationService inner)
        {
            _session = session;
            _inner = inner;
        }

        public async Task<PluginBuildResult> BuildAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources = null,
            CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.build");
            return await _inner.BuildAsync(sourcePath, resources, cancellationToken).ConfigureAwait(false);
        }

        public Task<PluginArtifact?> FindArtifactAsync(string executionRevision, CancellationToken cancellationToken = default) =>
            _inner.FindArtifactAsync(executionRevision, cancellationToken);

        public async Task<PluginCacheCleanupResult> CleanupAsync(IReadOnlySet<string> retainedExecutionRevisions,
            IReadOnlySet<string> retainedCompilationFingerprints, TimeSpan minimumAge, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.cache.cleanup");
            return await _inner.CleanupAsync(retainedExecutionRevisions, retainedCompilationFingerprints, minimumAge, cancellationToken).ConfigureAwait(false);
        }

        public async Task<PluginCacheCleanupResult> CleanupOnlyAsync(IReadOnlySet<string> executionRevisions,
            IReadOnlySet<string> compilationFingerprints, IReadOnlySet<string> retainedExecutionRevisions,
            IReadOnlySet<string> retainedCompilationFingerprints, CancellationToken cancellationToken = default)
        {
            _session.EnsureLiveInventoryReady("plugins.cache.cleanup");
            return await _inner.CleanupOnlyAsync(executionRevisions, compilationFingerprints, retainedExecutionRevisions,
                retainedCompilationFingerprints, cancellationToken).ConfigureAwait(false);
        }
    }
}
