using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;

namespace MeowChan.Storage;

internal readonly record struct LegacyTrashLocation(string AbsoluteDirectory, string DirectoryIdentity, string Name);
internal readonly record struct LegacyTrashObjectId(string VolumeId, string FileId, string? BirthId);
internal sealed record LegacyTrashFileEvidence(LegacyTrashObjectId Identity, long Length, string Sha256, uint LinkCount);

internal readonly record struct LegacyTrashConflictObservation(bool Occupied, bool Retained);

internal enum LegacyTrashEntryKind { Missing, Regular, Directory, SymbolicLink, Other }
internal sealed record LegacyTrashEntryObservation(LegacyTrashEntryKind Kind, LegacyTrashObjectId? Identity);
internal enum LegacyTrashNativeOutcome { VerifiedMoved, MismatchReturned, ReturnConflict, NotMoved }
internal sealed record LegacyTrashNativeResult(LegacyTrashNativeOutcome Outcome, LegacyTrashEntryObservation? Displaced = null);

/// <summary>A verified open file and the pinned original directory. Moves never replace a destination.</summary>
internal interface ILegacyTrashFile : IDisposable
{
    LegacyTrashFileEvidence Evidence { get; }
    bool CanParkUnder(string root, string rootIdentity);
    LegacyTrashNativeResult RenameNoReplace(LegacyTrashLocation target,
        Action<LegacyTrashEntryObservation> recordDisplaced, CancellationToken token);
    void Purge();
}

internal interface ILegacyTrashBackend
{
    bool CanPurge { get; }
    string CaptureDirectoryToken(string directory);
    string CreateStageDirectory(string directory, string directoryToken, string stageName);
    bool IsStageEmpty(string directory, string directoryToken);
    LegacyTrashEntryObservation Inspect(LegacyTrashLocation location);
    ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token);
    // With no intent callback, run the preflight and close all handles without mutating.
    void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token);
}

internal sealed record LegacyTrashSnapshot(string Root, string RootIdentity, LegacyTrashLocation Original,
    LegacyTrashFileEvidence Evidence)
{
    internal string OriginalPath => Path.Combine(Original.AbsoluteDirectory, Original.Name);
}

internal enum LegacyTrashPhase { Preparing, Parking, Parked, Restoring, Purging, RecoveryRequired, Purged, Returning }

internal enum LegacyTrashRecoveryReason { None, AmbiguousLocation, Displacement, MismatchReturned, ReturnConflict, PurgeUncertain, Returned }

internal sealed record LegacyTrashDisplacement(LegacyTrashLocation Location, LegacyTrashEntryObservation Observation,
    LegacyTrashLocation? From = null);

internal sealed record LegacyTrashReturnPreview(Guid Id, long RecoveryRevision, LegacyTrashLocation Source,
    LegacyTrashLocation Target, LegacyTrashFileEvidence Evidence)
{
    internal string SourcePath => Path.Combine(Source.AbsoluteDirectory, Source.Name);
    internal string TargetPath => Path.Combine(Target.AbsoluteDirectory, Target.Name);
}

internal sealed record LegacyTrashReleasePreview(Guid Id, long RecoveryRevision, LegacyTrashSnapshot Snapshot, string? StageIdentity)
{
    internal string OriginalPath => Snapshot.OriginalPath;
    internal LegacyTrashFileEvidence Evidence => Snapshot.Evidence;
}

internal sealed record LegacyTrashEntry(Guid Id, LegacyTrashSnapshot Snapshot, string? StageIdentity,
    string OwnerRevision, ImmutableArray<string> References, DateTimeOffset DeletedAt,
    LegacyTrashPhase Phase, LegacyTrashRecoveryReason RecoveryReason = LegacyTrashRecoveryReason.None,
    LegacyTrashEntryObservation? Displaced = null, LegacyTrashLocation? DisplacedLocation = null,
    long RecoveryRevision = 0, LegacyTrashReturnPreview? ReturnIntent = null,
    ImmutableArray<LegacyTrashDisplacement>? PreviousDisplacements = null, LegacyTrashLocation? DisplacedFrom = null,
    string? MetadataCleanupSlot = null)
{
    internal const string StageNamePrefix = ".meowchan-trash-v1-";
    internal string OriginalPath => Snapshot.OriginalPath;
    internal string StageName => StageNamePrefix + Id.ToString("N");
    internal LegacyTrashLocation StageDirectory => new(Snapshot.Root, Snapshot.RootIdentity, StageName);
    internal LegacyTrashLocation Payload => new(Path.Combine(Snapshot.Root, StageName),
        StageIdentity ?? throw new InvalidDataException("The trash stage has no verified identity."), "payload");
    internal bool CanReturn => Phase == LegacyTrashPhase.RecoveryRequired && RecoveryRevision > 0
        && RecoveryReason is LegacyTrashRecoveryReason.Displacement or LegacyTrashRecoveryReason.ReturnConflict
        && Displaced is { Kind: LegacyTrashEntryKind.Regular, Identity: { } identity }
        && identity != Snapshot.Evidence.Identity && DisplacedLocation.HasValue;
    internal bool CanReleasePreparingOriginal => Phase == LegacyTrashPhase.Preparing && StageIdentity == null
        && RecoveryRevision == 0 && RecoveryReason == LegacyTrashRecoveryReason.None
        && Displaced == null && DisplacedLocation == null && DisplacedFrom == null && ReturnIntent == null
        && (PreviousDisplacements == null || PreviousDisplacements.Value.IsDefaultOrEmpty);
    internal bool CanReleaseOriginal => CanReleasePreparingOriginal || (Phase == LegacyTrashPhase.RecoveryRequired && RecoveryRevision > 0
        && RecoveryReason is LegacyTrashRecoveryReason.Returned or LegacyTrashRecoveryReason.MismatchReturned
        && StageIdentity != null && ReturnIntent == null && (PreviousDisplacements == null || PreviousDisplacements.Value.IsDefaultOrEmpty)
        && Displaced is { Kind: not LegacyTrashEntryKind.Missing, Identity: { } identity }
        && identity != Snapshot.Evidence.Identity && DisplacedLocation.HasValue && DisplacedFrom.HasValue);
    internal string? DisplacedPath
    {
        get
        {
            LegacyTrashLocation? location = RecoveryReason == LegacyTrashRecoveryReason.MismatchReturned
                ? DisplacedFrom ?? DisplacedLocation : DisplacedLocation;
            return location is { } current ? Path.Combine(current.AbsoluteDirectory, current.Name) : null;
        }
    }
}

internal sealed class LegacyTrashVolumeException() : IOException("The original and trash must be on the same filesystem.");
internal sealed class LegacyTrashNameConflictException() : IOException("The destination name is occupied.");

internal sealed class LegacyTrashReturnNameException() : ArgumentException("Use a new, valid single filename.");

internal sealed class LegacyTrashRecoveryRequiredException() : IOException("This legacy trash operation needs recovery.");
