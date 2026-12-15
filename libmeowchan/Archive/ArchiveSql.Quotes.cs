using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    internal static ArchiveQuotePage[] ReadBacklinkPrefixes(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId thread, IReadOnlyList<(string PostId, int Length)> prefixes, CancellationToken cancellationToken)
    {
        ArchiveQuotePage[] pages = new ArchiveQuotePage[prefixes.Count];
        if (pages.Length == 0) return pages;

        bool indexed = GetPragma(connection, "user_version", transaction) >= 2 && HasCurrentQuoteIndex(connection, transaction);
        if (!indexed)
        {
            for (int i = 0; i < pages.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (string postId, int length) = prefixes[i];
                pages[i] = ReadQuotes(connection, transaction, new ArchivePostId(thread, postId), backlinks: true, 0, length, cancellationToken);
            }
            return pages;
        }

        const string where = "WHERE target_source=$source AND target_board=$board AND target_thread=$thread AND target_post=$post";
        using SqliteCommand totalCommand = Command(connection, transaction, "SELECT count(*) FROM archive_quotes " + where);
        AddId(totalCommand, thread);
        SqliteParameter totalPost = totalCommand.Parameters.Add("$post", SqliteType.Text);
        totalCommand.Prepare();

        using SqliteCommand pageCommand = Command(connection, transaction, $"""
            SELECT source,board,thread,post,target_source,target_board,target_thread,target_post,label,url,is_external
            FROM archive_quotes {where} ORDER BY source,board,thread,post,position LIMIT $limit OFFSET 0
            """);
        AddId(pageCommand, thread);
        SqliteParameter pagePost = pageCommand.Parameters.Add("$post", SqliteType.Text);
        SqliteParameter pageLimit = pageCommand.Parameters.Add("$limit", SqliteType.Integer);
        pageCommand.Prepare();

        for (int i = 0; i < pages.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string postId, int length) = prefixes[i];
            totalPost.Value = postId;
            int count = checked(Convert.ToInt32(totalCommand.ExecuteScalar(), CultureInfo.InvariantCulture));
            if (count == 0 || length == 0)
            {
                pages[i] = new ArchiveQuotePage(Array.Empty<ArchiveQuote>(), count, 0);
                continue;
            }
            pagePost.Value = postId;
            pageLimit.Value = length;
            List<ArchiveQuote> items = new(Math.Min(count, length));
            using SqliteDataReader rows = pageCommand.ExecuteReader();
            while (rows.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArchivePostId origin = new(new ResourceId(rows.GetString(0), rows.GetString(1), rows.GetString(2)), rows.GetString(3));
                ArchivePostId? target = rows.IsDBNull(4) ? null
                    : new ArchivePostId(new ResourceId(rows.GetString(4), rows.GetString(5), rows.GetString(6)), rows.GetString(7));
                items.Add(new ArchiveQuote(origin, target, rows.GetString(8), NullableString(rows, 9)) { IsExternal = rows.GetInt32(10) == 1 });
            }
            pages[i] = new ArchiveQuotePage(Array.AsReadOnly(items.ToArray()), count, 0);
        }
        return pages;
    }

    internal static ArchiveQuotePage ReadQuotes(SqliteConnection connection, SqliteTransaction transaction,
        ArchivePostId post, bool backlinks, int offset, int limit, CancellationToken cancellationToken)
    {
        bool indexedText = GetPragma(connection, "user_version", transaction) >= 2;
        if (!indexedText || !HasCurrentQuoteIndex(connection, transaction))
        {
            // A passive reader gets current results even when the writer has not rebuilt the index yet.
            IEnumerable<ArchiveQuote> found;
            if (!backlinks)
            {
                ArchivedThreadView? view = ReadThreadSnapshot(connection, transaction, post.Thread, cancellationToken);
                CapturedPost? origin = view?.Posts.FirstOrDefault(item => item.PostId == post.PostId);
                found = view != null && origin != null ? ArchiveQuoteParser.Parse(post.Thread, view.Summary.Url, origin)
                    : Array.Empty<ArchiveQuote>();
            }
            else
            {
                found = ReadBodyQuotes(connection, transaction, post.Thread.Source, indexedText, cancellationToken)
                    .Select(entry => entry.Quote).Where(quote => quote.Target == post);
            }
            List<ArchiveQuote> pageItems = new();
            int total = 0;
            foreach (ArchiveQuote quote in found)
                if (total++ >= offset && pageItems.Count < limit) pageItems.Add(quote);
            return new ArchiveQuotePage(pageItems.AsReadOnly(), total, offset);
        }
        string where = backlinks
            ? "WHERE target_source=$source AND target_board=$board AND target_thread=$thread AND target_post=$post"
            : "WHERE source=$source AND board=$board AND thread=$thread AND post=$post";
        using SqliteCommand totalCommand = Command(connection, transaction, "SELECT count(*) FROM archive_quotes " + where);
        AddId(totalCommand, post.Thread);
        totalCommand.Parameters.AddWithValue("$post", post.PostId);
        int count = checked(Convert.ToInt32(totalCommand.ExecuteScalar(), CultureInfo.InvariantCulture));
        using SqliteCommand page = Command(connection, transaction, $"""
            SELECT source,board,thread,post,target_source,target_board,target_thread,target_post,label,url,is_external
            FROM archive_quotes {where} ORDER BY source,board,thread,post,position LIMIT $limit OFFSET $offset
            """);
        AddId(page, post.Thread);
        page.Parameters.AddWithValue("$post", post.PostId);
        page.Parameters.AddWithValue("$limit", limit);
        page.Parameters.AddWithValue("$offset", offset);
        List<ArchiveQuote> items = new List<ArchiveQuote>();
        using SqliteDataReader rows = page.ExecuteReader();
        while (rows.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArchivePostId origin = new ArchivePostId(new ResourceId(rows.GetString(0), rows.GetString(1), rows.GetString(2)), rows.GetString(3));
            ArchivePostId? target = rows.IsDBNull(4) ? null
                : new ArchivePostId(new ResourceId(rows.GetString(4), rows.GetString(5), rows.GetString(6)), rows.GetString(7));
            items.Add(new ArchiveQuote(origin, target, rows.GetString(8), NullableString(rows, 9)) { IsExternal = rows.GetInt32(10) == 1 });
        }
        return new ArchiveQuotePage(Array.AsReadOnly(items.ToArray()), count, offset);
    }

    private static IEnumerable<(ArchiveQuote Quote, int Position)> ReadBodyQuotes(SqliteConnection connection,
        SqliteTransaction transaction, string? source, bool indexedText, CancellationToken token)
    {
        using SqliteCommand command = Command(connection, transaction, """
            SELECT p.source,p.board,p.thread,p.post,t.url,p.html
            FROM archive_posts p JOIN archive_threads t USING(source,board,thread)
            WHERE p.html IS NOT NULL
            """ + (source == null ? "" : " AND p.source=$source")
            + (indexedText ? " AND instr(p.search_text,'>>')>0" : "")
            + " ORDER BY p.source,p.board,p.thread,p.post");
        if (source != null) command.Parameters.AddWithValue("$source", source);
        using CancellationTokenRegistration cancel = token.Register(command.Cancel);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            ResourceId id = new(rows.GetString(0), rows.GetString(1), rows.GetString(2));
            CapturedPost post = new(rows.GetString(3), 0, PostFieldPresence.Html, Html: rows.GetString(5));
            int position = 0;
            foreach (ArchiveQuote quote in ArchiveQuoteParser.Parse(id, rows.GetString(4), post))
                yield return (quote, position++);
        }
    }
}
