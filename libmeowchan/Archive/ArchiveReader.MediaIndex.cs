using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

/// <summary>A keyset page of the media index: the threads, the cursor of each, and their media folders (null: read them per thread).</summary>
internal sealed record MediaIndexPage(IReadOnlyList<ArchiveThreadSummary> Items, IReadOnlyList<ArchiveThreadCursor> Cursors,
    IReadOnlyList<string>[]? Directories);

internal readonly record struct ArchiveIndexRevision(ResourceId Id, long Revision, DateTimeOffset FirstSeenAt);

public sealed partial class ArchiveReader
{
    internal const int MediaIndexPageSize = 200;

    // The full index reads each thread's media view, which already carries its directories.
    internal Task<IReadOnlyList<(ArchiveThreadSummary Summary, ArchiveThreadCursor Cursor)>> ReadArchiveIndexBuildPageAsync(
        ArchiveThreadCursor? after, string? newerThan, int pageSize, CancellationToken token) =>
        ReadAsync((connection, transaction) => ArchiveSql.ReadPageAfter(connection, transaction, after, newerThan, pageSize), token);

    internal Task<int> CountArchiveIndexThreadsAsync(CancellationToken token) =>
        ReadAsync((connection, transaction) =>
        {
            token.ThrowIfCancellationRequested();
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, "SELECT COUNT(*) FROM archive_threads");
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }, token);

    // Reconcile catalog membership and revisions without loading summaries, counting posts or touching manifests.
    internal Task<List<ArchiveIndexRevision>> ReadArchiveIndexRevisionsAsync(ResourceId? after, CancellationToken token) =>
        ReadAsync((connection, transaction) =>
        {
            string where = after == null ? "" : "WHERE (source,board,thread)>($source,$board,$thread)";
            using SqliteCommand command = ArchiveSql.Command(connection, transaction, $"""
                SELECT source,board,thread,revision,first_seen_at FROM archive_threads
                {where} ORDER BY source,board,thread LIMIT {MediaIndexPageSize}
                """);
            if (after != null) ArchiveSql.AddId(command, after);
            using SqliteDataReader rows = command.ExecuteReader();
            List<ArchiveIndexRevision> result = new(MediaIndexPageSize);
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                result.Add(new(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)), rows.GetInt64(3),
                    DateTimeOffset.ParseExact(rows.GetString(4), "O", CultureInfo.InvariantCulture)));
            }
            return result;
        }, token);

    internal Task<IReadOnlyList<(ArchiveThreadSummary Summary, IReadOnlyList<string> Directories)>> ReadMediaIndexThreadsAsync(
        IReadOnlyCollection<ResourceId> ids, CancellationToken token) =>
        ReadAsync((connection, transaction) =>
        {
            List<ArchiveThreadSummary> summaries = new(ids.Count);
            foreach (ResourceId id in ids)
            {
                token.ThrowIfCancellationRequested();
                ArchiveValidation.ValidateId(id);
                if (ArchiveSql.ReadSummary(connection, transaction, id) is { } summary) summaries.Add(summary);
            }
            return ReadMediaIndexInputs(connection, transaction, summaries, token);
        }, token);

    private static IReadOnlyList<(ArchiveThreadSummary Summary, IReadOnlyList<string> Directories)> ReadMediaIndexInputs(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ArchiveThreadSummary> summaries, CancellationToken token)
    {
        IReadOnlyList<string>[] directories = ReadMediaIndexDirectories(connection, transaction, summaries, token);
        var inputs = new (ArchiveThreadSummary, IReadOnlyList<string>)[summaries.Count];
        for (int i = 0; i < inputs.Length; i++) inputs[i] = (summaries[i], directories[i]);
        return inputs;
    }

    /// <summary>
    /// Reads a keyset page of the thread list and its historical media directories in the same catalog snapshot: the threads after
    /// <paramref name="after"/>, or with <paramref name="newerThan"/> only those captured after that order key (see
    /// <see cref="ArchiveSql.ReadPageAfter"/>). <c>Cursors</c> holds the position of each item.
    /// </summary>
    internal Task<MediaIndexPage> ReadMediaIndexPageAsync(ArchiveThreadCursor? after, string? newerThan,
        CancellationToken cancellationToken)
    {
        if (after is { } cursor) ArchiveValidation.ValidateId(cursor.Id);
        return ReadAsync((connection, transaction) => ReadMediaIndexPage(connection, transaction, after, newerThan,
            cancellationToken), cancellationToken);
    }

    internal Task<MediaIndexPage> ReadFirstMediaIndexPageAsync(int limit, CancellationToken token) =>
        ReadAsync((connection, transaction) => ReadMediaIndexPage(connection, transaction, null, null, token, limit), token);

    internal static MediaIndexPage ReadMediaIndexPage(SqliteConnection connection, SqliteTransaction transaction,
        ArchiveThreadCursor? after, string? newerThan, CancellationToken cancellationToken, int limit = MediaIndexPageSize)
    {
        IReadOnlyList<(ArchiveThreadSummary Summary, ArchiveThreadCursor Cursor)> rows =
            ArchiveSql.ReadPageAfter(connection, transaction, after, newerThan, limit);
        ArchiveThreadSummary[] items = new ArchiveThreadSummary[rows.Count];
        ArchiveThreadCursor[] cursors = new ArchiveThreadCursor[rows.Count];
        for (int index = 0; index < rows.Count; index++) (items[index], cursors[index]) = rows[index];
        IReadOnlyList<string>[]? directories;
        try
        {
            directories = ReadMediaIndexDirectories(connection, transaction, items, cancellationToken);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // On a batch failure the caller can recover readable threads and report failures individually.
            directories = null;
        }
        return new MediaIndexPage(Array.AsReadOnly(items), Array.AsReadOnly(cursors), directories);
    }

    /// <summary>A thread read for media projections only: posts without subject, author or HTML (see <see cref="ArchiveSql.ReadThreadSnapshot"/>).</summary>
    internal Task<ArchivedThreadView?> ReadThreadMediaAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) =>
            ArchiveSql.ReadThreadSnapshot(connection, transaction, id, cancellationToken, includePostText: false), cancellationToken);
    }

    private static IReadOnlyList<string>[] ReadMediaIndexDirectories(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<ArchiveThreadSummary> threads, CancellationToken cancellationToken)
    {
        if (threads.Count == 0) return [];

        string[][] keys = new string[threads.Count][];
        for (int index = 0; index < threads.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResourceId id = threads[index].Id;
            ArchiveValidation.ValidateId(id);
            keys[index] = [id.Source, id.Board, id.Thread!];
        }
        // A catalog page has up to 600 key parts. A single bound value keeps
        // command preparation and parameter binding independent of that count.
        using SqliteCommand command = ArchiveSql.Command(connection, transaction, """
            SELECT DISTINCT requested.key,d.directory
            FROM json_each($keys) requested CROSS JOIN archive_media_directories d
            WHERE d.source=json_extract(requested.value,'$[0]')
              AND d.board=json_extract(requested.value,'$[1]')
              AND d.thread=json_extract(requested.value,'$[2]')
            ORDER BY requested.key,d.directory
            """);
        command.Parameters.AddWithValue("$keys", JsonSerializer.Serialize(keys));
        List<string>?[] collected = new List<string>?[threads.Count];
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            (collected[rows.GetInt32(0)] ??= new List<string>()).Add(rows.GetString(1));
        }
        IReadOnlyList<string>[] result = new IReadOnlyList<string>[threads.Count];
        for (int index = 0; index < result.Length; index++)
            result[index] = collected[index] is { } folders ? folders.AsReadOnly() : Array.Empty<string>();
        return result;
    }
}
