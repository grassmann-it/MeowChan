using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed record FavoriteResolutionSnapshot(IReadOnlyList<FavoriteExportAsset> Available,
    IReadOnlyList<FavoriteEntry> Missing);

internal sealed partial class DesktopSessionHost
{
    private readonly object _favoritesSync = new();
    private FavoriteStore? _favoritesStore;
    private IReadOnlyList<FavoriteEntry>? _favoriteEntries;
    private HashSet<FavoriteAssetKey>? _favoriteKeys;

    private Exception? _favoriteReadError;
    private int _favoritesUnreadableNoticed;
    // Originals the favorites resolution fully hashed in this session and found unchanged (identity incl. change time; never on Windows, see
    // MediaAssetReader.OpenSessionVerifiedReadAsync): the overview resolves the whole scope on every open, scope change and remove, and
    // View and Export verify the file again themselves, so this only spares the "is it still there and intact" classification.
    private readonly VerifiedFileMemo _favoriteVerifiedFiles = new();
    private sealed record PassiveFavoriteIndex(IReadOnlyList<FavoriteEntry> Entries, FrozenSet<FavoriteAssetKey> Keys);
    private PassiveFavoriteIndex? _passiveFavorites;
    private void PublishFavoriteIndex()
    {
        IReadOnlyList<FavoriteEntry> entries = _favoriteEntries!;
        Volatile.Write(ref _passiveFavorites, new(entries, entries.Select(entry => entry.Key).ToFrozenSet()));
    }

    private readonly ConditionalWeakTable<BooruCatalogSnapshot, BooruPresentationView> _booruPresentationViews = new();

    private sealed class BooruPresentationView
    {
        internal BooruContentProfileSnapshot? Profile;
        internal BooruCatalogSnapshot? Catalog;
    }

    private int _booruCatalogReads;
    private long _favoritesArchiveReaderOpens;

    /// <summary>Number of catalog reads so far; lets tests prove that one resolution reads the document once.</summary>
    internal int BooruCatalogReads => Volatile.Read(ref _booruCatalogReads);

    /// <summary>Number of archive reader opens during favorite resolution (tests).</summary>
    internal long FavoritesArchiveReaderOpensForTests => Interlocked.Read(ref _favoritesArchiveReaderOpens);

