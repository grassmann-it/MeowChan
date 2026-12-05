using System.Reflection;
using MeowChan.Downloader;

namespace MeowChan.Tests;

// The first minutes of a session already read the most (restore, first checks, journal, archive). The background recheck
// lane stays idle for a start delay measured from the queue's creation; afterwards rate and read budget apply as before.
public sealed class CompletedMediaVerificationStartDelayTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task TheStartDelayIsASettingThatTheLibraryLeavesOff()
    {
        await using DownloadQueue queue = new(1, 1L << 30);
        Assert.Equal((180, 0, 3_600), (DownloadQueue.CompletedMediaVerificationStartDelayDefaultSeconds,
            DownloadQueue.CompletedMediaVerificationStartDelayMinSeconds, DownloadQueue.CompletedMediaVerificationStartDelayMaxSeconds));
        Assert.Equal(TimeSpan.Zero, queue.CompletedMediaVerificationStartDelay);
        Assert.Equal(TimeSpan.Zero, queue.CompletedMediaVerificationDelay);
        queue.CompletedMediaVerificationStartDelay = TimeSpan.FromMinutes(5);
        Assert.Equal(TimeSpan.FromMinutes(5), queue.CompletedMediaVerificationStartDelay);
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationStartDelay = TimeSpan.FromSeconds(-1); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { queue.CompletedMediaVerificationStartDelay = TimeSpan.FromSeconds(3_601); });
        Assert.Equal(TimeSpan.FromMinutes(5), queue.CompletedMediaVerificationStartDelay);
    }

    [Fact]
    public async Task TheLaneWaitsUntilTheDelayAfterCreationThenOnlyForItsPace()
    {
        BudgetTime clock = new();
        await using DownloadQueue queue = new(1, 1L << 30, timeProvider: clock);
        queue.CompletedMediaVerificationsPerMinute = 60;
        clock.Advance(TimeSpan.FromSeconds(30));
        // Measured from creation, not from the moment the setting is applied.
        queue.CompletedMediaVerificationStartDelay = TimeSpan.FromSeconds(180);
        Assert.Equal(TimeSpan.FromSeconds(150), queue.CompletedMediaVerificationDelay);

        // A recheck that finished meanwhile (for example under an earlier, shorter setting) does not shorten the delay.
        Record(queue, clock, 0);
        Assert.Equal(TimeSpan.FromSeconds(150), queue.CompletedMediaVerificationDelay);

        clock.Advance(TimeSpan.FromSeconds(150));
        Assert.Equal(TimeSpan.Zero, queue.CompletedMediaVerificationDelay);
        // After the delay only the pace of the last recheck counts.
        Record(queue, clock, 32L << 20);
        Assert.Equal(TimeSpan.FromSeconds(30), queue.CompletedMediaVerificationDelay);

        // Zero restores the immediate start.
        queue.CompletedMediaVerificationStartDelay = TimeSpan.Zero;
        Assert.Equal(TimeSpan.FromSeconds(30), queue.CompletedMediaVerificationDelay);
    }

    private static void Record(DownloadQueue queue, BudgetTime clock, long bytes)
    {
        object sync = typeof(DownloadQueue).GetField("_stateLock", Hidden)!.GetValue(queue)!;
        lock (sync) typeof(DownloadQueue).GetMethod("RecordCompletedMediaVerificationLocked", Hidden)!.Invoke(queue, [bytes, clock.GetTimestamp()]);
    }
}
