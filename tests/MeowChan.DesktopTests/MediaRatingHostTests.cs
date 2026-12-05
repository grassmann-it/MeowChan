using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Ratings;

namespace MeowChan.DesktopTests;
public sealed class MediaRatingHostTests
{
    private static FavoriteAssetKey Key => new(new("4chan", "g", "42"), "image", "original", new string('a', 64));
    [Fact]
    public async Task CommitPublishesExactKeyAndFailurePreservesCacheAndOtherProfiles()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        await using (DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>()))
        {
            await host.StartAsync();
            var result = await host.SetMediaRatingAsync(Key, 4);
            Assert.Equal(Key, result.Key); Assert.Equal(4, result.Value); Assert.Equal(4, host.GetMediaRating(Key));
            Assert.Null(host.GetMediaRating(Key with { Variant = "thumbnail" }));
            Directory.CreateDirectory(Path.Combine(temp.Path, "media-ratings.json.bak"));
            await Assert.ThrowsAsync<ProfileBackupBlockedException>(() => host.SetMediaRatingAsync(Key, 2));
            Assert.Equal(4, host.GetMediaRating(Key));
            Directory.Delete(Path.Combine(temp.Path, "media-ratings.json.bak"));
            await host.SetMediaRatingAsync(Key, 2);
        }
        await using (DesktopSessionHost restored = new(temp.Path, Array.Empty<IImageBoard>()))
        {
            await restored.StartAsync(); Assert.Equal(2, restored.GetMediaRating(Key));
        }
        using TempDirectory other = new();
        await using DesktopSessionHost unrelated = new(other.Path, Array.Empty<IImageBoard>());
        await unrelated.StartAsync(); Assert.Empty(unrelated.GetMediaRatings());
    }
    [Fact]
    public async Task DeletionCleanupFailureReturnsFrozenIdsAndRetryNeverRepeatsArchiveDeletion()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        FavoriteAssetKey keep = Key with { Thread = new("4chan", "g", "43") };
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(new(Key.Thread, "https://boards.4chan.org/g/thread/42", "42", Path.Combine(temp.Path, "missing-media"), true));
            MediaRatingStore store = new(temp.Path, lease); store.Set(Key, 5); store.Set(keep, 3);
            File.Delete(Path.Combine(temp.Path, "media-ratings.json.bak"));
        }
        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([Key.Thread]);
        Assert.Equal(1, plan.RatingCount);
        Directory.CreateDirectory(Path.Combine(temp.Path, "media-ratings.json.bak"));
        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Equal(new[] { Key.Thread }, result.DeletedThreads);
        Assert.Equal(new[] { Key.Thread }, result.RatingCleanupThreads);
        Assert.Contains(result.Errors, error => error.Contains("ratings"));
        Assert.Equal(5, host.GetMediaRating(Key));
        Directory.Delete(Path.Combine(temp.Path, "media-ratings.json.bak"));
        await host.RetryMediaRatingCleanupAsync(result.RatingCleanupThreads!);
        await host.RetryMediaRatingCleanupAsync(result.RatingCleanupThreads!);
        Assert.Null(host.GetMediaRating(Key)); Assert.Equal(3, host.GetMediaRating(keep));
        await using ArchiveReader reader = await ArchiveReader.OpenAsync(temp.Path);
        Assert.Null(await reader.ReadThreadAsync(Key.Thread));
    }

    [Fact]
    public async Task RetryMediaRatingCleanupPreservesRatingsAndLabelsOnReimportedThread()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path);
        FavoriteAssetKey reimported = Key;
        FavoriteAssetKey absent = Key with { Thread = new("4chan", "g", "43") };
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(new(reimported.Thread, "https://boards.4chan.org/g/thread/42", "42", Path.Combine(temp.Path, "missing-42"), true));
            await catalog.RegisterThreadAsync(new(absent.Thread, "https://boards.4chan.org/g/thread/43", "43", Path.Combine(temp.Path, "missing-43"), true));
            MediaRatingStore store = new(temp.Path, lease);
            store.Set(reimported, 5);
            store.SetLabel(reimported, MediaLabelColors.Red);
            store.Set(absent, 3);
            store.SetLabel(absent, MediaLabelColors.Green);
            File.Delete(Path.Combine(temp.Path, "media-ratings.json.bak"));
        }

        IReadOnlyList<ResourceId> cleanupThreads;
        await using (DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>()))
        {
            await host.StartAsync();
            ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([reimported.Thread, absent.Thread]);
            Directory.CreateDirectory(Path.Combine(temp.Path, "media-ratings.json.bak"));
            ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan);
            cleanupThreads = Assert.IsAssignableFrom<IReadOnlyList<ResourceId>>(result.RatingCleanupThreads);
            Assert.Equal(2, cleanupThreads.Count);
        }

        // Simulate reimporting one of the deleted threads before retrying the failed ratings cleanup.
        Directory.Delete(Path.Combine(temp.Path, "media-ratings.json.bak"));
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(new(reimported.Thread, "https://boards.4chan.org/g/thread/42", "42 reimported", Path.Combine(temp.Path, "missing-42"), true));
        }

        await using DesktopSessionHost restarted = new(temp.Path, Array.Empty<IImageBoard>());
        await restarted.StartAsync();
        await restarted.SetMediaRatingAsync(reimported, 4);
        await restarted.SetMediaLabelAsync(reimported, MediaLabelColors.Blue);

        await restarted.RetryMediaRatingCleanupAsync(cleanupThreads);

        Assert.Equal(4, restarted.GetMediaRating(reimported));
        Assert.Equal(MediaLabelColors.Blue, restarted.GetMediaLabel(reimported));
        Assert.Null(restarted.GetMediaRating(absent));
        Assert.Null(restarted.GetMediaLabel(absent));
    }
    [Fact]
    public async Task ArchiveDeletionCountsColorLabelsWithoutStarsOnlyForSelectedThreads()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path);
        FavoriteAssetKey keep = Key with { Thread = new("4chan", "g", "43") };
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(temp.Path, lease))
        {
            await catalog.RegisterThreadAsync(new(Key.Thread, "https://boards.4chan.org/g/thread/42", "42",
                Path.Combine(temp.Path, "missing-media"), true));
            MediaRatingStore store = new(temp.Path, lease);
            store.SetLabel(Key, MediaLabelColors.Red);
            store.SetLabel(keep, MediaLabelColors.Blue);
            store.Set(keep, 3);
        }

        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        ArchivePermanentDeletionPlan plan = await host.PrepareArchiveDeletionAsync([Key.Thread]);
        Assert.Equal(0, plan.RatingCount);
        Assert.Equal(1, plan.ColorLabelCount);
        Assert.Equal(MediaLabelColors.Red, host.GetMediaLabel(Key));

        ArchivePermanentDeletionResult result = await host.DeleteArchivePermanentlyAsync(plan);
        Assert.Equal(new[] { Key.Thread }, result.DeletedThreads);
        Assert.Null(host.GetMediaLabel(Key));
        Assert.Equal(MediaLabelColors.Blue, host.GetMediaLabel(keep));
        Assert.Equal(3, host.GetMediaRating(keep));
    }

    [Fact]
    public async Task InvalidRatingIndexBlocksDeletionBeforeFilesAndDoesNotBlockFavorites()
    {
        using TempDirectory temp = new();
        new Config().SaveConfig(temp.Path); // Establish valid settings before any other profile evidence.
        string file = Path.Combine(temp.Path, "media-ratings.json"); File.WriteAllText(file, "{bad");
        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => host.PrepareArchiveDeletionAsync([Key.Thread]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SetMediaRatingAsync(Key, 4));
        Assert.True(await host.SetFavoriteAsync(new FavoriteEntry(Key, 10, "gone.png"), true));
        Assert.Single(host.GetFavorites()); Assert.Equal("{bad", File.ReadAllText(file));
    }

    [Fact]
    public async Task DirectRatingWriteEnforcesBooruContentBoundaryByDefault()
    {
        using TempDirectory temp = new();
        new Config { DownloadsPaused = true }.SaveConfig(temp.Path);
        using (ProfileLease lease = ProfileLease.Acquire(temp.Path))
        {
            lease.Admission.CompleteStartup();
            BooruContentProfileStore content = new(lease);
            using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
                content.SaveAdmitted(new(BooruPostClaimRating.General, "", []), content.Load().Revision, writer);
            BooruCatalogStore catalog = new(temp.Path, lease);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "41", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.General, RawRating: "g"), DateTimeOffset.UnixEpoch);
            catalog.UpsertPost(new BooruPostClaim("danbooru", "42", BooruPostClaimPresence.Rating,
                Rating: BooruPostClaimRating.Explicit, RawRating: "e"), DateTimeOffset.UnixEpoch);
        }

        await using DesktopSessionHost host = new(temp.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        FavoriteAssetKey allowed = new(BooruMediaIdentity.Thread("41"), "41", "original", new string('a', 64));
        FavoriteAssetKey blocked = new(BooruMediaIdentity.Thread("42"), "42", "original", new string('b', 64));

        Assert.True((await host.SetMediaRatingAsync(allowed, 4)).Changed);
        Assert.Equal(4, host.GetMediaRating(allowed));

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SetMediaRatingAsync(blocked, 5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SetMediaRatingAsync(blocked, 5));
        Assert.Null(host.GetMediaRating(blocked));
    }
}
