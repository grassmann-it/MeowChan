using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.Desktop;

internal sealed partial class PluginSession
{
    internal event Action<PluginSession>? ProductionRecoveryChanged;

    private void OnProductionRecoveryChanged(PluginWorkerClient worker)
    {
        string pluginId = worker.Description.PluginId;
        lock (_state)
        {
            if (_disposed || !_clients.TryGetValue(pluginId, out var registered) || !ReferenceEquals(registered, worker)
                || !TryGetCurrentWorkerRelease(pluginId, worker.Identity, out _)) return;
        }
        ProductionRecoveryChanged?.Invoke(this);
    }

    internal IReadOnlyList<(string PluginId, string Name, PluginWorkerRecoveryOutcome Outcome)> GetProductionRecoveryOutcomes()
    {
        lock (_state)
        {
            if (_disposed) return [];
            List<(string, string, PluginWorkerRecoveryOutcome)> outcomes = [];
            foreach (var (pluginId, client) in _clients)
            {
                if (client is PluginWorkerClient worker && TryGetCurrentWorkerRelease(pluginId, worker.Identity, out var release))
                    outcomes.Add((pluginId, release.Description.Name, worker.RecoveryOutcome));
            }
            return outcomes;
        }
    }

    // Called with _state held. A matching build alone is insufficient if the activation or configuration changed.
    private bool TryGetCurrentWorkerRelease(string pluginId, PluginWorkerIdentity identity,
        [NotNullWhen(true)] out PluginReleaseSnapshot? release)
    {
        release = _active.TryGetValue(pluginId, out var activation) && activation.Enabled ? activation.Active : null;
        return release != null && identity.ExecutionRevision == release.ExecutionRevision
            && identity.ConfigurationRevision == release.Configuration.Revision;
    }

    /// <summary>
    /// Observes only clients owned by this production session. Manager snapshots also contain
    /// isolated tests, so matching one of those by build alone cannot establish production state.
    /// No worker is started; a lazy or not-yet-registered client simply has no observation.
    /// </summary>
    internal IReadOnlyList<PluginProductionWorkerSnapshot> GetProductionWorkerSnapshots()
    {
        lock (_state)
        {
            if (_disposed) return Array.Empty<PluginProductionWorkerSnapshot>();
            List<PluginProductionWorkerSnapshot> snapshots = [];
            foreach (var (pluginId, client) in _clients)
            {
                PluginWorkerSnapshot snapshot = client.Snapshot;
                if (TryGetCurrentWorkerRelease(pluginId, snapshot.Identity, out var release))
                    snapshots.Add(new(pluginId, snapshot) { Name = release.Description.Name });
            }
            return snapshots;
        }
    }

    internal Task RetryProductionWorkerAsync(string pluginId)
    {
        EnsureLiveInventoryReady("plugins.retryWorker");
        IPluginWorkerClient? client;
        CancellationToken token;
        lock (_state)
        {
            if (_disposed || !_active.TryGetValue(pluginId, out var activation) || !activation.Enabled
                || !_clients.TryGetValue(pluginId, out client) || client.Snapshot.State != "intervention-required")
                return Task.CompletedTask;
            token = _lifetime.Token;
        }
        // Even an asynchronous retry can perform process startup and disk I/O before its first yield.
        return Task.Run(() => client.RetryAsync(token), token);
    }
}
