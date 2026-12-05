using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>
/// A hidden window returns memory after preview release and after subsequent bursts of download work.
/// </summary>
public sealed class HiddenMemoryTrimTests
{
    [Fact]
    public void MemoryIsReturnedOncePerHideAfterTheDelayAndNeverWhileVisible()
    {
        long now = 0;
        int returns = 0;
        PixelBufferRelease release = CreateRelease(() => now, () => returns++);
        release.Configure(30);

        release.Check();
        now = 100_000;
        release.Check();
        Assert.Equal(0, returns); // visible: idle previews are released, memory is not forced back

        release.SetWindowHidden(true);
        now = 110_000;
        release.Check();
        Assert.Equal(0, returns); // hidden for 10 s of 30 s
        now = 131_000;
        release.Check();
        Assert.Equal(1, returns);
        now = 400_000;
        release.Check();
        release.Check();
        Assert.Equal(1, returns); // once per hide, however long it lasts

        release.SetWindowHidden(false);
        now = 500_000;
        release.Check();
        Assert.Equal(1, returns);
        release.SetWindowHidden(true);
        now = 520_000;
        release.Check();
        Assert.Equal(1, returns);
        now = 531_000;
        release.Check();
        Assert.Equal(2, returns);
    }

    [Fact]
    public void MemoryIsReturnedAfterThePreviewsOfThatPassWereReleased()
    {
        long now = 0;
        List<string> order = new();
        PixelBufferRelease release = CreateRelease(() => now, () => order.Add("return"));
        release.Configure(30);
        using IDisposable registration = release.Register(() => 0, () => { order.Add("release"); return 1; });

        release.SetWindowHidden(true);
        now = 31_000;
        Assert.Equal(1, release.Check());

        Assert.Equal(["release", "return"], order);
    }

    [Fact]
    public void ADelayOfZeroReturnsMemoryWhenTheWindowIsHidden()
    {
        int returns = 0;
        PixelBufferRelease release = CreateRelease(() => 0, () => returns++);
        release.Configure(0);
        release.SetWindowHidden(true);
        Assert.Equal(1, returns);
        release.Check();
        Assert.Equal(1, returns);
    }

    [Fact]
    public void DownloadBurstRearmsTheTrimOnlyAfterAQuietPeriodInTheTray()
    {
        long now = 0;
        int returns = 0;
        (int Active, long Finished) downloads = (0, 100);
        PixelBufferRelease release = CreateRelease(() => now, () => returns++);
        release.Configure(30, downloadTrimAfterJobs: 4);
        release.SetWindowHidden(true, () => downloads);

        Check(30, expected: 1);
        downloads = (2, 102);
        Check(40, expected: 1);
        downloads = (0, 104);
        Check(50, expected: 1);
        Check(79, expected: 1);
        // A short additional download can finish between timer checks.
        downloads = (0, 105);
        Check(80, expected: 1);
        Check(110, expected: 1);
        Check(149, expected: 1);
        Check(150, expected: 2);
        Check(160, expected: 2);

        downloads = (0, 108);
        Check(170, expected: 2);
        Check(200, expected: 2);
        downloads = (0, 109);
        Check(210, expected: 2);
        Check(269, expected: 2);
        Check(270, expected: 3);
        Check(400, expected: 3);

        void Check(int seconds, int expected)
        {
            now = seconds * 1000L;
            release.Check();
            Assert.Equal(expected, returns);
        }
    }

    [Fact]
    public void FirstHiddenTrimRunsDuringDownloadsAndRepeatTrimsCanBeDisabled()
    {
        long now = 0;
        int returns = 0;
        (int Active, long Finished) downloads = (2, 0);
        PixelBufferRelease release = CreateRelease(() => now, () => returns++);
        release.Configure(30, downloadTrimAfterJobs: 0);
        release.SetWindowHidden(true, () => downloads);
        now = 30_000;
        release.Check();
        Assert.Equal(1, returns);

        downloads = (0, 100);
        release.Check();
        release.RearmHiddenMemoryReturn();
        now = 200_000;
        release.Check();
        Assert.Equal(1, returns);
    }

