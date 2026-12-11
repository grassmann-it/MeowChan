using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using Serilog;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    internal Task<MediaLibraryEntry> ResolveGalleryTrashOccurrenceAsync(GalleryEntry target, CancellationToken token) =>
        Task.Run(async () =>
        {
            EnsureReady();
            if (MediaRejectStore.KeyOf(target) is not { } key) throw LegacyTrashSelection.Unavailable();
            return await FindTrashOccurrenceAsync(key, target, token).ConfigureAwait(false);
        }, token);

    internal Task<IReadOnlyList<FavoriteAssetKey>> ReadPendingMediaTrashAsync(CancellationToken token) =>
        Task.Run<IReadOnlyList<FavoriteAssetKey>>(() => _profileLease.RunExclusive<IReadOnlyList<FavoriteAssetKey>>(() =>
        {
            EnsureReady();
            token.ThrowIfCancellationRequested();
            MediaContentBoundary boundary = ReadLocalMediaBoundary();
            var pending = new MediaRejectStore(_profileLease).Read();
            if (pending.Keys.Count == 0) return [];
            var journaled = LegacyTrashStore.ReadDirectoryReservationEntries(ProfileDirectory)
                .Where(entry => LegacyTrashSelection.IsAllowedByContentBoundary(entry, boundary))
                .Select(entry => LegacyTrashSelection.TryReadOwner(entry, out var owner)
                    ? MediaRejectStore.KeyOf(owner!.Occurrence) : null).ToHashSet();
            return pending.Keys.Where(key => boundary.Allows(key.Thread) && !journaled.Contains(key))
                .OrderBy(key => key.Thread.ToString(), StringComparer.Ordinal)
                .ThenBy(key => key.MediaIdentifier, StringComparer.Ordinal)
                .ThenBy(key => key.Variant, StringComparer.Ordinal)
                .ThenBy(key => key.Sha256, StringComparer.Ordinal).ToArray();
        }), token);

    internal Task RemovePendingMediaTrashAsync(FavoriteAssetKey key, CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(RemovePendingMediaTrashAsync), "existing-media", admission => Task.Run(() =>
            _profileLease.RunExclusive(() =>
            {
                EnsureReady();
                if (!AllowsLocalMediaThread(key.Thread)) throw LegacyTrashSelection.Unavailable();
                return new MediaRejectStore(_profileLease).SetAdmitted(key, false, admission, token);
            }), token), captureAfter: false);

    internal async Task<LegacyTrashPreview> PreparePendingMediaTrashAsync(FavoriteAssetKey key, CancellationToken token)
    {
        if (!(await ReadPendingMediaTrashAsync(token).ConfigureAwait(false)).Contains(key))
            throw LegacyTrashSelection.Unavailable();
        return await PrepareLegacyTrashAsync(await Task.Run(() => FindTrashOccurrenceAsync(key, null, token), token)
            .ConfigureAwait(false), token).ConfigureAwait(false);
    }

    private async Task<MediaLibraryEntry> FindTrashOccurrenceAsync(FavoriteAssetKey key, GalleryEntry? target, CancellationToken token)
    {
        if (!AllowsLocalMediaThread(key.Thread)) throw LegacyTrashSelection.Unavailable();
        List<MediaLibraryEntry> candidates = new();
        if (BooruMediaIdentity.TryGetPostKey(key.Thread, out var identity))
        {
            var post = ReadBooruCatalog()?.VisiblePost(identity);
            if (post is { LocalAssetId: { } assetId } && BooruMediaProjection.DirectoryOf(post) is { } directory)
            {
                var manifest = await OpenMediaManifestAsync(directory, token).ConfigureAwait(false);
                var asset = manifest.FindById(assetId);
                if (asset != null && BooruMediaProjection.IsTheOriginalOf(asset, identity))
                    candidates.Add(BooruMediaProjection.EntryOf(post, directory, asset));
            }
        }
        else if (ManualImportIdentity.TryGetBatchId(key.Thread, out Guid batchId))
        {
            if (ReadManualImportCatalog()?.Find(batchId) is { State: ManualImportBatchState.Completed } batch)
            {
                var manifest = await OpenMediaManifestAsync(batch.Directory, token).ConfigureAwait(false);
                foreach (var item in batch.Items.Where(item => item.State == ManualImportItemState.Committed
                    && item.MediaIdentifier == key.MediaIdentifier && string.Equals(item.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase)))
                    if (ManualImportMediaProjection.Matching(manifest, item) is { } asset)
                        candidates.Add(ManualImportMediaProjection.EntryOf(batch, item, asset));
            }
        }
        else
        {
            await using var reader = await OpenArchiveReaderAsync(token).ConfigureAwait(false);
            if (await reader.ReadThreadAsync(key.Thread, token).ConfigureAwait(false) is { } thread)
            {
                List<MediaAssetSnapshot> manifests = new();
                foreach (string directory in thread.MediaDirectories.Distinct(StringComparer.Ordinal))
                    manifests.Add(await OpenMediaManifestAsync(directory, token).ConfigureAwait(false));
                candidates.AddRange(GallerySelection.BuildCancellable(thread, manifests, allSavedVersions: true,
                    includeOtherMedia: true, token: token).Entries
                    .Where(entry => MediaRejectStore.KeyOf(entry) == key)
                    .Select(entry => MediaLibraryIndexBuilder.EntryOf(thread.Summary, entry)));
            }
        }
        // Check uniqueness before checking eligibility. An ineligible second occurrence still makes a Q3 identity ambiguous.
        MediaLibraryEntry[] exact = candidates.Where(entry => MediaRejectStore.KeyOf(entry) == key
            && (target == null || MediaMenuIdentity.Matches(entry, target))).Take(2).ToArray();
        if (exact.Length != 1 || !LegacyTrashSelection.CanOffer(exact[0]) || !AllowsLegacyTrashOccurrence(exact[0]))
            throw LegacyTrashSelection.Unavailable();
        return exact[0];
    }

    internal Task<IReadOnlyList<LegacyTrashEntry>> SweepMediaTrashAsync(CancellationToken token) =>
        RunInteractiveWithAdmissionAsync(nameof(SweepMediaTrashAsync), "existing-media", admission =>
            RunTrashWriteAsync<IReadOnlyList<LegacyTrashEntry>>(admission, token, () =>
            {
                EnsureReady();
                if (!LegacyTrashService.SupportsAutomaticRetention || !CanPurgeLegacyTrash || Config.TrashPolicy.Days == 0)
                    return ([], false);
                var visible = LegacyTrashSelection.FilterByContentBoundary(LegacyTrash.Read(), ReadLocalMediaBoundary()).Visible;
                string? slot = null;
                var purged = LegacyTrash.PurgeExpired(visible, () => Config.TrashPolicy, TimeProvider.System.GetUtcNow(),
                    (approved, current) =>
                    {
                        var (local, metadata) = ReadPurgeAuthorization(approved, current, token);
                        RequireTrashConsent(metadata.Protection, TrashProtection.None);
                        var warnings = ReadTrashProfileWarnings(current.OriginalPath, current.Payload.AbsoluteDirectory, token);
                        if (warnings.Count != 0) throw LegacyTrashSelection.Unavailable();
                        slot = local.Locator.RequestedFileName;
                    },
                    error => Log.Warning("Media trash retention skipped a row ({FailureType})", error.GetType().Name),
                    admission, token, () => slot, committed => TryFinishTrashMetadata(committed, admission));
                return (purged, purged.Count != 0);
            }), captureAfter: false);

    private void ForgetMigratedTrashKey(LegacyTrashEntry entry, ProfileAdmissionToken admission, CancellationToken token)
    {
        if (!LegacyTrashSelection.TryReadOwner(entry, out var owner) || MediaRejectStore.KeyOf(owner!.Occurrence) is not { } key) return;
        try { new MediaRejectStore(_profileLease).SetAdmitted(key, false, admission, token); }
        catch (Exception error) when (IsMediaTrashError(error))
        {
            // The original can still be recovered if the older store is unreadable.
            Log.Warning("Media trash could not retire a previous entry ({FailureType})", error.GetType().Name);
        }
    }

    internal Task<IReadOnlyList<MediaLibraryEntry>> ReadThreadParkedMediaAsync(ResourceId resource, CancellationToken token) =>
        Task.Run<IReadOnlyList<MediaLibraryEntry>>(() =>
        {
            token.ThrowIfCancellationRequested();
            MediaContentBoundary boundary = ReadLocalMediaBoundary();
            return LegacyTrashStore.ReadDirectoryReservationEntries(ProfileDirectory)
                .Where(entry => entry.Phase is LegacyTrashPhase.Parked or LegacyTrashPhase.Restoring or LegacyTrashPhase.Purging
                    && LegacyTrashSelection.IsAllowedByContentBoundary(entry, boundary))
                .Select(entry => LegacyTrashSelection.TryReadOwner(entry, out var owner) ? owner!.Occurrence : null)
                .OfType<MediaLibraryEntry>().Where(entry => entry.Thread == resource).ToArray();
        }, token);

    internal static bool IsMediaTrashError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or SqliteException;

    internal static bool IsMediaTrashFileBusy(Exception error) => OperatingSystem.IsWindows()
        && error is IOException { InnerException: Win32Exception { NativeErrorCode: 32 or 33 } }
            or IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) };
}
