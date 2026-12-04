using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using Microsoft.Data.Sqlite;

namespace MeowChan.Persistence;

internal readonly record struct BooruWatcherVisitKey(string SourceId, string InstanceId, string WatcherId);

internal sealed record BooruWatcherVisitBaseline(bool HasVisited, IReadOnlySet<string> PostIds);

public sealed partial class WorkStateStore
{
    // Each observed post occupies considerably more than 64 bytes in the bounded Booru catalog.
    // Reject a hand-edited journal exceeding that generous upper bound before materializing its contents.
    private const int MaximumVisitPosts = BooruCatalogStore.MaximumDocumentBytes / 64;
    private const int MaximumVisitPostIdBytes = 512; // A catalog identity has at most 128 characters.

    private const string BooruWatcherVisitTables = """
        CREATE TABLE IF NOT EXISTS booru_watcher_visits(
            source_id TEXT NOT NULL, instance_id TEXT NOT NULL, watcher_id TEXT NOT NULL,
            PRIMARY KEY(source_id,instance_id,watcher_id)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS booru_watcher_visit_posts(
            source_id TEXT NOT NULL, instance_id TEXT NOT NULL, watcher_id TEXT NOT NULL, post_id TEXT NOT NULL,
            PRIMARY KEY(source_id,instance_id,watcher_id,post_id)
        ) WITHOUT ROWID;
        """;

    internal BooruWatcherVisitBaseline ReadBooruWatcherVisit(BooruWatcherVisitKey watcher, CancellationToken token) =>
        _lease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            using ProfileSqliteSession.SessionConnection db = OpenReadOnly();
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = """
                SELECT CASE WHEN typeof(p.post_id) = 'text' AND length(CAST(p.post_id AS BLOB)) <= $postBytes THEN p.post_id END,
                       p.post_id IS NOT NULL
                FROM booru_watcher_visits v
                LEFT JOIN booru_watcher_visit_posts p USING (source_id,instance_id,watcher_id)
                WHERE v.source_id=$source AND v.instance_id=$instance AND v.watcher_id=$watcher
                """;
            BindVisitKey(command, watcher);
            command.Parameters.AddWithValue("$postBytes", MaximumVisitPostIdBytes);
            using SqliteDataReader reader = command.ExecuteReader();
            HashSet<string> posts = new(StringComparer.Ordinal);
            bool hasVisited = false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                hasVisited = true;
                if (!reader.GetBoolean(1)) continue;
                string? id = reader.IsDBNull(0) ? null : reader.GetString(0);
                if (id is null || !ValidVisitPost(watcher, id) || !posts.Add(id) || posts.Count > MaximumVisitPosts)
                    throw new InvalidDataException("Invalid Booru watcher visit history.");
            }
            return new BooruWatcherVisitBaseline(hasVisited, posts);
        });

    internal void RecordBooruWatcherVisitAdmitted(BooruWatcherVisitKey watcher, IReadOnlyList<string> postIds,
        ProfileAdmissionToken admission)
    {
        if (postIds.Count > MaximumVisitPosts)
            throw new InvalidDataException("Too many posts in one Booru watcher visit.");
        _lease.RunStoreWrite(admission, () =>
        {
            using ProfileSqliteSession.SessionConnection db = Open();
            using SqliteTransaction transaction = db.BeginTransaction();
            using SqliteCommand command = db.CreateCommand();
            command.Transaction = transaction;
            BindVisitKey(command, watcher);
            command.CommandText = """
                INSERT INTO booru_watcher_visits(source_id,instance_id,watcher_id)
                VALUES ($source,$instance,$watcher) ON CONFLICT DO NOTHING
                """;
            command.ExecuteNonQuery();
            command.CommandText = """
                INSERT INTO booru_watcher_visit_posts(source_id,instance_id,watcher_id,post_id)
                VALUES ($source,$instance,$watcher,$post) ON CONFLICT DO NOTHING
                """;
            SqliteParameter post = command.Parameters.Add("$post", SqliteType.Text);
            command.Prepare();
            foreach (string id in postIds)
            {
                if (!ValidVisitPost(watcher, id)) throw new InvalidDataException("Invalid Booru watcher visit post.");
                post.Value = id;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            return true;
        });
    }

    private static bool ValidVisitPost(BooruWatcherVisitKey watcher, string postId) =>
        new BooruPostKey(watcher.SourceId, watcher.InstanceId, postId).IsValid;

    private static void BindVisitKey(SqliteCommand command, BooruWatcherVisitKey watcher)
    {
        command.Parameters.AddWithValue("$source", watcher.SourceId);
        command.Parameters.AddWithValue("$instance", watcher.InstanceId);
        command.Parameters.AddWithValue("$watcher", watcher.WatcherId);
    }
}
