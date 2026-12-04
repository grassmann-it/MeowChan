using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed record ArchivePermanentDeletionPlan(ArchiveDeletionPlan Catalog, ArchiveFilesPlan Files, int RatingCount = 0, int ColorLabelCount = 0);

internal sealed record ArchivePermanentDeletionResult(IReadOnlyList<ResourceId> DeletedThreads,
    IReadOnlyList<string> Errors, ArchiveFilesResult? Files, IReadOnlyList<ResourceId>? RatingCleanupThreads = null,
    IReadOnlyList<ResourceId>? TagCleanupThreads = null, IReadOnlyList<ResourceId>? GalleryMetadataCleanupThreads = null);

internal sealed partial class DesktopSessionHost
{
    // Observation only: the accepted command still owns admission after physical deletion.
    internal Action<ProfileAdmissionToken>? AfterArchiveDeletionFilesForTests { get; set; }

    internal Task<ArchivePermanentDeletionPlan> PrepareArchiveDeletionAsync(
        IReadOnlyCollection<ResourceId> ids, CancellationToken token = default)
    {
        ResourceId[] frozen = ids.ToArray();
        return RunInteractiveAsync(nameof(PrepareArchiveDeletionAsync), "profile", () => PrepareArchiveDeletionAdmittedCoreAsync(frozen, token));
    }

