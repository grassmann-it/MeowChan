using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>
/// P53-PERF-V11: the hidden shell (P-008), the session projection (P-055), inactive UI services (P-090), input and
/// layout (P-091) and the view-preference/statistics path (P-093).
/// </summary>
[Collection("Localization")]
public sealed partial class HiddenShellAndPreferenceFlushTests
{
    // ---- P-008 · hidden shell ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenShellSkipsRowReconciliationAndAppliesTheNewestProjectionOnceOnRestore(bool minimize)
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            await WaitIdleRowsAsync(main);
            int framesBefore = main.SessionRowFramesBegun;

            if (minimize) main.WindowState = WindowState.Minimized; else main.Hide();
            Assert.True(main.ShellHidden);

            // Several published projections while hidden: the tray stays current, no row frame begins.
            for (int i = 0; i < 4; i++) await host.SetPausedAsync(i % 2 == 0);
            await BooruTestSupport.WaitAsync(() => main.HiddenSessionProjectionsSkipped > 0, "a deferred hidden projection");
            await Task.Delay(300);
            Assert.Equal(framesBefore, main.SessionRowFramesBegun);

            if (minimize) main.WindowState = WindowState.Normal; else main.Show();
            Assert.False(main.ShellHidden);
            await BooruTestSupport.WaitAsync(() => main.SessionRowFramesBegun == framesBefore + 1, "one reconciliation on restore");
            await WaitIdleRowsAsync(main);
            await Task.Delay(300);
            Assert.Equal(framesBefore + 1, main.SessionRowFramesBegun);
        });
    }

    [Fact]
    public void RestoreWithoutAHiddenProjectionDoesNotReconcileRows()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (_, main) =>
        {
            await WaitIdleRowsAsync(main);
            int framesBefore = main.SessionRowFramesBegun;
            main.Hide();
            main.Show();
            await Task.Delay(300);
            Assert.Equal(framesBefore, main.SessionRowFramesBegun);
            Assert.Equal(0, main.HiddenSessionProjectionsSkipped);
        });
    }

    [Fact]
    public void DownloadsHeaderIsMeasuredAgainOnlyForGeometryOrPresentationChanges()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, main) =>
        {
            await WaitIdleRowsAsync(main);
            int before = main.DownloadsHeaderLayoutInvalidations;
            for (int i = 0; i < 4; i++) await host.SetPausedAsync(i % 2 == 0);
            await WaitIdleRowsAsync(main);
            await Task.Delay(300);
            Assert.Equal(before, main.DownloadsHeaderLayoutInvalidations);

            main.Width = 1300;
            await BooruTestSupport.WaitAsync(() => main.DownloadsHeaderLayoutInvalidations > before, "a measure pass after a resize");
        });
    }

    // ---- P-090 · inactive UI services ----

    [Fact]
    public void BooruClockParksWhileItsPageIsHiddenAndCatchesUpOnReturn()
    {
        BooruComponentDispatcher.Run(async () =>
        {
            BooruUiHarness harness = new();
            var model = new MeowChan.Desktop.Booru.BooruWorkbenchModel(harness.Services);
            using var view = new MeowChan.Desktop.Booru.BooruWorkbenchView(model, ownsModel: true);
            var host = new Avalonia.Controls.Panel { Children = { view } };
            Window window = new() { Width = 1000, Height = 700, Content = host };
            window.Show();
            try
            {
                await view.ActivateAsync();
                Assert.True(view.ClockRunning);
                await BooruTestSupport.WaitAsync(() => view.ClockWorkTicks > 0, "a visible clock tick", 5000);

                host.IsVisible = false; // another workspace page is shown
                await BooruTestSupport.WaitAsync(() => !view.ClockRunning, "the hidden page parking its clock", 5000);
                int parkedAt = view.ClockWorkTicks;
                await Task.Delay(2500);
                Assert.Equal(parkedAt, view.ClockWorkTicks);

                host.IsVisible = true;
                window.UpdateLayout();
                await BooruTestSupport.WaitAsync(() => view.ClockRunning && view.ClockWorkTicks > parkedAt, "the clock resuming with one catch-up", 5000);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ClipboardOptInKeepsPollingInTheTrayWithoutRebuildingTheHiddenPanel()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (_, main) =>
        {
            main.Hide();
            int before = main.ClipboardHiddenRefreshes;
            await BooruTestSupport.WaitAsync(() => main.ClipboardHiddenRefreshes > before, "a tray clipboard poll", 6000);
            Assert.False(main.FindControl<Border>("ClipboardSuggestionPanel")!.IsVisible);
            main.Show();
        }, configure: config => config.MonitorClipboardUrls = true);
    }

    // ---- P-093 · view preferences and statistics ----

    [Fact]
    public void RapidViewPreferenceChangesInOneBundlingWindowWriteTheLastValueOnce()
    {
        if (!OperatingSystem.IsLinux()) return;
        string? profileDirectory = null;
        RunWithShell(async (host, _) =>
        {
            profileDirectory = host.ProfileDirectory;
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;
            Task[] saves = Enumerable.Range(0, 100)
                .Select(i => host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/exports/" + i)).ToArray();
            await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(10));
            // All 100 land in the window of the first; a write that already started may be followed by one more.
            Assert.InRange(host.ViewPreferenceWrites - before, 1, 2);
            Assert.Equal("/exports/99", Config.LoadConfig(host.ProfileDirectory).LastExportDirectory);
        });
        Assert.NotNull(profileDirectory);
    }

    [Fact]
    public void FlushEndsTheBundlingWindowAndWritesTheNewestValue()
    {
        if (!OperatingSystem.IsLinux()) return;
        RunWithShell(async (host, _) =>
        {
            await host.FlushPreferencesAsync();
            int before = host.ViewPreferenceWrites;
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/first");
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/second");
            await host.FlushPreferencesAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(before + 1, host.ViewPreferenceWrites);
            Assert.Equal("/second", Config.LoadConfig(host.ProfileDirectory).LastExportDirectory);
        });
    }

    [Fact]
    public void ClosingWithTwoOutstandingSavesKeepsTheLastValue()
    {
        if (!OperatingSystem.IsLinux()) return;
        string? last = null;
        RunWithShell(async (host, _) =>
        {
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/pending-1");
            _ = host.SaveViewPreferencesAsync(config => config.LastExportDirectory = "/pending-2");
            await Task.CompletedTask;
        }, afterShutdown: profile => last = Config.LoadConfig(profile).LastExportDirectory);
        Assert.Equal("/pending-2", last);
    }

    [Fact]
    public void LiveRatesForTheHeaderNeverReadTheHistory()
    {
        var clock = new IoManualClock(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var source = new IoFakeSource();
        using var hub = new MeowChan.Desktop.Stats.IoStatsHub(source, clock,
            new MeowChan.Desktop.Stats.IoStatsOptions { SampleIntervalMs = 1000, HistorySamples = 30, Persist = false });
        using var claim = hub.Subscribe(MeowChan.Desktop.Stats.IoStatsVisibility.Window);
        for (int second = 0; second < 60; second++)
        {
            source.Add("4chan", net: 1024 * 1024);
            clock.Advance(TimeSpan.FromSeconds(1));
            var live = hub.Live(withSeries: second % 2 == 0);
            Assert.Equal(1024d * 1024, live.Rate.NetDown);
            Assert.True(live.HasFreshSample);
        }
        Assert.Equal((60, 0), hub.ReadCounts);
        Assert.Equal(0, hub.Live(withSeries: false).Series.Count);
        Assert.Equal(hub.Snapshot().Series.Count, hub.Live(withSeries: true).Series.Count);
        Assert.Equal(1, hub.ReadCounts.History);
    }

    [Fact]
    public void HeaderSamplesWithoutTheStatisticsSegmentDoNotBuildTheHistory()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.Transfer.cs"));
        int start = source.IndexOf("private void ApplyIoSnapshot(bool force)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string body = source[start..source.IndexOf("private void RefreshSpeedLabel()", start, StringComparison.Ordinal)];
        Assert.Contains("statistics ? hub.Snapshot() : null", body, StringComparison.Ordinal);
        Assert.Contains("hub.Live(", body, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "global.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("repository root");
    }

    // ---- shared fixture ----

    internal static void RunWithShell(Func<DesktopSessionHost, MainWindow, Task> body, Action<Config>? configure = null,
        Action<string>? afterShutdown = null)
    {
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using var temp = new TempDirectory();
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile"), downloads = Path.Combine(root, "downloads");
            var config = new Config
            {
                DownloadPath = downloads, DownloadsPaused = true, FirstRunSetupVersion = 1, Language = "en",
                SaveUrlsOnExit = false, WorkspaceMode = "Advanced", AutomaticUpdateChecks = false
            };
            configure?.Invoke(config);
            config.SaveConfig(profile);

            await using (DesktopSessionHost host = new(profile, [],
                updateSessionFactory: (path, settings) => new UpdateSession(path, settings, disableEnvironment: () => "1")))
            await using (var main = new MainWindow(host)
            {
                Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
                ProfileRegistryPath = Path.Combine(root, "profiles.json")
            })
            {
                main.Show();
                main.PlatformImpl!.Activated?.Invoke();
                await main.StartupTimingRestoreTask.WaitAsync(TimeSpan.FromSeconds(10));
                await body(host, main);
            }
            afterShutdown?.Invoke(profile);
        });
    }

    internal static Task WaitIdleRowsAsync(MainWindow main) =>
        BooruTestSupport.WaitAsync(() => !main.SessionRowsApplying, "the session rows to settle");
}