    /// <summary>
    /// The local Booru catalog for read-only views (media page, gallery, favorites). Null when it cannot be read; an
    /// unreadable or newer catalog is never turned into "no posts". Nothing here reaches a provider.
    /// </summary>
    internal BooruCatalogSnapshot? ReadBooruCatalog()
    {
        Interlocked.Increment(ref _booruCatalogReads);
        if (_disposed || _registry.BooruCatalog is not { } store) return null;
        try
        {
            BooruCatalogSnapshot catalog = store.Read();
            BooruContentProfileSnapshot profile = ReadLocalMediaContentProfile();
            BooruPresentationView view = _booruPresentationViews.GetValue(catalog, static _ => new BooruPresentationView());
            lock (view)
            {
                if (view.Catalog is { } cached && MediaContentBoundary.SameRules(view.Profile, profile)) return cached;
                view.Profile = profile;
                return view.Catalog = catalog with { PresentationFilter = profile.Filter };
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        { return null; }
    }

    /// <summary>Hands the configured Danbooru catalog write limit (Settings, validated by <see cref="Config.Validate"/>) to the store.</summary>
    private void ApplyBooruCatalogLimit()
    {
        if (_registry.BooruCatalog is { } store) store.DocumentLimitBytes = (long)Config.BooruCatalogLimitMiB * 1024 * 1024;
    }

    /// <summary>
    /// Hands the configured limits of the private lists (favorites, ratings, bookmarks, saved searches, reader groups) to the
    /// profile and the independent count and byte limits to the video/tile preview caches.
    /// </summary>
    private void ApplyStoreLimits()
    {
        _downloadQueue.SetWriterManifestCacheMiB(Config.WriterManifestCacheMiB);
        _downloadQueue.SetVerificationHistoryLimit(Config.MediaVerificationHistoryLimit);
        ManualImportMedia.SetWriterManifestCacheMiB(Config.WriterManifestCacheMiB);
        ProfileStoreLimits limits = _profileLease.StoreLimits;
        limits.FavoriteEntries = Config.FavoriteEntryLimit;
        limits.FavoriteFileBytes = (long)Config.FavoriteFileLimitMiB * 1024 * 1024;
        limits.Bookmarks = Config.PostBookmarkLimit;
        limits.SavedSearches = Config.SavedSearchLimit;
        limits.ReaderGroups = Config.ReaderGroupLimit;
        limits.PostFilterRules = Config.PostFilterRuleLimit;
        limits.HiddenPosts = Config.HiddenPostLimit;
        limits.DeletionMarkEntries = Config.DeletionMarkLimit;
        limits.DeletionMarkFileBytes = (long)Config.DeletionMarkFileLimitMiB * 1024 * 1024;
        limits.TagQueueEntries = Config.TagQueueLimit;
        limits.TagQueueFileBytes = (long)Config.TagQueueFileLimitMiB * 1024 * 1024;
        limits.TagQueueHistory = Config.TagQueueHistory;
        limits.TagQueueGroups = Config.TagQueueGroupLimit;
        limits.TagQueueGroupNameCharacters = Config.TagQueueGroupNameLimit;
        VideoPosterCache.Configure((long)Config.PosterCacheLimitMiB * 1024 * 1024, Config.PosterCacheFileLimit);
        global::MeowChan.Config.MediaDecoderOptions.Configure(Config.GetMediaDecoderOptions());
        MediaTileThumbnails.Configure(Config.ThumbnailCacheTiles, Config.ThumbnailCacheMiB);
        Controls.InspectorVideoPosters.Configure(Config.InspectorPosterCacheMiB);
        Controls.MediaBadgeLimits.Configure(Config); // MB1: the thumbnail sizes at which the badges collapse or hide, and the corner capacity
        GalleryImageCache.Configure(Config.GalleryImageCacheMiB, Config.GalleryPreloadAhead, Config.GalleryPreloadBehind);
        Effects.ViewerBlurredBackdropCache.Configure(Config.ViewerBackdropCacheEntries);
        Controls.PageHeader.Configure(Config.PageHeaderTitleMinWidth); // UIX-11: the title room beside the page actions
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiB); // P-042: 0 turns the persisted image tiles off
        SkiaMemoryPolicy.Apply(Config.SkiaResourceCacheMiB, Config.SkiaFontCacheMiB);
        PixelBufferRelease.Shared.Configure(Config.PixelBufferReleaseSeconds, Config.DownloadTrimAfterJobs);
        EnsureDownloadWaveMemory().Configure(Config.DownloadWaveTrimThresholdMiB, Config.DownloadWaveTrimDelaySeconds, Config.DownloadTrimAfterJobs);
    }

    /// <summary>The write limits the profile's private lists currently enforce (tests, diagnostics).</summary>
    internal ProfileStoreLimits StoreLimits => _profileLease.StoreLimits;

    /// <summary>
    /// The favorite, thread favorite and rating lists that are 75 percent or more full against the limits in force (entries
    /// from the loaded lists, sizes from the files). A list that is not loaded yet or cannot be read is left out, never an
    /// error. Reads files: call it off the UI thread.
    /// </summary>
    internal IReadOnlyList<StoreLimitUsage.Item> ReadStoreLimitUsage()
    {
        if (_disposed) return Array.Empty<StoreLimitUsage.Item>();
        List<(StoreLimitUsage.StoreList? List, long Value)> counts = new(3), sizes = new(3);
        try { counts.Add((StoreLimitUsage.StoreList.Favorites, GetFavorites().Count)); } catch (Exception error) when (error is InvalidDataException or ObjectDisposedException) { }
        try { if (GetPublishedThreadFavoriteSnapshot().Snapshot is { } threads) counts.Add((StoreLimitUsage.StoreList.ThreadFavorites, threads.Threads.Count)); } catch (ObjectDisposedException) { }
        try { counts.Add((StoreLimitUsage.StoreList.Ratings, GetMediaRatings().Count)); } catch (Exception error) when (error is InvalidDataException or ObjectDisposedException) { }
        foreach ((StoreLimitUsage.StoreList list, string file) in new[] { (StoreLimitUsage.StoreList.Favorites, "media-favorites.json"),
            (StoreLimitUsage.StoreList.ThreadFavorites, "thread-favorites.json"), (StoreLimitUsage.StoreList.Ratings, "media-ratings.json") })
            sizes.Add((list, ProfileStoreLimits.FileLength(Path.Combine(ProfileDirectory, file))));
        ProfileStoreLimits limits = _profileLease.StoreLimits;
        return StoreLimitUsage.Evaluate(counts, limits.FavoriteEntries, sizes, limits.FavoriteFileBytes);
    }

    /// <summary>The reader group limit in force (the create command is disabled at it).</summary>
    internal int ReaderGroupLimit => _profileLease.StoreLimits.ReaderGroups;

    /// <summary>The write limit the profile's Danbooru catalog currently enforces (diagnostics, tests).</summary>
    internal long? BooruCatalogLimitBytes => _registry.BooruCatalog?.DocumentLimitBytes;

    /// <summary>Passive immutable index. Loading and writes belong to the background owner.</summary>
    internal IReadOnlyList<FavoriteEntry> GetFavorites()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IReadOnlyList<FavoriteEntry>? entries = Volatile.Read(ref _passiveFavorites)?.Entries;
        return entries ?? throw new InvalidDataException("Favorites are unavailable: " + _favoriteReadError?.Message, _favoriteReadError);
    }

