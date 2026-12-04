using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

public sealed partial class WorkStateStore
{
    // The existing resource_url, generation key prefix limits this query to the selected archived thread.
    // These are receipts for already completed files only. No generation becomes runnable again.
    internal IReadOnlyList<MediaWork> ReadCompletedArchiveReceipts(string url, CancellationToken token) =>
        _lease.RunExclusive<IReadOnlyList<MediaWork>>(() =>
        {
            token.ThrowIfCancellationRequested();
            _lease.EnsureDirectoryIdentity();
            ProfileSnapshot.CheckProfileEntry(_databasePath);
            using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
            return ReadCompletedArchiveReceipts(db, null, url, null, token);
        });

    private static IReadOnlyList<MediaWork> ReadCompletedArchiveReceipts(SqliteConnection db, SqliteTransaction? transaction,
        string url, long? beforeGeneration, CancellationToken token)
    {
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        // Pruning backs up superseded rows even when their JSON cannot supply a receipt.
        // CASE guards json_extract regardless of the order SQLite evaluates WHERE predicates.
        command.CommandText = """
            SELECT generation,media_id,variant,target,payload FROM work_media
            WHERE resource_url=$url AND ($before IS NULL OR generation<$before)
                AND CASE WHEN $before IS NOT NULL AND json_valid(payload)=0 THEN 0
                    ELSE json_extract(payload,'$.status')=$succeeded
                        AND json_extract(payload,'$.committedAssetId') IS NOT NULL END
            ORDER BY generation,media_id,variant,target
            """;
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$before", (object?)beforeGeneration ?? System.DBNull.Value);
        command.Parameters.AddWithValue("$succeeded", (int)MediaWorkStatus.Succeeded);
        using SqliteDataReader reader = command.ExecuteReader();
        List<MediaWork> result = new();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            MediaWork media = Read<MediaWork>(reader.GetString(4));
            if (media.ResourceUrl != url || media.Generation != reader.GetInt64(0)
                || media.MediaIdentifier != reader.GetString(1) || media.Variant != reader.GetString(2)
                || media.DestinationPath != reader.GetString(3))
                throw new InvalidDataException("Media work key differs from its payload.");
            result.Add(media);
        }
        return result.AsReadOnly();
    }
}
