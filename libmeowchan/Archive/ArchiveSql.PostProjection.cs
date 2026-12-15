using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

internal static partial class ArchiveSql
{
    // Bounded IN lists: the caller's selection is small, chunks keep any count under SQLite's parameter limit.
    private const int ExcerptChunk = 200;

    /// <summary>
    /// P-056: the opening post and the latest <paramref name="recent"/> other posts of one thread in one transaction. Only
    /// the post keys of the whole thread are read (from the covering archive_post_order index); the selected posts and
    /// their attachments are then read by primary key with the same columns and old-schema fallbacks as
    /// <see cref="ReadThreadSnapshot"/>. Positions use the same <see cref="ArchivePostOrder"/> contract as a full read.
    /// </summary>
    internal static ArchivedThreadExcerpt? ReadThreadExcerpt(SqliteConnection connection, SqliteTransaction transaction, ResourceId id,
        int recent, CancellationToken cancellationToken)
    {
        ArchiveThreadSummary? summary = ReadSummary(connection, transaction, id);
        if (summary == null) return null;
        bool? storedOrder = ReadPostOrder(connection, transaction, id);
        List<CapturedPost> keys = new List<CapturedPost>();
        using (SqliteCommand command = Command(connection, transaction,
            "SELECT post,ordinal FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread ORDER BY ordinal,post"))
        {
            AddId(command, id);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if ((keys.Count & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                keys.Add(new CapturedPost(reader.GetString(0), reader.GetInt64(1), PostFieldPresence.None));
            }
        }
        // The same comparator and the same whole-thread decimal decision as ArchivedThreadView.
        CapturedPost[] order = ArchivePostOrder.Sort(id, keys, storedOrder);
        bool usesDecimalOrder = (storedOrder ?? ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(id.Source))
            && order.All(post => post.PostId.Length > 0 && post.PostId.All(character => character is >= '0' and <= '9'));
        int openingIndex = -1;
        if (ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(id.Source))
            openingIndex = Array.FindIndex(order, post => string.Equals(post.PostId, id.Thread, StringComparison.Ordinal));
        else if (order.Length > 0) openingIndex = 0;

        SortedSet<int> selected = new SortedSet<int>();
        if (openingIndex >= 0) selected.Add(openingIndex);
        int taken = 0;
        for (int index = order.Length - 1; index >= 0 && taken < recent; index--)
        {
            if (index == openingIndex) continue;
            selected.Add(index);
            taken++;
        }
        int[] indexes = selected.ToArray();
        string[] postIds = indexes.Select(index => order[index].PostId).ToArray();
        Dictionary<string, CapturedPost> posts = ReadExcerptPosts(connection, transaction, id, postIds, cancellationToken);
        CapturedPost[] ordered = new CapturedPost[indexes.Length];
        for (int position = 0; position < indexes.Length; position++)
            ordered[position] = posts.TryGetValue(postIds[position], out CapturedPost? post) ? post
                : throw new InvalidDataException("An archive post disappeared within its read transaction.");
        cancellationToken.ThrowIfCancellationRequested();
        return new ArchivedThreadExcerpt(summary, ReadMediaDirectories(connection, transaction, id), storedOrder, usesDecimalOrder,
            Path.IsPathFullyQualified(connection.DataSource) ? Path.GetDirectoryName(connection.DataSource) : null,
            order.Length, openingIndex >= 0 ? order[openingIndex].PostId : null, indexes, ordered);
    }

    private static Dictionary<string, CapturedPost> ReadExcerptPosts(SqliteConnection connection, SqliteTransaction transaction,
        ResourceId id, IReadOnlyList<string> postIds, CancellationToken cancellationToken)
    {
        Dictionary<string, CapturedPost> result = new Dictionary<string, CapturedPost>(postIds.Count, StringComparer.Ordinal);
        if (postIds.Count == 0) return result;
        string attachmentColumns = AttachmentDimensionsColumns(connection, transaction) + ",is_deleted"
            + AttachmentIntegrityColumns(connection, transaction);
        string presenceColumn = PostAttachmentPresenceColumn(connection, transaction);
        for (int start = 0; start < postIds.Count; start += ExcerptChunk)
        {
            string[] chunk = postIds.Skip(start).Take(ExcerptChunk).ToArray();
            string filter = string.Join(",", Enumerable.Range(0, chunk.Length).Select(index => "$p" + index));
            Dictionary<string, List<CapturedAttachment>> attachments = new Dictionary<string, List<CapturedAttachment>>(StringComparer.Ordinal);
            using (SqliteCommand command = Command(connection, transaction, """
                SELECT post,position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5
                """ + attachmentColumns + "\n" + $"""
                FROM archive_attachments WHERE source=$source AND board=$board AND thread=$thread AND post IN ({filter})
                ORDER BY post,position
                """))
            {
                AddId(command, id);
                for (int index = 0; index < chunk.Length; index++) command.Parameters.AddWithValue("$p" + index, chunk[index]);
                using SqliteDataReader reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string post = reader.GetString(0);
                    if (!attachments.TryGetValue(post, out List<CapturedAttachment>? list))
                        attachments.Add(post, list = new List<CapturedAttachment>());
                    // Column for column the attachment mapping of ReadThreadSnapshot.
                    list.Add(new CapturedAttachment(reader.GetInt32(1), NullableString(reader, 2), reader.GetString(3),
                        NullableString(reader, 4), NullableString(reader, 5), NullableString(reader, 6),
                        reader.IsDBNull(7) ? null : reader.GetInt64(7), NullableString(reader, 8), reader.GetInt32(11) == 1)
                        { Width = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                            Height = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                            ExpectedSha256 = NullableString(reader, 12), AttachmentRevisionKey = NullableString(reader, 13),
                            ExpectedSha1 = NullableString(reader, 14), ProviderSizeHint = ReadSizeHint(NullableString(reader, 15)) });
                }
            }
            using SqliteCommand postsCommand = Command(connection, transaction, $"""
                SELECT post,ordinal,fields,posted_at,subject,author,html,is_deleted,{presenceColumn}
                FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread AND post IN ({filter})
                """);
            AddId(postsCommand, id);
            for (int index = 0; index < chunk.Length; index++) postsCommand.Parameters.AddWithValue("$p" + index, chunk[index]);
            using SqliteDataReader postsReader = postsCommand.ExecuteReader();
            while (postsReader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string post = postsReader.GetString(0);
                PostFieldPresence fields = (PostFieldPresence)postsReader.GetInt32(2);
                if ((fields & ~PostFieldPresence.All) != 0) throw new InvalidDataException("The archive contains invalid post field flags.");
                bool hasAttachments = attachments.TryGetValue(post, out List<CapturedAttachment>? list);
                bool attachmentsWereNull = ReadPostAttachmentPresence(postsReader, 8, fields, hasAttachments);
                result[post] = new CapturedPost(post, postsReader.GetInt64(1), fields,
                    postsReader.IsDBNull(3) ? null : ParseDate(postsReader.GetString(3)), NullableString(postsReader, 4),
                    NullableString(postsReader, 5), NullableString(postsReader, 6), postsReader.GetInt32(7) == 1,
                    attachmentsWereNull ? null : hasAttachments
                        ? Array.AsReadOnly(list!.ToArray()) : Array.Empty<CapturedAttachment>());
            }
        }
        return result;
    }
}
