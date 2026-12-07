using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

// Without a durable file-version proof no receipt is ever kept, so the background recheck lane rereads saved files around
// the clock. The file rate alone let large videos read hundreds of MiB per minute; the read budget spaces the lane by bytes.
[Collection("PerformanceDiagnostics")]
public sealed class CompletedMediaVerificationReadBudgetTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private const long MiB = 1L << 20;

    [Fact]
    public async Task TheReadBudgetIsASettingWithItsPlannedRange()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((64, 1, 256), (DownloadQueue.CompletedMediaVerificationReadDefaultMiBPerMinute,
            DownloadQueue.CompletedMediaVerificationReadMinMiBPerMinute, DownloadQueue.CompletedMediaVerificationReadMaxMiBPerMinute));
        Assert.Equal(DownloadQueue.CompletedMediaVerificationReadDefaultMiBPerMinute, queue.CompletedMediaVerificationReadMiBPerMinute);
        queue.CompletedMediaVerificationReadMiBPerMinute = 256;
        Assert.Equal(256, queue.CompletedMediaVerificationReadMiBPerMinute);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationReadMiBPerMinute = 0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationReadMiBPerMinute = 257; });
        Assert.Equal(256, queue.CompletedMediaVerificationReadMiBPerMinute);
    }

    [Fact]
    public void TheSpacingIsTheLongerOfTheFileSlotAndTheTimeTheBudgetNeedsForTheLastFile()
    {
        // Small files keep the file rate: 60 per minute is one second apart.
        Assert.Equal(TimeSpan.FromSeconds(1), DownloadQueue.CompletedMediaVerificationSpacing(60, 64, 0));
        Assert.Equal(TimeSpan.FromSeconds(1), DownloadQueue.CompletedMediaVerificationSpacing(60, 64, 1 * MiB));
        // A 32 MiB video at 64 MiB per minute holds the lane for half a minute.
        Assert.Equal(TimeSpan.FromSeconds(30), DownloadQueue.CompletedMediaVerificationSpacing(60, 64, 32 * MiB));
        // The maximum budget leaves the file rate in charge for ordinary files.
        Assert.Equal(TimeSpan.FromMilliseconds(100), DownloadQueue.CompletedMediaVerificationSpacing(600, 256, MiB / 4));
        // Negative or absurd sizes neither shorten the slot nor overflow.
        Assert.Equal(TimeSpan.FromMinutes(1), DownloadQueue.CompletedMediaVerificationSpacing(1, 64, -5));
        Assert.Equal(TimeSpan.FromMinutes(10), DownloadQueue.CompletedMediaVerificationSpacing(1, 1, long.MaxValue));
    }

    [Fact]
    public void OneLargeFileHoldsTheLaneForAtMostTheMaximumPause()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), DownloadQueue.CompletedMediaVerificationMaxReadPause);
        // 2 GiB at the smallest budget would be 34 hours, at the default budget 32 minutes.
        Assert.Equal(TimeSpan.FromMinutes(10), DownloadQueue.CompletedMediaVerificationSpacing(60, 1, 2048 * MiB));
        Assert.Equal(TimeSpan.FromMinutes(10), DownloadQueue.CompletedMediaVerificationSpacing(60, 64, 2048 * MiB));
        // Below the cap the budget applies unchanged: 320 MiB at 64 MiB per minute is five minutes.
        Assert.Equal(TimeSpan.FromMinutes(5), DownloadQueue.CompletedMediaVerificationSpacing(60, 64, 320 * MiB));
    }

    [Fact]
    public async Task TheLaneWaitsForTheBytesOfItsLastRecheckAndFollowsABudgetChange()
    {
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.CompletedMediaVerificationsPerMinute = 60;
        Assert.Equal(TimeSpan.Zero, queue.CompletedMediaVerificationDelay);

        Record(queue, clock, 16 * MiB);
        Assert.Equal(TimeSpan.FromSeconds(15), queue.CompletedMediaVerificationDelay);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(5), queue.CompletedMediaVerificationDelay);

        // A larger budget releases the lane at once; a smaller one extends the wait for the same bytes.
        queue.CompletedMediaVerificationReadMiBPerMinute = 128;
        Assert.True(queue.CompletedMediaVerificationDelay <= TimeSpan.Zero);
        queue.CompletedMediaVerificationReadMiBPerMinute = 16;
        Assert.Equal(TimeSpan.FromSeconds(50), queue.CompletedMediaVerificationDelay);

        // A recheck that never read its file only spends its file slot.
        Record(queue, clock, 0);
        Assert.Equal(TimeSpan.FromSeconds(1), queue.CompletedMediaVerificationDelay);
    }

    // A recheck charges every local hash in its scope, including staging reads that keep the page cache.
    // The total follows asynchronous work and records only bytes already read, even if the file is replaced later.
    [Fact]
    public async Task TheChargedBytesAreWhatTheIntegrityHashesOfTheRecheckActuallyRead()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "m.bin");
        File.WriteAllBytes(path, new byte[12_345]);

        using (IntegrityReadMeter.Scope scope = IntegrityReadMeter.Measure())
        {
            await Task.Run(() => Hash(path, releaseCache: true));
            Hash(path, releaseCache: false);
            Assert.Equal(24_690L, scope.Bytes);
            File.WriteAllBytes(path, new byte[99]); // a later file at the path changes nothing already charged
            Assert.Equal(24_690L, scope.Bytes);
        }

        // Outside a scope nothing is counted; a scope only sees its own flow.
        using IntegrityReadMeter.Scope other = IntegrityReadMeter.Measure();
        await Task.Run(() =>
        {
            using IntegrityReadMeter.Scope inner = IntegrityReadMeter.Measure();
            Hash(path, releaseCache: true);
            Assert.Equal(99L, inner.Bytes);
        });
        Assert.Equal(0L, other.Bytes);
    }

    [Fact]
    public async Task LargeOriginalStopsWithinOneReadBlockBeforeTheClockAdvances()
    {
        using TempDirectory directory = new();
        string path = Path.Combine(directory.Path, "video.bin");
        using (var file = File.Create(path)) file.SetLength(64 * MiB);
        BudgetTime clock = new();
        var limiter = new BandwidthLimiter(MiB, clock);
        using var cancel = new CancellationTokenSource();
        var counters = new MeowChan.Http.SourceCounters();
        using var scope = IntegrityReadMeter.Measure(limiter);
        var reading = Task.Run(() =>
        {
            var hash = typeof(MediaStore).GetMethod("HashFile", Hidden)!;
            using var stream = File.OpenRead(path);
            hash.Invoke(null, [stream, cancel.Token, counters, Enum.ToObject(hash.GetParameters()[3].ParameterType, 0), null, true, false]);
        });
        try
        {
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(1d / 16));
            Assert.Equal(65536L, Interlocked.Read(ref counters.DiskRead));
            clock.Advance(TimeSpan.FromSeconds(1d / 16));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(2d / 16));
            Assert.Equal(131072L, Interlocked.Read(ref counters.DiskRead));
        }
        finally { cancel.Cancel(); }
        var error = await Assert.ThrowsAsync<TargetInvocationException>(() => reading.WaitAsync(TestWait.Timeout));
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.Equal(131072L, scope.Bytes);
    }

    [Fact]
    public async Task AMinuteOfReceiptReadsTracksActualBlocksAlongsideFolderAndPreviewReads()
    {
        const int block = 64 * 1024;
        const int rate = 4;
        const int blocksInMinute = rate * (int)MiB / block;
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.CompletedMediaVerificationReadMiBPerMinute = rate;
        LocalMediaReadBudget folder = new(clock) { MiBPerMinute = 1 };
        byte[] buffer = new byte[block];
        using CancellationTokenSource stop = new(TestWait.Timeout);
        using MemoryStream original = new(new byte[(blocksInMinute + 1) * block]);
        using GalleryDiskReadStream folderSource = new(new MemoryStream(new byte[2 * (int)MiB]), lane: MediaReadLane.FolderAndPhotoHash);
        using GalleryDiskReadStream imageSource = new(new MemoryStream(new byte[2 * (int)MiB]), lane: MediaReadLane.Image);
        MediaReadTotals before = MediaReadAttribution.Capture();
        TimeSpan minute = TimeSpan.FromMinutes(1);
        TimeSpan blockDelay;
        using (IntegrityReadMeter.Scope reads = queue.MeasureCompletedMediaReads(migration: false))
        using (BudgetedMediaReadStream receipt = Assert.IsType<BudgetedMediaReadStream>(
            BudgetedMediaReadStream.ForVerification(original, stop.Token)))
        {
            long perSecond = reads.Limiter!.MaxBytesPerSecond;
            blockDelay = TimeSpan.FromTicks((long)Math.Ceiling((decimal)block * TimeSpan.TicksPerSecond / perSecond));
            for (int step = 0; step < blocksInMinute; step++)
            {
                TimeSpan elapsed = TimeSpan.FromTicks(clock.GetTimestamp());
                Task<int> pending = receipt.ReadAsync(buffer.AsMemory(), stop.Token).AsTask();
                await clock.WaitForTimerAtAsync(elapsed + blockDelay);
                while (folder.TryTake(block, out _)) Assert.Equal(block, folderSource.Read(buffer.AsSpan()));
                if (step < 32) Assert.Equal(block, imageSource.Read(buffer.AsSpan()));
                if (step == blocksInMinute - 1)
                {
                    clock.Advance(minute - elapsed);
                    MediaReadTotals delta = MediaReadAttribution.Capture().Since(before);
                    Assert.InRange(delta.Receipt, rate * MiB, rate * MiB + block + (long)Math.Ceiling(reads.Limiter.BurstBytes));
                    Assert.InRange(delta.FolderAndPhotoHash, MiB, MiB + LocalMediaReadBudget.BlockBytes);
                    Assert.Equal(2 * MiB, delta.Image);
                    Assert.Equal(0, delta.Legacy);
                    clock.Advance(elapsed + blockDelay - minute);
                }
                else clock.Advance(blockDelay);
                Assert.Equal(block, await pending.WaitAsync(TestWait.Timeout));
            }
            Assert.Equal(rate * MiB, reads.Bytes);
        }
        using IntegrityReadMeter.Scope legacy = queue.MeasureCompletedMediaReads(migration: true);
        using BudgetedMediaReadStream migration = Assert.IsType<BudgetedMediaReadStream>(
            BudgetedMediaReadStream.ForVerification(original, stop.Token));
        TimeSpan legacyStart = TimeSpan.FromTicks(clock.GetTimestamp());
        Task<int> oneLegacyRead = migration.ReadAsync(buffer.AsMemory(), stop.Token).AsTask();
        await clock.WaitForTimerAtAsync(legacyStart + blockDelay);
        clock.Advance(blockDelay);
        Assert.Equal(block, await oneLegacyRead.WaitAsync(TestWait.Timeout));
        Assert.Equal(block, MediaReadAttribution.Capture().Since(before).Legacy);
    }

    private static void Hash(string path, bool releaseCache)
    {
        MethodInfo hash = typeof(MediaStore).GetMethod("HashFile", Hidden)!;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        hash.Invoke(null, [stream, CancellationToken.None, null, Enum.ToObject(hash.GetParameters()[3].ParameterType, 0), null, releaseCache, false]);
    }

    private static void Record(DownloadQueue queue, BudgetTime clock, long bytes)
    {
        object sync = typeof(DownloadQueue).GetField("_stateLock", Hidden)!.GetValue(queue)!;
        lock (sync) typeof(DownloadQueue).GetMethod("RecordCompletedMediaVerificationLocked", Hidden)!.Invoke(queue, [bytes, clock.GetTimestamp()]);
    }
}
