namespace MeowChan;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

public sealed partial class Registry
{
    private IThread? LiveStorageThread(Resource? resource)
    {
        lock (_state)
            return resource != null && _watches.TryGetValue(resource.Key, out Watch? watch) && watch.Ready && !watch.Stopping
                ? watch.Thread : null;
    }

    internal async Task<StorageConfirmationResult> ConfirmStorageAsync(DownloadRootBinding root,
        IReadOnlyDictionary<string, long> generations, Action persistRoot, ProfileAdmissionToken admission)
    {
        ValidateRegistryAdmission(admission);
        CancellationToken token = _queue.StoppingToken;
        using var routing = await _chanMediaAdmission.EnterAsync(token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if (_workStore == null || !ProfileSnapshot.PathComparer.Equals(root.Path, _outputDirectory)
                || ProfileSnapshot.FindLinkedEntry(root.Path) != null || DownloadRootBinding.Capture(root.Path) != root)
                throw new DriveNotFoundException("The selected download root is no longer available.");
            persistRoot();
            _confirmedDownloadRoot = root;
            var result = new StorageConfirmationResult();
            _queue.LatestStorageConfirmation = result;
            var access = WorkStateAccess.For(_workStore);
            foreach (var (url, generation) in generations)
            {
                token.ThrowIfCancellationRequested();
                if (access.FindResource(url) is not { IsThread: true } owner || owner.Generation != generation
                    || owner.Intent == WorkIntent.Suppressed) continue;
                Resolve(url, out Resource? resource);
                if (resource != null && ArchiveCleanupWait(resource, owner.OutputRoot) != null) continue;
                IThread? live = LiveStorageThread(resource);
                var rows = _workStore.LoadMedia(url, generation).Where(row =>
                    owner.Intent == WorkIntent.Repairing ? row.NeedsStorageCheck : row.IsStorageConfirmationCandidate).ToArray();
                bool scheduled = _queue.RestoreLegacyTargets(owner, live ?? resource?.Thread, rows, root, _outputDirectory,
                    admission, token, result);
                if (!scheduled || resource?.Thread == null) continue;
                if (owner.Intent == WorkIntent.Completed)
                {
                    owner = CommitWorkState(owner with { Intent = WorkIntent.Repairing }, admission)
                        ?? throw new InvalidOperationException("The selected repair generation changed.");
                    if (live != null) _queue.UpdateWorkOwner(live, owner);
                }
                if (live == null || owner.Intent == WorkIntent.Repairing)
                    _workResources[resource.Key] = owner.RuntimeCopy();
                if (live == null)
                    await AdmitAsync(resource, owner.OutputRoot, persist: false, admission: admission).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            try { RefreshWorkCache(); SignalChanged(); }
            finally { _gate.Release(); }
        }
    }
}
