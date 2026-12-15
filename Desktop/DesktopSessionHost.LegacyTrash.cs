using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Microsoft.Data.Sqlite;

namespace MeowChan.Desktop;

internal sealed record LegacyTrashPreview(DesktopSessionHost Host, MediaLibraryEntry Occurrence,
    LegacyTrashSelection Selection, LegacyTrashSnapshot Snapshot);

internal sealed record TrashPurgeCandidate(LegacyTrashEntry Entry, TrashProtection Protection,
    IReadOnlyList<TrashProfileWarning>? ProfileWarnings = null);
internal sealed record DirectTrashProtection(TrashProtection Protection, IReadOnlyList<TrashProfileWarning> ProfileWarnings);
internal sealed record TrashPurgeReview(IReadOnlyList<TrashPurgeCandidate> Candidates, Exception? Failure = null);

internal sealed partial class DesktopSessionHost
{
    private LegacyTrashService? _legacyTrash;
    private LegacyTrashService LegacyTrash => LazyInitializer.EnsureInitialized(ref _legacyTrash, () => new(_profileLease));
    internal bool CanPurgeLegacyTrash => LegacyTrash.CanPurge;

    internal Task<LegacyTrashPreview> PrepareLegacyTrashAsync(MediaLibraryEntry occurrence, CancellationToken token = default)
        => Task.Run(() =>
        {
            EnsureReady();
            LegacyTrashSelection selection = ReadLegacyTrashSelection(occurrence, token);
            LegacyTrashSnapshot snapshot = LegacyTrash.Prepare(selection.Root, selection.Path, occurrence.Sha256!, occurrence.Length!.Value, token);
            return new LegacyTrashPreview(this, occurrence, selection, snapshot);
        }, token);

    internal Task<LegacyTrashEntry> ParkLegacyTrashAsync(LegacyTrashPreview approved, CancellationToken token = default,
        FavoriteAssetKey? pending = null, Func<bool>? stillAllowed = null, TrashProtection? purgeConsent = null)
        => RunInteractiveWithAdmissionAsync(nameof(ParkLegacyTrashAsync), "existing-media", admission => Task.Run(() =>
            ParkLegacyTrashAdmitted(approved, admission, token, pending, stillAllowed, purgeConsent), token));

    private LegacyTrashEntry ParkLegacyTrashAdmitted(LegacyTrashPreview approved, ProfileAdmissionToken admission,
        CancellationToken token, FavoriteAssetKey? pending = null, Func<bool>? stillAllowed = null,
        TrashProtection? purgeConsent = null, Action? verifyMove = null)
    {
        if (!ReferenceEquals(approved.Host, this) || approved.Selection.IsShared
            || approved.Snapshot.Evidence.Length != approved.Occurrence.Length
            || !string.Equals(approved.Snapshot.Evidence.Sha256, approved.Occurrence.Sha256, StringComparison.OrdinalIgnoreCase))
            throw LegacyTrashSelection.Unavailable();
        EnsureReady();
        if (purgeConsent.HasValue) LegacyTrash.RequirePurgeEnabled();
        LegacyTrashEntry parked = LegacyTrash.Park(approved.Snapshot, approved.Selection.OwnerRevision, approved.Selection.References, () =>
        {
            if (stillAllowed?.Invoke() == false) throw LegacyTrashSelection.Unavailable();
            if (pending != null && (MediaRejectStore.KeyOf(approved.Occurrence) != pending
                || !new MediaRejectStore(_profileLease).Read().Contains(pending)))
                throw LegacyTrashSelection.Unavailable();
            var current = ReadLegacyTrashSelection(approved.Occurrence, token,
                allowUnassignedArchive: approved.Occurrence.Unassigned && verifyMove != null);
            if (current.IsShared || current.OwnerRevision != approved.Selection.OwnerRevision
                || current.Root != approved.Snapshot.Root || current.Path != approved.Snapshot.OriginalPath
                || !current.References.SequenceEqual(approved.Selection.References)) throw LegacyTrashSelection.Unavailable();
            if (purgeConsent is { } consent)
            {
                ReadTrashProfiles();
                RequireTrashConsent(ReadTrashMetadata(approved.Occurrence, current.LocalTagObservation, token).Protection, consent);
            }
            var policy = Config.TrashPolicy;
            var entries = LegacyTrash.Read();
            if (!policy.CanAdd(approved.Snapshot.Evidence.Length, MediaTrashPolicy.Size(entries)))
            {
                var visible = LegacyTrashSelection.FilterByContentBoundary(entries, ReadLocalMediaBoundary()).Visible;
                if (!policy.CanAdd(approved.Snapshot.Evidence.Length, MediaTrashPolicy.Size(visible)))
                    throw new MediaTrashCapacityException();
                throw LegacyTrashSelection.Unavailable();
            }
            verifyMove?.Invoke();
        }, admission, token);
        // The journal is authoritative once the rename commits. A crash before this optional write
        // leaves the older key coalesced with the same exact journal entry on the next read.
        if (pending != null) ForgetMigratedTrashKey(parked, admission, CancellationToken.None);
        return parked;
    }

