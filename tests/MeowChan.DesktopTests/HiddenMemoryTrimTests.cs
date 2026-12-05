using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>
/// A window hidden for the release delay returns memory to the operating system once per hide: after the release pass,
/// never while the window is visible, and again only after the window was shown and hidden again.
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
