using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveDeletionHostTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task DeletesManifestMediaAndPosterAndKeepsSuppressionAfterRestart()
    {
        using TempDirectory temp = new();
        ResourceId id = new("4chan", "g", "123");
        string media = Path.Combine(temp.Path, "downloads", "g", "123");
        string posterCache = Path.Combine(temp.Path, "cache", "video-posters-v1");
        byte[] original = [1, 2, 3, 4];
        string selectedHash = Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant();
        string unrelatedHash = new string('b', 64);
        new Config { DownloadsPaused = true, DownloadPath = Path.Combine(temp.Path, "downloads") }.SaveConfig(temp.Path);
        Directory.CreateDirectory(media);
        Directory.CreateDirectory(posterCache);
        await WriteManifestAsync(media, original);
        await File.WriteAllBytesAsync(Path.Combine(posterCache, selectedHash + ".png"), [1]);
        await File.WriteAllBytesAsync(Path.Combine(posterCache, unrelatedHash + ".png"), [2]);
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
            await catalog.RegisterThreadAsync(Registration(id, media));

        using CatalogTransport firstTransport = new();
        using HttpClient firstClient = new(firstTransport);
        await using (DesktopSessionHost first = OwnedUiDispatcher.CreateHost(() => new(temp.Path, [new ObservedCatalogProvider(firstClient)])))
        {
            await first.StartAsync().WaitAsync(Timeout);
            await first.AddAsync("https://boards.4chan.org/g/").WaitAsync(Timeout);
            await first.AddAsync("https://boards.4chan.org/g/thread/123").WaitAsync(Timeout);
            Assert.False(first.Projection.IsStale, first.Projection.CaptureError);
            Assert.Single(first.GetView().Threads);
            ArchivePermanentDeletionPlan plan = await first.PrepareArchiveDeletionAsync([id]);
            Assert.Equal(selectedHash, Assert.Single(plan.Files.Directories.SelectMany(directory => directory.AssetSha256)));
            ArchivePermanentDeletionResult result = await first.DeleteArchivePermanentlyAsync(plan).WaitAsync(Timeout);
            Assert.Equal(new[] { id }, result.DeletedThreads);
            Assert.Empty(result.Errors);
            Assert.True(first.IsPaused);
            Assert.Empty(first.GetView().Threads);
            Assert.Single(first.GetView().Boards);
        }
        Assert.False(File.Exists(Path.Combine(media, "clip.webm")));
        Assert.False(File.Exists(Path.Combine(media, ".meowchan-manifest.json")));
        Assert.False(File.Exists(Path.Combine(posterCache, selectedHash + ".png")));
        Assert.True(File.Exists(Path.Combine(posterCache, unrelatedHash + ".png")));

        using CatalogTransport restoredTransport = new();
        using HttpClient restoredClient = new(restoredTransport);
        ObservedCatalogProvider restoredProvider = new(restoredClient);
        await using DesktopSessionHost restored = OwnedUiDispatcher.CreateHost(() => new(temp.Path, [restoredProvider]));
        await restored.StartAsync().WaitAsync(Timeout);
        Assert.Empty(restored.GetView().Threads);
        await restored.SetPausedAsync(false).WaitAsync(Timeout);
        await UntilAsync(() => restoredProvider.Board.FinishedPolls > 0);
        // Check suppression against a capture after discovery settled, not the pre-poll passive view.
        DesktopSessionProjection restoredFrame = await restored.CaptureProjectionAsync().WaitAsync(Timeout);
        Assert.False(restoredFrame.IsStale, restoredFrame.CaptureError);
        Assert.Empty(restoredFrame.View.Threads);
        Assert.Equal(0, restoredTransport.ThreadRequests);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        Assert.Null(await reader.ReadThreadAsync(id));
    }

    [Fact]
    public async Task DeletePreservesSharedThreadAndPreviousPauseState()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        ResourceId shared = new("4chan", "g", "301");
        ResourceId kept = new("4chan", "g", "302");
        ResourceId exclusive = new("4chan", "g", "303");
        string sharedDirectory = Path.Combine(temp.Path, "shared");
        string ownDirectory = Path.Combine(temp.Path, "own");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(Registration(shared, sharedDirectory));
            await catalog.RegisterThreadAsync(Registration(kept, sharedDirectory));
            await catalog.RegisterThreadAsync(Registration(exclusive, ownDirectory));
            FavoriteStore favorites = new(temp.Path, lease);
            Assert.True(favorites.SetFavorite(Favorite(shared), true));
            Assert.True(favorites.SetFavorite(Favorite(exclusive), true));
            GalleryFileMetadataStore metadata = new(lease);
            foreach (ResourceId id in new[] { shared, kept, exclusive })
            {
                string directory = id == exclusive ? ownDirectory : sharedDirectory;
                await metadata.AddVideoMarkAsync(
                    ArchiveDeletionCancellationTests.GalleryFile(temp.Path, id, directory, "clip.webm"),
                    84_001, id.Thread!, CancellationToken.None);
            }
        }

        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        Assert.True((await host.SetThreadFavoriteAsync(exclusive, true)).Changed);
        await host.SetPausedAsync(true);
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync(new[] { shared, exclusive });
        Assert.Contains(sharedDirectory, plan.Catalog.SharedMediaDirectories);
        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Equal(new[] { exclusive }, result.DeletedThreads);
        Assert.NotEmpty(result.Errors);
        Assert.True(host.IsPaused);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        Assert.NotNull(await reader.ReadThreadAsync(shared));
        Assert.NotNull(await reader.ReadThreadAsync(kept));
        Assert.Null(await reader.ReadThreadAsync(exclusive));
        Assert.Equal(new[] { shared }, host.GetFavorites().Select(entry => entry.Key.Thread));
        Assert.Equal(new[] { exclusive }, host.GetThreadFavorites());
        Assert.Empty(await host.GalleryFileMetadata.ReadVideoMarksAsync(
            ArchiveDeletionCancellationTests.GalleryFile(temp.Path, exclusive, ownDirectory, "clip.webm"), CancellationToken.None));
        foreach (ResourceId id in new[] { shared, kept })
        {
            var marks = await host.GalleryFileMetadata.ReadVideoMarksAsync(
                ArchiveDeletionCancellationTests.GalleryFile(temp.Path, id, sharedDirectory, "clip.webm"), CancellationToken.None);
            Assert.Equal(id.Thread, Assert.Single(marks).Name);
        }
    }

    [Fact]
    public async Task DeletesTextOnlyArchiveAndExistingEmptyDirectoryOnAConfirmedOnlineRoot()
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string root = Directory.CreateDirectory(Path.Combine(folder.Path, "downloads")).FullName;
        ConfigureDownloadRoot(profile, root);
        ResourceId textOnly = new("4chan", "g", "711");
        ResourceId empty = new("4chan", "g", "712");
        string missing = Path.Combine(root, "board", "711");
        string emptyDirectory = Directory.CreateDirectory(Path.Combine(root, "board", "712")).FullName;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            await catalog.RegisterThreadAsync(Registration(textOnly, missing));
            await catalog.RegisterThreadAsync(Registration(empty, emptyDirectory));
        }

        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile, Array.Empty<IImageBoard>()));
        await host.StartAsync().WaitAsync(Timeout);
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([textOnly, empty]);
        Assert.False(plan.Files.HasBlockers);
        Assert.Equal(0, plan.Files.OwnedFileCount);
        ArchivePermanentDeletionResult deleted = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Empty(deleted.Errors);
        Assert.Equal(new[] { textOnly, empty }, deleted.DeletedThreads);
        Assert.False(Directory.Exists(missing));
        Assert.True(Directory.Exists(emptyDirectory));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DetachedOrReplacedMediaRootKeepsArchiveMetadataUntilTheOriginalReturns(bool beforePreview, bool replacement)
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string root = Directory.CreateDirectory(Path.Combine(folder.Path, "downloads")).FullName;
        string away = Path.Combine(folder.Path, "disconnected");
        string relative = Path.Combine("board", "713");
        string media = Directory.CreateDirectory(Path.Combine(root, relative)).FullName;
        string name = "clip.webm";
        ResourceId id = new("4chan", "g", "713");
        byte[] bytes = [11, 22, 33];
        ConfigureDownloadRoot(profile, root);
        // A registered manifest is persisted by the catalog in the pre-preview
        // cases. The post-preview cases exercise the frozen physical plan alone.
        if (beforePreview) await WriteManifestAsync(media, bytes);
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            await catalog.RegisterThreadAsync(Registration(id, media));
            Assert.True(new FavoriteStore(profile, lease).SetFavorite(Favorite(id), true));
            await new GalleryFileMetadataStore(lease).AddVideoMarkAsync(
                ArchiveDeletionCancellationTests.GalleryFile(profile, id, media, name), 84_001, "Offline scene", CancellationToken.None);
        }
        if (!beforePreview) await WriteManifestAsync(media, bytes);
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile, Array.Empty<IImageBoard>()));
        await host.StartAsync().WaitAsync(Timeout);

        if (beforePreview) Detach();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([id]);
        Assert.Equal(beforePreview, plan.Files.HasBlockers);
        if (!beforePreview) Detach();

        ArchivePermanentDeletionResult blocked = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Empty(blocked.DeletedThreads);
        Assert.Contains(blocked.Errors, error => error.Contains("Reconnect the original storage", StringComparison.Ordinal));
        Assert.Equal(id, Assert.Single(host.GetFavorites()).Key.Thread);
        GalleryEntry video = ArchiveDeletionCancellationTests.GalleryFile(profile, id, media, name);
        Assert.Equal("Offline scene", Assert.Single(await host.GalleryFileMetadata.ReadVideoMarksAsync(video, CancellationToken.None)).Name);
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        Assert.NotNull(await reader.ReadThreadAsync(id));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(away, relative, name)));
        if (replacement)
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(media, name)));
            Directory.Move(root, Path.Combine(folder.Path, "replacement"));
        }
        Directory.Move(away, root);

        ArchivePermanentDeletionPlan retry = await host.PrepareArchiveDeletionAsync([id]);
        Assert.False(retry.Files.HasBlockers);
        ArchivePermanentDeletionResult deleted = await host.DeleteArchivePermanentlyAsync(retry);
        Assert.Empty(deleted.Errors);
        Assert.Equal(id, Assert.Single(deleted.DeletedThreads));
        Assert.Null(await reader.ReadThreadAsync(id));
        Assert.Empty(host.GetFavorites());
        Assert.Empty(await host.GalleryFileMetadata.ReadVideoMarksAsync(video, CancellationToken.None));

        void Detach()
        {
            Directory.Move(root, away);
            if (!replacement) return;
            Directory.CreateDirectory(media);
            foreach (string file in Directory.EnumerateFiles(Path.Combine(away, relative)))
            {
                string copy = Path.Combine(media, Path.GetFileName(file));
                File.Copy(file, copy);
                File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(file));
            }
        }
    }

    private static void ConfigureDownloadRoot(string profile, string root) => new Config
    {
        DownloadsPaused = true, AutomaticUpdateChecks = false, DownloadPath = root,
        StoredDownloadRoot = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(root))
    }.SaveConfig(profile);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EndedWatchKeepsOriginalMediaWitnessAcrossDeletionRetries(bool replacement, bool alreadyPruned)
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string root = Directory.CreateDirectory(Path.Combine(folder.Path, "downloads")).FullName;
        string media = Directory.CreateDirectory(Path.Combine(root, "713")).FullName;
        string detached = Path.Combine(root, "detached");
        string original = Path.Combine(media, "clip.webm");
        byte[] bytes = [11, 22, 33];
        ResourceId id = new("4chan", "g", "713");
        ArchiveThreadRegistration registration = Registration(id, media);
        ConfigureDownloadRoot(profile, root);
        string volume = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(root)).Volume;
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            // The archive registered a planned directory before recording its first original.
            await catalog.RegisterThreadAsync(registration);
            await WriteManifestAsync(media, bytes);
            MediaAssetReference asset = Assert.Single((await MediaAssetReader.OpenAsync(media)).GetPage());
            WorkStateStore journal = new(profile, lease);
            WorkResource watch = journal.CommitIntent(new()
            {
                Url = registration.Url, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
            });
            Assert.True(journal.CommitMedia(new()
            {
                ResourceUrl = watch.Url, Generation = watch.Generation, MediaIdentifier = asset.MediaIdentifier,
                DownloadUrl = asset.SourceUrl, DestinationPath = original, CommittedAssetId = asset.AssetId,
                Status = MediaWorkStatus.Succeeded, TargetVolume = replacement ? "fixture:detached-volume" : volume
            }));
            WorkResource removed = journal.CommitIntent(watch with { Generation = 2, Intent = WorkIntent.Suppressed });
            Assert.Empty(journal.LoadMedia(watch.Url, removed.Generation));
            Assert.Single(journal.ReadCompletedArchiveReceipts(watch.Url, default));
        }
        if (alreadyPruned)
        {
            // Model a profile whose previous version already discarded the
            // old executable work without retaining its storage evidence.
            using SqliteConnection db = new(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(profile, "work-state.sqlite"), Mode = SqliteOpenMode.ReadWrite, Pooling = false
            }.ToString());
            db.Open();
            using SqliteCommand prune = db.CreateCommand();
            prune.CommandText = "DELETE FROM work_media WHERE resource_url=$url AND generation=1";
            prune.Parameters.AddWithValue("$url", registration.Url);
            Assert.Equal(1, prune.ExecuteNonQuery());
        }
        if (!replacement) Directory.Move(media, detached);

        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(profile, Array.Empty<IImageBoard>()));
        await host.StartAsync().WaitAsync(Timeout);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Registry registry = Assert.IsType<Registry>(typeof(DesktopSessionHost)
            .GetField("_registry", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(host));
        await registry.ScheduleStartupJournalPrune().WaitAsync(Timeout);
        WorkStateStore activeJournal = Assert.IsType<WorkStateStore>(registry.StorageRelocationWorkStore);
        Assert.Empty(activeJournal.LoadMedia(registration.Url, 1));
        Assert.Empty(activeJournal.LoadMedia(registration.Url, 2));
        Assert.Empty(activeJournal.ReadCompletedArchiveReceipts(registration.Url, default));
        var archiveStorage = activeJournal.ReadArchivedMediaStorage(registration.Url, id, default);
        if (alreadyPruned) Assert.Empty(archiveStorage);
        else Assert.Equal(new ArchivedMediaStorage(media, replacement ? "fixture:detached-volume" : volume),
            Assert.Single(archiveStorage));
        Assert.Empty(host.GetView().Threads);

        ArchivePermanentDeletionPlan blocked = await host.PrepareArchiveDeletionAsync([id]);
        Assert.True(blocked.Files.HasBlockers);
        Assert.Empty((await host.DeleteArchivePermanentlyAsync(blocked)).DeletedThreads);
        ArchivePermanentDeletionPlan retry = await host.PrepareArchiveDeletionAsync([id]);
        Assert.True(retry.Files.HasBlockers);
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        Assert.NotNull(await reader.ReadThreadAsync(id));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(replacement ? original : Path.Combine(detached, "clip.webm")));

        if (!replacement)
        {
            Directory.Move(detached, media);
            ArchivePermanentDeletionPlan ready = await host.PrepareArchiveDeletionAsync([id]);
            Assert.False(ready.Files.HasBlockers);
            ArchivePermanentDeletionResult deleted = await host.DeleteArchivePermanentlyAsync(ready);
            Assert.Empty(deleted.Errors);
            Assert.Equal(id, Assert.Single(deleted.DeletedThreads));
            Assert.Null(await reader.ReadThreadAsync(id));
        }
    }

    [Fact]
    public async Task ChangedCatalogPlanIsRejectedBeforeDeletion()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        ResourceId id = new("4chan", "g", "401");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
            await catalog.RegisterThreadAsync(Registration(id, Path.Combine(temp.Path, "initial")));

        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync(new[] { id });
        // A second writer cannot open the leased profile, but the host's catalog may change
        // through normal source capture. Simulate that by changing the plan presented to execution.
        ArchivePermanentDeletionPlan stale = plan with
        {
            Catalog = plan.Catalog with
            {
                Threads = new[] { plan.Catalog.Threads[0] with
                    { Summary = plan.Catalog.Threads[0].Summary with { Title = "stale" } } }
            }
        };
        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(stale);
        Assert.Empty(result.DeletedThreads);
        Assert.NotEmpty(result.Errors);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        Assert.NotNull(await reader.ReadThreadAsync(id));
    }

    private static ArchiveThreadRegistration Registration(ResourceId id, string directory) =>
        new(id, $"https://boards.4chan.org/{id.Board}/thread/{id.Thread}", id.Thread!, directory, true);

    private static FavoriteEntry Favorite(ResourceId id) =>
        new(new FavoriteAssetKey(id, "media", "original", new string('a', 64)), 12, "file.jpg");

    internal static async Task WriteManifestAsync(string media, byte[] bytes)
    {
        await File.WriteAllBytesAsync(Path.Combine(media, "clip.webm"), bytes);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object> { ["clip.webm"] = new
            {
                MediaIdentifier = "video", SourceUrl = "https://offline.invalid/clip.webm",
                FileName = "clip.webm", Length = bytes.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                Md5 = Convert.ToBase64String(MD5.HashData(bytes))
            } }
        }));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource deadline = new(Timeout);
        while (!condition()) await Task.Delay(5, deadline.Token);
    }

    private sealed class ObservedCatalogProvider : FourChanImageBoard
    {
        public ObservedCatalogProvider(HttpClient client) : base(client) => Board = new ObservedBoard(this);
        public ObservedBoard Board { get; }
        public override IBoard GetBoard(Uri uri) => Board;
    }

    private sealed class ObservedBoard(IImageBoard provider) : FourChanBoard(provider, new Uri("https://boards.4chan.org/g/"))
    {
        private int _finishedPolls;
        public int FinishedPolls => Volatile.Read(ref _finishedPolls);
        protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _finishedPolls);
            return Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class CatalogTransport : HttpMessageHandler
    {
        private int _threadRequests;
        public int ThreadRequests => Volatile.Read(ref _threadRequests);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/boards.json" => "{\"boards\":[{\"board\":\"g\",\"title\":\"Fixture\"}]}",
                "/g/catalog.json" => "[{\"page\":1,\"threads\":[{\"no\":123}]}]",
                "/g/thread/123.json" => "{\"posts\":[{\"no\":123}]}" ,
                _ => throw new InvalidOperationException("Unexpected request: " + request.RequestUri)
            };
            if (request.RequestUri.AbsolutePath == "/g/thread/123.json") Interlocked.Increment(ref _threadRequests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
