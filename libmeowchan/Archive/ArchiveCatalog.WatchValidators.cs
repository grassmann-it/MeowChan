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

    private const string ReadWatchValidatorsSql = """
        SELECT v.entity_tag, v.last_modified, v.provider_revision, v.captured_at
        FROM archive_watch_validators v JOIN archive_threads t USING(source, board, thread)
        WHERE v.source=$source AND v.board=$board AND v.thread=$thread
            AND v.url=$url AND t.url=$url AND v.generation=$generation AND v.representation=$representation
            AND t.capture_enabled=1 AND t.last_captured_at=v.captured_at;
        """;

    private const string WriteWatchValidatorsSql = """
        INSERT INTO archive_watch_validators
            (source,board,thread,url,generation,representation,captured_at,entity_tag,last_modified,provider_revision)
        SELECT source,board,thread,url,$generation,$representation,last_captured_at,$etag,$modified,$revision
        FROM archive_threads WHERE source=$source AND board=$board AND thread=$thread
            AND url=$url AND capture_enabled=1 AND last_captured_at=$captured
        ON CONFLICT(source,board,thread) DO UPDATE SET url=excluded.url,generation=excluded.generation,
            representation=excluded.representation,captured_at=excluded.captured_at,entity_tag=excluded.entity_tag,
            last_modified=excluded.last_modified,provider_revision=excluded.provider_revision;
        """;

    internal Task<(WatchHttpValidators? Validators, DateTimeOffset? CapturedAt)> ReadWatchValidatorsAsync(
        ResourceId id, string url, long generation, string representation, CancellationToken token)
        => ReadSessionAsync<(WatchHttpValidators?, DateTimeOffset?)>(session =>
        {
            using ProfileSqliteSession.PreparedCommandLease lease = session.RentPrepared(ReadWatchValidatorsSql, transaction: null, AddWatchValidatorKeyParameters);
            try
            {
                BindWatchValidatorKeyParameters(lease.Command, id, url, generation, representation);
                using SqliteDataReader row = lease.Command.ExecuteReader();
                if (!row.Read() || !TryReadDate(row.GetString(3), out DateTimeOffset capturedAt)) return default;
                string? entityTag = ReadNullableString(row, 0);
                DateTimeOffset? lastModified = TryReadDate(ReadNullableString(row, 1), out var modified) ? modified : null;
                WatchHttpValidators validators = new(WatchHttpValidators.ValidEntityTag(entityTag), lastModified,
                    ReadNullableString(row, 2));
                return validators.IsConditional ? (validators, capturedAt) : default;
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }, token);

    internal Task<bool> WriteWatchValidatorsAdmittedAsync(ProfileAdmissionToken admission,
        ResourceId id, string url, long generation, string representation, DateTimeOffset capturedAt,
        WatchHttpValidators validators, CancellationToken token)
        => WriteSessionAdmittedAsync(admission, (session, transaction) =>
        {
            using ProfileSqliteSession.PreparedCommandLease lease = session.RentPrepared(WriteWatchValidatorsSql, transaction, static command =>
            {
                AddWatchValidatorKeyParameters(command);
                command.Parameters.Add("$captured", SqliteType.Text);
                command.Parameters.Add("$etag", SqliteType.Text);
                command.Parameters.Add("$modified", SqliteType.Text);
                command.Parameters.Add("$revision", SqliteType.Text);
            });
            try
            {
                SqliteCommand command = lease.Command;
                BindWatchValidatorKeyParameters(command, id, url, generation, representation);
                command.Parameters[6].Value = ArchiveSql.Date(capturedAt);
                command.Parameters[7].Value = (object?)validators.EntityTag ?? DBNull.Value;
                command.Parameters[8].Value = validators.LastModified is { } modified ? ArchiveSql.Date(modified) : DBNull.Value;
                command.Parameters[9].Value = (object?)validators.ProviderRevision ?? DBNull.Value;
                return command.ExecuteNonQuery() != 0;
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }, token);

    private static string? ReadNullableString(SqliteDataReader row, int ordinal)
        => row.IsDBNull(ordinal) ? null : row.GetString(ordinal);

    private static bool TryReadDate(string? value, out DateTimeOffset result)
        => DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);

    private static void AddWatchValidatorKeyParameters(SqliteCommand command)
    {
        ArchiveSql.AddIdParameters(command);
        command.Parameters.Add("$url", SqliteType.Text);
        command.Parameters.Add("$generation", SqliteType.Integer);
        command.Parameters.Add("$representation", SqliteType.Text);
    }

    private static void BindWatchValidatorKeyParameters(SqliteCommand command, ResourceId id, string url,
        long generation, string representation)
    {
        ArchiveSql.BindIdParameters(command, id);
        command.Parameters[3].Value = url;
        command.Parameters[4].Value = generation;
        command.Parameters[5].Value = representation;
    }
}
