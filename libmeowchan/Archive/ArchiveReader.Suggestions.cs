using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Admission;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    public Task<ArchiveIdentityPage<string>> ReadSourceIdentitiesAsync(int limit = 256, CancellationToken cancellationToken = default)
    {
        if (limit < 1 || limit > 256) throw new ArgumentOutOfRangeException(nameof(limit));
        return ReadAsync((connection, transaction) => ArchiveSql.ReadSourceIdentities(connection, transaction, limit, cancellationToken), cancellationToken);
    }

    public Task<ArchiveIdentityPage<ArchiveBoardIdentity>> ReadBoardIdentitiesAsync(string? source = null, int limit = 2048, CancellationToken cancellationToken = default)
    {
        if (limit < 1 || limit > 2048) throw new ArgumentOutOfRangeException(nameof(limit));
        if (source != null && (string.IsNullOrWhiteSpace(source) || source.Contains('\0'))) throw new ArgumentException("Invalid source identity.", nameof(source));
        return ReadAsync((connection, transaction) => ArchiveSql.ReadBoardIdentities(connection, transaction, source, limit, cancellationToken), cancellationToken);
    }

    internal const int BoardTitleHistoryMaximum = 50_000;

    // Called on the title-mining worker. Materialize the titles and release the SQLite snapshot before mining.
    internal static IReadOnlyList<BoardTitleHistory> ReadBoardTitleHistory(string profileDirectory, string source, string board, int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > BoardTitleHistoryMaximum) throw new ArgumentOutOfRangeException(nameof(limit));
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(board);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(Path.GetFullPath(profileDirectory), "archive.db");
        if (!File.Exists(path)) throw new FileNotFoundException("The profile has no archive catalog.", path);
        return ReadSnapshot(path, (connection, transaction) => ArchiveSql.ReadBoardTitleHistory(connection, transaction,
            source, board, limit, cancellationToken), cancellationToken);
    }
}
