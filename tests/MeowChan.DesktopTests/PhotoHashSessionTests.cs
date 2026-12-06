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
        host.AfterBackgroundPhotoPixelAdmissionForTests = (_, token) =>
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

    private static void ConfigureImportProfile(string profile, int maxResults, int startupSeconds = Config.PhotoHashStartupDefault) => new Config
    {
        DownloadPath = Path.Combine(profile, "downloads"), SaveUrlsOnExit = false, PhotoHashEnabled = true,
        BackgroundProfileEnabled = true, PhotoHashMaxResults = maxResults, PhotoHashDistance = 64, PhotoHashStartupSeconds = startupSeconds
    }.SaveConfig(profile);

    internal static async Task<MediaLibraryEntry[]> ImportPhotosAsync(DesktopSessionHost host, string source, int count, CancellationToken token,
        int side = 32)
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
