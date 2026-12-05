using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MeowChan.Interfaces;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    internal static void EnsureCaptureObservationSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        // A separate tree keeps the digest scan off pages containing post bodies. Opening an
        // older archive adds an empty tree. Its posts acquire digests as they are observed.
        using SqliteCommand create = Command(connection, transaction, """
            CREATE TABLE IF NOT EXISTS archive_capture_observations (
                source TEXT NOT NULL, board TEXT NOT NULL, thread TEXT NOT NULL, post TEXT NOT NULL,
                digest BLOB NOT NULL CHECK(length(digest)=32),
                PRIMARY KEY(source,board,thread,post)
            ) WITHOUT ROWID;
            """);
        create.ExecuteNonQuery();
        // Imports, deletion and relocation can all modify the stored base of a merge.
        // Invalidate in the same transaction, including writes outside ArchiveCatalog.Capture.
        foreach (string table in new[] { "archive_posts", "archive_attachments" })
        {
            foreach (string operation in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                string deleteOld = operation == "INSERT" ? "" : DeleteObservation("OLD");
                string deleteNew = operation == "DELETE" ? "" : DeleteObservation("NEW");
                using SqliteCommand trigger = Command(connection, transaction, $"""
                    CREATE TRIGGER IF NOT EXISTS {table}_observation_{operation} AFTER {operation} ON {table}
                    BEGIN {deleteOld} {deleteNew} END;
                    """);
                trigger.ExecuteNonQuery();
            }
        }

        static string DeleteObservation(string row) => $"""
            DELETE FROM archive_capture_observations
            WHERE source={row}.source AND board={row}.board AND thread={row}.thread AND post={row}.post;
            """;
    }

    internal static string? ReadCaptureUrl(SqliteConnection connection, SqliteTransaction transaction, ResourceId id)
    {
        using SqliteCommand command = Command(connection, transaction,
            "SELECT url FROM archive_threads WHERE source=$source AND board=$board AND thread=$thread");
        AddId(command, id);
        return command.ExecuteScalar() as string;
    }

    internal static void RebuildCaptureQuotes(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, string url, CancellationToken token)
    {
        using SqliteCommand clear = Command(connection, transaction,
            "DELETE FROM archive_quotes WHERE source=$source AND board=$board AND thread=$thread");
        AddId(clear, id);
        clear.ExecuteNonQuery();
        using SqliteCommand bodies = Command(connection, transaction, """
            SELECT post,fields,html FROM archive_posts
            WHERE source=$source AND board=$board AND thread=$thread AND html IS NOT NULL
            """);
        AddId(bodies, id);
        using SqliteDataReader rows = bodies.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            InsertPostQuotes(connection, transaction, id, url,
                new CapturedPost(rows.GetString(0), 0, (PostFieldPresence)rows.GetInt32(1), Html: rows.GetString(2)));
        }
    }

    internal sealed class CaptureDelta : IDisposable
    {
        private readonly Dictionary<string, byte[]> _observations = new(StringComparer.Ordinal);
        private readonly SqliteCommand _post, _attachments, _record;
        private readonly IncrementalHash _hash;

        internal CaptureDelta(SqliteConnection connection, SqliteTransaction transaction, ResourceId id, CancellationToken token)
        {
            using (SqliteCommand command = Command(connection, transaction, """
                SELECT post,digest FROM archive_capture_observations WHERE source=$source AND board=$board AND thread=$thread
                """))
            {
                AddId(command, id);
                using SqliteDataReader rows = command.ExecuteReader();
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    _observations.Add(rows.GetString(0), rows.GetFieldValue<byte[]>(1));
                }
            }
            _post = ForPost("""
                SELECT post,ordinal,fields,posted_at,subject,author,html,is_deleted,attachments_were_null
                FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread AND post=$post
                """);
            _attachments = ForPost("""
                SELECT post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5,
                    width,height,is_deleted,expected_sha256,attachment_revision_key,expected_sha1,provider_size_hint_json
                FROM archive_attachments WHERE source=$source AND board=$board AND thread=$thread AND post=$post ORDER BY position
                """);
            _record = ForPost("""
                INSERT INTO archive_capture_observations(source,board,thread,post,digest) VALUES($source,$board,$thread,$post,$digest)
                ON CONFLICT(source,board,thread,post) DO UPDATE SET digest=excluded.digest
                """);
            _record.Parameters.Add("$digest", SqliteType.Blob);
            _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            SqliteCommand ForPost(string sql)
            {
                SqliteCommand command = Command(connection, transaction, sql);
                AddId(command, id);
                command.Parameters.Add("$post", SqliteType.Text);
                return command;
            }
        }

        internal void Digest(CapturedPost post, Span<byte> digest)
        {
            // Hash text directly as UTF-16 to avoid recoding or escaping an entire post.
            // Each nullable field is framed independently, and attachments are the final field.
            Span<byte> fields = stackalloc byte[21];
            BinaryPrimitives.WriteInt64LittleEndian(fields, post.Ordinal);
            BinaryPrimitives.WriteInt64LittleEndian(fields[8..], post.PostedAt?.UtcTicks ?? -1);
            BinaryPrimitives.WriteInt32LittleEndian(fields[16..], (int)post.Fields);
            fields[20] = post.IsDeleted ? (byte)1 : (byte)0;
            _hash.AppendData(fields);
            AppendText(post.Subject);
            AppendText(post.Author);
            AppendText(post.Html);
            _hash.AppendData(post.Attachments switch
            {
                null => "null"u8,
                { Count: 0 } => "[]"u8,
                _ => JsonSerializer.SerializeToUtf8Bytes(post.Attachments)
            });
            _hash.GetHashAndReset(digest);
        }

        private void AppendText(string? value)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, value?.Length ?? -1);
            _hash.AppendData(length);
            _hash.AppendData(MemoryMarshal.AsBytes(value.AsSpan()));
        }

        internal bool Matches(string post, ReadOnlySpan<byte> digest) =>
            _observations.TryGetValue(post, out byte[]? previous) && digest.SequenceEqual(previous);

        internal CapturedPost? ReadPost(string post, CancellationToken token)
        {
            _post.Parameters["$post"].Value = post;
            using SqliteDataReader row = _post.ExecuteReader();
            if (!row.Read()) return null;
            _attachments.Parameters["$post"].Value = post;
            using SqliteDataReader attachments = _attachments.ExecuteReader();
            List<CapturedAttachment>? items = null;
            while (attachments.Read())
            {
                token.ThrowIfCancellationRequested();
                (items ??= new()).Add(ReadCapturedAttachment(attachments));
            }
            return ReadCapturedPost(row, post, items);
        }

        internal void Record(string post, ReadOnlySpan<byte> digest)
        {
            _record.Parameters["$post"].Value = post;
            _record.Parameters["$digest"].Value = digest.ToArray();
            _record.ExecuteNonQuery();
        }

        public void Dispose()
        {
            _post.Dispose();
            _attachments.Dispose();
            _record.Dispose();
            _hash.Dispose();
        }
    }
}
