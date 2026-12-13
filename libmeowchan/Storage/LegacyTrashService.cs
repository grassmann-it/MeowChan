using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using MeowChan.Persistence;

namespace MeowChan.Storage;

/// <summary>Moves confirmed legacy originals without changing their catalog path. Recovery reconciles; it never replays a move or purge.</summary>
internal sealed class LegacyTrashService
{
    private readonly ProfileLease _lease;
    private readonly TimeProvider _clock;
    private readonly ILegacyTrashBackend _backend;
    private readonly LegacyTrashStore _store;

    internal LegacyTrashService(ProfileLease lease, TimeProvider? timeProvider = null, ILegacyTrashBackend? backend = null)
    {
        _lease = lease;
        _clock = timeProvider ?? TimeProvider.System;
        _backend = backend ?? new NativeBackend();
        _store = new LegacyTrashStore(lease);
    }

    internal bool CanPurge => _backend.CanPurge;
    internal Action<LegacyTrashPhase>? BeforePurgeJournalWriteForTests { get; set; }

    internal void RequirePurgeEnabled()
    {
        if (!CanPurge) throw new PlatformNotSupportedException("Permanent deletion of original files is unavailable.");
    }

    internal static bool SupportsAutomaticRetention => OperatingSystem.IsWindows();
    internal IReadOnlyList<LegacyTrashEntry> Read() => _store.Read();
    internal IReadOnlyList<LegacyTrashEntry> ReadPendingMetadataCleanup() => _store.ReadPendingMetadataCleanup();
    internal bool IsParkedPayloadPresent(LegacyTrashEntry entry)
    {
        if (entry.Phase != LegacyTrashPhase.Parked) return false;
        RequireRoot(entry.Snapshot);
        return _backend.Inspect(entry.Payload) ==
            new LegacyTrashEntryObservation(LegacyTrashEntryKind.Regular, entry.Snapshot.Evidence.Identity);
    }
    internal LegacyTrashEntry? FindByOriginalPath(string absolutePath) => Path.IsPathFullyQualified(absolutePath)
        ? _store.FindByOriginalPath(Path.GetFullPath(absolutePath)) : null;
    internal LegacyTrashConflictObservation InspectConflict(LegacyTrashEntry approved) => _lease.RunExclusive<LegacyTrashConflictObservation>(() =>
    {
        _lease.EnsureDirectoryIdentity();
        if (FindByOriginalPath(approved.OriginalPath) is not { Phase: LegacyTrashPhase.RecoveryRequired,
                RecoveryReason: LegacyTrashRecoveryReason.ReturnConflict, DisplacedFrom: { } blocked,
                DisplacedLocation: { } retained, Displaced: { Identity: { } retainedId } } current
            || current.Id != approved.Id || current.RecoveryRevision != approved.RecoveryRevision
            || current.DisplacedFrom != approved.DisplacedFrom || current.DisplacedLocation != approved.DisplacedLocation
            || current.Displaced != approved.Displaced)
            return default;

        RequireRoot(current.Snapshot);
        LegacyTrashEntryObservation occupant = _backend.Inspect(blocked);
        LegacyTrashEntryObservation staged = _backend.Inspect(retained);
        return new(occupant.Kind != LegacyTrashEntryKind.Missing && occupant.Identity is { } occupantId
            && occupantId != retainedId, current.CanReturn && staged == current.Displaced);
    });