    /// <summary>
    /// True when the favorites index could not be read at startup (damaged, a link, too large, unreadable). The stars then show the
    /// "unavailable" state instead of an unmarked one; the file is never rewritten or repaired from here.
    /// </summary>
    internal bool FavoritesUnreadable => Volatile.Read(ref _passiveFavorites) == null && Volatile.Read(ref _favoriteReadError) != null;

    /// <summary>
    /// The sentence for the one notice of an unreadable favorites index, handed out exactly once per session (null when the index is
    /// readable or the notice was already taken): the shell shows it once, never once per star or tile.
    /// </summary>
    internal string? TakeFavoritesUnreadableNotice()
    {
        if (!FavoritesUnreadable || Interlocked.Exchange(ref _favoritesUnreadableNoticed, 1) != 0) return null;
        return Texts.T("favorites.unreadable.notice", Volatile.Read(ref _favoriteReadError)?.Message ?? string.Empty);
    }

    /// <summary>
    /// Whether a medium is a favorite in the passive index. An index that is still loading or could not be read has no marks to report, so
    /// this is false then and never throws for it (<see cref="FavoritesUnreadable"/> tells the unreadable case apart); only a disposed
    /// session throws. <see cref="GetFavorites"/> keeps throwing for every consumer that must refuse instead (destructive commands, the overview).
    /// </summary>
    internal bool IsFavorite(GalleryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        ObjectDisposedException.ThrowIf(_disposed, this);
        PassiveFavoriteIndex? index = Volatile.Read(ref _passiveFavorites);
        return index != null && index.Keys.Contains(key);
    }

    /// <summary>Number of originals the favorites resolution remembers as verified (tests).</summary>
    internal int FavoriteVerifiedFileCount => _favoriteVerifiedFiles.Count;

    internal Task<bool> SetFavoriteAsync(GalleryEntry entry, bool favorite,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return SetFavoriteAsync(FavoriteStore.From(entry.Key.Thread, entry.Asset), favorite, token);
    }

    // Removing a missing original must not require resolving or touching its file.
    internal Task<bool> SetFavoriteAsync(FavoriteEntry candidate, bool favorite,
        CancellationToken token = default)
        => RunInteractiveWithAdmissionAsync(nameof(SetFavoriteAsync), candidate.Key.ToString(), admission => SetFavoriteAdmittedCoreAsync(candidate, favorite, admission, token));

