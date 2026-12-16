using System;
using System.Collections.Concurrent;
using System.IO;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Storage;

/// <summary>
/// P53-PERF-V8 / P-020: admission, publish and verification ask the reservation journal again and again. A missing
/// journal is now answered by one lstat (no exception). An existing but empty journal (the state after Restore or
/// Empty) is remembered against a fingerprint of the database file identity, all three sidecar identities and a
/// process-local mutation epoch. Any difference, any sidecar, an unavailable identity or a non-empty journal means
/// doubt: the caller reads SQLite afresh exactly as before. Only the "no reservation at all" answer is ever reused.
/// </summary>
internal sealed partial class LegacyTrashStore
{
    private static readonly ConcurrentDictionary<string, long> MutationEpochs = new(LegacyTrashReservations.Paths);
    private static readonly ConcurrentDictionary<string, ReservationFingerprint> KnownEmpty = new(LegacyTrashReservations.Paths);

    internal readonly record struct ReservationFingerprint(long Epoch, RegularProfileFileIdentity Database);

    internal readonly record struct PreviewReservationState(long Epoch, RegularProfileFileIdentity? Database,
        RegularProfileFileIdentity? Wal, RegularProfileFileIdentity? Journal);

    // Used around a worker's reservation check when publishing an already verified preview on the UI.
    internal static PreviewReservationState ReadPreviewReservationState(string databasePath)
    {
        MutationEpochs.TryGetValue(databasePath, out long epoch);
        RegularProfileFileIdentity? database = RegularProfileFile.TryGetIdentity(databasePath);
        return new(epoch, database, database == null ? null : RegularProfileFile.TryGetIdentity(databasePath + "-wal"),
            database == null ? null : RegularProfileFile.TryGetIdentity(databasePath + "-journal"));
    }

    /// <summary>Test seam: number of times the static reservation readers opened SQLite on the current thread.</summary>
    [ThreadStatic] internal static int ReservationDatabaseOpensOnThread;

    /// <summary>
    /// Called before and after every journal mutation of this process. The second bump ensures a reader that
    /// started during the mutation cannot publish its (possibly pre-commit) empty result.
    /// </summary>
    internal static void AdvanceMutationEpoch(string databasePath)
    {
        string key = Path.GetFullPath(databasePath);
        MutationEpochs.AddOrUpdate(key, 1, static (_, epoch) => epoch + 1);
        KnownEmpty.TryRemove(key, out _);
    }

    /// <summary>Drops every remembered state, e.g. after a profile copy or an external repair.</summary>
    internal static void ForgetReservationStates() => KnownEmpty.Clear();

    private static ReservationFingerprint? CaptureReservationFingerprint(string databasePath)
    {
        string key = Path.GetFullPath(databasePath);
        long epoch = MutationEpochs.TryGetValue(key, out long value) ? value : 0;
        if (RegularProfileFile.TryGetIdentity(key) is not { } database) return null;
        // A rollback journal, WAL or shared-memory file means a transaction may be (or was) in flight.
        foreach (string suffix in new[] { "-journal", "-wal", "-shm" })
            if (RegularProfileFile.TryGetEntryAttributes(key + suffix, out _)) return null;
        return new(epoch, database);
    }

    private static bool IsKnownEmpty(string databasePath, out ReservationFingerprint? fingerprint)
    {
        fingerprint = CaptureReservationFingerprint(databasePath);
        return fingerprint is { } current && KnownEmpty.TryGetValue(Path.GetFullPath(databasePath), out var known)
            && known == current;
    }

    private static void RememberEmpty(string databasePath, ReservationFingerprint? before)
    {
        if (before is not { } captured) return;
        // Re-check after the read: an external writer or a mutation of this process voids the observation.
        if (CaptureReservationFingerprint(databasePath) != captured) return;
        KnownEmpty[Path.GetFullPath(databasePath)] = captured;
    }

    /// <summary>
    /// Opens the reservation journal for the static readers or returns null when it is absent, unbound or
    /// verified empty. A non-null connection always holds at least one row.
    /// </summary>
    private static SqliteConnection? OpenReservations(string profileDirectory)
    {
        string path = Path.Combine(ProfileLease.NormalizeDirectory(profileDirectory), FileName);
        if (IsKnownEmpty(path, out var fingerprint)) return null;
        ReservationDatabaseOpensOnThread++;
        SqliteConnection? db = null;
        try
        {
            db = Open(path, migrate: false, readOnly: true, out _);
            if (db == null) return null;
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "SELECT 1 FROM legacy_trash LIMIT 1";
            if (command.ExecuteScalar() != null)
            {
                SqliteConnection result = db;
                db = null;
                return result;
            }
        }
        finally { db?.Dispose(); }
        RememberEmpty(path, fingerprint);
        return null;
    }
}
