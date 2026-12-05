using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal sealed record ArchivedMediaStorage(string Directory, string? Volume);

public sealed partial class WorkStateStore
{
    // A compact media-location receipt, independent of executable work
    // generations. An empty volume records presence without granting authority.
    private const string ArchiveDeletionStorageSchema = """
        CREATE TABLE IF NOT EXISTS work_archive_media_storage(
            resource_url TEXT NOT NULL, source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
            directory TEXT NOT NULL, volume TEXT NOT NULL,
            PRIMARY KEY(resource_url,source,board,thread,directory,volume)
        ) WITHOUT ROWID;
        """;

    internal IReadOnlyList<ArchivedMediaStorage> ReadArchivedMediaStorage(string url, ResourceId id, CancellationToken token) =>
        _lease.RunExclusive<IReadOnlyList<ArchivedMediaStorage>>(() =>
        {
            token.ThrowIfCancellationRequested();
            _lease.EnsureDirectoryIdentity();
            ProfileSnapshot.CheckProfileEntry(_databasePath);
            using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = """
                SELECT DISTINCT directory,volume FROM work_archive_media_storage
                WHERE resource_url=$url AND (source='' OR (source=$source AND board=$board AND thread=$thread))
                """;
            command.Parameters.AddWithValue("$url", url);
            command.Parameters.AddWithValue("$source", id.Source);
            command.Parameters.AddWithValue("$board", id.Board);
            command.Parameters.AddWithValue("$thread", id.Thread!);
            using SqliteDataReader rows = command.ExecuteReader();
            List<ArchivedMediaStorage> result = new();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0), volume = rows.GetString(1);
                if (!Path.IsPathFullyQualified(path))
                    throw new InvalidDataException("A saved archive storage directory is invalid.");
                result.Add(new(path, volume.Length == 0 ? null : volume));
            }
            return result.AsReadOnly();
        });

    private static void RememberArchiveMediaStorage(SqliteConnection db, SqliteTransaction transaction,
        string url, long generation)
    {
        // Materialize first: the inserts below use the same connection, which cannot
        // run a second command while the receipt reader is still open.
        foreach (MediaWork media in EnumerateCompletedArchiveReceipts(db, transaction, url, generation, CancellationToken.None).ToList())
        {
            ResourceId[] threads = media.AttachmentReferences.Select(reference => reference.Resource).Distinct().Take(2).ToArray();
            if (threads.Length > 1) continue;
            ResourceId? owner = threads.SingleOrDefault();
            RecordDirectory(media.DestinationPath, media.TargetVolume);
            if (media.LegacyPath is { } legacy) RecordDirectory(legacy, null);

            void RecordDirectory(string file, string? volume)
            {
                if (!Path.IsPathFullyQualified(file) || Path.GetDirectoryName(file) is not { } directory) return;
                using SqliteCommand command = db.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO work_archive_media_storage(resource_url,source,board,thread,directory,volume)
                    VALUES($url,$source,$board,$thread,$directory,$volume) ON CONFLICT DO NOTHING
                    """;
                command.Parameters.AddWithValue("$url", url);
                command.Parameters.AddWithValue("$source", owner?.Source ?? "");
                command.Parameters.AddWithValue("$board", owner?.Board ?? "");
                command.Parameters.AddWithValue("$thread", owner?.Thread ?? "");
                command.Parameters.AddWithValue("$directory", Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
                command.Parameters.AddWithValue("$volume", volume ?? "");
                command.ExecuteNonQuery();
            }
        }
    }
}
