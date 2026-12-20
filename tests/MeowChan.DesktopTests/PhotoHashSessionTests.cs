using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[CollectionDefinition("Background performance", DisableParallelization = true)]
public sealed class BackgroundPerformanceCollection { }

// The governor measures CPU time for the test process, including any other test running in it.
[Collection("Background performance")]
public sealed class PhotoHashSessionTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");

    [Fact]
    public void GalleryAliasUsesOnlyTheSameSavedOccurrence()
    {
        var entry = QuickTagSurfaceTests.Entry("123", 'a') with { Directory = "/fixture", AssetId = "asset", Thread = new("4chan", "an", "123") };
        using PhotoLibraryProjection projection = new(32 * 1024 * 1024);
        projection.Add(entry);
        projection.AddManifest(new("/fixture", "current"));
        projection.Seal();
        var alias = PhotoHashOccurrence.Of(entry) with { Post = null, Position = null, Revision = null };
        Assert.Null(projection.Find(alias));
        Assert.Equal(entry, projection.Find(alias, allowGalleryAlias: true)?.Entry);
        Assert.Null(projection.Find(alias with { AssetId = "different" }, allowGalleryAlias: true));
        Assert.Null(projection.Find(alias with { Thread = new("4chan", "an", "124") }, allowGalleryAlias: true));
    }

    [Fact]
    public async Task OldProfileDoesNotCreateACacheWithoutOptIn()
    {
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.False(host.Config.PhotoHashEnabled);
        Assert.False(host.Config.PhotoHashVideoPostersEnabled);
        Assert.False(File.Exists(Path.Combine(profile.Path, PerceptualHashStore.FileName)));
    }

    [Fact]
    public async Task SavedVideoPosterRequiresItsOwnOptIn()
    {
        using TempDirectory profile = new();
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path, videoPosters: false);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        await host.StartAsync().WaitAsync(token);
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", "Verified video bytes"u8.ToArray(), token);
        string poster = PosterPath(profile.Path, video);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, Png, token);
        int opened = 0;
        host.PhotoPosterOpenedForTests = _ => Interlocked.Increment(ref opened);
        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(video, token);
        Assert.Equal(PhotoHashSearchStatus.VideoPostersDisabled, result.Status);
        Assert.Null(result.VideoPosters);
        Assert.Equal(0, Volatile.Read(ref opened));
    }

    [Fact]
    public async Task AnUnhashedVideoPosterWaitsForTheSessionPixelBudget()
    {
        using TempDirectory profile = new();
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        await host.StartAsync().WaitAsync(token);
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", "Verified video bytes"u8.ToArray(), token);
        string poster = PosterPath(profile.Path, video);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, Png, token);

        PixelDecodeAdmission pixels = host.PhotoPixelsForTests;
        Task<PhotoHashSearchResult> search;
        using (await pixels.AcquireAsync(pixels.BudgetBytes, token))
        {
            search = host.FindSimilarPhotosAsync(video, token);
            while (pixels.Waiting == 0 && !search.IsCompleted)
                await Task.Delay(TimeSpan.FromMilliseconds(10), token);
            Assert.Equal(1, pixels.Waiting);
            Assert.False(search.IsCompleted);
            Assert.Equal(Png.LongLength, host.PhotoPosterBytesForTests);
        }

        PhotoHashSearchResult result = await search;
        Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
        Assert.Equal(new VideoPosterCoverage(1, 1, 0), result.VideoPosters);
        Assert.Equal(0, host.PhotoPosterBytesForTests);
    }

    [Fact]
    public async Task OnlySavedPostersMatchPhotosAndReplacementOrEvictionInvalidatesOldHits()
    {
        using TempDirectory profile = new();
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        await host.StartAsync().WaitAsync(token);
        byte[] videoBytes = "A verified original, deliberately not decodable as video"u8.ToArray();
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", videoBytes, token);
        MediaLibraryEntry photo = await SeedBooruMediaAsync(host, "102", "photo.png", Png, token);
        await SeedBooruMediaAsync(host, "103", "other.mp4", "No cached poster"u8.ToArray(), token);

        long reserved = 0;
        host.PhotoReadReservedForTests = count => Interlocked.Add(ref reserved, count);
        string poster = PosterPath(profile.Path, video);
        PhotoHashSearchResult missing = await host.FindSimilarPhotosAsync(video, token);
        Assert.Equal(PhotoHashSearchStatus.NoPoster, missing.Status);
        Assert.Equal(new VideoPosterCoverage(0, 0, 2), missing.VideoPosters);
        Assert.Equal(0L, Interlocked.Read(ref reserved));
        Assert.False(Directory.Exists(Path.GetDirectoryName(poster)));

        await host.FindSimilarPhotosAsync(photo, token);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, Png, token);
        long before = Interlocked.Read(ref reserved);
        PhotoHashSearchResult cold = await host.FindSimilarPhotosAsync(video, token);
        Assert.Equal(0, Assert.Single(cold.Matches).Distance);
        Assert.Equal(new VideoPosterCoverage(1, 1, 1), cold.VideoPosters);
        Assert.True(Interlocked.Read(ref reserved) - before >= videoBytes.Length + Png.Length);
        PhotoHashMatch match = Assert.Single((await host.FindSimilarPhotosAsync(photo, token)).Matches);
        Assert.Equal(SavedMediaKind.Video, match.Entry.Kind);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Png)), match.Key.PosterSha256);

        using SKBitmap bitmap = new(16, 16);
        bitmap.Erase(SKColors.Red);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        byte[] replacement = encoded.ToArray();
        string temporary = poster + ".replacement";
        await File.WriteAllBytesAsync(temporary, replacement, token);
        File.Move(temporary, poster, overwrite: true);
        PhotoHashSearchResult changed = await host.FindSimilarPhotosAsync(photo, token);
        Assert.Empty(changed.Matches);
        Assert.Equal(new VideoPosterCoverage(0, 1, 1), changed.VideoPosters);
        await host.FindSimilarPhotosAsync(video, token);
        match = Assert.Single((await host.FindSimilarPhotosAsync(photo, token)).Matches);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(replacement)), match.Key.PosterSha256);

        MediaLibraryEntry nextVideo = await SeedBooruMediaAsync(host, "101", "clip2.webm", "Different verified video bytes"u8.ToArray(), token);
        Assert.NotEqual(video.Sha256, nextVideo.Sha256);
        Assert.True(File.Exists(poster));
        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(video, token)).Status);
        Assert.Equal(PhotoHashSearchStatus.NoPoster, (await host.FindSimilarPhotosAsync(nextVideo, token)).Status);
        Assert.Empty((await host.FindSimilarPhotosAsync(photo, token)).Matches);

        string nextPoster = PosterPath(profile.Path, nextVideo);
        await File.WriteAllBytesAsync(nextPoster, Png, token);
        await host.FindSimilarPhotosAsync(nextVideo, token);
        Assert.Single((await host.FindSimilarPhotosAsync(photo, token)).Matches);
        File.Delete(nextPoster);
        Assert.Equal(PhotoHashSearchStatus.NoPoster, (await host.FindSimilarPhotosAsync(nextVideo, token)).Status);
        Assert.Empty((await host.FindSimilarPhotosAsync(photo, token)).Matches);
        Assert.False(File.Exists(nextPoster));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BooruPosterOpenFailsClosedAfterRatingOrAssetRelink(bool rating)
    {
        using TempDirectory profile = new();
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        await host.StartAsync().WaitAsync(token);
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", "Verified video bytes"u8.ToArray(), token);
        string poster = PosterPath(profile.Path, video);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, Png, token);

        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        int opens = 0;
        host.PhotoPosterOpenedForTests = _ => Interlocked.Increment(ref opens);
        host.BeforePhotoPosterForTests = (_, cancellation) =>
        {
            if (rating)
                catalog.UpsertPost(new("danbooru", "101", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
                    DateTimeOffset.UtcNow, cancellation);
            else
                catalog.LinkLocalAsset("danbooru", "101", "different-asset", Path.Combine(profile.Path, "different.webm"), cancellation);
            return Task.CompletedTask;
        };
        if (rating) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.FindSimilarPhotosAsync(video, token));
        else Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(video, token)).Status);
        Assert.Equal(0, Volatile.Read(ref opens));
        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(video, token)).Status);
    }

    [Fact]
    public async Task IdlePassSkipsUnchangedPostersAndResumesAfterCacheMutations()
    {
        using TempDirectory profile = new();
        using SemaphoreSlim finished = new(0, 1);
        using SemaphoreSlim next = new(0, 1);
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path, startupSeconds: 0);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        CancellationToken token = deadline.Token;
        await host.StartAsync().WaitAsync(token);
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", "Verified video bytes"u8.ToArray(), token);
        MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(video.Directory!, token);
        MediaAssetReference asset = Assert.IsType<MediaAssetReference>(manifest.FindById(video.AssetId!));
        string cache = SavedPhotoPoster.CacheDirectory(profile.Path);
        string poster = PosterPath(profile.Path, video);
        int probes = 0, opens = 0;
        host.PhotoPosterProbingForTests = () => Interlocked.Increment(ref probes);
        host.PhotoPosterOpenedForTests = _ => Interlocked.Increment(ref opens);
        host.AfterPhotoBackgroundPassForTests = cancellation =>
        {
            finished.Release();
            return next.WaitAsync(cancellation);
        };
        host.SetWindowHiddenInTray(false);

        await finished.WaitAsync(token);
        Assert.False(Directory.Exists(cache));
        Assert.Equal(0, Volatile.Read(ref probes));
        Assert.Equal(0, Volatile.Read(ref opens));

        await PublishAsync(Png);
        await NextPassAsync();
        Assert.Equal(1, Volatile.Read(ref probes));
        Assert.Equal(1, Volatile.Read(ref opens));

        await NextPassAsync();
        Assert.Equal(1, Volatile.Read(ref probes));
        Assert.Equal(1, Volatile.Read(ref opens));

        using SKBitmap bitmap = new(16, 16);
        bitmap.Erase(SKColors.Red);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        await File.AppendAllTextAsync(poster, "invalid trailer", token);
        await PublishAsync(encoded.ToArray());
        await NextPassAsync();
        Assert.Equal(2, Volatile.Read(ref probes));
        Assert.Equal(2, Volatile.Read(ref opens));

        VideoPosterCache.Trim(cache, incomingBytes: 0, maximumBytes: 1, maximumFiles: 1);
        Assert.False(File.Exists(poster));
        await NextPassAsync();
        Assert.Equal(3, Volatile.Read(ref probes));
        Assert.Equal(2, Volatile.Read(ref opens));

        await NextPassAsync();
        Assert.Equal(3, Volatile.Read(ref probes));
        Assert.Equal(2, Volatile.Read(ref opens));

        async Task PublishAsync(byte[] png)
        {
            VideoPosterCacheTestSeam seam = new()
            {
                Decoder = (verified, _) =>
                {
                    verified.Dispose();
                    return Task.FromResult(png);
                }
            };
            Assert.Equal(png, await VideoPosterCache.GetPngAsync(manifest, asset, cache, token, testSeam: seam));
        }

        async Task NextPassAsync()
        {
            next.Release();
            await finished.WaitAsync(token);
        }
    }

    private static DesktopSessionHost OpenVideoProfile(string profile, bool videoPosters = true,
        int startupSeconds = Config.PhotoHashStartupDefault)
    {
        new Config
        {
            DownloadPath = Path.Combine(profile, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
            PhotoHashVideoPostersEnabled = videoPosters, PhotoHashDistance = 64, BackgroundProfileEnabled = true,
            PhotoHashStartupSeconds = startupSeconds
        }.SaveConfig(profile);
        SeedGeneralContentProfile(profile);
        DesktopSessionHost host = Open(profile);
        host.SetWindowHiddenInTray(true);
        return host;
    }

    private static string PosterPath(string profile, MediaLibraryEntry video) =>
        Path.Combine(profile, "cache", VideoPosterCache.DirectoryName, video.Sha256 + ".png");

    private static void SeedGeneralContentProfile(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        lease.Admission.CompleteStartup();
        BooruContentProfileStore store = new(lease);
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        store.SaveAdmitted(new(BooruPostClaimRating.General, string.Empty, []), store.Load().Revision, writer);
    }

    [Fact]
    public void PosterProbeRejectsLinkedFilesAndCacheDirectories()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        using TempDirectory profile = new();
        using TempDirectory elsewhere = new();
        string sha = new('a', 64);
        string name = sha + ".png";
        string foreign = Path.Combine(elsewhere.Path, name);
        File.WriteAllBytes(foreign, Png);
        string cache = Path.Combine(profile.Path, "cache", VideoPosterCache.DirectoryName);
        Directory.CreateDirectory(cache);
        string poster = Path.Combine(cache, name);
        File.CreateSymbolicLink(poster, foreign);
        Assert.Null(SavedPhotoPoster.Probe(profile.Path, sha));
        File.Delete(poster);
        Directory.Delete(cache);
        Directory.CreateSymbolicLink(cache, elsewhere.Path);
        Assert.Null(SavedPhotoPoster.Probe(profile.Path, sha));
    }

    private static async Task<MediaLibraryEntry> SeedBooruMediaAsync(DesktopSessionHost host, string id, string name, byte[] bytes, CancellationToken token)
    {
        Assert.Equal(DesktopSessionState.Ready, host.State);
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using MemoryStream input = new(bytes);
        MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(Path.Combine(host.Config.DownloadPath, id), name,
            BooruMediaIdentity.MediaIdentifier(id), name, input, sha, bytes.Length, token);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"), DateTimeOffset.UtcNow, token);
        catalog.LinkLocalAsset("danbooru", id, result.AssetId!, result.Path, token);
        var (entries, _) = await BooruMediaProjection.EntriesAsync(host.ReadBooruCatalog()!, host.OpenMediaManifestAsync, token);
        MediaLibraryEntry entry = Assert.Single(entries, entry => entry.BooruPostId == id);
        Assert.Equal(result.AssetId, entry.AssetId);
        Assert.Equal(sha, entry.Sha256);
        Assert.True(host.ReadLocalMediaBoundary().Allows(entry));
        return entry;
    }

    [Fact]
    public async Task ObservedPageRevokesContentEvenWithPhotoHashDisabled()
    {
        using TempDirectory profile = new();
        new Config { DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(DesktopSessionState.Ready, host.State);
        Assert.False(host.Config.PhotoHashEnabled);

        long before = host.PhotoHashContentGeneration;
        int notifications = 0;
        host.PhotoHashContentChanged += () => Interlocked.Increment(ref notifications);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        using IDisposable page = catalog.HoldObservedPage([new("danbooru", "102", BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.Explicit, RawRating: "e")]);
        Assert.True(host.PhotoHashContentGeneration > before);
        Assert.Equal(1, Volatile.Read(ref notifications));
        Assert.False(File.Exists(Path.Combine(profile.Path, PerceptualHashStore.FileName)));
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("rating")]
    [InlineData("observed-page")]
    public async Task AContentChangeRevokesPriorHitsAndCancelsAWaitingOriginalOpen(string change)
    {
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        new Config
        {
            DownloadPath = downloads, SaveUrlsOnExit = false, PhotoHashEnabled = true, BackgroundProfileEnabled = true
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        // The startup grace keeps background indexing out of this foreground memo/revocation test.
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(DesktopSessionState.Ready, host.State);

        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        SetCeiling(change == "profile" ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General);
        await SeedAsync("101", BooruPostClaimRating.General);
        await SeedAsync("102", change == "profile" ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General);

        var (entries, _) = await BooruMediaProjection.EntriesAsync(host.ReadBooruCatalog()!, host.OpenMediaManifestAsync);
        MediaLibraryEntry source = Assert.Single(entries, entry => entry.BooruPostId == "101");
        MediaLibraryEntry target = Assert.Single(entries, entry => entry.BooruPostId == "102");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        long reserved = 0;
        host.PhotoReadReservedForTests = count => Interlocked.Add(ref reserved, count);
        PhotoHashSearchResult visible = await host.FindSimilarPhotosAsync(source, deadline.Token);
        PhotoHashMatch match = Assert.Single(visible.Matches);
        Assert.Equal(0, match.Distance);
        Assert.Equal("102", match.Entry.BooruPostId);
        long cold = Interlocked.Read(ref reserved);
        Assert.True(cold > 2 * Png.Length); // two SHA verifications plus the decoder's reads
        PhotoHashSearchResult warm = await host.FindSimilarPhotosAsync(source, deadline.Token);
        Assert.Equal(0, Assert.Single(warm.Matches).Distance);
        if (OperatingSystem.IsLinux()) Assert.Equal(cold, Interlocked.Read(ref reserved));

        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource withdrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int opens = 0;
        // Model the open dialog's subscription: it keeps its displayed hit until the session withdraws it.
        IReadOnlyList<PhotoHashMatch> displayed = visible.Matches;
        host.PhotoHashContentChanged += () =>
        {
            displayed = [];
            withdrawn.TrySetResult();
        };
        host.BeforePhotoOriginalForTests = async (entry, token) =>
        {
            if (entry.BooruPostId != "102") return;
            waiting.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        host.PhotoOriginalOpenedForTests = entry => { if (entry.BooruPostId == "102") Interlocked.Increment(ref opens); };

        Task<PhotoHashSearchResult> pending = host.FindSimilarPhotosAsync(target, deadline.Token);
        try
        {
            await waiting.Task.WaitAsync(deadline.Token);
            using IDisposable? page = change == "observed-page"
                ? catalog.HoldObservedPage([new("danbooru", "102", BooruPostClaimPresence.Rating,
                    Rating: BooruPostClaimRating.Explicit, RawRating: "e")])
                : null;
            if (change == "rating") SetRating("102", BooruPostClaimRating.Explicit);
            if (change == "profile") SetCeiling(BooruPostClaimRating.General);
            if (page != null) Assert.True(withdrawn.Task.IsCompletedSuccessfully); // no catalog write or page disposal yet
            await withdrawn.Task.WaitAsync(deadline.Token);
            Assert.Empty(displayed);
            Assert.NotEqual(visible.ContentGeneration, host.PhotoHashContentGeneration);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(0, Volatile.Read(ref opens));

            PhotoHashSearchResult blocked = await host.FindSimilarPhotosAsync(target, deadline.Token);
            Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, blocked.Status);
            Assert.Empty(blocked.Matches);
            PhotoHashSearchResult filtered = await host.FindSimilarPhotosAsync(source, deadline.Token);
            Assert.Empty(filtered.Matches);
            Assert.Equal(0, filtered.IndexedCount);
            Assert.Equal(0, filtered.EligibleCount);
            Assert.Equal(0, Volatile.Read(ref opens));
        }
        finally { release.TrySetResult(); }

        async Task SeedAsync(string id, BooruPostClaimRating rating)
        {
            using MemoryStream image = new(Png);
            MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(Path.Combine(downloads, id), "original.png",
                BooruMediaIdentity.MediaIdentifier(id), "original.png", image, Convert.ToHexStringLower(SHA256.HashData(Png)),
                Png.Length, CancellationToken.None);
            SetRating(id, rating);
            catalog.LinkLocalAsset("danbooru", id, result.AssetId!, result.Path);
        }

        void SetRating(string id, BooruPostClaimRating rating) => catalog.UpsertPost(
            new("danbooru", id, BooruPostClaimPresence.Rating, Rating: rating,
                RawRating: rating == BooruPostClaimRating.General ? "g" : "e"), DateTimeOffset.UtcNow);

        void SetCeiling(BooruPostClaimRating ceiling)
        {
            ProfileLease lease = host.ProfileLeaseForTests;
            BooruContentProfileStore store = new(lease);
            using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
            host.LocalMediaContent.Publish(store.SaveAdmitted(new(ceiling, string.Empty, []), store.Load().Revision, writer));
        }
    }

    [Fact]
    public async Task UserActivityReleasesBackgroundPixelsForAWaitingThumbnail()
    {
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        new Config
        {
            DownloadPath = downloads, SaveUrlsOnExit = false, PhotoHashEnabled = true, BackgroundProfileEnabled = true,
            PhotoHashStartupSeconds = 0
        }.SaveConfig(profile.Path);
        SeedGeneralContentProfile(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        await host.StartAsync().WaitAsync(deadline.Token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        MediaLibraryEntry source = await SeedBooruMediaAsync(host, "101", "original.png", Png, deadline.Token);

        TaskCompletionSource<(MediaLibraryEntry Entry, CancellationToken Token)> admitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AfterBackgroundPhotoPixelAdmissionForTests = (entry, token) =>
        {
            admitted.TrySetResult((entry, token));
            return release.Task.WaitAsync(token);
        };
        host.SetWindowHiddenInTray(false);
        try
        {
            var (entry, background) = await admitted.Task.WaitAsync(deadline.Token);
            Assert.Equal(source.AssetId, entry.AssetId);
            PixelDecodeAdmission pixels = PixelDecodeAdmission.Shared;
            Task<IDisposable> thumbnail = pixels.AcquireAsync(pixels.BudgetBytes, deadline.Token);
            Assert.False(thumbnail.IsCompleted);
            host.NoteFolderSourceActivity();
            using IDisposable lease = await thumbnail;
            Assert.True(background.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task StartupGraceDefersBothCacheAndLibraryButNotAnExplicitSearch()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 100);
        await using DesktopSessionHost host = Open(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        TaskCompletionSource background = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoSnapshotBuildingForTests = () => background.TrySetResult();
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 2, deadline.Token);
        Task startupQuiet = Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
        Assert.Same(startupQuiet, await Task.WhenAny(startupQuiet, background.Task));
        string cache = Path.Combine(profile.Path, PerceptualHashStore.FileName);
        Assert.False(File.Exists(cache));

        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Indexing, result.Status);
        Assert.True(File.Exists(cache));
        Assert.True(background.Task.IsCompletedSuccessfully);

        TaskCompletionSource tray = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disabled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoCachesDroppedForTests = dropStore => (dropStore ? disabled : tray).TrySetResult();
        host.SetWindowHiddenInTray(true);
        await tray.Task.WaitAsync(deadline.Token);
        Config settings = host.Config.Clone();
        settings.PhotoHashEnabled = false;
        await host.ApplySettingsAsync(settings).WaitAsync(deadline.Token);
        await disabled.Task.WaitAsync(deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Disabled, (await host.FindSimilarPhotosAsync(entries[0], deadline.Token)).Status);
        Assert.True(File.Exists(cache)); // RAM eviction must not delete committed hashes.
    }

    [Fact]
    public async Task ReplacingTheSourceDuringAColdBuildDoesNotRestartTheSnapshot()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 10);
        await using DesktopSessionHost host = Open(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        using var firstSource = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 3, deadline.Token);
        TaskCompletionSource building = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int builds = 0;
        host.BeforePhotoSnapshotBuildForTests = token =>
        {
            Interlocked.Increment(ref builds);
            building.TrySetResult();
            return release.Task.WaitAsync(token);
        };

        Task<PhotoHashSearchResult> old = host.FindSimilarPhotosAsync(entries[0], firstSource.Token);
        try
        {
            await building.Task.WaitAsync(deadline.Token);
            await firstSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(TimeSpan.FromSeconds(5)));
            var latest = host.FindSimilarPhotosAsync(entries[1], deadline.Token);
            release.TrySetResult();
            Assert.Equal(PhotoHashSearchStatus.Indexing, (await latest).Status);
            var next = await host.FindSimilarPhotosAsync(entries[2], deadline.Token);
            Assert.Equal(entries[1].AssetId, Assert.Single(next.Matches).Entry.AssetId);
            Assert.Equal(1, Volatile.Read(ref builds));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task UnhashedForegroundSourceWaitsForTheBackgroundPixelReservation()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false,
            PhotoHashEnabled = true, BackgroundProfileEnabled = true, PhotoHashStartupSeconds = 0, PhotoHashDecodeMiB = 8
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        // PNG needs a source-sized buffer. Each original fits in 8 MiB, but two decoded buffers do not.
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 2, deadline.Token, side: 1100);
        TaskCompletionSource<MediaLibraryEntry> background = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> foreground = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AfterBackgroundPhotoPixelAdmissionForTests = (entry, token) =>
        {
            background.TrySetResult(entry);
            return release.Task.WaitAsync(token);
        };
        host.PhotoForegroundPixelAdmissionForTests = immediate => foreground.TrySetResult(immediate);
        host.SetWindowHiddenInTray(false);

        try
        {
            MediaLibraryEntry active = await background.Task.WaitAsync(deadline.Token);
            MediaLibraryEntry unhashed = Assert.Single(entries, entry => entry.AssetId != active.AssetId);
            Task<PhotoHashSearchResult> search = host.FindSimilarPhotosAsync(unhashed, deadline.Token);
            Assert.False(await foreground.Task.WaitAsync(deadline.Token));
            Assert.False(search.IsCompleted);
            release.TrySetResult();
            PhotoHashSearchResult result = await search;
            Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
            Assert.Equal(1, result.EligibleCount);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task WarmSourceChangesFinishWhileTheIndexerKeepsItsPassAndCommitsProgress()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 10, startupSeconds: 0);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 6, deadline.Token);
        await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        await host.FindSimilarPhotosAsync(entries[1], deadline.Token);

        TaskCompletionSource<CancellationToken> background = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AfterBackgroundPhotoPixelAdmissionForTests = (_, token) =>
        {
            background.TrySetResult(token);
            return release.Task.WaitAsync(token);
        };
        host.PhotoBackgroundPassFinishedForTests = () => finished.TrySetResult();
        host.SetWindowHiddenInTray(false);

        try
        {
            CancellationToken pass = await background.Task.WaitAsync(deadline.Token);
            for (int i = 0; i < 8; i++)
            {
                var result = await host.FindSimilarPhotosAsync(entries[i % 2], deadline.Token);
                Assert.Equal(PhotoHashSearchStatus.Indexing, result.Status);
                Assert.Equal(1, result.IndexedCount);
                Assert.Equal(entries[1 - i % 2].AssetId, Assert.Single(result.Matches).Entry.AssetId);
                Assert.False(pass.IsCancellationRequested);
            }
            release.TrySetResult();
            await finished.Task.WaitAsync(deadline.Token);
            var indexed = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
            Assert.Equal(PhotoHashSearchStatus.Ready, indexed.Status);
            Assert.Equal(entries.Length - 1, indexed.IndexedCount);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ANewBackgroundPassDoesNotReopenACorruptOccurrenceUntilItsIdentityChanges()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false,
            PhotoHashEnabled = true, BackgroundProfileEnabled = true, PhotoHashStartupSeconds = 0
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 2, deadline.Token);
        MediaLibraryEntry corrupt = entries[0];
        MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(corrupt.Directory!, deadline.Token);
        MediaAssetReference asset = Assert.IsType<MediaAssetReference>(manifest.FindById(corrupt.AssetId!));
        byte[] original = await File.ReadAllBytesAsync(asset.Path, deadline.Token);
        await File.WriteAllBytesAsync(asset.Path, new byte[original.Length], deadline.Token);

        int opens = 0;
        TaskCompletionSource repaired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoOriginalOpenedForTests = entry =>
        {
            if (entry.AssetId == corrupt.AssetId && Interlocked.Increment(ref opens) == 2) repaired.TrySetResult();
        };
        TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoBackgroundPassFinishedForTests = () => Volatile.Read(ref pass).TrySetResult();
        host.SetWindowHiddenInTray(false);
        await pass.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, Volatile.Read(ref opens));

        Volatile.Write(ref pass, new(TaskCreationOptions.RunContinuationsAsynchronously));
        host.FolderHashingPaused = true;
        host.FolderHashingPaused = false;
        await pass.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, Volatile.Read(ref opens));

        // Atomic replacement gives a different identity even on coarse-timestamp filesystems.
        string replacement = asset.Path + ".repaired";
        await File.WriteAllBytesAsync(replacement, original, deadline.Token);
        File.Move(replacement, asset.Path, overwrite: true);
        host.FolderHashingPaused = true;
        host.FolderHashingPaused = false;
        await repaired.Task.WaitAsync(deadline.Token);
    }

    [Fact]
    public async Task BackgroundPassRetriesAfterATransientLibraryReadFailure()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 100, startupSeconds: 0,
            passIntervalSeconds: Config.PhotoHashPassIntervalSecondsMinimum);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 2, deadline.Token);

        int builds = 0, passes = 0;
        TaskCompletionSource retried = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoSnapshotBuildingForTests = () =>
        {
            if (Interlocked.Increment(ref builds) == 1) throw new IOException("Temporary library read failure.");
        };
        host.PhotoBackgroundPassFinishedForTests = () =>
        {
            if (Interlocked.Increment(ref passes) == 2) retried.TrySetResult();
        };

        host.SetWindowHiddenInTray(false);
        await retried.Task.WaitAsync(deadline.Token);
        Assert.True(Volatile.Read(ref builds) >= 2);
        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, result.Status);
        Assert.Equal(entries[1].AssetId, Assert.Single(result.Matches).Entry.AssetId);
    }

    [Fact]
    public async Task RefreshWithMissingHashesRetriesAnUnchangedOccurrenceAfterAReadError()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 100, startupSeconds: 0);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 2, deadline.Token);

        int opens = 0;
        host.PhotoOriginalOpenedForTests = entry =>
        {
            if (entry.AssetId == entries[1].AssetId && Interlocked.Increment(ref opens) == 1)
                throw new IOException("Temporary original read failure.");
        };
        TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoBackgroundPassFinishedForTests = () => Volatile.Read(ref pass).TrySetResult();
        host.SetWindowHiddenInTray(false);
        await pass.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, Volatile.Read(ref opens));

        Volatile.Write(ref pass, new(TaskCreationOptions.RunContinuationsAsynchronously));
        PhotoHashSearchResult partial = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Indexing, partial.Status);
        Assert.Empty(partial.Matches);
        await pass.Task.WaitAsync(deadline.Token);
        PhotoHashSearchResult complete = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, complete.Status);
        Assert.Equal(entries[1].AssetId, Assert.Single(complete.Matches).Entry.AssetId);
        Assert.True(Volatile.Read(ref opens) >= 2);
    }

    [Fact]
    public async Task ASharedImportManifestIsParsedOnceAndAChangedIdentityCannotVerifyAnOldView()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 100);
        await using DesktopSessionHost host = Open(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 12, deadline.Token);

        int parses = 0, builds = 0;
        host.PhotoManifestParsingForTests = () => Interlocked.Increment(ref parses);
        host.PhotoSnapshotBuildingForTests = () => Interlocked.Increment(ref builds);
        foreach (MediaLibraryEntry entry in entries)
        {
            PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(entry, deadline.Token);
            Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
        }
        Assert.Equal(1, parses);
        int priorBuilds = builds;
        PhotoHashSearchResult warm = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, warm.Status);
        Assert.Equal(11, warm.Matches.Count);
        Assert.Equal(priorBuilds, builds);
        Assert.Equal(1, parses);

        string manifest = Path.Combine(entries[0].Directory!, MediaStore.ManifestFileName);
        host.BeforePhotoOriginalForTests = (_, token) => File.AppendAllTextAsync(manifest, "\n", token);
        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(entries[0], deadline.Token)).Status);
        host.BeforePhotoOriginalForTests = null;
        Assert.Equal(PhotoHashSearchStatus.Ready, (await host.FindSimilarPhotosAsync(entries[0], deadline.Token)).Status);
        Assert.Equal(priorBuilds + 1, builds);
        Assert.Equal(2, parses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResultLimitCountsVerifiedHitsRatherThanDeletedOrReplacedCandidates(bool replace)
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 1);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        MediaLibraryEntry[] entries = await ImportPhotosAsync(host, source.Path, count: 3, deadline.Token);
        foreach (MediaLibraryEntry entry in entries) await host.FindSimilarPhotosAsync(entry, deadline.Token);

        PhotoHashSearchResult before = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, before.Status);
        MediaLibraryEntry first = Assert.Single(before.Matches).Entry;
        MediaLibraryEntry next = Assert.Single(entries, entry => entry.AssetId != first.AssetId && entry.AssetId != entries[0].AssetId);
        MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(first.Directory!, deadline.Token);
        MediaAssetReference stale = Assert.IsType<MediaAssetReference>(manifest.FindById(first.AssetId!));
        if (replace)
        {
            string replacement = stale.Path + ".replacement";
            await File.WriteAllBytesAsync(replacement, new byte[checked((int)stale.Length)], deadline.Token);
            File.Move(replacement, stale.Path, overwrite: true);
        }
        else File.Delete(stale.Path);

        PhotoHashSearchResult after = await host.FindSimilarPhotosAsync(entries[0], deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, after.Status);
        Assert.Equal(before.IndexedCount, after.IndexedCount);
        Assert.Equal(next.AssetId, Assert.Single(after.Matches).Entry.AssetId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASourceThatCannotBeIndexedDoesNotReportIndexing(bool fillDatabase)
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        const int cacheMiB = 8;
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
            BackgroundProfileEnabled = true, PhotoHashCacheMiB = cacheMiB, PhotoHashMegapixels = 1
        }.SaveConfig(profile.Path);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        if (fillDatabase)
        {
            Assert.True(new PerceptualHashStore(profile.Path, cacheMiB).Initialize(deadline.Token));
            using SqliteConnection connection = new(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(profile.Path, PerceptualHashStore.FileName), Pooling = false
            }.ToString());
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            // Make the first source insert require more pages than the real cache limit permits.
            command.CommandText = $"""
                CREATE TABLE padding (data BLOB);
                CREATE TRIGGER fill_on_insert BEFORE INSERT ON photo_hashes BEGIN
                    INSERT INTO padding VALUES (zeroblob({(cacheMiB + 1) * 1048576}));
                END;
                """;
            command.ExecuteNonQuery();
        }

        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        MediaLibraryEntry origin = Assert.Single(await ImportPhotosAsync(host, source.Path, count: 1, deadline.Token,
            side: fillDatabase ? 32 : 1024));
        if (!fillDatabase)
        {
            // Fill the negative cache after its policy has been initialized, without decoding files.
            host.BeforePhotoOriginalForTests = (_, _) =>
            {
                var field = typeof(DesktopSessionHost).GetField("_photoSkipped", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var memo = Assert.IsType<BoundedPhotoSkipMemo>(field.GetValue(host));
                for (int i = 0; i < memo.Capacity; ++i)
                    memo.Add(new(i.ToString("x64", CultureInfo.InvariantCulture), origin.Length!.Value));
                Assert.Equal(memo.Capacity, memo.Count);
                Assert.False(memo.Contains(new(origin.Sha256!, origin.Length!.Value)));
                return Task.CompletedTask;
            };
        }

        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(origin, deadline.Token);
        Assert.Equal(fillDatabase ? PhotoHashSearchStatus.IndexUnavailable : PhotoHashSearchStatus.SourceUnavailable, result.Status);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public async Task LivePhotosInAThreadWithTrashedSiblingsStayIndexedAndSearchable()
    {
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        Directory.CreateDirectory(profile);
        new Config
        {
            DownloadPath = downloads, SaveUrlsOnExit = false, PhotoHashEnabled = true,
            BackgroundProfileEnabled = true, PhotoHashDistance = 12, PhotoHashStartupSeconds = 0
        }.SaveConfig(profile);
        ResourceId thread = new("4chan", "an", "5176115");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);

        byte[] henry = PatternJpeg(128, 128);
        byte[] henrySmall = PatternJpeg(64, 64);
        byte[] siblingToTrash = PatternJpeg(96, 96);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset("1796943740279614", "original", "Henry.jpg", "1796943740279614.jpg", henry),
            new ArchiveCleanupFixtures.Asset("1796943740279615", "original", "henry-small.jpg", "1796943740279615.jpg", henrySmall),
            new ArchiveCleanupFixtures.Asset("1796943740279616", "original", "trashed.jpg", "1796943740279616.jpg", siblingToTrash));
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        await using (ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease))
        {
            CapturedPost[] posts =
            [
                new("5180506", 1, PostFieldPresence.All, Html: "Henry turned 13 today!",
                    Attachments: [new(0, "1796943740279614", Url: "https://offline.invalid/Henry.jpg", OriginalFileName: "Henry.jpg",
                        PlannedPath: Path.Combine(directory, "Henry.jpg"), ExpectedSize: henry.Length,
                        ExpectedMd5: Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(henry)))]),
                new("5180507", 2, PostFieldPresence.All, Html: "Smaller copy",
                    Attachments: [new(0, "1796943740279615", Url: "https://offline.invalid/henry-small.jpg", OriginalFileName: "henry-small.jpg",
                        PlannedPath: Path.Combine(directory, "henry-small.jpg"), ExpectedSize: henrySmall.Length,
                        ExpectedMd5: Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(henrySmall)))]),
                new("5180508", 3, PostFieldPresence.All, Html: "Removed copy",
                    Attachments: [new(0, "1796943740279616", Url: "https://offline.invalid/trashed.jpg", OriginalFileName: "trashed.jpg",
                        PlannedPath: Path.Combine(directory, "trashed.jpg"), ExpectedSize: siblingToTrash.Length,
                        ExpectedMd5: Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(siblingToTrash)))])
            ];
            await catalog.CapturePreservingRevisionsAsync(new(thread, "https://offline.invalid/5176115",
                "/kot/ - Cat General", MeowChan.Interfaces.ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory, posts));
            await catalog.RegisterThreadAsync(new(thread, "https://offline.invalid/5176115",
                "/kot/ - Cat General", directory, true, MeowChan.Interfaces.ThreadSourceState.Archived));
        }

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        await using DesktopSessionHost host = Open(profile);
        host.SetWindowHiddenInTray(true);
        await host.StartAsync().WaitAsync(deadline.Token);
        Assert.Equal(DesktopSessionState.Ready, host.State);

        MediaLibrarySnapshot beforeTrash = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync,
            MediaAssetReader.OpenAsync, cancellationToken: deadline.Token);
        MediaLibraryEntry trashedEntry = Assert.Single(beforeTrash.Entries, entry => entry.Name == "trashed.jpg");
        MediaLibraryEntry henryEntry = Assert.Single(beforeTrash.Entries, entry => entry.Name == "Henry.jpg");
        var preview = await host.PrepareLegacyTrashAsync(trashedEntry, deadline.Token);
        await host.ParkLegacyTrashAsync(preview, deadline.Token);

        TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoBackgroundPassFinishedForTests = () => pass.TrySetResult();
        host.SetPhotoIndexRequested(true);
        host.SetWindowHiddenInTray(false);
        await pass.Task.WaitAsync(deadline.Token);

        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(henryEntry, deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, result.Status);
        Assert.Equal(1, result.EligibleCount);
        Assert.Equal(1, result.IndexedCount);
        Assert.Equal(0, result.SkippedCount);
        PhotoHashMatch match = Assert.Single(result.Matches);
        Assert.Equal("henry-small.jpg", match.Entry.Name);

        PhotoHashSearchResult trashedSearch = await host.FindSimilarPhotosAsync(trashedEntry, deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, trashedSearch.Status);
    }

    [Fact]
    public async Task UnprocessableAndCorruptPhotosAreSkippedWithoutStallingIndexProgress()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
            BackgroundProfileEnabled = true, PhotoHashDistance = 16, PhotoHashStartupSeconds = 0, PhotoHashMegapixels = 1
        }.SaveConfig(profile.Path);

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        await host.StartAsync().WaitAsync(deadline.Token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        host.ManualImportFreeSpaceForTests = _ => null;

        await File.WriteAllBytesAsync(Path.Combine(source.Path, "01-valid-a.jpg"), PatternJpeg(128, 128), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "02-valid-b.jpg"), PatternJpeg(64, 64), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "03-animated.gif"),
            Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "04-oversized.png"), SolidPng(1100, 1100), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "05-corrupt.jpg"), PatternJpeg(96, 96), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "06-missing.jpg"), PatternJpeg(80, 80), deadline.Token);

        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source.Path]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, deadline.Token);
        Assert.Equal(6, plan.Count(ManualImportDisposition.New));
        await host.RunManualImportAsync(plan, new("Mixed", []), null, deadline.Token);

        MediaLibrarySnapshot library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, host.OpenMediaManifestAsync,
            cancellationToken: deadline.Token, readImportCatalog: host.ReadManualImportCatalog);
        MediaLibraryEntry validA = Assert.Single(library.Entries, e => e.Name == "01-valid-a.jpg");
        MediaLibraryEntry validB = Assert.Single(library.Entries, e => e.Name == "02-valid-b.jpg");
        MediaLibraryEntry gif = Assert.Single(library.Entries, e => e.Name == "03-animated.gif");
        MediaLibraryEntry corrupt = Assert.Single(library.Entries, e => e.Name == "05-corrupt.jpg");
        MediaLibraryEntry missing = Assert.Single(library.Entries, e => e.Name == "06-missing.jpg");

        MediaAssetSnapshot manifest = await host.OpenMediaManifestAsync(corrupt.Directory!, deadline.Token);
        MediaAssetReference corruptAsset = Assert.IsType<MediaAssetReference>(manifest.FindById(corrupt.AssetId!));
        await File.WriteAllBytesAsync(corruptAsset.Path, new byte[checked((int)corruptAsset.Length)], deadline.Token);
        MediaAssetReference missingAsset = Assert.IsType<MediaAssetReference>(manifest.FindById(missing.AssetId!));
        File.Delete(missingAsset.Path);

        long revisionBefore = host.PhotoIndexRevision;
        TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoBackgroundPassFinishedForTests = () => pass.TrySetResult();
        host.SetPhotoIndexRequested(true);
        host.SetWindowHiddenInTray(false);
        await pass.Task.WaitAsync(deadline.Token);

        Assert.True(host.PhotoIndexRevision > revisionBefore, "Indexing skipped/failed and valid photos must advance PhotoIndexRevision.");
        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(validA, deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, result.Status);
        Assert.Equal(5, result.EligibleCount);
        Assert.Equal(1, result.IndexedCount);
        Assert.Equal(4, result.SkippedCount);
        Assert.Equal(validB.AssetId, Assert.Single(result.Matches).Entry.AssetId);

        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(gif, deadline.Token)).Status);
        Assert.Equal(PhotoHashSearchStatus.SourceUnavailable, (await host.FindSimilarPhotosAsync(corrupt, deadline.Token)).Status);
    }

    [Fact]
    public async Task OversizedAndUnadmittedPhotosAreCountedAsSkippedInsteadOfCompleted()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
            BackgroundProfileEnabled = true, PhotoHashDistance = 16, PhotoHashStartupSeconds = 0,
            PhotoHashFileMiB = 1
        }.SaveConfig(profile.Path);

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        await host.StartAsync().WaitAsync(deadline.Token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        host.ManualImportFreeSpaceForTests = _ => null;

        await File.WriteAllBytesAsync(Path.Combine(source.Path, "01-small-a.jpg"), PatternJpeg(128, 128), deadline.Token);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "02-small-b.jpg"), PatternJpeg(64, 64), deadline.Token);
        // Exceeds PhotoHashFileMiB = 1 (1_048_576 bytes).
        byte[] oversized = new byte[1_200_000];
        PatternJpeg(64, 64).CopyTo(oversized, 0);
        await File.WriteAllBytesAsync(Path.Combine(source.Path, "03-over-file-limit.jpg"), oversized, deadline.Token);

        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source.Path]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, deadline.Token);
        Assert.Equal(3, plan.Count(ManualImportDisposition.New));
        await host.RunManualImportAsync(plan, new("Oversized", []), null, deadline.Token);

        MediaLibrarySnapshot library = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, host.OpenMediaManifestAsync,
            cancellationToken: deadline.Token, readImportCatalog: host.ReadManualImportCatalog);
        MediaLibraryEntry smallA = Assert.Single(library.Entries, e => e.Name == "01-small-a.jpg");
        MediaLibraryEntry smallB = Assert.Single(library.Entries, e => e.Name == "02-small-b.jpg");

        TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PhotoBackgroundPassFinishedForTests = () => pass.TrySetResult();
        host.SetPhotoIndexRequested(true);
        host.SetWindowHiddenInTray(false);
        await pass.Task.WaitAsync(deadline.Token);

        PhotoHashSearchResult result = await host.FindSimilarPhotosAsync(smallA, deadline.Token);
        Assert.Equal(PhotoHashSearchStatus.Ready, result.Status);
        Assert.Equal(2, result.EligibleCount);
        Assert.Equal(1, result.IndexedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Equal(smallB.AssetId, Assert.Single(result.Matches).Entry.AssetId);

        // Projection-level check: an unadmitted folder (generation == null) and oversized photos are counted as skipped,
        // while an identical copy that IS admitted in another folder is not double-counted.
        using PhotoLibraryProjection projection = new(1024 * 1024);
        MediaLibraryEntry origin = QuickTagSurfaceTests.Entry("1", 'a') with
        {
            Directory = "/admitted", AssetId = "origin", Length = 100, Thread = new("4chan", "an", "1")
        };
        MediaLibraryEntry admittedCopy = QuickTagSurfaceTests.Entry("2", 'b') with
        {
            Directory = "/admitted", AssetId = "admitted-b", Length = 200, Thread = new("4chan", "an", "1")
        };
        MediaLibraryEntry unadmittedDuplicate = QuickTagSurfaceTests.Entry("3", 'b') with
        {
            Directory = "/unadmitted", AssetId = "unadmitted-b", Length = 200, Thread = new("4chan", "an", "2")
        };
        MediaLibraryEntry unadmittedOnly = QuickTagSurfaceTests.Entry("4", 'c') with
        {
            Directory = "/unadmitted", AssetId = "unadmitted-c", Length = 300, Thread = new("4chan", "an", "2")
        };
        MediaLibraryEntry tooLarge = QuickTagSurfaceTests.Entry("5", 'd') with
        {
            Directory = "/admitted", AssetId = "too-large", Length = 2 * 1024 * 1024, Thread = new("4chan", "an", "1")
        };
        projection.Add(origin);
        projection.Add(admittedCopy);
        projection.Add(unadmittedDuplicate);
        projection.Add(unadmittedOnly);
        projection.Add(tooLarge);
        projection.AddManifest(new("/admitted", "gen-1"));
        projection.AddManifest(new("/unadmitted", null));
        projection.Seal();

        PhotoLibraryOccurrence originRow = Assert.IsType<PhotoLibraryOccurrence>(projection.Find(PhotoHashOccurrence.Of(origin)));
        // unadmittedOnly + tooLarge = 2 skipped (unadmittedDuplicate is admitted via /admitted).
        Assert.Equal(2, projection.CountSkippedPhotos(originRow.Row, deadline.Token));
    }

    private static byte[] PatternJpeg(int width, int height)
    {
        using SKBitmap bitmap = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        // Keep the same spatial detail at each resolution. A linear ramp leaves
        // most frequency coefficients dependent on JPEG rounding noise.
        Random random = new(42);
        SKColor[] cells = Enumerable.Range(0, 64)
            .Select(_ => new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)))
            .ToArray();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bitmap.SetPixel(x, y, cells[(y * 8 / height) * 8 + x * 8 / width]);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded.ToArray();
    }

    private static byte[] SolidPng(int width, int height)
    {
        using SKBitmap bitmap = new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.SteelBlue);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void ConfigureImportProfile(string profile, int maxResults, int startupSeconds = Config.PhotoHashStartupDefault,
        int passIntervalSeconds = Config.PhotoHashPassIntervalSecondsDefault) => new Config
    {
        DownloadPath = Path.Combine(profile, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
        BackgroundProfileEnabled = true, PhotoHashMaxResults = maxResults, PhotoHashDistance = 64, PhotoHashStartupSeconds = startupSeconds,
        PhotoHashPassIntervalSeconds = passIntervalSeconds
    }.SaveConfig(profile);

    internal static async Task<MediaLibraryEntry[]> ImportPhotosAsync(DesktopSessionHost host, string source, int count, CancellationToken token, int side = 32)
    {
        await host.StartAsync().WaitAsync(token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        host.ManualImportFreeSpaceForTests = _ => null;
        for (int i = 0; i < count; ++i)
        {
            using SKBitmap bitmap = new(side, side, SKColorType.Bgra8888, SKAlphaType.Premul);
            bitmap.Erase(new SKColor((byte)(i * 13), (byte)(i >> 8), (byte)(i >> 16)));
            using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(Path.Combine(source, $"{i:D2}.png"), encoded.ToArray(), token);
        }
        ManualImportPlan plan = await host.PlanManualImportAsync(new ManualImportRequest([source]),
            _ => Task.FromResult(ManualImportKnownMedia.Empty), null, token);
        Assert.Equal(count, plan.Count(ManualImportDisposition.New));
        await host.RunManualImportAsync(plan, new("Photos", []), null, token);
        MediaLibrarySnapshot snapshot = await MediaLibraryIndexBuilder.BuildAsync(host.OpenArchiveReaderAsync, host.OpenMediaManifestAsync,
            cancellationToken: token, readImportCatalog: host.ReadManualImportCatalog);
        MediaLibraryEntry[] entries = snapshot.Entries.Where(entry => entry.ImportItemId != null).ToArray();
        Assert.Equal(count, entries.Length);
        Assert.Single(entries.Select(entry => entry.Directory).Distinct());
        return entries;
    }

    internal static DesktopSessionHost Open(string path) => new(path, [],
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
}
