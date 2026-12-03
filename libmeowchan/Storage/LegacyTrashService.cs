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
    internal IReadOnlyList<LegacyTrashEntry> Read() => _store.Read();
    internal LegacyTrashEntry? FindByOriginalPath(string absolutePath) => Path.IsPathFullyQualified(absolutePath)
        ? _store.FindByOriginalPath(Path.GetFullPath(absolutePath)) : null;
    internal bool ContainsOriginalPath(string absolutePath) => FindByOriginalPath(absolutePath) != null;
    internal static LegacyTrashEntry? FindByOriginalPath(string profileDirectory, string absolutePath) => Path.IsPathFullyQualified(absolutePath)
        ? LegacyTrashStore.FindByOriginalPath(profileDirectory, Path.GetFullPath(absolutePath)) : null;
    internal static IReadOnlySet<string> ReadReservedPaths(string profileDirectory) => LegacyTrashStore.ReadReservedPaths(profileDirectory);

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
        using ILegacyTrashFile opened = _backend.OpenVerified(original, expected: null, token)
            ?? throw new FileNotFoundException("The selected original no longer exists.");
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
        RequireRoot(approved);
        using ILegacyTrashFile original = OpenExact(approved.Original, approved.Evidence, token);
        authorize();
        token.ThrowIfCancellationRequested();
        LegacyTrashEntry entry = new(Guid.NewGuid(), approved, null, ownerRevision, references.ToImmutableArray(),
            _clock.GetUtcNow(), LegacyTrashPhase.Preparing);
        _store.Insert(entry);

        // A crash before this identity is recorded cannot authorize use or removal of the new directory.
        string stageIdentity = _backend.CreateStageDirectory(approved.Root, approved.RootIdentity, entry.StageName);
        LegacyTrashEntry parking = entry with { StageIdentity = stageIdentity, Phase = LegacyTrashPhase.Parking };
        _store.Update(entry, parking);
        LegacyTrashEntry current = Move(original, parking.Payload, parking);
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
        LegacyTrashEntry current = Move(payload, parked.Snapshot.Original, restoring);
        _store.Remove(current);
        return true;
    });

    internal void Purge(Guid id, Action<LegacyTrashEntry> authorize, ProfileAdmissionToken admission, CancellationToken token)
        => _lease.RunStoreWrite(admission, () =>
    {
        ArgumentNullException.ThrowIfNull(authorize);
        if (!CanPurge) throw new PlatformNotSupportedException("Exact-object deletion is unavailable on this platform.");
        token.ThrowIfCancellationRequested();
        _lease.EnsureDirectoryIdentity();
        LegacyTrashEntry parked = RequireParked(id);
        RequireRoot(parked.Snapshot);
        if (_backend.Inspect(parked.Snapshot.Original).Kind != LegacyTrashEntryKind.Missing)
            throw new LegacyTrashNameConflictException();
        LegacyTrashEntry purging = parked with { Phase = LegacyTrashPhase.Purging };
        using (ILegacyTrashFile payload = OpenParkedPayload(parked, token))
        {
            authorize(parked);
            token.ThrowIfCancellationRequested();
            _store.Update(parked, purging);
            payload.Purge();
        }
        if (_backend.Inspect(parked.Payload).Kind != LegacyTrashEntryKind.Missing)
            throw new LegacyTrashRecoveryRequiredException();
        _store.Update(purging, purging with { Phase = LegacyTrashPhase.Purged });
        return true;
    });

    internal IReadOnlyList<LegacyTrashEntry> Recover(ProfileAdmissionToken admission, CancellationToken token)
        => _lease.RunStoreWrite(admission, () =>
    {
        foreach (LegacyTrashEntry entry in _store.Read())
        {
            token.ThrowIfCancellationRequested();
            if (entry.Phase is LegacyTrashPhase.Parked or LegacyTrashPhase.RecoveryRequired) continue;
            try { Reconcile(entry, token); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                // An absent volume, stale directory, or unreadable object leaves the original intent visible for a later retry.
            }
        }
        return _store.Read();
    });

    private LegacyTrashEntry Move(ILegacyTrashFile source, LegacyTrashLocation target, LegacyTrashEntry entry)
    {
        LegacyTrashEntry current = entry;
        LegacyTrashNativeResult result = source.RenameNoReplace(target, displaced =>
        {
            LegacyTrashEntry recovery = current with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.Displacement, Displaced = displaced };
            _store.Update(current, recovery);
            current = recovery;
        }, CancellationToken.None);
        if (result.Outcome == LegacyTrashNativeOutcome.VerifiedMoved && current.Phase == entry.Phase) return current;
        if (result.Outcome is LegacyTrashNativeOutcome.MismatchReturned or LegacyTrashNativeOutcome.ReturnConflict)
        {
            LegacyTrashRecoveryReason reason = result.Outcome == LegacyTrashNativeOutcome.ReturnConflict
                ? LegacyTrashRecoveryReason.ReturnConflict : LegacyTrashRecoveryReason.MismatchReturned;
            _store.Update(current, current with { Phase = LegacyTrashPhase.RecoveryRequired, RecoveryReason = reason,
                Displaced = result.Displaced ?? current.Displaced });
        }
        throw new LegacyTrashRecoveryRequiredException();
    }

    private void Reconcile(LegacyTrashEntry entry, CancellationToken token)
    {
        RequireRoot(entry.Snapshot);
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
        if (originalObservation.Kind == LegacyTrashEntryKind.Missing && IsExact(payload, payloadObservation, entry.Snapshot.Evidence, token))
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

    private LegacyTrashEntry RequireParked(Guid id) => _store.Read().FirstOrDefault(entry => entry.Id == id && entry.Phase == LegacyTrashPhase.Parked)
        ?? throw new LegacyTrashRecoveryRequiredException();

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
        LegacyTrashEntryObservation observation = _backend.Inspect(parked.Payload);
        if (observation.Kind != LegacyTrashEntryKind.Regular || observation.Identity != parked.Snapshot.Evidence.Identity)
        {
            _store.Update(parked, parked with { Phase = LegacyTrashPhase.RecoveryRequired,
                RecoveryReason = LegacyTrashRecoveryReason.AmbiguousLocation, Displaced = observation });
            throw new LegacyTrashRecoveryRequiredException();
        }
        return OpenExact(parked.Payload, parked.Snapshot.Evidence, token);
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
        if (snapshot.Evidence is not { Length: >= 0, LinkCount: 1 } evidence || !IsSha256(evidence.Sha256)
            || string.IsNullOrWhiteSpace(evidence.Identity.VolumeId) || string.IsNullOrWhiteSpace(evidence.Identity.FileId)
            || string.IsNullOrWhiteSpace(snapshot.Original.DirectoryIdentity) || string.IsNullOrWhiteSpace(snapshot.RootIdentity))
            throw new InvalidDataException("Invalid legacy trash evidence.");
        ValidatePaths(snapshot.Root, snapshot.Original.AbsoluteDirectory, snapshot.Original.Name);
    }

    private static void ValidatePaths(string root, string directory, string name)
    {
        if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(directory)
            || NormalizeDirectory(root) != root || NormalizeDirectory(directory) != directory
            || string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains(':')
            || Path.GetFileName(name) != name || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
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
        public bool CanPurge => OperatingSystem.IsWindows();

        public string CaptureDirectoryToken(string directory) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.CaptureDirectoryToken(directory) : LegacyMediaPosixFile.CaptureDirectoryToken(directory);

        public string CreateStageDirectory(string directory, string directoryToken, string stageName) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.CreateStageDirectory(directory, directoryToken, stageName)
            : LegacyMediaPosixFile.CreateStageDirectory(directory, directoryToken, stageName);

        public LegacyTrashEntryObservation Inspect(LegacyTrashLocation location) => OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.Inspect(location) : LegacyMediaPosixFile.Inspect(location);

        public ILegacyTrashFile? OpenVerified(LegacyTrashLocation location, LegacyTrashFileEvidence? expected, CancellationToken token)
            => OperatingSystem.IsWindows() ? LegacyMediaWindowsFile.OpenVerified(location, expected, token)
                : LegacyMediaPosixFile.OpenVerified(location, expected, token);
    }
}
