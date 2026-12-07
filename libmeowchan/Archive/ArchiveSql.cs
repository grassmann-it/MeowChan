using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Archive;

/// <summary>Position in the thread list (<see cref="ArchiveSql.ThreadCaptureOrderKey"/> order): the stored order key and the thread.</summary>
internal readonly record struct ArchiveThreadCursor(string OrderKey, ResourceId Id);

internal static partial class ArchiveSql
{
    internal const int SchemaVersion = 13;
    internal const int ApplicationId = 0x4F43484E;

    internal static SqliteConnection OpenConnection(string path, SqliteOpenMode mode, bool setFullSync = true,
        ProfileSqliteConnectionRole role = ProfileSqliteConnectionRole.TransientQuery,
        ProfileSqliteTuning? tuning = null, bool applyTuning = true)
    {
        SqliteConnection? connection = null;
        try
        {
            connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = mode, Cache = SqliteCacheMode.Private, Pooling = false,
                DefaultTimeout = 5, ForeignKeys = true
            }.ToString());
            connection.Open();
            RegisterSearchFunctions(connection);
            // Session and bootstrap writers set FULL inside the journal policy, after selecting exclusive locking
            // when needed to recover an inherited WAL. Standalone maintenance writers set FULL here.
            // Likewise, PRAGMA cache_size initializes the pager and must not run before journal-policy recovery.
            using SqliteCommand pragma = connection.CreateCommand();
            pragma.CommandText = setFullSync && mode != SqliteOpenMode.ReadOnly
                ? "PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL;" : "PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
            if (applyTuning && (mode == SqliteOpenMode.ReadOnly || setFullSync))
                ProfileSqliteTuning.ApplyConnectionPragmas(connection, ProfileSqliteTuning.InferDatabaseKind(path),
                    role, ProfileStorageKind.Unknown, tuning);
            SqliteConnection opened = connection;
            connection = null;
            return opened;
        }
        finally { connection?.Dispose(); }
    }

    internal static int GetPragma(SqliteConnection connection, string name, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = Command(connection, transaction, "PRAGMA " + name);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal static void ValidateSchema(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        if (transaction == null)
        {
            using SqliteTransaction snapshot = connection.BeginTransaction(deferred: true);
            ValidateSchema(connection, snapshot);
            snapshot.Commit();
            return;
        }
        int version = GetPragma(connection, "user_version", transaction);
        if (version is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13)
            || GetPragma(connection, "application_id", transaction) != ApplicationId)
            throw new InvalidDataException("The archive database has an unsupported schema or belongs to another application.");
        ValidateTargetSchema(connection, transaction, version);
    }

    // Target version is explicit: migration validates its un-stamped target in its own transaction.
    internal static void ValidateTargetSchema(SqliteConnection connection, SqliteTransaction? transaction, int version)
    {
        if (version is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or 13))
            throw new InvalidDataException("Unsupported archive target schema.");
        using SqliteCommand journal = Command(connection, transaction, "");
        journal.CommandText = "PRAGMA journal_mode";
        // At rest the catalog is a rollback-journal file; while its owner has it open it may use the write-ahead log.
        string? mode = Convert.ToString(journal.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase) && !string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The archive database must use a supported journal mode (WAL or DELETE).");
        string attachmentColumns = version >= 13 ? ",width,height,is_deleted" : ",is_deleted";
        using SqliteCommand columns = Command(connection, transaction, "");
        columns.CommandText = $"""
            SELECT source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,last_captured_at,revision FROM archive_threads LIMIT 0;
            SELECT source,board,thread,post,ordinal,fields,posted_at,subject,author,html,is_deleted FROM archive_posts LIMIT 0;
            SELECT source,board,thread,post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5
                {attachmentColumns} FROM archive_attachments LIMIT 0;
            SELECT source,board,thread,directory FROM archive_media_directories LIMIT 0;
            SELECT source_id,board_id,thread_id,media_id,variant,download_uri,destination_path,expected_size,expected_md5,original_filename,legacy_path,extension,selection_json,decided_at_utc FROM media_decisions LIMIT 0;
            """;
        using SqliteDataReader reader = columns.ExecuteReader();
        while (reader.NextResult()) { }
        reader.Close();
        if (version >= 9) ValidateLocalCollectionSchema(connection, transaction);
        if (version >= 6) ValidateNativeImportSchema(connection, transaction);
        if (version >= 10) ValidateMediaTransferSchema10(connection, transaction);
        else
        {
            // Old catalogs must validate as their own shape before any table is migrated.
            if (version >= 7) ValidateMediaImportSchema(connection, transaction);
            if (version >= 8) ValidateMediaMergeSchema(connection, transaction);
        }
        if (version >= 11) ValidatePostAttachmentPresenceSchema11(connection, transaction);
        if (version >= 12) ValidateMediaConflictSchema12(connection, transaction);
        if (version >= 13) ValidateAttachmentDimensionsSchema13(connection, transaction);
        if (version >= 2)
        {
            using SqliteCommand indexed = Command(connection, transaction, "");
            indexed.CommandText = """
                SELECT search_text FROM archive_threads LIMIT 0;
                SELECT search_text FROM archive_posts LIMIT 0;
                SELECT rowid,search_text FROM archive_thread_search LIMIT 0;
                SELECT rowid,search_text FROM archive_post_search LIMIT 0;
                SELECT source,board,thread,post,position,target_source,target_board,target_thread,target_post,label,url,is_external FROM archive_quotes LIMIT 0;
                """;
            using SqliteDataReader indexReader = indexed.ExecuteReader();
            while (indexReader.NextResult()) { }
        }
        if (version >= 3)
        {
            using SqliteCommand sourceContract = Command(connection, transaction, "");
            sourceContract.CommandText = "SELECT source,board,thread,decimal_post_order FROM archive_source_contracts LIMIT 0";
            using SqliteDataReader sourceContractReader = sourceContract.ExecuteReader();
        }
        if (version >= 5)
        {
            using SqliteCommand extended = Command(connection, transaction, "");
            extended.CommandText = "SELECT expected_sha1,provider_size_hint_json FROM archive_attachments LIMIT 0; "
                + "SELECT expected_sha1,provider_size_hint_json FROM media_decisions LIMIT 0;";
            extended.ExecuteNonQuery();
        }
        if (version >= 4)
        {
            using SqliteCommand integrity = Command(connection, transaction, "");
            integrity.CommandText = "SELECT expected_sha256,attachment_revision_key FROM archive_attachments LIMIT 0; "
                + "SELECT expected_sha256,acquisition_revision_key,attachment_references_json FROM media_decisions LIMIT 0;";
            using SqliteDataReader integrityReader = integrity.ExecuteReader();
            while (integrityReader.NextResult()) { }
        }
    }

    internal static void CreateContentSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = Command(connection, transaction, """
            CREATE TABLE archive_threads (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL,
                url TEXT NOT NULL, title TEXT NOT NULL, media_directory TEXT NOT NULL,
                source_state INTEGER NOT NULL CHECK(source_state BETWEEN 0 AND 2),
                capture_enabled INTEGER NOT NULL CHECK(capture_enabled IN (0,1)),
                first_seen_at TEXT NOT NULL, last_captured_at TEXT, revision INTEGER NOT NULL, search_text TEXT NOT NULL DEFAULT '',
                PRIMARY KEY(source,board,thread));
            CREATE TABLE archive_posts (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
                ordinal INTEGER NOT NULL CHECK(ordinal>=0), fields INTEGER NOT NULL,
                posted_at TEXT, subject TEXT, author TEXT, html TEXT, search_text TEXT NOT NULL DEFAULT '',
                is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
                PRIMARY KEY(source,board,thread,post),
                FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread));
            CREATE TABLE archive_media_directories (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, directory TEXT NOT NULL,
                PRIMARY KEY(source,board,thread,directory),
                FOREIGN KEY(source,board,thread) REFERENCES archive_threads(source,board,thread));
            CREATE TABLE archive_attachments (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
                position INTEGER NOT NULL CHECK(position>=0), media_id TEXT, variant TEXT NOT NULL,
                url TEXT, original_name TEXT, planned_path TEXT, expected_size INTEGER CHECK(expected_size>=0),
                expected_md5 TEXT, width INTEGER CHECK(width IS NULL OR width > 0),
                height INTEGER CHECK(height IS NULL OR height > 0),
                is_deleted INTEGER NOT NULL CHECK(is_deleted IN (0,1)),
                PRIMARY KEY(source,board,thread,post,position),
                FOREIGN KEY(source,board,thread,post) REFERENCES archive_posts(source,board,thread,post));
            CREATE INDEX archive_thread_order ON archive_threads(last_captured_at DESC,source,board,thread);
            CREATE INDEX archive_post_order ON archive_posts(source,board,thread,ordinal,post);
            """);
        command.ExecuteNonQuery();
    }

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    internal static void AddId(SqliteCommand command, ResourceId id)
    {
        command.Parameters.AddWithValue("$source", id.Source);
        command.Parameters.AddWithValue("$board", id.Board);
        command.Parameters.AddWithValue("$thread", id.Thread!);
    }

    internal static void AddIdParameters(SqliteCommand command)
    {
        command.Parameters.Add("$source", SqliteType.Text);
        command.Parameters.Add("$board", SqliteType.Text);
        command.Parameters.Add("$thread", SqliteType.Text);
    }

    internal static void BindIdParameters(SqliteCommand command, ResourceId id)
    {
        command.Parameters[0].Value = id.Source;
        command.Parameters[1].Value = id.Board;
        command.Parameters[2].Value = id.Thread!;
    }

    internal static string Date(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseDate(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);
    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private const string SummaryColumns = """
        t.source,t.board,t.thread,t.url,t.title,t.media_directory,t.source_state,t.capture_enabled,
        t.first_seen_at,t.last_captured_at,t.revision,
        (SELECT count(*) FROM archive_posts p WHERE p.source=t.source AND p.board=t.board AND p.thread=t.thread)
        """;

    private const string ReadSummarySql =
        $"SELECT {SummaryColumns} FROM archive_threads t WHERE t.source=$source AND t.board=$board AND t.thread=$thread";

    private const string ReadOpeningPostSql =
        "SELECT fields,html FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread AND post=$post";

    private const string ReadPostOrderListSql =
        "SELECT post FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread ORDER BY ordinal,post";

    private const string ReadMediaDirectoriesSql =
        "SELECT directory FROM archive_media_directories WHERE source=$source AND board=$board AND thread=$thread ORDER BY directory";

    internal static ArchiveThreadSummary? ReadSummary(SqliteConnection connection, SqliteTransaction? transaction,
        ResourceId id, ProfileSqliteSession.SessionConnection? session = null)
    {
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, ReadSummarySql, transaction, AddIdParameters);
        try
        {
            BindIdParameters(lease.Command, id);
            using SqliteDataReader reader = lease.Command.ExecuteReader();
            return reader.Read() ? ReadSummaryRow(reader) : null;
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }

    internal static ArchiveThreadPage ReadPage(SqliteConnection connection, SqliteTransaction transaction, int offset, int limit)
    {
        using SqliteCommand total = Command(connection, transaction, "SELECT count(*) FROM archive_threads");
        int count = checked(Convert.ToInt32(total.ExecuteScalar(), CultureInfo.InvariantCulture));
        // Narrow first (P-095): the page's row ids in order, then the summaries of those rows only. Selecting the summary columns
        // directly made the sorter compute the correlated post count of every thread before LIMIT/OFFSET dropped all but one page.
        using SqliteCommand command = Command(connection, transaction,
            $"SELECT {SummaryColumns} FROM ({NarrowPageSelect("", $"ORDER BY {ThreadCaptureOrderKey} DESC,t.source,t.board,t.thread")}) page "
            + $"JOIN archive_threads t ON t.rowid=page.id ORDER BY {ThreadCaptureOrderKey} DESC,t.source,t.board,t.thread");
        command.Parameters.AddWithValue("$offset", offset);
        command.Parameters.AddWithValue("$limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        List<ArchiveThreadSummary> items = new List<ArchiveThreadSummary>();
        while (reader.Read()) items.Add(ReadSummaryRow(reader));
        return new ArchiveThreadPage(Array.AsReadOnly(items.ToArray()), count, offset);
    }

    /// <summary>
    /// The narrow half of a page query (P-095): the row ids of one ordered page and any extra columns (each ",expression AS name").
    /// The caller joins archive_threads on page.id for the wide columns and sorts the page again by the same total order (a few
    /// rows), so per-row work of the wide columns (the correlated post count) runs for the page's rows only, never for every match.
    /// </summary>
    internal static string NarrowPageSelect(string extraColumns, string whereAndOrder) =>
        $"SELECT t.rowid AS id{extraColumns} FROM archive_threads t {whereAndOrder} LIMIT $limit OFFSET $offset";

    /// <summary>The order of the thread list and the media index: newest capture first, then the thread identity as tie breaker.</summary>
    internal const string ThreadCaptureOrderKey = "COALESCE(t.last_captured_at,t.first_seen_at)";

    // The primary key stays put when a capture changes the list's display order.
    internal static IReadOnlyList<ArchiveThreadSummary> ReadMediaIndexPageById(SqliteConnection connection,
        SqliteTransaction transaction, ResourceId? after, int limit, CancellationToken token)
    {
        string filter = after == null ? "" : "WHERE (t.source,t.board,t.thread)>($source,$board,$thread)";
        using SqliteCommand command = Command(connection, transaction,
            $"SELECT {SummaryColumns} FROM archive_threads t {filter} ORDER BY t.source,t.board,t.thread LIMIT $limit");
        if (after != null) AddId(command, after);
        command.Parameters.AddWithValue("$limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        List<ArchiveThreadSummary> items = new(limit);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            items.Add(ReadSummaryRow(reader));
        }
        return items;
    }

    /// <summary>
    /// One keyset page of the thread list in <see cref="ThreadCaptureOrderKey"/> order: the threads after <paramref name="after"/>
    /// (null: from the start), or, with <paramref name="newerThan"/>, only threads whose order key is later than that cutoff. No
    /// OFFSET (whose skipped rows are sorted again for every page) and no total count per page; each row carries its own cursor.
    /// The identity is unique, so equal capture times never repeat or skip a thread across pages.
    /// </summary>
    internal static IReadOnlyList<(ArchiveThreadSummary Summary, ArchiveThreadCursor Cursor)> ReadPageAfter(SqliteConnection connection,
        SqliteTransaction transaction, ArchiveThreadCursor? after, string? newerThan, int limit)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        List<string> where = new();
        if (after != null)
            where.Add($"({ThreadCaptureOrderKey}<$key OR {ThreadCaptureOrderKey}=$key AND (t.source,t.board,t.thread)>($source,$board,$thread))");
        if (newerThan != null) where.Add($"{ThreadCaptureOrderKey}>$cutoff");
        using SqliteCommand command = Command(connection, transaction,
            $"SELECT {SummaryColumns},{ThreadCaptureOrderKey} FROM archive_threads t {(where.Count == 0 ? "" : "WHERE " + string.Join(" AND ", where))} "
            + $"ORDER BY {ThreadCaptureOrderKey} DESC,t.source,t.board,t.thread LIMIT $limit");
        if (after is { } position)
        {
            command.Parameters.AddWithValue("$key", position.OrderKey);
            AddId(command, position.Id);
        }
        if (newerThan != null) command.Parameters.AddWithValue("$cutoff", newerThan);
        command.Parameters.AddWithValue("$limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        List<(ArchiveThreadSummary, ArchiveThreadCursor)> items = new(limit);
        while (reader.Read())
        {
            ArchiveThreadSummary summary = ReadSummaryRow(reader);
            items.Add((summary, new ArchiveThreadCursor(reader.GetString(12), summary.Id)));
        }
        return items.AsReadOnly();
    }

    /// <summary>
    /// Additive index serving <see cref="ThreadCaptureOrderKey"/> order, so a keyset page is a short index range instead of a sort
    /// of every thread. Created once in the catalog's open transaction; readers of a catalog without it get the same rows.
    /// </summary>
    internal static void EnsureThreadCaptureOrderIndex(SqliteConnection connection, SqliteTransaction transaction, CancellationToken token)
    {
        using SqliteCommand command = Command(connection, transaction, """
            CREATE INDEX IF NOT EXISTS archive_thread_capture_order
            ON archive_threads(COALESCE(last_captured_at,first_seen_at) DESC,source,board,thread)
            """);
        token.ThrowIfCancellationRequested();
        command.ExecuteNonQuery();
    }

    private static ArchiveThreadSummary ReadSummaryRow(SqliteDataReader reader)
    {
        ThreadSourceState state = (ThreadSourceState)reader.GetInt32(6);
        int enabled = reader.GetInt32(7);
        if (!Enum.IsDefined(state) || enabled is < 0 or > 1)
            throw new InvalidDataException("The archive contains an invalid thread state.");
        return new ArchiveThreadSummary(new ResourceId(reader.GetString(0), reader.GetString(1), reader.GetString(2)),
            reader.GetString(3), reader.GetString(4), reader.GetString(5), state, enabled == 1,
            ParseDate(reader.GetString(8)), reader.IsDBNull(9) ? null : ParseDate(reader.GetString(9)),
            reader.GetInt32(11), reader.GetInt64(10));
    }

    internal static ArchivedThreadView? ReadThread(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, ProfileSqliteSession.SessionConnection? session = null, int? schemaVersion = null)
        => ReadThreadSnapshot(connection, transaction, id, CancellationToken.None, includePostText: true, session, schemaVersion);

    /// <summary>
    /// A thread read in one transaction. Without <paramref name="includePostText"/> the posts carry no subject, author or HTML:
    /// the media index and the gallery selection never read them, and the text is most of a thread's bytes. Such a view is only for
    /// media projections; it is never shown, exported or merged.
    /// </summary>
    internal static ArchivedThreadView? ReadThreadSnapshot(SqliteConnection connection, SqliteTransaction transaction, ResourceId id,
        CancellationToken cancellationToken, bool includePostText = true,
        ProfileSqliteSession.SessionConnection? session = null, int? schemaVersion = null)
    {
        ArchiveThreadSummary? summary = ReadSummary(connection, transaction, id, session);
        if (summary == null) return null;
        int version = schemaVersion ?? GetPragma(connection, "user_version", transaction);
        Dictionary<string, List<CapturedAttachment>> attachments = ReadAttachmentsByPost(connection, transaction, id, cancellationToken, version, session);
        string postsSql = $"""
            SELECT post,ordinal,fields,posted_at,{(includePostText ? "subject,author,html" : "NULL,NULL,NULL")},is_deleted,{PostAttachmentPresenceColumn(version)}
            FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread ORDER BY ordinal,post
            """;
        List<CapturedPost> posts = new List<CapturedPost>();
        using (ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, postsSql, transaction, AddIdParameters))
        {
            try
            {
                BindIdParameters(lease.Command, id);
                using SqliteDataReader postsReader = lease.Command.ExecuteReader();
                while (postsReader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string post = postsReader.GetString(0);
                    posts.Add(ReadCapturedPost(postsReader, post, attachments.GetValueOrDefault(post)));
                }
            }
            catch (SqliteException)
            {
                lease.Invalidate();
                throw;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new ArchivedThreadView(summary, posts, ReadMediaDirectories(connection, transaction, id, session),
            ReadPostOrder(connection, transaction, id, version, session),
            Path.IsPathFullyQualified(connection.DataSource) ? Path.GetDirectoryName(connection.DataSource) : null);
    }

    private static CapturedPost ReadCapturedPost(SqliteDataReader row, string post, List<CapturedAttachment>? attachments)
    {
        PostFieldPresence fields = (PostFieldPresence)row.GetInt32(2);
        if ((fields & ~PostFieldPresence.All) != 0) throw new InvalidDataException("The archive contains invalid post field flags.");
        bool attachmentsWereNull = ReadPostAttachmentPresence(row, 8, fields, attachments is { Count: > 0 });
        return new CapturedPost(post, row.GetInt64(1), fields,
            row.IsDBNull(3) ? null : ParseDate(row.GetString(3)), NullableString(row, 4), NullableString(row, 5),
            NullableString(row, 6), row.GetInt32(7) == 1,
            attachmentsWereNull ? null : attachments?.AsReadOnly() ?? (IReadOnlyList<CapturedAttachment>)Array.Empty<CapturedAttachment>());
    }

    private static Dictionary<string, List<CapturedAttachment>> ReadAttachmentsByPost(SqliteConnection connection,
        SqliteTransaction transaction, ResourceId id, CancellationToken cancellationToken,
        int schemaVersion, ProfileSqliteSession.SessionConnection? session = null)
    {
        Dictionary<string, List<CapturedAttachment>> attachments = new Dictionary<string, List<CapturedAttachment>>(StringComparer.Ordinal);
        string sql = """
            SELECT post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5
            """ + AttachmentDimensionsColumns(schemaVersion) + ",is_deleted"
            + AttachmentIntegrityColumns(schemaVersion) + "\n" + """
            FROM archive_attachments WHERE source=$source AND board=$board AND thread=$thread ORDER BY post,position
            """;
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, sql, transaction, AddIdParameters);
        try
        {
            BindIdParameters(lease.Command, id);
            using SqliteDataReader reader = lease.Command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string post = reader.GetString(0);
                if (!attachments.TryGetValue(post, out List<CapturedAttachment>? list))
                    attachments.Add(post, list = new List<CapturedAttachment>());
                list.Add(ReadCapturedAttachment(reader));
            }
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
        return attachments;
    }

    private static CapturedAttachment ReadCapturedAttachment(SqliteDataReader row) =>
        new(row.GetInt32(1), NullableString(row, 2), row.GetString(3),
            NullableString(row, 4), NullableString(row, 5), NullableString(row, 6),
            row.IsDBNull(7) ? null : row.GetInt64(7), NullableString(row, 8), row.GetInt32(11) == 1)
        {
            Width = row.IsDBNull(9) ? null : row.GetInt32(9),
            Height = row.IsDBNull(10) ? null : row.GetInt32(10),
            ExpectedSha256 = NullableString(row, 12), AttachmentRevisionKey = NullableString(row, 13),
            ExpectedSha1 = NullableString(row, 14), ProviderSizeHint = ReadSizeHint(NullableString(row, 15))
        };

    /// <summary>
    /// P-018: narrow watch-binding read. Only the opening post's HTML, the attachment rows and the post order
    /// are read; reply HTML stays on disk. Decisions come from the same read transaction, so the binding sees
    /// one consistent state. Lightweight posts carry identity and attachments only (no HTML or other fields).
    /// </summary>
    internal static ArchiveWatchBinding? ReadWatchBinding(SqliteConnection connection, SqliteTransaction transaction, ResourceId id,
        CancellationToken cancellationToken, ProfileSqliteSession.SessionConnection? session = null, int? schemaVersion = null)
    {
        if (ReadSummary(connection, transaction, id, session) == null) return null;
        return ReadWatchBindingForExistingThread(connection, transaction, id, cancellationToken, session, schemaVersion);
    }

    internal static ArchiveWatchBinding ReadWatchBindingForExistingThread(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, CancellationToken cancellationToken, ProfileSqliteSession.SessionConnection? session = null, int? schemaVersion = null)
    {
        int version = schemaVersion ?? GetPragma(connection, "user_version", transaction);
        string? openingHtml = null;
        using (ProfileSqliteSession.PreparedCommandLease openingLease = ProfileSqliteSession.RentCommand(
            connection, session, ReadOpeningPostSql, transaction, static command =>
            {
                AddIdParameters(command);
                command.Parameters.Add("$post", SqliteType.Text);
            }))
        {
            try
            {
                SqliteCommand opening = openingLease.Command;
                BindIdParameters(opening, id);
                opening.Parameters[3].Value = id.Thread!;
                using SqliteDataReader reader = opening.ExecuteReader();
                if (reader.Read())
                {
                    PostFieldPresence fields = (PostFieldPresence)reader.GetInt32(0);
                    if ((fields & ~PostFieldPresence.All) != 0) throw new InvalidDataException("The archive contains invalid post field flags.");
                    if (fields.HasFlag(PostFieldPresence.Html)) openingHtml = NullableString(reader, 1);
                }
            }
            catch (SqliteException)
            {
                openingLease.Invalidate();
                throw;
            }
        }
        Dictionary<string, List<CapturedAttachment>> attachments = ReadAttachmentsByPost(connection, transaction, id, cancellationToken, version, session);
        List<CapturedPost> posts = new List<CapturedPost>(attachments.Count);
        if (attachments.Count != 0)
        {
            // Same post order as the full snapshot; the last observation of a media id wins exactly as before.
            using ProfileSqliteSession.PreparedCommandLease orderLease = ProfileSqliteSession.RentCommand(
                connection, session, ReadPostOrderListSql, transaction, AddIdParameters);
            try
            {
                BindIdParameters(orderLease.Command, id);
                using SqliteDataReader reader = orderLease.Command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string post = reader.GetString(0);
                    if (attachments.TryGetValue(post, out List<CapturedAttachment>? list))
                        posts.Add(new CapturedPost(post, 0, PostFieldPresence.Attachments, Attachments: Array.AsReadOnly(list.ToArray())));
                }
            }
            catch (SqliteException)
            {
                orderLease.Invalidate();
                throw;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new ArchiveWatchBinding(openingHtml, posts.AsReadOnly(), ArchiveCatalog.ReadDecisions(connection, transaction, id, session, version));
    }

    internal static IReadOnlyList<string> ReadMediaDirectories(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, ProfileSqliteSession.SessionConnection? session = null)
    {
        using ProfileSqliteSession.PreparedCommandLease lease = ProfileSqliteSession.RentCommand(
            connection, session, ReadMediaDirectoriesSql, transaction, AddIdParameters);
        try
        {
            BindIdParameters(lease.Command, id);
            using SqliteDataReader reader = lease.Command.ExecuteReader();
            List<string> directories = new List<string>();
            while (reader.Read()) directories.Add(reader.GetString(0));
            return Array.AsReadOnly(directories.ToArray());
        }
        catch (SqliteException)
        {
            lease.Invalidate();
            throw;
        }
    }
}

/// <summary>P-018: the narrow state a watch needs to bind: opening HTML, attachment-bearing posts and saved decisions.</summary>
internal sealed record ArchiveWatchBinding(string? OpeningHtml, IReadOnlyList<CapturedPost> AttachmentPosts,
    IReadOnlyList<CandidateDecision> Decisions);
