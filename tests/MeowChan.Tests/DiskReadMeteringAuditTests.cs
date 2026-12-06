using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Lifecycle;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DiskReadMeteringCollection
{
    public const string Name = "Disk read metering audit";
}

[Collection(DiskReadMeteringCollection.Name)]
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
    public async Task ColdRestoreManifestWaitDoesNotBlockCommitAndRechecksThePublishedGeneration()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        using CancellationTokenSource stop = new(TestWait.Timeout);
        MediaStore store = new();
        store.SetWriterManifestCacheMiB(0);
        byte[] payload = [1, 2, 3, 4];
        DownloadItem first = CreateItem(board, directory.Path, "first", payload);
        using (MemoryStream source = new(payload))
            await store.CommitAsync(first, source, stop.Token);

        string manifest = Path.Combine(directory.Path, MediaStore.ManifestFileName);
        await File.AppendAllTextAsync(manifest, new string(' ', 512 * 1024), stop.Token);
        long oldLength = new FileInfo(manifest).Length;

        DownloadItem second = CreateItem(board, directory.Path, "second", payload);
        // Without independent size/MD5, restore can only find this file in the winning manifest.
        DownloadItem lookup = new(second.DownloadUri, second.DestinationPath, board, second.Thread, second.MediaIdentifier);
        BudgetTime clock = new();
        using IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(new BandwidthLimiter(MiB / 60, clock));
        Task<MediaCommitResult?> restore = store.TryRestoreAsync(lookup, stop.Token);
        try
        {
            await TestWait.UntilAsync(() => clock.TimerCount > 0 || restore.IsCompleted);
            Assert.False(restore.IsCompleted);
            Assert.InRange(scope.Bytes, 1, oldLength - 1);

            MediaCommitResult published;
            using (IntegrityReadMeter.Measure()) // A foreground commit does not share the background scope.
            using (MemoryStream source = new(payload))
                published = await store.CommitAsync(second, source, stop.Token).WaitAsync(stop.Token);
            Assert.False(restore.IsCompleted);

            while (!restore.IsCompleted)
            {
                stop.Token.ThrowIfCancellationRequested();
                clock.Advance(TimeSpan.FromMinutes(1));
                await Task.WhenAny(restore, Task.Delay(5, stop.Token));
            }
            MediaCommitResult? restored = await restore;
            Assert.NotNull(restored);
            Assert.True(restored.Reused);
            Assert.Equal(published.AssetId, restored.AssetId);
            Assert.Equal(published.Path, restored.Path);
            Assert.True(scope.Bytes >= oldLength + new FileInfo(manifest).Length);
        }
        finally
        {
            stop.Cancel();
            try { await restore.WaitAsync(TestWait.Timeout); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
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
    public async Task BufferedManifestProofReturnsTheHashedBytesAcrossSegmentsAndRejectsChangedBytes()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = new byte[140 * 1024 + 17];
        new Random(42).NextBytes(payload);
        using (MemoryStream source = new(payload))
            await new MediaStore().CommitAsync(CreateItem(board, directory.Path, "buffered", payload), source, CancellationToken.None);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        MediaAssetReference asset = Assert.Single(snapshot.GetPage());

        using IntegrityReadMeter.Scope reads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue));
        using (Stream verified = await snapshot.OpenBufferedVerifiedReadAsync(asset.AssetId, payload.Length, CancellationToken.None))
        {
            Assert.Equal(0, verified.Position);
            Assert.Equal(payload.Length, verified.Length);
            byte[] crossing = new byte[32];
            verified.Seek(64 * 1024 - 7, SeekOrigin.Begin);
            verified.ReadExactly(crossing);
            Assert.Equal(payload.AsSpan(64 * 1024 - 7, crossing.Length).ToArray(), crossing);
            Assert.Equal(payload.Length - 1, verified.Seek(-1, SeekOrigin.End));
            Assert.Equal(payload[^1], verified.ReadByte());
            Assert.Equal(-1, verified.ReadByte());
            verified.Position = 0;
            byte[] copy = new byte[payload.Length];
            verified.ReadExactly(copy);
            Assert.Equal(payload, copy);
            Assert.Equal(payload.Length, reads.Bytes);
        }

        payload[^1] ^= 1;
        await File.WriteAllBytesAsync(asset.Path, payload);
        await Assert.ThrowsAsync<InvalidDataException>(() => snapshot.OpenBufferedVerifiedReadAsync(asset.AssetId, payload.Length, CancellationToken.None));
        Assert.Equal(2L * payload.Length, reads.Bytes);
    }

    [Fact]
    public async Task PreloadProofUsesAStableHandleMemoWithoutReadingAndRejectsSameLengthReplacement()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = new byte[140 * 1024 + 17];
        new Random(42).NextBytes(payload);
        using (MemoryStream source = new(payload))
            await new MediaStore().CommitAsync(CreateItem(board, directory.Path, "preload", payload), source, CancellationToken.None);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        MediaAssetReference asset = Assert.Single(snapshot.GetPage());
        bool supportsMemo;
        using (FileStream opened = RegularProfileFile.OpenRead(asset.Path))
            supportsMemo = OperatingSystem.IsWindows()
                ? RegularProfileFile.TryGetStableWindowsHandleIdentity(opened, deniesWriters: true) != null
                : RegularProfileFile.TryGetIdentity(opened) != null;
        VerifiedFileMemo memo = new();

        using (IntegrityReadMeter.Scope reads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)))
        {
            var first = await snapshot.OpenPreloadVerifiedReadAsync(asset.AssetId, payload.Length, memo,
                requireBuffered: true, CancellationToken.None);
            using Stream source = first.Source;
            Assert.True(first.IsBuffered);
            byte[] copy = new byte[payload.Length];
            source.ReadExactly(copy);
            Assert.Equal(payload, copy);
            Assert.Equal(payload.Length, reads.Bytes);
        }

        // A foreground decode can remember the same occurrence from its path. That weaker observation must not
        // discard the stable handle proof and make the next preload read the original again.
        memo.Remember(asset.Path, RegularProfileFile.TryGetIdentity(asset.Path), asset.Sha256);
        using (IntegrityReadMeter.Scope reads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)))
        {
            var warm = await snapshot.OpenPreloadVerifiedReadAsync(asset.AssetId, payload.Length, memo,
                requireBuffered: false, CancellationToken.None);
            using Stream source = warm.Source;
            Assert.Equal(!supportsMemo, warm.IsBuffered);
            if (supportsMemo) Assert.IsType<FileStream>(source);
            Assert.Equal(supportsMemo ? 0L : payload.LongLength, reads.Bytes);
        }

        string replacement = asset.Path + ".replacement";
        payload[^1] ^= 1;
        await File.WriteAllBytesAsync(replacement, payload);
        File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(asset.Path));
        File.Move(replacement, asset.Path, overwrite: true);
        using (IntegrityReadMeter.Scope reads = IntegrityReadMeter.Measure(new BandwidthLimiter(long.MaxValue)))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => snapshot.OpenPreloadVerifiedReadAsync(asset.AssetId,
                payload.Length, memo, requireBuffered: false, CancellationToken.None));
            Assert.Equal(payload.LongLength, reads.Bytes);
        }
    }

    [Fact]
    public async Task BudgetedVerificationAndDecodeCountEachFilePassOnce()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = new byte[128 * 1024];
        DownloadItem item = CreateItem(board, directory.Path, "budgeted", payload);
        using (MemoryStream source = new(payload))
            await new MediaStore().CommitAsync(item, source, CancellationToken.None);

        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory.Path);
        MediaAssetReference asset = Assert.Single(snapshot.GetPage());
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        int reserved = 0;
        Task Reserve(int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            reserved += count;
            return Task.CompletedTask;
        }

        long before = Volatile.Read(ref local.DiskRead);
        await using Stream verified = await snapshot.OpenSessionVerifiedReadAsync(asset.AssetId,
            new VerifiedFileMemo(), Reserve, open => open(), CancellationToken.None);
        Assert.Equal(payload.Length, Volatile.Read(ref local.DiskRead) - before);
        using BudgetedMediaReadStream decoder = new(verified, Reserve, CancellationToken.None);
        byte[] header = new byte[8];
        for (int i = 0; i < 20; i++) decoder.ReadExactly(header);
        Assert.Equal(payload.Length + 64 * 1024, reserved); // one refill, not one reservation per tiny read
        decoder.Seek(0, SeekOrigin.Begin);
        await decoder.ReadExactlyAsync(header);
        Assert.Equal(payload.Length + 64 * 1024, reserved); // a seek and async read inside the block are free
        decoder.Seek(64 * 1024, SeekOrigin.Begin);
        decoder.ReadExactly(header);
        Assert.Equal(2 * payload.Length, Volatile.Read(ref local.DiskRead) - before);
        Assert.Equal(2 * payload.Length, reserved);
        decoder.Seek(0, SeekOrigin.Begin);
        decoder.ReadExactly(header);
        Assert.Equal(2 * payload.Length + 64 * 1024, reserved); // an evicted range refills at disk cost
        Assert.Equal(reserved, Volatile.Read(ref local.DiskRead) - before);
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

    [Fact]
    public async Task ProfileCopyOperationCountsEachReadOnceAndHonorsTheBudget()
    {
        using TempDirectory directory = new();
        byte[] payload = new byte[512 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 23);
        string source = Path.Combine(directory.Path, "source.bin");
        string destination = Path.Combine(directory.Path, "copy.bin");
        File.WriteAllBytes(source, payload);

        using CancellationTokenSource stop = new(TestWait.Timeout);
        ProfileCopyOperation operation = new(null, null, stop.Token);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        BudgetTime clock = new();

        long beforeCopy = Volatile.Read(ref local.DiskRead);
        string sha256;
        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure(new BandwidthLimiter(MiB, clock)))
        {
            Task<string> copy = Task.Run(() => operation.Copy(source, destination, payload.Length), stop.Token);
            try
            {
                await TestWait.UntilAsync(() => clock.TimerCount > 0 || copy.IsCompleted);
                Assert.False(copy.IsCompleted);
                Assert.Equal(128 * 1024L, Volatile.Read(ref local.DiskRead) - beforeCopy);
                while (!copy.IsCompleted)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.WhenAny(copy, Task.Delay(5, stop.Token));
                }
                sha256 = await copy;
                Assert.Equal(2L * payload.Length, scope.Bytes);
            }
            finally
            {
                stop.Cancel();
                await Task.WhenAny(copy).WaitAsync(TestWait.Timeout);
            }
        }
        // Copy reads the source once and the destination once for the read-back checksum.
        Assert.Equal(2L * payload.Length, Volatile.Read(ref local.DiskRead) - beforeCopy);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), sha256);

        long beforeVerify = Volatile.Read(ref local.DiskRead);
        new ProfileCopyOperation(null, null, CancellationToken.None)
            .Verify(destination, new ProfileSnapshotFile("copy.bin", payload.Length, sha256));
        Assert.Equal(payload.LongLength, Volatile.Read(ref local.DiskRead) - beforeVerify);
    }

    [Fact]
    public async Task ManagedMediaCountsOnlyTheFileImportPassAndStoredBlobBeforeMemoryReads()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease);
        byte[] original = ManagedMediaBmpCodecTests.Bmp(topDown: true);
        string path = Path.Combine(temp.Path, "input.bmp");
        await File.WriteAllBytesAsync(path, original);
        string digest = Convert.ToHexString(SHA256.HashData(original));
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        using FileStream input = File.OpenRead(path);

        long before = Volatile.Read(ref local.DiskRead);
        ManagedMediaEntry item = await store.ImportAsync(input, "input.bmp", "image/bmp", original.Length, digest, admission);
        long identityBytes = new FileInfo(Path.Combine(temp.Path, ProfileInstanceIdentity.FileName)).Length;
        Assert.Equal(identityBytes + original.LongLength, Volatile.Read(ref local.DiskRead) - before);
        var compressed = Assert.IsType<ManagedMediaEntry>((await store.CompressAsync(item.Id, item.Revision, admission)).Entry);
        Assert.True(compressed.StoredLength < original.Length);

        before = Volatile.Read(ref local.DiskRead);
        await using Stream opened = await store.OpenOriginalAsync(compressed.Id, compressed.Revision);
        Assert.Equal(identityBytes + compressed.StoredLength, Volatile.Read(ref local.DiskRead) - before);
        using MemoryStream destination = new();
        await opened.CopyToAsync(destination);
        Assert.Equal(original, destination.ToArray());
        Assert.Equal(identityBytes + compressed.StoredLength, Volatile.Read(ref local.DiskRead) - before);
    }

    [Fact]
    public async Task IncompleteManagedImportStillCountsTheBytesItRead()
    {
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter();
        ManagedMediaStore store = new(lease);
        byte[] bytes = [1, 2, 3];
        string path = Path.Combine(temp.Path, "truncated.png");
        await File.WriteAllBytesAsync(path, bytes);
        using FileStream input = File.OpenRead(path);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        await Assert.ThrowsAsync<EndOfStreamException>(() => store.ImportAsync(input, "truncated.png", "image/png", 4,
            Convert.ToHexString(SHA256.HashData(bytes)), admission));
        Assert.Equal(bytes.LongLength, Volatile.Read(ref local.DiskRead) - before);
    }

    [Fact]
    public void AtomicRecoveryCopiesAttributeThePreservedDocumentOnce()
    {
        using TempDirectory temp = new();
        string path = Path.Combine(temp.Path, "profile.json");
        byte[] original = new byte[256 * 1024];
        File.WriteAllBytes(path, original);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);
        long before = Volatile.Read(ref local.DiskRead);
        string sidecar = AtomicJsonFile.PreserveFile(path);
        Assert.Equal(original.LongLength, Volatile.Read(ref local.DiskRead) - before);
        Assert.Equal(original, File.ReadAllBytes(sidecar));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task MeasurementWithoutLimiterCountsOriginalAndManifestPasses()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        byte[] payload = [1, 2, 3, 4];
        using MemoryStream source = new(payload);
        await new MediaStore().CommitAsync(CreateItem(board, directory.Path, "probe", payload), source, CancellationToken.None);
        long length = new FileInfo(Path.Combine(directory.Path, MediaStore.ManifestFileName)).Length;
        using var reads = IntegrityReadMeter.Measure();
        var snapshot = await MediaAssetReader.OpenBudgetedAsync(directory.Path, CancellationToken.None);
        Assert.Equal(length, reads.Bytes);
        await using Stream verified = await snapshot.OpenVerifiedReadAsync(Assert.Single(snapshot.GetPage()).AssetId);
        Assert.Equal(length + payload.Length, reads.Bytes);
    }

    [Fact]
    public async Task PersistenceDocumentsAndStoresCountLocalDiskRead()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        string pad = new(' ', 256 * 1024);
        SourceCounters local = TransferMeter.For(TransferMeter.LocalKey);

        // RegularProfileFile counts local disk bytes by default.
        string rawDoc = Path.Combine(directory.Path, "bounded.txt");
        File.WriteAllText(rawDoc, pad);
        long rawLen = new FileInfo(rawDoc).Length;
        long beforeBounded = Volatile.Read(ref local.DiskRead);
        byte[]? bounded = RegularProfileFile.ReadBoundedBytes(rawDoc, 512 * 1024);
        Assert.NotNull(bounded);
        Assert.Equal(rawLen, bounded!.Length);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeBounded >= rawLen);

        // SessionStore
        string sessionPath = Path.Combine(directory.Path, "saved_urls.json");
        File.WriteAllText(sessionPath, "{\"SchemaVersion\":1,\"ThreadUrls\":[],\"BoardUrls\":[],\"SuppressedThreadUrls\":[]}" + pad);
        long sessionLen = new FileInfo(sessionPath).Length;
        long beforeSession = Volatile.Read(ref local.DiskRead);
        SessionLoadResult session = await new SessionStore(directory.Path, lease).LoadAsync();
        Assert.False(session.Recovered);
        Assert.Null(session.Warning);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeSession >= sessionLen);

        // ProfileManifest
        string manifestPath = Path.Combine(directory.Path, ProfileManifest.FileName);
        File.WriteAllText(manifestPath,
            $"{{\"version\":1,\"profileId\":\"{Guid.NewGuid():D}\",\"generation\":\"{Guid.NewGuid():D}\",\"state\":\"ready\",\"parts\":{{}},\"externalMediaRoots\":[]}}" + pad);
        long manifestLen = new FileInfo(manifestPath).Length;
        long beforeManifest = Volatile.Read(ref local.DiskRead);
        Assert.NotNull(ProfileManifest.Read(directory.Path));
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeManifest >= manifestLen);

        // PostFilterStore
        string filtersPath = Path.Combine(directory.Path, "post-filters.json");
        File.WriteAllText(filtersPath, "{\"schemaVersion\":1,\"revision\":1,\"hiddenPostsAction\":\"stub\",\"rules\":[],\"hiddenPosts\":[]}" + pad);
        long filtersLen = new FileInfo(filtersPath).Length;
        long beforeFilters = Volatile.Read(ref local.DiskRead);
        Assert.Equal(PostFilterStoreState.Ready, new PostFilterStore(directory.Path, lease).Load().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeFilters >= filtersLen);

        // ReaderGroupStore
        string groupsPath = Path.Combine(directory.Path, "reader-groups.json");
        File.WriteAllText(groupsPath, "{\"schemaVersion\":1,\"revision\":1,\"groups\":[]}" + pad);
        long groupsLen = new FileInfo(groupsPath).Length;
        long beforeGroups = Volatile.Read(ref local.DiskRead);
        ReaderGroupsLoadResult groups = await new ReaderGroupStore(directory.Path, lease).LoadAsync();
        Assert.Equal(ReaderGroupsLoadState.Ready, groups.State);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeGroups >= groupsLen);

        // SavedArchiveSearchStore
        string searchesPath = Path.Combine(directory.Path, "archive-searches.json");
        File.WriteAllText(searchesPath, "{\"schemaVersion\":1,\"revision\":1,\"searches\":[]}" + pad);
        long searchesLen = new FileInfo(searchesPath).Length;
        long beforeSearches = Volatile.Read(ref local.DiskRead);
        Assert.Equal(SavedSearchStoreState.Ready, new SavedArchiveSearchStore(directory.Path, lease).Load().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeSearches >= searchesLen);

        // PostBookmarkStore
        string bookmarksPath = Path.Combine(directory.Path, "post-bookmarks.json");
        File.WriteAllText(bookmarksPath, "{\"schemaVersion\":1,\"revision\":1,\"bookmarks\":[]}" + pad);
        long bookmarksLen = new FileInfo(bookmarksPath).Length;
        long beforeBookmarks = Volatile.Read(ref local.DiskRead);
        Assert.Equal(1, PostBookmarkStore.ReadOnly(directory.Path, lease).Revision);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeBookmarks >= bookmarksLen);

        // ProfileRegistry
        string registryPath = Path.Combine(directory.Path, ProfileRegistry.FileName);
        File.WriteAllText(registryPath, "{\"schemaVersion\":1,\"profiles\":[]}" + pad);
        long registryLen = new FileInfo(registryPath).Length;
        long beforeRegistry = Volatile.Read(ref local.DiskRead);
        Assert.Equal(ProfileRegistryState.Valid, new ProfileRegistry(registryPath).Read().State);
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeRegistry >= registryLen);

        // ProfileBooruCatalogReadStream
        string catalogPath = Path.Combine(directory.Path, "catalog-sample.json");
        File.WriteAllText(catalogPath, "{}" + pad);
        long catalogLen = new FileInfo(catalogPath).Length;
        long beforeCatalog = Volatile.Read(ref local.DiskRead);
        using (FileStream stream = RegularProfileFile.OpenRead(catalogPath))
        using (ProfileBooruCatalogReadStream boundedStream = new(stream))
        {
            byte[] buffer = new byte[16 * 1024];
            while (boundedStream.Read(buffer, 0, buffer.Length) != 0) { }
        }
        Assert.True(Volatile.Read(ref local.DiskRead) - beforeCatalog >= catalogLen);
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
