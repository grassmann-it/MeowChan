using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Diagnostics;
using Microsoft.Data.Sqlite;

namespace MeowChan.Archive;

/// <summary>
/// Catalog-only metadata for an archive list row. An attachment does not imply that its file exists.
/// <see cref="FirstPostId"/> identifies the opening post when present, or the first stored post otherwise.
/// <see cref="FirstAttachment"/> and <see cref="Attachments"/> describe that post's attachments in position order (at most 32).
/// </summary>
public sealed record ArchiveThreadPreview(ResourceId Id, string? FirstPostId,
    string FirstCapturedText, CapturedAttachment? FirstAttachment)
{
    /// <summary>
    /// The text of the post whose ID equals the thread ID. A partial archive without that post leaves this empty.
    /// </summary>
    public string OpeningText { get; init; } = string.Empty;
    internal string VisibleOpeningTitle { get; init; } = string.Empty;

    /// <summary>The preview post's attachments by position (ascending); empty when it has none.</summary>
    public IReadOnlyList<CapturedAttachment> Attachments { get; init; } =
        FirstAttachment == null ? Array.Empty<CapturedAttachment>() : new[] { FirstAttachment };
}

public sealed partial class ArchiveReader
{
    internal const int MaximumPreviewCount = 100;
    private const int MaximumPreviewTextLength = 400;
    // A documented read bound per thread, not a user limit: boards allow a handful of files per post; the cap only keeps one
    // preview read small for imported data with an extreme attachment count.
    private const int MaximumPreviewAttachments = 32;

    // Both the list and its thumbnail must prefer the thread ID, then the first stored post.
    // The fallback walks the covering archive_post_order index only to its first match.
    private const string ListPreviewPostIdSql = """
        COALESCE(
            (SELECT op.post FROM archive_posts op
                WHERE op.source=t.source AND op.board=t.board AND op.thread=t.thread AND op.post=t.thread),
            (SELECT first.post FROM archive_posts first
                WHERE first.source=t.source AND first.board=t.board AND first.thread=t.thread
                ORDER BY first.ordinal,first.post LIMIT 1))
        """;

    internal sealed record ListPreviewPost(CapturedPost Post, IReadOnlyList<string> MediaDirectories, string? ProfileDirectory)
    {
        internal IEnumerable<CapturedAttachment> Candidates =>
            (Post.Attachments ?? Array.Empty<CapturedAttachment>()).Take(MaximumPreviewAttachments);
    }