    internal Task<IReadOnlyList<LegacyTrashEntry>> ReadLegacyTrashAsync(CancellationToken token = default)
        => Task.Run(() => { EnsureReady(); token.ThrowIfCancellationRequested(); return LegacyTrash.Read(); }, token);

    internal Task<LegacyTrashPhase?> ReadVisibleLegacyTrashPhaseAsync(LegacyTrashEntry expected) =>
        Task.Run(() => _profileLease.RunExclusive<LegacyTrashPhase?>(() =>
        {
            EnsureReady();
            var current = LegacyTrash.FindByOriginalPath(expected.OriginalPath);
            if (current == null || !MatchesLegacyTrashRow(expected with { Phase = current.Phase }, current)
                || !LegacyTrashSelection.IsAllowedByContentBoundary(current, ReadLocalMediaBoundary())) return null;
            return current.Phase != LegacyTrashPhase.Parked || LegacyTrash.IsParkedPayloadPresent(current) ? current.Phase : null;
        }));

    internal Task<IReadOnlyList<TrashProfileWarning>> ReadTrashMoveWarningsAsync(
        IReadOnlyList<LegacyTrashPreview> previews, CancellationToken token) =>
        Task.Run(() =>
        {
            EnsureReady();
            if (previews.Any(preview => !ReferenceEquals(preview.Host, this))) throw LegacyTrashSelection.Unavailable();
            return ReadTrashProfileWarnings(previews.Select(preview => Path.GetDirectoryName(preview.Snapshot.OriginalPath)!), token);
        }, token);

    internal Task<DirectTrashProtection> ReadDirectTrashProtectionAsync(LegacyTrashPreview preview, CancellationToken token) =>
        Task.Run(() => _profileLease.RunExclusive(() =>
        {
            EnsureReady();
            LegacyTrash.RequirePurgeEnabled();
            return new DirectTrashProtection(
                ReadTrashMetadata(preview.Occurrence, preview.Selection.LocalTagObservation, token).Protection,
                ReadTrashProfileWarnings(preview.Snapshot.OriginalPath, stageDirectory: null, token));
        }), token);

    internal Task<TrashPurgeReview> VerifyParkedTrashForPurgeAsync(
        IReadOnlyList<LegacyTrashEntry> approved, CancellationToken token) =>
        Task.Run(() => _profileLease.RunExclusive(() =>
        {
            EnsureReady();
            LegacyTrash.RequirePurgeEnabled();
            var current = LegacyTrash.Read().ToDictionary(row => row.Id);
            var boundary = ReadLocalMediaBoundary();
            var verified = new List<TrashPurgeCandidate>();
            Exception? failure = null;
            foreach (var entry in approved)
            {
                token.ThrowIfCancellationRequested();
                if (!current.TryGetValue(entry.Id, out var row) || !LegacyTrashSelection.IsAllowedByContentBoundary(row, boundary))
                    continue;
                try
                {
                    var (_, metadata) = ReadPurgeAuthorization(entry, row, token);
                    LegacyTrash.VerifyParkedForPurge(row, token);
                    verified.Add(new(row, metadata.Protection, ReadTrashProfileWarnings(row.OriginalPath, row.Payload.AbsoluteDirectory, token)));
                }
                catch (Exception error) when (IsMediaTrashError(error))
                {
                    if (failure == null || error is LegacyTrashRefusal && failure is not LegacyTrashRefusal)
                        failure = error;
                }
            }
            return new TrashPurgeReview(verified, failure);
        }), token);

