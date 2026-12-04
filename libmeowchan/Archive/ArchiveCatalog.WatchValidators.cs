using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

public sealed partial class ArchiveCatalog
{
    private static void EnsureWatchValidatorSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS archive_watch_validators (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
                url TEXT NOT NULL, generation INTEGER NOT NULL, representation TEXT NOT NULL,
                captured_at TEXT NOT NULL, entity_tag TEXT, last_modified TEXT, provider_revision TEXT,
                PRIMARY KEY(source,board,thread),
                FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread) ON DELETE CASCADE);
            """);
        command.ExecuteNonQuery();
    }

    internal Task<(WatchHttpValidators? Validators, DateTimeOffset? CapturedAt)> ReadWatchValidatorsAsync(
        ResourceId id, string url, long generation, string representation, CancellationToken token)
        => ReadAsync<(WatchHttpValidators?, DateTimeOffset?)>(connection =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, null, """
                SELECT v.entity_tag, v.last_modified, v.provider_revision, v.captured_at
                FROM archive_watch_validators v JOIN archive_threads t USING(source, board, thread)
                WHERE v.source=$source AND v.board=$board AND v.thread=$thread
                    AND v.url=$url AND t.url=$url AND v.generation=$generation AND v.representation=$representation
                    AND t.capture_enabled=1 AND t.last_captured_at=v.captured_at;
                """);
            AddWatchValidatorKey(command, id, url, generation, representation);
            using SqliteDataReader row = command.ExecuteReader();
            if (!row.Read() || !TryReadDate(row.GetString(3), out DateTimeOffset capturedAt)) return default;
            string? entityTag = ReadNullableString(row, 0);
            DateTimeOffset? lastModified = TryReadDate(ReadNullableString(row, 1), out var modified) ? modified : null;
            WatchHttpValidators validators = new(WatchHttpValidators.ValidEntityTag(entityTag), lastModified,
                ReadNullableString(row, 2));
            return validators.IsConditional ? (validators, capturedAt) : default;
        }, token);

    internal Task<bool> WriteWatchValidatorsAdmittedAsync(ProfileAdmissionToken admission,
        ResourceId id, string url, long generation, string representation, DateTimeOffset capturedAt,
        WatchHttpValidators validators, CancellationToken token)
        => WriteAdmittedAsync(admission, (connection, transaction) =>
        {
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
                INSERT INTO archive_watch_validators
                    (source,board,thread,url,generation,representation,captured_at,entity_tag,last_modified,provider_revision)
                SELECT source,board,thread,url,$generation,$representation,last_captured_at,$etag,$modified,$revision
                FROM archive_threads WHERE source=$source AND board=$board AND thread=$thread
                    AND url=$url AND capture_enabled=1 AND last_captured_at=$captured
                ON CONFLICT(source,board,thread) DO UPDATE SET url=excluded.url,generation=excluded.generation,
                    representation=excluded.representation,captured_at=excluded.captured_at,entity_tag=excluded.entity_tag,
                    last_modified=excluded.last_modified,provider_revision=excluded.provider_revision;
                """);
            AddWatchValidatorKey(command, id, url, generation, representation);
            command.Parameters.AddWithValue("$captured", ArchiveSql.Date(capturedAt));
            command.Parameters.AddWithValue("$etag", (object?)validators.EntityTag ?? DBNull.Value);
            command.Parameters.AddWithValue("$modified", validators.LastModified is { } modified ? ArchiveSql.Date(modified) : DBNull.Value);
            command.Parameters.AddWithValue("$revision", (object?)validators.ProviderRevision ?? DBNull.Value);
            return command.ExecuteNonQuery() != 0;
        }, token);

    private static string? ReadNullableString(SqliteDataReader row, int ordinal)
        => row.IsDBNull(ordinal) ? null : row.GetString(ordinal);

    private static bool TryReadDate(string? value, out DateTimeOffset result)
        => DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);

    private static void AddWatchValidatorKey(SqliteCommand command, ResourceId id, string url, long generation,
        string representation)
    {
        ArchiveSql.AddId(command, id);
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$generation", generation);
        command.Parameters.AddWithValue("$representation", representation);
    }
}
