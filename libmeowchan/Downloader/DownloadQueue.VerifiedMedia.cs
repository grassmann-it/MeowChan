namespace MeowChan.Downloader;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Boards.Base;
using MeowChan.Persistence;
using MeowChan.Storage;

public partial class DownloadQueue
{
    internal const int CompletedMediaVerificationMinHours = 1;
    internal const int CompletedMediaVerificationDefaultHours = 72;
    internal const int CompletedMediaVerificationMaxHours = 30 * 24;
    internal const int CompletedMediaVerificationsMinPerMinute = 1;
    internal const int CompletedMediaVerificationsDefaultPerMinute = 60;
    internal const int CompletedMediaVerificationsMaxPerMinute = 600;

    private int _completedMediaVerificationHours = CompletedMediaVerificationDefaultHours;
    internal int CompletedMediaVerificationHours
    {
        get => Volatile.Read(ref _completedMediaVerificationHours);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationMinHours);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationMaxHours);
            Volatile.Write(ref _completedMediaVerificationHours, value);
        }
    }

    private int _completedMediaVerificationsPerMinute = CompletedMediaVerificationsDefaultPerMinute;
    private long? _lastCompletedMediaVerification;
    internal int CompletedMediaVerificationsPerMinute
    {
        get { lock (_stateLock) return _completedMediaVerificationsPerMinute; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationsMinPerMinute);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationsMaxPerMinute);
            lock (_stateLock)
            {
                _completedMediaVerificationsPerMinute = value;
                if (_scheduleTask != null) SignalScheduleLocked();
            }
        }
    }

    internal const int CompletedMediaVerificationReadMinMiBPerMinute = 1;
    internal const int CompletedMediaVerificationReadDefaultMiBPerMinute = 64;
    internal const int CompletedMediaVerificationReadMaxMiBPerMinute = 256;

    private int _completedMediaVerificationReadMiBPerMinute = CompletedMediaVerificationReadDefaultMiBPerMinute;
    private long _lastCompletedMediaVerificationBytes;
    private long _completedMediaVerificationCountTotal;
    private long _completedMediaVerificationBytesTotal;
    private int _scheduledVerificationRoundDone;
    private int _lastVerificationRoundTotal;
    private bool _scheduledVerificationRoundActive;
    private readonly BandwidthLimiter _verificationReadLimit;
    private static long VerificationBytesPerSecond(int miBPerMinute) => ((long)miBPerMinute << 20) / 60;

    internal IntegrityReadMeter.Scope MeasureVerificationReads() => IntegrityReadMeter.Measure(_verificationReadLimit);

    internal IntegrityReadMeter.Scope MeasureCompletedMediaReads(bool migration) =>
        IntegrityReadMeter.Measure(_verificationReadLimit, migration ? MediaReadLane.Legacy : MediaReadLane.Receipt);

    internal const int CompletedMediaVerificationStartDelayMinSeconds = 0;
    internal const int CompletedMediaVerificationStartDelayDefaultSeconds = 180;
    internal const int CompletedMediaVerificationStartDelayMaxSeconds = 3_600;

    // Zero in the library (tests and embedders recheck at once); the desktop host applies the setting.
    private TimeSpan _completedMediaVerificationStartDelay;

    /// <summary>
    /// A setting: how long after this queue was created (the start of the session) the background recheck lane stays
    /// idle. Restore, the first checks of all watches, the journal and the archive already read most in the first
    /// minutes; rechecks proposed meanwhile stay scheduled and start afterwards at the configured rate and budget.
    /// Downloads, repairs and retries are not delayed.
    /// </summary>
    internal TimeSpan CompletedMediaVerificationStartDelay
    {
        get { lock (_stateLock) return _completedMediaVerificationStartDelay; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromSeconds(CompletedMediaVerificationStartDelayMinSeconds));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromSeconds(CompletedMediaVerificationStartDelayMaxSeconds));
            lock (_stateLock)
            {
                _completedMediaVerificationStartDelay = value;
                if (_scheduleTask != null) SignalScheduleLocked();
            }
        }
    }

    /// <summary>
    /// Shared budget for integrity reads in MiB per minute. Each read block spends budget as the file is measured.
    /// </summary>
    internal int CompletedMediaVerificationReadMiBPerMinute
    {
        get { lock (_stateLock) return _completedMediaVerificationReadMiBPerMinute; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationReadMinMiBPerMinute);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationReadMaxMiBPerMinute);
            lock (_stateLock)
            {
                _completedMediaVerificationReadMiBPerMinute = value;
                _verificationReadLimit.UpdateMaxBytesPerSecond(VerificationBytesPerSecond(value));
                if (_scheduleTask != null) SignalScheduleLocked();
            }
        }
    }

    // Called with the resource fence and after the authoritative owner's generation and intent were checked.
    private bool HasVerifiedMediaReceipt(DownloadItem item, WorkResource owner, MediaWork saved, DateTimeOffset now,
        out bool repairNeeded)
    {
        repairNeeded = false;
        if (saved.VerificationReceipt is not { Stamp: { } stamp } receipt || saved.CommittedAssetId == null
            || saved.CommittedAssetId != stamp.AssetId || saved.TargetVolume == null || receipt.Volume != saved.TargetVolume)
        {
            // Absence of the nominal file, or a size no restore accepts, is enough to prioritize a repair, never to
            // attest the file. Without a receipt (macOS, network, FUSE and whole-second filesystems, Windows without a
            // USN journal) a truncated or extended original would otherwise wait for the throttled background lane.
            repairNeeded = RegularProfileFile.TryGetIdentity(item.DestinationPath) is not { } file
                || saved.ExpectedSize is long size && file.Size != size;
            return false;
        }
        lock (_stateLock)
            if (!ItemOwnerCurrentLocked(item, owner)) return false;

        string directory = TargetPath(item);
        string path = stamp.OriginalPath;
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)
            || !ProfileSnapshot.PathComparer.Equals(Path.GetDirectoryName(path), directory)
            || _targets.ReadVolume(directory) != receipt.Volume
            || LegacyTrashMediaAccess.IsReserved(item.ContentProfileLease?.ProfileDirectory, path))
            return false;
        // A receipt can stop matching after a remount or while another process has the file open.
        // An existing original of the recorded size still needs a budgeted verification.
        bool matches = stamp.Matches(_mediaStore.FindVerifiedManifest(item), out repairNeeded);
        if (repairNeeded && RegularProfileFile.TryGetIdentity(path) is { } current && current.Size == stamp.File.Size)
            repairNeeded = false;
        if (!matches || !receipt.IsFresh(now, CompletedMediaVerificationHours)) return false;
        if (item.Thread is BaseThread thread && !thread.IsMediaDownloaded(item.MediaIdentifier, item.Variant, item.DestinationPath))
            thread.MarkMediaAsDownloaded(item.MediaIdentifier, item.DestinationPath, item.Variant);
        return true;
    }

    // The local reuse locator is not a hash-skipping receipt. Preserve it using the file
    // actually hashed by the restore, even on filesystems without a durable change sequence.
    private static LocalOriginalReceipt? RetainedLocalOriginal(MediaWork previous, MediaCommitResult committed)
    {
        if (!committed.Reused || previous.LocalOriginal is not { } receipt || previous.CommittedAssetId != committed.AssetId
            || !string.Equals(receipt.Sha256, committed.Sha256, StringComparison.OrdinalIgnoreCase)
            || receipt.FileIdentity.Size != committed.Length
            || !string.Equals(receipt.Name, Path.GetFileName(committed.Path), StringComparison.Ordinal))
            return null;
        return committed.MeasuredFile == receipt.FileIdentity ? receipt : null;
    }

    private void ScheduleCompletedMediaVerification(DownloadItem item, WorkResource owner, MediaWork row, JobIdentity key,
        bool migration = false)
    {
        // A watch that still polls proposes its unverified files again at its next check. Only such a proposal may
        // be left out while the schedule is full; a finished or one-time watch would not come back with it.
        bool proposesAgain = owner.Source == ThreadSourceStateValue.Active && !owner.ArchiveOnce;
        lock (_stateLock)
        {
            if (!ItemOwnerCurrentLocked(item, owner) || _jobs.ContainsKey(key)) return;
            if (_scheduled.TryGetValue(key, out ScheduledWork? scheduled) && scheduled.Work == row) return;
            if (scheduled == null && proposesAgain && CompletedMediaVerificationBacklogFullLocked)
            {
                _completedMediaVerificationsLeftToNextCheck++;
                return;
            }
            if (!_scheduledVerificationRoundActive)
            {
                _scheduledVerificationRoundDone = 0;
                _scheduledVerificationRoundActive = true;
            }
            _scheduled[key] = new ScheduledWork(item, row, VerifyCompleted: true, Migration: migration);
            SignalScheduleLocked();
        }
    }

    private bool CanStartCompletedMediaVerificationLocked => CanStartBackgroundLaneLocked(migration: false);

    // The background lane runs while downloads are idle. The opt-in tray profile holds receipt renewals only; migrations
    // (deferred legacy targets, first binding of new evidence) keep running there at the same rate and budget.
    private bool CanStartBackgroundLaneLocked(bool migration) =>
        !_paused && (migration || !_deferCompletedMediaVerification) && !_legacyTargetCheckActive
        && _activeDownloads == 0 && _pendingDownloads.Count == 0 && _admissionWaiters.Count == 0
        && _reservedExternalAdmissions == 0 && _reservedSuccessors == 0
        && !_interruptedDownloads.Any(job => job.Verification != null || !IsTargetBlocked(job.Item, job.FullTransferDemand));

    private TimeSpan CompletedMediaVerificationDelayLocked()
    {
        TimeSpan pace = _lastCompletedMediaVerification is long last
            ? CompletedMediaVerificationSpacing(_completedMediaVerificationsPerMinute, _completedMediaVerificationReadMiBPerMinute,
                _lastCompletedMediaVerificationBytes) - _timeProvider.GetElapsedTime(last)
            : TimeSpan.Zero;
        TimeSpan grace = _completedMediaVerificationStartDelay - _timeProvider.GetElapsedTime(_createdAt);
        return grace > pace ? grace : pace;
    }

    /// <summary>Time until the background recheck lane may start its next file (tests, diagnostics).</summary>
    internal TimeSpan CompletedMediaVerificationDelay
    {
        get { lock (_stateLock) return CompletedMediaVerificationDelayLocked(); }
    }

    /// <summary>
    /// The longest pause the read budget may impose after one file. A single large video at a small budget would otherwise
    /// hold the whole lane, and the deferred legacy targets with it, for hours (2 GiB at 1 MiB per minute: 34 hours).
    /// </summary>
    internal static readonly TimeSpan CompletedMediaVerificationMaxReadPause = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The pause after one recheck before the next may start: the slot of the file rate, or the time the read budget needs
    /// for the bytes the last recheck read (at most <see cref="CompletedMediaVerificationMaxReadPause"/>), whichever is
    /// longer. Without a file version for the receipt (macOS, network, FUSE and whole-second filesystems, files held open
    /// by a writer, Windows volumes without a USN journal) no receipt is kept, so the lane rereads those saved files around
    /// the clock; the file rate alone then let a few large videos read hundreds of MiB per minute.
    /// </summary>
    internal static TimeSpan CompletedMediaVerificationSpacing(int filesPerMinute, int readMiBPerMinute, long lastBytes)
    {
        long byFiles = (TimeSpan.TicksPerMinute + filesPerMinute - 1) / filesPerMinute;
        double byBytes = Math.Ceiling(Math.Max(0L, lastBytes) * (double)TimeSpan.TicksPerMinute
            / (readMiBPerMinute * (double)(1L << 20)));
        return TimeSpan.FromTicks(Math.Max(byFiles, (long)Math.Min(byBytes, CompletedMediaVerificationMaxReadPause.Ticks)));
    }

    // Caller holds _stateLock. Bytes are what the finished recheck actually read from disk (zero if it never got to read).
    private void RecordCompletedMediaVerificationLocked(long bytesRead, long startedAt)
    {
        // Time already spent throttling this file counts towards its slot.
        long positiveBytes = Math.Max(0L, bytesRead);
        _lastCompletedMediaVerification = startedAt;
        _lastCompletedMediaVerificationBytes = positiveBytes;
        _completedMediaVerificationCountTotal++;
        _completedMediaVerificationBytesTotal += positiveBytes;
        if (_scheduledVerificationRoundActive) _scheduledVerificationRoundDone++;
    }

    /// <summary>
    /// Point-in-time snapshot of background verification/recheck queues, receipt round progress and byte budget.
    /// Read only on demand by the Performance tab (never on hot download paths).
    /// </summary>
    internal VerificationDiagnosticsSnapshot GetVerificationDiagnostics()
    {
        int sessionVerified = SessionVerifiedOriginalCount;
        long leftToNextCheck = Interlocked.Read(ref _completedMediaVerificationsLeftToNextCheck);
        lock (_stateLock)
        {
            int pendingScheduled = 0;
            foreach (ScheduledWork work in _scheduled.Values)
                if (work.VerifyCompleted) pendingScheduled++;

            int pendingProvisional = _provisionalRenewals.Count;
            int pendingLegacy = _deferredLegacyTargetKeys.Count;

            if (pendingScheduled == 0 && _scheduledVerificationRoundActive)
            {
                _lastVerificationRoundTotal = Math.Max(_lastVerificationRoundTotal, _scheduledVerificationRoundDone);
                _scheduledVerificationRoundActive = false;
            }

            int roundDone;
            int roundTotal;
            if (pendingLegacy > 0)
            {
                roundDone = Math.Max(0, _legacyTotal - pendingLegacy);
                roundTotal = Math.Max(_legacyTotal, roundDone);
                _lastVerificationRoundTotal = Math.Max(_lastVerificationRoundTotal, roundTotal);
            }
            else if (pendingProvisional > 0)
            {
                roundDone = _provisionalRenewalRoundDone;
                roundTotal = roundDone + pendingProvisional;
                _lastVerificationRoundTotal = Math.Max(_lastVerificationRoundTotal, roundTotal);
            }
            else if (pendingScheduled > 0)
            {
                roundDone = _scheduledVerificationRoundDone;
                roundTotal = roundDone + pendingScheduled;
                _lastVerificationRoundTotal = Math.Max(_lastVerificationRoundTotal, roundTotal);
            }
            else
            {
                roundDone = _lastVerificationRoundTotal;
                roundTotal = _lastVerificationRoundTotal;
            }

            TimeSpan rawDelay = CompletedMediaVerificationDelayLocked();
            TimeSpan nextDelay = rawDelay > TimeSpan.Zero ? rawDelay : TimeSpan.Zero;
            return new VerificationDiagnosticsSnapshot(
                PendingScheduledVerifications: pendingScheduled,
                PendingProvisionalRenewals: pendingProvisional,
                PendingLegacyTargets: pendingLegacy,
                LeftToNextCheck: leftToNextCheck,
                RoundDone: roundDone,
                RoundTotal: roundTotal,
                CompletedSessionVerifications: _completedMediaVerificationCountTotal,
                CompletedSessionBytes: _completedMediaVerificationBytesTotal,
                ReadBudgetMiBPerMinute: _completedMediaVerificationReadMiBPerMinute,
                FilesPerMinuteLimit: _completedMediaVerificationsPerMinute,
                NextDelay: nextDelay,
                DeferredInTray: _deferCompletedMediaVerification,
                Paused: _paused,
                SessionVerifiedOriginals: sessionVerified);
        }
    }

    private async Task TryStartCompletedMediaVerificationAsync(ScheduledWork scheduled)
    {
        DownloadItem item = scheduled.Item;
        using Transition transition = await EnterDurableAsync(item, cancellationToken: StoppingToken).ConfigureAwait(false);
        if (!scheduled.Migration && !CanRenewCompletedMedia(item.Thread)
            || !PrepareQueueProfile(ref item, transition.Admission, out _, scheduled: true)
            || !CanRunDurableLocked(item, transition.Admission, scheduled.Work))
        {
            ReleaseScheduledWork(scheduled);
            return;
        }

        if (!TryEnqueuePrepared(item, Prepare(item), out bool busy, fromWaiter: false,
                admission: transition.Admission, verification: scheduled) && !busy)
            ReleaseScheduledWork(scheduled);
    }
}

/// <summary>Snapshot of background verification/recheck queues, receipt round progress and byte budget.</summary>
internal readonly record struct VerificationDiagnosticsSnapshot(
    int PendingScheduledVerifications,
    int PendingProvisionalRenewals,
    int PendingLegacyTargets,
    long LeftToNextCheck,
    int RoundDone,
    int RoundTotal,
    long CompletedSessionVerifications,
    long CompletedSessionBytes,
    int ReadBudgetMiBPerMinute,
    int FilesPerMinuteLimit,
    TimeSpan NextDelay,
    bool DeferredInTray,
    bool Paused,
    int SessionVerifiedOriginals)
{
    internal int PendingTotal => PendingScheduledVerifications + PendingProvisionalRenewals + PendingLegacyTargets;
}
