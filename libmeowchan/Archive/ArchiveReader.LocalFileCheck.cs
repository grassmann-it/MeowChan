using System;
using System.Collections.Generic;
using System.Threading;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using System.Threading.Tasks;

namespace MeowChan.Archive;

internal sealed record ArchiveLocalFileCheckThread(ArchiveThreadSummary Summary,
    IReadOnlyList<string> Directories, IReadOnlyDictionary<string, ArchiveExportMediaRegistration> Registrations,
    IReadOnlyDictionary<AttachmentRevisionReference, string?> AttachmentRevisions,
    IReadOnlyList<CapturedAttachment> LegacyAttachments);

public sealed partial class ArchiveReader
{
    internal Task<IReadOnlyList<ResourceId>> SelectLocalFileCheckThreadsAsync(ResourceId scope, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Thread != null)
        {
            ArchiveValidation.ValidateId(scope);
            return Task.FromResult<IReadOnlyList<ResourceId>>([scope]);
        }

        return ReadAsync<IReadOnlyList<ResourceId>>((connection, transaction) =>
        {
            using var command = ArchiveSql.Command(connection, transaction, """
                SELECT thread FROM archive_threads WHERE source=$source AND board=$board ORDER BY thread
                """);
            command.Parameters.AddWithValue("$source", scope.Source);
            command.Parameters.AddWithValue("$board", scope.Board);
            using var rows = command.ExecuteReader();
            List<ResourceId> threads = new();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                threads.Add(new(scope.Source, scope.Board, rows.GetString(0)));
            }
            return threads;
        }, token);
    }

    internal Task<ArchiveLocalFileCheckThread?> ReadLocalFileCheckThreadAsync(ResourceId thread, CancellationToken token) =>
        ReadAsync((connection, transaction) => ReadLocalFileCheckThread(connection, transaction, thread, token), token);

    internal static ArchiveLocalFileCheckThread? ReadLocalFileCheckThread(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId thread, CancellationToken token, ProfileSqliteSession.SessionConnection? session = null, int? schemaVersion = null)
    {
        ArchiveThreadSummary? summary = ArchiveSql.ReadSummary(connection, transaction, thread, session);
        if (summary == null) return null;
        int version = schemaVersion ?? ArchiveSql.GetPragma(connection, "user_version", transaction);
        var directories = ArchiveSql.ReadMediaDirectories(connection, transaction, thread, session);
        var registrations = ArchiveSql.HasExportMediaRegistrationSchema(connection, transaction)
            ? ArchiveSql.ReadExportMediaRegistrations(connection, transaction, thread, token)
            : new Dictionary<string, ArchiveExportMediaRegistration>();

        Dictionary<AttachmentRevisionReference, string?> revisions = new();
        List<CapturedAttachment> legacyAttachments = new();
        // The archive claim is independent of the manifest. Request only attachment metadata
        // from this thread, without loading captured text or neighboring resources.
        string sql = """
            SELECT post,position,media_id,variant,url,expected_size,expected_md5
            """ + ArchiveSql.AttachmentIntegrityColumns(version) + """
             FROM archive_attachments WHERE source=$source AND board=$board AND thread=$thread AND media_id IS NOT NULL
            """;
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, sql, transaction, ArchiveSql.AddIdParameters);
        try
        {
            ArchiveSql.BindIdParameters(lease.Command, thread);
            using var rows = lease.Command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                int position = rows.GetInt32(1);
                string? sha256 = rows.IsDBNull(7) ? null : rows.GetString(7);
                if (!rows.IsDBNull(8))
                {
                    if (!revisions.TryAdd(new(thread, rows.GetString(0), position, rows.GetString(8)), sha256))
                        throw new System.IO.InvalidDataException("Duplicate archive attachment revision.");
                    continue;
                }

                if (registrations.Count > 0)
                    legacyAttachments.Add(new CapturedAttachment(position, rows.GetString(2), rows.GetString(3),
                        Url: rows.IsDBNull(4) ? null : rows.GetString(4), ExpectedSize: rows.IsDBNull(5) ? null : rows.GetInt64(5),
                        ExpectedMd5: rows.IsDBNull(6) ? null : rows.GetString(6))
                    {
                        ExpectedSha256 = sha256,
                        ExpectedSha1 = rows.IsDBNull(9) ? null : rows.GetString(9)
                    });
            }
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
        return new(summary, directories, registrations, revisions, legacyAttachments);
    }
}
