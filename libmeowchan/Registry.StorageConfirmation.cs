namespace MeowChan;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

public sealed partial class Registry
{
    internal Action? BeforeStorageTeardownWait { get; set; }

    private IThread? LiveStorageThread(Resource? resource, out Task? stopping)
    {
        lock (_state)
        {
            Watch? watch = resource == null ? null : _watches.GetValueOrDefault(resource.Key);
            stopping = watch?.StopAttempt?.Task;
            return watch is { Ready: true, Stopping: false } ? watch.Thread : null;
        }
    }

    internal async Task BindStorageRootAsync(DownloadRootBinding root, Action persistRoot,
        ProfileAdmissionToken admission, CancellationToken token)
    {
        ValidateRegistryAdmission(admission);
        using var routing = await _chanMediaAdmission.EnterAsync(token).ConfigureAwait(false);
        using var gate = await _gate.EnterAsync(token).ConfigureAwait(false);
        RequireStorageRoot(root);
        token.ThrowIfCancellationRequested();
        persistRoot();
        _confirmedDownloadRoot = root;
    }

    private void RequireStorageRoot(DownloadRootBinding root)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_workStore == null || !ProfileSnapshot.PathComparer.Equals(root.Path, _outputDirectory)
            || ProfileSnapshot.FindLinkedEntry(root.Path) != null || DownloadRootBinding.Capture(root.Path) != root)
            throw new DriveNotFoundException("The selected download root is no longer available.");
    }

    internal async Task<StorageConfirmationResult> ConfirmStorageAsync(DownloadRootBinding root,
        IReadOnlyDictionary<string, long> generations, IProgress<(int Done, int Total)>? progress, CancellationToken token)
    {
        var result = new StorageConfirmationResult();
        var access = WorkStateAccess.For(_workStore!);
        var selected = new List<MediaWork[]>();
        int total = 0, done = 0;
        IReadOnlyList<ThreadWorkSnapshot> snapshots;
        using (await _gate.EnterAsync(token).ConfigureAwait(false))
        {
            RefreshWorkCache();
            snapshots = GetWorkSnapshots();
        }
        foreach (var snapshot in snapshots)
        {
            token.ThrowIfCancellationRequested();
            if (snapshot.Intent == WorkIntent.Suppressed || !generations.TryGetValue(snapshot.Url, out var generation)) continue;
            var rows = snapshot.Media.Where(row => row.Generation == generation && (snapshot.Intent == WorkIntent.Repairing
                ? row.NeedsStorageCheck : row.IsStorageConfirmationCandidate)).ToArray();
            selected.Add(rows);
            total += rows.Length;
        }
        progress?.Report((0, total));
        var updates = System.Diagnostics.Stopwatch.StartNew();
        _queue.LatestStorageConfirmation = result;
        var keys = selected.SelectMany(rows => rows).Select(MediaWorkKey.Of).ToHashSet();
        await _queue.ReserveStorageSelectionAsync(keys, token).ConfigureAwait(false);
        try
        {
            foreach (MediaWork[] rows in selected)
            {
                var manifest = new Storage.MediaStore.LegacyTargetManifest();
                foreach (MediaWork[] batch in rows.Chunk(DownloadQueue.StorageCommitBatchSize))
                {
                    token.ThrowIfCancellationRequested();
                    var inspected = new List<(MediaWork Old, DownloadQueue.StorageInspection Check)>(batch.Length);
                    foreach (var row in batch)
                    {
                        token.ThrowIfCancellationRequested();
                        var current = access.FindMedia(MediaWorkKey.Of(row));
                        if (WorkStateComparison.Equal(row, current))
                            inspected.Add((row, await _queue.MeasureStorageTargetAsync(row, root, root.Path, token, manifest,
                                explicitCheck: true).ConfigureAwait(false)));
                        else result.Unresolved++;
                        done++;
                        if (done == total || updates.ElapsedMilliseconds >= 200)
                        {
                            progress?.Report((done, total));
                            updates.Restart();
                        }
                    }
                    if (inspected.Count == 0) continue;
                    await PublishStorageBatchAsync(root, access, batch, inspected, keys, result, token).ConfigureAwait(false);
                }
            }
            return result;
        }
        finally { _queue.ReleaseStorageSelection(keys); }
    }

    private async Task PublishStorageBatchAsync(DownloadRootBinding root, WorkStateAccess access, MediaWork[] batch,
        List<(MediaWork Old, DownloadQueue.StorageInspection Check)> inspected, HashSet<MediaWorkKey> keys,
        StorageConfirmationResult result, CancellationToken token)
    {
        Task? stopping = null;
        while (true)
        {
            // Monitor callbacks may need either gate. A failed stop still owns the key:
            // propagate its error without touching the batch; otherwise revalidate from the top.
            if (stopping != null)
            {
                BeforeStorageTeardownWait?.Invoke();
                await stopping.WaitAsync(token).ConfigureAwait(false);
            }
            ProfileAdmissionToken? admission = null;
            try
            {
                // Hashes finished and closed their handles. Revalidate routing, generation, cleanup,
                // job ownership, exact old rows and file identity at publication.
                using var routing = await _chanMediaAdmission.EnterAsync(token).ConfigureAwait(false);
                using var gate = await _gate.EnterAsync(token).ConfigureAwait(false);
                RequireStorageRoot(root);
                if (_confirmedDownloadRoot != root) throw new DriveNotFoundException("The confirmed root changed.");
                var first = batch[0];
                if (access.FindOwnerSummary(first.ResourceUrl) is not { } summary || summary.Generation != first.Generation
                    || summary.Intent == WorkIntent.Suppressed)
                {
                    result.Unresolved += inspected.Count;
                    return;
                }
                Resolve(summary.Url, out Resource? resource);
                // A completed owner can contain a large final thread snapshot. Ordinary confirmation
                // batches need only its scalar summary.
                if (resource != null && _queue.HasArchiveCleanupReservations
                    && ArchiveCleanupWait(resource, access.FindResource(summary.Url)?.OutputRoot ?? root.Path) != null)
                {
                    result.Unresolved += inspected.Count;
                    return;
                }
                // A stopping watch isn't live, but still owns the key. Don't publish media work
                // before we know a replacement can use it.
                IThread? live = LiveStorageThread(resource, out stopping);
                if (stopping != null) continue;

                token.ThrowIfCancellationRequested();
                admission = EnterRegistryWriter();
                bool scheduled = _queue.CommitConfirmedTargets(live ?? resource?.Thread, root, inspected, admission, token, result);
                if (scheduled && resource?.Thread != null)
                {
                    var owner = access.FindResource(summary.Url);
                    if (owner == null || owner.Generation != summary.Generation || owner.Intent == WorkIntent.Suppressed)
                        throw new InvalidOperationException("The selected repair generation changed.");
                    if (owner.Intent == WorkIntent.Completed)
                    {
                        owner = CommitWorkState(owner with { Intent = WorkIntent.Repairing }, admission)
                            ?? throw new InvalidOperationException("The selected repair generation changed.");
                        if (live != null) _queue.UpdateWorkOwner(live, owner);
                    }
                    if (live == null || owner.Intent == WorkIntent.Repairing) _workResources[resource.Key] = owner.RuntimeCopy();
                    if (live == null) await AdmitAsync(resource, owner.OutputRoot, persist: false, admission: admission).ConfigureAwait(false);
                }
                var publishedBatch = batch.Select(MediaWorkKey.Of).ToHashSet();
                _queue.ReleaseStorageSelection(publishedBatch);
                keys.ExceptWith(publishedBatch);
                RefreshWorkCache();
                SignalChanged();
                return;
            }
            catch (WatchSetupFailure failure)
            {
                ExceptionDispatchInfo.Throw(await DrainFailedWatchSetupAsync(failure).ConfigureAwait(false));
                throw;
            }
            finally { admission?.Dispose(); }
        }
    }
}
