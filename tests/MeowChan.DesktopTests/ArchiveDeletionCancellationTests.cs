using System.Collections;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

public sealed class ArchiveDeletionCancellationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationAfterConfirmedDeleteReturnsActualIdsAndCleansOnlyThoseIds(int threadCount)
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        ResourceId[] ids = Enumerable.Range(0, threadCount).Select(index => new ResourceId("4chan", "g", (900 + index).ToString())).ToArray();
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            MediaRatingStore ratings = new(temp.Path, lease);
            FavoriteStore favorites = new(temp.Path, lease);
            GalleryFileMetadataStore metadata = new(lease);
            foreach (ResourceId id in ids)
            {
                await catalog.RegisterThreadAsync(new(id, $"https://boards.4chan.org/g/thread/{id.Thread}", id.Thread!,
                    Path.Combine(temp.Path, "missing-media-" + id.Thread), true));
                ratings.Set(Key(id), 4);
                favorites.SetFavorite(new(Key(id), 12, "image.png"), true);
                string directory = Path.Combine(temp.Path, "missing-media-" + id.Thread);
                await metadata.SetRotationAsync(GalleryFile(temp.Path, id, directory, "image.png"), 90, CancellationToken.None);
                await metadata.AddVideoMarkAsync(GalleryFile(temp.Path, id, directory, "clip.webm"), 84_001, "Scene name", CancellationToken.None);
            }
        }
        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync(ids);
        Assert.All(plan.Files.Directories, directory => Assert.Empty(directory.AssetSha256));
        using CancellationTokenSource cancellation = new();
        CancelOnEnumeration cancellationPoint = new(cancellation);
        // Hashes are first enumerated after Catalog.DeleteThreadsAsync returned and
        // the confirmed ID was recorded. This is a synchronous boundary, not a timer.
        ArchiveDirectoryPlan[] directories = plan.Files.Directories.Select(directory => new ArchiveDirectoryPlan(
            directory.Directory, directory.Generation, directory.Files, directory.Leftovers, directory.Blocker,
            cancellationPoint)).ToArray();
        plan = plan with { Files = new ArchiveFilesPlan(plan.Files.ProfileDirectory, directories) };

        ArchivePermanentDeletionResult? result = null;
        Exception? failure = await Record.ExceptionAsync(async () =>
        {
            result = await host.DeleteArchivePermanentlyAsync(plan, cancellation.Token);
        });
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(1, cancellationPoint.Enumerations);
        Assert.Null(failure);
        Assert.NotNull(result);
        ResourceId deleted = Assert.Single(result.DeletedThreads);
        Assert.Contains(deleted, ids);
        Assert.Null(result.RatingCleanupThreads);
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        foreach (ResourceId id in ids)
        {
            string directory = Path.Combine(temp.Path, "missing-media-" + id.Thread);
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
        string deletedDirectory = Path.Combine(temp.Path, "missing-media-" + deleted.Thread);
        using TempDirectory backups = new();
        string destination = Path.Combine(backups.Path, "snapshot");
        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready, new(), []);
        ProfileSnapshot.CaptureManual(reopened, destination, manifest,
            Path.Combine(backups.Path, "downloads"), _ => long.MaxValue, default);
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
        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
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

        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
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
            await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, host.ProfileLeaseForTests);
            await catalog.RegisterThreadAsync(registration);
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

    private sealed class CancelOnEnumeration(CancellationTokenSource cancellation) : IReadOnlyList<string>
    {
        internal int Enumerations { get; private set; }
        public int Count => 0;
        public string this[int index] => throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<string> GetEnumerator()
        {
            Enumerations++;
            cancellation.Cancel();
            return Enumerable.Empty<string>().GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