    internal bool ContainsOriginalPath(string absolutePath) => Path.IsPathFullyQualified(absolutePath)
        && LegacyTrashStore.IsOriginalReserved(_lease.ProfileDirectory, absolutePath);
    internal static LegacyTrashEntry? FindByOriginalPath(string profileDirectory, string absolutePath) => Path.IsPathFullyQualified(absolutePath)
        ? LegacyTrashStore.FindByOriginalPath(profileDirectory, Path.GetFullPath(absolutePath)) : null;
    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory) => LegacyTrashStore.ReadReservedPaths(profileDirectory);
    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory, string directory) =>
        LegacyTrashStore.ReadReservedPaths(profileDirectory, directory);

    internal LegacyTrashSnapshot Prepare(string registeredRoot, string absoluteLocation, string expectedSha256,
        long expectedLength, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(registeredRoot) || !Path.IsPathFullyQualified(absoluteLocation)
            || expectedLength < 0 || !IsSha256(expectedSha256))
            throw new InvalidDataException("A registered original path, strong hash and size are required.");
        string root = NormalizeDirectory(registeredRoot);
        string path = Path.GetFullPath(absoluteLocation);
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("An original directory is required.");
        string name = Path.GetFileName(path);
        ValidatePaths(root, directory, name);
        token.ThrowIfCancellationRequested();
        string rootToken = _backend.CaptureDirectoryToken(root);
        LegacyTrashLocation original = new(directory, _backend.CaptureDirectoryToken(directory), name);
        _store.RequireUnreserved(path, original.DirectoryIdentity);
        using ILegacyTrashFile opened = _backend.OpenVerified(original, expected: null, token)
            ?? throw new FileNotFoundException("The selected original no longer exists.");
        if (!opened.CanParkUnder(root, rootToken)) throw new LegacyTrashVolumeException();
        if (opened.Evidence.Length != expectedLength || !string.Equals(opened.Evidence.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected original does not match the catalog hash and size.");
        LegacyTrashSnapshot snapshot = new(root, rootToken, original, opened.Evidence);
        ValidateSnapshot(snapshot);
        return snapshot;
    }

    internal LegacyTrashEntry Park(LegacyTrashSnapshot approved, string ownerRevision, IReadOnlyList<string> references,
        Action authorize, ProfileAdmissionToken admission, CancellationToken token) => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        ValidateSnapshot(approved);
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        _store.RequireUnreserved(approved.OriginalPath, approved.Original.DirectoryIdentity);
        LegacyTrashStore.RequireDirectoryAvailable(_lease, approved.Original.AbsoluteDirectory);
        using ILegacyTrashFile original = OpenExact(approved.Original, approved.Evidence, token);
        if (!original.CanParkUnder(approved.Root, approved.RootIdentity)) throw new LegacyTrashVolumeException();
        authorize();
        new StorageRelocationJournal(_lease).RequireNoSwitchingDirectory(approved.Original.AbsoluteDirectory);
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry entry = new(Guid.NewGuid(), approved, null, ownerRevision, references.ToImmutableArray(),
            _clock.GetUtcNow(), LegacyTrashPhase.Preparing);
        _store.Insert(entry);

        // A crash before this identity is recorded cannot authorize use or removal of the new directory.
        string stageIdentity = _backend.CreateStageDirectory(approved.Root, approved.RootIdentity, entry.StageName);
        LegacyTrashEntry parking = entry with { StageIdentity = stageIdentity, Phase = LegacyTrashPhase.Parking };
        _store.Update(entry, parking);
        // After recording the intent, finish parking even if the caller cancels.
        LegacyTrashEntry current = Move(original, approved.Original, parking.Payload, parking);
        LegacyTrashEntry parked = current with { Phase = LegacyTrashPhase.Parked };
        _store.Update(current, parked);
        return parked;
    });

    internal void Restore(Guid id, Action<LegacyTrashEntry> authorize, ProfileAdmissionToken admission, CancellationToken token)
        => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        LegacyTrashEntry parked = RequireParked(id);
        RequireRoot(parked.Snapshot);
        if (_backend.Inspect(parked.Snapshot.Original).Kind != LegacyTrashEntryKind.Missing)
            throw new LegacyTrashNameConflictException();
        using ILegacyTrashFile payload = OpenParkedPayload(parked, token);
        authorize(parked);
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry restoring = parked with { Phase = LegacyTrashPhase.Restoring };
        _store.Update(parked, restoring);
        LegacyTrashEntry current = Move(payload, parked.Payload, parked.Snapshot.Original, restoring);
        _store.Remove(current);
        return true;
    });

    internal LegacyTrashEntry Purge(Guid id, Action<LegacyTrashEntry> authorize, ProfileAdmissionToken admission,
        CancellationToken token, Func<string?>? metadataCleanupSlot = null)
        => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        RequirePurgeEnabled();
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        LegacyTrashEntry parked = RequireParked(id);
        RequirePurgeLocation(parked);
        LegacyTrashEntry purging = parked with { Phase = LegacyTrashPhase.Purging };
        string? cleanupSlot = null;
        RequireParkedPayloadIdentity(parked, () => authorize(parked));
        _backend.CheckOrPurgeParked(parked, () =>
        {
            authorize(parked);
            cleanupSlot = metadataCleanupSlot?.Invoke();
            token.ThrowIfCancellationRequested();
            BeforePurgeJournalWriteForTests?.Invoke(LegacyTrashPhase.Purging);
            _store.Update(parked, purging);
        }, token);
        if (_backend.Inspect(parked.Payload).Kind != LegacyTrashEntryKind.Missing)
            throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashEntry purged = purging with { Phase = LegacyTrashPhase.Purged, MetadataCleanupSlot = cleanupSlot };
        BeforePurgeJournalWriteForTests?.Invoke(LegacyTrashPhase.Purged);
        _store.Update(purging, purged);
        return purged;
    });

    internal void VerifyParkedForPurge(LegacyTrashEntry parked, CancellationToken token)
    {
        RequirePurgeEnabled();
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        RequirePurgeLocation(parked);
        _backend.CheckOrPurgeParked(parked, commitIntent: null, token);
    }

    private void RequirePurgeLocation(LegacyTrashEntry parked)
    {
        RequireRoot(parked.Snapshot);
        var relocation = new StorageRelocationJournal(_lease);
        relocation.RequireNoSwitchingDirectory(parked.Snapshot.Original.AbsoluteDirectory);
        relocation.RequireNoSwitchingDirectory(parked.Snapshot.Root);
        if (_backend.Inspect(parked.Snapshot.Original).Kind != LegacyTrashEntryKind.Missing)
            throw new LegacyTrashNameConflictException();
    }

    internal IReadOnlyList<LegacyTrashEntry> PurgeExpired(IEnumerable<LegacyTrashEntry> visible,
        Func<MediaTrashPolicy> readPolicy, DateTimeOffset now, Action<LegacyTrashEntry, LegacyTrashEntry> authorize,
        Action<Exception> onFailure, ProfileAdmissionToken admission, CancellationToken token,
        Func<string?>? metadataCleanupSlot = null, Action<LegacyTrashEntry>? afterPurge = null)
    {
        if (!CanPurge) return [];
        var policy = readPolicy();
        List<LegacyTrashEntry> purged = new();
        foreach (var approved in visible.Where(entry => policy.IsExpired(entry, now)).OrderBy(entry => entry.DeletedAt))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var committed = Purge(approved.Id, current =>
                {
                    if (!readPolicy().IsExpired(current, now))
                        throw new InvalidDataException("This entry is no longer past the trash retention limit.");
                    authorize(approved, current);
                }, admission, token, metadataCleanupSlot);
                purged.Add(committed);
                afterPurge?.Invoke(committed);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
            {
                onFailure(error);
            }
        }
        return purged;
    }

    internal void FinishMetadataCleanup(LegacyTrashEntry purged, ProfileAdmissionToken admission)
        => _lease.RunStoreWrite(admission, () =>
    {
        if (purged.Phase != LegacyTrashPhase.Purged || purged.MetadataCleanupSlot == null)
            throw new InvalidDataException("This trash entry has no pending metadata cleanup.");
        _store.Update(purged, purged with { MetadataCleanupSlot = null });
        return true;
    });

    internal LegacyTrashReturnPreview PrepareReturn(Guid id, long displayedRecoveryRevision, string newName, CancellationToken token)
        => _lease.RunExclusive(() =>
    {
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry entry = RequireReturnable(id, displayedRecoveryRevision);
        RequireRoot(entry.Snapshot);
        LegacyTrashLocation source = entry.DisplacedLocation!.Value;
        LegacyTrashLocation target = ReturnTarget(entry, source, newName);
        EnsureVacant(target);
        using ILegacyTrashFile opened = _backend.OpenVerified(source, expected: null, token)
            ?? throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashReturnPreview preview = new(id, displayedRecoveryRevision, source, target, opened.Evidence);
        ValidateReturn(entry, preview);
        return preview;
    });

    internal void Return(LegacyTrashReturnPreview approved, Action<LegacyTrashEntry> authorize, ProfileAdmissionToken admission,
        CancellationToken token) => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        LegacyTrashEntry entry = RequireReturnable(approved.Id, approved.RecoveryRevision);
        ValidateReturn(entry, approved);
        RequireRoot(entry.Snapshot);
        EnsureVacant(approved.Target);
        // A fresh user confirmation covers only these exact bytes at this pinned source and alternate target.
        using ILegacyTrashFile source = OpenExact(approved.Source, approved.Evidence, token);
        authorize(entry);
        EnsureVacant(approved.Target);
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry returning = entry with { Phase = LegacyTrashPhase.Returning, ReturnIntent = approved };
        _store.Update(entry, returning);
        LegacyTrashEntry current = Move(source, approved.Source, approved.Target, returning);
        FinishReturn(current, approved);
        return true;
    });

    internal LegacyTrashReleasePreview PrepareReleaseOriginal(Guid id, long displayedRecoveryRevision, CancellationToken token)
        => _lease.RunExclusive(() =>
    {
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry entry = RequireReleaseable(id, displayedRecoveryRevision);
        using ILegacyTrashFile original = OpenOriginalForRelease(entry, token);
        return ReleasePreview(entry);
    });

    internal LegacyTrashEntry ReleaseOriginal(LegacyTrashReleasePreview approved, Action<LegacyTrashEntry> authorize,
        ProfileAdmissionToken admission, CancellationToken token) => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        LegacyTrashEntry entry = RequireReleaseable(approved.Id, approved.RecoveryRevision);
        if (ReleasePreview(entry) != approved) throw new LegacyTrashRecoveryRequiredException();
        authorize(entry);
        entry = RequireReleaseable(approved.Id, approved.RecoveryRevision);
        if (ReleasePreview(entry) != approved) throw new LegacyTrashRecoveryRequiredException();
        using ILegacyTrashFile original = OpenOriginalForRelease(entry, token);
        token.ThrowIfCancellationRequested();
        // Keep the verified original open through retirement of the reservation. No filesystem name or payload is changed.
        _store.Remove(entry);
        return entry;
    });

    internal IReadOnlyList<LegacyTrashEntry> Recover(ProfileAdmissionToken admission, CancellationToken token)
        => _lease.RunStoreWrite(admission, () =>
    {
        foreach (LegacyTrashEntry entry in _store.Read())
        {
            token.ThrowIfCancellationRequested();
            if (entry.Phase is LegacyTrashPhase.Parked or LegacyTrashPhase.Purged || entry.Phase == LegacyTrashPhase.RecoveryRequired
                && entry.RecoveryReason is not (LegacyTrashRecoveryReason.Displacement or LegacyTrashRecoveryReason.ReturnConflict)) continue;
            try { Reconcile(entry, token); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                // An absent volume, stale directory, or unreadable object leaves the original intent visible for a later retry.
            }
        }
        return _store.Read();
    });

    private LegacyTrashEntry Move(ILegacyTrashFile source, LegacyTrashLocation from, LegacyTrashLocation target,
        LegacyTrashEntry entry, CancellationToken token = default)
    {
        LegacyTrashEntry current = entry;
        LegacyTrashNativeResult result = source.RenameNoReplace(target, displaced =>
        {
            ImmutableArray<LegacyTrashDisplacement>? previous = current.PreviousDisplacements;
            if (current.DisplacedLocation is { } location && current.Displaced is { } prior)
                previous = (previous ?? ImmutableArray<LegacyTrashDisplacement>.Empty).Add(new(location, prior, current.DisplacedFrom));
            LegacyTrashEntry recovery = current with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.Displacement, Displaced = displaced, DisplacedLocation = target, DisplacedFrom = from,
                RecoveryRevision = checked(current.RecoveryRevision + 1), ReturnIntent = null, PreviousDisplacements = previous };
            _store.Update(current, recovery);
            current = recovery;
        }, token);
        if (result.Outcome == LegacyTrashNativeOutcome.VerifiedMoved && current.Phase == entry.Phase) return current;
        // Only the native hook that durably recorded a precisely observed object can create an actionable return.
        if (current.Phase == LegacyTrashPhase.RecoveryRequired)
        {
            if (result.Outcome == LegacyTrashNativeOutcome.MismatchReturned) MarkCompensated(current);
            else if (result.Outcome == LegacyTrashNativeOutcome.ReturnConflict)
                _store.Update(current, current with { RecoveryReason = LegacyTrashRecoveryReason.ReturnConflict });
        }
        throw new LegacyTrashRecoveryRequiredException();
    }

    private void Reconcile(LegacyTrashEntry entry, CancellationToken token)
    {
        RequireRoot(entry.Snapshot);
        if (entry.Phase == LegacyTrashPhase.RecoveryRequired)
        {
            ReconcileCompensation(entry);
            return;
        }
        if (entry.Phase == LegacyTrashPhase.Returning)
        {
            ReconcileReturn(entry, token);
            return;
        }
        LegacyTrashLocation original = entry.Snapshot.Original;
        LegacyTrashEntryObservation originalObservation = _backend.Inspect(original);
        if (entry.Phase == LegacyTrashPhase.Preparing)
        {
            if (_backend.Inspect(entry.StageDirectory).Kind == LegacyTrashEntryKind.Missing
                && IsExact(original, originalObservation, entry.Snapshot.Evidence, token))
                _store.Remove(entry);
            return;
        }

        LegacyTrashLocation payload = entry.Payload;
        LegacyTrashEntryObservation payloadObservation = _backend.Inspect(payload);
        if (entry.Phase == LegacyTrashPhase.Purging && payloadObservation.Kind == LegacyTrashEntryKind.Missing)
        {
            // A missing name alone cannot show whether the previously authorized inode was actually removed.
            _store.Update(entry, entry with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.PurgeUncertain });
            return;
        }
        if (IsAbsentOrDifferent(originalObservation, entry.Snapshot.Evidence.Identity)
            && IsExact(payload, payloadObservation, entry.Snapshot.Evidence, token))
        {
            _store.Update(entry, entry with { Phase = LegacyTrashPhase.Parked });
        }
        else if (entry.Phase is LegacyTrashPhase.Parking or LegacyTrashPhase.Restoring
            && payloadObservation.Kind == LegacyTrashEntryKind.Missing
            && IsExact(original, originalObservation, entry.Snapshot.Evidence, token))
        {
            _store.Remove(entry);
        }
    }

    private void ReconcileCompensation(LegacyTrashEntry entry)
    {
        if (entry.DisplacedFrom is not { } from || entry.DisplacedLocation is not { } target
            || entry.Displaced is not { Kind: not LegacyTrashEntryKind.Missing, Identity: { } identity } displaced)
            return;

        // A crash can separate a successful native compensation from its final journal update. Look only at the two
        // pinned names. An unknown observation or a second link to the same object cannot confirm the return.
        if (_backend.Inspect(from) != displaced) return;
        LegacyTrashEntryObservation remaining = _backend.Inspect(target);
        if (IsAbsentOrDifferent(remaining, identity) && _backend.Inspect(from) == displaced) MarkCompensated(entry);
    }

    private void MarkCompensated(LegacyTrashEntry entry) => _store.Update(entry, entry with
    {
        RecoveryReason = LegacyTrashRecoveryReason.MismatchReturned,
        RecoveryRevision = checked(entry.RecoveryRevision + 1)
    });

    private void ReconcileReturn(LegacyTrashEntry entry, CancellationToken token)
    {
        LegacyTrashReturnPreview intent = entry.ReturnIntent ?? throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashEntryObservation source = _backend.Inspect(intent.Source);
        LegacyTrashEntryObservation target = _backend.Inspect(intent.Target);
        if (IsAbsentOrDifferent(source, intent.Evidence.Identity) && IsExact(intent.Target, target, intent.Evidence, token))
            FinishReturn(entry, intent);
        else if (IsAbsentOrDifferent(target, intent.Evidence.Identity) && IsExact(intent.Source, source, intent.Evidence, token))
            _store.Update(entry, entry with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.ReturnConflict, ReturnIntent = null,
                RecoveryRevision = checked(entry.RecoveryRevision + 1) });
    }

    private void FinishReturn(LegacyTrashEntry entry, LegacyTrashReturnPreview intent) =>
        _store.Update(entry, entry with { Phase = LegacyTrashPhase.RecoveryRequired, RecoveryReason = LegacyTrashRecoveryReason.Returned,
            DisplacedLocation = intent.Target, DisplacedFrom = intent.Source, ReturnIntent = null,
            RecoveryRevision = checked(entry.RecoveryRevision + 1) });

    private static bool IsAbsentOrDifferent(LegacyTrashEntryObservation observation, LegacyTrashObjectId expected) =>
        observation.Kind == LegacyTrashEntryKind.Missing || observation.Identity is { } identity && identity != expected;

    private LegacyTrashEntry RequireParked(Guid id) => _store.Read().FirstOrDefault(entry => entry.Id == id && entry.Phase == LegacyTrashPhase.Parked)
        ?? throw new LegacyTrashRecoveryRequiredException();

    private LegacyTrashEntry RequireReturnable(Guid id, long revision) =>
        _store.Read().FirstOrDefault(entry => entry.Id == id && entry.CanReturn && entry.RecoveryRevision == revision)
        ?? throw new LegacyTrashRecoveryRequiredException();

    private LegacyTrashEntry RequireReleaseable(Guid id, long revision)
    {
        IReadOnlyList<LegacyTrashEntry> entries = _store.Read();
        LegacyTrashEntry entry = entries.FirstOrDefault(row => row.Id == id && row.CanReleaseOriginal && row.RecoveryRevision == revision)
            ?? throw new LegacyTrashRecoveryRequiredException();
        LegacyTrashObjectId original = entry.Snapshot.Evidence.Identity;
        LegacyTrashObjectId? displaced = entry.Displaced?.Identity;
        foreach (LegacyTrashEntry other in entries)
        {
            if (other.Id == entry.Id) continue;
            if (Mentions(other, original) || displaced is { } displacedId && Mentions(other, displacedId)) throw new LegacyTrashRecoveryRequiredException();
        }
        return entry;
    }

    private static bool Mentions(LegacyTrashEntry entry, LegacyTrashObjectId identity) =>
        entry.Snapshot.Evidence.Identity == identity || entry.Displaced?.Identity == identity || entry.ReturnIntent?.Evidence.Identity == identity
        || entry.PreviousDisplacements is { IsDefault: false } history && history.Any(previous => previous.Observation.Identity == identity);

    private static LegacyTrashReleasePreview ReleasePreview(LegacyTrashEntry entry) =>
        new(entry.Id, entry.RecoveryRevision, entry.Snapshot, entry.StageIdentity);

    private ILegacyTrashFile OpenOriginalForRelease(LegacyTrashEntry entry, CancellationToken token)
    {
        RequireRoot(entry.Snapshot);
        // Preparing precedes both the recorded stage identity and the rename intent. Release only the journal
        // reservation after confirming the original. Never open or change a directory whose creation was interrupted.
        if (entry.CanReleasePreparingOriginal)
        {
            var relocation = new StorageRelocationJournal(_lease);
            relocation.RequireNoSwitchingDirectory(entry.Snapshot.Original.AbsoluteDirectory);
            relocation.RequireNoSwitchingDirectory(entry.Snapshot.Root);
        }
        bool CanLeaveStage() => entry.CanReleasePreparingOriginal
            || _backend.IsStageEmpty(entry.Payload.AbsoluteDirectory, entry.Payload.DirectoryIdentity);
        if (!CanLeaveStage()) throw new LegacyTrashRecoveryRequiredException();
        ILegacyTrashFile original = OpenExact(entry.Snapshot.Original, entry.Snapshot.Evidence, token);
        try
        {
            if (!CanLeaveStage()
                || _backend.Inspect(entry.Snapshot.Original) != new LegacyTrashEntryObservation(LegacyTrashEntryKind.Regular, original.Evidence.Identity))
                throw new LegacyTrashRecoveryRequiredException();
            return original;
        }
        catch
        {
            original.Dispose();
            throw;
        }
    }

    private void EnsureVacant(LegacyTrashLocation location)
    {
        if (_backend.Inspect(location).Kind != LegacyTrashEntryKind.Missing) throw new LegacyTrashNameConflictException();
    }

    private void RequireRoot(LegacyTrashSnapshot snapshot)
    {
        if (!string.Equals(_backend.CaptureDirectoryToken(snapshot.Root), snapshot.RootIdentity, StringComparison.Ordinal))
            throw new LegacyTrashRecoveryRequiredException();
    }

    private ILegacyTrashFile OpenExact(LegacyTrashLocation location, LegacyTrashFileEvidence expected, CancellationToken token)
    {
        ILegacyTrashFile? opened = _backend.OpenVerified(location, expected, token);
        if (opened != null && opened.Evidence == expected) return opened;
        opened?.Dispose();
        throw new LegacyTrashRecoveryRequiredException();
    }

    private ILegacyTrashFile OpenParkedPayload(LegacyTrashEntry parked, CancellationToken token)
    {
        RequireParkedPayloadIdentity(parked);
        return OpenExact(parked.Payload, parked.Snapshot.Evidence, token);
    }

    private void RequireParkedPayloadIdentity(LegacyTrashEntry parked, Action? authorizeRecovery = null)
    {
        LegacyTrashEntryObservation observation = _backend.Inspect(parked.Payload);
        if (observation.Kind != LegacyTrashEntryKind.Regular || observation.Identity != parked.Snapshot.Evidence.Identity)
        {
            authorizeRecovery?.Invoke();
            _store.Update(parked, parked with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.AmbiguousLocation, Displaced = observation });
            throw new LegacyTrashRecoveryRequiredException();
        }
    }

    private bool IsExact(LegacyTrashLocation location, LegacyTrashEntryObservation observation, LegacyTrashFileEvidence expected,
        CancellationToken token)
    {
        if (observation.Kind != LegacyTrashEntryKind.Regular || observation.Identity != expected.Identity) return false;
        using ILegacyTrashFile verified = OpenExact(location, expected, token);
        return true;
    }

    internal static void ValidateSnapshot(LegacyTrashSnapshot snapshot)
    {
        if (!ValidEvidence(snapshot.Evidence) || string.IsNullOrWhiteSpace(snapshot.Original.DirectoryIdentity)
            || string.IsNullOrWhiteSpace(snapshot.RootIdentity))
            throw new InvalidDataException("Invalid legacy trash evidence.");
        ValidatePaths(snapshot.Root, snapshot.Original.AbsoluteDirectory, snapshot.Original.Name);
    }

    internal static void ValidateRecovery(LegacyTrashEntry entry)
    {
        if (entry.RecoveryRevision < 0 || (entry.Phase == LegacyTrashPhase.Returning) != (entry.ReturnIntent != null)
            || entry.DisplacedLocation is { } location && (!SafeRecoverySource(entry, location) || entry.Displaced == null || entry.RecoveryRevision == 0)
            || entry.DisplacedFrom is { } from && (!SafeRecoverySource(entry, from) || entry.DisplacedLocation == null || from == entry.DisplacedLocation))
            throw new InvalidDataException("Invalid legacy trash recovery coordinates.");
        if (entry.PreviousDisplacements is { IsDefault: false } history)
            foreach (LegacyTrashDisplacement previous in history)
                if (!SafeRecoverySource(entry, previous.Location) || (previous.From is { } priorSource && !SafeRecoverySource(entry, priorSource)))
                    throw new InvalidDataException("Invalid earlier legacy recovery coordinates.");
        if (entry.ReturnIntent is { } intent) ValidateReturn(entry, intent);
    }

    private static void ValidateReturn(LegacyTrashEntry entry, LegacyTrashReturnPreview preview)
    {
        if (preview.Id != entry.Id || preview.RecoveryRevision != entry.RecoveryRevision
            || preview.Source != entry.DisplacedLocation || !SafeRecoverySource(entry, preview.Source)
            || entry.Displaced is not { Kind: LegacyTrashEntryKind.Regular, Identity: { } identity }
            || !ValidEvidence(preview.Evidence) || preview.Evidence.Identity != identity || identity == entry.Snapshot.Evidence.Identity
            || preview.Target != ReturnTarget(entry, preview.Source, preview.Target.Name))
            throw new LegacyTrashRecoveryRequiredException();
    }

    private static bool SafeRecoverySource(LegacyTrashEntry entry, LegacyTrashLocation location) =>
        (location.AbsoluteDirectory == entry.Snapshot.Original.AbsoluteDirectory
            && location.DirectoryIdentity == entry.Snapshot.Original.DirectoryIdentity && ValidLeaf(location.Name))
        || entry.StageIdentity != null && location == entry.Payload;

    private static LegacyTrashLocation ReturnTarget(LegacyTrashEntry entry, LegacyTrashLocation source, string newName)
    {
        LegacyTrashLocation original = entry.Snapshot.Original;
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!ValidLeaf(newName) || newName.EndsWith(' ') || newName.EndsWith('.') || newName.Any(char.IsControl)
            || newName.StartsWith(".meowchan-", comparison) || string.Equals(newName, original.Name, comparison)
            || (OperatingSystem.IsWindows() && IsWindowsDeviceName(newName))
            || (source.AbsoluteDirectory == original.AbsoluteDirectory && string.Equals(newName, source.Name, comparison)))
            throw new LegacyTrashReturnNameException();
        return original with { Name = newName };
    }

    private static bool ValidEvidence(LegacyTrashFileEvidence? evidence) => evidence is { Length: >= 0, LinkCount: 1 }
        && IsSha256(evidence.Sha256) && !string.IsNullOrWhiteSpace(evidence.Identity.VolumeId)
        && !string.IsNullOrWhiteSpace(evidence.Identity.FileId);

    internal static bool ValidLeaf(string? name) => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..")
        && name.AsSpan().IndexOfAny('/', '\\', ':') < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsWindowsDeviceName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "123456789¹²³".Contains(stem[3], StringComparison.Ordinal);
    }

    private static void ValidatePaths(string root, string directory, string name)
    {
        if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(directory)
            || NormalizeDirectory(root) != root || NormalizeDirectory(directory) != directory
            || !ValidLeaf(name))
            throw new InvalidDataException("Invalid legacy trash coordinates.");
        string relative = Path.GetRelativePath(root, directory);
        if (relative is "." or ".." || Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("The original is outside the registered legacy media directory.");
    }

    private static string NormalizeDirectory(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsSha256(string? value) => value is { Length: 64 }
        && value.AsSpan().IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0;

    private sealed class NativeBackend : ILegacyTrashBackend
    {
        public bool CanPurge => OperatingSystem.IsWindows() || LegacyMediaPosixFile.IsSupported;

        public string CaptureDirectoryToken(string directory) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.CaptureDirectoryToken(directory) : LegacyMediaPosixFile.CaptureDirectoryToken(directory);

        public string CreateStageDirectory(string directory, string directoryToken, string stageName) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.CreateStageDirectory(directory, directoryToken, stageName)
            : LegacyMediaPosixFile.CreateStageDirectory(directory, directoryToken, stageName);

        public bool IsStageEmpty(string directory, string directoryToken) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.IsStageEmpty(directory, directoryToken) : LegacyMediaPosixFile.IsStageEmpty(directory, directoryToken);

        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.Inspect(location) : LegacyMediaPosixFile.Inspect(location);

        public ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token)
            => OperatingSystem.IsWindows() ? LegacyMediaWindowsFile.OpenVerified(location, expected, token)
                : LegacyMediaPosixFile.OpenVerified(location, expected, token);

        public void CheckOrPurgeParked(LegacyTrashEntry parked, Action? commitIntent, CancellationToken token)
        {
            if (OperatingSystem.IsWindows()) LegacyMediaWindowsFile.CheckOrPurgeParked(parked, commitIntent, token);
            else LegacyMediaPosixFile.CheckOrPurgeParked(parked, commitIntent, token);
        }
    }
}