    internal Task<(IReadOnlyList<LegacyTrashEntry> Visible, int Hidden)> FilterVisibleLegacyTrashAsync(
        IReadOnlyList<LegacyTrashEntry> entries, CancellationToken token = default)
        => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            EnsureReady();
            return LegacyTrashSelection.FilterByContentBoundary(entries, ReadLocalMediaBoundary());
        }, token);

    private bool AllowsLegacyTrashOccurrence(MediaLibraryEntry occurrence) =>
        LegacyTrashSelection.IsAllowedByContentBoundary(occurrence, ReadLocalMediaBoundary());

    internal bool AllowsLegacyTrashPreview(LegacyTrashEntry entry, CancellationToken token)
    {
        if (!LegacyTrashSelection.TryReadOwner(entry, out LegacyTrashOwner? owner)) return false;
        MediaLibraryEntry occurrence = owner!.Occurrence;
        return (occurrence.BooruPostId == null || occurrence.BooruIdentity != null)
            && AllowsClearMediaDialogPreview(occurrence.Thread, token);
    }

    internal Task<IReadOnlySet<string>> ReadVisibleTrashReservationDirectoriesAsync(string[] directories,
        CancellationToken token) => Task.Run<IReadOnlySet<string>>(() =>
    {
        try
        {
            return _profileLease.RunExclusive(() =>
            {
                var visible = new LegacyTrashDirectoryReservations();
                var hidden = new LegacyTrashDirectoryReservations();
                MediaContentBoundary boundary = ReadLocalMediaBoundary();
                foreach (LegacyTrashEntry entry in LegacyTrashStore.ReadDirectoryReservationEntries(_profileLease.ProfileDirectory))
                {
                    token.ThrowIfCancellationRequested();
                    (LegacyTrashSelection.IsAllowedByContentBoundary(entry, boundary) ? visible : hidden).Add(entry);
                }
                return directories.Where(directory => !hidden.Contains(directory) && visible.Contains(directory))
                    .ToHashSet(LegacyTrashStore.DirectoryComparer);
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or SqliteException or ObjectDisposedException)
        {
            return new HashSet<string>();
        }
    }, token);

    internal Task<LegacyTrashConflictObservation> InspectLegacyTrashConflictAsync(LegacyTrashEntry entry, CancellationToken token)
        => Task.Run(() =>
        {
            EnsureReady();
            return LegacyTrashSelection.IsAllowedByContentBoundary(entry, ReadLocalMediaBoundary())
                ? LegacyTrash.InspectConflict(entry) : default;
        }, token);

    internal Task<IReadOnlyList<LegacyTrashEntry>> RecoverLegacyTrashAsync(CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RecoverLegacyTrashAsync), "existing-media",
            admission => RunTrashWriteAsync<IReadOnlyList<LegacyTrashEntry>>(admission, token, () =>
            {
                var entries = LegacyTrash.Recover(admission, token);
                var pending = LegacyTrash.ReadPendingMetadataCleanup();
                foreach (var entry in pending)
                {
                    token.ThrowIfCancellationRequested();
                    TryFinishTrashMetadata(entry, admission);
                }
                return (entries, pending.Count != 0);
            }));

    internal async Task RetryLegacyTrashMetadataAsync(CancellationToken token)
    {
        if (!File.Exists(Path.Combine(ProfileDirectory, LegacyTrashStore.FileName))) return;
        var pending = await Task.Run(LegacyTrash.ReadPendingMetadataCleanup, token).ConfigureAwait(false);
        if (pending.Count == 0) return;
        await RunInteractiveWithAdmissionAsync(nameof(RetryLegacyTrashMetadataAsync), "existing-media", admission =>
            RunTrashWriteAsync(admission, token, () =>
            {
                var current = LegacyTrash.ReadPendingMetadataCleanup();
                foreach (var entry in current)
                {
                    token.ThrowIfCancellationRequested();
                    TryFinishTrashMetadata(entry, admission);
                }
                return (true, current.Count != 0);
            }), captureAfter: false).ConfigureAwait(false);
    }

    internal Task RestoreLegacyTrashAsync(LegacyTrashEntry approved, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(RestoreLegacyTrashAsync), "existing-media", admission => Task.Run(() =>
            LegacyTrash.Restore(approved.Id, current =>
            {
                AuthorizeLegacyTrashEntry(approved, current, token);
                ForgetMigratedTrashKey(current, admission, token);
            }, admission, token), token));

    internal Task PurgeLegacyTrashAsync(LegacyTrashEntry approved, CancellationToken token = default,
        Func<bool>? stillAllowed = null, TrashProtection consent = TrashProtection.None)
        => RunInteractiveWithAdmissionAsync(nameof(PurgeLegacyTrashAsync), "existing-media", admission =>
            RunTrashWriteAsync(admission, token, () =>
            {
                string? slot = null;
                var purged = LegacyTrash.Purge(approved.Id, current =>
                {
                    if (stillAllowed?.Invoke() == false) throw LegacyTrashSelection.Unavailable();
                    var (local, metadata) = ReadPurgeAuthorization(approved, current, token);
                    ReadTrashProfiles();
                    RequireTrashConsent(metadata.Protection, consent);
                    slot = local.Locator.RequestedFileName;
                }, admission, token, () => slot);
                TryFinishTrashMetadata(purged, admission);
                return (purged, true);
            }), captureAfter: false);

    private async Task<T> RunTrashWriteAsync<T>(ProfileAdmissionToken admission, CancellationToken token,
        Func<(T Result, bool RefreshMetadata)> operation)
    {
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var (result, refresh) = _profileLease.RunStoreWrite(admission, operation);
                if (refresh) RefreshTrashMetadata();
                return result;
            }, token).ConfigureAwait(false);
        }
        finally { _commands.Release(); }
    }

    internal Task<LegacyTrashReturnPreview> PrepareLegacyTrashReturnAsync(LegacyTrashEntry approved, string newName,
        CancellationToken token = default) => Task.Run(() =>
    {
        EnsureReady();
        var current = LegacyTrash.Read().SingleOrDefault(e => e.Id == approved.Id);
        if (current == null || !current.CanReturn || !MatchesLegacyTrashRow(approved, current))
            throw LegacyTrashSelection.Unavailable();
        var preview = LegacyTrash.PrepareReturn(current.Id, current.RecoveryRevision, newName, token);
        AuthorizeLegacyTrashLocation(current, token, preview.TargetPath);
        return preview;
    }, token);

    internal Task ReturnLegacyTrashConflictAsync(LegacyTrashReturnPreview approved, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(ReturnLegacyTrashConflictAsync), "existing-media", admission => Task.Run(() =>
            LegacyTrash.Return(approved, current =>
            {
                if (!current.CanReturn || approved.Id != current.Id || current.RecoveryRevision != approved.RecoveryRevision)
                    throw LegacyTrashSelection.Unavailable();
                AuthorizeLegacyTrashLocation(current, token, approved.TargetPath);
            }, admission, token), token));

    internal Task<LegacyTrashReleasePreview> PrepareLegacyTrashReleaseOriginalAsync(LegacyTrashEntry approved,
        CancellationToken token = default) => Task.Run(() =>
    {
        EnsureReady();
        var current = LegacyTrash.Read().SingleOrDefault(e => e.Id == approved.Id);
        if (current == null || !current.CanReleaseOriginal || !MatchesLegacyTrashRow(approved, current))
            throw LegacyTrashSelection.Unavailable();
        AuthorizeLegacyTrashLocation(current, token);
        return LegacyTrash.PrepareReleaseOriginal(current.Id, current.RecoveryRevision, token);
    }, token);

    internal Task<LegacyTrashEntry> ReleaseLegacyTrashOriginalAsync(LegacyTrashReleasePreview approved, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(ReleaseLegacyTrashOriginalAsync), "existing-media", admission => Task.Run(() =>
            LegacyTrash.ReleaseOriginal(approved, current =>
            {
                EnsureReady();
                if (!current.CanReleaseOriginal || current.Id != approved.Id || current.RecoveryRevision != approved.RecoveryRevision
                    || current.Snapshot != approved.Snapshot || current.StageIdentity != approved.StageIdentity)
                    throw LegacyTrashSelection.Unavailable();
                AuthorizeLegacyTrashLocation(current, token);
            }, admission, token), token));

    private (LocalMediaObservation Local, TrashMetadata Metadata) ReadPurgeAuthorization(
        LegacyTrashEntry approved, LegacyTrashEntry current, CancellationToken token)
    {
        var selection = AuthorizeLegacyTrashEntry(approved, current, token);
        if (!LegacyTrashSelection.TryReadOwner(current, out var owner)) throw LegacyTrashSelection.Unavailable();
        var metadata = ReadTrashMetadata(owner!.Occurrence, selection.LocalTagObservation, token);
        return (selection.LocalTagObservation!, metadata);
    }

    private LegacyTrashSelection AuthorizeLegacyTrashEntry(LegacyTrashEntry approved, LegacyTrashEntry current, CancellationToken token)
    {
        EnsureReady();
        if (!MatchesLegacyTrashRow(approved, current) || current.Phase != LegacyTrashPhase.Parked)
            throw LegacyTrashSelection.Unavailable();
        return AuthorizeLegacyTrashLocation(current, token);
    }

    private LegacyTrashSelection AuthorizeLegacyTrashLocation(LegacyTrashEntry current, CancellationToken token, string? returnPath = null)
    {
        if (returnPath != null && LegacyTrash.ContainsOriginalPath(returnPath)) throw LegacyTrashSelection.Unavailable();
        if (!LegacyTrashSelection.TryReadOwner(current, out var owner)) throw LegacyTrashSelection.Unavailable();
        LegacyTrashSelection now = ReadLegacyTrashSelection(owner!.Occurrence, token, refreshRevision: true, returnPath: returnPath,
            allowUnassignedArchive: owner.Occurrence.Unassigned);
        if (now.IsShared || now.Path != current.OriginalPath || now.Root != current.Snapshot.Root
            || owner.Entry.Length != current.Snapshot.Evidence.Length
            || !string.Equals(owner.Entry.Sha256, current.Snapshot.Evidence.Sha256, StringComparison.OrdinalIgnoreCase)
            || !now.References.SequenceEqual(current.References)) throw LegacyTrashSelection.Unavailable();
        return now;
    }

    internal static bool MatchesLegacyTrashRow(LegacyTrashEntry approved, LegacyTrashEntry current) =>
        approved.Id == current.Id && approved.Snapshot == current.Snapshot && approved.StageIdentity == current.StageIdentity
        && approved.RecoveryRevision == current.RecoveryRevision && approved.Phase == current.Phase && approved.RecoveryReason == current.RecoveryReason && approved.Displaced == current.Displaced
        && approved.OwnerRevision == current.OwnerRevision && approved.DeletedAt == current.DeletedAt
        && approved.DisplacedLocation == current.DisplacedLocation && approved.DisplacedFrom == current.DisplacedFrom
        && approved.ReturnIntent == current.ReturnIntent
        && (approved.PreviousDisplacements ?? []).SequenceEqual(current.PreviousDisplacements ?? [])
        && approved.References.SequenceEqual(current.References);

    // The native service invokes authorization on the profile lease's writer thread. Read lease-protected
    // stores on that same thread. All asynchronous work afterwards sees frozen catalogs and read-only files.
    private LegacyTrashSelection ReadLegacyTrashSelection(MediaLibraryEntry occurrence, CancellationToken token, bool refreshRevision = false,
        string? returnPath = null, bool allowUnassignedArchive = false)
    {
        token.ThrowIfCancellationRequested();
        if (_registry.StorageRelocationWorkStore is not { } work || _registry.BooruCatalog is not { } booru
            || occurrence.Directory == null || _downloadQueue.HasStorageRelocationTransfer(occurrence.Directory)
            || !AllowsLegacyTrashOccurrence(occurrence))
            throw LegacyTrashSelection.Unavailable();
        StorageRelocationReferences references = new(_profileLease, _content.Catalog, work, booru, ManualImportStore);
        var registry = references.Read(token);
        var imports = ManualImportStore.Read(token);
        return Task.Run(async () =>
        {
            // A later capture or different import batch may advance the global revision while the file is parked.
            // Retain every selected occurrence field; re-resolve it at the current revision for a new management action.
            async Task<ArchivedThreadView?> Thread(ResourceId id, CancellationToken ct)
            {
                await using var reader = await ArchiveReader.OpenAsync(ProfileDirectory, ct).ConfigureAwait(false);
                return await reader.ReadThreadAsync(id, ct).ConfigureAwait(false);
            }
            if (refreshRevision && !occurrence.IsCatalogMedium)
            {
                var thread = await Thread(occurrence.Thread, token).ConfigureAwait(false) ?? throw LegacyTrashSelection.Unavailable();
                occurrence = occurrence with { ThreadRevision = thread.Summary.Revision };
            }
            return await LegacyTrashSelection.ResolveAsync(occurrence, registry, imports, ProfileDirectory,
                Thread, MediaAssetReader.OpenAsync, token, returnPath, allowUnassignedArchive).ConfigureAwait(false);
        }, token).GetAwaiter().GetResult();
    }
}
