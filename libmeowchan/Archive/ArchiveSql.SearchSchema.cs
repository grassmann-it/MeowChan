using System;
using System.Collections.Generic;
using System.Threading;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    internal static void RegisterSearchFunctions(SqliteConnection connection)
    {
        connection.CreateFunction<string?, string>("meowchan_text", value => ArchiveText.PlainText(value), isDeterministic: true);
    }

    internal static void CreateSearchSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand schema = Command(connection, transaction, """
            CREATE VIRTUAL TABLE archive_thread_search USING fts5(search_text, content='archive_threads', content_rowid='rowid', tokenize='trigram');
            CREATE VIRTUAL TABLE archive_post_search USING fts5(search_text, content='archive_posts', content_rowid='rowid', tokenize='trigram');
            CREATE TABLE archive_quotes (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL, position INTEGER NOT NULL,
                target_source TEXT, target_board TEXT, target_thread TEXT, target_post TEXT, label TEXT NOT NULL, url TEXT,
                is_external INTEGER NOT NULL CHECK(is_external IN (0,1)),
                PRIMARY KEY(source,board,thread,post,position),
                FOREIGN KEY(source,board,thread,post) REFERENCES archive_posts(source,board,thread,post) ON DELETE CASCADE);
            CREATE INDEX archive_quote_target ON archive_quotes(target_source,target_board,target_thread,target_post);

            CREATE TRIGGER archive_thread_search_insert AFTER INSERT ON archive_threads BEGIN
                INSERT INTO archive_thread_search(rowid,search_text) VALUES(new.rowid,new.search_text);
            END;
            CREATE TRIGGER archive_thread_search_update AFTER UPDATE OF search_text ON archive_threads WHEN old.search_text IS NOT new.search_text BEGIN
                INSERT INTO archive_thread_search(archive_thread_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
                INSERT INTO archive_thread_search(rowid,search_text) VALUES(new.rowid,new.search_text);
            END;
            CREATE TRIGGER archive_thread_search_delete AFTER DELETE ON archive_threads BEGIN
                INSERT INTO archive_thread_search(archive_thread_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
            END;

            CREATE TRIGGER archive_post_search_insert AFTER INSERT ON archive_posts BEGIN
                INSERT INTO archive_post_search(rowid,search_text) VALUES(new.rowid,new.search_text);
            END;
            CREATE TRIGGER archive_post_search_update AFTER UPDATE OF search_text ON archive_posts WHEN old.search_text IS NOT new.search_text BEGIN
                INSERT INTO archive_post_search(archive_post_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
                INSERT INTO archive_post_search(rowid,search_text) VALUES(new.rowid,new.search_text);
            END;
            CREATE TRIGGER archive_post_search_delete AFTER DELETE ON archive_posts BEGIN
                INSERT INTO archive_post_search(archive_post_search,rowid,search_text) VALUES('delete',old.rowid,old.search_text);
            END;
            """);
        schema.ExecuteNonQuery();
    }

    internal static void MigrateSearchSchema(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        using SqliteCommand columns = Command(connection, transaction, """
            ALTER TABLE archive_threads ADD COLUMN search_text TEXT NOT NULL DEFAULT '';
            ALTER TABLE archive_posts ADD COLUMN search_text TEXT NOT NULL DEFAULT '';
            """);
        columns.ExecuteNonQuery();
        // The old source fields, retained posts, media decisions and capture preferences remain intact.
        using SqliteCommand fill = Command(connection, transaction, """
            UPDATE archive_threads SET search_text=source||char(10)||board||char(10)||thread||char(10)||meowchan_text(title);
            UPDATE archive_posts SET search_text=post||char(10)||meowchan_text(subject)||char(10)||meowchan_text(author)||char(10)||meowchan_text(html);
            """);
        fill.ExecuteNonQuery();
        CreateSearchSchema(connection, transaction);
        using SqliteCommand rebuild = Command(connection, transaction, """
            INSERT INTO archive_thread_search(archive_thread_search) VALUES('rebuild');
            INSERT INTO archive_post_search(archive_post_search) VALUES('rebuild');
            """);
        rebuild.ExecuteNonQuery();
        RebuildQuotes(connection, transaction, cancellationToken);
    }

    // The existing table shape is unchanged. Record the parser revision only after the rebuild succeeds.
    internal static void EnsureCurrentQuoteIndex(SqliteConnection connection, SqliteTransaction transaction, bool rebuild, CancellationToken token)
    {
        if (HasCurrentQuoteIndex(connection, transaction)) return;
        if (rebuild) RebuildQuotes(connection, transaction, token);
        using SqliteCommand stamp = Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS archive_quote_index_version (version INTEGER PRIMARY KEY);
            INSERT INTO archive_quote_index_version(version) VALUES(2);
            """);
        stamp.ExecuteNonQuery();
    }

    internal static bool HasCurrentQuoteIndex(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand schema = Command(connection, transaction,
            "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='archive_quote_index_version'");
        if (schema.ExecuteScalar() is not 1L) return false;
        using SqliteCommand stamp = Command(connection, transaction, "SELECT 1 FROM archive_quote_index_version WHERE version=2");
        return stamp.ExecuteScalar() is 1L;
    }

    private const string DeletePostQuotesSql =
        "DELETE FROM archive_quotes WHERE source=$source AND board=$board AND thread=$thread AND post=$post";

    private const string InsertQuoteSql = """
        INSERT INTO archive_quotes(source,board,thread,post,position,target_source,target_board,target_thread,target_post,label,url,is_external)
        VALUES($source,$board,$thread,$post,$position,$ts,$tb,$tt,$tp,$label,$url,$external)
        """;

    private static void ConfigureInsertQuoteParameters(SqliteCommand insert)
    {
        AddIdParameters(insert);
        insert.Parameters.Add("$post", SqliteType.Text);
        insert.Parameters.Add("$position", SqliteType.Integer);
        insert.Parameters.Add("$ts", SqliteType.Text);
        insert.Parameters.Add("$tb", SqliteType.Text);
        insert.Parameters.Add("$tt", SqliteType.Text);
        insert.Parameters.Add("$tp", SqliteType.Text);
        insert.Parameters.Add("$label", SqliteType.Text);
        insert.Parameters.Add("$url", SqliteType.Text);
        insert.Parameters.Add("$external", SqliteType.Integer);
    }

    private static void BindInsertQuoteParameters(SqliteCommand insert, ArchiveQuote quote, int position)
    {
        BindIdParameters(insert, quote.Origin.Thread);
        insert.Parameters[3].Value = quote.Origin.PostId;
        insert.Parameters[4].Value = position;
        insert.Parameters[5].Value = (object?)quote.Target?.Thread.Source ?? DBNull.Value;
        insert.Parameters[6].Value = (object?)quote.Target?.Thread.Board ?? DBNull.Value;
        insert.Parameters[7].Value = (object?)quote.Target?.Thread.Thread ?? DBNull.Value;
        insert.Parameters[8].Value = (object?)quote.Target?.PostId ?? DBNull.Value;
        insert.Parameters[9].Value = quote.Label;
        insert.Parameters[10].Value = (object?)quote.Url ?? DBNull.Value;
        insert.Parameters[11].Value = quote.IsExternal ? 1 : 0;
    }

    private static void RebuildQuotes(SqliteConnection connection, SqliteTransaction transaction, CancellationToken token)
    {
        using SqliteCommand clear = Command(connection, transaction, "DELETE FROM archive_quotes");
        clear.ExecuteNonQuery();
        using SqliteCommand insert = Command(connection, transaction, InsertQuoteSql);
        ConfigureInsertQuoteParameters(insert);
        insert.Prepare();
        foreach (var (quote, position) in ReadBodyQuotes(connection, transaction, null, indexedText: true, token))
        {
            BindInsertQuoteParameters(insert, quote, position);
            insert.ExecuteNonQuery();
        }
    }

    internal static void WriteQuotes(SqliteConnection connection, SqliteTransaction transaction,
        ArchiveThreadSummary thread, CapturedPost post, ProfileSqliteSession.SessionConnection? session = null)
        => WriteQuotes(connection, transaction, thread.Id, thread.Url, post, session);

    internal static void WriteQuotes(SqliteConnection connection, SqliteTransaction transaction, ResourceId id, string url,
        CapturedPost post, ProfileSqliteSession.SessionConnection? session = null)
    {
        using SqliteCommand clear = Command(connection, transaction,
            "DELETE FROM archive_quotes WHERE source=$source AND board=$board AND thread=$thread AND post=$post");
        AddId(clear, id);
        clear.Parameters.AddWithValue("$post", post.PostId);
        clear.ExecuteNonQuery();
        InsertPostQuotes(connection, transaction, id, url, post);
    }

    private static void InsertPostQuotes(SqliteConnection connection, SqliteTransaction transaction, ResourceId id, string url, CapturedPost post)
    {
        int position = 0;
        foreach (ArchiveQuote quote in ArchiveQuoteParser.Parse(id, url, post))
            WriteQuote(connection, transaction, (quote, position++));
    }

    private static void WriteQuote(SqliteConnection connection, SqliteTransaction transaction, (ArchiveQuote Quote, int Position) entry)
    {
        (ArchiveQuote quote, int position) = entry;
        using SqliteCommand insert = Command(connection, transaction, """
            INSERT INTO archive_quotes(source,board,thread,post,position,target_source,target_board,target_thread,target_post,label,url,is_external)
            VALUES($source,$board,$thread,$post,$position,$ts,$tb,$tt,$tp,$label,$url,$external)
            """);
        AddId(insert, quote.Origin.Thread);
        insert.Parameters.AddWithValue("$post", quote.Origin.PostId);
        insert.Parameters.AddWithValue("$position", position);
        insert.Parameters.AddWithValue("$ts", (object?)quote.Target?.Thread.Source ?? DBNull.Value);
        insert.Parameters.AddWithValue("$tb", (object?)quote.Target?.Thread.Board ?? DBNull.Value);
        insert.Parameters.AddWithValue("$tt", (object?)quote.Target?.Thread.Thread ?? DBNull.Value);
        insert.Parameters.AddWithValue("$tp", (object?)quote.Target?.PostId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$label", quote.Label);
        insert.Parameters.AddWithValue("$url", (object?)quote.Url ?? DBNull.Value);
        insert.Parameters.AddWithValue("$external", quote.IsExternal ? 1 : 0);
        insert.ExecuteNonQuery();
        using (ProfileSqliteSession.PreparedCommandLease clearLease = ProfileSqliteSession.RentCommand(
            connection, session, DeletePostQuotesSql, transaction, static command =>
            {
                AddIdParameters(command);
                command.Parameters.Add("$post", SqliteType.Text);
            }))
        {
            try
            {
                SqliteCommand clear = clearLease.Command;
                BindIdParameters(clear, thread.Id);
                clear.Parameters[3].Value = post.PostId;
                clear.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                clearLease.Invalidate();
                throw;
            }
        }
        IReadOnlyList<ArchiveQuote> parsed = ArchiveQuoteParser.Parse(thread.Id, thread.Url, post);
        if (parsed.Count == 0) return;
        using ProfileSqliteSession.PreparedCommandLease insertLease = ProfileSqliteSession.RentCommand(
            connection, session, InsertQuoteSql, transaction, ConfigureInsertQuoteParameters);
        try
        {
            SqliteCommand insert = insertLease.Command;
            if (session == null && parsed.Count > 1) insert.Prepare();
            for (int position = 0; position < parsed.Count; position++)
            {
                BindInsertQuoteParameters(insert, parsed[position], position);
                insert.ExecuteNonQuery();
            }
        }
        catch (SqliteException)
        {
            insertLease.Invalidate();
            throw;
        }
    }
}