    private async Task<ArchivePermanentDeletionPlan> PrepareArchiveDeletionAdmittedCoreAsync(
        IReadOnlyCollection<ResourceId> ids, CancellationToken token = default)
    {
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            ArchiveDeletionPlan catalog = await _content.Catalog.PrepareDeletionAsync(ids, token).ConfigureAwait(false);
            (int ratingCount, int colorLabelCount) = ReadMediaAnnotationsForDeletion(catalog.Threads.Select(thread => thread.Summary.Id).ToArray());
            ArchiveDeletionStorage storage = await ReadArchiveDeletionStorageAsync(catalog, token).ConfigureAwait(false);
            ArchiveFilesPlan files = await ArchiveDeletionFiles.PrepareAsync(
                catalog.Threads.SelectMany(thread => thread.MediaDirectories), ProfileDirectory, token, storage)
                .ConfigureAwait(false);
            return new ArchivePermanentDeletionPlan(catalog, files, ratingCount, colorLabelCount);
        }
        finally { _commands.Release(); }
    }

    internal Task<ArchivePermanentDeletionResult> DeleteArchivePermanentlyAsync(
        ArchivePermanentDeletionPlan plan, CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(DeleteArchivePermanentlyAsync), "profile", admission => DeleteArchivePermanentlyAdmittedCoreAsync(plan, admission, token));

    private async Task<ArchivePermanentDeletionResult> DeleteArchivePermanentlyAdmittedCoreAsync(
        ArchivePermanentDeletionPlan plan, ProfileAdmissionToken admission, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureReady();
            string[] selectedDirectories = plan.Catalog.Threads.SelectMany(thread => thread.MediaDirectories).ToArray();
            IDisposable directoryUse;
            try { directoryUse = LegacyTrashStore.ReserveDirectories(_profileLease, selectedDirectories, retainPurgedNames: true); }
            catch (LegacyTrashDirectoryReservedException error)
            {
                return new ArchivePermanentDeletionResult([], [error.IsLegacyReservation
                    ? Texts.T("archive.delete.recycleReservation") : error.Message], null);
            }
            using var protectedSelection = directoryUse;
            ReadMediaAnnotationsForDeletion(plan.Catalog.Threads.Select(thread => thread.Summary.Id).ToArray());
            List<string> errors = new();
            IReadOnlyList<ResourceId>? ratingCleanupThreads = null;
            IReadOnlyList<ResourceId>? tagCleanupThreads = null;
            IReadOnlyList<ResourceId>? galleryMetadataCleanupThreads = null;
            List<ResourceId> deleted = new();
            HashSet<string> evictedPosters = new(StringComparer.Ordinal);
            ArchiveFilesResult? files = null;
            bool wasPaused = _registry.IsPaused;
            if (!wasPaused) await _registry.SetPausedAdmittedAsync(true, admission).ConfigureAwait(false);
            try
            {
                await _registry.DrainBackgroundTasksAsync(token).ConfigureAwait(false);
                // A preview can be left open while capture changes its paths or ownership.
                ArchiveDeletionPlan fresh = await _content.Catalog.PrepareDeletionAsync(
                    plan.Catalog.Threads.Select(thread => thread.Summary.Id).ToArray(), token).ConfigureAwait(false);
                if (!SameCatalogPlan(plan.Catalog, fresh))
                    return new ArchivePermanentDeletionResult(Array.Empty<ResourceId>(),
                        new[] { "The archive changed after confirmation. Review the deletion again." }, null);

                ArchiveDeletionStorage storage = await ReadArchiveDeletionStorageAsync(fresh, token).ConfigureAwait(false);
                var plannedFiles = plan.Files.Directories.ToDictionary(directory => DeletionPath(directory.Directory), DeletionPathComparer);
                void VerifyLocations(ArchiveDeletedThread thread)
                {
                    foreach (string directory in thread.MediaDirectories)
                    {
                        if (!plannedFiles.TryGetValue(DeletionPath(directory), out ArchiveDirectoryPlan? directoryPlan))
                            throw new InvalidDataException("A media directory was not in the confirmed plan.");
                        ArchiveDeletionFiles.VerifyLocation(directoryPlan, ProfileDirectory, storage);
                    }
                }

                HashSet<string> shared = fresh.SharedMediaDirectories.Select(DeletionPath).ToHashSet(DeletionPathComparer);
                ArchiveDeletedThread[] eligible = fresh.Threads.Where(thread =>
                    !thread.MediaDirectories.Any(directory => shared.Contains(DeletionPath(directory)))).ToArray();
                foreach (ArchiveDeletedThread thread in fresh.Threads.Except(eligible))
                    errors.Add($"{thread.Summary.Title}: A media directory is also owned by another archived thread.");

                List<ArchiveDeletedThread> quiesced = new();
                foreach (ArchiveDeletedThread thread in eligible)
                {
                    token.ThrowIfCancellationRequested();
                    ResourceId id = thread.Summary.Id;
                    try { VerifyLocations(thread); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                    {
                        errors.Add($"{thread.Summary.Title}: {error.Message}");
                        continue;
                    }
                    try
                    {
                        await _registry.SuppressArchivedThreadAdmittedAsync(id, thread.Summary.Url, admission, token).ConfigureAwait(false);
                        IThread[] active = _registry.GetView().Threads.Keys.Where(watch => Matches(watch, id)).ToArray();
                        foreach (IThread watch in active)
                        {
                            await _registry.RemoveThreadAdmittedAsync(watch, admission).ConfigureAwait(false);
                            lock (_projection)
                            {
                                if (_threads.Remove(watch, out WatchIdentity? identity))
                                    _threadHandles.Remove(identity.Id);
                            }
                        }
                        quiesced.Add(thread);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    { errors.Add($"{thread.Summary.Title}: Could not stop its watch: {exception.Message}"); }
                }

                HashSet<string> unquiescedDirectories = eligible.Except(quiesced)
                    .SelectMany(thread => thread.MediaDirectories).Select(DeletionPath).ToHashSet(DeletionPathComparer);
                while (true)
                {
                    ArchiveDeletedThread[] newlyBlocked = quiesced.Where(thread =>
                        thread.MediaDirectories.Any(directory => unquiescedDirectories.Contains(DeletionPath(directory)))).ToArray();
                    if (newlyBlocked.Length == 0) break;
                    foreach (ArchiveDeletedThread thread in newlyBlocked)
                    {
                        quiesced.Remove(thread);
                        unquiescedDirectories.UnionWith(thread.MediaDirectories.Select(DeletionPath));
                        errors.Add($"{thread.Summary.Title}: Its media directory is also owned by a thread whose watch could not be stopped.");
                    }
                }

                string[] eligibleDirectories = quiesced.SelectMany(thread => thread.MediaDirectories)
                    .Select(DeletionPath).Distinct(DeletionPathComparer).ToArray();
                ArchiveFilesPlan eligibleFiles = new(plan.Files.ProfileDirectory,
                    Array.AsReadOnly(plan.Files.Directories.Where(directory =>
                        eligibleDirectories.Contains(DeletionPath(directory.Directory), DeletionPathComparer)).ToArray()));
                files = await ArchiveDeletionFiles.DeleteAsync(eligibleFiles, token, storage).ConfigureAwait(false);
                AfterArchiveDeletionFilesForTests?.Invoke(admission);
                Dictionary<string, ArchiveDirectoryResult> fileResults = files.Directories.ToDictionary(
                    directory => DeletionPath(directory.Directory), DeletionPathComparer);
                const string canceledAfterCommit = "Archive deletion was canceled. Remaining catalog entries were not deleted.";
                foreach (ArchiveDeletedThread thread in quiesced)
                {
                    if (token.IsCancellationRequested)
                    {
                        if (deleted.Count == 0) token.ThrowIfCancellationRequested();
                        errors.Add(canceledAfterCommit);
                        break;
                    }
                    string[] failed = thread.MediaDirectories.Where(directory =>
                        !fileResults.TryGetValue(DeletionPath(directory), out ArchiveDirectoryResult? result) || result.Error != null)
                        .ToArray();
                    if (failed.Length > 0)
                    {
                        foreach (string directory in failed)
                            errors.Add($"{thread.Summary.Title}: {directory}: " +
                                (fileResults.TryGetValue(DeletionPath(directory), out ArchiveDirectoryResult? result)
                                    ? result.Error : "Media directory was not in the confirmed plan."));
                        continue;
                    }
                    try
                    {
                        VerifyLocations(thread);
                        IReadOnlyList<ArchiveDeletedThread> removed = await _content.Catalog.DeleteThreadsAdmittedAsync(
                            admission, new[] { thread.Summary.Id }, token).ConfigureAwait(false);
                        if (removed.Count == 1)
                        {
                            deleted.Add(thread.Summary.Id);
                            foreach (string hash in plan.Files.Directories.Where(directory =>
                                thread.MediaDirectories.Any(path => DeletionPathComparer.Equals(DeletionPath(path), DeletionPath(directory.Directory))))
                                .SelectMany(directory => directory.AssetSha256).Distinct(StringComparer.Ordinal))
                            {
                                if (!evictedPosters.Add(hash)) continue;
                                try { EvictVideoPoster(hash); }
                                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                    or InvalidDataException)
                                { errors.Add($"{thread.Summary.Title}: Could not remove cached video poster: {exception.Message}"); }
                            }
                        }
                        else errors.Add($"{thread.Summary.Title}: The catalog record changed before removal.");
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested && deleted.Count > 0)
                    {
                        errors.Add(canceledAfterCommit);
                        break;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    { errors.Add($"{thread.Summary.Title}: {exception.Message}"); }
                }
                if (deleted.Count > 0)
                {
                    try { CleanupMediaRatings(deleted); }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        ratingCleanupThreads = Array.AsReadOnly(deleted.ToArray());
                        errors.Add(Texts.T("media.rating.error.cleanupAfterDelete")
                            + string.Join(", ", deleted.Select(id => id.Source + "/" + id.Board + "/" + id.Thread)) + ": " + exception.Message);
                    }
                    try
                    {
                        lock (_favoritesSync)
                        {
                            LoadFavoritesIfNeeded();
                            // These catalog deletions are already committed. Finish their
                            // metadata cleanup and return the actual result despite cancellation.
                            _favoritesStore!.RemoveThreadsAdmitted(deleted, admission, CancellationToken.None);
                            FavoriteEntry[] retained = _favoriteEntries!.Where(entry =>
                                !deleted.Contains(entry.Key.Thread)).ToArray();
                            _favoriteEntries = Array.AsReadOnly(retained);
                            _favoriteKeys = retained.Select(entry => entry.Key).ToHashSet();
                            PublishFavoriteIndex();
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    { errors.Add($"The archive was deleted, but favorites could not be updated: {exception.Message}"); }
                    try { await CleanupDeletedGalleryMetadataAsync(deleted, admission, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
                    {
                        galleryMetadataCleanupThreads = Array.AsReadOnly(deleted.ToArray());
                        errors.Add(Texts.T("archive.delete.galleryMetadataCleanupFailed", exception.Message));
                    }
                    // Own tags of a permanently deleted thread go with it, like favorites and ratings.
                    try { CleanupPrivateTags(deleted, admission); }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // Visible and retryable: the deleted threads' assignments stay until a retry succeeds.
                        tagCleanupThreads = Array.AsReadOnly(deleted.ToArray());
                        errors.Add($"The archive was deleted, but tags could not be updated: {exception.Message}");
                    }
                }
                SignalChanged();
                return new ArchivePermanentDeletionResult(Array.AsReadOnly(deleted.ToArray()),
                    Array.AsReadOnly(errors.ToArray()), files, ratingCleanupThreads, tagCleanupThreads, galleryMetadataCleanupThreads);
            }
            finally
            {
                if (!wasPaused) await _registry.SetPausedAdmittedAsync(false, admission).ConfigureAwait(false);
                SignalChanged();
            }
        }
        finally { _commands.Release(); }
    }

    internal Task<int> RetryGalleryMetadataCleanupAsync(IReadOnlyCollection<ResourceId> frozenIds, CancellationToken token = default)
    {
        ResourceId[] frozen = frozenIds.Distinct().ToArray();
        return RunInteractiveWithAdmissionAsync(nameof(RetryGalleryMetadataCleanupAsync), "profile", async admission =>
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                return await CleanupDeletedGalleryMetadataAsync(frozen, admission, token).ConfigureAwait(false);
            }
            finally { _commands.Release(); }
        });
    }

    private Task<int> CleanupDeletedGalleryMetadataAsync(
        IReadOnlyCollection<ResourceId> ids, ProfileAdmissionToken admission, CancellationToken token) =>
        _content.Catalog.ReadAsync(connection =>
        {
            // The catalog read and metadata write share the profile monitor. A reimport cannot
            // commit between the presence check and the synchronous metadata update.
            using var transaction = connection.BeginTransaction(deferred: true);
            List<ResourceId> absent = new();
            foreach (ResourceId id in ids)
            {
                token.ThrowIfCancellationRequested();
                if (ArchiveSql.ReadSummary(connection, transaction, id) == null) absent.Add(id);
            }
            transaction.Commit();
            token.ThrowIfCancellationRequested();
            // ReadAsync checks its own token after this write. A completed cleanup must
            // still report how many threads had been reimported if cancellation arrives then.
            GalleryFileMetadata.RemoveDeletedThreadsAdmitted(absent, admission);
            return ids.Count - absent.Count;
        }, CancellationToken.None);

    private async Task<ArchiveDeletionStorage> ReadArchiveDeletionStorageAsync(ArchiveDeletionPlan catalog, CancellationToken token)
    {
        var registered = await _content.Catalog.ReadDeletionDirectoryRegistrationsAsync(
            catalog.Threads.Select(thread => thread.Summary.Id).ToArray(), token).ConfigureAwait(false);
        HashSet<string> materialized = new(DeletionPathComparer);
        HashSet<string> previouslyWatched = new(DeletionPathComparer);
        Dictionary<string, HashSet<string>> volumes = new(DeletionPathComparer);
        if (_registry.StorageRelocationWorkStore is { } work)
        {
            WorkStateAccess access = WorkStateAccess.For(work);
            foreach (ArchiveDeletedThread thread in catalog.Threads)
            {
                token.ThrowIfCancellationRequested();
                string url = thread.Summary.Url;
                var directories = thread.MediaDirectories.Select(DeletionPath).ToHashSet(DeletionPathComparer);
                WorkResource? resource = access.FindResource(url);
                // Older versions pruned without retaining a storage receipt.
                // A newly confirmed root cannot stand in for that missing evidence.
                if (resource is { IsThread: true, Generation: > 1 }) previouslyWatched.UnionWith(directories);
                foreach (ArchivedMediaStorage saved in work.ReadArchivedMediaStorage(url, thread.Summary.Id, token))
                {
                    if (!directories.Contains(saved.Directory)) continue;
                    materialized.Add(saved.Directory);
                    if (saved.Volume != null) AddVolume(saved.Directory, saved.Volume);
                }
                IReadOnlyList<MediaWork> current = resource != null ? work.LoadMedia(url, resource.Generation) : [];
                // Removing a watch advances its generation. Completed receipts
                // still describe archived bytes and the original target volume.
                foreach (MediaWork media in current.Concat(work.ReadCompletedArchiveReceipts(url, token)))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.IsPathFullyQualified(media.DestinationPath)
                        || media.AttachmentReferences.Any(reference => reference.Resource != thread.Summary.Id)
                        || Path.GetDirectoryName(media.DestinationPath) is not { } parent) continue;
                    string target = DeletionPath(parent);
                    if (media.Status == MediaWorkStatus.Succeeded || media.CommittedAssetId != null)
                    {
                        if (directories.Contains(target)) materialized.Add(target);
                        if (media.LegacyPath is { } legacy && Path.IsPathFullyQualified(legacy)
                            && Path.GetDirectoryName(legacy) is { } legacyParent && directories.Contains(DeletionPath(legacyParent)))
                            materialized.Add(DeletionPath(legacyParent));
                    }
                    if (media.Status != MediaWorkStatus.Succeeded || !directories.Contains(target)
                        || media.TargetVolume is not { Length: > 0 } volume) continue;
                    AddVolume(target, volume);
                }
            }
        }
        Config settings = Volatile.Read(ref _confirmedConfig) ?? Config;
        return new(settings.CanonicalDownloadPath, settings.ConfirmedDownloadRoot, registered, materialized, volumes, previouslyWatched);

        void AddVolume(string target, string volume)
        {
            if (!volumes.TryGetValue(target, out HashSet<string>? known))
                volumes.Add(target, known = new(StringComparer.Ordinal));
            known.Add(volume);
        }
    }

    private static readonly StringComparer DeletionPathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string DeletionPath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return path; } // The file plan rejects invalid paths before touching data.
    }

    private static bool Matches(IThread watch, ResourceId id) => watch.Board.ImageBoard.Name == id.Source
        && watch.Board.BoardCode == id.Board && watch.ThreadId == id.Thread;

    private void EvictVideoPoster(string sha256)
    {
        if (sha256.Length != 64 || sha256.Any(character => !char.IsAsciiHexDigit(character) || char.IsLetter(character) && !char.IsLower(character)))
            throw new InvalidDataException("The media hash is invalid for poster cleanup.");
        string cacheParent = Path.Combine(ProfileDirectory, "cache");
        string cacheDirectory = Path.Combine(cacheParent, "video-posters-v1");
        foreach (string directory in new[] { ProfileDirectory, cacheParent, cacheDirectory })
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The video poster cache path is a symbolic link or reparse point.");
        if (!Directory.Exists(cacheDirectory)) return;
        string poster = Path.Combine(cacheDirectory, sha256 + ".png");
        if (!File.Exists(poster)) return;
        if ((File.GetAttributes(poster) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The video poster cache entry is a symbolic link or reparse point.");
        File.Delete(poster);
    }

    private static bool SameCatalogPlan(ArchiveDeletionPlan previous, ArchiveDeletionPlan current)
    {
        if (!previous.SharedMediaDirectories.Order(StringComparer.Ordinal).SequenceEqual(
            current.SharedMediaDirectories.Order(StringComparer.Ordinal))) return false;
        if (previous.Threads.Count != current.Threads.Count) return false;
        Dictionary<ResourceId, ArchiveDeletedThread> byId = current.Threads.ToDictionary(item => item.Summary.Id);
        return previous.Threads.All(item => byId.TryGetValue(item.Summary.Id, out ArchiveDeletedThread? fresh)
            && item.Summary == fresh.Summary
            && item.MediaDirectories.Order(StringComparer.Ordinal).SequenceEqual(
                fresh.MediaDirectories.Order(StringComparer.Ordinal)));
    }
}
