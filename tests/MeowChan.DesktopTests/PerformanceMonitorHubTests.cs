using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PerformanceMonitorHubTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
    private static readonly string[] ExportColumns =
    [
        "zeit", "uptime_s", "kind", "elapsed_s",
        "recheck_files", "recheck_mib", "legacy_files", "legacy_mib", "first_checks",
        "captures", "capture_read_mib", "capture_write_mib",
        "dl_done", "dl_ok", "dl_fail", "dl_reused", "dl_mib", "dl_active", "dl_pending", "dl_wait",
        "net_down_mib", "net_up_mib", "disk_write_mib", "disk_read_mib", "http_req", "http_err",
        "gc_heap_mib", "gc_committed_mib", "gc_live_mib", "gc_alloc_mib", "gc_frag_mib", "gc_loh_mib",
        "gc_g0", "gc_g1", "gc_g2", "gc_pause_ms", "trim_runs", "trim_post",
        "proc_rss_mib", "proc_cpu_pct", "proc_threads", "tp_threads", "tp_queue",
        "workers", "worker_slots", "worker_rss_mib", "worker_cpu_ms", "worker_temp_mib",
        "worker_calls", "worker_err", "worker_starts",
        "diag_events", "diag_proj_count", "diag_proj_ms", "diag_work_cache_count", "diag_work_cache_ms",
        "diag_work_sql_count", "diag_work_sql_ms", "diag_queue_count", "diag_queue_ms",
        "diag_hashes", "diag_manifests", "diag_top",
        "phase", "receipt_read_mib", "legacy_block_read_mib", "folder_phash_read_mib", "original_sha_read_mib",
        "image_read_mib", "poster_read_mib", "native_input_read_mib", "native_staged_mib",
        "catalog_read_mib", "archive_pager_est_mib", "proc_rchar_mib",
        "proc_disk_read_mib", "disk_read_unattributed_mib", "proc_disk_read_source",
        "archive_index_pager_est_mib", "journal_pager_est_mib", "disk_read_unattributed_est_mib",
        "proc_cpu_display_pct", "proc_cpu_display_basis", "logical_cores"
    ];

    [Fact]
    public void ProbeClockKeepsUptimeMonotonicAcrossABackwardUtcChange()
    {
        IoManualClock clock = new(BaseUtc);
        PerformanceProbeClock probeClock = new(clock);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal((BaseUtc.AddSeconds(2), TimeSpan.FromSeconds(2)), probeClock.Read());

        clock.ShiftUtc(TimeSpan.FromHours(-1));
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal((BaseUtc.AddHours(-1).AddSeconds(62), TimeSpan.FromSeconds(62)), probeClock.Read());
    }

    [Fact]
    public void NeverOpenedHubHasZeroTimersCountersObserverAndRingAllocation()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, PerformanceMonitorOptions.Default, activateGlobalCounters: true);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.None);

        clock.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(PerformanceMonitorMode.None, hub.CurrentMode);
        Assert.Equal(0, hub.ActiveTimerCount);
        Assert.Equal(0, clock.ActiveTimers);
        Assert.False(hub.HasActiveCounters);
        Assert.False(hub.HasPhaseObserver);
        Assert.False(hub.HasAllocatedRing);
        Assert.Equal(0, probe.CaptureCount);

        PerformanceMonitorSnapshot snapshot = hub.Snapshot();
        Assert.False(snapshot.HasBaseline);
        Assert.False(snapshot.CanExport);
        Assert.Equal(0, snapshot.SampleCount);
        Assert.Equal(0, snapshot.CompletedMinutesCount);
    }

    [Fact]
    public void OpeningActivatesSamplingAndLeavingReturnsToZeroCostImmediately()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(
            probe,
            clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 30, ExportMinutes = 10 },
            activateGlobalCounters: true);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.None);

        sub.Mode = PerformanceMonitorMode.Visible;
        Assert.Equal(0, probe.CaptureCount);
        Assert.False(hub.Snapshot().HasBaseline);
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(PerformanceMonitorMode.Visible, hub.CurrentMode);
        Assert.Equal(1, hub.ActiveTimerCount);
        Assert.True(hub.HasActiveCounters);
        Assert.True(hub.HasAllocatedRing);
        Assert.Equal(1, probe.CaptureCount);

        probe.Step(TimeSpan.FromSeconds(2), cpuDeltaMs: 400, diskReadDelta: 2L << 20, diskWriteDelta: 1L << 20, recheckDelta: 1L << 20);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, probe.CaptureCount);

        sub.Mode = PerformanceMonitorMode.None;
        Assert.Equal(PerformanceMonitorMode.None, hub.CurrentMode);
        Assert.Equal(0, hub.ActiveTimerCount);
        Assert.Equal(0, clock.ActiveTimers);
        Assert.False(hub.HasActiveCounters);
        Assert.False(hub.HasPhaseObserver);

        int countAtStop = probe.CaptureCount;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(countAtStop, probe.CaptureCount);
    }

    [Fact]
    public void MaterialHintRequiresSustainedHigherCpuWithRenderActivityAndClearsWhenHidden()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, PerformanceMonitorOptions.Default, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        using Meter meter = new("Avalonia.Diagnostic.Meter");
        Histogram<double> render = meter.CreateHistogram<double>("avalonia.comp.render.time", "ms");
        CaptureBaseline(hub, clock, probe);
        hub.SetWindowMaterialLevel(WindowTransparencyLevel.Mica);

        // The listener discards its first interval, then needs four quiet seconds at 10% CPU.
        for (int i = 0; i < 3; i++)
            Step(cpuMs: 200, renderMs: 2, expectedCpuPercent: 10);
        for (int i = 0; i < 3; i++)
            Step(cpuMs: 200, renderMs: 120, expectedCpuPercent: 10);
        Assert.False(hub.Snapshot().HasSustainedWindowMaterialLoad);

        // At 30% CPU, 20 ms of rendering in two seconds is still below the render threshold.
        for (int i = 0; i < 3; i++)
            Step(cpuMs: 600, renderMs: 20, expectedCpuPercent: 30);
        Assert.False(hub.Snapshot().HasSustainedWindowMaterialLoad);

        Step(cpuMs: 600, renderMs: 120, expectedCpuPercent: 30);
        Step(cpuMs: 600, renderMs: 120, expectedCpuPercent: 30);
        Assert.False(hub.Snapshot().HasSustainedWindowMaterialLoad);
        Step(cpuMs: 600, renderMs: 120, expectedCpuPercent: 30);
        Assert.True(hub.Snapshot().HasSustainedWindowMaterialLoad);

        sub.Mode = PerformanceMonitorMode.Hidden;
        Assert.Equal(PerformanceMonitorMode.Hidden, hub.CurrentMode);
        Assert.False(hub.Snapshot().HasSustainedWindowMaterialLoad);
        Assert.Equal(1, hub.ActiveTimerCount);

        void Step(long cpuMs, double renderMs, double expectedCpuPercent)
        {
            render.Record(renderMs);
            var interval = TimeSpan.FromSeconds(2);
            probe.Step(interval, cpuMs, diskReadDelta: 0, diskWriteDelta: 0, recheckDelta: 0);
            clock.Advance(interval);
            PerformanceMonitorSnapshot snapshot = hub.Snapshot();
            Assert.True(snapshot.HasRates);
            Assert.Equal(2.0, snapshot.Latest.ElapsedSeconds);
            Assert.Equal(expectedCpuPercent, snapshot.Latest.CpuPct);
        }
    }

    [Fact]
    public void TrayHiddenModeContinuesRecordingRingWithoutUiNotificationsAndRestoresContinuousHistory()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(
            probe,
            clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 60, ExportMinutes = 10 },
            activateGlobalCounters: false);

        int sampledEvents = 0;
        hub.Sampled += () => sampledEvents++;

        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(1, sampledEvents);

        // Two visible ticks
        for (int i = 0; i < 2; i++)
        {
            probe.Step(TimeSpan.FromSeconds(2), cpuDeltaMs: 300, diskReadDelta: 2L << 20, diskWriteDelta: 512L << 10, recheckDelta: 1L << 20);
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        int visibleBeforeTray = sampledEvents;
        Assert.Equal(3, visibleBeforeTray);

        // Hide the window to the tray while Performance stays selected.
        sub.Mode = PerformanceMonitorHub.ResolveMode(false, true, false, true);
        Assert.Equal(PerformanceMonitorMode.Hidden, hub.CurrentMode);
        Assert.Equal(1, hub.ActiveTimerCount);

        for (int i = 0; i < 5; i++)
        {
            probe.Step(TimeSpan.FromSeconds(10), cpuDeltaMs: 2500, diskReadDelta: 4L << 20, diskWriteDelta: 1L << 20, recheckDelta: 2L << 20);
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        // Tray refresh can read the current CPU without a performance-driven notification.
        Assert.Equal(visibleBeforeTray, sampledEvents);
        Assert.True(hub.CurrentCpu is { OneCorePercent: > 20 });
        Assert.Equal(5, hub.HiddenSampleCount);

        // Restore window from tray
        sub.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        PerformanceMonitorSnapshot restored = hub.Snapshot();
        Assert.Equal(7, restored.SampleCount);
        Assert.Equal(7, restored.Series.Count);
        Assert.Empty(restored.Series.Gaps);
        Assert.True(restored.HasRates);
        Assert.Equal(10, restored.Latest.ElapsedSeconds);
        Assert.True(restored.Latest.CpuPct > 20.0);
        Assert.True(restored.Latest.DiskReadBytesPerMinute > 0.0);
        Assert.True(restored.Latest.RecheckBytesPerMinute > 0.0);
    }

    [Fact]
    public void SessionRecordsBeforeThePageOpensAndSwitchesCadenceWithoutChangingRatesOrBreakingHistory()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, activateGlobalCounters: false);
        hub.StartSessionRecording();
        using var page = hub.Subscribe(PerformanceMonitorHub.ResolveMode(false, false, true, false));
        Assert.Equal(PerformanceMonitorMode.Hidden, hub.CurrentMode);
        clock.Advance(TimeSpan.Zero);
        for (int i = 0; i < 6; i++) Tick(10);

        Assert.Equal(1, hub.Snapshot().CompletedMinutesCount);
        Assert.Equal(1, hub.BuildExportTsv().RowCount);

        page.Mode = PerformanceMonitorHub.ResolveMode(false, true, true, false);
        PerformanceMonitorSnapshot opened = hub.Snapshot();
        Assert.Equal(6, opened.Series.Count);
        Assert.Equal(2000, opened.SampleIntervalMs);
        Assert.Equal(10_000, opened.BackgroundIntervalMs);

        Tick(2);
        Assert.Equal(PerformanceMonitorMode.Visible, probe.LastMode);
        page.Mode = PerformanceMonitorHub.ResolveMode(false, false, true, false);
        Assert.Equal(PerformanceMonitorMode.Hidden, hub.CurrentMode);
        Tick(10);
        Assert.Equal(PerformanceMonitorMode.Hidden, probe.LastMode);

        // Switch back late in a slow interval. The next fine reading is due immediately.
        probe.Step(TimeSpan.FromSeconds(8), 800, 8L << 20, 0, 0);
        clock.AdvanceWithoutCallbacks(TimeSpan.FromSeconds(8));
        page.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(8, hub.Snapshot().Latest.ElapsedSeconds);
        Tick(2);
        PerformanceMonitorSnapshot resumed = hub.Snapshot();
        Assert.Equal(10, resumed.Series.Count);
        Assert.Empty(resumed.Series.Gaps);
        Assert.Equal(50.0 / 72.0, resumed.Series.Positions[5], precision: 10);
        Assert.Equal(2, resumed.Latest.ElapsedSeconds);
        Assert.Equal(10, resumed.Latest.CpuPct);
        Assert.Equal(60L << 20, resumed.Latest.DiskReadBytesPerMinute);

        void Tick(int seconds)
        {
            var elapsed = TimeSpan.FromSeconds(seconds);
            probe.Step(elapsed, seconds * 100, (long)seconds << 20, 0, 0);
            clock.Advance(elapsed);
        }
    }

    [Fact]
    public void SwitchingToFineSamplingWhileAProbeIsRunningKeepsThatReadingAndDoesNotOverlapIt()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, activateGlobalCounters: false);
        hub.StartSessionRecording();
        using var page = hub.Subscribe(PerformanceMonitorMode.None);
        clock.Advance(TimeSpan.Zero);
        int capturesWhileRunning = -1;
        probe.AfterCapture = () =>
        {
            probe.AfterCapture = null;
            page.Mode = PerformanceMonitorMode.Visible;
            clock.Advance(TimeSpan.Zero);
            capturesWhileRunning = probe.CaptureCount;
        };
        probe.Step(TimeSpan.FromSeconds(10), 0, 10L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(2, capturesWhileRunning);
        Assert.Equal(1, hub.Snapshot().SampleCount);
        Assert.Equal(1, clock.ActiveTimers);
        probe.Step(TimeSpan.FromSeconds(2), 0, 2L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(3, probe.CaptureCount);
        Assert.Equal(2, hub.Snapshot().Series.Count);
        Assert.Empty(hub.Snapshot().Series.Gaps);
    }

    [Fact]
    public void StandbyInBackgroundBreaksTheChartAndDoesNotConvertSleepingTimeIntoRates()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, activateGlobalCounters: false);
        hub.StartSessionRecording();
        clock.Advance(TimeSpan.Zero);
        Tick(10, 10, 10);
        Tick(120, 10, 100); // The recording clock includes standby even if the timer clock pauses.
        Assert.False(hub.Snapshot().HasRates);
        Assert.Equal(1, hub.BuildExportTsv().RowCount);
        Tick(10, 10, 10);

        using var page = hub.Subscribe(PerformanceMonitorMode.Visible);
        PerformanceMonitorSnapshot snapshot = hub.Snapshot();
        Assert.Equal(PerformanceGapReason.Delayed, Assert.Single(snapshot.Series.Gaps).Reason);
        Assert.Equal(60L << 20, snapshot.Latest.DiskReadBytesPerMinute);

        void Tick(int elapsed, int timerSeconds, int diskMiB)
        {
            probe.Step(TimeSpan.FromSeconds(elapsed), 0, (long)diskMiB << 20, 0, 0);
            clock.Advance(TimeSpan.FromSeconds(timerSeconds));
        }
    }

    [Fact]
    public void FullMinuteIsExportedInBackgroundEvenWhenTheIntervalDoesNotDivideAMinute()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { BackgroundIntervalSeconds = 59 }, activateGlobalCounters: false);
        hub.StartSessionRecording();
        clock.Advance(TimeSpan.Zero);
        probe.Step(TimeSpan.FromSeconds(59), 0, 59L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, hub.Snapshot().CompletedMinutesCount);
        probe.Step(TimeSpan.FromSeconds(1), 0, 1L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, hub.Snapshot().CompletedMinutesCount);
        Assert.Equal(60L << 20, hub.Snapshot().Latest.DiskReadBytesPerMinute);
    }

    [Fact]
    public void MixedHistoryCoversTheConfiguredTimeWindowWhenTheMemoryBudgetFills()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, new PerformanceMonitorOptions
        {
            HistoryMiB = 1, GraphMinutes = 10, SampleIntervalMs = 500
        }, activateGlobalCounters: false);
        hub.StartSessionRecording();
        clock.Advance(TimeSpan.Zero);
        for (int i = 0; i < 30; i++) Tick(TimeSpan.FromSeconds(10));
        using var page = hub.Subscribe(PerformanceMonitorMode.Visible);
        for (int i = 0; i < 800; i++) Tick(TimeSpan.FromMilliseconds(500));

        PerformanceMonitorSnapshot snapshot = hub.Snapshot();
        Assert.Equal(256, snapshot.HistoryCapacity);
        Assert.InRange(snapshot.Series.Count, 2, 256);
        Assert.Equal(600, snapshot.Series.SpanSeconds);
        Assert.Equal(0, snapshot.Series.Positions[0]);
        Assert.Equal(1, snapshot.Series.Positions[^1]);
        Assert.Empty(snapshot.Series.Gaps);
        Assert.Equal(120L << 20, snapshot.Latest.DiskReadBytesPerMinute, precision: 6);

        void Tick(TimeSpan elapsed)
        {
            probe.Step(elapsed, 0, 2L * elapsed.Ticks * (1L << 20) / TimeSpan.TicksPerSecond, 0, 0);
            clock.Advance(elapsed);
        }
    }

    [Fact]
    public void LiveVerificationRateUsesReadBlocksAndHiddenHistoryHasNoChartProjection()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { MediaReads = default(MediaReadTotals) };
        PerformanceMonitorOptions options = new()
        {
            SampleIntervalMs = 1000, HistorySamples = 3600, GraphMinutes = 60, ExportMinutes = 1440, HistoryMiB = 1
        };
        using PerformanceMonitorHub hub = new(probe, clock, options, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(256, hub.Snapshot().HistoryCapacity);
        Assert.Equal(128, options.ExportCapacity);

        TimeSpan interval = TimeSpan.FromSeconds(1);
        probe.Step(interval, 0, 3L << 20, 0, 100L << 20);
        probe.MediaReads = new MediaReadTotals(1L << 20, 128L << 10, 0, 0, 2L << 20, 0, 0, 0, 0, 0);
        clock.Advance(interval);
        PerformanceMonitorSnapshot visible = hub.Snapshot();
        Assert.Equal((1L << 20) + (128L << 10), visible.Latest.RawRecheckBytes);
        Assert.NotEmpty(visible.Series.CpuPct);
        sub.Mode = PerformanceMonitorMode.Hidden;
        Assert.Same(PerformanceSeries.Empty, hub.Snapshot().Series);
        sub.Mode = PerformanceMonitorMode.Visible;
        Assert.Equal(visible.SampleCount, hub.Snapshot().SampleCount);
        Assert.NotEmpty(hub.Snapshot().Series.CpuPct);
    }

    [Theory]
    [InlineData(true, true, true, false, (int)PerformanceMonitorMode.None)]
    [InlineData(false, false, true, false, (int)PerformanceMonitorMode.None)]
    [InlineData(false, false, false, true, (int)PerformanceMonitorMode.None)]
    [InlineData(false, true, true, false, (int)PerformanceMonitorMode.Visible)]
    [InlineData(false, true, false, true, (int)PerformanceMonitorMode.Hidden)]
    [InlineData(false, true, false, false, (int)PerformanceMonitorMode.None)]
    public void WindowClaimFollowsPerformanceVisibilityAndTrayMatrix(
        bool closing, bool segmentSelected, bool windowShown, bool shellHidden, int expected)
    {
        Assert.Equal((PerformanceMonitorMode)expected, PerformanceMonitorHub.ResolveMode(closing, segmentSelected, windowShown, shellHidden));
    }

    [Fact]
    public void RingWrapsDynamicResizeKeepsNewestAndClearResetsHistory()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(
            probe,
            clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 30, GraphMinutes = 1, ExportMinutes = 10 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);

        for (int i = 1; i <= 35; i++)
        {
            probe.ActiveDownloads = i;
            probe.Step(TimeSpan.FromSeconds(2), cpuDeltaMs: 100, diskReadDelta: 1L << 20, diskWriteDelta: 0, recheckDelta: 0);
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        PerformanceMonitorSnapshot wrapped = hub.Snapshot();
        Assert.Equal(31, wrapped.SampleCount);
        Assert.Equal(5f, wrapped.Series.ActiveDownloads[0]);
        Assert.Equal(35f, wrapped.Series.ActiveDownloads[^1]);

        hub.Configure(new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 40, GraphMinutes = 1, ExportMinutes = 10 });
        PerformanceMonitorSnapshot grown = hub.Snapshot();
        Assert.Equal(40, grown.HistoryCapacity);
        Assert.Equal(31, grown.SampleCount);
        Assert.Equal(35f, grown.Series.ActiveDownloads[^1]);

        int capturesBeforeClear = probe.CaptureCount;
        hub.Clear();
        Assert.Equal(capturesBeforeClear, probe.CaptureCount);
        Assert.False(hub.Snapshot().HasBaseline);
        clock.Advance(TimeSpan.Zero);
        PerformanceMonitorSnapshot cleared = hub.Snapshot();
        Assert.Equal(0, cleared.SampleCount);
        Assert.Equal(0, cleared.CompletedMinutesCount);
        Assert.True(cleared.HasBaseline);
        Assert.False(cleared.HasRates);
    }

    [Fact]
    public void ClearRejectsATickThatReadBeforeTheReset()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000 }, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        probe.Step(TimeSpan.FromSeconds(2), 500, 2L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, hub.Snapshot().SampleCount);

        probe.Step(TimeSpan.FromSeconds(2), 500, 2L << 20, 0, 0);
        int reentrantCaptures = -1;
        probe.AfterCapture = () =>
        {
            probe.AfterCapture = null;
            probe.Step(TimeSpan.FromSeconds(1), 0, 0, 0, 0);
            int beforeClear = probe.CaptureCount;
            hub.Clear();
            clock.Advance(TimeSpan.Zero);
            reentrantCaptures = probe.CaptureCount - beforeClear;
        };
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(0, reentrantCaptures);
        PerformanceMonitorSnapshot cleared = hub.Snapshot();
        Assert.True(cleared.HasBaseline);
        Assert.False(cleared.HasRates);
        Assert.Equal(0, cleared.SampleCount);
        Assert.Equal(0, hub.BuildExportTsv().RowCount);

        probe.Step(TimeSpan.FromSeconds(2), 200, 1L << 20, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(2));
        PerformanceMonitorSnapshot resumed = hub.Snapshot();
        Assert.Equal(1, resumed.SampleCount);
        Assert.Equal(2.0, resumed.Latest.ElapsedSeconds);
        Assert.Equal(1L << 20, resumed.Latest.RawDiskReadBytes);
    }

    [Fact]
    public void StaleUptimeDoesNotReplaceTheReadBaselineOrDoubleCountTheNextTick()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes };
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000 }, activateGlobalCounters: false);
        using var sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        probe.Step(TimeSpan.FromSeconds(2), 0, 100, 0, 0, processReadDelta: 200);
        clock.Advance(TimeSpan.FromSeconds(2));

        probe.Step(TimeSpan.FromSeconds(-1), 0, -50, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, hub.Snapshot().SampleCount);

        probe.WallClockOffset = TimeSpan.FromHours(-1);
        probe.Step(TimeSpan.FromSeconds(3), 0, 150, 0, 0, processReadDelta: 200);
        clock.Advance(TimeSpan.FromSeconds(2));
        var latest = hub.Snapshot();
        Assert.True(latest.Latest.TimestampUtc < BaseUtc);
        Assert.Equal(2, latest.SampleCount);
        Assert.Equal(2.0, latest.Latest.ElapsedSeconds);
        Assert.Equal(100, latest.Latest.RawDiskReadBytes);
        Assert.Equal(200, latest.Latest.RawProcessDiskRead!.Value.Bytes);
    }

    [Fact]
    public void ExportRetainsSeparateRecordingSegmentsAcrossTabChangesUntilClear()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000 }, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        void Sample(int diskMiB)
        {
            probe.Step(TimeSpan.FromSeconds(2), 200, (long)diskMiB << 20, 0, 0);
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        Sample(3);
        (string Content, int RowCount) first = hub.BuildExportTsv();
        Assert.Equal(1, first.RowCount);
        sub.Mode = PerformanceMonitorMode.None;
        Assert.Equal(first, hub.BuildExportTsv());

        // Counters continue moving outside the Performance tab, but no gap belongs to either row.
        TimeSpan gap = TimeSpan.FromMinutes(5);
        probe.Step(gap, 50_000, 100L << 20, 0, 0);
        clock.Advance(gap);
        sub.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        Assert.True(hub.Snapshot().CanExport);
        Assert.Equal(first, hub.BuildExportTsv());
        Assert.Equal(1, hub.Snapshot().SampleCount);

        for (int i = 0; i < 30; i++) Sample(1);
        Sample(7);
        (string content, int rows) = hub.BuildExportTsv();
        Assert.Equal(3, rows);
        string[][] columns = content.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')).ToArray();
        int disk = Array.IndexOf(columns[0], "disk_read_mib");
        Assert.Equal(new[] { "final", "minute", "final" }, columns.Skip(1).Select(row => row[2]));
        Assert.Equal(new[] { "2.0", "60.0", "2.0" }, columns.Skip(1).Select(row => row[3]));
        Assert.Equal(new[] { "3", "30", "7" }, columns.Skip(1).Select(row => row[disk]));
        Assert.Equal(1, hub.Snapshot().CompletedMinutesCount);

        sub.Mode = PerformanceMonitorMode.None;
        sub.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        sub.Mode = PerformanceMonitorMode.None; // A baseline-only visit must not duplicate the last partial.
        Assert.Equal((content, rows), hub.BuildExportTsv());
        hub.Clear();
        clock.Advance(TimeSpan.Zero);
        Assert.False(hub.Snapshot().CanExport);
        Assert.Equal((PerformanceMinuteFormatter.ExportTsvHeader + "\n", 0), hub.BuildExportTsv());
    }

    [Fact]
    public void OptingOutRestoresTheTabPauseAndDelayedTicksStillMakeSeparateGaps()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, RecordInBackground = false });
        hub.StartSessionRecording();
        Assert.Equal(0, hub.ActiveTimerCount);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        Assert.True(hub.HasPhaseObserver);
        clock.Advance(TimeSpan.Zero);
        Tick(2000, 1);
        Tick(2900, 1);
        Assert.Empty(hub.Snapshot().Series.Gaps);

        sub.Mode = PerformanceMonitorMode.None;
        int capturesBeforePause = probe.CaptureCount;
        Tick(150_000, 100);
        Assert.Equal(capturesBeforePause, probe.CaptureCount);
        sub.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        Tick(2000, 2);
        Tick(3000, 2); // Exactly 1.5 intervals is still contiguous.
        Assert.Equal(PerformanceGapReason.Inactive, Assert.Single(hub.Snapshot().Series.Gaps).Reason);

        Tick(8000, 100); // The timer is due, but cannot run for several intervals.
        Assert.False(hub.Snapshot().HasRates);
        Assert.Equal(2, hub.BuildExportTsv().RowCount);
        Tick(2000, 3);
        Tick(2800, 3);

        PerformanceMonitorSnapshot snapshot = hub.Snapshot(pixelColumns: 1);
        Assert.Equal(6, snapshot.SampleCount);
        PerformanceSeries series = snapshot.Series;
        Assert.Equal(new[] { true, false, true, false, true, false }, series.SegmentStarts);
        Assert.Collection(series.Gaps,
            gap => Assert.Equal(new PerformanceChartGap(series.Positions[1], series.Positions[2], PerformanceGapReason.Inactive), gap),
            gap => Assert.Equal(new PerformanceChartGap(series.Positions[3], series.Positions[4], PerformanceGapReason.Delayed), gap));
        Assert.Equal(2.8, snapshot.Latest.ElapsedSeconds, precision: 6);
        Assert.Equal(6L << 20, snapshot.Latest.DiskReadBytesPerMinute * 4.8 / 60.0, precision: 5);

        (string content, int rows) = hub.BuildExportTsv();
        Assert.Equal(3, rows);
        string[] lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(PerformanceMinuteFormatter.ExportTsvHeader, lines[0]);
        string[] columns = lines[0].Split('\t');
        Assert.Collection(lines.Skip(1),
            row => AssertRow(row, uptime: "14", elapsed: "4.9", disk: "2"),
            row => AssertRow(row, uptime: "169", elapsed: "5.0", disk: "4"),
            row => AssertRow(row, uptime: "182", elapsed: "4.8", disk: "6"));

        void Tick(int milliseconds, int diskMiB)
        {
            TimeSpan elapsed = TimeSpan.FromMilliseconds(milliseconds);
            probe.Step(elapsed, 200, (long)diskMiB << 20, 0, 0);
            PerformanceDiagnostics.Record("media.file.hash");
            clock.AdvanceWithoutCallbacks(elapsed);
            clock.Advance(TimeSpan.Zero);
        }

        void AssertRow(string row, string uptime, string elapsed, string disk) =>
            AssertTsvValues(ReadTsvRow(columns, row), ("kind", "final"), ("uptime_s", uptime),
                ("elapsed_s", elapsed), ("disk_read_mib", disk), ("diag_hashes", "2"));
    }

    [Fact]
    public void ReschedulingTheTimerAllowsForTheOldCadenceOnlyUntilTheNextReading()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000 }, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        Tick(2000);
        Tick(1900);
        hub.Configure(hub.Options with { SampleIntervalMs = 1000 });
        Tick(1000);
        Assert.Equal(2, hub.Snapshot().SampleCount);
        Assert.Empty(hub.Snapshot().Series.Gaps);

        Tick(1600);
        Assert.False(hub.Snapshot().HasRates);
        Tick(1000);
        Assert.Equal(PerformanceGapReason.Delayed, Assert.Single(hub.Snapshot().Series.Gaps).Reason);

        void Tick(int milliseconds)
        {
            TimeSpan elapsed = TimeSpan.FromMilliseconds(milliseconds);
            probe.Step(elapsed, 0, 0, 0, 0);
            clock.AdvanceWithoutCallbacks(elapsed);
            clock.Advance(TimeSpan.Zero);
        }
    }

    [Fact]
    public void PartialRowsAreBoundedWithoutEvictingFullMinutes()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc);
        PerformanceMonitorOptions options = new() { SampleIntervalMs = 2000, ExportMinutes = 11 };
        using PerformanceMonitorHub hub = new(probe, clock, options, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);

        for (int i = 0; i < 30; i++)
        {
            probe.Step(TimeSpan.FromSeconds(2), 0, 0, 0, 0);
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        for (int i = 1; i <= 12; i++)
        {
            probe.Step(TimeSpan.FromSeconds(2), 0, (long)i << 20, 0, 0);
            clock.Advance(TimeSpan.FromSeconds(2));
            sub.Mode = PerformanceMonitorMode.None;
            if (i < 12)
            {
                sub.Mode = PerformanceMonitorMode.Visible;
                clock.Advance(TimeSpan.Zero);
            }
        }
        Assert.Equal(12, hub.BuildExportTsv().RowCount); // 1 full minute + 11 partials
        hub.Configure(options with { ExportMinutes = 10 });
        (string content, int rows) = hub.BuildExportTsv();
        Assert.Equal(11, rows);
        Assert.Equal(1, hub.Snapshot().CompletedMinutesCount);
        string[][] columns = content.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t')).ToArray();
        int disk = Array.IndexOf(columns[0], "disk_read_mib");
        Assert.Equal("minute", columns[1][2]);
        Assert.Equal(Enumerable.Range(3, 10).Select(i => i.ToString(CultureInfo.InvariantCulture)),
            columns.Skip(2).Select(row => row[disk]));
    }

    [Fact]
    public void BuildExportTsvRetainsLegacyColumnsAndIncludesTheSelectedCpuBasisUnderGermanCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            IoManualClock clock = new(BaseUtc);
            FakePerformanceProbe probe = new(BaseUtc)
            {
                ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes,
                ProcessLogicalRead = new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxRchar, 50UL << 20)
            };
            using PerformanceMonitorHub hub = new(
                probe,
                clock,
                new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 60, ExportMinutes = 10 },
                activateGlobalCounters: true);
            using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
            CaptureBaseline(hub, clock, probe);

            // Advance 70 seconds => 1 completed minute row + 10-second partial final row
            for (int i = 0; i < 35; i++)
            {
                long block = (i + 1) * (256L << 10);
                probe.Phase = i < 30 ? "initial" : "steady";
                probe.MediaReads = new MediaReadTotals(block, 2 * block, 3 * block, 4 * block, 5 * block,
                    6 * block, 7 * block, 8 * block, 9 * block, 10 * block, 11 * block, 12 * block);
                probe.ProcessLogicalRead = new ProcessDiskReadCounter(ProcessDiskReadSource.LinuxRchar,
                    (50UL << 20) + (ulong)(2 * block));
                probe.Step(TimeSpan.FromSeconds(2), cpuDeltaMs: 250, diskReadDelta: 2L << 20, diskWriteDelta: 1L << 20,
                    recheckDelta: 1L << 20, processReadDelta: 2560UL << 10);
                clock.Advance(TimeSpan.FromSeconds(2));
            }

            PerformanceLiveSample latest = hub.Snapshot().Latest;
            Assert.Equal(60L << 20, latest.DiskReadBytesPerMinute);
            Assert.Equal<double?>(75L << 20, latest.ProcessDiskReadBytesPerMinute);
            Assert.Equal(new SqliteReadRates(82.5 * (1L << 20), 90L << 20, 75L << 20), latest.SqliteReadEstimatePerMinute);
            Assert.Equal<double?>(0, latest.UnattributedDiskReadBytesPerMinute);

            (string tsv1, int rows1) = hub.BuildExportTsv();
            (string tsv2, int rows2) = hub.BuildExportTsv();

            Assert.Equal(2, rows1);
            Assert.Equal(rows1, rows2);
            Assert.Equal(tsv1, tsv2);

            string[] lines = tsv1.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(3, lines.Length);
            string[] columns = lines[0].Split('\t');
            Assert.Equal(ExportColumns, columns);
            Dictionary<string, string> minute = ReadTsvRow(columns, lines[1]);
            Dictionary<string, string> final = ReadTsvRow(columns, lines[2]);

            string allCorePercent = (12.5 / Environment.ProcessorCount).ToString("0.0#", CultureInfo.InvariantCulture);
            string logicalCores = Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture);
            AssertTsvValues(minute,
                ("zeit", "14:01:10"), ("uptime_s", "70"), ("kind", "minute"), ("elapsed_s", "60.0"),
                ("recheck_files", "30"), ("recheck_mib", "30"), ("proc_cpu_pct", "12.5"),
                ("disk_write_mib", "30"), ("disk_read_mib", "60"),
                ("phase", "initial"), ("receipt_read_mib", "7.5"), ("legacy_block_read_mib", "15"),
                ("folder_phash_read_mib", "22.5"), ("original_sha_read_mib", "30"), ("image_read_mib", "37.5"),
                ("poster_read_mib", "45"), ("native_input_read_mib", "52.5"), ("native_staged_mib", "60"),
                ("catalog_read_mib", "67.5"), ("archive_pager_est_mib", "75"), ("proc_rchar_mib", "15"),
                ("proc_disk_read_mib", "75"), ("disk_read_unattributed_mib", "15"), ("proc_disk_read_source", "linux_read_bytes"),
                ("archive_index_pager_est_mib", "82.5"), ("journal_pager_est_mib", "90"), ("disk_read_unattributed_est_mib", "0"),
                ("proc_cpu_display_pct", allCorePercent), ("proc_cpu_display_basis", "all_cores"), ("logical_cores", logicalCores));
            AssertTsvValues(final,
                ("zeit", "14:01:20"), ("uptime_s", "80"), ("kind", "final"), ("elapsed_s", "10.0"),
                ("recheck_files", "5"), ("recheck_mib", "5"), ("proc_cpu_pct", "12.5"),
                ("disk_write_mib", "5"), ("disk_read_mib", "10"),
                ("phase", "steady"), ("receipt_read_mib", "1.25"), ("legacy_block_read_mib", "2.5"),
                ("folder_phash_read_mib", "3.75"), ("original_sha_read_mib", "5"), ("image_read_mib", "6.25"),
                ("poster_read_mib", "7.5"), ("native_input_read_mib", "8.75"), ("native_staged_mib", "10"),
                ("catalog_read_mib", "11.25"), ("archive_pager_est_mib", "12.5"), ("proc_rchar_mib", "2.5"),
                ("proc_disk_read_mib", "12.5"), ("disk_read_unattributed_mib", "2.5"), ("proc_disk_read_source", "linux_read_bytes"),
                ("archive_index_pager_est_mib", "13.75"), ("journal_pager_est_mib", "15"), ("disk_read_unattributed_est_mib", "0"),
                ("proc_cpu_display_pct", allCorePercent), ("proc_cpu_display_basis", "all_cores"), ("logical_cores", logicalCores));
            Assert.Equal((12.5, false), hub.CurrentCpu!.Value);

            hub.Configure(hub.Options with { CpuSingleCore = true });
            Assert.Equal((12.5, true), hub.CurrentCpu!.Value);
            string[] oneCoreLines = hub.BuildExportTsv().Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(3, oneCoreLines.Length);
            Assert.Equal(columns, oneCoreLines[0].Split('\t'));
            AssertTsvValues(ReadTsvRow(columns, oneCoreLines[1]),
                ("proc_cpu_pct", "12.5"), ("proc_cpu_display_pct", "12.5"),
                ("proc_cpu_display_basis", "one_core"), ("logical_cores", logicalCores));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void UnattributedDiskReadIsClampedAndOnlyDiagnosedAfterTwoHighCompleteMinutes()
    {
        const long MiB = 1L << 20;
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes };
        using PerformanceMonitorHub hub = new(probe, clock, new PerformanceMonitorOptions { SampleIntervalMs = 60_000 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        CaptureBaseline(hub, clock, probe);

        PerformanceMonitorSnapshot Minute(long app, ulong process)
        {
            probe.Step(TimeSpan.FromMinutes(1), 0, app, 0, 0, process);
            clock.Advance(TimeSpan.FromMinutes(1));
            return hub.Snapshot();
        }

        PerformanceMonitorSnapshot sample = Minute(2 * MiB, (ulong)MiB);
        Assert.Equal(2 * MiB, sample.Latest.DiskReadBytesPerMinute);
        AssertReadSample(sample, elapsedSeconds: 60, processBytes: MiB, processRate: MiB, unattributedRate: 0);
        AssertReadDiagnosis(sample, completeMinutes: 1, consecutiveHighMinutes: 0, diagnosed: false);

        sample = Minute(0, 64UL << 20);
        AssertReadSample(sample, elapsedSeconds: 60, processBytes: 64 * MiB, processRate: 64 * MiB, unattributedRate: 64 * MiB);
        AssertReadDiagnosis(sample, completeMinutes: 2, consecutiveHighMinutes: 1, diagnosed: false);
        sample = Minute(0, 74UL << 20);
        AssertReadSample(sample, elapsedSeconds: 60, processBytes: 74 * MiB, processRate: 74 * MiB, unattributedRate: 74 * MiB);
        AssertReadDiagnosis(sample, completeMinutes: 3, consecutiveHighMinutes: 2, diagnosed: true);

        probe.ProcessReadSource = ProcessDiskReadSource.LinuxRchar;
        sample = Minute(0, 74UL << 20);
        AssertReadSample(sample, elapsedSeconds: 60, processBytes: null, processRate: null, unattributedRate: null);
        AssertReadDiagnosis(sample, completeMinutes: 4, consecutiveHighMinutes: 0, diagnosed: false);
        string[] lines = hub.BuildExportTsv().Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        string[] columns = lines[0].Split('\t');
        AssertTsvValues(ReadTsvRow(columns, lines[1]),
            ("kind", "minute"), ("elapsed_s", "60.0"), ("proc_disk_read_mib", "1"),
            ("disk_read_unattributed_mib", "0"), ("proc_disk_read_source", "linux_read_bytes"));
        AssertTsvValues(ReadTsvRow(columns, lines[^1]),
            ("kind", "minute"), ("elapsed_s", "60.0"), ("proc_disk_read_mib", ""),
            ("disk_read_unattributed_mib", ""), ("proc_disk_read_source", ""));
    }

    [Fact]
    public void UnattributedDiskReadDiagnosedAfterSingleMinuteWhenConfiguredToOne()
    {
        const long MiB = 1L << 20;
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes };
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 30_000, UnattributedReadMinutes = 1 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        CaptureBaseline(hub, clock, probe);

        TimeSpan halfMinute = TimeSpan.FromSeconds(30);
        probe.Step(halfMinute, 0, 0, 0, 0, 32UL << 20);
        clock.Advance(halfMinute);
        PerformanceMonitorSnapshot sample = hub.Snapshot();
        AssertReadSample(sample, elapsedSeconds: 30, processBytes: 32 * MiB, processRate: 64 * MiB, unattributedRate: 64 * MiB);
        AssertReadDiagnosis(sample, completeMinutes: 0, consecutiveHighMinutes: 0, diagnosed: false);

        probe.Step(halfMinute, 0, 0, 0, 0, 32UL << 20);
        clock.Advance(halfMinute);
        sample = hub.Snapshot();
        AssertReadSample(sample, elapsedSeconds: 30, processBytes: 32 * MiB, processRate: 64 * MiB, unattributedRate: 64 * MiB);
        AssertReadDiagnosis(sample, completeMinutes: 1, consecutiveHighMinutes: 1, diagnosed: true);
    }

    [Fact]
    public void UnattributedDiskReadWaitsForConfiguredConsecutiveMinutes()
    {
        const long MiB = 1L << 20;
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes };
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 60_000, UnattributedReadMinutes = 3 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        CaptureBaseline(hub, clock, probe);

        void CheckMinute(int completeMinutes, long processBytes, int consecutiveHighMinutes, bool diagnosed)
        {
            probe.Step(TimeSpan.FromMinutes(1), 0, 0, 0, 0, (ulong)processBytes);
            clock.Advance(TimeSpan.FromMinutes(1));
            PerformanceMonitorSnapshot sample = hub.Snapshot();
            AssertReadSample(sample, elapsedSeconds: 60, processBytes, processRate: processBytes, unattributedRate: processBytes);
            AssertReadDiagnosis(sample, completeMinutes, consecutiveHighMinutes, diagnosed);
        }

        CheckMinute(1, 64 * MiB, consecutiveHighMinutes: 1, diagnosed: false);
        CheckMinute(2, 64 * MiB, consecutiveHighMinutes: 2, diagnosed: false);
        CheckMinute(3, 64 * MiB - 1, consecutiveHighMinutes: 0, diagnosed: false);
        CheckMinute(4, 64 * MiB, consecutiveHighMinutes: 1, diagnosed: false);
        CheckMinute(5, 64 * MiB, consecutiveHighMinutes: 2, diagnosed: false);
        CheckMinute(6, 64 * MiB, consecutiveHighMinutes: 3, diagnosed: true);
    }

    [Fact]
    public void ConfigureChangingUnattributedReadMinutesResetsSustainedMinuteStreak()
    {
        IoManualClock clock = new(BaseUtc);
        FakePerformanceProbe probe = new(BaseUtc) { ProcessReadSource = ProcessDiskReadSource.LinuxReadBytes };
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 60_000, UnattributedReadMinutes = 3 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);

        void HighMinute()
        {
            probe.Step(TimeSpan.FromMinutes(1), 0, 0, 0, 0, 64UL << 20);
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        HighMinute();
        HighMinute();
        Assert.False(hub.Snapshot().HasSustainedUnattributedDiskRead);

        // Lowering the threshold from 3 to 2 resets the active streak instead of triggering retroactively.
        hub.Configure(new PerformanceMonitorOptions { SampleIntervalMs = 60_000, UnattributedReadMinutes = 2 });
        Assert.False(hub.Snapshot().HasSustainedUnattributedDiskRead);

        HighMinute();
        Assert.False(hub.Snapshot().HasSustainedUnattributedDiskRead);
        HighMinute();
        Assert.True(hub.Snapshot().HasSustainedUnattributedDiskRead);
    }

    [Fact]
    public async Task TsvExportWritesUtf8WithoutBomTruncatesExistingFileAndHandlesCancel()
    {
        using MemoryStorageFile file = new();
        file.Stream.Write(Encoding.UTF8.GetBytes(new string('Z', 4096)));
        FakeStorageProvider provider = new() { Result = Task.FromResult<IStorageFile?>(file) };

        string content = PerformanceMinuteFormatter.TsvHeader + "\n";
        bool saved = await PerformanceTsvExport.ExportAsync(content, provider, new DateTime(2026, 12, 5, 16, 30, 5), CancellationToken.None);

        Assert.True(saved);
        Assert.Equal("meowchan-perf-2026-12-05-163005.tsv", provider.LastOptions!.SuggestedFileName);
        byte[] bytes = file.Stream.ToArray();
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(content, Encoding.UTF8.GetString(bytes));

        FakeStorageProvider cancelled = new() { Result = Task.FromResult<IStorageFile?>(null) };
        Assert.False(await PerformanceTsvExport.ExportAsync(content, cancelled, new DateTime(2026, 12, 5, 16, 30, 5), CancellationToken.None));
    }

    [Fact]
    public void LinuxProcStatusParserExtractsBinaryRssHwmAndThreads()
    {
        const string sample = """
            Name:	MeowChan
            State:	S (sleeping)
            VmPeak:	  900000 kB
            VmHWM:	  512000 kB
            VmRSS:	  262144 kB
            Threads:	42
            """;

        Assert.True(PerformanceProcessProbe.TryParseLinuxProcStatus(sample, out long rss, out long hwm, out int threads));
        Assert.Equal(262144L * 1024L, rss);
        Assert.Equal(512000L * 1024L, hwm);
        Assert.Equal(42, threads);

        Assert.False(PerformanceProcessProbe.TryParseLinuxProcStatus("Name:\tMeowChan\n", out _, out _, out _));
    }

    [Fact]
    public void UnitsFormatBinaryKiBMiBGiBAndPerMinuteRatesAcrossCultures()
    {
        CultureInfo en = CultureInfo.GetCultureInfo("en-US");
        CultureInfo de = CultureInfo.GetCultureInfo("de-DE");

        Assert.Equal("512\u00A0KiB/min", PerformanceUnits.RatePerMinute(512L << 10, en));
        Assert.Equal("64\u00A0MiB/min", PerformanceUnits.RatePerMinute(64L << 20, en));
        Assert.Equal("1.5\u00A0GiB/min", PerformanceUnits.RatePerMinute(1.5 * (1L << 30), en));
        Assert.Equal("1,5\u00A0GiB/min", PerformanceUnits.RatePerMinute(1.5 * (1L << 30), de));
        Assert.Equal("12.5\u00A0%", PerformanceUnits.Percent(12.5, en));
        Assert.Equal("12,5\u00A0%", PerformanceUnits.Percent(12.5, de));
        Assert.Equal("\u22126\u00A0min", PerformanceUnits.HistorySpanAxis(180, 2000, en));
        Assert.Equal("\u221290\u00A0s", PerformanceUnits.HistorySpanAxis(45, 2000, en));
        Assert.Equal("1\u00A0h\u00A005\u00A0min", PerformanceUnits.Duration(3900, en));
    }

    private static void CaptureBaseline(PerformanceMonitorHub hub, IoManualClock clock, FakePerformanceProbe probe)
    {
        Assert.Equal(0, probe.CaptureCount);
        clock.Advance(TimeSpan.Zero);
        Assert.Equal(1, probe.CaptureCount);
        PerformanceMonitorSnapshot sample = hub.Snapshot();
        Assert.True(sample.HasBaseline);
        Assert.False(sample.HasRates);
        AssertReadDiagnosis(sample, completeMinutes: 0, consecutiveHighMinutes: 0, diagnosed: false);
    }

    private static void AssertReadSample(PerformanceMonitorSnapshot sample, double elapsedSeconds, long? processBytes,
        double? processRate, double? unattributedRate)
    {
        Assert.True(sample.HasRates);
        Assert.Equal(elapsedSeconds, sample.Latest.ElapsedSeconds);
        ProcessDiskReadDelta? delta = processBytes is long bytes
            ? new ProcessDiskReadDelta(ProcessDiskReadSource.LinuxReadBytes, bytes) : null;
        Assert.Equal(delta, sample.Latest.RawProcessDiskRead);
        Assert.Equal(processRate, sample.Latest.ProcessDiskReadBytesPerMinute);
        Assert.Equal(unattributedRate, sample.Latest.UnattributedDiskReadBytesPerMinute);
    }

    private static void AssertReadDiagnosis(PerformanceMonitorSnapshot sample, int completeMinutes,
        int consecutiveHighMinutes, bool diagnosed)
    {
        Assert.Equal(completeMinutes, sample.CompletedMinutesCount);
        Assert.Equal(consecutiveHighMinutes, sample.ConsecutiveHighUnattributedReadMinutes);
        Assert.Equal(diagnosed, sample.HasSustainedUnattributedDiskRead);
    }

    private static Dictionary<string, string> ReadTsvRow(string[] columns, string row)
    {
        string[] fields = row.Split('\t');
        Assert.Equal(columns.Length, fields.Length);
        return columns.Zip(fields).ToDictionary(field => field.First, field => field.Second, StringComparer.Ordinal);
    }

    private static void AssertTsvValues(Dictionary<string, string> row, params (string Column, string Value)[] expected) =>
        Assert.Equal(expected, expected.Select(field => (field.Column, row[field.Column])));

    private sealed class FakePerformanceProbe(DateTimeOffset startUtc) : IPerformanceProbe
    {
        private TimeSpan _uptime = TimeSpan.FromSeconds(10);
        private long _cpuMs = 1_000;
        private long _diskRead = 10L << 20;
        private ulong _processRead = 30UL << 20;
        private long _diskWrite = 5L << 20;
        private long _recheckBytes = 2L << 20;
        private long _recheckFiles = 2;

        internal int CaptureCount { get; private set; }
        internal PerformanceMonitorMode LastMode { get; private set; }
        internal int ActiveDownloads { get; set; } = 3;
        internal Action? AfterCapture { get; set; }
        internal TimeSpan WallClockOffset { get; set; }
        internal ProcessDiskReadSource? ProcessReadSource { get; set; }
        internal ProcessDiskReadCounter? ProcessLogicalRead { get; set; }
        internal MediaReadTotals? MediaReads { get; set; }
        internal string? Phase { get; set; }

        internal void Step(TimeSpan delta, long cpuDeltaMs, long diskReadDelta, long diskWriteDelta, long recheckDelta,
            ulong processReadDelta = 0)
        {
            _uptime += delta;
            _cpuMs += cpuDeltaMs;
            _diskRead += diskReadDelta;
            _processRead += processReadDelta;
            _diskWrite += diskWriteDelta;
            _recheckBytes += recheckDelta;
            if (recheckDelta > 0) _recheckFiles++;
        }

        public PerformanceProbeReading Capture(PerformanceMonitorMode mode)
        {
            CaptureCount++;
            LastMode = mode;
            DateTimeOffset ts = startUtc + _uptime + WallClockOffset;
            PerformanceMinuteReading minute = new(
                TimestampUtc: ts,
                Uptime: _uptime,
                Work: new PerformanceWorkTotals(_recheckFiles, _recheckBytes, 0, 0, 10, 5, 1L << 20, 512L << 10,
                    8, 8, 0, 0, 16L << 20, 20, 0, 1),
                Transfer: new TransferMeterTotals(16L << 20, 64L << 10, _diskWrite, _diskRead, 30, 0),
                Queue: new QueueOccupancyReading(ActiveDownloads, 4, 1, 16L << 20, 8),
                Runtime: new GcAndProcessReading(180L << 20, 240L << 20, 120L << 20, 300L << 20, 8L << 20, 16L << 20,
                    20, 5, 1, 12, 0, 0, 420L << 20, _cpuMs, 38, 12, 2),
                Workers: new PluginWorkerResourceSample(2, 3, 96L << 20, 1_500, 4L << 20),
                ProcessDiskRead: ProcessReadSource is { } source ? new ProcessDiskReadCounter(source, _processRead) : null)
            {
                MediaReads = MediaReads,
                ProcessLogicalRead = ProcessLogicalRead,
                Phase = Phase
            };
            VerificationDiagnosticsSnapshot verification = new(
                PendingScheduledVerifications: 12,
                PendingProvisionalRenewals: 3,
                PendingLegacyTargets: 1,
                LeftToNextCheck: 4,
                RoundDone: 25,
                RoundTotal: 40,
                CompletedSessionVerifications: _recheckFiles,
                CompletedSessionBytes: _recheckBytes,
                ReadBudgetMiBPerMinute: 64,
                FilesPerMinuteLimit: 60,
                NextDelay: TimeSpan.Zero,
                DeferredInTray: false,
                Paused: false,
                SessionVerifiedOriginals: 30);
            AfterCapture?.Invoke();
            return new PerformanceProbeReading(minute, 450L << 20, verification);
        }
    }

    private sealed class FakeStorageProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => true;
        public bool CanPickFolder => false;
        public FilePickerSaveOptions? LastOptions { get; private set; }
        public Task<IStorageFile?> Result { get; init; } = Task.FromResult<IStorageFile?>(null);

        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options)
        {
            LastOptions = options;
            return Result;
        }
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }

    private sealed class MemoryStorageFile : IStorageFile
    {
        internal MemoryStream Stream { get; } = new();
        public string Name => "perf.tsv";
        public Uri Path => throw new NotSupportedException();
        public bool CanBookmark => false;
        public Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(Stream);
        public Task<StorageItemProperties> GetBasicPropertiesAsync() => throw new NotSupportedException();
        public Task<string?> SaveBookmarkAsync() => throw new NotSupportedException();
        public Task<IStorageFolder?> GetParentAsync() => throw new NotSupportedException();
        public Task DeleteAsync() => throw new NotSupportedException();
        public Task<IStorageItem?> MoveAsync(IStorageFolder destination) => throw new NotSupportedException();
        public void Dispose() => Stream.Dispose();
    }
}
