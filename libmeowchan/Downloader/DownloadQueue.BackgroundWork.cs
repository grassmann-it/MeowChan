using System;
using System.Collections.Generic;
using System.Threading;

namespace MeowChan.Downloader;

public partial class DownloadQueue
{
    internal const int CompletedMediaVerificationBacklogMinimum = 64;
    internal const int CompletedMediaVerificationBacklogDefault = 4_096;
    internal const int CompletedMediaVerificationBacklogMaximum = 1_000_000;
    // The schedule always has room for this many minutes of rechecks at the configured rate, so that rate stays
    // honoured between two checks of a watch (the adaptive recheck interval ends at 15 minutes by default).
    private const int CompletedMediaVerificationBacklogMinutes = 30;

    private int _completedMediaVerificationBacklog = CompletedMediaVerificationBacklogDefault;
    private long _completedMediaVerificationsLeftToNextCheck;

    /// <summary>
    /// A setting. Every check of a watch proposes each saved file without a fresh receipt for a background recheck,
    /// and each proposal keeps its download descriptor and journal row until its turn. The lane rechecks only a few
    /// files per minute, so a large profile parked tens of thousands of proposals for hours and every schedule pass
    /// walked all of them. While the schedule holds this many entries, a watch that still polls keeps its further
    /// proposals for its next check, which makes them again. A watch that no longer polls is always accepted, and
    /// retries and repairs are never limited.
    /// </summary>
    internal int CompletedMediaVerificationBacklog
    {
        get { lock (_stateLock) return _completedMediaVerificationBacklog; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, CompletedMediaVerificationBacklogMinimum);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, CompletedMediaVerificationBacklogMaximum);
            lock (_stateLock) _completedMediaVerificationBacklog = value;
        }
    }

    /// <summary>Recheck proposals left to the next check of their watch because the schedule was full (tests, diagnostics).</summary>
    internal long CompletedMediaVerificationsLeftToNextCheck => Interlocked.Read(ref _completedMediaVerificationsLeftToNextCheck);

    /// <summary>Entries the schedule holds: waiting retries and waiting rechecks (tests, diagnostics).</summary>
    internal int ScheduledWorkCount { get { lock (_stateLock) return _scheduled.Count; } }

    // Caller holds _stateLock.
    private bool CompletedMediaVerificationBacklogFullLocked => _scheduled.Count >= Math.Max(_completedMediaVerificationBacklog,
        _completedMediaVerificationsPerMinute * CompletedMediaVerificationBacklogMinutes);

    private bool _deferCompletedMediaVerification;

    /// <summary>
    /// True while the shell is hidden in the tray or minimized. Completed-media verification re-reads whole files to
    /// renew their integrity receipts; that is maintenance, not a download, so it waits until the window is visible
    /// again. The work stays scheduled and catches up on release; the configured per-minute rate still applies.
    /// </summary>
    internal bool DeferCompletedMediaVerification
    {
        get { lock (_stateLock) return _deferCompletedMediaVerification; }
        set
        {
            List<QueuedDownload>? ready = null;
            lock (_stateLock)
            {
                if (_deferCompletedMediaVerification == value) return;
                _deferCompletedMediaVerification = value;
                // A verification can already be in the pending list when the window hides; releasing the flag must
                // dispatch it even if no schedule pass is running (for example after an idle queue).
                if (!value && !_stopping) ready = ReserveWorkersLocked();
                // A waiting schedule pass wakes at once and picks the verification, or parks without it.
                if (_scheduleTask != null) SignalScheduleLocked();
            }
            if (ready is { Count: > 0 }) StartWorkers(ready);
            if (ready != null) _changes.Signal();
        }
    }
}
