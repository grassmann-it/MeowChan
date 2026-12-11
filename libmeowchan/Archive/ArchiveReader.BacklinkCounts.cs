using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Interfaces;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    /// <summary>Counts local incoming quotes for a bounded set of posts in a single read transaction.</summary>
    public Task<IReadOnlyDictionary<string, int>> GetBacklinkCountsAsync(ResourceId thread,
        IReadOnlyList<string> postIds, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(thread);
        ArgumentNullException.ThrowIfNull(postIds);
        if (postIds.Count > 500) throw new ArgumentOutOfRangeException(nameof(postIds));
        foreach (string postId in postIds) ValidatePostId(new ArchivePostId(thread, postId));
        if (postIds.Count == 0)
            return Task.FromResult<IReadOnlyDictionary<string, int>>(new ReadOnlyDictionary<string, int>(new Dictionary<string, int>()));
        string[] ids = postIds.Distinct(StringComparer.Ordinal).ToArray();
        return ReadAsync((connection, transaction) => ArchiveSql.ReadBacklinkCounts(connection, transaction, thread, ids,
            cancellationToken), cancellationToken);
    }

    // The compact media line counts replying posts, even when a post links to the same target twice.
    internal async Task<int> GetDistinctReplyCountAsync(ArchivePostId post, CancellationToken token)
    {
        ValidatePostId(post);
        var counts = await ReadAsync((connection, transaction) => ArchiveSql.ReadBacklinkCounts(connection, transaction,
            post.Thread, [post.PostId], token, distinctOrigins: true), token).ConfigureAwait(false);
        return counts.GetValueOrDefault(post.PostId);
    }

    // One scan for the full reader, including legacy catalogs without the quote index.
    internal Task<IReadOnlyDictionary<string, int>> GetThreadBacklinkCountsAsync(ResourceId thread, CancellationToken token)
    {
        ArchiveValidation.ValidateId(thread);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadBacklinkCounts(connection, transaction, thread, null, token), token);
    }
}

internal static partial class ArchiveSql
{
    internal static IReadOnlyDictionary<string, int> ReadBacklinkCounts(SqliteConnection connection,
        SqliteTransaction transaction, ResourceId thread, IReadOnlyList<string>? postIds, CancellationToken token,
        bool distinctOrigins = false)
    {
        Dictionary<string, int> result = postIds?.ToDictionary(id => id, _ => 0, StringComparer.Ordinal)
            ?? new(StringComparer.Ordinal);
        bool indexedText = GetPragma(connection, "user_version", transaction) >= 2;
        if (!indexedText || !HasCurrentQuoteIndex(connection, transaction))
        {
            HashSet<(string Post, ArchivePostId Origin)>? seen = distinctOrigins ? new() : null;
            foreach ((ArchiveQuote quote, _) in ReadBodyQuotes(connection, transaction, thread.Source, indexedText, token))
                if (quote.Target is { } target && target.Thread == thread
                    && (postIds == null || result.ContainsKey(target.PostId))
                    && (seen == null || seen.Add((target.PostId, quote.Origin))))
                    result[target.PostId] = checked(result.GetValueOrDefault(target.PostId) + 1);
            return new ReadOnlyDictionary<string, int>(result);
        }
        string filter = postIds == null ? string.Empty
            : $"AND target_post IN ({string.Join(",", Enumerable.Range(0, postIds.Count).Select(index => "$p" + index))})";
        string where = $"target_source=$source AND target_board=$board AND target_thread=$thread {filter}";
        string sql = distinctOrigins
            ? $"SELECT target_post, count(*) FROM (SELECT DISTINCT target_post, source, board, thread, post FROM archive_quotes WHERE {where}) GROUP BY target_post"
            : $"SELECT target_post, count(*) FROM archive_quotes WHERE {where} GROUP BY target_post";
        using SqliteCommand command = Command(connection, transaction, sql);
        AddId(command, thread);
        for (int index = 0; index < (postIds?.Count ?? 0); index++) command.Parameters.AddWithValue("$p" + index, postIds![index]);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result[rows.GetString(0)] = checked(Convert.ToInt32(rows.GetInt64(1), CultureInfo.InvariantCulture));
        }
        return new ReadOnlyDictionary<string, int>(result);
    }
}
