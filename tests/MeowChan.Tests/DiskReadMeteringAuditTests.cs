using System.Security.Cryptography;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Storage;

namespace MeowChan.Tests;

public sealed class DiskReadMeteringAuditTests
{
    private const long MiB = 1L << 20;

    private static DownloadItem CreateItem(IImageBoard board, string directory, string mediaId, byte[] payload)
    {
        IThread thread = board.GetThread(new Uri("https://audit.test/g/thread/123"));
        return new DownloadItem(new Uri($"https://audit.test/media/{mediaId}.bin"),
            Path.Combine(directory, mediaId + ".bin"), board, thread, mediaId,
            expectedSize: payload.Length, expectedMd5: Convert.ToBase64String(MD5.HashData(payload)),
            originalFileName: mediaId + ".bin", legacyPath: null);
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
}
