using System;
using System.Collections.Generic;

namespace MeowChan.Storage;

internal enum StorageRelocationScope { SelectedThreads, AllManaged }
internal enum StorageRelocationState { Copying, Switching, WaitingForTransfers, Paused, Blocked, Completed }
internal enum StorageRelocationIssueCode
{
    UnsafePath, DeviceChanged, InsufficientSpace, PendingTransfer, MissingMedia, SharedDirectory,
    UnmanagedEntries, ProfileOwned, ExternalFolder, Collision, UnresolvedReference, ProtectedSource, StoppedByUser, IoFailure,
    UnownedSource, LegacyTrashReservation, InventoryChanged, UnpublishedCopyRetained
}

internal sealed record StorageRelocationRequest(string DestinationRoot, StorageRelocationScope Scope,
    IReadOnlyList<ResourceId>? Threads = null, bool IncludeBooru = false, string? PreviousRoot = null,
    bool PrivateDestination = false);

internal sealed record StorageRelocationIssue(StorageRelocationIssueCode Code, string Path, string Detail,
    bool BlocksStart = false);

internal sealed record StorageRelocationCandidate(string Directory, IReadOnlyList<ResourceId> Threads,
    int FileCount, long Bytes, bool WaitingForTransfers, bool IncludesBooru, bool MayRelease);

internal sealed record StorageRelocationPreview(string DestinationRoot, IReadOnlyList<StorageRelocationCandidate> Candidates,
    IReadOnlyList<string> SourceRoots, long Bytes, long? AvailableBytes, long ReserveBytes,
    IReadOnlyList<StorageRelocationIssue> Findings)
{
    internal string? TargetIdentity { get; init; }
    internal string? SourceFingerprint { get; init; }
    internal bool CanStart => TargetIdentity != null && SourceFingerprint != null && !Findings.AnyBlocksStart();
}

internal sealed record StorageRelocationStatus(Guid OperationId, StorageRelocationRequest Request,
    StorageRelocationState State, long CopiedBytes, long SwitchedBytes, long ReleasedBytes, long ProtectedBytes,
    bool ReleaseRequested, IReadOnlyList<StorageRelocationIssue> Findings, bool CanReleaseSources);

internal static class StorageRelocationIssues
{
    internal const string UnpublishedCopyReleaseUnsupportedDetail =
        "The unpublished copy remains here because this platform cannot delete it by verified file identity.";

    internal static StorageRelocationIssue SourceReleaseUnsupported(string directory) =>
        new(StorageRelocationIssueCode.ProtectedSource, directory,
            "This platform cannot delete the verified source by file identity. The source remains in place.");

    internal static StorageRelocationIssue LegacyTrashReservation(string directory) =>
        new(StorageRelocationIssueCode.LegacyTrashReservation, directory,
            "A name in this folder is reserved by the recycle bin. Restore parked originals there, then preview the transfer again.");

    internal static bool AnyBlocksStart(this IReadOnlyList<StorageRelocationIssue> findings)
    {
        foreach (StorageRelocationIssue finding in findings)
            if (finding.BlocksStart) return true;
        return false;
    }
}
