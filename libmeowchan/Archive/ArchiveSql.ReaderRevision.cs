using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    // P-043: the live reader's poll. One primary-key lookup of the thread revision, without the
    // correlated post COUNT of SummaryColumns and without reading posts. Every write that changes
    // what the reader shows (capture, title, capture switch, source state, media merges) bumps it.
    internal const string ReaderThreadRevisionSql =
        "SELECT revision FROM archive_threads WHERE source=$source AND board=$board AND thread=$thread";

    /// <summary>The thread's revision, or null when the thread is no longer in the catalog.</summary>
    internal static long? ReadReaderThreadRevision(SqliteConnection connection, SqliteTransaction? transaction, ResourceId id)
    {
        using SqliteCommand command = Command(connection, transaction, ReaderThreadRevisionSql);
        AddId(command, id);
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
