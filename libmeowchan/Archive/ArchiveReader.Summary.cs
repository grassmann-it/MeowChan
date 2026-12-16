using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

internal sealed record ArchivedThreadFacts(DateTimeOffset? CreatedAt, DateTimeOffset? LastPostAt, int PostCount, int ReplyCount,
    string? OpeningHtml, IReadOnlyList<string> MediaDirectories);

public sealed partial class ArchiveReader
{
    /// <summary>Reads one thread's local metadata without loading posts or accessing media files.</summary>
    public Task<ArchiveThreadSummary?> ReadThreadSummaryAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadSummary(connection, transaction, id), cancellationToken);
    }

    internal Task<(ArchiveThreadSummary? Summary, IReadOnlyList<string> Directories)> ReadThreadSummaryAndDirectoriesAsync(
        ResourceId id, CancellationToken token)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => (ArchiveSql.ReadSummary(connection, transaction, id),
            ArchiveSql.ReadMediaDirectories(connection, transaction, id)), token);
    }

    internal Task<ArchivedThreadFacts> ReadThreadFactsAsync(ResourceId id, bool includePosts, CancellationToken token)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) =>
        {
            IReadOnlyList<string> directories = ArchiveSql.ReadMediaDirectories(connection, transaction, id);
            if (!includePosts) return new ArchivedThreadFacts(null, null, 0, 0, null, directories);

            // Match the reader's opening-post selection, even for an archive missing the original 4chan/8kun post.
            string opening = ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(id.Source)
                ? "AND post=$thread" : "ORDER BY ordinal,post LIMIT 1";
            using var command = ArchiveSql.Command(connection, transaction, $"""
                WITH opening AS (
                    SELECT posted_at, html
                    FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread {opening}
                )
                SELECT count(*), max(posted_at), (SELECT posted_at FROM opening),
                    count(*) - (SELECT count(*) FROM opening), (SELECT html FROM opening)
                FROM archive_posts WHERE source=$source AND board=$board AND thread=$thread
                """);
            ArchiveSql.AddIdParameters(command);
            ArchiveSql.BindIdParameters(command, id);
            token.ThrowIfCancellationRequested();
            using var row = command.ExecuteReader();
            row.Read(); // Aggregation returns a row even for an empty thread.
            DateTimeOffset? Date(int column) => row.IsDBNull(column) ? null
                : DateTimeOffset.ParseExact(row.GetString(column), "O", CultureInfo.InvariantCulture);
            return new ArchivedThreadFacts(Date(2), Date(1), row.GetInt32(0), row.GetInt32(3),
                row.IsDBNull(4) ? null : row.GetString(4), directories);
        }, token);
    }
}
