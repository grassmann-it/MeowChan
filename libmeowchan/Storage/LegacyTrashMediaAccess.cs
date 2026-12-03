using System.IO;

namespace MeowChan.Storage;

// A recorded source name stays reserved throughout physical mutation, recovery and a confirmed purge.
// Only a completed restore releases the name. The retained manifest continues to identify the original.
internal sealed class LegacyTrashMediaUnavailableException(string path) : FileNotFoundException(
    "This original is reserved by the media trash. Restore a parked original there. Its previous download location stays reserved after a purge.", path);

internal static class LegacyTrashMediaAccess
{
    internal static bool IsReserved(string? profileDirectory, string path)
    {
        if (profileDirectory == null) return false;
        string original = Path.GetFullPath(path);
        // A copied profile cannot operate the original owner's trash. Its readers and writers still
        // honor every reserved filename recorded in its journal, including a previous owner's rows.
        return LegacyTrashService.ReadReservedPaths(profileDirectory, Path.GetDirectoryName(original)!).Contains(original);
    }

    internal static void RequireAvailable(string? profileDirectory, string path)
    {
        if (IsReserved(profileDirectory, path))
            throw new LegacyTrashMediaUnavailableException(path);
    }
}
