using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;
using Serilog;

namespace MeowChan.Desktop;

[Flags]
internal enum TrashProtection { None = 0, Favorite = 1, Rated = 2, Tagged = 4, Album = 8, Labelled = 16 }

internal sealed partial class DesktopSessionHost
{
    private sealed record TrashMetadata(FavoriteAssetKey Key, FavoriteEntry[] Favorites, FavoriteAssetKey[] Ratings,
        FavoriteAssetKey[] Labels, PrivateMediaTagAssignment[] BoundTags, PrivateLocalMediaTagAssignment[] LocalTags,
        MediaAlbumMemberKey? AlbumMember, TagQueueKey[] Queue)
    {
        internal TrashProtection Protection =>
            (Favorites.Length > 0 ? TrashProtection.Favorite : TrashProtection.None)
            | (Ratings.Length > 0 ? TrashProtection.Rated : TrashProtection.None)
            | (Labels.Length > 0 ? TrashProtection.Labelled : TrashProtection.None)
            | (BoundTags.Length + LocalTags.Length > 0 ? TrashProtection.Tagged : TrashProtection.None)
            | (AlbumMember.HasValue ? TrashProtection.Album : TrashProtection.None);
    }

    private TrashMetadata ReadTrashMetadata(MediaLibraryEntry occurrence, LocalMediaObservation? local, CancellationToken token)
    {
        if (MediaRejectStore.KeyOf(occurrence) is not { } key || MediaAlbumMemberKey.BytesOf(occurrence) is not { } member
            || local == null)
            throw new LegacyTrashRefusal("mediaTrash.protectionUnreadable");

        bool Matches(FavoriteAssetKey stored) => stored.Thread == key.Thread && stored.MediaIdentifier == key.MediaIdentifier
            && stored.Variant == key.Variant && string.Equals(stored.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase);

        try
        {
            var favorites = ReadTrashProtection("media-favorites.json", ProfileStoreLimits.FavoriteFileCeilingBytes,
                FavoriteStore.ReadProtectionEntries, token);
            var ratings = ReadTrashProtection("media-ratings.json", ProfileStoreLimits.FavoriteFileCeilingBytes, bytes =>
            {
                var indexes = MediaRatingStore.ReadCleanupIndexes(bytes);
                return Tuple.Create(indexes.Ratings, indexes.Labels);
            }, token);
            var tags = ReadTrashProtection(PrivateTagStore.FileName, PrivateTagStore.MaximumBytes,
                PrivateTagStore.ReadProtectionSnapshot, token);
            var albums = ReadTrashProtection(MediaAlbumStore.FileName, MediaAlbumStore.MaximumFileBytes,
                MediaAlbumStore.ReadCleanupMembers, token, hasBackup: false);
            var queue = ReadTrashProtection(TagQueueStore.FileName, ProfileStoreLimits.TagQueueFileCeilingBytes,
                TagQueueStore.ReadCleanupItems, token);
            var registration = tags?.ResolveLocal(local);
            if (registration?.State == LocalMediaResolutionState.Conflict)
                throw new InvalidDataException("Conflicting local tag registration.");

            var queueKey = TagQueueKey.From(occurrence.Thread, occurrence.Directory!, occurrence.AssetId!,
                occurrence.PostId, occurrence.Position, occurrence.ImportItemId, occurrence.BooruPostId);
            MediaIdentity? boundIdentity = occurrence.PostId is { } post && occurrence.Position is { } position
                && occurrence.AttachmentRevisionKey != null
                ? new(occurrence.Thread, post, position, key.MediaIdentifier, key.Variant,
                    TransferMediaRole.Original, key.Sha256.ToLowerInvariant()) : null;
            return new(key, favorites?.Where(item => Matches(item.Key)).ToArray() ?? [],
                ratings?.Item1.Where(item => Matches(item.Key)).Select(item => item.Key).ToArray() ?? [],
                ratings?.Item2.Where(item => Matches(item.Key)).Select(item => item.Key).ToArray() ?? [],
                tags?.MediaAssignments.Where(item => item.Target.Identity == boundIdentity).ToArray() ?? [],
                registration?.Target is { } target ? tags!.LocalAssignments.Where(item => item.Target == target).ToArray() : [],
                albums?.Contains(member) == true ? member : null,
                queue?.Where(item => item.Key == queueKey && item.Length == occurrence.Length
                    && Matches(new(item.Thread, item.MediaId, item.Variant, item.Sha256))).Select(item => item.Key).ToArray() ?? []);
        }
        catch (Exception error) when (CleanupEvidenceError(error) || error is PrivateTagStoreException or NewerRatingsVersionException)
        {
            throw new LegacyTrashRefusal("mediaTrash.protectionUnreadable");
        }
    }

