using System;
using System.IO;
using System.Linq;
using MeowChan.Interfaces;

namespace MeowChan.Downloader;

public partial class DownloadQueue
{
    // Path-based admission/scheduler/publication fence. Work for the same
    // watch already bound to another root can continue throughout the switch.
    internal IDisposable? TryReserveStorageRelocation(string directory)
    {
        IDisposable? reservation = TryReserveArchiveCleanup([new ArchiveCleanupResource(
            new ResourceId("storage-relocation", "path", Guid.NewGuid().ToString("N")),
            string.Empty, [directory])]);
        if (reservation != null)
        {
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
            lock (_stateLock)
            {
                foreach (var owner in _verifiedMediaReceipts)
                {
                    foreach (var key in owner.Value.Where(receipt =>
                        receipt.Value.Stamp.OriginalPath.StartsWith(prefix, comparison)).Select(receipt => receipt.Key).ToArray())
                        owner.Value.Remove(key);
                }
            }
        }
        return reservation;
    }

    internal bool HasStorageRelocationTransfer(string directory)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string prefix = target + Path.DirectorySeparatorChar;
        bool Matches(string? path)
        {
            if (path == null) return false;
            string full = Path.GetFullPath(path);
            return string.Equals(full, target, comparison) || full.StartsWith(prefix, comparison);
        }
        lock (_stateLock) return CleanupItemsLocked().Any(item => Matches(item.DestinationPath) || Matches(item.LegacyPath));
    }
}
