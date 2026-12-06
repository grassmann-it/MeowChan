using System.Security.Cryptography;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

public sealed class PhotoHashSessionTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");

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
        }

        PhotoHashSearchResult result = await search;
        Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
        Assert.Equal(new VideoPosterCoverage(1, 1, 0), result.VideoPosters);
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
        ProfileLease lease = host.ProfileLeaseForTests;
        BooruContentProfileStore content = new(lease);
        using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter(token))
            host.LocalMediaContent.Publish(content.SaveAdmitted(new(BooruPostClaimRating.General, string.Empty, []), content.Load().Revision, writer));
        MediaLibraryEntry video = await SeedBooruMediaAsync(host, "101", "clip.webm", "Verified video bytes"u8.ToArray(), token);
        string poster = PosterPath(profile.Path, video);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, Png, token);

        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        int opens = 0;
        host.PhotoPosterOpenedForTests = _ => Interlocked.Increment(ref opens);
        host.BeforePhotoPosterForTests = (_, _) =>
        {
            if (rating)
                catalog.UpsertPost(new("danbooru", "101", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e"),
                    DateTimeOffset.UtcNow);
            else
                catalog.LinkLocalAsset("danbooru", "101", "different-asset", Path.Combine(profile.Path, "different.webm"));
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
        await using DesktopSessionHost host = OpenVideoProfile(profile.Path);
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

    private static DesktopSessionHost OpenVideoProfile(string profile, bool videoPosters = true)
    {
        new Config
        {
            DownloadPath = Path.Combine(profile, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
            PhotoHashVideoPostersEnabled = videoPosters, PhotoHashDistance = 64, BackgroundProfileEnabled = true
        }.SaveConfig(profile);
        DesktopSessionHost host = Open(profile);
        host.SetWindowHiddenInTray(true);
        return host;
    }

    private static string PosterPath(string profile, MediaLibraryEntry video) =>
        Path.Combine(profile, "cache", VideoPosterCache.DirectoryName, video.Sha256 + ".png");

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
        using MemoryStream input = new(bytes);
        MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(Path.Combine(host.Config.DownloadPath, id), name,
            BooruMediaIdentity.MediaIdentifier(id), name, input, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, token);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        catalog.UpsertPost(new("danbooru", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"), DateTimeOffset.UtcNow);
        catalog.LinkLocalAsset("danbooru", id, result.AssetId!, result.Path);
        var (entries, _) = await BooruMediaProjection.EntriesAsync(host.ReadBooruCatalog()!, host.OpenMediaManifestAsync);
        return Assert.Single(entries, entry => entry.BooruPostId == id);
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
        host.SetWindowHiddenInTray(true); // Only foreground search should enter the originals in this fixture.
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
            DownloadPath = downloads, SaveUrlsOnExit = false, PhotoHashEnabled = true, BackgroundProfileEnabled = true
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        await host.StartAsync().WaitAsync(deadline.Token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
        using MemoryStream image = new(Png);
        MediaCommitResult result = await new MediaStore().CommitLocalFileAsync(Path.Combine(downloads, "101"), "original.png",
            BooruMediaIdentity.MediaIdentifier("101"), "original.png", image, Convert.ToHexStringLower(SHA256.HashData(Png)),
            Png.Length, deadline.Token);
        catalog.UpsertPost(new("danbooru", "101", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
            DateTimeOffset.UtcNow);
        catalog.LinkLocalAsset("danbooru", "101", result.AssetId!, result.Path);

        TaskCompletionSource<CancellationToken> admitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AfterBackgroundPhotoPixelAdmissionForTests = token =>
        {
            admitted.TrySetResult(token);
            return release.Task.WaitAsync(token);
        };
        host.SetWindowHiddenInTray(false);
        try
        {
            CancellationToken background = await admitted.Task.WaitAsync(deadline.Token);
            PixelDecodeAdmission pixels = PixelDecodeAdmission.Shared;
            Task<IDisposable> thumbnail = pixels.AcquireAsync(pixels.BudgetBytes, deadline.Token);
            bool waited = !thumbnail.IsCompleted;
            host.NoteFolderSourceActivity();
            bool cancelled = background.IsCancellationRequested;
            release.TrySetResult();
            using IDisposable lease = await thumbnail;
            Assert.True(waited);
            Assert.True(cancelled);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ASharedImportManifestIsParsedOnceAndAChangedIdentityCannotVerifyAnOldView()
    {
        using TempDirectory profile = new();
        using TempDirectory source = new();
        ConfigureImportProfile(profile.Path, maxResults: 100);
        await using DesktopSessionHost host = Open(profile.Path);
        host.SetWindowHiddenInTray(true);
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

    private static void ConfigureImportProfile(string profile, int maxResults) => new Config
    {
        DownloadPath = Path.Combine(profile, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
        BackgroundProfileEnabled = true, PhotoHashMaxResults = maxResults, PhotoHashDistance = 64
    }.SaveConfig(profile);

    private static async Task<MediaLibraryEntry[]> ImportPhotosAsync(DesktopSessionHost host, string source, int count, CancellationToken token)
    {
        await host.StartAsync().WaitAsync(token);
        Assert.Equal(DesktopSessionState.Ready, host.State);
        host.ManualImportFreeSpaceForTests = _ => null;
        for (int i = 0; i < count; ++i)
        {
            using SKBitmap bitmap = new(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
            bitmap.Erase(new SKColor((byte)(i * 13), 0, 0));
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

    private static DesktopSessionHost Open(string path) => new(path, [],
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
}
