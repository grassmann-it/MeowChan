namespace MeowChan.Downloader;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal const int StorageCommitBatchSize = 16;
    internal volatile StorageConfirmationResult? LatestStorageConfirmation;

    // Inline callers can inspect file metadata. The background lane opens manifests and originals.
    internal void RestoreLegacyTargets(IThread? thread, IReadOnlyList<MediaWork> media,
        DownloadRootBinding? root, string configuredPath, ProfileAdmissionToken? admission, CancellationToken token)
    {
        List<(MediaWork Old, MediaWork Next)> changes = [];
        var backgroundManifest = new MediaStore.LegacyTargetManifest();
        foreach (MediaWork row in media)
        {
            token.ThrowIfCancellationRequested();
            if (row.Status == MediaWorkStatus.Excluded || row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true) continue;
            if (CanAdoptStorageMetadata(row)
                && row is { Status: MediaWorkStatus.Succeeded, TargetVolume: not null, VerificationReceipt.ProvisionalUntil: not null })
            {
                QueueProvisionalRenewal(thread, row, validateStamp: true);
                continue;
            }
            bool bootstrap = CanBootstrapLinuxReceipt(row);
            if (!row.NeedsStorageCheck && !bootstrap) continue;
            var target = StoredTargetBinding(row, root);
            if (bootstrap && CanInspectBootstrapManifest(row, target))
            {
                QueueLegacyTarget(thread, row, target, configuredPath, backgroundManifest, mode: StorageCheckMode.Bootstrap);
                continue;
            }
            var inspection = CheckStoredTarget(row, target, configuredPath, token);
            if (inspection.NeedsHash && (row.NeedsStorageCheck || row.CommittedAssetId != null
                || row.LocalOriginal != null || row.VerificationReceipt != null || row.LegacyTarget != null))
                QueueLegacyTarget(thread, row, target, configuredPath, backgroundManifest,
                    mode: bootstrap ? StorageCheckMode.Renew : StorageCheckMode.Measure);
            else if (inspection.Next != row)
            {
                changes.Add((row, inspection.Next));
                if (changes.Count == StorageCommitBatchSize)
                {
                    CommitStorageChecks(thread, root, configuredPath, changes, admission, token);
                    changes.Clear();
                }
            }
        }
        if (changes.Count > 0) CommitStorageChecks(thread, root, configuredPath, changes, admission, token);
    }

    private enum StorageCheckMode { Inspect, Bootstrap, Measure, Renew }

    // Repair intent, non-completed work, and measured failures require proof of the bytes, even if a manifest and stamp agree.
    private static bool CanAdoptStorageMetadata(MediaWork row) =>
        (row.Status == MediaWorkStatus.Succeeded || row.CanRecoverLegacyTarget)
        && !row.ManualAttempt && !row.HasFailure && row.HttpStatus == null
        && (row.Status == MediaWorkStatus.Succeeded || row.Attempts == 0)
        && row.LegacyTarget?.Mismatch == null;

    // Expiry or a changed strong stamp always needs bytes.
    private static bool CanBootstrapLinuxReceipt(MediaWork row) => OperatingSystem.IsLinux()
        && row.Status != MediaWorkStatus.Excluded && CanAdoptStorageMetadata(row) && (row.VerificationReceipt == null
            || row.VerificationReceipt is { ProvisionalUntil: null, Stamp.File.ChangeJournal: null, Stamp.File.ChangeSequence: null,
                Stamp.Manifest.ChangeJournal: null, Stamp.Manifest.ChangeSequence: null });

    // A bound completion owns this exact destination even if a later setting selected another root.
    private static DownloadRootBinding? StoredTargetBinding(MediaWork row, DownloadRootBinding? root) =>
        !row.NeedsStorageCheck && row.TargetVolume is { } volume
            ? new DownloadRootBinding(Path.GetDirectoryName(row.DestinationPath)!, volume) : root;

    private static bool CanInspectBootstrapManifest(MediaWork row, DownloadRootBinding? root)
    {
        try
        {
            return root != null && IsUnderRoot(row.DestinationPath, root.Path)
                && MediaStore.LegacyTargetManifest.ExistsIn(Path.GetDirectoryName(row.DestinationPath)!);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    internal readonly record struct StorageInspection(MediaWork Next, bool Missing = false, bool NeedsHash = false);

    // Explicit confirmations and late retries use the same serial measurement lane and byte limiter as restore.
    // A caller may wait here only after releasing routing, journal and session locks.
    private sealed record RequestedStorageRead(MediaWork Row, DownloadRootBinding? Root, string Path,
        MediaStore.LegacyTargetManifest? Manifest, bool Explicit, CancellationToken Token,
        TaskCompletionSource<StorageInspection> Completion);
    private readonly Queue<RequestedStorageRead> _requestedStorageReads = new();
    private TaskCompletionSource _wakeStorageLane = CreateCompletionSource();

    internal Task<StorageInspection> MeasureStorageTargetAsync(MediaWork row, DownloadRootBinding? root,
        string configuredPath, CancellationToken token, MediaStore.LegacyTargetManifest? manifest = null, bool explicitCheck = false)
    {
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<StorageInspection>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            _requestedStorageReads.Enqueue(new(row, root, configuredPath, manifest, explicitCheck, token, completion));
            _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            _wakeStorageLane.TrySetResult();
        }
        return completion.Task.WaitAsync(token);
    }

    private StorageInspection MeasureStorageTarget(MediaWork row, DownloadRootBinding? root, string configuredPath,
        CancellationToken token, MediaStore.LegacyTargetManifest? manifest = null, bool explicitCheck = false,
        StorageCheckMode mode = StorageCheckMode.Measure)
    {
        long startedAt = _timeProvider.GetTimestamp();
        using var measured = MeasureCompletedMediaReads(migration: true);
        try
        {
            var check = CheckStoredTarget(row, root, configuredPath, token, manifest, explicitCheck, mode);
            return mode == StorageCheckMode.Bootstrap && check.NeedsHash
                ? CheckStoredTarget(row, root, configuredPath, token, manifest, explicitCheck, StorageCheckMode.Renew) : check;
        }
        finally
        {
            if (measured.Bytes > 0)
            {
                lock (_stateLock) RecordCompletedMediaVerificationLocked(measured.Bytes, startedAt);
                if (PerformanceWorkCounters.IsSharedActive) PerformanceWorkCounters.Shared.AddLegacyTarget(measured.Bytes);
            }
        }
    }

    internal bool CommitConfirmedTargets(IThread? thread, DownloadRootBinding root,
        List<(MediaWork Old, StorageInspection Check)> inspected, ProfileAdmissionToken? admission, CancellationToken token,
        StorageConfirmationResult bulk)
    {
        List<(MediaWork Old, MediaWork Next)> changes = [];
        foreach (var (row, check) in inspected)
        {
            var next = check.Next;
            if (check.Missing) bulk.TrackMissing(row);
            // Missing invalidates the file evidence, not the digest of the original.
            if (check.Missing && thread != null)
                next = row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Ready, ManualAttempt = true,
                    DueAt = null, LegacyTarget = row.LegacyTarget?.Sha256 is { } sha ? new(null, sha, null) : null,
                    VerificationReceipt = null,
                    LocalOriginal = null, ResumeReceipt = row.TargetVolume == root.Volume ? row.ResumeReceipt : null };
            else if (next.Status != MediaWorkStatus.Succeeded)
            {
                bulk.Unresolved++;
                if (next.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting
                    && IsUnderRoot(next.DestinationPath, root.Path) && File.Exists(next.DestinationPath))
                    next = next with { Status = MediaWorkStatus.NeedsIntervention, ManualAttempt = false, DueAt = null };
            }
            if (next != row || check.Missing && thread != null) changes.Add((row, next));
        }
        return changes.Count > 0 && CommitStorageChecks(thread, root, root.Path, changes, admission, token, bulk);
    }

    // Validate the generation, exact old payload and target again at publication.
    private bool CommitStorageChecks(IThread? thread, DownloadRootBinding? root, string configuredPath,
        List<(MediaWork Old, MediaWork Next)> changes, ProfileAdmissionToken? admission, CancellationToken token,
        StorageConfirmationResult? bulk = null)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        List<MediaWork> committed;
        bool scheduled = false;
        using (access.Enter(changes[0].Old.ResourceUrl))
        {
            // A live worker owns its result. A scheduler or waiter that has not started yet
            // will validate the replaced row again before transferring.
            token.ThrowIfCancellationRequested();
            changes.RemoveAll(change =>
            {
                var row = change.Next;
                JobIdentity? job = thread == null ? null : Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job;
                bool busy;
                lock (_stateLock)
                    busy = job is { } key && _jobs.ContainsKey(key) || _cleanupReservations.Count > 0
                        && _cleanupReservations.Any(reservation => reservation.MatchesPath(row.DestinationPath)
                            || thread != null && reservation.Matches(thread));
                // Files earlier in the batch may have changed while later ones were hashed.
                var target = StoredTargetBinding(change.Old, root);
                if (!busy && CanPublishStorageCheck(row, configuredPath, target)) return false;
                if (bulk != null && row.Status is MediaWorkStatus.Succeeded or MediaWorkStatus.Ready) bulk.Unresolved++;
                return true;
            });
            if (changes.Count == 0) return false;
            if (store is WorkStateStore sqlite && admission != null)
                committed = sqlite.CommitLegacyTargets(changes, admission);
            else
            {
                committed = new();
                foreach (var (old, next) in changes)
                    if (access.TryCommitMedia(next, old, admission)) committed.Add(next);
            }
            if (bulk != null && committed.Count < changes.Count)
            {
                var published = committed.Select(MediaWorkKey.Of).ToHashSet();
                bulk.Unresolved += changes.Count(change => change.Next.Status is (MediaWorkStatus.Succeeded or MediaWorkStatus.Ready)
                    && !published.Contains(MediaWorkKey.Of(change.Old)));
            }
            foreach (MediaWork row in committed)
            {
                if (row.Status == MediaWorkStatus.Succeeded)
                {
                    if (row.VerificationReceipt?.ProvisionalUntil != null) QueueProvisionalRenewal(thread, row);
                    bulk?.RecordAdopted();
                    if (thread != null) RetireAdoptedSchedule(Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job);
                }
                else if (thread != null && row.Status == MediaWorkStatus.NeedsIntervention)
                {
                    var key = Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job;
                    lock (_stateLock) if (_scheduled.Remove(key)) SignalScheduleLocked();
                }
                else if (bulk != null && row is { ManualAttempt: true, Status: MediaWorkStatus.Ready } && thread != null)
                {
                    scheduled = true;
                    bulk.Scheduled++;
                    var item = RestoreItem(thread, row, explicitRetry: true);
                    lock (_stateLock)
                    {
                        if (_workOwners.TryGetValue(thread, out var owner) && owner.Url == row.ResourceUrl
                            && owner.Generation == row.Generation && ItemOwnerCurrentLocked(item, owner))
                        {
                            var key = Prepare(item).Job;
                            _quarantined.Remove(key);
                            _scheduled[key] = new ScheduledWork(item, row);
                            SignalScheduleLocked();
                        }
                    }
                }
            }
        }
        if (thread is BaseThread live)
        {
            foreach (MediaWork row in committed)
                if (row.Status == MediaWorkStatus.Succeeded)
                    live.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath, row.Variant);
        }
        return scheduled;
    }

    internal async Task ReconcileUnobservedTargetsAsync(BaseThread thread, ThreadWorkSnapshot journal,
        IReadOnlyList<DownloadItem> selected, CancellationToken token)
    {
        if (_workStore == null) return;
        var observed = selected.Select(item => (item.MediaIdentifier, item.Variant, item.DestinationPath)).ToHashSet();
        foreach (MediaWork row in journal.Media)
        {
            token.ThrowIfCancellationRequested();
            if (!row.NeedsStorageCheck || observed.Contains((row.MediaIdentifier, row.Variant, row.DestinationPath)) || !File.Exists(row.DestinationPath)) continue;
            var item = RestoreItem(thread, row);
            if (!await WaitForProducerAsync(token, thread).ConfigureAwait(false)) return;
            using var routing = await thread.EnterChanMediaAdmissionAsync(token).ConfigureAwait(false);
            try
            {
                using var transition = await EnterDurableAsync(item, cancellationToken: token).ConfigureAwait(false);
                var key = Prepare(item).Job;
                WorkResource? owner;
                lock (_stateLock)
                    if (!_workOwners.TryGetValue(thread, out owner) || !ItemOwnerCurrentLocked(item, owner)
                        || CleanupWaitLocked(item) != null || _jobs.ContainsKey(key)) continue;
                if (GetQueueProfileError(item, transition.Admission, out _, requireToken: true) == null
                    && WorkStateComparison.Equal(FindMedia(_workStore, owner, item), row))
                    if (ReleaseDeferredLegacyTargetForCheck(row))
                        ReconcileObservedTarget(item, owner, row, key, transition.Admission, token);
            }
            catch (ProducerSuspendedException) { return; }
        }
    }

    private bool ReconcileObservedTarget(DownloadItem item, WorkResource owner, MediaWork row, JobIdentity key,
        ProfileAdmissionToken? admission, CancellationToken token)
    {
        var thread = item.Thread as BaseThread;
        var root = item.ConfirmedChanRoot ?? thread?.ConfirmedChanRoot;
        string path = thread?.MediaOutputRoot ?? owner.OutputRoot;
        var check = CheckStoredTarget(row, root, path, token);
        if (check.NeedsHash)
        {
            // A bound, runnable retry already has a worker which rechecks before transfer.
            if (!row.RequiresTargetConfirmation && row.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting) return false;
            QueueLegacyTarget(item.Thread, row, root, path);
            return true;
        }
        return PublishObservedTarget(item, row, check.Next, key, admission);
    }

    private bool PublishObservedTarget(DownloadItem item, MediaWork row, MediaWork recovered, JobIdentity key,
        ProfileAdmissionToken? admission)
    {
        var thread = item.Thread as BaseThread;
        if (recovered == row) return false;
        if (WorkStateAccess.For(_workStore!).TryCommitMedia(recovered, row, admission))
        {
            if (recovered.Status == MediaWorkStatus.Succeeded)
            {
                RetireAdoptedSchedule(key);
                LatestStorageConfirmation?.RecordSaved(recovered, fromNetwork: false);
                if (thread != null) thread.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath, row.Variant);
                else item.Thread.MarkMediaAsDownloaded(row.MediaIdentifier, row.DestinationPath);
            }
            _changes.Signal();
        }
        return true;
    }

    private void RetireAdoptedSchedule(JobIdentity key)
    {
        MediaDownloadPartial? partial;
        lock (_stateLock)
        {
            if (_scheduled.Remove(key)) SignalScheduleLocked();
            _downloadPartials.Remove(key, out partial);
            _quarantined.Remove(key);
        }
        if (partial != null) _mediaStore.DiscardDownloadPartial(partial);
    }

    private bool CanPublishStorageCheck(MediaWork row, string configuredPath, DownloadRootBinding? root)
    {
        if (row.Status != MediaWorkStatus.Succeeded && !row.ManualAttempt || row.RequiresTargetConfirmation) return true;
        string path = row.DestinationPath;
        try
        {
            string directory = Path.GetDirectoryName(path)!;
            string rootPath = root?.Path ?? configuredPath;
            if (!Directory.Exists(rootPath) || ProfileSnapshot.FindLinkedEntry(path) != null
                || _targets.ReadVolume(rootPath) != row.TargetVolume || _targets.ReadVolume(directory) != row.TargetVolume
                || LegacyTrashMediaAccess.IsReserved((_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory, path))
                return false;
            if (row.Status == MediaWorkStatus.Succeeded)
                return row.LegacyTarget?.File is { } file ? RegularProfileFile.TryGetIdentity(path) == file
                    : row.VerificationReceipt?.Stamp is { } stamp && ProfileSnapshot.FindLinkedEntry(stamp.OriginalPath) == null
                        && !LegacyTrashMediaAccess.IsReserved((_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory,
                            stamp.OriginalPath) && stamp.Matches();
            return Directory.Exists(directory) ? !RegularProfileFile.TryGetEntryAttributes(path, out _)
                : DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private sealed record DeferredLegacyTarget(IThread? Thread, MediaWork Row, DownloadRootBinding? Root, string ConfiguredPath,
        MediaStore.LegacyTargetManifest? Manifest, long Epoch, StorageCheckMode Mode);

    // The row the lane is measuring. An explicit pass over it cancels the measurement and waits for Done.
    private sealed record LegacyTargetCheck(DeferredLegacyTarget Target, CancellationTokenSource Cancel, TaskCompletionSource Done);

    // Rows of the startup pass that wait for the background lane, in restore order. Guarded by _stateLock.
    private readonly LinkedList<DeferredLegacyTarget> _deferredLegacyTargets = new();
    private readonly HashSet<MediaWorkKey> _deferredLegacyTargetKeys = new();
    private readonly HashSet<MediaWorkKey> _explicitStorageKeys = [];
    private Task? _legacyTargetLane;
    private bool _legacyTargetCheckActive;
    private LegacyTargetCheck? _legacyTargetInFlight;
    private bool _deferLegacyTargetChecks;

    // Hold the lane until desktop startup has published Ready. Later observations still go through the lane.
    internal bool DeferLegacyTargetChecks
    {
        get { lock (_stateLock) return _deferLegacyTargetChecks; }
        set
        {
            lock (_stateLock)
            {
                _deferLegacyTargetChecks = value;
                if (!value && !_stopping && (_deferredLegacyTargets.Count != 0 || _provisionalRenewals.Count != 0)) _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            }
        }
    }

    /// <summary>Saved targets of migrated completions still waiting for the background lane (tests, diagnostics).</summary>
    internal int DeferredLegacyTargetCount { get { lock (_stateLock) return _deferredLegacyTargets.Count; } }

    // A finished watch may never poll again. Keep one due queue on the existing budgeted worker.
    // Future renewals do not reserve their media keys or hold up a retry or an immediate storage check.
    private readonly PriorityQueue<(IThread? Thread, MediaWork Row), DateTimeOffset> _provisionalRenewals = new();

    private void QueueProvisionalRenewal(IThread? thread, MediaWork row, bool validateStamp = false)
    {
        var receipt = row.VerificationReceipt!;
        var now = _timeProvider.GetUtcNow();
        DateTimeOffset due = now;
        if (receipt.IsFresh(now, CompletedMediaVerificationHours) && (!validateStamp || receipt.Stamp?.Matches() == true))
        {
            var expiry = receipt.VerifiedAt.AddHours(CompletedMediaVerificationHours);
            due = receipt.ProvisionalUntil!.Value < expiry ? receipt.ProvisionalUntil.Value : expiry;
        }
        lock (_stateLock)
        {
            if (_stopping || _legacyChecksCanceled) return;
            if (_provisionalRenewals.Count == 0 && _legacyTargetInFlight?.Target.Mode != StorageCheckMode.Renew)
                _provisionalRenewalRoundDone = 0;
            _provisionalRenewals.Enqueue((thread, row), due);
            if (!_deferLegacyTargetChecks) _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            _wakeStorageLane.TrySetResult();
        }
    }

    private readonly object _legacyPublication = new();
    private long _legacyEpoch;
    private int _legacyTotal;
    private int _provisionalRenewalRoundDone;
    private bool _legacyChecksCanceled;

    internal (int Done, int Total)? AutomaticStorageProgress
    {
        get
        {
            lock (_stateLock) return _deferredLegacyTargetKeys.Count == 0 ? null
                : (_legacyTotal - _deferredLegacyTargetKeys.Count, _legacyTotal);
        }
    }

    // A changed root or a user cancellation invalidates even a measurement just before publication.
    internal void ResetAutomaticStorageChecks(bool cancel)
    {
        LegacyTargetCheck? running;
        lock (_legacyPublication)
        lock (_stateLock)
        {
            running = _legacyTargetInFlight;
            if (cancel)
            {
                _provisionalRenewals.Clear();
                _provisionalRenewalRoundDone = 0;
            }
            else
            {
                DateTimeOffset dueNow = _timeProvider.GetUtcNow();
                if (running?.Target is { Mode: StorageCheckMode.Renew, Row.VerificationReceipt.ProvisionalUntil: not null } renewal
                    && renewal.Epoch == _legacyEpoch)
                {
                    // This receipt still needs its first hash. The current attempt was already removed from the due queue.
                    _provisionalRenewals.Enqueue((renewal.Thread, renewal.Row), dueNow);
                }
                foreach (DeferredLegacyTarget deferred in _deferredLegacyTargets)
                {
                    // A paused or suspended provisional renewal was moved back to _deferredLegacyTargets; preserve it too.
                    if (deferred is { Mode: StorageCheckMode.Renew, Row.VerificationReceipt.ProvisionalUntil: not null }
                        && deferred.Epoch == _legacyEpoch)
                        _provisionalRenewals.Enqueue((deferred.Thread, deferred.Row), dueNow);
                }
            }
            _legacyEpoch++;
            _legacyChecksCanceled = cancel;
            _legacyTotal = 0;
            _deferredLegacyTargets.Clear();
            _deferredLegacyTargetKeys.Clear();
            if (!cancel && !_stopping && !_deferLegacyTargetChecks && _provisionalRenewals.Count != 0)
                _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            _wakeStorageLane.TrySetResult();
            if (_scheduleTask != null) SignalScheduleLocked();
        }
        try { running?.Cancel.Cancel(); }
        catch (ObjectDisposedException) { }
        _changes.Signal();
    }

    private bool QueueLegacyTarget(IThread? thread, MediaWork row, DownloadRootBinding? root, string configuredPath,
        MediaStore.LegacyTargetManifest? manifest = null, long? epoch = null, StorageCheckMode mode = StorageCheckMode.Measure)
    {
        lock (_stateLock)
        {
            var key = MediaWorkKey.Of(row);
            if (_stopping || _legacyChecksCanceled || epoch != null && epoch != _legacyEpoch) return false;
            if (_explicitStorageKeys.Contains(key) || !_deferredLegacyTargetKeys.Add(key)) return true;
            _legacyTotal = _deferredLegacyTargetKeys.Count == 1 ? 1 : _legacyTotal + 1;
            _deferredLegacyTargets.AddLast(new DeferredLegacyTarget(thread, row, root, configuredPath, manifest, _legacyEpoch, mode));
            if (!_deferLegacyTargetChecks) _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            _wakeStorageLane.TrySetResult();
            return true;
        }
    }

    /// <summary>
    /// No read decides this row: no file at its saved path, or, without a committed asset, a file of the wrong size.
    /// <c>MediaStore.IdentifyLegacyOriginal</c> refuses both without hashing, so they are decided at once instead of
    /// waiting for the background lane.
    /// </summary>
    private static bool LegacyTargetNeedsNoRead(MediaWork row)
        => string.IsNullOrWhiteSpace(row.DestinationPath) || RegularProfileFile.TryGetIdentity(row.DestinationPath) is not { } file
            || row.CommittedAssetId == null && row.VerificationReceipt?.Stamp?.AssetId == null
                && row.ExpectedSize is long size && file.Size != size;

    // Exclude the selected keys from automatic observations and scheduled retries while the bulk check
    // measures them. No resource fence is held during the wait for an overlapping measurement to unwind.
    internal async Task ReserveStorageSelectionAsync(HashSet<MediaWorkKey> keys, CancellationToken token)
    {
        LegacyTargetCheck? running = null;
        lock (_stateLock)
        {
            if (_explicitStorageKeys.Overlaps(keys)) throw new InvalidOperationException("Storage check already in progress.");
            _explicitStorageKeys.UnionWith(keys);
            for (LinkedListNode<DeferredLegacyTarget>? node = _deferredLegacyTargets.First; node != null;)
            {
                LinkedListNode<DeferredLegacyTarget>? following = node.Next;
                MediaWorkKey key = MediaWorkKey.Of(node.Value.Row);
                if (keys.Contains(key))
                {
                    if (IsProvisionalRenewal(node.Value)) DelayProvisionalRenewalLocked(node.Value.Thread, node.Value.Row);
                    _deferredLegacyTargets.Remove(node);
                    _deferredLegacyTargetKeys.Remove(key);
                }
                node = following;
            }
            if (_legacyTargetInFlight is { } inFlight && keys.Contains(MediaWorkKey.Of(inFlight.Target.Row))) running = inFlight;
        }
        if (running == null) return;
        // Outside the state lock: cancellation callbacks must not run under it.
        try
        {
            try { running.Cancel.Cancel(); } catch (ObjectDisposedException) { }
            await running.Done.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch
        {
            ReleaseStorageSelection(keys);
            throw;
        }
    }

    internal void ReleaseStorageSelection(HashSet<MediaWorkKey> keys)
    {
        lock (_stateLock)
        {
            _explicitStorageKeys.ExceptWith(keys);
            if (_scheduleTask != null) SignalScheduleLocked();
        }
    }

    // A deferred row of an observed watch is left to the lane, so the first checks after a start do not hash it.
    private bool IsLegacyTargetDeferredLocked(MediaWork row)
        => _deferredLegacyTargetKeys.Count != 0 && _deferredLegacyTargetKeys.Contains(MediaWorkKey.Of(row))
            || _explicitStorageKeys.Count != 0 && _explicitStorageKeys.Contains(MediaWorkKey.Of(row));

    /// <summary>
    /// For an observation of a deferred row: false while the lane holds the row for a read. A held row that needs no read
    /// (its original disappeared after the restore) leaves the lane, and the caller decides it at once.
    /// </summary>
    private bool ReleaseDeferredLegacyTargetForCheck(MediaWork row)
    {
        MediaWorkKey key = MediaWorkKey.Of(row);
        lock (_stateLock)
        {
            if (_explicitStorageKeys.Contains(key)) return false;
            if (!IsLegacyTargetDeferredLocked(row)) return true;
            if (_legacyTargetInFlight is { } running && MediaWorkKey.Of(running.Target.Row) == key) return false;
        }
        if (!LegacyTargetNeedsNoRead(row)) return false;
        lock (_stateLock)
        {
            if (_legacyTargetInFlight is { } running && MediaWorkKey.Of(running.Target.Row) == key) return false;
            if (_explicitStorageKeys.Contains(key)) return false;
            if (!_deferredLegacyTargetKeys.Contains(key)) return true;
            for (LinkedListNode<DeferredLegacyTarget>? node = _deferredLegacyTargets.First; node != null; node = node.Next)
            {
                if (MediaWorkKey.Of(node.Value.Row) != key) continue;
                // The manifest may name a published conflict file even when the nominal path is absent.
                if (node.Value.Mode == StorageCheckMode.Bootstrap) return false;
                _deferredLegacyTargets.Remove(node);
                break;
            }
            _deferredLegacyTargetKeys.Remove(key);
            return true;
        }
    }

    internal void QueueLegacyTargets(IThread? thread, IReadOnlyList<MediaWork> rows, DownloadRootBinding root, long epoch)
    {
        var manifest = new MediaStore.LegacyTargetManifest();
        foreach (var row in rows)
        {
            var target = StoredTargetBinding(row, root);
            if (CanBootstrapLinuxReceipt(row) && CanInspectBootstrapManifest(row, target))
            {
                if (!QueueLegacyTarget(thread, row, target, root.Path, manifest, epoch, StorageCheckMode.Bootstrap)) return;
            }
            else if (row.NeedsStorageCheck && !QueueLegacyTarget(thread, row, root, root.Path, manifest, epoch)) return;
        }
        _changes.Signal();
    }

    internal long StorageCheckEpoch { get { lock (_stateLock) return _legacyEpoch; } }

    private async Task RunLegacyTargetLaneAsync()
    {
        while (true)
        {
            CancellationTokenSource? cancellation = null;
            try
            {
                LegacyTargetCheck? check = null;
                CancellationToken pause = default;
                TimeSpan delay = TimeSpan.Zero;
                Task wake;
                bool waitingForRenewal = false;
                RequestedStorageRead? requested = null;
                lock (_stateLock)
                {
                    if (_wakeStorageLane.Task.IsCompleted) _wakeStorageLane = CreateCompletionSource();
                    wake = _wakeStorageLane.Task;
                    if (_stopping)
                    {
                        while (_requestedStorageReads.TryDequeue(out var pending)) pending.Completion.TrySetCanceled();
                        _deferredLegacyTargets.Clear();
                        _deferredLegacyTargetKeys.Clear();
                        _provisionalRenewals.Clear();
                    }
                    // Explicit checks can also run while transfers are paused. A future renewal owns no
                    // slot and no key until due, so a newly queued storage check can start immediately.
                    if (_requestedStorageReads.TryDequeue(out requested))
                        _legacyTargetCheckActive = true;
                    else if (_deferLegacyTargetChecks || _deferredLegacyTargets.Count == 0 && _provisionalRenewals.Count == 0)
                    {
                        _legacyTargetLane = null;
                        return;
                    }
                    else
                    {
                        var first = _deferredLegacyTargets.First;
                        if (first == null && _provisionalRenewals.TryPeek(out _, out var due))
                        {
                            delay = due - _timeProvider.GetUtcNow();
                            waitingForRenewal = delay > TimeSpan.Zero;
                        }
                        if (!waitingForRenewal)
                            delay = _producerSuspended || !CanStartBackgroundLaneLocked(migration: first != null)
                                ? LegacyTargetLanePoll : CompletedMediaVerificationDelayLocked();
                        if (delay <= TimeSpan.Zero)
                        {
                            DeferredLegacyTarget target;
                            if (first != null)
                            {
                                target = first.Value;
                                _deferredLegacyTargets.RemoveFirst();
                            }
                            else
                            {
                                var (thread, row) = _provisionalRenewals.Dequeue();
                                var key = MediaWorkKey.Of(row);
                                if (_explicitStorageKeys.Contains(key))
                                {
                                    DelayProvisionalRenewalLocked(thread, row);
                                    continue;
                                }
                                if (!_deferredLegacyTargetKeys.Add(key)) continue;
                                _legacyTotal = 1;
                                string directory = Path.GetDirectoryName(row.DestinationPath)!;
                                target = new(thread, row, new(directory, row.TargetVolume!), directory, null, _legacyEpoch, StorageCheckMode.Renew);
                            }
                            _legacyTargetCheckActive = true;
                            pause = _transferEpoch.Token;
                            cancellation = CancellationTokenSource.CreateLinkedTokenSource(StoppingToken, pause);
                            check = _legacyTargetInFlight = new LegacyTargetCheck(target, cancellation, CreateCompletionSource());
                        }
                    }
                }
                if (requested != null)
                {
                    try
                    {
                        if (requested.Token.IsCancellationRequested)
                            requested.Completion.TrySetCanceled(requested.Token);
                        else if (StoppingToken.IsCancellationRequested)
                            requested.Completion.TrySetCanceled(StoppingToken);
                        else
                        {
                            using var linked = CancellationTokenSource.CreateLinkedTokenSource(requested.Token, StoppingToken);
                            linked.Token.ThrowIfCancellationRequested();
                            requested.Completion.TrySetResult(MeasureStorageTarget(requested.Row, requested.Root, requested.Path,
                                linked.Token, requested.Manifest, requested.Explicit));
                        }
                    }
                    catch (OperationCanceledException) when (requested.Token.IsCancellationRequested)
                    {
                        requested.Completion.TrySetCanceled(requested.Token);
                    }
                    catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested)
                    {
                        requested.Completion.TrySetCanceled(StoppingToken);
                    }
                    catch (Exception error) { requested.Completion.TrySetException(error); }
                    finally
                    {
                        lock (_stateLock)
                        {
                            _legacyTargetCheckActive = false;
                            if (_scheduleTask != null) SignalScheduleLocked();
                        }
                    }
                    continue;
                }
                if (check == null)
                {
                    TimeSpan wait = waitingForRenewal
                        ? (delay > MaxTimerWait ? MaxTimerWait : delay)
                        : (delay < LegacyTargetLanePoll ? delay : LegacyTargetLanePoll);
                    try { await wake.WaitAsync(wait, _timeProvider, StoppingToken).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                    catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested) { }
                    continue;
                }

                DeferredLegacyTarget next = check.Target;
                bool retry = false, retryLater = false;
                try { retryLater = CheckDeferredLegacyTarget(next, check.Cancel.Token); }
                catch (ProducerSuspendedException) { retry = true; }
                catch (OperationCanceledException) when (check.Cancel.IsCancellationRequested)
                {
                    retry = pause.IsCancellationRequested;
                    retryLater = !retry;
                }
                catch (Exception error)
                {
                    _logger.Warning(error, "Could not confirm the saved target of {MediaId}", next.Row.MediaIdentifier);
                }
                finally
                {
                    lock (_stateLock)
                    {
                        _legacyTargetCheckActive = false;
                        _legacyTargetInFlight = null;
                        if (next.Epoch == _legacyEpoch)
                        {
                            var key = MediaWorkKey.Of(next.Row);
                            bool explicitCheck = _explicitStorageKeys.Contains(key);
                            if (retry && !_stopping && !explicitCheck) _deferredLegacyTargets.AddFirst(next);
                            else
                            {
                                _deferredLegacyTargetKeys.Remove(key);
                                if (next.Mode == StorageCheckMode.Renew)
                                {
                                    if (!_stopping && IsProvisionalRenewal(next) && (retryLater || explicitCheck))
                                        DelayProvisionalRenewalLocked(next.Thread, next.Row);
                                    else
                                    {
                                        _provisionalRenewalRoundDone++;
                                        if (_provisionalRenewals.Count == 0)
                                            _lastVerificationRoundTotal = Math.Max(_lastVerificationRoundTotal, _provisionalRenewalRoundDone);
                                    }
                                }
                            }
                        }
                        if (_scheduleTask != null) SignalScheduleLocked();
                    }
                    check.Done.TrySetResult();
                    _changes.Signal();
                }
            }
            finally { cancellation?.Dispose(); }
        }
    }

    // Short enough that a release, a rate change or idle downloads are picked up promptly; one lock per poll.
    private static readonly TimeSpan LegacyTargetLanePoll = TimeSpan.FromSeconds(2);

    private static bool IsProvisionalRenewal(DeferredLegacyTarget target) =>
        target is { Mode: StorageCheckMode.Renew, Row.VerificationReceipt.ProvisionalUntil: not null };

    // Drop the active key and keep the first hash in the due queue, without monopolizing the lane
    // when the volume is offline or an explicit check has reserved the row.
    private void DelayProvisionalRenewalLocked(IThread? thread, MediaWork row) =>
        _provisionalRenewals.Enqueue((thread, row), _timeProvider.GetUtcNow() + _targets.EffectiveRecheckInterval);

    private bool CheckDeferredLegacyTarget(DeferredLegacyTarget deferred, CancellationToken token)
    {
        if (_workStore is not { } store) return false;
        WorkStateAccess access = WorkStateAccess.For(store);
        MediaWork row = deferred.Row;
        MediaWork? current = access.FindMedia(MediaWorkKey.Of(row));
        if (!WorkStateComparison.Equal(current, row))
        {
            // A provider can refresh journal metadata during the 72-hour wait. Follow the same
            // still-outstanding receipt while giving a retry, a new asset or a new receipt precedence.
            if (deferred.Mode != StorageCheckMode.Renew || row.VerificationReceipt?.ProvisionalUntil == null
                || current is not { Status: MediaWorkStatus.Succeeded, ManualAttempt: false }
                || current.VerificationReceipt != row.VerificationReceipt || current.TargetVolume != row.TargetVolume
                || current.CommittedAssetId != row.CommittedAssetId) return false;
            row = current;
        }
        if (access.FindOwnerSummary(row.ResourceUrl) is not { } owner || owner.Generation != row.Generation
            || owner.Intent == WorkIntent.Suppressed) return false;
        MediaWork next = MeasureStorageTarget(row, deferred.Root, deferred.ConfiguredPath, token, deferred.Manifest, mode: deferred.Mode).Next;
        if (next == row) return IsProvisionalRenewal(deferred);
        // A withdrawal during the read wins. The explicit pass revalidates the journal before publishing.
        token.ThrowIfCancellationRequested();
        lock (_legacyPublication)
        {
            if (deferred.Epoch != _legacyEpoch) return false;
            using Transition transition = BeginTransition(executing: true);
            CommitStorageChecks(deferred.Thread, deferred.Root, deferred.ConfiguredPath,
                [(row, next)], transition.Admission, token);
        }
        // Publication can also refuse a now-stale measurement; don't drop the outstanding receipt.
        return IsProvisionalRenewal(deferred) && access.FindMedia(MediaWorkKey.Of(row))?.VerificationReceipt == row.VerificationReceipt;
    }

    private void RecheckBoundLegacyTarget(DownloadItem item, MediaWork row, ProfileAdmissionToken? admission, CancellationToken token)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        string directory = TargetPath(item);
        // This generation already owns a volume for this exact path, independent of later settings changes.
        DownloadRootBinding bound = new(directory, row.TargetVolume!);
        MediaWork? inspected = InspectOriginal(row, directory, bound, token, null, out _, out RegularProfileFileIdentity? mismatch,
            out _, out bool volumeAvailable, StorageCheckMode.Measure);
        // Never unbind or demote a healthy completion when its bound volume is offline or transiently unreadable.
        if (inspected == null && !volumeAvailable) return;
        MediaWork next = inspected ?? UnconfirmedLegacyTarget(row, mismatch);
        using (EnterDurable(item, admission, continuation: true))
        {
            token.ThrowIfCancellationRequested();
            if (!CanRunDurableLocked(item, admission, row) || !CanPublishStorageCheck(next, directory, bound)
                || !access.TryCommitMedia(next, row, admission)) return;
        }
        if (next.RequiresTargetConfirmation && item.Thread is BaseThread thread)
            thread.MarkMediaPending(item.MediaIdentifier, item.DestinationPath, item.Variant);
    }

    private static bool IsUnderRoot(string path, string root) => Path.GetDirectoryName(path) is { } directory
        && ProfileSnapshot.PathComparer.Equals(path, Path.GetFullPath(path))
        && DownloadTargetGate.IsInside(directory, root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private StorageInspection CheckStoredTarget(MediaWork row, DownloadRootBinding? root,
        string configuredPath, CancellationToken token, MediaStore.LegacyTargetManifest? manifest = null, bool classifyMissing = false,
        StorageCheckMode mode = StorageCheckMode.Inspect)
    {
        bool missing = false, needsHash = false, volumeAvailable = false;
        // An INT-R4 retry recorded the volume for this exact destination. It can prove this
        // row under the current configured root even when the profile predates root bindings.
        bool hasConfirmedRoot = root != null;
        if (root == null && !string.IsNullOrWhiteSpace(row.TargetVolume))
            root = new(configuredPath, row.TargetVolume);
        if (row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true && !classifyMissing) return new(row);
        RegularProfileFileIdentity? mismatch = null;
        string path = row.DestinationPath;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            // Pre-volume journals recorded the completed asset independently of target consent.
            // Preserve that result while the exact saved path still exists. The row stays
            // unbound and must pass storage confirmation before the queue can use the target.
            if (root == null && mode == StorageCheckMode.Inspect
                && row is { Status: MediaWorkStatus.Succeeded, CommittedAssetId: not null, VerificationReceipt: null, LegacyTarget: null }
                && CanAdoptStorageMetadata(row) && IsUnderRoot(path, configuredPath)
                && MediaStore.IsStorageTargetName(Path.GetFileName(path)) && ProfileSnapshot.FindLinkedEntry(path) == null
                && RegularProfileFile.TryGetIdentity(path) != null
                && !LegacyTrashMediaAccess.IsReserved((_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory, path))
                return new(row);
            if (root != null && directory != null && IsUnderRoot(path, root.Path) && (mode is StorageCheckMode.Bootstrap or StorageCheckMode.Renew || classifyMissing
                || row.VerificationReceipt?.ProvisionalUntil != null || File.Exists(path))
                && InspectOriginal(row, directory, root, token, manifest, out missing, out mismatch, out needsHash,
                    out volumeAvailable, mode, hasConfirmedRoot, explicitCheck: classifyMissing) is { } saved)
                return new(saved);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            volumeAvailable = false;
        }
        return new(!needsHash && (row.CanRecoverLegacyTarget
            || volumeAvailable && (mode == StorageCheckMode.Renew && mismatch != null
                || mode is StorageCheckMode.Measure or StorageCheckMode.Renew && row.VerificationReceipt?.ProvisionalUntil != null))
            ? UnconfirmedLegacyTarget(row, mismatch) : row, missing, needsHash);
    }

    private MediaWork? InspectOriginal(MediaWork row, string directory, DownloadRootBinding root, CancellationToken token,
        MediaStore.LegacyTargetManifest? manifest, out bool missing, out RegularProfileFileIdentity? mismatch, out bool needsHash,
        out bool volumeAvailable, StorageCheckMode mode, bool hasConfirmedRoot = false, bool explicitCheck = false)
    {
        needsHash = missing = volumeAvailable = false;
        mismatch = null;
        string path = row.DestinationPath;
        string? profile = (_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory;
        try
        {
            // Synthesized directory bindings (Renew / RecheckBoundLegacyTarget) still allow detecting a deleted
            // thread folder on a mounted volume while treating an unmounted/different volume as offline.
            bool boundDirectoryRoot = ProfileSnapshot.PathComparer.Equals(root.Path, directory);
            bool rootReady = boundDirectoryRoot
                ? DownloadVolumeIdentity.FindExistingDirectory(directory) != null
                : Directory.Exists(root.Path);
            if (!hasConfirmedRoot && row.VerificationReceipt is { } receipt && receipt.Volume != root.Volume
                || !MediaStore.IsStorageTargetName(Path.GetFileName(path)) || ProfileSnapshot.FindLinkedEntry(path) != null
                || !rootReady || _targets.ReadVolume(root.Path) != root.Volume
                || _targets.ReadVolume(directory) != root.Volume || LegacyTrashMediaAccess.IsReserved(profile, path)) return null;
            volumeAvailable = true;
            DateTimeOffset now = _timeProvider.GetUtcNow();
            VerifiedOriginalStamp? candidate = null;
            if (row.VerificationReceipt is { Stamp: { } stamp } verified && verified.Volume == root.Volume
                && row.CommittedAssetId != null && stamp.AssetId == row.CommittedAssetId
                && SameReceiptDirectory(directory, stamp, profile) && stamp.Matches())
            {
                if (!explicitCheck && row.RequiresTargetConfirmation
                    && !ProfileSnapshot.PathComparer.Equals(path, stamp.OriginalPath))
                    return null;
                if (mode != StorageCheckMode.Renew && CanAdoptStorageMetadata(row)
                    && verified.IsFresh(now, CompletedMediaVerificationHours))
                    return Adopt(row, root);
                // Both revisions still match the original manifest lookup. Hash its actual file directly.
                if (verified.ProvisionalUntil != null) candidate = stamp;
            }

            bool lookup = mode is StorageCheckMode.Bootstrap or StorageCheckMode.Renew
                || mode == StorageCheckMode.Measure && (row.CommittedAssetId != null || row.VerificationReceipt?.ProvisionalUntil != null
                    || explicitCheck && row.RequiresTargetConfirmation && row.LegacyTarget?.Sha256 != null);
            if (lookup && candidate == null && (row.TargetVolume == null || row.TargetVolume == root.Volume)
                && (row.VerificationReceipt == null || row.VerificationReceipt.Volume == root.Volume))
            {
                candidate = (manifest ?? new MediaStore.LegacyTargetManifest()).CaptureLinuxStamp(row, token, upgrade: mode == StorageCheckMode.Bootstrap);
                if (candidate != null && !SameReceiptDirectory(directory, candidate, profile)) candidate = null;
            }
            // A manifest can identify a conflict copy, but cannot grant consent to bind that
            // different path to an unconfirmed legacy target. Explicit confirmation may measure it.
            if (!explicitCheck && row.RequiresTargetConfirmation && candidate is not null
                && !ProfileSnapshot.PathComparer.Equals(path, candidate.OriginalPath))
                return null;
            if (mode == StorageCheckMode.Bootstrap && candidate != null)
            {
                // Asset ids are SHA-256. Their prefix spreads even sequential filenames over the renewal window.
                uint slot = Convert.ToUInt32(candidate.AssetId![..8], 16);
                TimeSpan window = TimeSpan.FromHours(CompletedMediaVerificationHours);
                var due = now.AddTicks(1 + (long)((ulong)slot * (decimal)window.Ticks / (1UL << 32)));
                return Adopt(row, root) with { CommittedAssetId = candidate.AssetId,
                    VerificationReceipt = new(candidate, root.Volume, now, due) };
            }
            // A previous full legacy measurement still has its ordinary lifetime, including on a volume
            // without a manifest. A restart must not issue another read for the same unchanged evidence.
            if ((mode is StorageCheckMode.Bootstrap or StorageCheckMode.Inspect) && !row.NeedsStorageCheck && row.VerificationReceipt == null
                && row.LegacyTarget is { File: { } measured, CheckedAt: { } lastHash } && now >= lastHash
                && now - lastHash < TimeSpan.FromHours(CompletedMediaVerificationHours)
                && (row.LocalOriginal == null || row.LocalOriginal.FileIdentity == measured)
                && RegularProfileFile.TryGetIdentity(path) == measured) return row;

            // Windows distinguishes a missing directory from a missing leaf in GetEntryAttributes.
            if (!Directory.Exists(directory) || !RegularProfileFile.TryGetEntryAttributes(candidate?.OriginalPath ?? path, out _))
            {
                missing = DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
                return null;
            }
            if (mode is StorageCheckMode.Inspect or StorageCheckMode.Bootstrap)
            {
                needsHash = !LegacyTargetNeedsNoRead(row);
                return null;
            }
            // The measured digest must satisfy the selected manifest asset even for a pre-asset-id journal row.
            var expected = candidate != null ? row with { CommittedAssetId = candidate.AssetId } : row;
            if (_mediaStore.IdentifyLegacyOriginal(expected, manifest, token, out mismatch, out bool changedDuringRead, candidate) is not { } proof)
            {
                if (changedDuringRead || _targets.ReadVolume(directory) != root.Volume) volumeAvailable = false;
                return null;
            }
            if (ProfileSnapshot.FindLinkedEntry(path) != null || _targets.ReadVolume(directory) != root.Volume
                || RegularProfileFile.TryGetIdentity(candidate?.OriginalPath ?? path) != proof.File)
            {
                volumeAvailable = false;
                return null;
            }
            if (candidate != null && candidate.File.WithoutReceiptVersion == proof.File && candidate.Matches())
                return Adopt(row, root) with { CommittedAssetId = candidate.AssetId, VerificationReceipt = new(candidate, root.Volume, _timeProvider.GetUtcNow()) };
            if (candidate != null && candidate.OriginalPath != path)
            {
                volumeAvailable = false;
                return null;
            }
            return row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded,
                LegacyTarget = new(proof.File, proof.Sha256, _timeProvider.GetUtcNow()), DueAt = null,
                ManualAttempt = false, Attempts = 0, ConsecutiveNotFound = 0, Failure = null, FailureReason = null,
                HttpStatus = null, ResumeReceipt = null, VerificationReceipt = null,
                LocalOriginal = row.LocalOriginal?.FileIdentity == proof.File ? row.LocalOriginal : null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            volumeAvailable = false;
            return null;
        }
    }

    private static MediaWork Adopt(MediaWork row, DownloadRootBinding root) => row with
    {
        TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded, LegacyTarget = null, DueAt = null,
        ManualAttempt = false, Attempts = 0, ConsecutiveNotFound = 0, Failure = null, FailureReason = null,
        HttpStatus = null, ResumeReceipt = null
    };

    private static bool SameReceiptDirectory(string directory, VerifiedOriginalStamp stamp, string? profile) =>
        !string.IsNullOrEmpty(stamp.OriginalPath) && Path.IsPathFullyQualified(stamp.OriginalPath)
        && ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(stamp.OriginalPath), directory)
        && ProfileSnapshot.FindLinkedEntry(stamp.OriginalPath) == null && !LegacyTrashMediaAccess.IsReserved(profile, stamp.OriginalPath);

    // A refusal without a new measurement keeps an earlier mismatch; it only applies while that file is unchanged.
    private static MediaWork UnconfirmedLegacyTarget(MediaWork row, RegularProfileFileIdentity? mismatch = null) => row with
    {
        Status = MediaWorkStatus.NeedsIntervention, TargetVolume = null,
        LegacyTarget = new(row.LegacyTarget?.File, row.LegacyTarget?.Sha256, null, mismatch ?? row.LegacyTarget?.Mismatch),
        VerificationReceipt = row.VerificationReceipt?.ProvisionalUntil != null ? null : row.VerificationReceipt,
        DueAt = null
    };
}
