using System.Collections.Generic;

namespace MeowChan.Downloader;

public partial class DownloadQueue
{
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
