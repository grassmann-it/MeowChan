using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private volatile StorageRelocationService? _storageRelocation;

    internal StorageRelocationService? StorageRelocation => State == DesktopSessionState.Ready
        ? _storageRelocation : null;

    private void CommitWithRelocationCheck(Config candidate, Action persist)
    {
        if (ProfileSnapshot.PathComparer.Equals(Config.CanonicalDownloadPath, candidate.CanonicalDownloadPath))
        {
            persist();
            PublishConfig(candidate);
            return;
        }

        // Even without a relocation service, an interrupted operation can still own the destination.
        if (_storageRelocation is { } service)
        {
            lock (service.DestinationGate) Commit();
        }
        else Commit();

        void Commit()
        {
            if (new StorageRelocationJournal(_profileLease).Read() is { State: not StorageRelocationState.Completed } open
                && !StorageRelocationPaths.Equal(open.Request.DestinationRoot, candidate.CanonicalDownloadPath))
                throw new InvalidOperationException(Localization.Texts.T("downloadStorage.destinationBlocked", open.Request.DestinationRoot));
            persist();
            PublishConfig(candidate);
        }
    }

    private sealed record StorageBooruVisibilityCache(
        IReadOnlyList<BooruPostRecord> Posts,
        long LocalRatingRevision,
        BooruContentProfileSnapshot Profile,
        HashSet<string> CatalogHiddenDirectories,
        Dictionary<BooruPostKey, bool> AllowedPosts);

    private StorageBooruVisibilityCache? _storageBooruVisibilityCache;
    private int _storageBooruVisibilityScans;

    internal int StorageBooruVisibilityScansForTests => Volatile.Read(ref _storageBooruVisibilityScans);

    internal Task<(HashSet<string> HiddenDirectories, bool HiddenSelectedPost)?> ReadStorageBooruVisibilityAsync(
        IReadOnlyList<StorageRelocationBooruDirectory>? directories, IReadOnlyList<BooruPostKey> selected, CancellationToken token) =>
        Task.Run<(HashSet<string>, bool)?>(() =>
        {
            if (directories == null) return null;
            try
            {
                return _profileLease.RunExclusive<(HashSet<string>, bool)?>(() =>
                {
                    if (_disposed || _registry.BooruCatalog is not { } store) return null;
                    BooruCatalogSnapshot catalog = store.Read();
                    BooruContentProfileSnapshot profile = ReadLocalMediaContentProfile();
                    long ratingRevision = store.LocalRatingRevision;
                    bool cacheable = !store.HasObservationsInProgress;

                    HashSet<string> catalogHidden;
                    Dictionary<BooruPostKey, bool> allowed;
                    if (cacheable && _storageBooruVisibilityCache is { } cached
                        && ReferenceEquals(cached.Posts, catalog.Posts)
                        && cached.LocalRatingRevision == ratingRevision
                        && MediaContentBoundary.SameRules(cached.Profile, profile))
                    {
                        catalogHidden = cached.CatalogHiddenDirectories;
                        allowed = cached.AllowedPosts;
                    }
                    else
                    {
                        Interlocked.Increment(ref _storageBooruVisibilityScans);
                        MediaContentBoundary boundary = new(profile.Filter, () => catalog);
                        allowed = new();
                        catalogHidden = new(StringComparer.OrdinalIgnoreCase);
                        foreach (BooruPostRecord post in catalog.Posts)
                        {
                            token.ThrowIfCancellationRequested();
                            bool hasPath = post.LocalPath is not null;
                            bool hasPending = post.HasPendingOriginal && post.OriginalOutputRoot != null;
                            if (!hasPath && !hasPending) continue;
                            if (!Allows(post.Identity, catalog, boundary, allowed, token))
                            {
                                if (post.LocalPath is { } path)
                                    catalogHidden.Add(StorageRelocationInventory.MediaDirectory(path));
                                if (hasPending)
                                    catalogHidden.Add(StorageRelocationInventory.BoundBooruDirectory(post));
                            }
                        }
                        _storageBooruVisibilityCache = cacheable
                            ? new(catalog.Posts, ratingRevision, profile, catalogHidden, allowed) : null;
                    }

                    MediaContentBoundary? fallbackBoundary = null;
                    HashSet<string> hidden = new(catalogHidden, StringComparer.OrdinalIgnoreCase);
                    foreach (StorageRelocationBooruDirectory entry in directories)
                        if (!AllowsCached(entry.Post)) hidden.Add(entry.Directory);
                    return (hidden, selected.Any(post => !AllowsCached(post)));

                    bool AllowsCached(BooruPostKey post)
                    {
                        token.ThrowIfCancellationRequested();
                        if (allowed.TryGetValue(post, out bool visible)) return visible;
                        fallbackBoundary ??= new(profile.Filter, () => catalog);
                        return catalog.TryGetPost(post) != null && fallbackBoundary.ReasonFor(post) == BooruContentReason.Allowed;
                    }
                });
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            {
                return null;
            }
        }, token);

    private static bool Allows(BooruPostKey post, BooruCatalogSnapshot catalog, MediaContentBoundary boundary,
        Dictionary<BooruPostKey, bool> allowed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!allowed.TryGetValue(post, out bool visible))
            allowed[post] = visible = catalog.TryGetPost(post) != null && boundary.ReasonFor(post) == BooruContentReason.Allowed;
        return visible;
    }

    private async Task PrepareStorageRelocationAsync(ProfileAdmissionToken admission, CancellationToken token)
    {
        if (_registry.StorageRelocationWorkStore is not { } work || _registry.BooruCatalog is not { } booru) return;
        _storageRelocation = new StorageRelocationService(_profileLease, _content.Catalog, work, booru, ManualImportStore,
            _downloadQueue, () => Volatile.Read(ref _confirmedConfig).DownloadPath,
            () => (long)Volatile.Read(ref _confirmedConfig).MinimumFreeSpaceGiB * 1024 * 1024 * 1024,
            persons: EnsureMediaPersonStore(), onPersonsSwitched: AdoptRelocatedMediaPersons,
            privateTags: EnsurePrivateTagStore(), tagQueue: TagQueue,
            onPrivateTagsSwitched: AdoptRelocatedPrivateTags, onTagQueueSwitched: AdoptRelocatedTagQueue,
            confirmedRoot: () => ConfirmedDownloadRoot);
        await _storageRelocation.RecoverAtStartupAsync(admission, token).ConfigureAwait(false);
    }
}
