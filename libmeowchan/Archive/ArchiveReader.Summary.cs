using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Archive;

internal sealed record ArchivedThreadFacts(DateTimeOffset? CreatedAt, DateTimeOffset? LastPostAt, int PostCount, int ReplyCount,
    string? OpeningHtml, IReadOnlyList<string> MediaDirectories);

internal sealed record ArchiveReadIdentity(long Epoch, RegularProfileFileIdentity Database, RegularProfileFileIdentity? Wal);

internal sealed record InspectorArchiveRead(ArchivedThreadView? Thread, IReadOnlyList<string>? ReusedDirectories, ArchiveReadIdentity? Identity);

public sealed partial class ArchiveReader
{
    /// <summary>Reads one thread's local metadata without loading posts or accessing media files.</summary>
    public Task<ArchiveThreadSummary?> ReadThreadSummaryAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadSummary(connection, transaction, id), cancellationToken);
    }

    internal Task<InspectorArchiveRead> ReadInspectorArchiveAsync(ResourceId id, ArchiveThreadSummary? previousSummary,
        ArchiveReadIdentity? previousIdentity, CancellationToken token)
    {
        ArchiveValidation.ValidateId(id);
        return AdmitRead(() => Task.Run(() =>
        {
            ArchiveReadIdentity? before = InspectArchiveIdentity();
            bool canReuse = before != null && before == previousIdentity && previousSummary != null;
            var result = ReadSnapshot(DatabasePath, (connection, transaction) =>
                canReuse && ArchiveSql.ReadSummary(connection, transaction, id) == previousSummary
                    ? new InspectorArchiveRead(null, ArchiveSql.ReadMediaDirectories(connection, transaction, id), before)
                    : new InspectorArchiveRead(ArchiveSql.ReadThreadSnapshot(connection, transaction, id, token), null, before),
                token, _databaseGate, _databaseEpoch);
            ArchiveReadIdentity? after = InspectArchiveIdentity();
            if (before == after) return result;
            if (result.ReusedDirectories == null) return result with { Identity = null };
            // The archive changed across the reuse check. Read the current thread in its own transaction.
            var thread = ReadSnapshot(DatabasePath, (connection, transaction) =>
                ArchiveSql.ReadThreadSnapshot(connection, transaction, id, token), token, _databaseGate, _databaseEpoch);
            return new InspectorArchiveRead(thread, null, null);
        }, token));
    }

    private ArchiveReadIdentity? InspectArchiveIdentity()
    {
        if (RegularProfileFile.TryGetIdentity(DatabasePath) is not { } database) return null;
        string walPath = DatabasePath + "-wal";
        if (OperatingSystem.IsWindows())
        {
            // A live writer can defer publication of change times. A write-denying handle and USN prove quiescence.
            try
            {
                using var file = RegularProfileFile.OpenRead(DatabasePath);
                if (RegularProfileFile.TryGetStableWindowsHandleIdentity(file, deniesWriters: true) is not { } stable
                    || stable.Identity != database) return null;
                database = database with { ChangeSequence = stable.ChangeSequence };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }
        else if (!HasSettledUnixIdentity(database)) return null;

        if (RegularProfileFile.TryGetIdentity(walPath) is { } wal)
            return !OperatingSystem.IsWindows() && HasSettledUnixIdentity(wal) ? new(_databaseEpoch, database, wal) : null;
        try { _ = File.GetAttributes(walPath); }
        catch (FileNotFoundException) { return new(_databaseEpoch, database, null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool HasSettledUnixIdentity(RegularProfileFileIdentity identity)
    {
        if (identity.Inode == 0 || identity.ChangedNanoseconds == 0) return false;
        // A filesystem can coalesce timestamps for writes in the same clock tick. Do not retain a snapshot from
        // a freshly changed file, even when both samples around the transaction report the same timestamp.
        long changedMs = identity.ChangedSeconds * 1000 + identity.ChangedNanoseconds / 1_000_000;
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - changedMs >= 50;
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
