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

    internal Task<(HashSet<string> HiddenDirectories, bool HiddenSelectedPost)?> ReadStorageBooruVisibilityAsync(
        IReadOnlyList<StorageRelocationBooruDirectory>? directories, IReadOnlyList<BooruPostKey> selected, CancellationToken token) =>
        Task.Run<(HashSet<string>, bool)?>(() =>
        {
            if (directories == null) return null;
            try
            {
                return _profileLease.RunExclusive<(HashSet<string>, bool)?>(() =>
                {
                    if (ReadBooruCatalog() is not { } catalog) return null;
                    MediaContentBoundary boundary = new(MediaContentBoundary.RatingFilter(ReadLocalMediaContentProfile()), () => catalog);
                    Dictionary<BooruPostKey, bool> allowed = new();
                    HashSet<string> hidden = new(StringComparer.OrdinalIgnoreCase);
                    foreach (StorageRelocationBooruDirectory entry in directories)
                        if (!Allows(entry.Post)) hidden.Add(entry.Directory);
                    foreach (BooruPostRecord post in catalog.Posts)
                    {
                        token.ThrowIfCancellationRequested();
                        if (post.LocalPath is { } path && !Allows(post.Identity))
                            hidden.Add(StorageRelocationInventory.MediaDirectory(path));
                        if (post.HasPendingOriginal && post.OriginalOutputRoot != null && !Allows(post.Identity))
                            hidden.Add(StorageRelocationInventory.BoundBooruDirectory(post));
                    }
                    return (hidden, selected.Any(post => !Allows(post)));

                    bool Allows(BooruPostKey post)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!allowed.TryGetValue(post, out bool visible))
                            allowed[post] = visible = catalog.TryGetPost(post) != null && boundary.ReasonFor(post) == BooruContentReason.Allowed;
                        return visible;
                    }
                });
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
            {
                return null;
            }
        }, token);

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
