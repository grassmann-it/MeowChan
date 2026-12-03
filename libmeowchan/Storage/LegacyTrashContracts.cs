using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;

namespace MeowChan.Storage;

internal readonly record struct LegacyTrashLocation(string AbsoluteDirectory, string DirectoryIdentity, string Name);
internal readonly record struct LegacyTrashObjectId(string VolumeId, string FileId, string? BirthId);
internal sealed record LegacyTrashFileEvidence(LegacyTrashObjectId Identity, long Length, string Sha256, uint LinkCount);

internal enum LegacyTrashEntryKind { Missing, Regular, Directory, SymbolicLink, Other }
internal sealed record LegacyTrashEntryObservation(LegacyTrashEntryKind Kind, LegacyTrashObjectId? Identity);
internal enum LegacyTrashNativeOutcome { VerifiedMoved, MismatchReturned, ReturnConflict, NotMoved }
internal sealed record LegacyTrashNativeResult(LegacyTrashNativeOutcome Outcome, LegacyTrashEntryObservation? Displaced = null);

/// <summary>A verified open file and the pinned original directory. Moves never replace a destination.</summary>
internal interface ILegacyTrashFile : IDisposable
{
    LegacyTrashFileEvidence Evidence { get; }
    LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
        Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token);
    void Purge();
}

internal interface ILegacyTrashBackend
{
    bool CanPurge { get; }
    string CaptureDirectoryToken(string directory);
    string CreateStageDirectory(string directory, string directoryToken, string stageName);
    LegacyTrashEntryObservation Inspect(LegacyTrashLocation location);
    ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token);
}

internal sealed record LegacyTrashSnapshot(string Root, string RootIdentity, LegacyTrashLocation Original,
    LegacyTrashFileEvidence Evidence)
{
    internal string OriginalPath => Path.Combine(Original.AbsoluteDirectory, Original.Name);
}

internal enum LegacyTrashPhase { Preparing, Parking, Parked, Restoring, Purging, RecoveryRequired, Purged }

internal enum LegacyTrashRecoveryReason { None, AmbiguousLocation, Displacement, MismatchReturned, ReturnConflict, PurgeUncertain }

internal sealed record LegacyTrashEntry(Guid Id, LegacyTrashSnapshot Snapshot, string? StageIdentity,
    string OwnerRevision, ImmutableArray<string> References, DateTimeOffset DeletedAt,
    LegacyTrashPhase Phase, LegacyTrashRecoveryReason RecoveryReason = LegacyTrashRecoveryReason.None,
    LegacyTrashEntryObservation? Displaced = null)
{
    internal const string StageNamePrefix = ".meowchan-trash-v1-";
    internal string OriginalPath => Snapshot.OriginalPath;
    internal string StageName => StageNamePrefix + Id.ToString("N");
    internal LegacyTrashLocation StageDirectory => new(Snapshot.Root, Snapshot.RootIdentity, StageName);
    internal LegacyTrashLocation Payload => new(Path.Combine(Snapshot.Root, StageName),
        StageIdentity ?? throw new InvalidDataException("The trash stage has no verified identity."), "payload");
}

internal sealed class LegacyTrashNameConflictException() : IOException("The original name is occupied.");

internal sealed class LegacyTrashRecoveryRequiredException() : IOException("This legacy trash operation needs recovery.");
