using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

public sealed partial class ArchiveCatalog
{
    // The running inventory shares the live catalog reader with watch binding. Each requested
    // slice sees a new transaction and releases the database pin before opening any media.
    internal Task<MediaIndexPage> ReadInventoryPageAsync(ArchiveThreadCursor? after, CancellationToken token)
    {
        if (after is { } cursor) ArchiveValidation.ValidateId(cursor.Id);
        return ReadSnapshotAsync((db, tx) => ArchiveReader.ReadMediaIndexPage(db, tx, after, null, token), token);
    }

    internal Task<IReadOnlyList<string>> ReadInventoryDirectoriesAsync(ResourceId id, CancellationToken token)
    {
        ArchiveValidation.ValidateId(id);
        return ReadSessionSnapshotAsync((session, tx) => ArchiveSql.ReadMediaDirectories(session.Connection, tx, id, session), token);
    }

    internal Task<ArchiveLocalFileCheckThread?> ReadInventoryClaimsAsync(ResourceId id, CancellationToken token) =>
        ReadSessionSnapshotAsync((session, tx) => ArchiveReader.ReadLocalFileCheckThread(session.Connection, tx, id, token, session, ArchiveSql.SchemaVersion), token);
}