    private static void RequireTrashConsent(TrashProtection actual, TrashProtection approved)
    {
        if ((actual & ~approved) != TrashProtection.None)
            throw new LegacyTrashRefusal("mediaTrash.protectionChanged");
    }

    // Idempotent. Only a proven, journaled deletion leaves a cleanup slot to retry.
    private void TryFinishTrashMetadata(LegacyTrashEntry purged, ProfileAdmissionToken admission)
    {
        if (purged.MetadataCleanupSlot is not { } slot
            || !LegacyTrashSelection.TryReadOwner(purged, out var owner)) return;
        try
        {
            MediaLibraryEntry occurrence = owner!.Occurrence;
            LocalMediaObservation.TryCreate(occurrence.Thread, occurrence.Directory, slot, occurrence.AssetId,
                occurrence.Length, occurrence.Sha256, out var local);
            var metadata = ReadTrashMetadata(occurrence, local, CancellationToken.None);
            var rejects = new MediaRejectStore(_profileLease);
            bool marked = rejects.Read().Contains(metadata.Key);
            bool hasKeyMetadata = marked || metadata.Favorites.Length + metadata.Ratings.Length + metadata.Labels.Length > 0;
            bool keyIsOrphaned = hasKeyMetadata && !HasOtherTrashKeyOwner(purged, occurrence, metadata.Key);
            bool albumIsOrphaned = metadata.AlbumMember is { } albumMember && !HasOtherTrashAlbumMember(purged, albumMember);
            if (keyIsOrphaned)
            {
                var favorites = new FavoriteStore(ProfileDirectory, _profileLease);
                foreach (var favorite in metadata.Favorites)
                    favorites.SetFavoriteAdmitted(favorite, false, admission);
                var ratings = new MediaRatingStore(ProfileDirectory, _profileLease);
                foreach (var key in metadata.Ratings) ratings.Set(key, null);
                foreach (var key in metadata.Labels) ratings.SetLabel(key, null);
                if (marked) rejects.SetAdmitted(metadata.Key, false, admission, CancellationToken.None);
            }
            if (metadata.BoundTags.Length + metadata.LocalTags.Length > 0)
                new PrivateTagStore(ProfileDirectory, _profileLease, _privateTagLimits)
                    .RemoveTrashAssignmentsAdmitted(metadata.BoundTags, metadata.LocalTags, admission);
            if (albumIsOrphaned && metadata.AlbumMember is { } member)
                new MediaAlbumStore(_profileLease).RemoveMemberAdmitted(member, admission);
            if (metadata.Queue.Length > 0)
                new TagQueueStore(ProfileDirectory, _profileLease).Remove(metadata.Queue);
            LegacyTrash.FinishMetadataCleanup(purged, admission);
        }
        catch (Exception error) when (CleanupEvidenceError(error) || error is PrivateTagStoreException or NewerRatingsVersionException)
        {
            Log.Warning("Media trash metadata cleanup remains pending ({FailureType})", error.GetType().Name);
        }
    }

    // Refresh already-published indexes after releasing the lease, keeping the host's normal lock order.
    private void RefreshTrashMetadata()
    {
        try
        {
            lock (_favoritesSync)
            {
                if (_favoritesStore != null)
                {
                    _favoriteEntries = _favoritesStore.List();
                    PublishFavoriteIndex();
                }
            }
            lock (_ratingsSync)
            {
                if (_ratingsStore != null) PublishMediaRatingIndexes(_ratingsStore);
            }
            lock (_tagQueueOperations)
            {
                if (_tagQueueStore != null)
                {
                    var snapshot = _tagQueueStore.Read();
                    Publish(snapshot);
                    _tagQueueDecisions.ForgetMissing(snapshot);
                }
            }
        }
        catch (Exception error) when (CleanupEvidenceError(error))
        {
            Log.Warning("Media trash indexes could not be refreshed ({FailureType})", error.GetType().Name);
        }
        OnMediaTagsCarriedOver();
        SignalChanged();
    }

