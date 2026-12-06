using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Contracts;

namespace MeowChan.Desktop;

internal sealed partial class PluginSession
{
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
            return _clients.Where(item => _active.TryGetValue(item.Key, out var activation) &&
                    activation.Enabled && activation.Active != null)
                .Select(item => new PluginProductionWorkerSnapshot(item.Key, item.Value.Snapshot)
                {
                    Name = _active[item.Key].Active!.Description.Name
                })
                .Where(item => _active[item.PluginId].Active is { } release &&
                    item.Worker.Identity.ExecutionRevision == release.ExecutionRevision &&
                    item.Worker.Identity.ConfigurationRevision == release.Configuration.Revision)
                .ToArray();
        }
    }

    internal Task RetryProductionWorkerAsync(string pluginId)
    {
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
