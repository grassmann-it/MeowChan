using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.Desktop;

internal sealed record ArchiveCleanupTrashFile(MediaLibraryEntry Occurrence, string Path, string ManifestGeneration,
    IReadOnlyList<ArchiveCleanupReason> Protections)
{
    internal long Length => Occurrence.Length!.Value;
}

internal sealed record ArchiveCleanupTrashInventory(ArchiveCleanupPreview Preview,
    IReadOnlyDictionary<ResourceId, ArchiveCleanupTrashFile[]> Files);

internal sealed record ArchiveCleanupTrashResult(IReadOnlyList<LegacyTrashEntry> Moved,
    IReadOnlyList<ResourceId> AffectedThreads, bool Canceled, IReadOnlyList<Exception> Errors);

internal sealed partial class DesktopSessionHost
{
    internal async Task<ArchiveCleanupTrashInventory> PrepareArchiveCleanupTrashAsync(
        IReadOnlyCollection<ResourceId> openThreads, CancellationToken token)
    {
        ArchiveCleanupPreview preview = await PrepareArchiveCleanupAsync(openThreads, token).ConfigureAwait(false);
        var files = new Dictionary<ResourceId, ArchiveCleanupTrashFile[]>();
        if (!preview.Complete || preview.IsStale) return new(preview, files);

        await using var reader = await ArchiveReader.OpenAsync(ProfileDirectory, token).ConfigureAwait(false);
        var boundary = ReadLocalMediaBoundary();
        var albumMembers = preview.AlbumMembers.ToHashSet();
        var taggedThreads = new PrivateTagStore(ProfileDirectory, _profileLease, _privateTagLimits).ReadSnapshot()
            .ThreadAssignments.Select(assignment => assignment.Thread).ToHashSet();
        foreach (var row in preview.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Eligibility is not (ArchiveCleanupEligibility.Candidate or ArchiveCleanupEligibility.Protected)
                || row.Media.SavedAssetCount is not (> 0 and <= ArchiveCleanupPreview.MaximumSavedAssets)
                || row.Media.Error != null || row.Media.Directories.Any(directory => directory.Journal != null)
                || !boundary.Allows(row.Id)
                || row.Reasons.Any(reason => reason is not (ArchiveCleanupReason.ThreadFavorite or ArchiveCleanupReason.MediaFavorite
                    or ArchiveCleanupReason.MediaRating or ArchiveCleanupReason.MediaLabel or ArchiveCleanupReason.PrivateTag
                    or ArchiveCleanupReason.MediaAlbum)))
                continue;

            var thread = await reader.ReadThreadAsync(row.Id, token).ConfigureAwait(false);
            if (thread == null || thread.Summary != row.Summary) continue;
            var manifests = row.Media.Directories.Select(item => item.Manifest).OfType<MediaAssetSnapshot>().ToArray();
            var gallery = GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true, includeOtherMedia: true, token);
            var candidates = new List<ArchiveCleanupTrashFile>();
            foreach (var group in gallery.Entries.GroupBy(entry => entry.Asset.Path, LegacyTrashReservations.Paths))
            {
                if (group.Count() != 1) continue;
                var entry = group.Single();
                var occurrence = MediaLibraryIndexBuilder.EntryOf(row.Summary, entry);
                if (entry.Asset.PreviewOnly || entry.Manifest.Generation == null
                    || !LegacyTrashSelection.CanOffer(occurrence, allowUnassignedArchive: true)) continue;
                var protections = new List<ArchiveCleanupReason>();
                if (row.Reasons.Contains(ArchiveCleanupReason.ThreadFavorite)) protections.Add(ArchiveCleanupReason.ThreadFavorite);
                if (taggedThreads.Contains(row.Id)) protections.Add(ArchiveCleanupReason.PrivateTag);
                if (row.Reasons.Count != 0)
                {
                    LocalMediaObservation.TryCreate(occurrence.Thread, occurrence.Directory, entry.Asset.RequestedFileName,
                        occurrence.AssetId, occurrence.Length, occurrence.Sha256, out var local);
                    var protection = ReadTrashMetadata(occurrence, local, token).Protection;
                    if (protection.HasFlag(TrashProtection.Favorite)) protections.Add(ArchiveCleanupReason.MediaFavorite);
                    if (protection.HasFlag(TrashProtection.Rated)) protections.Add(ArchiveCleanupReason.MediaRating);
                    if (protection.HasFlag(TrashProtection.Labelled)) protections.Add(ArchiveCleanupReason.MediaLabel);
                    if (protection.HasFlag(TrashProtection.Tagged) && !protections.Contains(ArchiveCleanupReason.PrivateTag))
                        protections.Add(ArchiveCleanupReason.PrivateTag);
                }
                // The archive inventory may rely on another album copy as a witness. Each copy
                // remains protected here because both copies can be selected in the same move.
                if (MediaAlbumMemberKey.BytesOf(occurrence) is { } member && albumMembers.Contains(member))
                    protections.Add(ArchiveCleanupReason.MediaAlbum);
                candidates.Add(new(occurrence, entry.Asset.Path, entry.Manifest.Generation, protections.ToArray()));
            }
            if (candidates.Count != 0) files.Add(row.Id, candidates.ToArray());
        }
        return new(preview, files);
    }

    internal Task<IReadOnlyList<TrashProfileWarning>> ReadArchiveCleanupTrashWarningsAsync(
        IReadOnlyList<ArchiveCleanupTrashFile> selected, CancellationToken token) =>
        Task.Run(() => ReadTrashProfileWarnings(selected.Select(file => Path.GetDirectoryName(file.Path)!), token), token);

    internal Task<ArchiveCleanupTrashResult> MoveArchiveCleanupToTrashAsync(ArchiveCleanupTrashInventory inventory,
        IReadOnlyList<ArchiveCleanupTrashFile> selected, IReadOnlyCollection<ResourceId> openThreads,
        IReadOnlyList<TrashProfileWarning> approvedWarnings, bool includeProtected, IProgress<int>? progress, CancellationToken token)
    {
        var files = selected.ToArray();
        var open = OrderedCleanupIds(openThreads);
        var warnings = approvedWarnings.ToHashSet();
        return RunInteractiveWithAdmissionAsync(nameof(MoveArchiveCleanupToTrashAsync), "existing-media",
            admission => MoveArchiveCleanupToTrashAdmittedAsync(inventory, files, open, warnings, includeProtected, progress, admission, token));
    }

    private async Task<ArchiveCleanupTrashResult> MoveArchiveCleanupToTrashAdmittedAsync(ArchiveCleanupTrashInventory inventory,
        ArchiveCleanupTrashFile[] files, ResourceId[] open, IReadOnlySet<TrashProfileWarning> approvedWarnings, bool includeProtected,
        IProgress<int>? progress, ProfileAdmissionToken admission, CancellationToken token)
    {
        List<LegacyTrashEntry> moved = new();
        HashSet<ResourceId> affected = new();
        List<Exception> errors = new();
        bool commandHeld = false;
        try
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            commandHeld = true;
            EnsureReady();
            var preview = inventory.Preview;
            if (!preview.Complete || preview.IsStale || preview.ProfileBinding != ArchiveCleanupProfileBinding
                || !open.SequenceEqual(preview.OpenThreadIds) || files.Length == 0
                || files.Select(file => file.Path).Distinct(LegacyTrashReservations.Paths).Count() != files.Length
                || files.Any(file => !includeProtected && file.Protections.Count != 0
                    || !inventory.Files.TryGetValue(file.Occurrence.Thread, out var candidates)
                    || !candidates.Any(candidate => ReferenceEquals(candidate, file))))
                throw LegacyTrashSelection.Unavailable();
            var ids = files.Select(file => file.Occurrence.Thread).ToHashSet();
            await using var reservation = await _registry.TryReserveArchiveCleanupAsync(
                CleanupResources(preview.Rows.Where(row => ids.Contains(row.Id))), token).ConfigureAwait(false);
            if (reservation == null) throw LegacyTrashSelection.Unavailable();
            var guard = await ReadArchiveCleanupGuardTokensAsync(open, token).ConfigureAwait(false);
            if (!guard.Reliable || guard.ProtectionToken != preview.ProtectionToken || guard.WorkToken != preview.WorkToken)
                throw new LegacyTrashRefusal("archive.cleanup.stale");

            await Task.Run(() =>
            {
                for (int i = 0; i < files.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Report(i);
                    var file = files[i];
                    try
                    {
                        var occurrence = file.Occurrence;
                        var selection = ReadLegacyTrashSelection(occurrence, token, allowUnassignedArchive: true);
                        if (!LegacyTrashReservations.Paths.Equals(file.Path, selection.Path)
                            || selection.IsShared || selection.ManifestGeneration != file.ManifestGeneration)
                            throw LegacyTrashSelection.Unavailable();
                        var snapshot = LegacyTrash.Prepare(selection.Root, selection.Path, occurrence.Sha256!, file.Length, token);
                        affected.Add(occurrence.Thread);
                        moved.Add(ParkLegacyTrashAdmitted(new(this, occurrence, selection, snapshot), admission, token, verifyMove: () =>
                        {
                            var current = ReadCleanupProtectionFiles(token);
                            if (ArchiveCleanupFingerprint.Of(new { Files = current.Fingerprint, Open = open }) != preview.ProtectionToken)
                                throw new LegacyTrashRefusal("archive.cleanup.stale");
                            if (ReadTrashProfileWarnings(selection.Path, stageDirectory: null, token).Any(warning => !approvedWarnings.Contains(warning)))
                                throw new LegacyTrashRefusal("archive.cleanup.trash.profilesChanged");
                        }));
                    }
                    catch (Exception error) when (IsMediaTrashError(error))
                    {
                        errors.Add(error);
                        if (error is LegacyTrashRefusal or MediaTrashCapacityException) break;
                    }
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsMediaTrashError(error)) { errors.Add(error); }
        finally
        {
            if (commandHeld) _commands.Release();
        }
        return new(moved, affected.ToArray(), token.IsCancellationRequested, errors);
    }
}
