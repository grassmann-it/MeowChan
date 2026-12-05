using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    // Three parameters per thread; 300 threads stay below SQLite's historical 999-parameter default.
    // This is a statement-size guard only: callers already bound the request to the shown result page.
    private const int MediaDirectoryBatchChunk = 300;

    /// <summary>
    /// Same rows and order as <see cref="ReadMediaDirectories"/> for each requested thread, read with one
    /// statement per chunk. <c>archive_media_directories</c> has the same shape in schema 1 through current.
    /// </summary>
    internal static IReadOnlyDictionary<ResourceId, IReadOnlyList<string>> ReadMediaDirectoriesBatch(SqliteConnection connection,
        SqliteTransaction transaction, IReadOnlyList<ResourceId> ids, CancellationToken token)
    {
        Dictionary<ResourceId, IReadOnlyList<string>> result = new(ids.Count);
        for (int start = 0; start < ids.Count; start += MediaDirectoryBatchChunk)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(MediaDirectoryBatchChunk, ids.Count - start);
            string[] keys = new string[count];
            List<string>?[] collected = new List<string>?[count];
            using SqliteCommand command = Command(connection, transaction, "");
            for (int index = 0; index < count; index++)
            {
                ResourceId id = ids[start + index];
                string suffix = index.ToString(CultureInfo.InvariantCulture);
                keys[index] = $"({suffix},$source{suffix},$board{suffix},$thread{suffix})";
                command.Parameters.AddWithValue("$source" + suffix, id.Source);
                command.Parameters.AddWithValue("$board" + suffix, id.Board);
                command.Parameters.AddWithValue("$thread" + suffix, id.Thread!);
            }
            command.CommandText = $"""
                WITH requested(ordinal,source,board,thread) AS (VALUES {string.Join(",", keys)})
                SELECT requested.ordinal,d.directory
                FROM requested JOIN archive_media_directories d
                  ON d.source=requested.source AND d.board=requested.board AND d.thread=requested.thread
                ORDER BY requested.ordinal,d.directory
                """;
            using (SqliteDataReader rows = command.ExecuteReader())
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    (collected[rows.GetInt32(0)] ??= new List<string>()).Add(rows.GetString(1));
                }
            for (int index = 0; index < count; index++)
                result[ids[start + index]] = collected[index] is { } directories
                    ? Array.AsReadOnly(directories.ToArray()) : Array.Empty<string>();
        }
        return new ReadOnlyDictionary<ResourceId, IReadOnlyList<string>>(result);
    }
}
