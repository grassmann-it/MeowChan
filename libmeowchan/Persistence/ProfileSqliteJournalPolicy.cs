using System;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>Primary-store writers use FULL on every volume. In WAL mode this syncs the log on every commit.</summary>
internal static class ProfileSqliteJournalPolicy
{
    // Schema bootstrap and maintenance retain the existing journal when possible. Check an inherited WAL's schema
    // before switching its mode. The session can enable WAL after bootstrap has accepted the store's schema.
    internal static SqliteConnection OpenTransientWriter(Func<SqliteConnection> open, ProfileStorageKind storage,
        Action<SqliteConnection> validateExisting, ProfileSqliteTuning? tuning = null) =>
        OpenWriter(open, storage, out _, validateExisting, tuning);

    internal static SqliteConnection OpenWriter(Func<SqliteConnection> open, ProfileStorageKind storage, out string mode,
        Action<SqliteConnection>? validateInherited = null, ProfileSqliteTuning? tuning = null)
    {
        try { return OpenConfigured(exclusiveRecovery: false, out mode); }
        catch (SqliteException error) when (CanRetryWithPrivateWalIndex(error))
        {
            return OpenConfigured(exclusiveRecovery: true, out mode);
        }

        SqliteConnection OpenConfigured(bool exclusiveRecovery, out string confirmedMode)
        {
            SqliteConnection writer = open();
            try
            {
                using SqliteCommand command = writer.CreateCommand();
                ConfigureRecovery(command, exclusiveRecovery);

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
                        ProfileSqliteTuning.ApplyWalCheckpointing(command, tuning);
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

    // Unlike a runtime writer this connection must never enable WAL or escape to the caller.
    internal static void RecoverToRollback(Func<SqliteConnection> open)
    {
        try { Recover(exclusiveRecovery: false); }
        catch (SqliteException error) when (CanRetryWithPrivateWalIndex(error))
        {
            Recover(exclusiveRecovery: true);
        }

        void Recover(bool exclusiveRecovery)
        {
            using SqliteConnection db = open();
            using SqliteCommand command = db.CreateCommand();
            ConfigureRecovery(command, exclusiveRecovery);
            // Read inherited WAL frames or replay a hot rollback journal before checking the checkpoint and mode.
            command.CommandText = "PRAGMA schema_version";
            _ = command.ExecuteScalar();
            ProfileSqliteMaintenance.RequireRollbackJournal(db);
        }
    }

    // Retry before the first database access on a fresh connection. EXCLUSIVE uses a private WAL index
    // only after obtaining SQLite's exclusive file lock; no sidecar is removed by application code.
    private static bool CanRetryWithPrivateWalIndex(SqliteException error) =>
        error.SqliteErrorCode is 8 or 14 // SQLITE_READONLY / SQLITE_CANTOPEN
        || error.SqliteExtendedErrorCode is 4618 or 4874 or 5130 or 5386; // SQLITE_IOERR_SHM*

    private static void ConfigureRecovery(SqliteCommand command, bool exclusiveRecovery)
    {
        if (exclusiveRecovery)
        {
            command.CommandText = "PRAGMA locking_mode=EXCLUSIVE";
            if (!string.Equals(command.ExecuteScalar() as string, "exclusive", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQLite did not enter EXCLUSIVE locking mode for recovery.");
        }
        command.CommandText = "PRAGMA synchronous=FULL";
        command.ExecuteNonQuery();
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