    internal Task<ListPreviewPost?> ReadListPreviewPostAsync(ResourceId id, string postId, CancellationToken cancellationToken)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync<ListPreviewPost?>((connection, transaction) =>
        {
            // Recheck the selected identity even when the ordinal or revision could have been reused.
            // A card for a former opening post must never show a different post's medium.
            using SqliteCommand selection = ArchiveSql.Command(connection, transaction, $"""
                SELECT t.revision FROM archive_threads t
                WHERE t.source=$source AND t.board=$board AND t.thread=$thread AND $post={ListPreviewPostIdSql}
                """);
            ArchiveSql.AddId(selection, id);
            selection.Parameters.AddWithValue("$post", postId);
            if (selection.ExecuteScalar() is not long revision) return null;

            var posts = ArchiveSql.ReadPostsById(connection, transaction, id, [postId], cancellationToken);
            if (!posts.TryGetValue(postId, out CapturedPost? post)) return null;
            var directories = ArchiveSql.ReadMediaDirectories(connection, transaction, id);
            PerformanceDiagnostics.Record("archive.posts.read", "list-preview", revision: revision, value: posts.Count);
            return new ListPreviewPost(post, directories,
                Path.IsPathFullyQualified(connection.DataSource) ? Path.GetDirectoryName(connection.DataSource) : null);
        }, cancellationToken);
    }

    /// <summary>
    /// Reads at most 100 list previews from one local catalog snapshot. Missing thread IDs are omitted.
    /// This never reads media directories, manifests, files or the network.
    /// </summary>
    public Task<IReadOnlyDictionary<ResourceId, ArchiveThreadPreview>> ReadThreadPreviewsAsync(
        IReadOnlyList<ResourceId> ids, CancellationToken cancellationToken = default) =>
        ReadThreadPreviewsAsync(ids, titleThreads: null, showTitleSpoilers: false, cancellationToken);

    internal Task<IReadOnlyDictionary<ResourceId, ArchiveThreadPreview>> ReadThreadPreviewsAsync(
        IReadOnlyList<ResourceId> ids, IReadOnlySet<ResourceId>? titleThreads, bool showTitleSpoilers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count > MaximumPreviewCount) throw new ArgumentOutOfRangeException(nameof(ids));
        foreach (ResourceId id in ids) ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ReadPreviews(connection, transaction, ids, titleThreads,
            showTitleSpoilers, cancellationToken), cancellationToken);
    }

    private static IReadOnlyDictionary<ResourceId, ArchiveThreadPreview> ReadPreviews(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ResourceId> ids,
        IReadOnlySet<ResourceId>? titleThreads, bool showTitleSpoilers, CancellationToken cancellationToken)
    {
        Dictionary<ResourceId, ArchiveThreadPreview> previews = new();
        int version = ArchiveSql.GetPragma(connection, "user_version", transaction);
        // Decimal sources can share ordinals across posts. Their text IDs do not sort in numeric order.
        using SqliteCommand postCommand = ArchiveSql.Command(connection, transaction, $"""
            SELECT p.post, substr(p.html,1,8192),
                CASE WHEN $title AND (p.post=t.thread OR (NOT $byNumber AND p.ordinal=0))
                    AND (p.fields & $htmlField) != 0 THEN p.html END, p.ordinal
            FROM archive_threads t
            LEFT JOIN archive_posts p ON p.source=t.source AND p.board=t.board AND p.thread=t.thread
                AND p.post={ListPreviewPostIdSql}
            WHERE t.source=$source AND t.board=$board AND t.thread=$thread
            """);
        postCommand.Parameters.Add("$source", SqliteType.Text);
        postCommand.Parameters.Add("$board", SqliteType.Text);
        postCommand.Parameters.Add("$thread", SqliteType.Text);
        postCommand.Parameters.Add("$byNumber", SqliteType.Integer);
        postCommand.Parameters.Add("$title", SqliteType.Integer);
        postCommand.Parameters.AddWithValue("$htmlField", (int)PostFieldPresence.Html);
        postCommand.Prepare();
        using SqliteCommand attachmentCommand = ArchiveSql.Command(connection, transaction, """
            SELECT position,media_id,variant,url,original_name,planned_path,expected_size,expected_md5
            """ + ArchiveSql.AttachmentDimensionsColumns(version) + ",is_deleted"
            + ArchiveSql.AttachmentIntegrityColumns(version) + "\n" + """
            FROM archive_attachments
            WHERE source=$source AND board=$board AND thread=$thread AND post=$post
            ORDER BY position LIMIT $limit
            """);
        attachmentCommand.Parameters.Add("$source", SqliteType.Text);
        attachmentCommand.Parameters.Add("$board", SqliteType.Text);
        attachmentCommand.Parameters.Add("$thread", SqliteType.Text);
        attachmentCommand.Parameters.Add("$post", SqliteType.Text);
        attachmentCommand.Parameters.AddWithValue("$limit", MaximumPreviewAttachments);
        attachmentCommand.Prepare();
        foreach (ResourceId id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetId(postCommand, id);
            bool byNumber = ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(id.Source);
            postCommand.Parameters["$byNumber"].Value = byNumber;
            postCommand.Parameters["$title"].Value = titleThreads?.Contains(id) == true;
            using SqliteDataReader post = postCommand.ExecuteReader();
            if (!post.Read()) continue;
            string? postId = post.IsDBNull(0) ? null : post.GetString(0);
            string text = post.IsDBNull(1) ? "" : ArchiveText.PlainText(post.GetString(1)).Trim();
            if (text.Length > MaximumPreviewTextLength)
                text = text[..MaximumPreviewTextLength].TrimEnd();
            string title = post.IsDBNull(2) ? string.Empty : ThreadTitleText.FromHtml(post.GetString(2), showTitleSpoilers);
            // An incomplete capture may start with a reply. Never turn its text into a thread title.
            bool opening = postId != null && (postId == id.Thread || !byNumber && post.GetInt64(3) == 0);
            post.Close();

            List<CapturedAttachment> attachments = new();
            if (postId != null)
            {
                SetId(attachmentCommand, id);
                attachmentCommand.Parameters["$post"].Value = postId;
                using SqliteDataReader media = attachmentCommand.ExecuteReader();
                while (media.Read())
                    attachments.Add(new CapturedAttachment(media.GetInt32(0), media.IsDBNull(1) ? null : media.GetString(1),
                        media.GetString(2), media.IsDBNull(3) ? null : media.GetString(3),
                        media.IsDBNull(4) ? null : media.GetString(4), media.IsDBNull(5) ? null : media.GetString(5),
                        media.IsDBNull(6) ? null : media.GetInt64(6), media.IsDBNull(7) ? null : media.GetString(7),
                        media.GetInt32(10) != 0)
                        { Width = media.IsDBNull(8) ? null : media.GetInt32(8),
                            Height = media.IsDBNull(9) ? null : media.GetInt32(9),
                            ExpectedSha256 = media.IsDBNull(11) ? null : media.GetString(11),
                            AttachmentRevisionKey = media.IsDBNull(12) ? null : media.GetString(12),
                            ExpectedSha1 = media.IsDBNull(13) ? null : media.GetString(13),
                            ProviderSizeHint = ArchiveSql.ReadSizeHint(media.IsDBNull(14) ? null : media.GetString(14)) });
            }
            previews[id] = new ArchiveThreadPreview(id, postId, text, attachments.Count > 0 ? attachments[0] : null)
                { Attachments = attachments.ToArray(),
                    VisibleOpeningTitle = title,
                    OpeningText = opening ? text : string.Empty };
        }
        return new ReadOnlyDictionary<ResourceId, ArchiveThreadPreview>(previews);
    }

    private static void SetId(SqliteCommand command, ResourceId id)
    {
        command.Parameters["$source"].Value = id.Source;
        command.Parameters["$board"].Value = id.Board;
        command.Parameters["$thread"].Value = id.Thread!;
    }
}
