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
    internal volatile StorageConfirmationResult? LatestStorageConfirmation;

    /// <summary>
    /// Confirms the saved targets of migrated completions (restore and an explicit confirmation from the settings). A
    /// file already measured as not matching its row is not hashed again while it is unchanged: the same bytes cannot
    /// match the same row, so it stays for intervention; a retry of the row clears the measurement. While
    /// <see cref="DeferLegacyTargetChecks"/> is set the rows that need a read wait for the background lane instead.
    /// </summary>
    internal bool RestoreLegacyTargets(WorkResource owner, IThread? thread, IReadOnlyList<MediaWork> media,
        DownloadRootBinding? root, string configuredPath, ProfileAdmissionToken? admission, CancellationToken token,
        StorageConfirmationResult? bulk = null)
    {
        if (bulk == null && DeferLegacyTargets(thread, media, root, configuredPath, out IReadOnlyList<MediaWork> decideNow)) media = decideNow;
        else if (WithdrawDeferredLegacyTargets(media) is { } raced && _workStore is { } store)
        {
            // The lane may have committed its measurement of this row before it saw the withdrawal: decide the
            // current journal row, so this pass neither loses its compare-and-swap nor repeats an old-root result.
            WorkStateAccess access = WorkStateAccess.For(store);
            media = media.Select(row => MediaWorkKey.Of(row) == raced ? access.FindMedia(raced) : row)
                .OfType<MediaWork>().ToArray();
        }
        if (media.Count == 0) return false;
        List<(MediaWork Old, MediaWork Next)> changes = new();
        var manifest = new MediaStore.LegacyTargetManifest();
        foreach (MediaWork row in media)
        {
            if (!row.NeedsStorageCheck) continue;
            if (bulk == null && row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true) continue;
            token.ThrowIfCancellationRequested();
            MediaWork next = CheckStoredTarget(row, root, configuredPath, token, out bool missing, manifest, classifyMissing: bulk != null);
            if (bulk != null)
            {
                if (missing) bulk.TrackMissing(row);
                if (missing && thread != null)
                {
                    next = row with { TargetVolume = root!.Volume, Status = MediaWorkStatus.Ready, ManualAttempt = true,
                        DueAt = null, LegacyTarget = null, VerificationReceipt = null,
                        LocalOriginal = null, ResumeReceipt = row.TargetVolume == root.Volume ? row.ResumeReceipt : null };
                }
                else if (next.Status != MediaWorkStatus.Succeeded)
                {
                    bulk.Unresolved++;
                    // A retry already waiting for this folder must not fetch over an unverified occupant.
                    if (next.Status is MediaWorkStatus.Ready or MediaWorkStatus.Waiting
                        && IsUnderRoot(next.DestinationPath, root!.Path) && File.Exists(next.DestinationPath))
                        next = next with { Status = MediaWorkStatus.NeedsIntervention, ManualAttempt = false, DueAt = null };
                }
            }
            if (next != row || bulk != null && missing && thread != null) changes.Add((row, next));
        }
        if (changes.Count == 0) return false;

        return CommitStorageChecks(owner, thread, root, configuredPath, changes, admission, token, bulk);
    }

    // Validate the generation, exact old payload and target again at publication.
    private bool CommitStorageChecks(WorkResource owner, IThread? thread, DownloadRootBinding? root, string configuredPath,
        List<(MediaWork Old, MediaWork Next)> changes, ProfileAdmissionToken? admission, CancellationToken token,
        StorageConfirmationResult? bulk = null)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        List<MediaWork> committed;
        bool scheduled = false;
        using (access.Enter(owner.Url))
        {
            // A live worker owns its result. A scheduler or waiter that has not started yet
            // will validate the replaced row again before transferring.
            token.ThrowIfCancellationRequested();
            changes.RemoveAll(change =>
            {
                var row = change.Next;
                bool busy = false;
                if (thread != null)
                {
                    var key = Prepare(thread, row.MediaIdentifier, row.Variant, row.DestinationPath).Job;
                    lock (_stateLock) busy = _jobs.ContainsKey(key);
                }
                // Files earlier in the batch may have changed while later ones were hashed.
                if (!busy && CanPublishStorageCheck(row, configuredPath, root)) return false;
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
                        if (ItemOwnerCurrentLocked(item, owner))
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
        var recovered = CheckStoredTarget(row, item.ConfirmedChanRoot ?? thread?.ConfirmedChanRoot,
            thread?.MediaOutputRoot ?? owner.OutputRoot, token, out _);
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
                return row.LegacyTarget?.File is { } file && RegularProfileFile.TryGetIdentity(path) == file;
            return Directory.Exists(directory) ? !RegularProfileFile.TryGetEntryAttributes(path, out _)
                : DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    private sealed record DeferredLegacyTarget(IThread? Thread, MediaWork Row, DownloadRootBinding? Root, string ConfiguredPath);

    // The row the lane is measuring. An explicit pass over it cancels the measurement and waits for Done.
    private sealed record LegacyTargetCheck(DeferredLegacyTarget Target, CancellationTokenSource Cancel, TaskCompletionSource Done);

    // Rows of the startup pass that wait for the background lane, in restore order. Guarded by _stateLock.
    private readonly LinkedList<DeferredLegacyTarget> _deferredLegacyTargets = new();
    private readonly HashSet<MediaWorkKey> _deferredLegacyTargetKeys = new();
    private Task? _legacyTargetLane;
    private bool _legacyTargetCheckActive;
    private LegacyTargetCheck? _legacyTargetInFlight;
    private bool _deferLegacyTargetChecks;

    /// <summary>
    /// Set by the desktop host while it restores the session: the restore pass then hands migrated completions without
    /// a confirmed target to the background lane instead of hashing all of them before the session is ready. Clearing
    /// it (once the session is ready) starts the lane; later passes, such as an explicit confirmation from the
    /// settings, measure at once again. The library default false keeps the synchronous restore pass.
    /// </summary>
    internal bool DeferLegacyTargetChecks
    {
        get { lock (_stateLock) return _deferLegacyTargetChecks; }
        set
        {
            lock (_stateLock)
            {
                _deferLegacyTargetChecks = value;
                if (!value && !_stopping && _deferredLegacyTargets.Count != 0) _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
            }
        }
    }

    /// <summary>Saved targets of migrated completions still waiting for the background lane (tests, diagnostics).</summary>
    internal int DeferredLegacyTargetCount { get { lock (_stateLock) return _deferredLegacyTargets.Count; } }

    /// <summary>
    /// The deferred restore pass: the rows that need a read wait for the background recheck lane and are measured one at
    /// a time while downloads are idle (also in the opt-in tray profile), after the start delay and within the file rate
    /// and read budget the lane shares with rechecks. Rows that need no read (<see cref="LegacyTargetNeedsNoRead"/>) are
    /// returned in <paramref name="decideNow"/>: the caller decides them at once, so a missing original shows in the
    /// work status before its thread can end. A row changed in the meantime (an observation of its watch, a retry, an
    /// explicit confirmation) is left as it is; a settings change of the root is applied by that explicit
    /// confirmation. False when not deferring.
    /// </summary>
    private bool DeferLegacyTargets(IThread? thread, IReadOnlyList<MediaWork> media, DownloadRootBinding? root, string configuredPath,
        out IReadOnlyList<MediaWork> decideNow)
    {
        decideNow = [];
        lock (_stateLock)
            if (!_deferLegacyTargetChecks) return false;
        List<MediaWork> now = [];
        List<DeferredLegacyTarget> rows = [];
        foreach (MediaWork row in media)
        {
            if (!row.NeedsStorageCheck || row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true) continue;
            if (LegacyTargetNeedsNoRead(row)) now.Add(row);
            else rows.Add(new DeferredLegacyTarget(thread, row, root, configuredPath));
        }
        decideNow = now;
        lock (_stateLock)
        {
            if (_stopping) { decideNow = []; return true; }
            foreach (DeferredLegacyTarget row in rows)
                if (_deferredLegacyTargetKeys.Add(MediaWorkKey.Of(row.Row))) _deferredLegacyTargets.AddLast(row);
            if (!_deferLegacyTargetChecks && _deferredLegacyTargets.Count != 0) _legacyTargetLane ??= Task.Run(RunLegacyTargetLaneAsync);
        }
        return true;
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

    // How long an explicit pass waits for a cancelled lane measurement to end (it stops at its next read).
    private static readonly TimeSpan LegacyTargetWithdrawWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// This pass decides these rows now, with the current root; the lane must not repeat them with the root of the
    /// restore. A row the lane is measuring right now is cancelled and awaited, so its old-root result cannot overtake
    /// this pass; its key is returned, and the caller decides that row from its current journal state.
    /// </summary>
    private MediaWorkKey? WithdrawDeferredLegacyTargets(IReadOnlyList<MediaWork> media)
    {
        LegacyTargetCheck? running = null;
        lock (_stateLock)
        {
            // The key of the row in flight stays reserved until the lane has decided it.
            if (_deferredLegacyTargetKeys.Count == 0) return null;
            HashSet<MediaWorkKey> decided = media.Select(MediaWorkKey.Of).Where(_deferredLegacyTargetKeys.Contains).ToHashSet();
            if (decided.Count == 0) return null;
            for (LinkedListNode<DeferredLegacyTarget>? node = _deferredLegacyTargets.First; node != null;)
            {
                LinkedListNode<DeferredLegacyTarget>? following = node.Next;
                MediaWorkKey key = MediaWorkKey.Of(node.Value.Row);
                if (decided.Contains(key))
                {
                    _deferredLegacyTargets.Remove(node);
                    _deferredLegacyTargetKeys.Remove(key);
                }
                node = following;
            }
            if (_legacyTargetInFlight is { } inFlight && decided.Contains(MediaWorkKey.Of(inFlight.Target.Row))) running = inFlight;
        }
        if (running == null) return null;
        // Outside the state lock: cancellation callbacks must not run under it.
        try { running.Cancel.Cancel(); }
        catch (ObjectDisposedException) { } // the measurement has just ended
        running.Done.Task.Wait(LegacyTargetWithdrawWait);
        return MediaWorkKey.Of(running.Target.Row);
    }

    // A deferred row of an observed watch is left to the lane, so the first checks after a start do not hash it.
    private bool IsLegacyTargetDeferredLocked(MediaWork row)
        => _deferredLegacyTargetKeys.Count != 0 && _deferredLegacyTargetKeys.Contains(MediaWorkKey.Of(row));

    /// <summary>
    /// For an observation of a deferred row: false while the lane holds the row for a read. A held row that needs no read
    /// (its original disappeared after the restore) leaves the lane, and the caller decides it at once.
    /// </summary>
    private bool ReleaseDeferredLegacyTargetForCheck(MediaWork row)
    {
        MediaWorkKey key = MediaWorkKey.Of(row);
        lock (_stateLock)
        {
            if (!IsLegacyTargetDeferredLocked(row)) return true;
            if (_legacyTargetInFlight is { } running && MediaWorkKey.Of(running.Target.Row) == key) return false;
        }
        if (!LegacyTargetNeedsNoRead(row)) return false;
        lock (_stateLock)
        {
            if (_legacyTargetInFlight is { } running && MediaWorkKey.Of(running.Target.Row) == key) return false;
            if (!_deferredLegacyTargetKeys.Remove(key)) return true;
            for (LinkedListNode<DeferredLegacyTarget>? node = _deferredLegacyTargets.First; node != null; node = node.Next)
            {
                if (MediaWorkKey.Of(node.Value.Row) != key) continue;
                _deferredLegacyTargets.Remove(node);
                break;
            }
            return true;
        }
    }

    private async Task RunLegacyTargetLaneAsync()
    {
        while (true)
        {
            CancellationTokenSource? cancellation = null;
            try
            {
                LegacyTargetCheck? check = null;
                TimeSpan delay;
                lock (_stateLock)
                {
                    if (_stopping || _deferredLegacyTargets.First is not { } first)
                    {
                        if (_stopping) _deferredLegacyTargetKeys.Clear();
                        _legacyTargetLane = null;
                        return;
                    }
                    // A migration: the opt-in tray profile does not hold it (it only holds receipt renewals).
                    delay = _producerSuspended || !CanStartBackgroundLaneLocked(migration: true)
                        ? LegacyTargetLanePoll : CompletedMediaVerificationDelayLocked();
                    if (delay <= TimeSpan.Zero)
                    {
                        _deferredLegacyTargets.RemoveFirst();
                        _legacyTargetCheckActive = true;
                        // The key stays reserved until the row is decided, so an observation does not hash it meanwhile.
                        cancellation = CancellationTokenSource.CreateLinkedTokenSource(StoppingToken);
                        check = _legacyTargetInFlight = new LegacyTargetCheck(first.Value,
                            cancellation, CreateCompletionSource());
                    }
                }
                if (check == null)
                {
                    // A bounded timer, no wait on the schedule signals: each wait on them that timed out would leave its
                    // continuations on signals that may not fire for hours (idle queue, pause, tray). Changes that matter
                    // (release, rate, budget, idle downloads) are seen at the next poll.
                    try { await Task.Delay(delay < LegacyTargetLanePoll ? delay : LegacyTargetLanePoll, _timeProvider, StoppingToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested) { }
                    continue;
                }

                DeferredLegacyTarget next = check.Target;
                using IntegrityReadMeter.Scope measured = IntegrityReadMeter.Measure();
                bool retry = false;
                try { CheckDeferredLegacyTarget(next, check.Cancel.Token); }
                catch (ProducerSuspendedException) { retry = true; }
                // Stop, or an explicit confirmation took the row over (WithdrawDeferredLegacyTargets).
                catch (OperationCanceledException) when (check.Cancel.IsCancellationRequested) { }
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
                        if (retry && !_stopping && !check.Cancel.IsCancellationRequested) _deferredLegacyTargets.AddFirst(next);
                        else _deferredLegacyTargetKeys.Remove(MediaWorkKey.Of(next.Row));
                        // Only a measured file takes a slot of the shared rate and budget.
                        if (measured.Bytes > 0)
                        {
                            RecordCompletedMediaVerificationLocked(measured.Bytes);
                            if (PerformanceWorkCounters.IsSharedActive) PerformanceWorkCounters.Shared.AddLegacyTarget(measured.Bytes);
                        }
                        if (_scheduleTask != null) SignalScheduleLocked();
                    }
                    check.Done.TrySetResult();
                }
            }
            finally { cancellation?.Dispose(); }
        }
    }

    // Short enough that a release, a rate change or idle downloads are picked up promptly; one lock per poll.
    private static readonly TimeSpan LegacyTargetLanePoll = TimeSpan.FromSeconds(2);

    private void CheckDeferredLegacyTarget(DeferredLegacyTarget deferred, CancellationToken token)
    {
        if (_workStore is not { } store) return;
        WorkStateAccess access = WorkStateAccess.For(store);
        MediaWork row = deferred.Row;
        if (!WorkStateComparison.Equal(access.FindMedia(MediaWorkKey.Of(row)), row)) return;
        if (access.FindResource(row.ResourceUrl) is not { } owner || owner.Generation != row.Generation
            || owner.Intent == WorkIntent.Suppressed) return;
        MediaWork next = CheckStoredTarget(row, deferred.Root, deferred.ConfiguredPath, token, out _);
        if (next == row) return;
        // A withdrawal during the read wins; one after this point is resolved by the explicit pass from the journal.
        token.ThrowIfCancellationRequested();
        using (Transition transition = BeginTransition(executing: true))
            CommitStorageChecks(owner, deferred.Thread, deferred.Root, deferred.ConfiguredPath,
                [(row, next)], transition.Admission, token);
        _changes.Signal();
    }

    private void RecheckBoundLegacyTarget(DownloadItem item, MediaWork row, ProfileAdmissionToken? admission, CancellationToken token)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        string directory = TargetPath(item);
        // This generation already owns a volume for this exact path, independent of later settings changes.
        DownloadRootBinding bound = new(directory, row.TargetVolume!);
        MediaWork next = InspectOriginal(row, directory, bound, token, null, out _, out RegularProfileFileIdentity? mismatch) ?? UnconfirmedLegacyTarget(row, mismatch);
        using (EnterDurable(item, admission, continuation: true))
        {
            token.ThrowIfCancellationRequested();
            if (!CanRunDurableLocked(item, admission, row) || !access.TryCommitMedia(next, row, admission)) return;
        }
        if (next.RequiresTargetConfirmation && item.Thread is BaseThread thread)
            thread.MarkMediaPending(item.MediaIdentifier, item.DestinationPath, item.Variant);
    }

    private static bool IsUnderRoot(string path, string root) => Path.GetDirectoryName(path) is { } directory
        && ProfileSnapshot.PathComparer.Equals(path, Path.GetFullPath(path))
        && DownloadTargetGate.IsInside(directory, root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private MediaWork CheckStoredTarget(MediaWork row, DownloadRootBinding? root,
        string configuredPath, CancellationToken token, out bool missing, MediaStore.LegacyTargetManifest? manifest = null, bool classifyMissing = false)
    {
        missing = false;
        // An INT-R4 retry recorded the volume for this exact destination. It can prove this
        // row under the current configured root even when the profile predates root bindings.
        bool hasConfirmedRoot = root != null;
        if (root == null && !string.IsNullOrWhiteSpace(row.TargetVolume))
            root = new(configuredPath, row.TargetVolume);
        if (row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true && !classifyMissing) return row;
        RegularProfileFileIdentity? mismatch = null;
        string path = row.DestinationPath;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (root != null && directory != null && IsUnderRoot(path, root.Path) && (classifyMissing || File.Exists(path))
                && InspectOriginal(row, directory, root, token, manifest, out missing, out mismatch, hasConfirmedRoot) is { } saved)
                return saved;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return row.CanRecoverLegacyTarget ? UnconfirmedLegacyTarget(row, mismatch) : row;
    }

    private MediaWork? InspectOriginal(MediaWork row, string directory, DownloadRootBinding root, CancellationToken token,
        MediaStore.LegacyTargetManifest? manifest, out bool missing, out RegularProfileFileIdentity? mismatch, bool hasConfirmedRoot = false)
    {
        missing = false;
        mismatch = null;
        string path = row.DestinationPath;
        string? profile = (_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory;
        try
        {
            if (!hasConfirmedRoot && row.VerificationReceipt is { } receipt && receipt.Volume != root.Volume
                || !MediaStore.IsStorageTargetName(Path.GetFileName(path)) || ProfileSnapshot.FindLinkedEntry(path) != null
                || !Directory.Exists(root.Path) || _targets.ReadVolume(root.Path) != root.Volume
                || _targets.ReadVolume(directory) != root.Volume || LegacyTrashMediaAccess.IsReserved(profile, path)) return null;
            // Windows distinguishes a missing directory from a missing leaf in GetEntryAttributes.
            if (!Directory.Exists(directory) || !RegularProfileFile.TryGetEntryAttributes(path, out _))
            {
                missing = DownloadVolumeIdentity.FindExistingDirectory(directory) != null;
                return null;
            }
            if (_mediaStore.IdentifyLegacyOriginal(row, manifest, token, out mismatch) is not { } proof
                || ProfileSnapshot.FindLinkedEntry(path) != null || _targets.ReadVolume(directory) != root.Volume
                || RegularProfileFile.TryGetIdentity(path) != proof.File) return null;
            return row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded,
                LegacyTarget = new(proof.File, proof.Sha256, _timeProvider.GetUtcNow()), DueAt = null,
                ManualAttempt = false, Attempts = 0, ConsecutiveNotFound = 0, Failure = null, FailureReason = null,
                HttpStatus = null, ResumeReceipt = null, VerificationReceipt = null,
                LocalOriginal = row.LocalOriginal?.FileIdentity == proof.File ? row.LocalOriginal : null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException) { return null; }
    }

    // A refusal without a new measurement keeps an earlier mismatch; it only applies while that file is unchanged.
    private static MediaWork UnconfirmedLegacyTarget(MediaWork row, RegularProfileFileIdentity? mismatch = null) => row with
    {
        Status = MediaWorkStatus.NeedsIntervention, TargetVolume = null,
        LegacyTarget = new(null, row.LegacyTarget?.Sha256, null, mismatch ?? row.LegacyTarget?.Mismatch),
        DueAt = null
    };
}
