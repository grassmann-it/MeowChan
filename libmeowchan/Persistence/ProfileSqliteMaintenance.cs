using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>
/// Brings the profile databases that use a write-ahead log while open (archive.db, work-state.sqlite) back to single
/// files before a copy. A crash or a foreign reader present during shutdown can leave a WAL with committed
/// transactions that a read-only connection cannot fold back in.
/// </summary>
internal static class ProfileSqliteMaintenance
{
    internal static readonly string[] WalDatabases = ["archive.db", "work-state.sqlite"];

    /// <summary>
    /// Prepare a copy under the caller's database drain (or source locks for an offline copy).
    /// A live session has already been checkpointed and closed by the drain.
    /// </summary>
    internal static void PrepareProfileCopy(string profile, bool recover, bool preserveRollbackJournal = false)
    {
        if (recover) RecoverAfterCrashIfNeeded(profile);
        foreach (string name in WalDatabases)
        {
            string path = Path.Combine(profile, name);
            // An upgrade keeps the legacy rollback journal verbatim and replays it only on the working copy.
            if (HasEntry(path + "-wal") || HasEntry(path + "-shm") ||
                !preserveRollbackJournal && HasEntry(path + "-journal"))
                throw new InvalidDataException($"Open the profile to recover '{name}' before copying it.");
            if (preserveRollbackJournal) ProfileSnapshot.CheckProfileEntry(path + "-journal");
        }
    }

    /// <summary>
    /// Checkpoints an inherited WAL or lets SQLite replay a hot rollback journal before inspection. A WAL-mode
    /// header alone also needs recovery: the first read-only open might otherwise need to create a WAL index.
    /// The caller owns the profile and holds its database drain, or is operating on an unpublished private copy.
    /// </summary>
    internal static void RecoverAfterCrashIfNeeded(string profile)
    {
        foreach (string name in WalDatabases)
        {
            string path = Path.Combine(profile, name);
            ProfileSnapshot.CheckProfileEntry(path);
            bool hasLog = HasEntry(path + "-wal");
            bool hotRollback = !hasLog && HasRollbackHeader(path + "-journal");
            var (sqlite, walHeader) = ReadHeader(path);
            if (!sqlite && (hasLog || hotRollback))
                throw new InvalidDataException($"'{name}' has a recovery journal but is not a SQLite database.");
            if (hasLog) RequireWalHeader(path, walHeader);
            if (!hasLog && !hotRollback && !walHeader) continue;
            foreach (string suffix in new[] { "-journal", "-wal", "-shm" })
                ProfileSnapshot.CheckProfileEntry(path + suffix);
            ProfileSqliteJournalPolicy.RecoverToRollback(() => OpenRecoveryConnection(path));
            // Do not delete sidecars ourselves. A remaining WAL is ambiguous, but a left-behind index
            // alone is not used by SQLite after verified DELETE mode. Copy still refuses any sidecar.
            if (HasEntry(path + "-wal") || hotRollback && HasRollbackHeader(path + "-journal"))
                throw new IOException($"A recovery journal of '{name}' is still present.");
        }
    }

    // Before bootstrap opens an owned file, reject a sidecar SQLite cannot safely associate with it.
    internal static void CheckInheritedWal(string path)
    {
        if (HasEntry(path + "-wal"))
        {
            foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
                ProfileSnapshot.CheckProfileEntry(path + suffix);
            RequireWalHeader(path, ReadHeader(path).Wal);
        }
    }

    private static void RequireWalHeader(string path, bool walHeader)
    {
        // SQLite may discard a WAL beside a rollback-mode header during open. Do not give it an unproven pair.
        if (!walHeader)
            throw new InvalidDataException($"'{Path.GetFileName(path)}' has a write-ahead log but no WAL-mode header.");
    }

    private static SqliteConnection OpenRecoveryConnection(string path)
    {
        SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5 }.ToString());
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal static void RequireRollbackJournal(SqliteConnection db)
    {
        string name = Path.GetFileName(db.DataSource);
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL";
        command.ExecuteNonQuery();
        try
        {
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            using (SqliteDataReader result = command.ExecuteReader())
            {
                // A successful truncation has no frames left; (-1,-1) means there was no WAL to checkpoint.
                if (!result.Read() || result.GetInt64(0) != 0 || result.GetInt64(1) != result.GetInt64(2)
                    || result.GetInt64(1) is not (0 or -1))
                    throw new IOException($"The write-ahead log of '{name}' could not be checkpointed.");
            }
            command.CommandText = "PRAGMA journal_mode=DELETE";
            if (!string.Equals(command.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"'{name}' is still in use and could not enter the DELETE journal mode.");
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
        {
            throw new IOException($"'{name}' is still in use and could not enter the DELETE journal mode.", error);
        }
    }

    private static bool HasRollbackHeader(string journal)
    {
        if (!HasEntry(journal)) return false;
        ProfileSnapshot.CheckProfileEntry(journal);
        using FileStream stream = RegularProfileFile.OpenRead(journal);
        ReadOnlySpan<byte> magic = [0xd9, 0xd5, 0x05, 0xf9, 0x20, 0xa1, 0x63, 0xd7];
        Span<byte> header = stackalloc byte[8];
        return stream.Length > 512 && stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
            && header.SequenceEqual(magic);
    }

    private static bool HasEntry(string path)
    {
        try
        {
            _ = RegularProfileFile.GetEntryAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static (bool Sqlite, bool Wal) ReadHeader(string path)
    {
        try
        {
            using FileStream stream = RegularProfileFile.OpenSqliteRead(path);
            Span<byte> header = stackalloc byte[20];
            int bytes = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            bool sqlite = bytes >= 16 && header[..16].SequenceEqual("SQLite format 3\0"u8);
            return (sqlite, sqlite && bytes == header.Length && (header[18] == 2 || header[19] == 2));
        }
        catch (FileNotFoundException) { return default; }
    }
}