    private async Task<bool> SetFavoriteAdmittedCoreAsync(FavoriteEntry candidate, bool favorite,
        ProfileAdmissionToken admission, CancellationToken token = default, FavoriteWriteSequence? sequence = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        await _commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (sequence == null) EnsureReady();
            else EnsureFavoriteSequenceWriteAllowed(sequence, candidate);
            bool changed;
            lock (_favoritesSync)
            {
                LoadFavoritesIfNeeded();
                // A star or menu write must not admit a medium the current content boundary withholds.
                changed = BooruMediaIdentity.IsBooruThread(candidate.Key.Thread)
                    ? _profileLease.RunExclusive(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!AllowsLocalMediaThread(candidate.Key.Thread))
                            throw new InvalidOperationException("The medium is outside the current content boundary.");
                        return _favoritesStore!.SetFavoriteAdmitted(candidate, favorite, admission, token);
                    })
                    : _favoritesStore!.SetFavoriteAdmitted(candidate, favorite, admission, token);
                if (changed)
                {
                    FavoriteEntry[] next = favorite
                        ? _favoriteEntries!.Append(candidate).ToArray()
                        : _favoriteEntries!.Where(item => item.Key != candidate.Key).ToArray();
                    _favoriteEntries = Array.AsReadOnly(next);
                    if (favorite) _favoriteKeys!.Add(candidate.Key);
                    else _favoriteKeys!.Remove(candidate.Key);
                    PublishFavoriteIndex();
                }
            }
            if (changed) SignalChanged();
            return changed;
        }
        finally { _commands.Release(); }
    }

    /// <summary>
    /// Freezes the requested favorite identities, then resolves them through recorded local
    /// media directories and the current download layout. Only matching originals are verified;
    /// missing and corrupt files remain favorites but are reported unavailable. No provider or
    /// download operation is invoked.
    /// </summary>
    internal Task<FavoriteResolutionSnapshot> ResolveFavoriteAssetsAsync(
        IReadOnlyList<FavoriteEntry>? scope = null, CancellationToken token = default)
    {
        FavoriteEntry[]? frozen = scope?.ToArray();
        return RunInteractiveAsync(nameof(ResolveFavoriteAssetsAsync), "profile", () => ResolveFavoriteAssetsAdmittedCoreAsync(frozen, token), captureAfter: false);
    }

    private async Task<FavoriteResolutionSnapshot> ResolveFavoriteAssetsAdmittedCoreAsync(
        IReadOnlyList<FavoriteEntry>? scope = null, CancellationToken token = default)
    {
        FavoriteEntry[] frozen = (scope ?? GetFavorites()).DistinctBy(entry => entry.Key).ToArray();
        if (frozen.Length == 0)
            return new FavoriteResolutionSnapshot(Array.Empty<FavoriteExportAsset>(), Array.Empty<FavoriteEntry>());

        using var reads = _downloadQueue.MeasureVerificationReads();
        Dictionary<FavoriteAssetKey, FavoriteExportAsset> found = new();
        // The catalog is one JSON document that is parsed and validated whole on every read: read it once for all provider
        // posts of this resolution (and not at all when no favorite is a provider post), never once per favorite group.
        BooruCatalogSnapshot? booruCatalog = null;
        bool booruCatalogRead = false;
        Import.ManualImportCatalogSnapshot? manualImportCatalog = null;
        bool manualImportCatalogRead = false;
        List<IGrouping<ResourceId, FavoriteEntry>> archiveGroups = new();

        foreach (IGrouping<ResourceId, FavoriteEntry> group in frozen.GroupBy(entry => entry.Key.Thread))
        {
            token.ThrowIfCancellationRequested();
            // Resolve each group by source first: provider posts, manual imports and folder sources are never archived threads.
            if (BooruMediaIdentity.TryGetPostKey(group.Key, out var booruPost))
            {
                if (!booruCatalogRead) { booruCatalog = ReadBooruCatalog(); booruCatalogRead = true; }
                // Never fall through to the archive/folder or legacy thread layout for a provider post: a refused or
                // unlinked post has no verified original, and the old danbooru/posts path is not its current geometry.
                if (booruCatalog?.VisiblePost(booruPost) is not { } booruRecord
                    || BooruMediaProjection.DirectoryOf(booruRecord) is not { } booruDirectory)
                    continue;
                await ResolveFavoriteGroupAsync(group, new[] { booruDirectory }, found, token).ConfigureAwait(false);
            }
            else if (Import.ManualImportIdentity.TryGetBatchId(group.Key, out Guid importBatchId))
            {
                // A manually imported or yt-dlp file is no archived thread: its batch folder is tracked in local-imports.json
                // (and updated there across storage relocations), never under the chan source/board/thread layout.
                if (!manualImportCatalogRead) { manualImportCatalog = ReadManualImportCatalog(); manualImportCatalogRead = true; }
                if (manualImportCatalog?.Find(importBatchId) is not { Directory: { Length: > 0 } importDirectory })
                    continue;
                await ResolveFavoriteGroupAsync(group, new[] { importDirectory }, found, token).ConfigureAwait(false);
            }
            else if (FolderSources.FolderSourceIdentity.TryGetRootId(group.Key, out Guid folderRoot))
            {
                // A folder source file has no folder of its own: each favorite names its virtual item folder.
                List<string> directories = new();
                foreach (FavoriteEntry folderFavorite in group)
                    if (FolderSources.FolderSourceIdentity.TryParseId(folderFavorite.Key.MediaIdentifier, out Guid folderItem))
                        directories.Add(FolderSources.FolderSourceIdentity.VirtualDirectory(_profileLease.ProfileDirectory, folderRoot, folderItem));
                await ResolveFavoriteGroupAsync(group, directories, found, token).ConfigureAwait(false);
            }
            else
            {
                archiveGroups.Add(group);
            }
        }

        if (archiveGroups.Count > 0)
        {
            ArchiveReader? reader = null;
            try
            {
                Interlocked.Increment(ref _favoritesArchiveReaderOpens);
                try { reader = await OpenArchiveReaderAsync(token).ConfigureAwait(false); }
                catch (FileNotFoundException) { /* A profile may retain favorites without an archive catalog. */ }

                int blockSize = ArchiveDirectoryBatchLimits.BlockThreads;
                for (int start = 0; start < archiveGroups.Count; start += blockSize)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Math.Min(blockSize, archiveGroups.Count - start);
                    IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>? batchDirectories = null;
                    if (reader != null)
                    {
                        ResourceId[] blockThreads = new ResourceId[count];
                        for (int offset = 0; offset < count; offset++)
                            blockThreads[offset] = archiveGroups[start + offset].Key;
                        batchDirectories = await TryReadMediaDirectoriesBatchAsync(reader, blockThreads, token)
                            .ConfigureAwait(false);
                    }
                    for (int offset = 0; offset < count; offset++)
                    {
                        token.ThrowIfCancellationRequested();
                        IGrouping<ResourceId, FavoriteEntry> group = archiveGroups[start + offset];
                        List<string> directories = new();
                        if (reader != null)
                        {
                            if (batchDirectories != null && batchDirectories.TryGetValue(group.Key, out IReadOnlyList<string>? archived))
                            {
                                directories.AddRange(archived);
                            }
                            else
                            {
                                try
                                {
                                    directories.AddRange(await ReadMediaDirectoriesSingleAsync(reader, group.Key, token)
                                        .ConfigureAwait(false));
                                }
                                catch (Exception ex) when (!token.IsCancellationRequested
                                    && ex is IOException or InvalidDataException or UnauthorizedAccessException
                                        or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
                                { /* A per-thread catalog failure still checks the conventional thread directory below. */ }
                            }
                        }
                        try
                        {
                            directories.Add(StorageLayout.GetThreadDirectory(Config.DownloadPath,
                                group.Key.Source, group.Key.Board, group.Key.Thread!));
                        }
                        catch (ArgumentException) { /* Older provider identities may not use storage-safe segments. */ }
                        await ResolveFavoriteGroupAsync(group, directories, found, token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                if (reader != null) await reader.DisposeAsync().ConfigureAwait(false);
            }
        }
        return new FavoriteResolutionSnapshot(
            Array.AsReadOnly(frozen.Where(entry => found.ContainsKey(entry.Key)).Select(entry => found[entry.Key]).ToArray()),
            Array.AsReadOnly(frozen.Where(entry => !found.ContainsKey(entry.Key)).ToArray()));
    }

    private async Task ResolveFavoriteGroupAsync(IGrouping<ResourceId, FavoriteEntry> group,
        IReadOnlyList<string> directories, Dictionary<FavoriteAssetKey, FavoriteExportAsset> found, CancellationToken token)
    {
        if (directories.Count == 0) return;
        Dictionary<FavoriteAssetKey, FavoriteEntry> wanted = new();
        int remaining = 0;
        foreach (FavoriteEntry entry in group)
            if (!found.ContainsKey(entry.Key) && wanted.TryAdd(entry.Key, entry)) remaining++;
        if (remaining == 0) return;

        foreach (string directory in directories.Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            if (remaining == 0) break;
            token.ThrowIfCancellationRequested();
            MediaAssetSnapshot manifest;
            try { manifest = await MediaAssetReader.OpenAsync(directory, ProfileDirectory, token, throttle: true).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { continue; }
            if (manifest.Status != MediaManifestStatus.Available) continue;
            for (int offset = 0; offset < manifest.Count && remaining > 0; offset += 500)
            {
                token.ThrowIfCancellationRequested();
                foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
                {
                    if (asset.Variant != "original") continue;
                    FavoriteAssetKey key = FavoriteAssetKey.From(group.Key, asset);
                    if (!wanted.TryGetValue(key, out FavoriteEntry? stored) || found.ContainsKey(key)) continue;
                    if (asset.Length != stored.Length) continue;
                    try
                    {
                        await using Stream verified = await manifest.OpenSessionVerifiedReadAsync(asset.AssetId, _favoriteVerifiedFiles, token)
                            .ConfigureAwait(false);
                        found.Add(key, FavoriteExportAsset.From(group.Key, manifest, asset));
                        if (--remaining == 0) break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    { /* A later recorded directory may still have the same original. */ }
                }
            }
        }
    }

    // Called only while holding _favoritesSync. The profile lease is the sole writer for this
    // session, so a loaded identity set remains valid until SetFavoriteAsync publishes a change.
    private void LoadFavoritesIfNeeded()
    {
        if (_favoriteEntries != null) return;
        FavoriteStore store = new(_profileLease.ProfileDirectory, _profileLease);
        FavoriteEntry[] entries = store.List().ToArray();
        _favoritesStore = store;
        _favoriteEntries = Array.AsReadOnly(entries);
        _favoriteKeys = entries.Select(item => item.Key).ToHashSet();
        PublishFavoriteIndex();
    }
}
