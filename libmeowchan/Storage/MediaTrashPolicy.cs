using System;
using System.Collections.Generic;
using System.Linq;

namespace MeowChan.Storage;

internal readonly record struct MediaTrashPolicy(int Days, int GiB, int WarningPercent)
{
    internal const int DefaultDays = 30, MinDays = 0, MaxDays = 365;
    internal const int DefaultGiB = 20, MinGiB = 1, MaxGiB = 1024;
    internal const int DefaultWarning = 80, MinWarning = 1, MaxWarning = 100;

    internal long Capacity => GiB * 1024L * 1024 * 1024;
    internal bool WarnsAt(long bytes) => bytes >= Capacity * WarningPercent / 100;

    internal static long Size(IEnumerable<LegacyTrashEntry> entries) =>
        entries.Aggregate(0L, (total, entry) =>
            total + Math.Min(entry.Snapshot.Evidence.Length, long.MaxValue - total));

    internal bool CanAdd(long bytes, long used) => bytes <= Capacity - used;

    internal bool IsExpired(LegacyTrashEntry entry, DateTimeOffset now) =>
        Days > 0 && entry.Phase == LegacyTrashPhase.Parked && entry.DeletedAt <= now.AddDays(-Days);
}

internal sealed class MediaTrashCapacityException() : System.IO.IOException("The media trash capacity would be exceeded.");
