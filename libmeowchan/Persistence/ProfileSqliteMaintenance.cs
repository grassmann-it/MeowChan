using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>
/// Brings the profile databases that use a write-ahead log while open (archive.db, work-state.sqlite) back to single
/// files before anything copies or inspects them read-only. A clean shutdown already leaves single files; a hard crash
/// can leave a non-empty -wal with committed transactions that a read-only connection cannot fold back in.
/// </summary>
internal static class ProfileSqliteMaintenance
{
    internal static readonly string[] WalDatabases = ["archive.db", "work-state.sqlite"];

    /// <summary>
    /// Before a profile copy: the live sessions of <paramref name="active"/> are checkpointed and closed, then a log left
    /// by a crash is folded in (<paramref name="recover"/>) or, for a source that must not change, refused.
    /// </summary>
    internal static void PrepareProfileCopy(string profile, bool recover, ProfileLease? active = null)
    {
        active?.QuiesceDatabaseSessions();
        if (recover)
        {
            RecoverAfterCrashIfNeeded(profile);
            return;
        }
        foreach (string name in WalDatabases)
        {
            string path = Path.Combine(profile, name);
            if (HasLog(path))
                throw new InvalidDataException($"Open the profile to recover '{name}' before copying it.");
        }
    }

    /// <summary>
    /// Checkpoints a WAL or lets SQLite replay a hot rollback journal before inspecting the owned copy.
    /// Only an ordinary SQLite database is opened for recovery.
    /// </summary>
    internal static void RecoverAfterCrashIfNeeded(string profile)
    {
        foreach (string name in WalDatabases)
        {
            string path = Path.Combine(profile, name);
            bool wal = HasLog(path);
            if (!wal && !HasRollbackHeader(path + "-journal")) continue;
            foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
                ProfileSnapshot.CheckProfileEntry(path + suffix);
            if (!IsSqliteFile(path))
                throw new InvalidDataException($"'{name}' has a recovery journal but is not a SQLite database.");
            using (SqliteConnection db = new(new SqliteConnectionStringBuilder
                   { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
            {
                db.Open();
                using SqliteCommand command = db.CreateCommand();
                if (!wal)
                {
                    // In a 1.1.x rollback journal, spilled pages can contain uncommitted changes.
                    // A read on the writable working copy lets SQLite roll them back before read-only inspection.
                    command.CommandText = "PRAGMA schema_version";
                    _ = command.ExecuteScalar();
                    continue;
                }
                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                using (SqliteDataReader result = command.ExecuteReader())
                {
                    // busy, frames in the log, frames checkpointed: everything must be in the database now.
                    if (!result.Read() || result.GetInt64(0) != 0 || result.GetInt64(1) >= 0 && result.GetInt64(1) != result.GetInt64(2))
                        throw new IOException($"The write-ahead log of '{name}' could not be checkpointed.");
                }
                command.CommandText = "PRAGMA journal_mode=DELETE";
                if (!string.Equals(command.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"'{name}' is still in use and could not leave its write-ahead log.");
            }
            if (HasLog(path))
                throw new IOException($"The write-ahead log of '{name}' is still present.");
        }
    }

    private static bool HasRollbackHeader(string journal)
    {
        if (!RegularProfileFile.TryGetEntryAttributes(journal, out _)) return false;
        ProfileSnapshot.CheckProfileEntry(journal);
        using FileStream stream = RegularProfileFile.OpenRead(journal);
        ReadOnlySpan<byte> magic = [0xd9, 0xd5, 0x05, 0xf9, 0x20, 0xa1, 0x63, 0xd7];
        Span<byte> header = stackalloc byte[8];
        return stream.Length > 512 && stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
            && header.SequenceEqual(magic);
    }

    private static bool HasLog(string path)
    {
        try
        {
            var attributes = RegularProfileFile.GetEntryAttributes(path + "-wal");
            if ((attributes & FileAttributes.ReparsePoint) != 0) ProfileSnapshot.CheckProfileEntry(path + "-wal");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsSqliteFile(string path)
    {
        try
        {
            using FileStream stream = RegularProfileFile.OpenRead(path);
            Span<byte> header = stackalloc byte[16];
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (FileNotFoundException) { return false; }
    }
}
