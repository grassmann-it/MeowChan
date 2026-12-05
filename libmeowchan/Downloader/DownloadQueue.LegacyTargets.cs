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
    /// <summary>
    /// Confirms the saved targets of migrated completions (restore and an explicit confirmation from the settings). A
    /// file already measured as not matching its row is not hashed again while it is unchanged: the same bytes cannot
    /// match the same row, so it stays for intervention; a retry of the row clears the measurement. While
    /// <see cref="DeferLegacyTargetChecks"/> is set the rows that need a read wait for the background lane instead.
    /// </summary>
    internal void RestoreLegacyTargets(WorkResource owner, IThread? thread, IReadOnlyList<MediaWork> media, DownloadRootBinding? root,
        ProfileAdmissionToken? admission, CancellationToken token)
    {
        if (DeferLegacyTargets(thread, media, root, out IReadOnlyList<MediaWork> decideNow)) media = decideNow;
        else if (WithdrawDeferredLegacyTargets(media) is { } raced && _workStore is { } store)
        {
            // The lane may have committed its measurement of this row before it saw the withdrawal: decide the
            // current journal row, so this pass neither loses its compare-and-swap nor repeats an old-root result.
            WorkStateAccess access = WorkStateAccess.For(store);
            media = media.Select(row => MediaWorkKey.Of(row) == raced ? access.FindMedia(raced) : row)
                .OfType<MediaWork>().ToArray();
        }
        if (media.Count == 0) return;
        List<(MediaWork Old, MediaWork Next)>? changes = null;
        var manifest = new MediaStore.LegacyTargetManifest();
        foreach (MediaWork row in media)
        {
            if (!row.CanRecoverLegacyTarget) continue;
            if (row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true) continue;
            token.ThrowIfCancellationRequested();
            MediaWork next = CheckLegacyTarget(row, owner, thread, root, token, out _, manifest);
            if (next != row) (changes ??= new()).Add((row, next));
        }
        if (changes != null) CommitLegacyTargets(changes, admission);
    }

    // All rows came from one owner's snapshot. Validate the generation and exact old
    // payloads at publication. No file reads under a SQLite write transaction.
    private void CommitLegacyTargets(List<(MediaWork Old, MediaWork Next)> changes, ProfileAdmissionToken? admission)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        using var fence = access.Enter(changes[0].Old.ResourceUrl);
        if (store is WorkStateStore sqlite && admission != null)
            sqlite.CommitLegacyTargets(changes, admission);
        else
            foreach (var (old, next) in changes) access.TryCommitMedia(next, old, admission);
    }

    private sealed record DeferredLegacyTarget(IThread? Thread, MediaWork Row, DownloadRootBinding? Root);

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
    private bool DeferLegacyTargets(IThread? thread, IReadOnlyList<MediaWork> media, DownloadRootBinding? root,
        out IReadOnlyList<MediaWork> decideNow)
    {
        decideNow = [];
        lock (_stateLock)
            if (!_deferLegacyTargetChecks) return false;
        List<MediaWork> now = [];
        List<DeferredLegacyTarget> rows = [];
        foreach (MediaWork row in media)
        {
            if (!row.CanRecoverLegacyTarget || row.LegacyTarget?.IsKnownMismatch(row.DestinationPath) == true) continue;
            if (LegacyTargetNeedsNoRead(row)) now.Add(row);
            else rows.Add(new DeferredLegacyTarget(thread, row, root));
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
                long measured = 0;
                bool retry = false;
                try { measured = CheckDeferredLegacyTarget(next, check.Cancel.Token); }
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
                        if (measured > 0)
                        {
                            RecordCompletedMediaVerificationLocked(measured);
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

    // Returns the bytes measured (zero when the row was decided without reading its file).
    private long CheckDeferredLegacyTarget(DeferredLegacyTarget deferred, CancellationToken token)
    {
        if (_workStore is not { } store) return 0;
        WorkStateAccess access = WorkStateAccess.For(store);
        MediaWork row = deferred.Row;
        if (!WorkStateComparison.Equal(access.FindMedia(MediaWorkKey.Of(row)), row)) return 0;
        if (access.FindResource(row.ResourceUrl) is not { } owner || owner.Generation != row.Generation
            || owner.Intent == WorkIntent.Suppressed) return 0;
        MediaWork next = CheckLegacyTarget(row, owner, deferred.Thread, deferred.Root, token, out long measured);
        if (next == row) return measured;
        // A withdrawal during the read wins; one after this point is resolved by the explicit pass from the journal.
        token.ThrowIfCancellationRequested();
        using (Transition transition = BeginTransition(executing: true))
            CommitLegacyTargets([(row, next)], transition.Admission);
        _changes.Signal();
        return measured;
    }

    private void RecheckBoundLegacyTarget(DownloadItem item, MediaWork row, ProfileAdmissionToken? admission, CancellationToken token)
    {
        IWorkStateStore store = _workStore!;
        WorkStateAccess access = WorkStateAccess.For(store);
        string directory = TargetPath(item);
        // This generation already owns a volume for this exact path, independent of later settings changes.
        DownloadRootBinding bound = new(directory, row.TargetVolume!);
        MediaWork next = CheckOriginalOnVolume(row, directory, bound, token, out _);
        using (EnterDurable(item, admission, continuation: true))
        {
            token.ThrowIfCancellationRequested();
            if (!CanRunDurableLocked(item, admission, row) || !access.TryCommitMedia(next, row, admission)) return;
        }
        if (next.RequiresTargetConfirmation && item.Thread is BaseThread thread)
            thread.MarkMediaPending(item.MediaIdentifier, item.DestinationPath, item.Variant);
    }

    private MediaWork CheckLegacyTarget(MediaWork row, WorkResource owner, IThread? thread, DownloadRootBinding? root,
        CancellationToken token, out long measuredBytes, MediaStore.LegacyTargetManifest? manifest = null)
    {
        measuredBytes = 0;
        string path = row.DestinationPath;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (root != null && !string.IsNullOrWhiteSpace(root.Volume) && directory != null
                && ProfileSnapshot.PathComparer.Equals(path, Path.GetFullPath(path))
                && DownloadTargetGate.IsInside(directory, root.Path, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && (ProfileSnapshot.PathComparer.Equals(ProfileLease.NormalizeDirectory(owner.OutputRoot), root.Path)
                    || thread != null && ProfileSnapshot.PathComparer.Equals(StorageLayout.FindThreadRoot(directory, thread), root.Path)))
            {
                try { return CheckOriginalOnVolume(row, directory, root, token, out measuredBytes, manifest); }
                finally
                {
                    if (measuredBytes > 0 && PerformanceWorkCounters.IsSharedActive)
                        PerformanceWorkCounters.Shared.AddLegacyTarget(measuredBytes);
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        return UnconfirmedLegacyTarget(row);
    }

    private MediaWork CheckOriginalOnVolume(MediaWork row, string directory, DownloadRootBinding root, CancellationToken token,
        out long measuredBytes, MediaStore.LegacyTargetManifest? manifest = null)
    {
        measuredBytes = 0;
        string path = row.DestinationPath;
        string? profile = (_boundProfileLease ?? (_workStore as WorkStateStore)?.ProfileLease)?.ProfileDirectory;
        RegularProfileFileIdentity? mismatch = null;
        try
        {
            (RegularProfileFileIdentity File, string Sha256)? proof = null;
            if ((row.VerificationReceipt == null || row.VerificationReceipt.Volume == root.Volume)
                && ProfileSnapshot.FindLinkedEntry(path) == null && !LegacyTrashMediaAccess.IsReserved(profile, path)
                && _targets.ReadVolume(root.Path) == root.Volume && _targets.ReadVolume(directory) == root.Volume)
            {
                proof = _mediaStore.IdentifyLegacyOriginal(row, manifest, token, out mismatch);
                measuredBytes = proof?.File.Size ?? mismatch?.Size ?? 0;
            }
            if (proof is { } found
                && ProfileSnapshot.FindLinkedEntry(path) == null && _targets.ReadVolume(directory) == root.Volume
                && RegularProfileFile.TryGetIdentity(path) == found.File)
                return row with { TargetVolume = root.Volume, Status = MediaWorkStatus.Succeeded,
                    LegacyTarget = new(found.File, found.Sha256, _timeProvider.GetUtcNow()), DueAt = null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException)
        {
            // An inaccessible or ambiguous saved target remains available for explicit confirmation.
        }
        return UnconfirmedLegacyTarget(row, mismatch);
    }

    // A refusal without a new measurement keeps an earlier mismatch; it only applies while that file is unchanged.
    private static MediaWork UnconfirmedLegacyTarget(MediaWork row, RegularProfileFileIdentity? mismatch = null) => row with
    {
        Status = MediaWorkStatus.NeedsIntervention, TargetVolume = null,
        LegacyTarget = new(null, row.LegacyTarget?.Sha256, null, mismatch ?? row.LegacyTarget?.Mismatch),
        DueAt = null
    };
}
