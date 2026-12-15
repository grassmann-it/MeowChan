using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

public sealed partial class ArchiveReader
{
    /// <summary>
    /// The recorded media directories of several threads in one read snapshot (P-084). Every requested
    /// thread has an entry, empty when no directory row exists; the result equals one
    /// <see cref="GetMediaDirectoriesAsync"/> call per thread on every supported schema version.
    /// </summary>
    internal Task<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>> GetMediaDirectoriesBatchAsync(
        IReadOnlyCollection<ResourceId> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (ResourceId id in ids) ArchiveValidation.ValidateId(id);
        ResourceId[] distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            return Task.FromResult<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>>(
                new ReadOnlyDictionary<ResourceId, IReadOnlyList<string>>(new Dictionary<ResourceId, IReadOnlyList<string>>()));
        return ReadAsync((connection, transaction) => ArchiveSql.ReadMediaDirectoriesBatch(connection, transaction, distinct,
            cancellationToken), cancellationToken);
    }
}
