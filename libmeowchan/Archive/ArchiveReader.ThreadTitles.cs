using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    internal Task<(long Revision, string Title, string OpeningText)?> ReadThreadTitleAsync(
        ResourceId id, bool showSpoilers, CancellationToken token)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync<(long, string, string)?>((connection, transaction) =>
        {
            using var command = ArchiveSql.Command(connection, transaction, """
                SELECT t.revision,t.title,p.html
                FROM archive_threads t
                LEFT JOIN archive_posts p ON p.source=t.source AND p.board=t.board AND p.thread=t.thread AND p.post=CASE WHEN $byNumber THEN t.thread ELSE
                    (SELECT op.post FROM archive_posts op
                     WHERE op.source=t.source AND op.board=t.board AND op.thread=t.thread
                     ORDER BY op.ordinal,op.post LIMIT 1) END
                    AND (p.post=t.thread OR p.ordinal=0)
                    AND (p.fields & $htmlField) != 0
                WHERE t.source=$source AND t.board=$board AND t.thread=$thread
                """);
            ArchiveSql.AddId(command, id);
            command.Parameters.AddWithValue("$byNumber", ArchivePostOrder.ThreadNumberIdentifiesOpeningPost(id.Source));
            command.Parameters.AddWithValue("$htmlField", (int)PostFieldPresence.Html);
            using var row = command.ExecuteReader();
            if (!row.Read()) return null;
            string title = row.GetString(1);
            return (row.GetInt64(0), title, !string.IsNullOrWhiteSpace(title) || row.IsDBNull(2)
                ? string.Empty : ThreadTitleText.FromHtml(row.GetString(2), showSpoilers));
        }, token);
    }
}
