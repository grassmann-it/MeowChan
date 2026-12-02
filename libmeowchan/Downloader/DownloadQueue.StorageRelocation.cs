using System;
using System.Linq;

namespace MeowChan.Downloader;

public partial class DownloadQueue
{
    // Path-based admission/scheduler/publication fence. Work for the same
    // watch already bound to another root can continue throughout the switch.
    internal IDisposable? TryReserveStorageRelocation(string directory) =>
        TryReserveCleanupScope(new CleanupTargetReservation(this, [], [directory]));

    internal bool HasStorageRelocationTransfer(string directory)
    {
        CleanupTargetReservation scope = new(this, [], [directory]);
        lock (_stateLock) return CleanupItemsLocked().Any(scope.Matches);
    }
}
