using System;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal enum ProfileSqliteDatabaseKind
{
    Generic,
    Archive,
    WorkState
}

internal enum ProfileSqliteConnectionRole
{
    SessionWriter,
    SessionReader,
    TransientQuery,
    TransientMaintenance
}

/// <summary>
/// Configurable SQLite memory and WAL-checkpoint tuning shared by every connection of one profile lease.
/// Durability stays unchanged: primary stores always run with <c>PRAGMA synchronous=FULL</c> (WAL on local volumes,
/// DELETE on network volumes). Thread-safe; changes apply live on the next operation of open session connections.
/// </summary>
internal sealed class ProfileSqliteTuning
{
    /// <summary>Per-connection page cache for persistent archive.db session connections (MiB). Default 4 MiB.</summary>
    internal const int DefaultArchiveCacheMiB = 4, MinimumArchiveCacheMiB = 1, MaximumArchiveCacheMiB = 64;

    /// <summary>Per-connection page cache for persistent work-state.sqlite session connections (MiB). Default 2 MiB.</summary>
    internal const int DefaultWorkCacheMiB = 2, MinimumWorkCacheMiB = 1, MaximumWorkCacheMiB = 32;

    /// <summary>
    /// Opt-in memory-mapped read window for persistent local session readers (MiB). Default 0 MiB (off) so Linux VmRSS/RssFile
    /// does not grow by mapped file pages and external file truncation cannot trigger SIGBUS. Always 0 on writers,
    /// transient connections, and network/removable storage.
    /// </summary>
    internal const int DefaultMmapMiB = 0, MinimumMmapMiB = 0, MaximumMmapMiB = 256;

    /// <summary>
    /// Target WAL size before automatic PASSIVE checkpoint (MiB). Converted to pages using each database's actual
    /// <c>PRAGMA page_size</c>, so 8 MiB yields 2048 pages on 4 KiB work-state.sqlite and 1024 pages on 8 KiB archive.db.
    /// </summary>
    internal const int DefaultWalCheckpointMiB = 8, MinimumWalCheckpointMiB = 1, MaximumWalCheckpointMiB = 64;

    /// <summary>
    /// New archive.db files use 8 KiB pages (reduces overflow fragmentation on HTML posts and FTS5 trigram blocks);
    /// existing databases keep their on-disk page size without forcing a startup VACUUM.
    /// </summary>
    internal const int ArchiveNewDatabasePageSizeBytes = 8192;

    /// <summary>
    /// New work-state.sqlite files use 4 KiB pages to minimize WAL write amplification on frequent single-row updates.
    /// </summary>
    internal const int WorkNewDatabasePageSizeBytes = 4096;

    /// <summary>Short-lived passive ArchiveReader connections cap their cache so concurrent readers do not multiply RAM.</summary>
    internal const int TransientArchiveQueryCacheCapKiB = 2048;

    /// <summary>Short-lived work-state.sqlite connections (bootstrap, prune, post-shutdown) stay lean.</summary>
    internal const int TransientWorkCacheCapKiB = 1024;

    /// <summary>Maintenance/migration/relocation connections keep a small page cache and spill temp B-trees to FILE.</summary>
    internal const int TransientMaintenanceCacheCapKiB = 1024;

    internal const long MinimumJournalSizeLimitBytes = 16L * 1024 * 1024;
    internal const long MaximumJournalSizeLimitBytes = 128L * 1024 * 1024;

    private int _archiveCacheMiB = DefaultArchiveCacheMiB;
    private int _workCacheMiB = DefaultWorkCacheMiB;
    private int _mmapMiB = DefaultMmapMiB;
    private int _walCheckpointMiB = DefaultWalCheckpointMiB;
    private long _version;

    /// <summary>Monotonic revision incremented whenever any setting changes; sessions compare it to reapply live.</summary>
    internal long Version => Interlocked.Read(ref _version);

    internal int ArchiveCacheMiB
    {
        get => Volatile.Read(ref _archiveCacheMiB);
        set
        {
            int validated = Checked(value, MinimumArchiveCacheMiB, MaximumArchiveCacheMiB, nameof(ArchiveCacheMiB));
            if (Interlocked.Exchange(ref _archiveCacheMiB, validated) != validated)
                Interlocked.Increment(ref _version);
        }
    }

    internal int WorkCacheMiB
    {
        get => Volatile.Read(ref _workCacheMiB);
        set
        {
            int validated = Checked(value, MinimumWorkCacheMiB, MaximumWorkCacheMiB, nameof(WorkCacheMiB));
            if (Interlocked.Exchange(ref _workCacheMiB, validated) != validated)
                Interlocked.Increment(ref _version);
        }
    }

