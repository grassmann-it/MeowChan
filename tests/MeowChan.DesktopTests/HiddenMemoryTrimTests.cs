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
        PixelBufferRelease release = new(() => now, () => returns++);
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
        PixelBufferRelease release = new(() => now, () => order.Add("return"));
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
        PixelBufferRelease release = new(() => 0, () => returns++);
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
        PixelBufferRelease release = new(() => now, () => returns++);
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
        Check(110, expected: 2);
        Check(160, expected: 2);

        downloads = (0, 108);
        Check(170, expected: 2);
        Check(200, expected: 2);
        downloads = (0, 109);
        Check(210, expected: 2);
        release.SetWindowHidden(false);
        Check(250, expected: 2);

        void Check(int seconds, int expected)
        {
            now = seconds * 1000L;
            release.Check();
            Assert.Equal(expected, returns);
        }
    }

    [Fact]
    public void FirstHiddenTrimWaitsForRunningDownloadsAndRepeatTrimsCanBeDisabled()
    {
        long now = 0;
        int returns = 0;
        (int Active, long Finished) downloads = (2, 0);
        PixelBufferRelease release = new(() => now, () => returns++);
        release.Configure(30, downloadTrimAfterJobs: 0);
        release.SetWindowHidden(true, () => downloads);
        now = 30_000;
        release.Check();
        Assert.Equal(0, returns);

        downloads = (0, 2);
        release.Check();
        now = 60_000;
        release.Check();
        Assert.Equal(1, returns);

        downloads = (0, 100);
        release.Check();
        now = 90_000;
        release.Check();
        Assert.Equal(1, returns);
    }

    [Fact]
    public void TheTrimCompletesAndLeavesTheProcessUsable()
    {
        long before = HiddenMemoryTrim.Runs;
        byte[] kept = new byte[256 * 1024];
        kept[^1] = 7;

        HiddenMemoryTrim.Run();

        Assert.Equal(before + 1, HiddenMemoryTrim.Runs);
        Assert.Equal(7, kept[^1]);
    }

    [Fact]
    public void RearmingAfterBackgroundWorkAllowsAnotherHiddenMemoryReturnAfterDelay()
    {
        long now = 0;
        int returns = 0;
        PixelBufferRelease release = new(() => now, () => returns++);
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
}