    private bool HasOtherTrashKeyOwner(LegacyTrashEntry purged, MediaLibraryEntry occurrence, FavoriteAssetKey key)
    {
        if (LegacyTrash.Read().Any(entry => entry.Id != purged.Id && entry.Phase != LegacyTrashPhase.Purged
            && LegacyTrashSelection.TryReadOwner(entry, out var owner) && MediaRejectStore.KeyOf(owner!.Occurrence) == key))
            return true;
        if (occurrence.IsCatalogMedium) return false;

        return Task.Run(async () =>
        {
            await using var reader = await ArchiveReader.OpenAsync(ProfileDirectory).ConfigureAwait(false);
            var thread = await reader.ReadThreadAsync(occurrence.Thread).ConfigureAwait(false);
            if (thread == null) throw LegacyTrashSelection.Unavailable();
            foreach (string directory in thread.MediaDirectories.Distinct(StorageRelocationPaths.Comparer))
            {
                var manifest = await MediaAssetReader.OpenAsync(directory).ConfigureAwait(false);
                if (manifest.Status != MediaManifestStatus.Available) throw LegacyTrashSelection.Unavailable();
                for (int offset = 0; offset < manifest.Count; offset += 500)
                    if (manifest.GetPage(offset, 500).Any(asset => asset.MediaIdentifier == key.MediaIdentifier
                        && asset.Variant == key.Variant && string.Equals(asset.Sha256, key.Sha256, StringComparison.OrdinalIgnoreCase)
                        && IsOtherTrashAsset(asset, purged))) return true;
            }
            return false;
        }).GetAwaiter().GetResult();
    }

    private static bool IsOtherTrashAsset(MediaAssetReference asset, LegacyTrashEntry purged)
    {
        if (asset.PreviewOnly || StorageRelocationPaths.Equal(asset.Path, purged.OriginalPath)) return false;
        try { return (File.GetAttributes(asset.Path) & FileAttributes.Directory) == 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { throw LegacyTrashSelection.Unavailable(); }
    }

    private bool HasOtherTrashAlbumMember(LegacyTrashEntry purged, MediaAlbumMemberKey key)
    {
        if (_registry.StorageRelocationWorkStore is not { } work || _registry.BooruCatalog is not { } booru)
            throw LegacyTrashSelection.Unavailable();

        if (LegacyTrash.Read().Any(entry => entry.Id != purged.Id && entry.Phase != LegacyTrashPhase.Purged
            && MediaAlbumMemberKey.BytesOf(entry.Snapshot.Evidence.Sha256, entry.Snapshot.Evidence.Length) == key))
            return true;
        var folders = new FolderSourceCatalog(ProfileDirectory, _profileLease).Read();
        if (folders.Items.Any(item => item.State != FolderSourceItemState.Missing
            && MediaAlbumMemberKey.BytesOf(item.Sha256, item.Length) == key)) return true;

        var references = new StorageRelocationReferences(_profileLease, _content.Catalog, work, booru, ManualImportStore)
            .Read(CancellationToken.None);
        var directories = references.Archives.Select(owner => owner.Directory)
            .Concat(references.Imports.Select(batch => batch.Directory))
            .Concat(references.Booru.Select(BooruMediaProjection.DirectoryOf).OfType<string>())
            .Distinct(StorageRelocationPaths.Comparer).ToArray();
        return Task.Run(async () =>
        {
            foreach (string directory in directories)
            {
                var manifest = await MediaAssetReader.OpenAsync(directory).ConfigureAwait(false);
                if (manifest.Status != MediaManifestStatus.Available) throw LegacyTrashSelection.Unavailable();
                for (int offset = 0; offset < manifest.Count; offset += 500)
                    if (manifest.GetPage(offset, 500).Any(asset => MediaAlbumMemberKey.BytesOf(asset.Sha256, asset.Length) == key
                        && IsOtherTrashAsset(asset, purged)))
                        return true;
            }
            return false;
        }).GetAwaiter().GetResult();
    }

    private T? ReadTrashProtection<T>(string name, int maximumBytes, Func<byte[], T> parse, CancellationToken token,
        bool hasBackup = true) where T : class
    {
        byte[]? primary = ReadCleanupOptionalFile(name, maximumBytes, token);
        byte[]? backup = ReadCleanupOptionalFile(name + ".bak", maximumBytes, token);
        if (backup != null)
        {
            if (primary == null || !hasBackup) throw new InvalidDataException("A protection index requires recovery.");
            _ = parse(backup);
        }
        return primary == null ? null : parse(primary);
    }
}
