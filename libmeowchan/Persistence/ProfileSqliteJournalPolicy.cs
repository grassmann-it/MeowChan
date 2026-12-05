using System;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>Primary-store writers use FULL on every volume. In WAL mode this syncs the log on every commit.</summary>
internal static class ProfileSqliteJournalPolicy
{
    // Schema bootstrap and maintenance retain the existing journal when possible. Check an inherited WAL's schema
    // before switching its mode. The session can enable WAL after bootstrap has accepted the store's schema.
    internal static SqliteConnection OpenTransientWriter(Func<SqliteConnection> open, ProfileStorageKind storage,
        Action<SqliteConnection> validateExisting) => OpenWriter(open, storage, out _, validateExisting);

    internal static SqliteConnection OpenWriter(Func<SqliteConnection> open, ProfileStorageKind storage, out string mode,
        Action<SqliteConnection>? validateInherited = null)
    {
        try { return OpenConfigured(exclusiveRecovery: false, out mode); }
        catch (SqliteException error) when (error.SqliteErrorCode is 8 or 14 // SQLITE_READONLY / SQLITE_CANTOPEN
            || error.SqliteExtendedErrorCode is 4618 or 4874 or 5130 or 5386) // SQLITE_IOERR_SHM*
        {
            // SQLite can persist the WAL mode before it tries to open the WAL index. A fresh connection can
            // recover and checkpoint using a private index once it has the exclusive database file lock.
            // If that fails, propagate the error and keep any uncheckpointed WAL intact.
            return OpenConfigured(exclusiveRecovery: true, out mode);
        }

        SqliteConnection OpenConfigured(bool exclusiveRecovery, out string confirmedMode)
        {
            SqliteConnection writer = open();
            try
            {
                using SqliteCommand command = writer.CreateCommand();
                if (exclusiveRecovery)
                {
                    command.CommandText = "PRAGMA locking_mode=EXCLUSIVE";
                    command.ExecuteNonQuery();
                }
                command.CommandText = "PRAGMA synchronous=FULL";
                command.ExecuteNonQuery();

                command.CommandText = "PRAGMA journal_mode";
                string? currentMode = command.ExecuteScalar() as string;
                bool wal = IsWal(currentMode);
                if (wal) validateInherited?.Invoke(writer);

                if (!exclusiveRecovery && storage != ProfileStorageKind.Network)
                {
                    if (!wal && validateInherited == null) wal = RequestWal(command);
                    if (wal)
                    {
                        // A returned "wal" confirms the switch. Starting a write transaction also exercises WAL
                        // opening and the shared-memory write lock before the connection is handed to the caller.
                        using (SqliteTransaction probe = writer.BeginTransaction(deferred: false)) probe.Rollback();
                        command.CommandText = "PRAGMA wal_autocheckpoint=1000; PRAGMA journal_size_limit=67108864";
                        command.ExecuteNonQuery();
                        confirmedMode = "wal";
                        return writer;
                    }
                }

                if (exclusiveRecovery || validateInherited == null || currentMode != "delete")
                    ProfileSqliteMaintenance.RequireRollbackJournal(writer);
                if (exclusiveRecovery)
                {
                    // SQLite releases the exclusive file lock on the next database access in NORMAL mode.
                    command.CommandText = "PRAGMA locking_mode=NORMAL; PRAGMA user_version";
                    command.ExecuteNonQuery();
                }
                confirmedMode = "delete";
                return writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }
    }

    private static bool RequestWal(SqliteCommand command)
    {
        command.CommandText = "PRAGMA journal_mode=WAL";
        try { return IsWal(command.ExecuteScalar() as string); }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6) // SQLITE_BUSY / SQLITE_LOCKED
        {
            command.CommandText = "PRAGMA journal_mode";
            return IsWal(command.ExecuteScalar() as string);
        }
    }

    private static bool IsWal(string? mode) => string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase);
}
