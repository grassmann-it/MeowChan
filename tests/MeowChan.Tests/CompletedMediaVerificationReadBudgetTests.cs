using System.Reflection;
using MeowChan.Downloader;
using MeowChan.Storage;

namespace MeowChan.Tests;

// Without a durable file-version proof no receipt is ever kept, so the background recheck lane rereads saved files around
// the clock. The file rate alone let large videos read hundreds of MiB per minute; the read budget spaces the lane by bytes.
public sealed class CompletedMediaVerificationReadBudgetTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private const long MiB = 1L << 20;

    [Fact]
    public async Task TheReadBudgetIsASettingWithItsPlannedRange()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((64, 1, 4_096), (DownloadQueue.CompletedMediaVerificationReadDefaultMiBPerMinute,
            DownloadQueue.CompletedMediaVerificationReadMinMiBPerMinute, DownloadQueue.CompletedMediaVerificationReadMaxMiBPerMinute));
        Assert.Equal(DownloadQueue.CompletedMediaVerificationReadDefaultMiBPerMinute, queue.CompletedMediaVerificationReadMiBPerMinute);
        queue.CompletedMediaVerificationReadMiBPerMinute = 256;
        Assert.Equal(256, queue.CompletedMediaVerificationReadMiBPerMinute);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationReadMiBPerMinute = 0; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationReadMiBPerMinute = 4_097; });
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
        Assert.Equal(TimeSpan.FromMilliseconds(100), DownloadQueue.CompletedMediaVerificationSpacing(600, 4_096, 1 * MiB));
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

        Record(queue, 16 * MiB);
        Assert.Equal(TimeSpan.FromSeconds(15), queue.CompletedMediaVerificationDelay);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(5), queue.CompletedMediaVerificationDelay);

        // A larger budget releases the lane at once; a smaller one extends the wait for the same bytes.
        queue.CompletedMediaVerificationReadMiBPerMinute = 128;
        Assert.True(queue.CompletedMediaVerificationDelay <= TimeSpan.Zero);
        queue.CompletedMediaVerificationReadMiBPerMinute = 16;
        Assert.Equal(TimeSpan.FromSeconds(50), queue.CompletedMediaVerificationDelay);

        // A recheck that never read its file only spends its file slot.
        Record(queue, 0);
        Assert.Equal(TimeSpan.FromSeconds(1), queue.CompletedMediaVerificationDelay);
    }

    // A recheck is charged with what its integrity hashes read, also on the worker threads they run on; a download that
    // repaired the file (whose staging hash keeps the page cache) and the file now at the nominal path are not charged.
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
            Assert.Equal(12_345L, scope.Bytes);
            File.WriteAllBytes(path, new byte[99]); // a later file at the path changes nothing already charged
            Assert.Equal(12_345L, scope.Bytes);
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

    private static void Hash(string path, bool releaseCache)
    {
        MethodInfo hash = typeof(MediaStore).GetMethod("HashFile", Hidden)!;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        hash.Invoke(null, [stream, CancellationToken.None, null, Enum.ToObject(hash.GetParameters()[3].ParameterType, 0), null, releaseCache, null]);
    }

    private static void Record(DownloadQueue queue, long bytes)
    {
        object sync = typeof(DownloadQueue).GetField("_stateLock", Hidden)!.GetValue(queue)!;
        lock (sync) typeof(DownloadQueue).GetMethod("RecordCompletedMediaVerificationLocked", Hidden)!.Invoke(queue, [bytes]);
    }
}