    internal int MmapMiB
    {
        get => Volatile.Read(ref _mmapMiB);
        set
        {
            int validated = Checked(value, MinimumMmapMiB, MaximumMmapMiB, nameof(MmapMiB));
            if (Interlocked.Exchange(ref _mmapMiB, validated) != validated)
                Interlocked.Increment(ref _version);
        }
    }

    internal int WalCheckpointMiB
    {
        get => Volatile.Read(ref _walCheckpointMiB);
        set
        {
            int validated = Checked(value, MinimumWalCheckpointMiB, MaximumWalCheckpointMiB, nameof(WalCheckpointMiB));
            if (Interlocked.Exchange(ref _walCheckpointMiB, validated) != validated)
                Interlocked.Increment(ref _version);
        }
    }

    internal void Configure(int archiveCacheMiB, int workCacheMiB, int mmapMiB, int walCheckpointMiB)
    {
        int validArchive = Checked(archiveCacheMiB, MinimumArchiveCacheMiB, MaximumArchiveCacheMiB, nameof(archiveCacheMiB));
        int validWork = Checked(workCacheMiB, MinimumWorkCacheMiB, MaximumWorkCacheMiB, nameof(workCacheMiB));
        int validMmap = Checked(mmapMiB, MinimumMmapMiB, MaximumMmapMiB, nameof(mmapMiB));
        int validCheckpoint = Checked(walCheckpointMiB, MinimumWalCheckpointMiB, MaximumWalCheckpointMiB, nameof(walCheckpointMiB));

        bool changed = Interlocked.Exchange(ref _archiveCacheMiB, validArchive) != validArchive;
        changed |= Interlocked.Exchange(ref _workCacheMiB, validWork) != validWork;
        changed |= Interlocked.Exchange(ref _mmapMiB, validMmap) != validMmap;
        changed |= Interlocked.Exchange(ref _walCheckpointMiB, validCheckpoint) != validCheckpoint;
        if (changed) Interlocked.Increment(ref _version);
    }

    internal static ProfileSqliteDatabaseKind InferDatabaseKind(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ProfileSqliteDatabaseKind.Generic;
        string name = Path.GetFileName(path);
        if (string.Equals(name, "archive.db", StringComparison.OrdinalIgnoreCase))
            return ProfileSqliteDatabaseKind.Archive;
        if (string.Equals(name, "work-state.sqlite", StringComparison.OrdinalIgnoreCase))
            return ProfileSqliteDatabaseKind.WorkState;
        return ProfileSqliteDatabaseKind.Generic;
    }

    internal static int ResolveCacheKiB(ProfileSqliteDatabaseKind kind, ProfileSqliteConnectionRole role,
        ProfileSqliteTuning? tuning)
    {
        int archiveKiB = (tuning?.ArchiveCacheMiB ?? DefaultArchiveCacheMiB) * 1024;
        int workKiB = (tuning?.WorkCacheMiB ?? DefaultWorkCacheMiB) * 1024;
        return (kind, role) switch
        {
            (ProfileSqliteDatabaseKind.Archive, ProfileSqliteConnectionRole.SessionWriter or ProfileSqliteConnectionRole.SessionReader)
                => archiveKiB,
            (ProfileSqliteDatabaseKind.Archive, ProfileSqliteConnectionRole.TransientQuery)
                => Math.Min(archiveKiB, TransientArchiveQueryCacheCapKiB),
            (ProfileSqliteDatabaseKind.Archive, ProfileSqliteConnectionRole.TransientMaintenance)
                => Math.Min(archiveKiB, TransientMaintenanceCacheCapKiB),
            (ProfileSqliteDatabaseKind.WorkState, ProfileSqliteConnectionRole.SessionWriter or ProfileSqliteConnectionRole.SessionReader)
                => workKiB,
            (ProfileSqliteDatabaseKind.WorkState, ProfileSqliteConnectionRole.TransientQuery or ProfileSqliteConnectionRole.TransientMaintenance)
                => Math.Min(workKiB, TransientWorkCacheCapKiB),
            (_, ProfileSqliteConnectionRole.SessionWriter or ProfileSqliteConnectionRole.SessionReader)
                => DefaultWorkCacheMiB * 1024,
            _ => TransientMaintenanceCacheCapKiB,
        };
    }

    internal static long ResolveMmapBytes(ProfileSqliteConnectionRole role, ProfileStorageKind storage,
        ProfileSqliteTuning? tuning)
    {
        // SQLite uses mmap only for reads. Limiting opt-in mmap to the persistent local session reader avoids doubling
        // Linux RssFile across writer+reader, keeps short-lived connections free of map/unmap churn, and avoids SIGBUS
        // on network or removable volumes.
        if (role != ProfileSqliteConnectionRole.SessionReader
            || storage is ProfileStorageKind.Network or ProfileStorageKind.Removable)
            return 0L;
        int mmapMiB = tuning?.MmapMiB ?? DefaultMmapMiB;
        return mmapMiB <= 0 ? 0L : (long)mmapMiB * 1024L * 1024L;
    }

