using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.FolderSources;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

// The Booru catalog is one JSON document that every read parses and validates whole. Resolving favorites must therefore
// read it once for all favorite provider posts, not once per favorite (each provider post is its own favorite group).
public sealed class BooruFavoritesCatalogReadTests
{
    private static readonly DateTimeOffset Observed = DateTimeOffset.Parse("2026-11-12T12:00:00Z");

    private static async Task SeedPostsAsync(string profile, params string[] postIds)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        BooruCatalogStore store = new(profile, lease);
        foreach (string id in postIds)
        {
            byte[] bytes = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, (byte)int.Parse(id) };
            string directory = Path.Combine(profile, "danbooru", id);
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, id + ".png"), bytes);
            await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
            {
                Version = 1,
                Entries = new Dictionary<string, object>
                {
                    [id + ".png"] = new
                    {
                        MediaIdentifier = BooruMediaIdentity.MediaIdentifier(id), Variant = "original",
                        SourceUrl = "https://cdn.donmai.us/original/" + id + ".png", FileName = id + ".png", OriginalFileName = id + ".png",
                        Length = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                        Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                    }
                }
            }));
            string assetId = (await MediaAssetReader.OpenAsync(directory)).GetPage().Single().AssetId;
            store.UpsertPost(new BooruPostClaim("danbooru", id, BooruPostClaimPresence.All, "https://danbooru.donmai.us/posts/" + id,
                Rating: BooruPostClaimRating.General,
                Media: [new BooruPostClaimMedia(BooruPostClaimMediaRole.Original, "https://cdn.donmai.us/original/" + id + ".png", ".png", bytes.Length, 64, 64)]), Observed);
            store.LinkLocalAsset("danbooru", id, assetId, Path.Combine(directory, id + ".png"));
        }
    }

    private static void WriteContentChoice(string profile) => File.WriteAllText(
        Path.Combine(profile, BooruContentProfileStore.FileName),
        """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"explicit","globalBlacklist":"","sourceBlacklists":[]}}""");

    [Fact]
    public async Task ResolvingFavoritesReadsTheBooruCatalogOnceForAllFavoriteProviderPosts()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path);
        WriteContentChoice(temp.Path);
        string[] posts = { "11", "12", "13", "14" };
        await SeedPostsAsync(temp.Path, posts);

        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        MediaLibrarySnapshot snapshot = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog);
        Assert.Equal(posts.Length, snapshot.Entries.Count);
        foreach (GalleryEntry gallery in await MediaLibraryGallery.ResolveAsync(snapshot.Entries, host.OpenArchiveReaderAsync,
            MediaAssetReader.OpenAsync, default, host.ReadBooruCatalog))
            Assert.True(await host.SetFavoriteAsync(gallery, true));
        Assert.Equal(posts.Length, host.GetFavorites().Count);

        int before = host.BooruCatalogReads;
        FavoriteResolutionSnapshot resolved = await host.ResolveFavoriteAssetsAsync();
        Assert.Equal(posts.Length, resolved.Available.Count);
        Assert.Empty(resolved.Missing);
        Assert.Equal(1, host.BooruCatalogReads - before);

        // An unreadable catalog is read once as well and never turns a favorite into a removed one.
        File.WriteAllText(Path.Combine(temp.Path, BooruCatalogStore.FileName), "{ not json");
        before = host.BooruCatalogReads;
        FavoriteResolutionSnapshot degraded = await host.ResolveFavoriteAssetsAsync();
        Assert.Equal(1, host.BooruCatalogReads - before);
        Assert.Equal(posts.Length, host.GetFavorites().Count);
        Assert.Equal(posts.Length, degraded.Available.Count + degraded.Missing.Count);
    }

    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly byte[] ValidPngPrefix = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    [Fact]
    public void ArchiveDirectoryBatchLimitsClampDefaultMinMaxAndCountSqlStatements()
    {
        Assert.Equal(ArchiveDirectoryBatchLimits.DefaultBlockThreads, ArchiveDirectoryBatchLimits.Default.BlockThreads);
        Assert.Equal(ArchiveDirectoryBatchLimits.MinimumBlockThreads, new ArchiveDirectoryBatchLimits(0).BlockThreads);
        Assert.Equal(ArchiveDirectoryBatchLimits.MinimumBlockThreads, new ArchiveDirectoryBatchLimits(-12).BlockThreads);
        Assert.Equal(ArchiveDirectoryBatchLimits.MaximumBlockThreads, new ArchiveDirectoryBatchLimits(100_000).BlockThreads);
        Assert.Equal(300, new ArchiveDirectoryBatchLimits(300).BlockThreads);

        Assert.Equal(0, ArchiveDirectoryBatchLimits.StatementCount(0));
        Assert.Equal(1, ArchiveDirectoryBatchLimits.StatementCount(1));
        Assert.Equal(1, ArchiveDirectoryBatchLimits.StatementCount(300));
        Assert.Equal(2, ArchiveDirectoryBatchLimits.StatementCount(301));
        Assert.Equal(2, ArchiveDirectoryBatchLimits.StatementCount(600));
        Assert.Equal(3, ArchiveDirectoryBatchLimits.StatementCount(800));
    }

    [Fact]
    public async Task StartupReconcileBatchesSixHundredThreadsIntoTwoDirectorySelectsAndCarriesTagAndPersonHandovers()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string downloads = Path.Combine(temp.Path, "downloads");
        string roots = Path.Combine(temp.Path, "roots");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        new Config { DownloadPath = downloads, DownloadsPaused = true, AutomaticUpdateChecks = false }.SaveConfig(profile);

        ResourceId[] threads = Enumerable.Range(0, 600)
            .Select(index => new ResourceId("4chan", "g", (1000 + index).ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        string multiRootA = Path.Combine(roots, "t1000-a");
        string multiRootB = Path.Combine(roots, "t1000-b");
        string conventional1001 = StorageLayout.GetThreadDirectory(downloads, "4chan", "g", "1001");
        string recorded1002 = Path.Combine(roots, "t1002");

        (PrivateMediaTagTarget old1000, PrivateMediaTagTarget new1000, _, _) = await WriteHandoverChainManifestAsync(
            multiRootB, threads[0], "1000", "m1000", "1000.png", PngBytes(1));
        (PrivateMediaTagTarget old1001, PrivateMediaTagTarget new1001, _, _) = await WriteHandoverChainManifestAsync(
            conventional1001, threads[1], "1001", "m1001", "1001.png", PngBytes(2));
        (PrivateMediaTagTarget old1002, PrivateMediaTagTarget new1002, _, _) = await WriteHandoverChainManifestAsync(
            recorded1002, threads[2], "1002", "m1002", "1002.png", PngBytes(3));

        await SeedArchiveThreadsAsync(profile, threads, new Dictionary<ResourceId, string[]>
        {
            [threads[0]] = new[] { multiRootA, multiRootB },
            [threads[1]] = Array.Empty<string>(),
            [threads[2]] = new[] { recorded1002 }
        });

        PrivateMediaTagTarget[] targets = new PrivateMediaTagTarget[threads.Length];
        targets[0] = old1000;
        targets[1] = old1001;
        targets[2] = old1002;
        for (int index = 3; index < threads.Length; index++)
            targets[index] = CreateSyntheticTarget(threads[index], index);

        MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
        PrivateMediaTagId tag;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            PrivateTagStore tagStore = new(profile, lease);
            tag = tagStore.Define("reconcile-600").Tag;
            tagStore.SetMediaBatch(tag, targets, true);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            new MediaPersonStore(profile, lease).SetAdmitted(person.PersonId, person,
                [new MediaTagSubject.Bound(old1002)], true, 0, admission);
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        await host.MediaTagReconcileForTests.WaitAsync(Deadline);

        Assert.Equal(600, host.MediaTagReconcileThreadsForTests);
        Assert.Equal(1, host.ArchiveDirectoryBatchCallsForTests);
        Assert.Equal(2, host.ArchiveDirectoryBatchSelectsForTests);
        Assert.Equal(0, host.ArchiveDirectorySingleCallsForTests);

        PrivateTagStoreSnapshot tagSnapshot = host.GetPrivateTagSnapshot().Snapshot!;
        Assert.Contains(tagSnapshot.MediaAssignments, item => item.TagId == tag && item.Target == new1000);
        Assert.Contains(tagSnapshot.MediaAssignments, item => item.TagId == tag && item.Target == new1001);
        Assert.Contains(tagSnapshot.MediaAssignments, item => item.TagId == tag && item.Target == new1002);

        MediaPersonSnapshot personSnapshot = Assert.IsType<MediaPersonSnapshot>(host.GetMediaPersonSnapshot());
        Assert.True(personSnapshot.Carries(person.PersonId, new MediaTagSubject.Bound(old1002)));
        Assert.True(personSnapshot.Carries(person.PersonId, new MediaTagSubject.Bound(new1002)));

        // Startup creates an empty archive catalog for this profile. With no archived roots, reconciliation uses the conventional path.
        using TempDirectory noCatalogTemp = new();
        string noCatalogProfile = Path.Combine(noCatalogTemp.Path, "profile");
        string noCatalogDownloads = Path.Combine(noCatalogTemp.Path, "downloads");
        Directory.CreateDirectory(noCatalogProfile);
        Directory.CreateDirectory(noCatalogDownloads);
        new Config { DownloadPath = noCatalogDownloads, DownloadsPaused = true, AutomaticUpdateChecks = false }.SaveConfig(noCatalogProfile);
        ResourceId offlineThread = new("4chan", "g", "777");
        string offlineDir = StorageLayout.GetThreadDirectory(noCatalogDownloads, "4chan", "g", "777");
        (PrivateMediaTagTarget oldOffline, PrivateMediaTagTarget newOffline, _, _) = await WriteHandoverChainManifestAsync(
            offlineDir, offlineThread, "777", "m777", "777.png", PngBytes(7));
        PrivateMediaTagId offlineTag;
        using (ProfileLease lease = ProfileLease.Acquire(noCatalogProfile))
        {
            PrivateTagStore tagStore = new(noCatalogProfile, lease);
            offlineTag = tagStore.Define("offline-reconcile").Tag;
            tagStore.SetMediaBatch(offlineTag, [oldOffline], true);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            new MediaPersonStore(noCatalogProfile, lease).SetAdmitted(person.PersonId, person,
                [new MediaTagSubject.Bound(oldOffline)], true, 0, admission);
        }

        await using DesktopSessionHost noCatalogHost = new(noCatalogProfile, Array.Empty<IImageBoard>());
        await noCatalogHost.StartAsync().WaitAsync(Deadline);
        await noCatalogHost.MediaTagReconcileForTests.WaitAsync(Deadline);
        Assert.Equal(1, noCatalogHost.ArchiveDirectoryBatchCallsForTests);
        Assert.Equal(1, noCatalogHost.ArchiveDirectoryBatchSelectsForTests);
        Assert.Equal(0, noCatalogHost.ArchiveDirectorySingleCallsForTests);
        Assert.Contains(noCatalogHost.GetPrivateTagSnapshot().Snapshot!.MediaAssignments,
            item => item.TagId == offlineTag && item.Target == newOffline);
        Assert.True(noCatalogHost.GetMediaPersonSnapshot()!.Carries(person.PersonId, new MediaTagSubject.Bound(newOffline)));
    }

    [Fact]
    public async Task StartupReconcileFallsBackPerThreadWhenABatchFailsWithoutDiscardingReadableThreads()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile");
        string downloads = Path.Combine(temp.Path, "downloads");
        string roots = Path.Combine(temp.Path, "roots");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        new Config { DownloadPath = downloads, DownloadsPaused = true, AutomaticUpdateChecks = false }.SaveConfig(profile);

        ResourceId[] threads = Enumerable.Range(0, 4)
            .Select(index => new ResourceId("4chan", "g", (3000 + index).ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        PrivateMediaTagTarget[] oldTargets = new PrivateMediaTagTarget[threads.Length];
        PrivateMediaTagTarget[] newTargets = new PrivateMediaTagTarget[threads.Length];
        Dictionary<ResourceId, string[]> recorded = new();
        for (int index = 0; index < threads.Length; index++)
        {
            string dir = Path.Combine(roots, "t" + index);
            (oldTargets[index], newTargets[index], _, _) = await WriteHandoverChainManifestAsync(
                dir, threads[index], (3000 + index).ToString(CultureInfo.InvariantCulture),
                "m" + index, index + ".png", PngBytes(10 + index));
            recorded[threads[index]] = new[] { dir };
        }
        await SeedArchiveThreadsAsync(profile, threads, recorded);

        PrivateMediaTagId tag;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            PrivateTagStore tagStore = new(profile, lease);
            tag = tagStore.Define("fallback-reconcile").Tag;
            tagStore.SetMediaBatch(tag, oldTargets, true);
        }

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>())
        {
            ArchiveDirectoryBatchLimits = new ArchiveDirectoryBatchLimits(blockThreads: 3),
            ArchiveMediaDirectoriesBatchForTests = (reader, ids, token) =>
            {
                // The block containing t1 fails as a batch; the other block succeeds via batch.
                if (ids.Contains(threads[1]))
                    return Task.FromException<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>>(new IOException("injected batch failure"));
                return reader.GetMediaDirectoriesBatchAsync(ids, token);
            },
            ArchiveMediaDirectoriesSingleForTests = (reader, id, token) =>
            {
                // t1 also fails individually (existing per-thread IO error handling skips only t1).
                if (id == threads[1])
                    return Task.FromException<IReadOnlyList<string>>(new IOException("single thread unreadable"));
                return reader.GetMediaDirectoriesAsync(id, token);
            }
        };

        await host.StartAsync().WaitAsync(Deadline);
        await host.MediaTagReconcileForTests.WaitAsync(Deadline);

        Assert.Equal(2, host.ArchiveDirectoryBatchCallsForTests);
        Assert.Equal(1, host.ArchiveDirectoryBatchSelectsForTests);
        Assert.Equal(3, host.ArchiveDirectorySingleCallsForTests);

        PrivateTagStoreSnapshot snapshot = host.GetPrivateTagSnapshot().Snapshot!;
        Assert.Contains(snapshot.MediaAssignments, item => item.TagId == tag && item.Target == newTargets[0]);
        Assert.DoesNotContain(snapshot.MediaAssignments, item => item.TagId == tag && item.Target == newTargets[1]);
        Assert.Contains(snapshot.MediaAssignments, item => item.TagId == tag && item.Target == newTargets[2]);
        Assert.Contains(snapshot.MediaAssignments, item => item.TagId == tag && item.Target == newTargets[3]);
    }

    [Fact]
    public async Task ResolvingFavoritesClassifiesSourcesBatchesSixHundredArchiveThreadsAndHandlesRootsBoundaryAndFallback()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        string importSource = Path.Combine(root, "import-source");
        string folderMedia = Path.Combine(root, "folder-media");
        string archiveRoots = Path.Combine(root, "archive-roots");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        Directory.CreateDirectory(importSource);
        Directory.CreateDirectory(folderMedia);

        new Config
        {
            DownloadPath = downloads,
            DownloadsPaused = true,
            AutomaticUpdateChecks = false,
            FolderSourceBackgroundHashing = false
        }.SaveConfig(profile);

        // Ceiling = General: General Booru post resolves, Explicit Booru post is blocked.
        File.WriteAllText(Path.Combine(profile, BooruContentProfileStore.FileName),
            """{"schemaVersion":1,"revision":1,"settings":{"maximumRating":"general","globalBlacklist":"","sourceBlacklists":[]}}""");

        FavoriteEntry allowedBooru = await SeedSingleBooruPostAsync(profile, "31", BooruPostClaimRating.General, PngBytes(31));
        FavoriteEntry blockedBooru = await SeedSingleBooruPostAsync(profile, "32", BooruPostClaimRating.Explicit, PngBytes(32));
        // Even if a legacy download folder exists for the blocked Booru post, it must never bypass the content boundary.
        string legacyBlockedDir = StorageLayout.GetThreadDirectory(downloads, "danbooru", "posts", "32");
        await WriteOriginalFileManifestAsync(legacyBlockedDir, BooruMediaIdentity.MediaIdentifier("32"), "32.png", PngBytes(32));

        // 600 distinct ordinary archive threads: 2000 has 2 roots (rootA has corrupt bytes, rootB has valid bytes),
        // 2001 lives only at the conventional path, and 2002..2599 have no saved files on disk.
        ResourceId[] archiveThreads = Enumerable.Range(0, 600)
            .Select(index => new ResourceId("4chan", "g", (2000 + index).ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        string root2000A = Path.Combine(archiveRoots, "a-corrupt");
        string root2000B = Path.Combine(archiveRoots, "z-intact");
        byte[] bytes2000 = PngBytes(40);
        byte[] corrupt2000 = bytes2000.ToArray();
        corrupt2000[^1] ^= 0xff;
        await WriteOriginalFileManifestAsync(root2000A, "m2000", "2000.png", bytes2000, onDiskOverride: corrupt2000);
        MediaAssetReference asset2000 = await WriteOriginalFileManifestAsync(root2000B, "m2000", "2000.png", bytes2000);
        FavoriteEntry archive2000 = FavoriteStore.From(archiveThreads[0], asset2000);

        string conventional2001 = StorageLayout.GetThreadDirectory(downloads, "4chan", "g", "2001");
        MediaAssetReference asset2001 = await WriteOriginalFileManifestAsync(conventional2001, "m2001", "2001.png", PngBytes(41));
        FavoriteEntry archive2001 = FavoriteStore.From(archiveThreads[1], asset2001);

        await SeedArchiveThreadsAsync(profile, archiveThreads, new Dictionary<ResourceId, string[]>
        {
            [archiveThreads[0]] = new[] { root2000A, root2000B },
            [archiveThreads[1]] = Array.Empty<string>()
        });

        await File.WriteAllBytesAsync(Path.Combine(importSource, "imp.png"), PngBytes(42));
        await File.WriteAllBytesAsync(Path.Combine(folderMedia, "fld.png"), PngBytes(43));

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync().WaitAsync(Deadline);
        await host.MediaTagReconcileForTests.WaitAsync(Deadline);

        host.ManualImportFreeSpaceForTests = _ => null;
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest(new[] { importSource }),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, default);
        await host.RunManualImportAsync(plan, new ManualImportOptions("FavBatch", Array.Empty<string>()), null, default);

        await host.AddFolderSourceAsync(folderMedia, "FavFolder", includeSubfolders: true);
        await WaitUntilAsync(() => host.ListFolderSources().SingleOrDefault() is { Counts.Files: 1, Scanning: false });

        MediaLibrarySnapshot index = await MediaLibraryIndexBuilder.BuildAsync(
            _ => Task.FromException<ArchiveReader>(new FileNotFoundException()), MediaAssetReader.OpenAsync,
            readBooruCatalog: host.ReadBooruCatalog, readImportCatalog: host.ReadManualImportCatalog, readFolderSources: host.ReadFolderSources);
        MediaLibraryEntry folderEntry = index.Entries.Single(entry => entry.FolderItemId != null);
        FolderSourceHashResult hashed = await host.HashFolderItemAsync(Guid.ParseExact(folderEntry.FolderItemId!, "N"), FolderSourceHashPriority.UserAction);
        Assert.Equal(FolderSourceHashOutcome.Hashed, hashed.Outcome);
        GalleryEntry folderGallery = Assert.IsType<GalleryEntry>(await FolderSourceMediaGallery.ResolveAsync(folderEntry, MediaAssetReader.OpenAsync));
        FavoriteEntry folderFav = FavoriteStore.From(folderGallery.Key.Thread, folderGallery.Asset);

        MediaLibraryEntry importEntry = index.Entries.Single(entry => entry.ImportItemId != null);
        GalleryEntry importGallery = Assert.Single(await MediaLibraryGallery.ResolveAsync([importEntry], host.OpenArchiveReaderAsync,
            MediaAssetReader.OpenAsync, default, host.ReadBooruCatalog, host.ReadManualImportCatalog));
        FavoriteEntry importFav = FavoriteStore.From(importGallery.Key.Thread, importGallery.Asset);

        // 1. Non-archive sources only (Booru allowed + blocked, manual import, folder source): zero archive opens/queries.
        long opensBefore = host.FavoritesArchiveReaderOpensForTests;
        long batchesBefore = host.ArchiveDirectoryBatchCallsForTests;
        long singlesBefore = host.ArchiveDirectorySingleCallsForTests;
        int booruBefore = host.BooruCatalogReads;

        FavoriteResolutionSnapshot nonArchive = await host.ResolveFavoriteAssetsAsync([allowedBooru, blockedBooru, importFav, folderFav]);
        Assert.Equal(0, host.FavoritesArchiveReaderOpensForTests - opensBefore);
        Assert.Equal(0, host.ArchiveDirectoryBatchCallsForTests - batchesBefore);
        Assert.Equal(0, host.ArchiveDirectorySingleCallsForTests - singlesBefore);
        Assert.Equal(1, host.BooruCatalogReads - booruBefore);
        Assert.Equal(new[] { allowedBooru.Key, importFav.Key, folderFav.Key }, nonArchive.Available.Select(item => item.Key));
        Assert.Equal(new[] { blockedBooru.Key }, nonArchive.Missing.Select(item => item.Key));

        // 2. Mixed scope with 600 distinct ordinary archive threads: 1 archive open, 1 batch call, 2 Directory-SELECTs, 0 single calls.
        List<FavoriteEntry> mixedScope = new() { allowedBooru, blockedBooru, importFav, folderFav, archive2000, archive2001 };
        for (int indexPos = 2; indexPos < archiveThreads.Length; indexPos++)
            mixedScope.Add(new FavoriteEntry(new FavoriteAssetKey(archiveThreads[indexPos], "missing-" + indexPos, "original", new string('b', 64)), 12, "missing.png"));

        opensBefore = host.FavoritesArchiveReaderOpensForTests;
        batchesBefore = host.ArchiveDirectoryBatchCallsForTests;
        long selectsBefore = host.ArchiveDirectoryBatchSelectsForTests;
        singlesBefore = host.ArchiveDirectorySingleCallsForTests;

        FavoriteResolutionSnapshot mixed = await host.ResolveFavoriteAssetsAsync(mixedScope);
        Assert.Equal(1, host.FavoritesArchiveReaderOpensForTests - opensBefore);
        Assert.Equal(1, host.ArchiveDirectoryBatchCallsForTests - batchesBefore);
        Assert.Equal(2, host.ArchiveDirectoryBatchSelectsForTests - selectsBefore);
        Assert.Equal(0, host.ArchiveDirectorySingleCallsForTests - singlesBefore);
        Assert.Equal(new[] { allowedBooru.Key, importFav.Key, folderFav.Key, archive2000.Key, archive2001.Key },
            mixed.Available.Select(item => item.Key));
        Assert.Equal(root2000B, mixed.Available.Single(item => item.Key == archive2000.Key).Manifest.Directory);
        Assert.Contains(mixed.Missing, entry => entry.Key == blockedBooru.Key);
        Assert.Equal(1 + (archiveThreads.Length - 2), mixed.Missing.Count);

        // 3. Batch failure in Favorites falls back per thread without discarding readable multi-root or conventional entries.
        singlesBefore = host.ArchiveDirectorySingleCallsForTests;
        host.ArchiveMediaDirectoriesBatchForTests = (_, _, _) =>
            Task.FromException<IReadOnlyDictionary<ResourceId, IReadOnlyList<string>>>(new IOException("injected favorites batch failure"));
        FavoriteResolutionSnapshot fallback = await host.ResolveFavoriteAssetsAsync([archive2000, archive2001]);
        host.ArchiveMediaDirectoriesBatchForTests = null;
        Assert.Equal(2, host.ArchiveDirectorySingleCallsForTests - singlesBefore);
        Assert.Equal(new[] { archive2000.Key, archive2001.Key }, fallback.Available.Select(item => item.Key));
        Assert.Empty(fallback.Missing);

        // 4. Empty archive catalog after startup: favorites still resolve from the conventional thread directory.
        using TempDirectory missingCatalogTemp = new();
        string missingProfile = Path.Combine(missingCatalogTemp.Path, "profile");
        string missingDownloads = Path.Combine(missingCatalogTemp.Path, "downloads");
        Directory.CreateDirectory(missingProfile);
        Directory.CreateDirectory(missingDownloads);
        new Config { DownloadPath = missingDownloads, DownloadsPaused = true, AutomaticUpdateChecks = false }.SaveConfig(missingProfile);
        ResourceId offlineArchiveThread = new("4chan", "g", "888");
        string offlineArchiveDir = StorageLayout.GetThreadDirectory(missingDownloads, "4chan", "g", "888");
        MediaAssetReference offlineAsset = await WriteOriginalFileManifestAsync(offlineArchiveDir, "m888", "888.png", PngBytes(44));
        FavoriteEntry offlineFav = FavoriteStore.From(offlineArchiveThread, offlineAsset);

        await using DesktopSessionHost missingCatalogHost = new(missingProfile, Array.Empty<IImageBoard>());
        await missingCatalogHost.StartAsync().WaitAsync(Deadline);
        FavoriteResolutionSnapshot offlineResolved = await missingCatalogHost.ResolveFavoriteAssetsAsync([offlineFav]);
        Assert.Equal(1, missingCatalogHost.ArchiveDirectoryBatchCallsForTests);
        Assert.Equal(1, missingCatalogHost.ArchiveDirectoryBatchSelectsForTests);
        Assert.Equal(0, missingCatalogHost.ArchiveDirectorySingleCallsForTests);
        Assert.Equal(offlineFav.Key, Assert.Single(offlineResolved.Available).Key);
        Assert.Empty(offlineResolved.Missing);
    }

    [Fact]
    public void GalleryResolutionAndBoundPersonRevalidationPerformZeroExtraDirectoryQueriesAfterReadThread()
    {
        SyntaxNode gallerySource = CSharpSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "libmeowchan", "Gallery", "MediaLibraryView.cs")));
        MethodDeclarationSyntax resolve = gallerySource.Method(nameof(MediaLibraryGallery.ResolveAsync));
        Assert.Single(resolve.Calls(nameof(ArchiveReader.ReadThreadAsync)));
        Assert.Empty(resolve.Calls(nameof(ArchiveReader.GetMediaDirectoriesAsync)));
        Assert.Empty(resolve.Calls(nameof(ArchiveReader.GetMediaDirectoriesBatchAsync)));
        Assert.Contains(resolve.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Name.Identifier.ValueText == nameof(ArchivedThreadView.MediaDirectories));

        SyntaxNode personsSource = CSharpSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "DesktopSessionHost.MediaPersons.cs")));
        MethodDeclarationSyntax revalidate = personsSource.Method("RevalidateBoundPersonOccurrencesAsync");
        Assert.Single(revalidate.Calls(nameof(ArchiveReader.ReadThreadAsync)));
        Assert.Empty(revalidate.Calls(nameof(ArchiveReader.GetMediaDirectoriesAsync)));
        Assert.Empty(revalidate.Calls(nameof(ArchiveReader.GetMediaDirectoriesBatchAsync)));
        Assert.Contains(revalidate.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Name.Identifier.ValueText == nameof(ArchivedThreadView.MediaDirectories));
    }

    [Fact]
    public async Task ArchivedMenuResolvesBothRootsWithOneDirectoryReadAndKeepsQueueAndVersionChecks()
    {
        using TempDirectory temp = new();
        string first = Path.Combine(temp.Path, "one", "media"), second = Path.Combine(temp.Path, "two", "media");
        byte[] bytes = PngBytes(1);
        await WriteOriginalFileManifestAsync(first, "media", "a.png", bytes);
        await WriteOriginalFileManifestAsync(second, "other", "b.png", PngBytes(2));
        ResourceId id = new("4chan", "g", "100");
        const string url = "https://offline.invalid/g/thread/100";
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        await catalog.RegisterThreadAsync(new(id, url, "Test", second, true));
        CapturedPost post = new("100", 0, PostFieldPresence.All, Html: "text",
            Attachments: [new CapturedAttachment(0, "media", ExpectedSize: bytes.Length)]);
        await catalog.CapturePreservingRevisionsAsync(new(id, url, "Test", ThreadSourceState.Archived, Observed, first, [post]));
        Task<ArchiveReader> Reader(CancellationToken token) => ArchiveReader.OpenAsync(temp.Path, token);
        await using ArchiveReader reader = await Reader(default);
        var view = (await reader.ReadThreadAsync(id))!;
        MediaLibraryEntry indexed = Assert.Single(MediaLibraryIndexBuilder.EntriesOf(view,
            [await MediaAssetReader.OpenAsync(first), await MediaAssetReader.OpenAsync(second)]), item => item.PostId == "100");
        Assert.Equal(first, indexed.Directory);

        int opens = 0, selects = 0;
        List<string> manifests = new();
        var observer = ArchiveSql.ConnectionOpenedForTests;
        var prior = observer.Value;
        try
        {
            observer.Value = connection =>
            {
                Interlocked.Increment(ref opens);
                SQLitePCL.raw.sqlite3_trace(connection.Handle!, (SQLitePCL.strdelegate_trace)((_, sql) =>
                {
                    if (sql.Contains("SELECT directory FROM archive_media_directories WHERE", StringComparison.OrdinalIgnoreCase))
                        Interlocked.Increment(ref selects);
                }), null);
            };
            Assert.NotNull(await MediaMenuIdentity.ResolveAsync(indexed, Reader, (path, token) =>
            {
                manifests.Add(path);
                return MediaAssetReader.OpenAsync(path, token);
            }, () => true, default));
        }
        finally { observer.Value = prior; }
        Assert.Equal(new[] { first, second }, manifests);
        Assert.Equal(2, opens);
        Assert.Equal(1, selects);

        await catalog.CapturePreservingRevisionsAsync(new(id, url, "Test", ThreadSourceState.Archived, Observed.AddMinutes(1), first,
            [post with { Html = "changed" }]));
        Assert.Null(await ResolveAsync());
        Assert.NotNull(await ResolveAsync(fromQueue: true));

        byte[] changed = PngBytes(3);
        await WriteOriginalFileManifestAsync(second, "media", "a.png", changed);
        Assert.Null(await ResolveAsync(fromQueue: true)); // Two different legacy originals now claim the same attachment.
        await WriteOriginalFileManifestAsync(second, "other", "b.png", PngBytes(2));
        await File.WriteAllBytesAsync(Path.Combine(first, "a.png"), changed);
        // The indexed hash still matches the manifest. The original byte check rejects the changed file.
        await Assert.ThrowsAsync<InvalidDataException>(() => ResolveAsync(fromQueue: true));
        await File.WriteAllBytesAsync(Path.Combine(first, "a.png"), bytes);
        await catalog.DeleteThreadsAsync([id]);
        Assert.Null(await ResolveAsync(fromQueue: true));

        Task<GalleryEntry?> ResolveAsync(bool fromQueue = false) =>
            MediaMenuIdentity.ResolveAsync(indexed, Reader, MediaAssetReader.OpenAsync, () => true, default, fromTagQueue: fromQueue);
    }

    [Fact]
    public async Task ArchivedMenuStillResolvesAnOlderQueueEntryWithoutTheBindingRevision()
    {
        using TempDirectory temp = new();
        ResourceId id = new("4chan", "g", "100");
        string directory = Path.Combine(temp.Path, "media");
        var (_, _, _, binding) = await WriteHandoverChainManifestAsync(directory, id, "100", "m1", "a.png", PngBytes(1));
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease);
        MediaProviderMetadata provider = binding.Provider;
        CapturedAttachment attachment = new(0, provider.MediaId, provider.Variant, provider.Url, provider.OriginalFileName,
            ExpectedSize: provider.ExpectedSize) { ExpectedSha256 = provider.ExpectedSha256, AttachmentRevisionKey = binding.Reference.RevisionKey };
        await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/g/thread/100", "Test", ThreadSourceState.Archived,
            Observed, directory, [new("100", 0, PostFieldPresence.All, Attachments: [attachment])]));
        Task<ArchiveReader> Reader(CancellationToken token) => ArchiveReader.OpenAsync(temp.Path, token);
        await using ArchiveReader reader = await Reader(default);
        var view = (await reader.ReadThreadAsync(id))!;
        var indexed = Assert.Single(MediaLibraryIndexBuilder.EntriesOf(view, [await MediaAssetReader.OpenAsync(directory)]));
        Assert.Equal(binding.Reference.RevisionKey, indexed.AttachmentRevisionKey);
        MediaLibraryEntry legacy = indexed with { AttachmentRevisionKey = null };
        Assert.Null(await MediaMenuIdentity.ResolveAsync(legacy, Reader, MediaAssetReader.OpenAsync, () => true, default));
        GalleryEntry resolved = Assert.IsType<GalleryEntry>(await MediaMenuIdentity.ResolveAsync(legacy,
            Reader, MediaAssetReader.OpenAsync, () => true, default, fromTagQueue: true));
        Assert.Equal(binding.Reference.RevisionKey, resolved.AttachmentResolution?.Binding?.Reference.RevisionKey);
    }

    internal static byte[] PngBytes(int seed)
    {
        byte[] bytes = new byte[ValidPngPrefix.Length + 4];
        Array.Copy(ValidPngPrefix, bytes, ValidPngPrefix.Length);
        bytes[ValidPngPrefix.Length] = (byte)(seed & 0xff);
        bytes[ValidPngPrefix.Length + 1] = (byte)((seed >> 8) & 0xff);
        bytes[ValidPngPrefix.Length + 2] = 0x5A;
        bytes[ValidPngPrefix.Length + 3] = 0xA5;
        return bytes;
    }

    private static async Task<FavoriteEntry> SeedSingleBooruPostAsync(string profile, string postId, BooruPostClaimRating rating, byte[] bytes)
    {
        string directory = Path.Combine(profile, "danbooru", postId);
        string fileName = postId + ".png";
        MediaAssetReference asset = await WriteOriginalFileManifestAsync(directory, BooruMediaIdentity.MediaIdentifier(postId), fileName, bytes);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        BooruCatalogStore store = new(profile, lease);
        store.UpsertPost(new BooruPostClaim("danbooru", postId, BooruPostClaimPresence.All, "https://danbooru.donmai.us/posts/" + postId,
            Rating: rating,
            Media: [new BooruPostClaimMedia(BooruPostClaimMediaRole.Original, "https://cdn.donmai.us/original/" + fileName, ".png", bytes.Length, 64, 64)]), Observed);
        store.LinkLocalAsset("danbooru", postId, asset.AssetId, Path.Combine(directory, fileName));
        return FavoriteStore.From(BooruMediaIdentity.Thread(postId), asset);
    }

    internal static async Task<MediaAssetReference> WriteOriginalFileManifestAsync(string directory, string mediaId, string fileName, byte[] bytes,
        byte[]? onDiskOverride = null)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), onDiskOverride ?? bytes);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [fileName] = new
                {
                    MediaIdentifier = mediaId,
                    Variant = "original",
                    SourceUrl = "https://cdn.donmai.us/original/" + fileName,
                    FileName = fileName,
                    OriginalFileName = fileName,
                    Length = bytes.Length,
                    Sha256 = sha256,
                    Md5 = md5
                }
            }
        }));
        return (await MediaAssetReader.OpenAsync(directory)).GetPage().Single();
    }

    internal static async Task<(PrivateMediaTagTarget OldTarget, PrivateMediaTagTarget CurrentTarget, MediaAssetReference Asset, MediaAttachmentBinding CurrentBinding)>
        WriteHandoverChainManifestAsync(string directory, ResourceId resource, string postId, string mediaId, string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, fileName), bytes);
        string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        string url = "https://fixture.invalid/" + resource.Thread + "/" + fileName;
        object entry = new
        {
            MediaIdentifier = mediaId,
            Variant = "original",
            SourceUrl = url,
            FileName = fileName,
            OriginalFileName = fileName,
            Length = bytes.Length,
            Md5 = md5,
            Sha256 = sha256
        };
        string manifestPath = Path.Combine(directory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object> { [fileName] = entry }
        }));
        MediaAssetReference asset = (await MediaAssetReader.OpenAsync(directory)).GetPage().Single();

        MediaProviderMetadata oldProvider = new(mediaId, "original", url, fileName, bytes.Length, md5, sha256);
        MediaProviderMetadata currentProvider = oldProvider with { ExpectedMd5 = null };
        string oldKey = MediaRevisionKeys.CreateAttachmentKey(resource, postId, 0, oldProvider);
        string currentKey = MediaRevisionKeys.CreateAttachmentKey(resource, postId, 0, currentProvider);
        AttachmentRevisionReference oldReference = new(resource, postId, 0, oldKey);
        AttachmentRevisionReference currentReference = new(resource, postId, 0, currentKey);
        MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
        MediaAcceptanceRecord acceptance = new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch);
        MediaAttachmentBinding oldBinding = new(oldReference, MediaRevisionKeys.CreateAcquisitionKey(resource, oldProvider),
            asset.AssetId, oldProvider, actual, acceptance);
        MediaAttachmentBinding currentBinding = new(currentReference, MediaRevisionKeys.CreateAcquisitionKey(resource, currentProvider),
            asset.AssetId, currentProvider, actual, acceptance);

        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
        {
            Version = 3,
            Entries = new Dictionary<string, object> { [fileName] = entry },
            Assets = new Dictionary<string, object> { [asset.AssetId] = new { RequestedFileName = fileName, Entry = entry } },
            AttachmentBindings = new Dictionary<string, MediaAttachmentBinding>
            {
                [oldKey] = oldBinding,
                [currentKey] = currentBinding
            }
        }));

        Assert.True(PrivateMediaTagTarget.TryCreate(oldReference, mediaId, "original", TransferMediaRole.Original, sha256, out PrivateMediaTagTarget? oldTarget, out _));
        Assert.True(PrivateMediaTagTarget.TryCreate(currentReference, mediaId, "original", TransferMediaRole.Original, sha256, out PrivateMediaTagTarget? currentTarget, out _));
        return (oldTarget!, currentTarget!, asset, currentBinding);
    }

    private static PrivateMediaTagTarget CreateSyntheticTarget(ResourceId resource, int seed)
    {
        string sha256 = Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(seed))).ToLowerInvariant();
        string revisionKey = "att-v1:" + sha256;
        AttachmentRevisionReference reference = new(resource, "1", 0, revisionKey);
        Assert.True(PrivateMediaTagTarget.TryCreate(reference, "m" + seed, "original", TransferMediaRole.Original, sha256, out PrivateMediaTagTarget? target, out _));
        return target!;
    }

    private static async Task SeedArchiveThreadsAsync(string profile, IReadOnlyList<ResourceId> threads,
        IReadOnlyDictionary<ResourceId, string[]> recordedDirectories)
    {
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease)) { }

        using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite);
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand insertThread = ArchiveSql.Command(connection, transaction, """
            INSERT INTO archive_threads(source,board,thread,url,title,media_directory,source_state,capture_enabled,first_seen_at,revision)
            VALUES($source,$board,$thread,$url,$title,$media,2,0,'2026-11-05T00:00:00.0000000+00:00',1)
            """);
        insertThread.Parameters.Add("$source", SqliteType.Text);
        insertThread.Parameters.Add("$board", SqliteType.Text);
        insertThread.Parameters.Add("$thread", SqliteType.Text);
        insertThread.Parameters.Add("$url", SqliteType.Text);
        insertThread.Parameters.Add("$title", SqliteType.Text);
        insertThread.Parameters.Add("$media", SqliteType.Text);

        using SqliteCommand insertDir = ArchiveSql.Command(connection, transaction, """
            INSERT OR IGNORE INTO archive_media_directories(source,board,thread,directory)
            VALUES($source,$board,$thread,$directory)
            """);
        insertDir.Parameters.Add("$source", SqliteType.Text);
        insertDir.Parameters.Add("$board", SqliteType.Text);
        insertDir.Parameters.Add("$thread", SqliteType.Text);
        insertDir.Parameters.Add("$directory", SqliteType.Text);

        string fallbackDir = Path.Combine(profile, "absent-media");
        for (int index = 0; index < threads.Count; index++)
        {
            ResourceId id = threads[index];
            string[] dirs = recordedDirectories.TryGetValue(id, out string[]? custom) ? custom : Array.Empty<string>();
            insertThread.Parameters["$source"].Value = id.Source;
            insertThread.Parameters["$board"].Value = id.Board;
            insertThread.Parameters["$thread"].Value = id.Thread!;
            insertThread.Parameters["$url"].Value = "https://fixture.invalid/thread/" + id.Thread;
            insertThread.Parameters["$title"].Value = "Thread " + id.Thread;
            insertThread.Parameters["$media"].Value = dirs.Length > 0 ? dirs[0] : fallbackDir;
            insertThread.ExecuteNonQuery();

            foreach (string dir in dirs)
            {
                insertDir.Parameters["$source"].Value = id.Source;
                insertDir.Parameters["$board"].Value = id.Board;
                insertDir.Parameters["$thread"].Value = id.Thread!;
                insertDir.Parameters["$directory"].Value = dir;
                insertDir.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("Condition did not settle within the test deadline.");
            await Task.Delay(20);
        }
    }

    private static string RepositoryRoot([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", ".."));
}

[Collection("Avalonia global state")]
public sealed class ArchiveBatchReadPersonRevalidationTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    [Fact]
    public void BoundPersonRevalidationAcrossMultipleThreadsAndRecordedRootsUsesThreadMediaDirectoriesAndKeepsHandoverProofs() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using TempDirectory temp = new();
            string profile = Path.Combine(temp.Path, "profile");
            string downloads = Path.Combine(temp.Path, "downloads");
            string roots = Path.Combine(temp.Path, "roots");
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(downloads);
            new Config { DownloadPath = downloads, FirstRunSetupVersion = 1, DownloadsPaused = true, AutomaticUpdateChecks = false }.SaveConfig(profile);

            ResourceId threadA = new("4chan", "g", "501");
            ResourceId threadB = new("4chan", "g", "502");
            string rootA1 = Path.Combine(roots, "501-a");
            string rootA2 = Path.Combine(roots, "501-b");
            string rootB1 = Path.Combine(roots, "502-a");

            byte[] bytesA = BooruFavoritesCatalogReadTests.PngBytes(51);
            byte[] bytesB = BooruFavoritesCatalogReadTests.PngBytes(52);
            (PrivateMediaTagTarget oldA, PrivateMediaTagTarget currentA, MediaAssetReference assetA, MediaAttachmentBinding bindingA) =
                await BooruFavoritesCatalogReadTests.WriteHandoverChainManifestAsync(rootA2, threadA, "501", "m501", "501.png", bytesA);
            await BooruFavoritesCatalogReadTests.WriteOriginalFileManifestAsync(rootA1, "unrelated", "other.png", BooruFavoritesCatalogReadTests.PngBytes(53));
            (_, PrivateMediaTagTarget currentB, MediaAssetReference assetB, MediaAttachmentBinding bindingB) =
                await BooruFavoritesCatalogReadTests.WriteHandoverChainManifestAsync(rootB1, threadB, "502", "m502", "502.png", bytesB);

            using (ProfileLease lease = ProfileLease.Acquire(profile))
            {
                await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
                {
                    await catalog.CaptureAsync(new CapturedThreadSnapshot(threadA, "https://fixture.invalid/501", "Thread 501",
                        ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, rootA1,
                        [new CapturedPost("501", 0, PostFieldPresence.All, Html: "op 501", Attachments: [AttachmentOf(bindingA)])]));
                    await catalog.CaptureAsync(new CapturedThreadSnapshot(threadB, "https://fixture.invalid/502", "Thread 502",
                        ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, rootB1,
                        [new CapturedPost("502", 0, PostFieldPresence.All, Html: "op 502", Attachments: [AttachmentOf(bindingB)])]));
                }
                using SqliteConnection connection = ArchiveSql.OpenConnection(Path.Combine(profile, "archive.db"), SqliteOpenMode.ReadWrite);
                using SqliteTransaction transaction = connection.BeginTransaction();
                ArchiveSql.RegisterMediaDirectory(connection, transaction, threadA, rootA2);
                transaction.Commit();
            }

            await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
            await host.StartAsync().WaitAsync(Deadline);
            await host.MediaTagReconcileForTests.WaitAsync(Deadline);

            MediaPerson person = new(Guid.NewGuid(), "Alex", null, []);
            MediaPersonOccurrence[] occurrences =
            [
                new(new MediaTagSubject.Bound(currentA), rootA2, assetA.AssetId),
                new(new MediaTagSubject.Bound(currentB), rootB1, assetB.AssetId)
            ];
            MediaPersonSnapshot initial = Assert.IsType<MediaPersonSnapshot>(host.GetPublishedMediaPersonSnapshot());

            // Assign across two distinct threads where threadA's binding lives in its second recorded root (rootA2).
            MediaPersonCommit assigned = await host.SetMediaPersonAsync(person.PersonId, person, occurrences, true,
                initial.Revision, () => true, default);
            Assert.True(assigned.Snapshot.Carries(person.PersonId, new MediaTagSubject.Bound(currentA)));
            Assert.True(assigned.Snapshot.Carries(person.PersonId, new MediaTagSubject.Bound(currentB)));

            // Removal still gathers handover proofs from rootA2 and verifies the underlying file bytes.
            MediaPersonCommit removed = await host.SetMediaPersonAsync(person.PersonId, null, [occurrences[0]], false,
                assigned.Snapshot.Revision, () => true, default);
            Assert.False(removed.Snapshot.Carries(person.PersonId, new MediaTagSubject.Bound(currentA)));
            Assert.False(removed.Snapshot.Carries(person.PersonId, new MediaTagSubject.Bound(oldA)));
            Assert.True(removed.Snapshot.Carries(person.PersonId, new MediaTagSubject.Bound(currentB)));
            Assert.Contains(removed.Handovers, handover => handover.FromRevisionKey == oldA.Reference.RevisionKey
                && handover.To == currentA.Reference);
        });

    private static CapturedAttachment AttachmentOf(MediaAttachmentBinding binding) =>
        new(binding.Reference.Position, binding.Provider.MediaId, binding.Provider.Variant, binding.Provider.Url,
            binding.Provider.OriginalFileName, ExpectedSize: binding.Provider.ExpectedSize, ExpectedMd5: binding.Provider.ExpectedMd5)
        {
            ExpectedSha256 = binding.Provider.ExpectedSha256,
            AttachmentRevisionKey = binding.Reference.RevisionKey
        };
}
