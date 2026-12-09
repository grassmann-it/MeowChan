using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaDiskReadMeteringTests
{
    [Fact]
    public void GalleryOpensVerified100MiBPngWhenConfiguredFor128MiB() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        const string name = "large";
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, name)).FullName;
        string file = name + ".png";
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABEAAAALCAIAAAAWQvFQAAAAF0lEQVR4nGO8oxHAQCJgIlXDqJ5hqQcAEJEBagzqPS4AAAAASUVORK5CYII=");
        const int miB = 1 << 20;
        // Put valid ancillary padding between IDAT and IEND. This exercises the real 100 MiB file size
        // without requiring big pixel buffers or keeping the fixture in the repository.
        await using (var output = File.Create(Path.Combine(directory, file)))
        {
            await output.WriteAsync(png.AsMemory(0, png.Length - 12));
            byte[] chunk = new byte[miB];
            BinaryPrimitives.WriteInt32BigEndian(chunk, miB - 12);
            "skIp"u8.CopyTo(chunk.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(miB - 4), 0x4c852f9d);
            for (int i = 0; i < 99; i++) await output.WriteAsync(chunk);
            int last = miB - png.Length;
            BinaryPrimitives.WriteInt32BigEndian(chunk, last - 12);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(last - 4), 0x48804d8a);
            await output.WriteAsync(chunk.AsMemory(0, last));
            await output.WriteAsync(png.AsMemory(png.Length - 12));
        }
        GalleryEntry entry = await RegisterImageEntryAsync(temp.Path, directory, name, file);
        Assert.Equal(100L * miB, entry.Asset.Length);

        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 640, Height = 480, Content = viewer };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Image image = SidePanelDesignTests.ById<Image>(viewer, "GalleryImage");
            Config settings = new() { GalleryImageFileMiB = 96 };
            Config.MediaDecoderOptions.Configure(settings.GetMediaDecoderOptions());
            await viewer.ShowAsync(entry, CancellationToken.None);
            Assert.Null(image.Source);
            Assert.True(viewer.FileOnlyShown);
            Assert.Equal(Texts.T("gallery.image.error.configuredFileLimit", 96), viewer.FileOnlyTextValue);
            Assert.False(GalleryPreload.Eligible(entry));

            settings.GalleryImageFileMiB = 128;
            Config.MediaDecoderOptions.Configure(settings.GetMediaDecoderOptions());
            Assert.True(GalleryPreload.Eligible(entry));
            await viewer.ShowAsync(entry, CancellationToken.None);
            Assert.IsAssignableFrom<Bitmap>(image.Source);
            Assert.False(viewer.FileOnlyShown);
        }
        finally
        {
            Config.MediaDecoderOptions.Configure(prior);
            window.Close();
        }
    });

    [Fact]
    public void GalleryReportsTheImageLimitForAnOversizedStaticWebp() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        const string name = "static-webp";
        const int miB = 1 << 20;
        const long length = 129L * miB;
        string directory = Directory.CreateDirectory(Path.Combine(temp.Path, name)).FullName;
        string file = name + ".webp";
        await using (var output = File.Create(Path.Combine(directory, file)))
        {
            // Only the bounded container probe is reached before the image-limit rejection.
            // VP8X without the animation flag classifies this as a still WebP.
            byte[] header = new byte[30];
            "RIFF"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), checked((uint)(length - 8)));
            "WEBP"u8.CopyTo(header.AsSpan(8));
            "VP8X"u8.CopyTo(header.AsSpan(12));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 10);
            output.SetLength(length);
            output.Position = 0;
            await output.WriteAsync(header);
        }
        GalleryEntry entry = await RegisterImageEntryAsync(temp.Path, directory, name, file);
        Assert.Equal(length, entry.Asset.Length);

        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        await using GalleryViewer viewer = new();
        Window window = new() { Width = 640, Height = 480, Content = viewer };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Image image = SidePanelDesignTests.ById<Image>(viewer, "GalleryImage");
            Config settings = new() { GalleryImageFileMiB = 128, GalleryAnimationFileMiB = 64 };
            Config.MediaDecoderOptions.Configure(settings.GetMediaDecoderOptions());
            await viewer.ShowAsync(entry, CancellationToken.None);
            Assert.Null(image.Source);
            Assert.True(viewer.FileOnlyShown);
            Assert.Equal(Texts.T("gallery.image.error.configuredFileLimit", 128), viewer.FileOnlyTextValue);
            Assert.NotEqual(Texts.T("gallery.animation.fileLimit", 64), viewer.FileOnlyTextValue);
        }
        finally
        {
            Config.MediaDecoderOptions.Configure(prior);
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryPreloadReadsAndBudgetsTheEncodedBytesOnceWithoutHoldingTheForegroundGate(bool sidebar) =>
        BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory temp = new();
        byte[] png = EncodePng(40, 20);
        Assert.InRange(png.Length, 1, 64 * 1024);
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        GalleryEntry shown = await CreateImageEntryAsync(temp.Path, "shown", png, cancellation);
        GalleryEntry neighbor = await CreateImageEntryAsync(temp.Path, "neighbor", png, cancellation);
        GalleryImageCache<Bitmap> cache = new(bitmap => bitmap.PixelSize);
        GalleryPreloader<Bitmap> preloader = new(cache, GalleryImageDecoder.DecodeBackgroundAsync, TimeSpan.Zero);
        GalleryPreloadWindow window = GalleryPreloadWindow.Capture([shown, neighbor], 0, ahead: 1, behind: 0);
        GalleryDecodeRequest.Fit fit = new(40, 20);
        CountingClock clock = new();
        BandwidthLimiter limiter = new(1, clock);
        Func<long>? counted = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Task preload = sidebar
            ? Task.Run(async () =>
            {
                using IntegrityReadMeter.Scope scope = Measure();
                (Bitmap bitmap, _) = await GalleryImageDecoder.DecodeBackgroundPreviewAsync(neighbor, fit, 1_000_000, timeout.Token);
                bitmap.Dispose();
            }, timeout.Token)
            : preloader.Schedule(window, fit, measureBackgroundReads: Measure);

        IntegrityReadMeter.Scope Measure()
        {
            IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
            counted = () => scope.Bytes;
            return scope;
        }

        Task timer = clock.WaitForTimerCountAsync(1, timeout.Token);
        try
        {
            Task first = await Task.WhenAny(timer, preload);
            if (first == preload) await preload;
            Assert.Same(timer, first);
            await timer;
            Assert.NotNull(counted);
            Assert.Equal(png.LongLength, counted!()); // verification and decoder input share the same bytes
            Assert.Equal(0, preloader.Decoded);
            (Bitmap image, _) = await GalleryImageDecoder.DecodeAsync(shown, fit, timeout.Token);
            using (image) Assert.Equal(new PixelSize(40, 20), image.PixelSize);
            Assert.False(preload.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(png.Length + 1));

            await preload.WaitAsync(timeout.Token);
            Assert.Equal(sidebar ? 0 : 1, preloader.Decoded);
            Assert.Equal(png.LongLength, counted!());
        }
        finally
        {
            preloader.Cancel();
            try { await CancelAndJoinAsync(timeout, Task.WhenAll(preload, timer)); }
            finally { cache.Clear(); }
        }
    });

    [Fact]
    public void BudgetedSidebarReadsOneOriginalOnColdAndWarmVerificationAndRejectsSameLengthReplacement() =>
        BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory temp = new();
        byte[] png = EncodePng(40, 20);
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        GalleryEntry entry = await CreateImageEntryAsync(temp.Path, "sidebar", png, cancellation);
        string path = entry.Asset.Path;
        bool supportsMemo;
        using (FileStream opened = RegularProfileFile.OpenRead(path))
            supportsMemo = OperatingSystem.IsWindows()
                ? RegularProfileFile.TryGetStableWindowsHandleIdentity(opened, deniesWriters: true) != null
                : RegularProfileFile.TryGetIdentity(opened) != null;

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        GalleryDecodeRequest.Fit fit = new(40, 20);
        Assert.Equal("verified", await DecodeAndMeasureAsync());
        Assert.Equal(supportsMemo ? "remembered" : "verified", await DecodeAndMeasureAsync());

        string replacement = path + ".replacement";
        png[^1] ^= 1;
        await File.WriteAllBytesAsync(replacement, png, timeout.Token);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(path));
        File.Move(replacement, path, overwrite: true);
        using var rejectedReads = IntegrityReadMeter.Measure(new BandwidthLimiter(1L << 30));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry, fit, 1_000_000, timeout.Token));
        Assert.Equal(png.LongLength, rejectedReads.Bytes);

        async Task<string> DecodeAndMeasureAsync()
        {
            using var diagnostics = PerformanceDiagnostics.BeginRun("sidebar-memo", "", "", countEveryEvent: true);
            using var reads = IntegrityReadMeter.Measure(new BandwidthLimiter(1L << 30));
            (Bitmap bitmap, _) = await GalleryImageDecoder.DecodeBackgroundPreviewAsync(entry, fit, 1_000_000, timeout.Token);
            using (bitmap) Assert.Equal(new PixelSize(40, 20), bitmap.PixelSize);
            Assert.Equal(png.LongLength, reads.Bytes);
            return Assert.Single(diagnostics.Snapshot().Events, item => item.Phase == "media.original.verify"
                && item.Asset == entry.Asset.AssetId && item.Outcome is "verified" or "remembered").Outcome;
        }
    });

    [Fact]
    public void ThumbnailDiskCacheMissCountsOriginalReadsOnVerificationMemoHit() => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory temp = new();
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        GalleryEntry entry = await CreateImageEntryAsync(temp.Path, "tile", EncodePng(40, 20), cancellation);
        VerifiedFileMemo memo = new();
        await using (await entry.Manifest.OpenSessionVerifiedReadAsync(entry.Asset.AssetId, memo, cancellation)) { }
        // A Windows volume without a usable change journal never produces a memo hit.
        if (OperatingSystem.IsWindows() && memo.Count == 0) return;
        Assert.Equal(1, memo.Count);

        int previousBudgetMiB = (int)(ImageTileDiskCache.BudgetBytes / (1024 * 1024));
        ImageTileDiskCache.Configure(Config.ImageTileDiskCacheMiBDefault);
        try
        {
            const int width = 240, height = 180;
            string tilePath = Assert.IsType<string>(ImageTileDiskCache.PathFor(
                ImageTileDiskCache.DirectoryFor(entry.Manifest), entry.Asset, width, height));
            Assert.False(File.Exists(tilePath));

            using var diagnostics = PerformanceDiagnostics.BeginRun("thumbnail-memo", "", "", countEveryEvent: true);
            SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
            long before = Volatile.Read(ref local.DiskRead);
            using Bitmap? bitmap = await ArchivePage.DecodeThumbnailAsync(new ArchiveAssetRow(entry.Manifest, entry.Asset),
                cancellation, width, height, verifiedFiles: memo, persistTile: true);
            Assert.NotNull(bitmap);
            Assert.Equal(new PixelSize(40, 20), bitmap!.PixelSize);
            Assert.True(File.Exists(tilePath));
            Assert.Equal("remembered", Assert.Single(diagnostics.Snapshot().Events, item =>
                item.Phase == "media.original.verify" && item.Asset == entry.Asset.AssetId
                && item.Outcome is "remembered" or "verified").Outcome);
            Assert.True(Volatile.Read(ref local.DiskRead) - before > 0);
        }
        finally { ImageTileDiskCache.Configure(previousBudgetMiB); }
    });

    [Fact]
    public async Task ReaderPreviewHeaderProbeAndOrientationFilterCountAndThrottleDiskReads()
    {
        using TempDirectory temp = new();
        byte[] landscapeBytes = EncodePng(40, 20);
        byte[] portraitBytes = EncodePng(20, 40);
        string landscapePath = Path.Combine(temp.Path, "landscape.png");
        string portraitPath = Path.Combine(temp.Path, "portrait.png");
        await File.WriteAllBytesAsync(landscapePath, landscapeBytes);
        await File.WriteAllBytesAsync(portraitPath, portraitBytes);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeProbe = Volatile.Read(ref local.DiskRead);
        double? aspect = ReaderPreviewHeaderProbe.TryReadAspect(landscapePath, landscapeBytes.Length);
        Assert.NotNull(aspect);
        Assert.Equal(2.0, aspect!.Value, precision: 3);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeProbe > 0);

        string landscapeSha = Convert.ToHexStringLower(SHA256.HashData(landscapeBytes));
        string portraitSha = Convert.ToHexStringLower(SHA256.HashData(portraitBytes));
        DateTimeOffset day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        MediaLibraryEntry first = new(new ResourceId("s", "b", "1"), "T1", 1, day, day, "1", 1, null, 0, "rev1",
            temp.Path, "a1", landscapeSha, landscapeBytes.Length, "m1", "original", "landscape.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        MediaLibraryEntry second = new(new ResourceId("s", "b", "2"), "T2", 1, day, day, "1", 1, null, 0, "rev2",
            temp.Path, "a2", portraitSha, portraitBytes.Length, "m2", "original", "portrait.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);

        CountingClock clock = new();
        BandwidthLimiter limiter = new(1, clock);
        Func<long>? readScopeBytes = null;
        int opened = 0;
        ImageShapeMemo memo = new();
        MediaOrientationFilter filter = new("landscape", memo, (entry, _, _) =>
        {
            string path = entry == first ? landscapePath : portraitPath;
            long len = entry == first ? landscapeBytes.Length : portraitBytes.Length;
            string sha = entry == first ? landscapeSha : portraitSha;
            return Task.FromResult<MediaOrientationSource?>(new MediaOrientationSource(path, len, sha, _ =>
            {
                Interlocked.Increment(ref opened);
                return Task.FromResult<Stream>(File.OpenRead(path));
            }));
        }, parallelism: 1, measureBackgroundReads: () =>
        {
            IntegrityReadMeter.Scope created = IntegrityReadMeter.Measure(limiter);
            readScopeBytes = () => created.Bytes;
            return created;
        });

        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(10));
        long beforeFilter = Volatile.Read(ref local.DiskRead);
        Task prefetch = Task.Run(() => filter.Prefetch([first, second], cancel.Token));

        try
        {
            await clock.WaitForTimerCountAsync(1, cancel.Token);
            Assert.Equal(1, Volatile.Read(ref opened));
            Assert.NotNull(readScopeBytes);
            long afterFirst = readScopeBytes!();
            Assert.True(afterFirst > 0);

            clock.Advance(TimeSpan.FromSeconds(afterFirst + 1));
            await clock.WaitForTimerCountAsync(2, cancel.Token);
            Assert.Equal(2, Volatile.Read(ref opened));
            long afterSecond = readScopeBytes();
            Assert.True(afterSecond > afterFirst);

            clock.Advance(TimeSpan.FromSeconds(afterSecond + 1));
            await prefetch.WaitAsync(cancel.Token);

            Assert.True(filter.Matches(first, cancel.Token));
            Assert.False(filter.Matches(second, cancel.Token));
            Assert.True(Volatile.Read(ref local.DiskRead) - beforeFilter >= afterSecond);
        }
        finally { await CancelAndJoinAsync(cancel, prefetch); }
    }

    [Fact]
    public async Task BooruBatchMd5HashCountsAndThrottlesDiskReads()
    {
        using TempDirectory temp = new();
        const int chunk = 64 * 1024;
        byte[] payload = new byte[2 * chunk + chunk / 2];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 29 + 7);
        string path = Path.Combine(temp.Path, "original.bin");
        await File.WriteAllBytesAsync(path, payload);

        CountingClock clock = new();
        BandwidthLimiter limiter = new(chunk, clock);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(10));
        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
        await using FileStream file = File.OpenRead(path);

        Task<byte[]> hashing = MediaPage.HashBatchMd5Async(file, cancel.Token);

        try
        {
            await clock.WaitForTimerCountAsync(1, cancel.Token);
            Assert.True(Volatile.Read(ref local.DiskRead) - before >= chunk);
            Assert.False(hashing.IsCompleted);

            clock.Advance(TimeSpan.FromSeconds(1));
            await clock.WaitForTimerCountAsync(2, cancel.Token);
            clock.Advance(TimeSpan.FromSeconds(1));
            await clock.WaitForTimerCountAsync(3, cancel.Token);
            clock.Advance(TimeSpan.FromSeconds(1));

            byte[] digest = await hashing.WaitAsync(cancel.Token);
            Assert.Equal(MD5.HashData(payload), digest);
            Assert.Equal(payload.Length, scope.Bytes);
            Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
        }
        finally { await CancelAndJoinAsync(cancel, hashing); }
    }

    [Fact]
    public async Task VideoPosterAndScrubDiskCacheReadsCountBytesInTransferMeter()
    {
        using TempDirectory temp = new();
        byte[] video = [1, 2, 3, 4, 5, 6, 7, 8];
        string videoPath = Path.Combine(temp.Path, "clip.webm");
        await File.WriteAllBytesAsync(videoPath, video);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(video));
        await File.WriteAllTextAsync(Path.Combine(temp.Path, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                ["clip.webm"] = new
                {
                    MediaIdentifier = "vid-1",
                    Variant = "original",
                    SourceUrl = "https://cdn.example.test/clip.webm",
                    FileName = "clip.webm",
                    Length = video.Length,
                    Sha256 = sha256,
                    Md5 = Convert.ToBase64String(MD5.HashData(video))
                }
            }
        }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(temp.Path);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());

        string posterDir = Directory.CreateDirectory(Path.Combine(temp.Path, "posters")).FullName;
        byte[] posterPng = EncodePng(160, 90);
        await File.WriteAllBytesAsync(Path.Combine(posterDir, sha256 + ".png"), posterPng);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforePoster = Volatile.Read(ref local.DiskRead);
        byte[]? loadedPoster = await VideoPosterCache.GetPngAsync(manifest, asset, posterDir, CancellationToken.None);
        Assert.Equal(posterPng, loadedPoster);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforePoster >= posterPng.Length);

        string scrubDir = Directory.CreateDirectory(Path.Combine(temp.Path, "scrub")).FullName;
        VideoScrubPreviewCache scrubCache = new(scrubDir, VideoScrubPreviewOptions.Default);
        VideoScrubFrameKey key = VideoScrubFrameKey.For(asset, 3);
        byte[] scrubPng = EncodePng(160, 90);
        await File.WriteAllBytesAsync(scrubCache.PathOf(key), scrubPng);

        long beforeScrub = Volatile.Read(ref local.DiskRead);
        byte[]? loadedScrub = await scrubCache.ReadAsync(key, CancellationToken.None);
        Assert.Equal(scrubPng, loadedScrub);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeScrub >= scrubPng.Length);
    }

    [Fact]
    public async Task GalleryInspectAndGifFrameDecoderCountDiskReads()
    {
        using TempDirectory temp = new();
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        byte[] png = EncodePng(80, 50);
        string pngPath = Path.Combine(temp.Path, "photo.png");
        await File.WriteAllBytesAsync(pngPath, png);
        long beforeInspect = Volatile.Read(ref local.DiskRead);
        await using (FileStream file = File.OpenRead(pngPath))
        {
            GalleryImageInfo info = GalleryImageDecoder.Inspect(file);
            Assert.Equal((80, 50), (info.Width, info.Height));
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeInspect > 0);

        byte[] gif = BuildGif(2);
        string gifDir = Directory.CreateDirectory(Path.Combine(temp.Path, "gif")).FullName;
        string gifPath = Path.Combine(gifDir, "loop.gif");
        await File.WriteAllBytesAsync(gifPath, gif);
        await File.WriteAllTextAsync(Path.Combine(gifDir, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                ["loop.gif"] = new
                {
                    MediaIdentifier = "gif-1",
                    Variant = "original",
                    SourceUrl = "https://cdn.example.test/loop.gif",
                    FileName = "loop.gif",
                    Length = gif.Length,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(gif)),
                    Md5 = Convert.ToBase64String(MD5.HashData(gif))
                }
            }
        }));
        MediaAssetSnapshot gifManifest = await MediaAssetReader.OpenAsync(gifDir);
        MediaAssetReference gifAsset = Assert.Single(gifManifest.GetPage());
        GalleryEntry gifEntry = new(new GalleryAssetKey(new ResourceId("s", "b", "gif"), gifDir, gifAsset.AssetId),
            gifManifest, gifAsset, null, null, false, false);

        long beforeGif = Volatile.Read(ref local.DiskRead);
        await using (GifFrameDecoder? decoder = await GifFrameDecoder.OpenAsync(gifEntry, CancellationToken.None))
        {
            Assert.NotNull(decoder);
            Assert.Equal(2, decoder!.FrameCount);
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeGif >= gif.Length);
    }

    [Fact]
    public async Task SidecarImportCountsExactlyOneReadOfThePayload()
    {
        using TempDirectory temp = new();
        string sidecarPath = Path.Combine(temp.Path, "tags.png.json");
        byte[] sidecarBytes = Encoding.UTF8.GetBytes("""{"metadata":{"tags":["landscape","night"]}}""");
        await File.WriteAllBytesAsync(sidecarPath, sidecarBytes);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeSidecar = Volatile.Read(ref local.DiskRead);
        MediaSidecarImport importedSidecar = await MediaSidecarImport.ReadAsync(sidecarPath, CancellationToken.None);
        Assert.Equal(new[] { "landscape", "night" }, importedSidecar.Tags);
        Assert.Equal(sidecarBytes.LongLength, Volatile.Read(ref local.DiskRead) - beforeSidecar);
    }

    [Fact]
    public async Task ManagedImageImportAndExportCountDiskReads()
    {
        using TempDirectory folder = new();
        string profile = Path.Combine(folder.Path, "profile");
        string downloads = Path.Combine(folder.Path, "downloads");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        new Config
        {
            DownloadPath = downloads,
            DownloadsPaused = true,
            AutomaticUpdateChecks = false,
            SaveUrlsOnExit = false,
            MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile);

        byte[] image = EncodePng(64, 64);
        string selected = Path.Combine(folder.Path, "selected.png");
        string exported = Path.Combine(folder.Path, "exported.png");
        await File.WriteAllBytesAsync(selected, image);

        await using DesktopSessionHost host = new(profile, Array.Empty<IImageBoard>());
        await host.StartAsync();

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeImport = Volatile.Read(ref local.DiskRead);
        ManagedMediaEntry imported = await host.ImportManagedImagePathAsync(selected, CancellationToken.None);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeImport >= image.Length);

        long beforeExport = Volatile.Read(ref local.DiskRead);
        await host.ExportManagedImagePathAsync(imported, exported, CancellationToken.None);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeExport >= image.Length);
    }

    [Fact]
    public async Task VerifiedVideoFileMaterializationCountsFileStreamReadsOnce()
    {
        using TempDirectory temp = new();
        byte[] payload = new byte[48 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 19 + 3);
        string path = Path.Combine(temp.Path, "clip.webm");
        await File.WriteAllBytesAsync(path, payload);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeRaw = Volatile.Read(ref local.DiskRead);
        await using (FileStream raw = File.OpenRead(path))
        using (VerifiedVideoFile copy = await VideoNativeInput.MaterializeAsync(raw, "clip.webm", CancellationToken.None))
        {
            Assert.Equal(0, raw.Position);
            Assert.True(File.Exists(copy.Path));
        }
        Assert.Equal(payload.LongLength, Volatile.Read(ref local.DiskRead) - beforeRaw);

        // An already-metered stream (such as GalleryVideoPlayer's stream) must not be double-counted.
        SourceCounters isolated = new();
        await using FileStream second = File.OpenRead(path);
        await using GalleryDiskReadStream metered = new(second, isolated, leaveOpen: true);
        long beforeMetered = Volatile.Read(ref local.DiskRead);
        using VerifiedVideoFile secondCopy = await VideoNativeInput.MaterializeAsync(metered, "clip.webm", CancellationToken.None);
        Assert.Equal(payload.LongLength, Volatile.Read(ref isolated.DiskRead));
        Assert.Equal(0L, Volatile.Read(ref local.DiskRead) - beforeMetered);
        Assert.Equal(0, metered.Position);
    }

    [Fact]
    public void LinuxVideoRuntimePolicyReadAndBundleValidationCountDiskReads()
    {
        using TempDirectory temp = new();
        string bundle = Path.Combine(temp.Path, "libvlc", "linux-x64");
        Directory.CreateDirectory(Path.Combine(bundle, "lib", "vlc", "plugins"));
        Directory.CreateDirectory(Path.Combine(bundle, "lib", "vlc", "share"));

        Dictionary<string, string> files = new(StringComparer.Ordinal);
        long payloadBytes = 0;
        foreach (string relative in new[] { "lib/libvlc.so.5", "lib/libvlccore.so.9", "lib/vlc/plugins/codec.so", "lib/vlc/share/data.dat" })
        {
            byte[] content = new byte[4096];
            Encoding.UTF8.GetBytes(relative).CopyTo(content, 0);
            File.WriteAllBytes(Path.Combine(bundle, relative), content);
            files[relative] = Convert.ToHexString(SHA256.HashData(content));
            payloadBytes += content.Length;
        }

        string markerPath = Path.Combine(temp.Path, "linux-video-runtime.json");
        string markerJson = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Mode = "bundled",
            RuntimeIdentifier = "linux-x64",
            Files = files
        });
        File.WriteAllText(markerPath, markerJson);
        long markerBytes = new FileInfo(markerPath).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeRead = Volatile.Read(ref local.DiskRead);
        LinuxVideoRuntimePolicy policy = LinuxVideoRuntimePolicy.Read(temp.Path, "linux-x64");
        Assert.True(policy.Bundled);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeRead >= markerBytes);

        long beforeValidate = Volatile.Read(ref local.DiskRead);
        policy.ValidateBundle();
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeValidate >= payloadBytes);
    }

    private static async Task CancelAndJoinAsync(CancellationTokenSource cancellation, Task work)
    {
        try { await cancellation.CancelAsync(); }
        finally
        {
            try { await work; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
    }

    private static byte[] BuildGif(int frames)
    {
        using MemoryStream bytes = new();
        bytes.Write(Encoding.ASCII.GetBytes("GIF89a"));
        bytes.Write([1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 0, 0]);
        byte[] frame = [33, 249, 4, 4, 10, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0];
        for (int index = 0; index < frames; index++) bytes.Write(frame);
        bytes.WriteByte(59);
        return bytes.ToArray();
    }

    private static async Task<GalleryEntry> CreateImageEntryAsync(string profile, string name, byte[] png,
        CancellationToken cancellationToken = default)
    {
        string directory = Directory.CreateDirectory(Path.Combine(profile, name)).FullName;
        string file = name + ".png";
        await File.WriteAllBytesAsync(Path.Combine(directory, file), png, cancellationToken);
        return await RegisterImageEntryAsync(profile, directory, name, file, cancellationToken);
    }

    private static async Task<GalleryEntry> RegisterImageEntryAsync(string profile, string directory, string name, string file,
        CancellationToken cancellationToken = default)
    {
        await using FileStream input = File.OpenRead(Path.Combine(directory, file));
        long length = input.Length;
        string sha256 = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken));
        input.Position = 0;
        string md5 = Convert.ToBase64String(await MD5.HashDataAsync(input, cancellationToken));
        await File.WriteAllTextAsync(Path.Combine(directory, MediaStore.ManifestFileName), JsonSerializer.Serialize(new
        {
            Version = 1,
            Entries = new Dictionary<string, object>
            {
                [file] = new
                {
                    MediaIdentifier = name,
                    SourceUrl = "https://offline.invalid/" + file,
                    FileName = file,
                    Length = length,
                    Sha256 = sha256,
                    Md5 = md5
                }
            }
        }), cancellationToken);
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, profile, cancellationToken);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        return new(new GalleryAssetKey(new ResourceId("s", "b", "1"), directory, asset.AssetId),
            manifest, asset, null, null, false, false);
    }

    private static byte[] EncodePng(int width, int height)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(new SKColor(40, 120, 200, 255));
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class CountingClock : TimeProvider
    {
        private readonly FakeTimeProvider _inner = new();
        private readonly object _gate = new();
        private int _timers;
        private TaskCompletionSource? _nextTimer;

        public override long TimestampFrequency => _inner.TimestampFrequency;
        public override long GetTimestamp() => _inner.GetTimestamp();
        public void Advance(TimeSpan delta) => _inner.Advance(delta);

        public Task WaitForTimerCountAsync(int expected, CancellationToken token)
        {
            TaskCompletionSource waiter;
            lock (_gate)
            {
                if (_timers >= expected) return Task.CompletedTask;
                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _nextTimer = waiter;
            }
            return WaitLoopAsync(expected, waiter, token);
        }

        private async Task WaitLoopAsync(int expected, TaskCompletionSource waiter, CancellationToken token)
        {
            while (Volatile.Read(ref _timers) < expected)
            {
                await waiter.Task.WaitAsync(token);
                lock (_gate)
                {
                    if (_timers >= expected) return;
                    waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _nextTimer = waiter;
                }
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _inner.CreateTimer(callback, state, dueTime, period);
            TaskCompletionSource? signal;
            lock (_gate)
            {
                _timers++;
                signal = _nextTimer;
                _nextTimer = null;
            }
            signal?.TrySetResult();
            return timer;
        }
    }
}
