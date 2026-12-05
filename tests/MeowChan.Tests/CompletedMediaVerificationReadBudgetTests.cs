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
        Assert.True(DownloadQueue.CompletedMediaVerificationSpacing(1, 1, long.MaxValue) > TimeSpan.FromDays(365));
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

    [Fact]
    public void TheChargedBytesAreTheCommittedLengthOrTheSizeOfTheRecheckedFile()
    {
        using TempDirectory directory = new();
        using StubImageBoard board = new();
        string url = "https://stub.test/g/thread/123", path = Path.Combine(directory.Path, "m.bin");
        File.WriteAllBytes(path, new byte[12_345]);
        ProbeThread thread = new(board.Board, new Uri(url));
        DownloadItem item = new(new Uri("https://stub.test/m.bin"), path, board, thread, "m");

        Assert.Equal(0L, Bytes(item, new MediaCommitResult(path, 99, new string('a', 64), Reused: true), read: false));
        Assert.Equal(99L, Bytes(item, new MediaCommitResult(path, 99, new string('a', 64), Reused: true), read: true));
        Assert.Equal(12_345L, Bytes(item, null, read: true));
        File.Delete(path);
        Assert.Equal(0L, Bytes(item, null, read: true));
    }

    private static void Record(DownloadQueue queue, long bytes)
    {
        object sync = typeof(DownloadQueue).GetField("_stateLock", Hidden)!.GetValue(queue)!;
        lock (sync) typeof(DownloadQueue).GetMethod("RecordCompletedMediaVerificationLocked", Hidden)!.Invoke(queue, [bytes]);
    }

    private static long Bytes(DownloadItem item, MediaCommitResult? committed, bool read) =>
        (long)typeof(DownloadQueue).GetMethod("CompletedMediaVerificationBytes", Hidden)!.Invoke(null, [item, committed, read])!;
}
