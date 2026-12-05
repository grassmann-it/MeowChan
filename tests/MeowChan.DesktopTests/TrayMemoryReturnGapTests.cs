using System.Text.Json;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class TrayMemoryReturnGapTests
{
    [Fact]
    public void IdleTargetsReleaseWhenUnleasedWhileVisibleWithoutTriggeringHiddenMemoryReturn()
    {
        long now = 0;
        int hiddenReturns = 0;
        int openLeases = 1;
        int releaseCalls = 0;
        PixelBufferRelease release = CreateRelease(() => now, () => hiddenReturns++);
        release.Configure(30);
        Assert.Equal(TimeSpan.FromSeconds(30), release.Delay);
        using IDisposable reg = release.Register(() => openLeases, () => { releaseCalls++; return 2; });

        // Active leases keep the target from becoming idle even after long periods.
        Assert.Equal(0, release.Check());
        now = 120_000;
        Assert.Equal(0, release.Check());
        Assert.Equal(0, releaseCalls);
        Assert.Equal(0, hiddenReturns);

        // Once leases drop to zero, the idle countdown starts from that check and releases after 30 s.
        openLeases = 0;
        Assert.Equal(0, release.Check());
        now = 149_000;
        Assert.Equal(0, release.Check());
        Assert.Equal(0, releaseCalls);

        now = 150_000;
        Assert.Equal(2, release.Check());
        Assert.Equal(1, releaseCalls);
        Assert.Equal(0, hiddenReturns); // Still visible: hidden GC/native trim must never run.
    }

    [Fact]
    public void FailingRegisteredTargetDoesNotBlockSiblingReleaseOrHiddenReturnAndDisposeUnregisters()
    {
        long now = 0;
        int hiddenReturns = 0;
        int goodReleases = 0;
        PixelBufferRelease release = CreateRelease(() => now, () => hiddenReturns++);
        release.Configure(10);

        using IDisposable badLeases = release.Register(() => throw new InvalidOperationException("lease probe failed"), () => 1);
        using IDisposable badRelease = release.Register(() => 0, () => throw new InvalidOperationException("release failed"));
        using IDisposable good = release.Register(() => 0, () => { goodReleases++; return 3; });

        release.SetWindowHidden(true);
        now = 10_000;
        Assert.Equal(3, release.Check());
        Assert.Equal(1, goodReleases);
        Assert.Equal(1, hiddenReturns);

        // Disposing the registration detaches it so later checks never invoke it again.
        good.Dispose();
        good.Dispose();
        now = 25_000;
        Assert.Equal(0, release.Check());
        Assert.Equal(1, goodReleases);
    }

    [Fact]
    public void IdempotentHideAndMultipleDownloadTrimCyclesHonorThresholdAndNegativeDelayClampsToZero()
    {
        long now = 0;
        int returns = 0;
        (int Active, long Finished) downloads = (0, 10);
        PixelBufferRelease release = CreateRelease(() => now, () => returns++);
        release.Configure(20, downloadTrimAfterJobs: 3);

        release.SetWindowHidden(true, () => downloads);
        now = 10_000;
        // Redundant SetWindowHidden(true) must not reset the hide timestamp.
        release.SetWindowHidden(true, () => downloads);
        now = 20_000;
        release.Check();
        Assert.Equal(1, returns);

        // Two finished jobs are below threshold. The third must also satisfy the cooldown and quiet delay.
        downloads = (0, 12);
        now = 30_000;
        release.Check();
        now = 60_000;
        release.Check();
        Assert.Equal(1, returns);

        downloads = (0, 13);
        now = 65_000;
        release.Check();
        Assert.Equal(1, returns);
        now = 139_999;
        release.Check();
        Assert.Equal(1, returns);
        now = 140_000;
        release.Check();
        Assert.Equal(2, returns);

        // The next wave needs a fresh idle window and a full cooldown.
        downloads = (1, 15);
        now = 240_000;
        release.Check();
        downloads = (0, 16);
        now = 250_000;
        release.Check();
        now = 269_999;
        release.Check();
        Assert.Equal(2, returns);
        now = 270_000;
        release.Check();
        Assert.Equal(3, returns);

        // A zero delay from a negative setting still respects the wave cooldown.
        release.Configure(-5, downloadTrimAfterJobs: 3);
        Assert.Equal(TimeSpan.Zero, release.Delay);
        now = 380_000;
        release.RearmHiddenMemoryReturn();
        now = 394_999;
        release.Check();
        Assert.Equal(3, returns);
        now = 395_000;
        release.Check();
        Assert.Equal(4, returns);

        // While visible, RearmHiddenMemoryReturn is a no-op even at delay 0.
        release.SetWindowHidden(false);
        release.RearmHiddenMemoryReturn();
        Assert.Equal(4, returns);
    }

    [Theory]
    [InlineData(Config.DownloadTrimAfterJobsMinimum)]
    [InlineData(Config.DownloadTrimAfterJobsDefault)]
    [InlineData(Config.DownloadTrimAfterJobsMaximum)]
    public void DownloadTrimAfterJobsSurvivesCloneCopiesPersistenceAndPortableExport(int value)
    {
        using TempDirectory directory = new();
        Assert.Equal((32, 0, 4096), (Config.DownloadTrimAfterJobsDefault,
            Config.DownloadTrimAfterJobsMinimum, Config.DownloadTrimAfterJobsMaximum));

        Config original = new() { DownloadTrimAfterJobs = value };
        original.Validate();
        Config draft = original.Clone();
        Config live = new();
        live.CopySettingsFieldsFrom(draft);
        Config copy = new();
        copy.CopyFrom(live);
        copy.SaveConfig(directory.Path);
        Config loaded = Config.LoadConfig(directory.Path);
        Assert.Null(loaded.LoadWarning);

        var export = SettingsTransfer.Export(loaded);
        Assert.Equal(value, export[nameof(Config.DownloadTrimAfterJobs)]!.GetValue<int>());
        Config restored = JsonSerializer.Deserialize(export.ToJsonString(), ConfigJsonContext.Default.Config)!;
        restored.Validate();

        foreach (Config config in new[] { draft, live, copy, loaded, restored })
            Assert.Equal(value, config.DownloadTrimAfterJobs);
    }

    [Fact]
    public void DownloadTrimAfterJobsRejectsOutOfRangeEditsAndClampsStoredJsonValues()
    {
        Config live = new() { DownloadTrimAfterJobs = 64 };
        foreach (int invalidValue in new[] { -1, 4097, int.MinValue, int.MaxValue })
        {
            Config candidate = new() { DownloadTrimAfterJobs = invalidValue };
            Assert.Equal(nameof(Config.DownloadTrimAfterJobs), Assert.Throws<ArgumentOutOfRangeException>(candidate.Validate).ParamName);
            Assert.Equal(nameof(Config.DownloadTrimAfterJobs),
                Assert.Throws<ArgumentOutOfRangeException>(() => live.CopySettingsFieldsFrom(candidate)).ParamName);
            Assert.Equal(64, live.DownloadTrimAfterJobs);
        }

        // Stored JSON values clamp in OnDeserialized so hand-edited/newer files stay loadable.
        Config clampedLow = JsonSerializer.Deserialize("{\"DownloadTrimAfterJobs\":-10}", ConfigJsonContext.Default.Config)!;
        Config clampedHigh = JsonSerializer.Deserialize("{\"DownloadTrimAfterJobs\":99999}", ConfigJsonContext.Default.Config)!;
        Assert.Equal(Config.DownloadTrimAfterJobsMinimum, clampedLow.DownloadTrimAfterJobs);
        Assert.Equal(Config.DownloadTrimAfterJobsMaximum, clampedHigh.DownloadTrimAfterJobs);
    }

    private static PixelBufferRelease CreateRelease(Func<long> now, Action returned)
        => new(now, work => work(), canTrim =>
        {
            if (!canTrim()) return false;
            returned();
            return true;
        });
}