    internal static string ResolveTempStorePragma(ProfileSqliteConnectionRole role) =>
        role == ProfileSqliteConnectionRole.TransientMaintenance ? "FILE" : "MEMORY";

    internal static int ResolveNewDatabasePageSizeBytes(ProfileSqliteDatabaseKind kind) =>
        kind == ProfileSqliteDatabaseKind.Archive ? ArchiveNewDatabasePageSizeBytes : WorkNewDatabasePageSizeBytes;

    internal static int ComputeWalAutoCheckpointPages(int walCheckpointMiB, long pageSizeBytes)
    {
        long checkpointBytes = (long)Math.Clamp(walCheckpointMiB, MinimumWalCheckpointMiB, MaximumWalCheckpointMiB) * 1024L * 1024L;
        long effectivePageSize = pageSizeBytes >= 512L ? pageSizeBytes : WorkNewDatabasePageSizeBytes;
        return (int)Math.Clamp(checkpointBytes / effectivePageSize, 1L, int.MaxValue);
    }

    internal static long ComputeJournalSizeLimitBytes(int walCheckpointMiB)
    {
        long checkpointBytes = (long)Math.Clamp(walCheckpointMiB, MinimumWalCheckpointMiB, MaximumWalCheckpointMiB) * 1024L * 1024L;
        return Math.Clamp(checkpointBytes * 4L, MinimumJournalSizeLimitBytes, MaximumJournalSizeLimitBytes);
    }

    /// <summary>
    /// Applies connection-scoped tuning PRAGMAs (<c>cache_size</c>, <c>temp_store</c>, <c>mmap_size</c>).
    /// For writers opened through <see cref="ProfileSqliteJournalPolicy"/>, call this only after recovery/journal
    /// selection has succeeded: <c>PRAGMA cache_size</c> initializes the pager and must not precede EXCLUSIVE recovery.
    /// </summary>
    internal static bool ApplyConnectionPragmas(SqliteConnection connection, ProfileSqliteDatabaseKind kind,
        ProfileSqliteConnectionRole role, ProfileStorageKind storage, ProfileSqliteTuning? tuning)
    {
        int cacheKiB = ResolveCacheKiB(kind, role, tuning);
        string tempStore = ResolveTempStorePragma(role);
        long mmapBytes = ResolveMmapBytes(role, storage, tuning);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = FormattableString.Invariant(
            $"PRAGMA cache_size=-{cacheKiB}; PRAGMA temp_store={tempStore}; PRAGMA mmap_size={mmapBytes};");
        command.ExecuteNonQuery();
        return mmapBytes > 0;
    }

    internal static void ApplyWalCheckpointing(SqliteConnection connection, ProfileSqliteTuning? tuning)
    {
        using SqliteCommand command = connection.CreateCommand();
        ApplyWalCheckpointing(command, tuning);
    }

    internal static void ApplyWalCheckpointing(SqliteCommand command, ProfileSqliteTuning? tuning)
    {
        command.CommandText = "PRAGMA page_size";
        long pageSize = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        int checkpointMiB = tuning?.WalCheckpointMiB ?? DefaultWalCheckpointMiB;
        int pages = ComputeWalAutoCheckpointPages(checkpointMiB, pageSize);
        long journalLimit = ComputeJournalSizeLimitBytes(checkpointMiB);
        command.CommandText = FormattableString.Invariant(
            $"PRAGMA wal_autocheckpoint={pages}; PRAGMA journal_size_limit={journalLimit};");
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Sets the store-specific <c>PRAGMA page_size</c> only on a brand-new empty database (<c>page_count == 0</c>),
    /// before the first schema transaction starts. Existing databases keep their on-disk page size untouched.
    /// </summary>
    internal static void ApplyNewDatabasePageSizeIfEmpty(SqliteConnection connection, ProfileSqliteDatabaseKind kind)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA page_count";
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L) return;
        int pageSize = ResolveNewDatabasePageSizeBytes(kind);
        command.CommandText = FormattableString.Invariant($"PRAGMA page_size={pageSize};");
        command.ExecuteNonQuery();
    }

    internal static void ShrinkConnectionMemory(SqliteConnection connection, bool resetMmap)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = resetMmap ? "PRAGMA mmap_size=0; PRAGMA shrink_memory;" : "PRAGMA shrink_memory;";
        command.ExecuteNonQuery();
    }

    private static int Checked(int value, int minimum, int maximum, string paramName) =>
        value < minimum || value > maximum
            ? throw new ArgumentOutOfRangeException(paramName, $"SQLite tuning limit must be between {minimum} and {maximum}.")
            : value;
}
