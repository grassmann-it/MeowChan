using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class GalleryDiskReadMeteringTests
{
    [Fact]
    public async Task GalleryDiskReadStreamCountsAllReadOverloadsWithoutDoubleCountingAndHonorsLeaveOpen()
    {
        byte[] payload = Enumerable.Range(0, 200).Select(i => (byte)(i * 13)).ToArray();
        SourceCounters counters = new();

        using (MemoryStream inner = new(payload, writable: false))
        {
            Assert.Null(GalleryDiskReadStream.TryWrapFile(inner, counters));
            using (GalleryDiskReadStream metered = new(inner, counters, leaveOpen: true))
            {
                Assert.Null(GalleryDiskReadStream.TryWrapFile(metered, counters));
                byte[] chunk = new byte[20];
                Assert.Equal(20, metered.Read(chunk, 0, 20));
                Assert.Equal(15, metered.Read(chunk.AsSpan(0, 15)));
                Assert.Equal(payload[35], metered.ReadByte());
                Assert.Equal(20, await metered.ReadAsync(chunk, 0, 20));
                Assert.Equal(14, await metered.ReadAsync(chunk.AsMemory(0, 14)));
                using MemoryStream sink = new();
                await metered.CopyToAsync(sink);
                Assert.Equal(130, sink.Length);
                Assert.Equal(200, metered.BytesRead);
                Assert.Equal(200, Volatile.Read(ref counters.DiskRead));
            }

            // leaveOpen: true keeps the borrowed stream open for its owner.
            inner.Position = 0;
            Assert.Equal(payload[0], inner.ReadByte());
        }

        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "sample.bin");
        await File.WriteAllBytesAsync(path, payload);
        await using FileStream file = File.OpenRead(path);
        using GalleryDiskReadStream? wrapped = GalleryDiskReadStream.TryWrapFile(file, counters);
        Assert.NotNull(wrapped);
        using MemoryStream copy = new();
        await wrapped!.CopyToAsync(copy);
        Assert.Equal(payload, copy.ToArray());
        Assert.Equal(400, Volatile.Read(ref counters.DiskRead));
    }

    [Fact]
    public async Task MediaLibraryIndexCacheLoadCountsPlainAndPackedDiskBytes()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "cache", MediaLibraryIndexCache.FileName);
        MediaLibrarySnapshot index = MediaLibraryIndexBenchmark.Synthetic(2_000);
        MediaLibraryIndexCacheWrite plainWrite = await MediaLibraryIndexCache.SaveAsync(path, index, MediaLibraryIndexCache.DefaultLimitBytes);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, plainWrite.Status);
        long plainBytes = new FileInfo(path).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforePlain = Volatile.Read(ref local.DiskRead);
        MediaLibraryIndexCacheRead? loadedPlain = await MediaLibraryIndexCache.LoadAsync(path);
        Assert.NotNull(loadedPlain);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforePlain >= plainBytes);

        // Save as packed .gz and remove the plain file so LoadAsync reads the compressed stream + 8-byte trailer.
        File.Delete(path);
        MediaLibraryIndexCacheWrite packedWrite = await MediaLibraryIndexCache.SaveAsync(path, index, plainBytes - 1);
        Assert.Equal(MediaLibraryIndexCacheWriteStatus.Written, packedWrite.Status);
        long packedBytes = new FileInfo(path + ".gz").Length;
        Assert.True(packedBytes > 0 && packedBytes < plainBytes);

        long beforePacked = Volatile.Read(ref local.DiskRead);
        MediaLibraryIndexCacheRead? loadedPacked = await MediaLibraryIndexCache.LoadAsync(path);
        Assert.NotNull(loadedPacked);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforePacked >= packedBytes + 8);
    }

    [Fact]
    public void MediaAudioCacheLoadCountsReadBytes()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "cache", MediaAudioCache.FileName);
        MediaAudioMap map = MediaAudioMap.Empty.With(Enumerable.Range(0, 50)
            .Select(i => new KeyValuePair<string, MediaAudio>(MediaAudioMap.KeyOf(i.ToString("x64"), 1024 + i), MediaAudio.HasSound)));
        Assert.True(MediaAudioCache.Save(path, map));
        long length = new FileInfo(path).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        MediaAudioMap? loaded = MediaAudioCache.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(50, loaded!.Count);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= length);
    }

    [Fact]
    public async Task GalleryFileMetadataStoreAndMediaAlbumStoreCountReadBytes()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        string directory = Path.Combine(profile.Path, "media");
        MediaAssetReference asset = new("img-1", "img-1", "original", "photo.jpg", Path.Combine(directory, "photo.jpg"),
            42, new string('a', 64), string.Empty, "photo.jpg", true);
        MediaAssetSnapshot manifest = new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "fixture", [asset]).ForProfile(profile.Path);
        GalleryEntry entry = new(new GalleryAssetKey(new ResourceId("fixture", "g", "42"), directory, "img-1"),
            manifest, asset, null, null, false, true);

        GalleryFileMetadataStore metadata = new(lease);
        await metadata.SetRotationAsync(entry, 90, CancellationToken.None);
        long metadataBytes = new FileInfo(Path.Combine(profile.Path, ProfileSnapshot.GalleryFileMetadataName)).Length;

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeMetadata = Volatile.Read(ref local.DiskRead);
        Assert.Equal(90, await metadata.ReadRotationAsync(entry, CancellationToken.None));
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeMetadata >= metadataBytes);

        MediaAlbumStore albums = new(lease);
        MediaAlbumSnapshot empty = await albums.ReadAsync();
        await albums.CreateAsync(empty, "Favorites", [new MediaAlbumMemberKey(new('b', 64), 1, null, null)]);
        long albumBytes = new FileInfo(Path.Combine(profile.Path, MediaAlbumStore.FileName)).Length;

        long beforeAlbums = Volatile.Read(ref local.DiskRead);
        MediaAlbumSnapshot loadedAlbums = await albums.ReadAsync();
        Assert.Single(loadedAlbums.Albums);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeAlbums >= albumBytes);
    }

    [Fact]
    public async Task MediaAudioProbeAndScannerCountDiskReadsAndThrottleUnderReadBudget()
    {
        using TempDirectory temp = new();
        byte[] mp4 = await File.ReadAllBytesAsync(Fixture("release102", "playback-h264-audio.mp4"));
        string fileA = Path.Combine(temp.Path, "a.mp4");
        string fileB = Path.Combine(temp.Path, "b.mp4");
        await File.WriteAllBytesAsync(fileA, mp4);
        await File.WriteAllBytesAsync(fileB, mp4);

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeProbe = Volatile.Read(ref local.DiskRead);
        int probedBytes;
        await using (FileStream direct = File.OpenRead(fileA))
            Assert.Equal(MediaAudio.HasSound, MediaAudioProbe.Probe(direct, out probedBytes));
        Assert.True(probedBytes > 0);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeProbe >= probedBytes);

        DateTimeOffset day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        MediaLibraryEntry Entry(string thread, char digit) => new(
            new ResourceId("s", "b", thread), "T" + thread, 1, day, day, "1", 1, null, 0, "att-v1:" + new string(digit, 64),
            temp.Path, "asset-" + thread, new string(digit, 64), mp4.Length, "m" + thread, "original", thread + ".mp4",
            SavedMediaKind.Video, MediaLibraryPresence.Present, false, false);

        MediaLibrarySnapshot snapshot = new([Entry("1", 'a'), Entry("2", 'b')], [], [], complete: true);
        BudgetTime clock = new();
        BandwidthLimiter limiter = new(1, clock);
        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(10));
        int opened = 0;
        long beforeScan = Volatile.Read(ref local.DiskRead);
        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter);
        Task<MediaAudioMap> scanning = MediaLibraryAudioScanner.ScanAsync(snapshot, MediaAudioMap.Empty,
            (entry, token) =>
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref opened);
                return Task.FromResult<Stream?>(File.OpenRead(entry.Thread.Thread == "1" ? fileA : fileB));
            }, cancellationToken: cancel.Token);

        await TestWait.UntilAsync(() => clock.TimerCount >= 1, "Audio scanner did not wait for the first read-budget timer.");
        Assert.Equal(1, Volatile.Read(ref opened));
        Assert.Equal(probedBytes, scope.Bytes);

        clock.Advance(TimeSpan.FromSeconds(probedBytes));
        await TestWait.UntilAsync(() => clock.TimerCount >= 2, "Audio scanner did not wait for the second read-budget timer.");
        Assert.Equal(2, Volatile.Read(ref opened));
        Assert.Equal(2L * probedBytes, scope.Bytes);

        clock.Advance(TimeSpan.FromSeconds(probedBytes));
        MediaAudioMap map = await scanning.WaitAsync(cancel.Token);
        Assert.Equal(MediaAudio.HasSound, map.Get(MediaAudioMap.KeyOf(new string('a', 64), mp4.Length)));
        Assert.Equal(MediaAudio.HasSound, map.Get(MediaAudioMap.KeyOf(new string('b', 64), mp4.Length)));
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeScan >= 2L * probedBytes);
    }

    [Fact]
    public async Task FailedAudioProbeStillPaysForSuccessfulPartialReads()
    {
        DateTimeOffset day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        MediaLibraryEntry entry = new(new ResourceId("s", "b", "1"), "T1", 1, day, day, "1", 1,
            null, 0, "att-v1:" + new string('a', 64), "/media", "asset", new string('a', 64), 16, "m1",
            "original", "1.mp4", SavedMediaKind.Video, MediaLibraryPresence.Present, false, false);
        MediaLibrarySnapshot snapshot = new([entry], [], [], complete: true);
        BudgetTime clock = new();
        using var timeout = new CancellationTokenSource(TestWait.Timeout);
        using var reads = IntegrityReadMeter.Measure(new BandwidthLimiter(1, clock));
        var scan = MediaLibraryAudioScanner.ScanAsync(snapshot, MediaAudioMap.Empty,
            (_, _) => Task.FromResult<Stream?>(new FailingAudioStream()), cancellationToken: timeout.Token);
        try
        {
            await TestWait.UntilAsync(() => clock.TimerCount > 0 || scan.IsCompleted);
            Assert.False(scan.IsCompleted);
            Assert.Equal(4, reads.Bytes);
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Empty((await scan.WaitAsync(timeout.Token)).Entries);
        }
        finally
        {
            timeout.Cancel();
            try { await scan.WaitAsync(TestWait.Timeout); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }
    }

    private sealed class FailingAudioStream() : MemoryStream(new byte[16])
    {
        public override int Read(Span<byte> buffer) => Position == 0
            ? base.Read(buffer[..4]) : throw new IOException("Incomplete video header.");
    }

    private static string Fixture(params string[] parts)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "tests", "Fixtures"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine([root!.FullName, "tests", "Fixtures", .. parts]);
    }
}
