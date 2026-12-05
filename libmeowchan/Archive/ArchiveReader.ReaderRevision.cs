using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    /// <summary>
    /// Reads only the thread's revision by its primary key (no post count, no posts, no media access).
    /// Null when the thread is not in the catalog. The live reader polls this and reads the thread only
    /// when the revision differs from the one it last inspected.
    /// </summary>
    public Task<long?> ReadThreadRevisionAsync(ResourceId id, CancellationToken cancellationToken = default)
    {
        ArchiveValidation.ValidateId(id);
        return ReadAsync((connection, transaction) => ArchiveSql.ReadReaderThreadRevision(connection, transaction, id), cancellationToken);
    }
}
