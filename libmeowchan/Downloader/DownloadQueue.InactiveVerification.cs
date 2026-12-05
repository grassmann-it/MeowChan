namespace MeowChan.Downloader;

using MeowChan.Boards.Base;
using MeowChan.Interfaces;
using MeowChan.Persistence;

public partial class DownloadQueue
{
    private volatile bool _checkInactiveMediaOnlyOnChange = true;

    // Use the existing idle lane's pause, tray, producer and download-priority rules for inventory too.
    internal bool CanRunMediaInventory
    {
        get
        {
            lock (_stateLock)
                return !_stopping && !_producerSuspended && !_producerClosed && CanStartCompletedMediaVerificationLocked;
        }
    }

    /// <summary>True when no media transfer is active, pending or waiting for admission.</summary>
    internal bool IsTransferIdle
    {
        get
        {
            lock (_stateLock)
                return _activeDownloads == 0 && _pendingDownloads.Count == 0 && _admissionWaiters.Count == 0;
        }
    }

    internal bool CheckInactiveMediaOnlyOnChange
    {
        get => _checkInactiveMediaOnlyOnChange;
        set => _checkInactiveMediaOnlyOnChange = value;
    }

    internal static bool CanRenewWatchedMedia(IThread thread, WorkIntent intent, ThreadSourceStateValue source,
        bool archiveOnce, bool ended)
        => intent == WorkIntent.Watching && source == ThreadSourceStateValue.Active && !archiveOnce && !ended
            && thread.SourceState == ThreadSourceState.Active
            && thread.Activity is not (ThreadActivity.SourceUnavailable or ThreadActivity.Stopped or ThreadActivity.NotFound)
            && thread.LastCheckFailure == null
            && (thread is not BaseThread monitored || monitored.HasRunningMonitor);

    private bool CanRenewCompletedMedia(IThread thread, WorkResource owner)
        => !CheckInactiveMediaOnlyOnChange || CanRenewWatchedMedia(thread, owner.Intent, owner.Source,
            owner.ArchiveOnce, owner.EndObservedAt != null);

    private bool CanRenewCompletedMedia(IThread thread)
    {
        WorkResource? owner;
        lock (_stateLock) _workOwners.TryGetValue(thread, out owner);
        return owner != null && CanRenewCompletedMedia(thread, owner);
    }
}
