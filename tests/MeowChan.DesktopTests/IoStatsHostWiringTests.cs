using System.Diagnostics;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Stats;
using MeowChan.Interfaces;

namespace MeowChan.DesktopTests;

/// <summary>The session host connects the hub to the profile, the queue and the settings, with a hub of the test's own.</summary>
public sealed class IoStatsHostWiringTests
{
    private const long MiB = 1024 * 1024;

    [Fact]
    public async Task WithTheHeaderGraphOffOnlyAnActiveTrayUsesTheBackgroundInterval()
    {
        using TempDirectory directory = new();
        new Config
        {
            AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(directory.Path, "media"),
            StatsHeaderGraph = "Off", StatsTrayTooltip = true, StatsPersist = false, StatsBackgroundIntervalMs = 30_000
        }.SaveConfig(directory.Path);
        using IoStatsHub hub = new(new IoFakeSource(), new IoManualClock(DateTimeOffset.UnixEpoch));
        await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), ioStats: hub);
        await host.StartAsync();
        bool active = false;
        using IDisposable activity = hub.Attach(null, () => new IoActivity(active ? 1 : 0, 0, 0));
        using var tray = hub.Subscribe(IoStatsVisibility.Tray);
        Assert.Equal(0, hub.ActiveTimerCount);

        active = true;
        hub.NotifyActivityChanged();
        Assert.Equal((IoStatsVisibility.Tray, 30_000), (hub.SamplingMode, hub.SamplingIntervalMs));

        await host.SaveViewPreferencesAsync(config => config.StatsHeaderGraph = "Auto");
        Assert.Equal((IoStatsVisibility.HiddenWindow, host.Config.StatsSampleIntervalMs), (hub.SamplingMode, hub.SamplingIntervalMs));
        await host.SaveViewPreferencesAsync(config => config.StatsHeaderGraph = "Off");
        Assert.Equal((IoStatsVisibility.Tray, 30_000), (hub.SamplingMode, hub.SamplingIntervalMs));
    }

    private static async Task<TimeSpan> WaitPhaseAsync(Task task, TimeSpan timeout, string phase, Func<string> describe)
    {
        Stopwatch sw = Stopwatch.StartNew();
        try { await task.WaitAsync(timeout); return sw.Elapsed; }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"Timed out after {sw.Elapsed.TotalMilliseconds:F0} ms (budget {timeout.TotalSeconds:F0} s) in {phase}: {describe()}", error);
        }
    }

    [Fact]
    public async Task TheHostConfiguresTheHubFollowsSettingsChangesAndWritesTheTotalsAtShutdown()
    {
        using TempDirectory directory = new();
        new Config
        {
            AutomaticUpdateChecks = false, SaveUrlsOnExit = false, DownloadPath = Path.Combine(directory.Path, "media"),
            StatsHistorySamples = 77, StatsRetentionDays = 7
        }.SaveConfig(directory.Path);
        IoManualClock clock = new(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        IoFakeSource source = new();
        using IoStatsHub hub = new(source, clock);
        string file = Path.Combine(directory.Path, IoStatsStore.FileName);
        TimeSpan timeout = TimeSpan.FromSeconds(15);
        TimeSpan start1Elapsed = default, applyElapsed = default, start2Elapsed = default;
        {
            await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), ioStats: hub);
            string Describe() =>
                $"phases(start1={start1Elapsed.TotalMilliseconds:F0}ms, apply={applyElapsed.TotalMilliseconds:F0}ms), "
                + host.DescribeFinalWriteFlushState();
            start1Elapsed = await WaitPhaseAsync(host.StartAsync(), timeout, "start-1", Describe);
            Assert.Same(hub, host.IoStats);
            Assert.Equal((77, 7, true), (hub.Options.HistorySamples, hub.Options.RetentionDays, hub.Options.Persist));
            Assert.Equal(PerformanceMonitorMode.Hidden, host.PerformanceMonitor.CurrentMode);
            Assert.Equal((1, IoStatsVisibility.HiddenWindow), (hub.ActiveTimerCount, hub.SamplingMode));
            int sampled = 0;
            hub.Sampled += () => sampled++;
            source.Add("4chan", net: 5 * MiB, diskRead: 2 * MiB, diskWritten: 3 * MiB, requests: 3);
            clock.Advance(TimeSpan.FromMilliseconds(hub.SamplingIntervalMs));
            Assert.Equal(0, sampled);
            IoStatsSnapshot recorded = hub.Snapshot();
            Assert.Equal(5 * MiB, recorded.Total.Session.NetDown);
            Assert.Equal(2 * MiB, Assert.Single(recorded.Series.DiskRead));
            Assert.Equal(3 * MiB, Assert.Single(recorded.Series.DiskWrite));
            using var display = hub.Subscribe(IoStatsVisibility.Window);
            Assert.Equal(5 * MiB, Assert.Single(hub.Live(withSeries: true).Series.NetDown));
            display.Visibility = IoStatsVisibility.None;
            source.Add("4chan", netUp: MiB, diskRead: 4 * MiB);
            clock.Advance(TimeSpan.FromMilliseconds(hub.SamplingIntervalMs));
            Assert.Equal(IoStatsVisibility.HiddenWindow, hub.SamplingMode);
            Assert.Equal(0, sampled);
            display.Visibility = IoStatsVisibility.Window;
            IoSeries restored = hub.Live(withSeries: true).Series;
            Assert.Equal(new[] { 0f, (float)MiB }, restored.NetUp);
            Assert.Equal(new[] { (float)(2 * MiB), (float)(4 * MiB) }, restored.DiskRead);
            display.Visibility = IoStatsVisibility.None;

            Config draft = host.Config.Clone();
            draft.StatsSampleIntervalMs = 2500;
            draft.StatsPersist = true;
            draft.StatsRetentionDays = 14;
            draft.PerfRecordInBackground = false;
            applyElapsed = await WaitPhaseAsync(host.ApplySettingsAsync(draft), timeout, "apply-settings", Describe);
            Assert.Equal((2500, 14), (hub.Options.SampleIntervalMs, hub.Options.RetentionDays));
            Assert.Equal(PerformanceMonitorMode.None, host.PerformanceMonitor.CurrentMode);

            Assert.False(File.Exists(file));
        }
        // Stopping the host folds in the last counts and writes them once.
        Assert.True(File.Exists(file));
        Assert.Contains("\"down\":" + 5 * MiB, File.ReadAllText(file));
        Assert.Equal(0, hub.ActiveTimerCount);

        {
            await using DesktopSessionHost host = new(directory.Path, Array.Empty<IImageBoard>(), ioStats: hub);
            string Describe() =>
                $"phases(start1={start1Elapsed.TotalMilliseconds:F0}ms, apply={applyElapsed.TotalMilliseconds:F0}ms, start2={start2Elapsed.TotalMilliseconds:F0}ms), "
                + host.DescribeFinalWriteFlushState();
            start2Elapsed = await WaitPhaseAsync(host.StartAsync(), timeout, "start-2", Describe);
            Assert.Equal(5 * MiB, hub.Snapshot().Total.Today.NetDown);
        }
    }
}
