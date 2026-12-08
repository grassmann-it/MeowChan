using System;
using MeowChan.Archive;
using MeowChan.Persistence;

namespace MeowChan.Gallery;

/// <summary>A checked first view available while the rest of the persisted index is still loading.</summary>
internal sealed record ArchiveIndexPreview(MediaLibrarySnapshot Snapshot, int ThreadCount, RegularProfileFileIdentity File,
    int DecodedBytes);

internal sealed class ArchiveIndexPreviewLimits
{
    internal const int DefaultColdPageSize = 4, MinimumColdPageSize = 1, MaximumColdPageSize = ArchiveReader.MediaIndexPageSize;
    internal const int DefaultThreadLimit = 50, MinimumThreadLimit = 1, MaximumThreadLimit = 200;
    internal const int DefaultEntryLimit = 64, MinimumEntryLimit = 1, MaximumEntryLimit = 256;
    internal const int DefaultPayloadKiB = 256, MinimumPayloadKiB = 32, MaximumPayloadKiB = 1024;

    internal static ArchiveIndexPreviewLimits Default { get; } = new();

    internal ArchiveIndexPreviewLimits(int coldPageSize = DefaultColdPageSize, int threadLimit = DefaultThreadLimit,
        int entryLimit = DefaultEntryLimit, int payloadKiB = DefaultPayloadKiB)
    {
        ColdPageSize = Math.Clamp(coldPageSize, MinimumColdPageSize, MaximumColdPageSize);
        ThreadLimit = Math.Clamp(threadLimit, MinimumThreadLimit, MaximumThreadLimit);
        EntryLimit = Math.Clamp(entryLimit, MinimumEntryLimit, MaximumEntryLimit);
        PartBytes = Math.Clamp(payloadKiB, MinimumPayloadKiB, MaximumPayloadKiB) * 1024 / 2;
    }

    internal int ColdPageSize { get; }
    internal int ThreadLimit { get; }
    internal int EntryLimit { get; }
    // Keep room for each consumer even when the other has unusually large records.
    internal int PartBytes { get; }
}
