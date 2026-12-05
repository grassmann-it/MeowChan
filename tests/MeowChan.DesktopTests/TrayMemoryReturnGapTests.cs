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
        PixelBufferRelease release = new(() => now, () => hiddenReturns++);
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
        PixelBufferRelease release = new(() => now, () => hiddenReturns++);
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
        PixelBufferRelease release = new(() => now, () => returns++);
        release.Configure(20, downloadTrimAfterJobs: 3);

        release.SetWindowHidden(true, () => downloads);
        now = 10_000;
        // Redundant SetWindowHidden(true) must not reset the hide timestamp.
        release.SetWindowHidden(true, () => downloads);
        now = 20_000;
        release.Check();
        Assert.Equal(1, returns);

        // Cycle 2: 2 finished jobs are below threshold (3); the 3rd job plus 20 s quiet triggers trim #2.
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
        now = 85_000;
        release.Check();
        Assert.Equal(2, returns);

        // Cycle 3: another 3 jobs plus quiet window triggers trim #3.
        downloads = (1, 15);
        now = 90_000;
        release.Check();
        downloads = (0, 16);
        now = 95_000;
        release.Check();
        Assert.Equal(2, returns);
        now = 115_000;
        release.Check();
        Assert.Equal(3, returns);

        // Negative delay clamps to 0; RearmHiddenMemoryReturn fires immediately at delay 0 when hidden.
        release.Configure(-5, downloadTrimAfterJobs: 3);
        Assert.Equal(TimeSpan.Zero, release.Delay);
        release.RearmHiddenMemoryReturn();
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
}
