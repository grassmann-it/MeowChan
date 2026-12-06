using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class DiskReadMeteringAuditTests
{
    private const long MiB = 1L << 20;

    private static DownloadItem CreateItem(IImageBoard board, string directory, string mediaId, byte[] payload,
        string? legacyPath = null)
    {
        IThread thread = board.GetThread(new Uri("https://audit.test/g/thread/123"));
        return new DownloadItem(new Uri($"https://audit.test/media/{mediaId}.bin"),
            Path.Combine(directory, mediaId + ".bin"), board, thread, mediaId,
            expectedSize: payload.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(payload)),
            originalFileName: mediaId + ".bin", legacyPath: legacyPath);
    }

    [Fact]
    public async Task ManifestReadsAndReplacementCountLocalDiskReadAndThrottleDuringVerificationRestore()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = [1, 2, 3, 4];
        DownloadItem first = CreateItem(board, directory.Path, "m1", payload);
        using (MemoryStream source = new(payload))
            await new MediaStore().CommitAsync(first, source, CancellationToken.None);

        string manifestPath = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        File.AppendAllText(manifestPath, new string(' ', 512 * 1024));
        long manifestLength = new FileInfo(manifestPath).Length;
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        long beforeOpen = Volatile.Read(ref local.DiskRead);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        Assert.Equal(MediaManifestStatus.Available, snapshot.Status);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeOpen >= manifestLength);

        long beforeHash = Volatile.Read(ref local.DiskRead);
        await using (FileStream manifestStream = File.OpenRead(manifestPath))
            await MediaStore.HashManifestAsync(manifestStream, CancellationToken.None);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeHash >= manifestLength);

        BudgetTime clock = new();
        BandwidthLimiter limiter = new(MiB, clock);
        using CancellationTokenSource stop = new(TestWait.Timeout);
        long beforeRestore = Volatile.Read(ref local.DiskRead);
        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter))
        {
            Task<MediaCommitResult?> restore = new MediaStore().TryRestoreAsync(first, stop.Token);
            try
            {
                await TestWait.UntilAsync(() => clock.TimerCount > 0, "Verification manifest read did not throttle.");
                Assert.False(restore.IsCompleted);
                Assert.True(scope.Bytes > 0 && scope.Bytes < manifestLength);

                while (!restore.IsCompleted)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.WhenAny(restore, Task.Delay(5, stop.Token));
                }

                Assert.NotNull(await restore.WaitAsync(TestWait.Timeout));
                Assert.True(scope.Bytes >= manifestLength + payload.Length);
            }
            finally
            {
                stop.Cancel();
                try { await restore.WaitAsync(TestWait.Timeout); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeRestore >= manifestLength);

        // Replacing the manifest reads it once to parse and once in PublishManifest to hash the claimed generation.
        byte[] secondPayload = [5, 6, 7, 8];
        DownloadItem second = CreateItem(board, directory.Path, "m2", secondPayload);
        long beforeReplace = Volatile.Read(ref local.DiskRead);
        using (MemoryStream secondSource = new(secondPayload))
            await new MediaStore().CommitAsync(second, secondSource, CancellationToken.None);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeReplace >= 2 * manifestLength);
    }

    [Fact]
    public async Task OpenVerifiedReadCountsLocalDiskReadAndThrottlesUnderIntegrityReadMeter()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = new byte[512 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 13);
        DownloadItem item = CreateItem(board, directory.Path, "v1", payload);
        using (MemoryStream source = new(payload))
            await new MediaStore().CommitAsync(item, source, CancellationToken.None);

        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        MediaAssetReference asset = Assert.Single(snapshot.GetPage(0, 10));
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        BudgetTime clock = new();
        BandwidthLimiter limiter = new(MiB, clock);
        using CancellationTokenSource stop = new(TestWait.Timeout);
        long before = Volatile.Read(ref local.DiskRead);

        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter))
        {
            Task<Stream> open = snapshot.OpenVerifiedReadAsync(asset.AssetId, stop.Token);
            bool owned = false;
            try
            {
                await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(1d / 16));
                Assert.False(open.IsCompleted);
                Assert.Equal(65536L, scope.Bytes);

                while (!open.IsCompleted)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.WhenAny(open, Task.Delay(5, stop.Token));
                }

                await using Stream verified = await open.WaitAsync(TestWait.Timeout);
                owned = true;
                Assert.Equal(payload.Length, verified.Length);
                Assert.Equal(payload.Length, scope.Bytes);
            }
            finally
            {
                if (!owned)
                {
                    stop.Cancel();
                    try
                    {
                        await using Stream leaked = await open.WaitAsync(TestWait.Timeout);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                }
            }
        }

        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);

        // In-memory streams must not be charged to the read budget.
        using (IntegrityReadMeter.Scope memoryScope = IntegrityReadMeter.Measure(new BandwidthLimiter(MiB, new BudgetTime())))
        using (MemoryStream memory = new(payload))
        {
            await MediaAssetSnapshot.HashAssetAsync("memory.bin", memory, CancellationToken.None, null);
            Assert.Equal(0L, memoryScope.Bytes);
        }
    }

    [Fact]
    public async Task OpenVerifiedDerivedFileCountsLocalDiskReadAndThrottlesUnderIntegrityReadMeter()
    {
        using TempDirectory directory = new();
        byte[] payload = new byte[256 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 29);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(payload));
        string md5 = Convert.ToBase64String(MD5.HashData(payload));
        string sha1 = Convert.ToBase64String(SHA1.HashData(payload));
        string relativeName = sha256 + ".derived.bin";
        File.WriteAllBytes(Path.Combine(directory.Path, relativeName), payload);

        MediaActualIntegrity integrity = new(payload.Length, md5, sha256) { Sha1 = sha1 };
        MediaDerivedRepresentation member = new(
            new MediaOccurrence(new ResourceId("4chan", "g", "123"), "1", 0, null),
            integrity,
            MediaDerivedKind.Preview,
            MediaDerivedStatus.Contained,
            new MediaDerivedBlob(relativeName, integrity),
            new MediaPassiveObservation(Guid.NewGuid().ToString("D"), sha256, DateTimeOffset.UtcNow));

        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        BudgetTime clock = new();
        BandwidthLimiter limiter = new(MiB, clock);
        using CancellationTokenSource stop = new(TestWait.Timeout);
        long before = Volatile.Read(ref local.DiskRead);

        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(limiter))
        {
            Task<Stream> open = MediaStore.OpenVerifiedDerivedFileAsync(directory.Path, member, stop.Token);
            bool owned = false;
            try
            {
                await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(1d / 16));
                Assert.False(open.IsCompleted);
                Assert.Equal(65536L, scope.Bytes);

                while (!open.IsCompleted)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.WhenAny(open, Task.Delay(5, stop.Token));
                }

                await using Stream verified = await open.WaitAsync(TestWait.Timeout);
                owned = true;
                Assert.Equal(payload.Length, verified.Length);
                Assert.Equal(payload.Length, scope.Bytes);
            }
            finally
            {
                if (!owned)
                {
                    stop.Cancel();
                    try
                    {
                        await using Stream leaked = await open.WaitAsync(TestWait.Timeout);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                }
            }
        }

        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
    }

    [Fact]
    public async Task CopyAndHashFromFileStreamCountsSourceDiskRead()
    {
        using TempDirectory directory = new();
        byte[] payload = new byte[512 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7);
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        string sourcePath = Path.Combine(directory.Path, "source.bin");
        File.WriteAllBytes(sourcePath, payload);
        string targetDirectory = Path.Combine(directory.Path, "target");
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long beforeLocal = Volatile.Read(ref local.DiskRead);

        await using (FileStream source = File.OpenRead(sourcePath))
            await new MediaStore().CommitLocalFileAsync(targetDirectory, "imported.bin", "imp-1", "imported.bin",
                source, sha, payload.Length, CancellationToken.None);

        Assert.True(Volatile.Read(ref local.DiskRead) - beforeLocal >= payload.Length);

        // Legacy restore via TryRestoreAsync copies from a FileStream under the item's board counters.
        using StubImageBoard inner = new();
        NamedBoard board = new(inner, "audit-legacy-" + Guid.NewGuid().ToString("N"));
        string legacyPath = Path.Combine(directory.Path, "legacy.bin");
        File.WriteAllBytes(legacyPath, payload);
        string boardTarget = Path.Combine(directory.Path, "board-target");
        DownloadItem item = CreateItem(board, boardTarget, "legacy-1", payload, legacyPath: legacyPath);
        SourceCounters boardCounters = TransferMeter.For(board.Name);

        MediaCommitResult? restored = await new MediaStore().TryRestoreAsync(item, CancellationToken.None);
        Assert.NotNull(restored);
        Assert.True(Volatile.Read(ref boardCounters.DiskRead) >= payload.Length);
    }

    [Fact]
    public void LegacyTrashOpenVerifiedCountsLocalDiskRead()
    {
        using TempDirectory directory = new();
        byte[] payload = new byte[512 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 19);
        File.WriteAllBytes(Path.Combine(directory.Path, "legacy.bin"), payload);

        string token = OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.CaptureDirectoryToken(directory.Path)
            : LegacyMediaPosixFile.CaptureDirectoryToken(directory.Path);
        LegacyTrashLocation location = new(directory.Path, token, "legacy.bin");
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);

        using ILegacyTrashFile? opened = OperatingSystem.IsWindows()
            ? LegacyMediaWindowsFile.OpenVerified(location, expected: null, CancellationToken.None)
            : LegacyMediaPosixFile.OpenVerified(location, expected: null, CancellationToken.None);

        Assert.NotNull(opened);
        Assert.Equal(payload.Length, opened!.Evidence.Length);
        Assert.True(Volatile.Read(ref local.DiskRead) - before >= payload.Length);
    }

    private sealed class NamedBoard(IImageBoard inner, string name) : IImageBoard
    {
        public string Name => name;
        public string NiceName => inner.NiceName;
        public Uri BaseUri => inner.BaseUri;
        public bool CanHandle(Uri uri) => inner.CanHandle(uri);
        public bool IsThreadUri(Uri uri) => inner.IsThreadUri(uri);
        public bool IsBoardUri(Uri uri) => inner.IsBoardUri(uri);
        public IBoard GetBoard(Uri boardUri) => inner.GetBoard(boardUri);
        public IThread GetThread(Uri threadUri) => inner.GetThread(threadUri);
        public HttpClient GetHttpClient() => inner.GetHttpClient();
    }
}