    [Fact]
    public void ShowingAndHidingAgainInvalidatesTheQueuedWorker()
    {
        Queue<Action> workers = new();
        int returns = 0;
        PixelBufferRelease release = CreateRelease(() => 0, () => returns++, workers.Enqueue);
        release.Configure(0);
        release.SetWindowHidden(true);
        release.Check();
        Assert.Single(workers);

        release.SetWindowHidden(false);
        release.SetWindowHidden(true);
        workers.Dequeue()();
        Assert.Equal(0, returns);

        release.Check();
        workers.Dequeue()();
        Assert.Equal(1, returns);
    }

    [Fact]
    public void ANewDownloadCancelsAQueuedWaveTrimAndZeroDelayStillRequiresQuiet()
    {
        Queue<Action> workers = new();
        long now = 0;
        int returns = 0;
        (int Active, long Finished) downloads = (0, 0);
        PixelBufferRelease release = CreateRelease(() => now, () => returns++, workers.Enqueue);
        release.Configure(0, downloadTrimAfterJobs: 1);
        release.SetWindowHidden(true, () => downloads);
        workers.Dequeue()();

        now = 120_000;
        downloads = (0, 1);
        release.Check();
        now = 134_999;
        release.Check();
        Assert.Empty(workers);
        now = 135_000;
        release.Check();
        Assert.Single(workers);

        downloads = (1, 1);
        workers.Dequeue()();
        Assert.Equal(1, returns);

        downloads = (0, 2);
        release.Check();
        now = 150_000;
        release.Check();
        workers.Dequeue()();
        Assert.Equal(2, returns);
        release.Check();
        Assert.Empty(workers);
    }

    [Fact]
    public void TheTrimWorkerChecksEligibilityBeforeDoingAnyWork()
    {
        Assert.False(HiddenMemoryTrim.Run(() => false));
        byte[] kept = new byte[256 * 1024];
        kept[^1] = 7;

        Assert.True(HiddenMemoryTrim.Run(() => true));
        Assert.Equal(7, kept[^1]);
    }

    [Fact]
    public void RearmingAfterBackgroundWorkAllowsAnotherHiddenMemoryReturnAfterDelay()
    {
        long now = 0;
        int returns = 0;
        PixelBufferRelease release = CreateRelease(() => now, () => returns++);
        release.Configure(30);

        // Rearming while visible does nothing.
        release.RearmHiddenMemoryReturn();
        now = 60_000;
        release.Check();
        Assert.Equal(0, returns);

        release.SetWindowHidden(true);
        now = 91_000;
        release.Check();
        Assert.Equal(1, returns);

        // Background download burst finishes while still hidden: wait one fresh delay, then trim once more.
        now = 200_000;
        release.RearmHiddenMemoryReturn();
        now = 220_000;
        release.Check();
        Assert.Equal(1, returns);
        now = 231_000;
        release.Check();
        Assert.Equal(2, returns);
        now = 300_000;
        release.Check();
        Assert.Equal(2, returns);
    }

    [Fact]
    public void PostBurstTrimRunsWithoutChangingHiddenTrimRuns()
    {
        long hiddenBefore = HiddenMemoryTrim.Runs;
        long postBurstBefore = HiddenMemoryTrim.PostBurstRuns;

        HiddenMemoryTrim.RunPostBurstTrim();

        Assert.Equal(hiddenBefore, HiddenMemoryTrim.Runs);
        Assert.Equal(postBurstBefore + 1, HiddenMemoryTrim.PostBurstRuns);
    }

    private static PixelBufferRelease CreateRelease(Func<long> now, Action returned, Action<Action>? queue = null)
        => new(now, queue ?? (work => work()), canTrim =>
        {
            if (!canTrim()) return false;
            returned();
            return true;
        });
}
