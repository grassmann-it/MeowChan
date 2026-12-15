using System.Collections;
using System.Reflection;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ArchiveDeletionCancellationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationAfterConfirmedDeleteReturnsActualIdsAndCleansOnlyThoseIds(int threadCount)
    {
        using TempDirectory temp = new();
        string downloads = Path.Combine(temp.Path, "downloads");
        new Config { DownloadPath = downloads }.SaveConfig(temp.Path);
        string MediaDirectory(ResourceId id) => StorageLayout.GetThreadDirectory(downloads, id.Source, id.Board, id.Thread!);
        byte[] original = [1, 2, 3];
        ResourceId[] ids = Enumerable.Range(0, threadCount).Select(index => new ResourceId("4chan", "g", (900 + index).ToString())).ToArray();
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            MediaRatingStore ratings = new(temp.Path, lease);
            FavoriteStore favorites = new(temp.Path, lease);
            GalleryFileMetadataStore metadata = new(lease);
            foreach (ResourceId id in ids)
            {
                string directory = Directory.CreateDirectory(MediaDirectory(id)).FullName;
                await ArchiveDeletionHostTests.WriteManifestAsync(directory, original);
                await File.WriteAllTextAsync(Path.Combine(directory, "unowned.txt"), "keep");
                await catalog.RegisterThreadAsync(new(id, $"https://boards.4chan.org/g/thread/{id.Thread}", id.Thread!,
                    directory, true));
                ratings.Set(Key(id), 4);
                favorites.SetFavorite(new(Key(id), 12, "image.png"), true);
                await metadata.SetRotationAsync(GalleryFile(temp.Path, id, directory, "image.png"), 90, CancellationToken.None);
                await metadata.AddVideoMarkAsync(GalleryFile(temp.Path, id, directory, "clip.webm"), 84_001, "Scene name", CancellationToken.None);
            }
        }
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync(ids);
        Assert.False(plan.Files.HasBlockers, string.Join("; ", plan.Files.Directories.Select(item => item.Blocker)));
        Assert.Equal(threadCount, plan.Files.Directories.Count);
        Assert.All(plan.Files.Directories, item =>
        {
            Assert.NotNull(item.Location);
            Assert.Single(item.AssetSha256);
        });
        using CancellationTokenSource cancellation = new();
        List<ResourceId> committed = new();
        ArchiveDirectoryPlan[] observed = plan.Files.Directories.Select(item =>
        {
            ResourceId id = ids.Single(id => MediaDirectory(id) == item.Directory);
            // Poster hashes are consumed only after this thread's catalog deletion commits.
            var hashes = new ObservedHashes(item.AssetSha256, () =>
            {
                committed.Add(id);
                cancellation.Cancel();
            });
            return new ArchiveDirectoryPlan(item.Directory, item.Generation, item.Files, item.Leftovers,
                item.Blocker, hashes, item.Location);
        }).ToArray();
        plan = plan with { Files = new ArchiveFilesPlan(plan.Files.ProfileDirectory, observed) };

        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan, cancellation.Token);
        Assert.True(cancellation.IsCancellationRequested, string.Join("; ", result.Errors));
        ResourceId deleted = Assert.Single(result.DeletedThreads);
        Assert.Equal(deleted, Assert.Single(committed));
        Assert.Contains(deleted, ids);
        Assert.Null(result.RatingCleanupThreads);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        foreach (ResourceId id in ids)
        {
            string directory = MediaDirectory(id);
            // The physical phase finishes for the confirmed selection before the first catalog commit.
            Assert.False(File.Exists(Path.Combine(directory, "clip.webm")));
            Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(directory, "unowned.txt")));
            GalleryEntry image = GalleryFile(temp.Path, id, directory, "image.png");
            GalleryEntry video = GalleryFile(temp.Path, id, directory, "clip.webm");
            if (id == deleted)
            {
                Assert.Null(await reader.ReadThreadAsync(id));
                Assert.Equal(0, await host.GalleryFileMetadata.ReadRotationAsync(image, CancellationToken.None));
                Assert.Empty(await host.GalleryFileMetadata.ReadVideoMarksAsync(video, CancellationToken.None));
                Assert.Null(host.GetMediaRating(Key(id)));
                Assert.DoesNotContain(host.GetFavorites(), entry => entry.Key == Key(id));
            }
            else
            {
                Assert.NotNull(await reader.ReadThreadAsync(id));
                Assert.Equal(90, await host.GalleryFileMetadata.ReadRotationAsync(image, CancellationToken.None));
                Assert.Equal("Scene name", Assert.Single(await host.GalleryFileMetadata.ReadVideoMarksAsync(video, CancellationToken.None)).Name);
                Assert.Equal(4, host.GetMediaRating(Key(id)));
                Assert.Contains(host.GetFavorites(), entry => entry.Key == Key(id));
            }
        }
        if (threadCount > 1) Assert.NotEmpty(result.Errors);
        else Assert.Empty(result.Errors);

        // A later profile session or backup must not bring back metadata for a reintroduced exact file.
        await reader.DisposeAsync();
        await host.DisposeAsync();
        using ProfileLease reopened = ProfileLease.Acquire(temp.Path);
        GalleryFileMetadataStore saved = new(reopened);
        string deletedDirectory = MediaDirectory(deleted);
        using TempDirectory backups = new();
        string destination = Path.Combine(backups.Path, "snapshot");
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        ProfileSnapshot.CaptureManual(reopened, destination, manifest,
            downloads, _ => long.MaxValue, default);
        string document = Path.Combine(destination, ProfileSnapshot.DataName, ProfileSnapshot.GalleryFileMetadataName);
        using var snapshotMetadata = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(document));
        var entries = snapshotMetadata.RootElement.GetProperty("entries");
        Assert.Equal((threadCount - 1) * 2, entries.GetArrayLength());
        Assert.DoesNotContain(entries.EnumerateArray(), entry =>
            entry.GetProperty("file").GetProperty("thread").GetProperty("thread").GetString() == deleted.Thread);

        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, reopened))
            await catalog.RegisterThreadAsync(new(deleted, $"https://boards.4chan.org/g/thread/{deleted.Thread}",
                deleted.Thread!, deletedDirectory, true));
        await using ArchiveReader reimported = await ArchiveReader.OpenAsync(temp.Path);
        Assert.NotNull(await reimported.ReadThreadAsync(deleted));
        Assert.Equal(0, await saved.ReadRotationAsync(GalleryFile(temp.Path, deleted, deletedDirectory, "image.png"), CancellationToken.None));
        Assert.Empty(await saved.ReadVideoMarksAsync(GalleryFile(temp.Path, deleted, deletedDirectory, "clip.webm"), CancellationToken.None));
    }

    [Fact]
    public async Task CancellationBeforeFirstCommitKeepsCatalogRatingsAndFavorites()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        ResourceId id = new("4chan", "g", "999");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(new(id, "https://boards.4chan.org/g/thread/999", "999", Path.Combine(temp.Path, "missing"), true));
            new MediaRatingStore(temp.Path, lease).Set(Key(id), 4);
            new FavoriteStore(temp.Path, lease).SetFavorite(new(Key(id), 12, "image.png"), true);
            await new GalleryFileMetadataStore(lease).SetRotationAsync(
                GalleryFile(temp.Path, id, Path.Combine(temp.Path, "missing"), "image.png"), 90, CancellationToken.None);
        }
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([id]);
        using CancellationTokenSource cancellation = new(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.DeleteArchivePermanentlyAsync(plan, cancellation.Token));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        Assert.NotNull(await reader.ReadThreadAsync(id));
        Assert.Equal(4, host.GetMediaRating(Key(id)));
        Assert.Contains(host.GetFavorites(), entry => entry.Key == Key(id));
        Assert.Equal(90, await host.GalleryFileMetadata.ReadRotationAsync(
            GalleryFile(temp.Path, id, Path.Combine(temp.Path, "missing"), "image.png"), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GalleryRetryUsesConfirmedIdsAndKeepsAReimportedThread(bool reimport)
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path);
        ResourceId deleted = new("4chan", "g", "997");
        ResourceId sibling = new("4chan", "g", "998");
        string targetDirectory = Path.Combine(temp.Path, "missing-" + deleted.Thread);
        string siblingDirectory = Path.Combine(temp.Path, "missing-" + sibling.Thread);
        ArchiveThreadRegistration registration = new(deleted, "https://boards.4chan.org/g/thread/997", "997", targetDirectory, true);
        GalleryEntry image = GalleryFile(temp.Path, deleted, targetDirectory, "image.png");
        GalleryEntry video = GalleryFile(temp.Path, deleted, targetDirectory, "clip.webm");
        GalleryEntry keptVideo = GalleryFile(temp.Path, sibling, siblingDirectory, "clip.webm");
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(registration);
            await catalog.RegisterThreadAsync(new(sibling, "https://boards.4chan.org/g/thread/998", "998", siblingDirectory, true));
            GalleryFileMetadataStore store = new(lease);
            await store.SetRotationAsync(image, 90, CancellationToken.None);
            await store.AddVideoMarkAsync(video, 84_001, "Old mark", CancellationToken.None);
            await store.AddVideoMarkAsync(keptVideo, 84_001, "Sibling mark", CancellationToken.None);
        }

        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => new(temp.Path, Array.Empty<IImageBoard>()));
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([deleted]);
        string stage = Path.Combine(temp.Path, "." + ProfileSnapshot.GalleryFileMetadataName + ".tmp");
        // A directory at the atomic staging pathname fails the write while keeping the original document readable.
        host.AfterArchiveDeletionFilesForTests = _ => Directory.CreateDirectory(stage);
        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Equal(deleted, Assert.Single(result.DeletedThreads));
        Assert.NotNull(result.GalleryMetadataCleanupThreads);
        Assert.Equal(deleted, Assert.Single(result.GalleryMetadataCleanupThreads));
        Assert.NotEmpty(result.Errors);
        Assert.Equal("Old mark", Assert.Single(await host.GalleryFileMetadata.ReadVideoMarksAsync(video, CancellationToken.None)).Name);
        Exception? retryError = await Record.ExceptionAsync(() => host.RetryGalleryMetadataCleanupAsync(result.GalleryMetadataCleanupThreads));
        Assert.True(retryError is IOException or UnauthorizedAccessException, retryError?.ToString());
        Directory.Delete(stage);

        if (reimport)
        {
            ThreadContentRuntime content = Assert.IsType<ThreadContentRuntime>(typeof(DesktopSessionHost)
                .GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(host));
            await content.Catalog.RegisterThreadAsync(registration);
            await host.GalleryFileMetadata.AddVideoMarkAsync(video, 84_002, "Reimported mark", CancellationToken.None);
        }

        Assert.Equal(reimport ? 1 : 0, await host.RetryGalleryMetadataCleanupAsync(result.GalleryMetadataCleanupThreads));
        Assert.Equal(reimport ? 1 : 0, await host.RetryGalleryMetadataCleanupAsync(result.GalleryMetadataCleanupThreads));
        await host.DisposeAsync();
        using ProfileLease reopened = ProfileLease.Acquire(temp.Path);
        GalleryFileMetadataStore saved = new(reopened);
        Assert.Equal(reimport ? 90 : 0, await saved.ReadRotationAsync(image, CancellationToken.None));
        Assert.Equal(reimport ? new[] { "Old mark", "Reimported mark" } : Array.Empty<string>(),
            (await saved.ReadVideoMarksAsync(video, CancellationToken.None)).Select(mark => mark.Name));
        Assert.Equal("Sibling mark", Assert.Single(await saved.ReadVideoMarksAsync(keptVideo, CancellationToken.None)).Name);
    }

    internal static GalleryEntry GalleryFile(string profile, ResourceId id, string directory, string name)
    {
        // The metadata identity and digests can be identical even when the archive owners differ.
        var asset = new MediaAssetReference(name, name, "original", name, Path.Combine(directory, name),
            42, new string('a', 64), string.Empty, name, true);
        var manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "fixture", [asset]).ForProfile(profile);
        return new(new GalleryAssetKey(id, directory, asset.AssetId), manifest, asset, null, null, false, true);
    }

    private static FavoriteAssetKey Key(ResourceId id) => new(id, "image", "original", new string('a', 64));

    private sealed class ObservedHashes(IReadOnlyList<string> hashes, Action onEnumeration) : IReadOnlyList<string>
    {
        public int Count => hashes.Count;
        public string this[int index] => hashes[index];
        public IEnumerator<string> GetEnumerator()
        {
            onEnumeration();
            return hashes.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
