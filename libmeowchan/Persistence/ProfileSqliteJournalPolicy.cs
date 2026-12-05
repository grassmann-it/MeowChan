using System;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

/// <summary>Primary-store acknowledgements use FULL, including when WAL is enabled on identified local storage.</summary>
internal static class ProfileSqliteJournalPolicy
{
    // Schema bootstrap may use a transient writer. If an existing file inherited WAL, validate the store
    // before changing its journal; unsupported or foreign schemas must not be rewritten by this policy.
    internal static void PrepareTransientWriter(SqliteConnection writer, ProfileStorageKind storage, Action validateExisting)
    {
        using SqliteCommand command = writer.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL";
        command.ExecuteNonQuery();
        if (storage == ProfileStorageKind.LocalFixed) return;
        command.CommandText = "PRAGMA journal_mode";
        if (!string.Equals(command.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase)) return;
        validateExisting();
        ProfileSqliteMaintenance.RequireRollbackJournal(writer);
    }

    internal static string ConfigureWriter(SqliteConnection writer, ProfileStorageKind storage)
    {
        // Set FULL before any journal operation, not just before the first application transaction.
        using SqliteCommand command = writer.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL";
        command.ExecuteNonQuery();
        if (storage == ProfileStorageKind.LocalFixed)
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            string? mode;
            try { mode = command.ExecuteScalar() as string; }
            catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
            {
                command.CommandText = "PRAGMA journal_mode";
                mode = command.ExecuteScalar() as string;
            }
            if (string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                command.CommandText = "PRAGMA wal_autocheckpoint=1000; PRAGMA journal_size_limit=67108864";
                command.ExecuteNonQuery();
                return "wal";
            }
        }

        // A successful Open is not proof that WAL is safe. Never publish a writer on these volumes
        // unless SQLite itself confirms that it left WAL (including when it inherited an old mode).
        ProfileSqliteMaintenance.RequireRollbackJournal(writer);
        return "delete";
    }
}
