using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PerformancePageTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AppliesLiveMetricsVerificationProgressSparklinesAndIcons() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);

        PerformanceMonitorSnapshot snapshot = BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64);
        page.Apply(snapshot);
        Settle(window);

        Assert.Equal("20.0\u00A0% of total CPU (10 logical cores)", page.FindControl<TextBlock>("CpuValue")!.Text);
        Assert.Equal("≈ 2 cores in use", page.FindControl<TextBlock>("CpuCoreValue")!.Text);
        Assert.Contains("420.0\u00A0MiB", page.FindControl<TextBlock>("MemoryRssValue")!.Text);
        Assert.Contains("180.0\u00A0MiB", page.FindControl<TextBlock>("MemoryHeapValue")!.Text);
        Assert.Contains("64\u00A0MiB/min", page.FindControl<TextBlock>("DiskReadValue")!.Text);
        Assert.Contains("16\u00A0MiB/min", page.FindControl<TextBlock>("DiskWriteValue")!.Text);
        Assert.Contains("1.5\u00A0GiB/min", page.FindControl<TextBlock>("ProcessDiskReadText")!.Text);
        Assert.Contains("1.44\u00A0GiB/min", page.FindControl<TextBlock>("UnattributedDiskReadText")!.Text);
        Assert.True(page.FindControl<TextBlock>("ProcessDiskReadSourceText")!.IsVisible);
        Assert.True(page.FindControl<TextBlock>("UnattributedDiskReadDiagnostic")!.IsVisible);
        Assert.Contains("32\u00A0MiB/min", page.FindControl<TextBlock>("RecheckRateValue")!.Text);
        Assert.Equal("16", page.FindControl<TextBlock>("RecheckPendingValue")!.Text);
        Assert.Contains("25 / 40", page.FindControl<TextBlock>("RecheckRoundValue")!.Text);
        Assert.Equal(62.5, page.FindControl<ProgressBar>("RecheckRoundProgress")!.Value, precision: 1);
        Assert.Contains("64\u00A0MiB/min", page.FindControl<TextBlock>("RecheckBudgetValue")!.Text);
        Assert.Equal(50.0, page.FindControl<ProgressBar>("RecheckBudgetProgress")!.Value, precision: 1);
        Assert.Equal("2", page.FindControl<TextBlock>("WorkersCountValue")!.Text);
        Assert.Contains("96.0\u00A0MiB", page.FindControl<TextBlock>("WorkersRamValue")!.Text);
        Assert.Equal("4", page.FindControl<TextBlock>("DownloadsActiveValue")!.Text);
        Assert.Equal("38", page.FindControl<TextBlock>("ThreadsProcessValue")!.Text);
        Assert.Equal(Texts.T("perf.phases.summary", "42"), page.FindControl<TextBlock>("PhasesSummaryText")!.Text);

        Assert.True(page.CpuSparkline.HasActivity);
        Assert.True(page.MemorySparkline.HasActivity);
        Assert.True(page.DiskSparkline.HasActivity);
        Assert.True(page.RecheckSparkline.HasActivity);
        Assert.True(page.WorkersSparkline.HasActivity);
        Assert.True(page.DownloadsSparkline.HasActivity);
        Assert.True(page.ThreadsSparkline.HasActivity);

        Assert.Equal("save", IconButtons.KeyOf(page.ExportButton));
        Assert.Equal("rotate-ccw", IconButtons.KeyOf(page.MenuButton));
        Assert.Equal(Texts.T("perf.clear") + "…", page.MenuButton.Content);
        Assert.DoesNotContain("primary", page.ExportButton.Classes);
        Assert.NotNull(page.FindControl<ContentControl>("CpuCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("MemoryCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("DiskCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("VerificationCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("WorkersCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("DownloadsCardIcon")!.Content);
        Assert.NotNull(page.FindControl<ContentControl>("ThreadsCardIcon")!.Content);

        // Deferred-in-tray & paused verification badges update cleanly
        page.Apply(BuildSnapshot(deferredInTray: true, paused: false, readBudgetMiB: 0, processDiskReadAvailable: false));
        Assert.Contains("Not available", page.FindControl<TextBlock>("ProcessDiskReadText")!.Text);
        Assert.Contains("Not available", page.FindControl<TextBlock>("UnattributedDiskReadText")!.Text);
        Assert.False(page.FindControl<TextBlock>("ProcessDiskReadSourceText")!.IsVisible);
        Assert.False(page.FindControl<TextBlock>("UnattributedDiskReadDiagnostic")!.IsVisible);
        Assert.Equal(Texts.T("perf.recheck.state.deferredTray"), page.FindControl<TextBlock>("VerificationStateText")!.Text);
        Assert.Equal(Texts.T("perf.recheck.budgetUnlimited"), page.FindControl<TextBlock>("RecheckBudgetValue")!.Text);
    });

    [Fact]
    public void VerificationShowsPausedTextAndAnEightDipDot() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: true, readBudgetMiB: 64));
        Settle(window);

        Border dot = page.FindControl<Border>("VerificationStateDot")!;
        TextBlock state = page.FindControl<TextBlock>("VerificationStateText")!;
        Assert.Contains("thread-status-dot", dot.Classes);
        Assert.Contains("verification-paused", dot.Classes);
        Assert.Equal(new Size(WorkspaceMetrics.Space8, WorkspaceMetrics.Space8), dot.Bounds.Size);
        Assert.Equal(Texts.T("perf.recheck.state.paused"), state.Text);
        Point offset = dot.TranslatePoint(default, state)!.Value;
        Assert.True(offset.X + dot.Bounds.Width < 0);
        Assert.InRange(Math.Abs(offset.Y + (dot.Bounds.Height - state.Bounds.Height) / 2), 0, 1);
    });

    [Fact]
    public void SqliteEstimatesAreShownSeparatelyAndReduceTheDisplayedRemainder() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        SqliteReadRates reads = new(256L << 20, 256L << 20, 896L << 20);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, sqliteReadEstimate: reads));
        Settle(window);

        TextBlock estimate = page.FindControl<TextBlock>("SqliteReadEstimateText")!;
        Assert.True(estimate.IsVisible);
        Assert.Equal(Texts.T("perf.disk.sqliteEstimate", PerformanceUnits.RatePerMinute(reads.ArchiveIndex),
            PerformanceUnits.RatePerMinute(reads.Journal), PerformanceUnits.RatePerMinute(reads.Catalog)), estimate.Text);
        Assert.Equal(Texts.T("perf.disk.unattributedEstimate", PerformanceUnits.RatePerMinute(64L << 20)),
            page.FindControl<TextBlock>("UnattributedDiskReadText")!.Text);
        Assert.Contains("64\u00A0MiB/min", page.FindControl<TextBlock>("DiskReadValue")!.Text);
        Assert.Contains("1.5\u00A0GiB/min", page.FindControl<TextBlock>("ProcessDiskReadText")!.Text);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcessReadRatesAreDashesUntilTheFirstInterval(bool hasBaseline) => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(new PerformanceMonitorSnapshot { HasBaseline = hasBaseline, Mode = PerformanceMonitorMode.Visible });
        Assert.Equal(Texts.T("perf.disk.process", "—"), page.FindControl<TextBlock>("ProcessDiskReadText")!.Text);
        Assert.Equal(Texts.T("perf.disk.unattributed", "—"), page.FindControl<TextBlock>("UnattributedDiskReadText")!.Text);
        Assert.False(page.FindControl<TextBlock>("ProcessDiskReadSourceText")!.IsVisible);
    });

    [Fact]
    public void ShowsAndRelocalizesTheMaterialLoadHintOnlyWhenReported() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        TextBlock hint = page.FindControl<TextBlock>("WindowMaterialLoadHint")!;
        Assert.False(hint.IsVisible);

        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, materialLoad: true));
        Assert.True(hint.IsVisible);
        string? english = hint.Text;
        Texts.SetLanguage("de");
        Assert.Equal(Texts.T("perf.windowMaterial.hint"), hint.Text);
        Assert.NotEqual(english, hint.Text);

        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));
        Assert.False(hint.IsVisible);
    });

    [Fact]
    public void ThemeSwitchBetweenLightAndDarkUpdatesSparklinePensAndKeepsDynamicBrushes() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));

        window.RequestedThemeVariant = ThemeVariant.Light;
        Settle(window);
        Assert.Equal(ThemeVariant.Light, page.CpuSparkline.ActualThemeVariant);
        var lightCpuPens = page.CpuSparkline.RenderPens;
        var lightMemPens = page.MemorySparkline.RenderPens;
        Assert.NotNull(page.CpuSparkline.Stroke);
        Assert.NotNull(page.MemorySparkline.Stroke);
        Assert.NotNull(page.MemorySparkline.SecondaryStroke);

        window.RequestedThemeVariant = ThemeVariant.Dark;
        Settle(window);
        Assert.Equal(ThemeVariant.Dark, page.CpuSparkline.ActualThemeVariant);
        var darkCpuPens = page.CpuSparkline.RenderPens;
        var darkMemPens = page.MemorySparkline.RenderPens;
        Assert.NotSame(lightCpuPens.Primary, darkCpuPens.Primary);
        Assert.NotSame(lightMemPens.Primary, darkMemPens.Primary);
        Assert.NotSame(lightMemPens.Secondary, darkMemPens.Secondary);
        Assert.NotNull(page.CpuSparkline.Stroke);
        Assert.NotNull(page.MemorySparkline.Stroke);
    });

    [Fact]
    public void BackgroundSamplesDoNotReachThePageAndItsFirstSnapshotAlreadyShowsTheHistory() => Run(() =>
    {
        IoManualClock clock = new(BaseUtc);
        StaticProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock,
            new PerformanceMonitorOptions { BackgroundIntervalSeconds = 2 });
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Attach(hub);
        page.IsVisible = false;
        int callbacks = 0;
        hub.Sampled += () =>
        {
            callbacks++;
            page.Apply(page.TakeSnapshot(hub));
        };
        hub.StartSessionRecording();
        clock.Advance(TimeSpan.Zero);
        for (int i = 0; i < 4; i++) Tick();

        const int probes = 20;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < probes; i++) Tick();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(0, callbacks);
        Assert.Equal(0, page.CpuSparkline.SampleCount);
        Assert.Equal(probes + 5, hub.HiddenSampleCount);
        // Includes the fake clock and the phase observer, with no TSV bucket closing in the measured interval.
        Assert.InRange(allocated, 0L, 1024L * probes);

        using var pageClaim = hub.Subscribe(PerformanceMonitorMode.Visible);
        page.IsVisible = true;
        Settle(window);
        page.Apply(page.TakeSnapshot(hub));
        Assert.Equal(probes + 4, page.CpuSparkline.SampleCount);
        Assert.Empty(page.CpuSparkline.Gaps);
        Assert.Contains(Texts.T("perf.recording.backgroundInterval", "2"),
            page.FindControl<TextBlock>("RecordingSummaryText")!.Text);

        Tick();
        Assert.Equal(1, callbacks);

        void Tick()
        {
            var elapsed = TimeSpan.FromSeconds(2);
            PerformanceDiagnostics.Record("media.file.hash");
            probe.Advance(elapsed);
            clock.Advance(elapsed);
        }
    });

    [Fact]
    public void ExportTsvAndClearHistoryActionsWorkThroughPageBoundary() => Run(() =>
    {
        IoManualClock clock = new(BaseUtc);
        StaticProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(
            probe,
            clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 60, ExportMinutes = 10 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);

        for (int i = 0; i < 32; i++)
        {
            probe.Advance(TimeSpan.FromSeconds(2));
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        using PerformancePage page = new();
        page.Attach(hub);
        using PageHostWindow window = new(page);
        page.Apply(hub.Snapshot());
        Settle(window);
        Assert.True(page.ExportButton.IsEnabled);

        using MemoryFile file = new();
        FakeProvider provider = new() { Result = Task.FromResult<IStorageFile?>(file) };
        bool saved = BooruComponentDispatcher.Wait(page.ExportTsvAsync(provider));
        Settle(window);

        Assert.True(saved);
        Assert.True(page.StatusOverlay.IsVisible);
        string exported = Encoding.UTF8.GetString(file.Stream.ToArray());
        string[] lines = exported.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(PerformanceMinuteFormatter.ExportTsvHeader, lines[0]);
        Assert.Equal(3, lines.Length); // header + 1 completed minute + 1 final partial row

        Assert.Equal(Texts.T("perf.export.done", "2"), page.StatusMessage.Text);
        Texts.SetLanguage("de");
        Assert.True(page.StatusOverlay.IsVisible);
        Assert.Equal("TSV-Export abgeschlossen. Exportierte Zeilen: 2.", page.StatusMessage.Text);

        page.ClearHistory();
        Settle(window);
        Assert.Equal(0, hub.Snapshot().SampleCount);
        Assert.True(page.CpuSparkline.IsIdle);
        Assert.Equal(Texts.T("perf.clear.done"), page.StatusMessage.Text);
        Texts.SetLanguage("en");
        Assert.Equal("Performance history cleared.", page.StatusMessage.Text);
    });

    [Fact]
    public void ClearHistoryConfirmationCancelKeepsHistoryAndConfirmClearsIt() => Run(() =>
    {
        IoManualClock clock = new(BaseUtc);
        StaticProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(
            probe,
            clock,
            new PerformanceMonitorOptions { SampleIntervalMs = 2000, HistorySamples = 60, ExportMinutes = 10 },
            activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);

        for (int i = 0; i < 16; i++)
        {
            probe.Advance(TimeSpan.FromSeconds(2));
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        using PerformancePage page = new();
        page.Attach(hub);
        using PageHostWindow window = new(page);
        page.Apply(hub.Snapshot());
        Settle(window);

        Assert.True(page.ClearAvailable);
        int samplesBefore = hub.Snapshot().SampleCount;
        Assert.True(samplesBefore > 0);

        page.OpenClearConfirmation();
        Settle(window);
        Assert.True(page.ClearConfirmation.IsOpen);

        page.ClearConfirmation.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(page.ClearConfirmation.IsOpen);
        Assert.Equal(samplesBefore, hub.Snapshot().SampleCount);

        page.OpenClearConfirmation();
        Settle(window);
        Assert.True(page.ClearConfirmation.IsOpen);
        page.ClearConfirmation.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);

        Assert.False(page.ClearConfirmation.IsOpen);
        Assert.Equal(0, hub.Snapshot().SampleCount);
        Assert.True(page.CpuSparkline.IsIdle);
        Assert.Equal(Texts.T("perf.clear.done"), page.StatusMessage.Text);
    });

    [Fact]
    public void RecordingGapAppearsInTheSummaryAndOnEveryChartAndClearsWithHistory() => Run(() =>
    {
        IoManualClock clock = new(BaseUtc);
        StaticProbe probe = new(BaseUtc);
        using PerformanceMonitorHub hub = new(probe, clock, activateGlobalCounters: false);
        using PerformanceMonitorSubscription sub = hub.Subscribe(PerformanceMonitorMode.Visible);
        clock.Advance(TimeSpan.Zero);
        Advance(TimeSpan.FromSeconds(2));
        sub.Mode = PerformanceMonitorMode.None;
        Advance(TimeSpan.FromMinutes(2));
        sub.Mode = PerformanceMonitorMode.Visible;
        clock.Advance(TimeSpan.Zero);
        Advance(TimeSpan.FromSeconds(2));
        Advance(TimeSpan.FromSeconds(2));

        Texts.SetLanguage("de");
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Attach(hub);
        PerformanceMonitorSnapshot snapshot = page.TakeSnapshot(hub);
        page.Apply(snapshot);
        Settle(window);

        PerformanceChartGap gap = Assert.Single(snapshot.Series.Gaps);
        TextBlock summary = page.FindControl<TextBlock>("RecordingSummaryText")!;
        Assert.Contains("3/181", summary.Text);
        Assert.Contains(Texts.T("perf.recording.gapLegend"), summary.Text);
        MetricSparkline[] graphs =
        [
            page.CpuSparkline, page.MemorySparkline, page.DiskSparkline, page.WorkersSparkline,
            page.RecheckSparkline, page.DownloadsSparkline, page.ThreadsSparkline
        ];
        foreach (MetricSparkline graph in graphs)
        {
            Assert.Equal(gap, Assert.Single(graph.Gaps));
            Assert.Equal(Texts.T("perf.recording.gapInactive"), ToolTip.GetTip(graph));
            Assert.Equal(Texts.T("perf.recording.gapInactive"), AutomationProperties.GetHelpText(graph));
        }

        Texts.SetLanguage("en");
        Assert.Contains(Texts.T("perf.recording.gapLegend"), summary.Text);
        Assert.Equal(Texts.T("perf.recording.gapInactive"), ToolTip.GetTip(page.MemorySparkline));

        page.ClearHistory();
        Assert.DoesNotContain(Texts.T("perf.recording.gapLegend"), summary.Text);
        foreach (MetricSparkline graph in graphs)
        {
            Assert.Empty(graph.Gaps);
            Assert.Null(ToolTip.GetTip(graph));
        }

        void Advance(TimeSpan elapsed)
        {
            probe.Advance(elapsed);
            clock.Advance(elapsed);
        }
    });

    [Fact]
    public void EllipsizedMetricCaptionsKeepTheirFullLocalizedTooltips() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        (string Name, string Key)[] labels =
        [
            ("CpuCaption", "perf.cpu.caption"),
            ("MemoryRssCaption", "perf.memory.rss"), ("MemoryHeapCaption", "perf.memory.heap"),
            ("DiskReadCaption", "perf.disk.read"), ("DiskWriteCaption", "perf.disk.write"),
            ("RecheckRateCaption", "perf.recheck.rate"), ("RecheckPendingCaption", "perf.recheck.pending"),
            ("RecheckRoundCaption", "perf.recheck.round"), ("RecheckBudgetCaption", "perf.recheck.budget"),
            ("WorkersCountCaption", "perf.workers.count"), ("WorkersRamCaption", "perf.workers.ram"),
            ("DownloadsActiveCaption", "perf.downloads.active"), ("ThreadsProcessCaption", "perf.threads.process")
        ];
        foreach (string language in new[] { "en", "de", "ru" })
        {
            Texts.SetLanguage(language);
            foreach (var (name, key) in labels)
            {
                TextBlock caption = page.FindControl<TextBlock>(name)!;
                Assert.Equal(TextTrimming.CharacterEllipsis, caption.TextTrimming);
                Assert.Equal(Texts.Own(key), caption.Text);
                Assert.Equal(caption.Text, ToolTip.GetTip(caption));
            }
        }
    });

    [Fact]
    public void SwitchingCpuBasisUpdatesValuePeakAndAxisWithoutChangingCoreEquivalents() => Run(() =>
    {
        using PerformancePage page = new();
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));

        Assert.Equal("Peak: 20.0\u00A0%", page.FindControl<TextBlock>("CpuPeakDetail")!.Text);
        Assert.Equal("−4\u00A0s", page.FindControl<TextBlock>("CpuAxisStart")!.Text);
        Assert.Equal("20.0\u00A0%", page.FindControl<TextBlock>("CpuAxisTop")!.Text);
        Assert.Equal("10.0\u00A0%", page.FindControl<TextBlock>("CpuAxisHalf")!.Text);
        Assert.Equal("0.0\u00A0%", page.FindControl<TextBlock>("CpuAxisZero")!.Text);
        Point[] points = page.CpuSparkline.Layout(new Size(400, 72)).Primary;
        Assert.Equal(2, points[0].X);
        Assert.Equal(398, points[^1].X);

        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, singleCore: true));
        Assert.Equal("200\u00A0% of one core (10 logical cores)", page.FindControl<TextBlock>("CpuValue")!.Text);
        Assert.Equal("≈ 2 cores in use", page.FindControl<TextBlock>("CpuCoreValue")!.Text);
        Assert.Equal("Peak: 200\u00A0%", page.FindControl<TextBlock>("CpuPeakDetail")!.Text);
        Assert.Equal("200\u00A0%", page.FindControl<TextBlock>("CpuAxisTop")!.Text);

        Assert.Contains("CPU 20.0\u00A0% of all cores", TrayStatsModel.Tooltip(default, PerformanceCpu.Compact(200, 10, false)));
        Assert.Contains("CPU 200\u00A0% of one core", TrayStatsModel.Tooltip(default, PerformanceCpu.Compact(200, 10, true)));
    });

    [Theory]
    [InlineData(800)]
    [InlineData(1280)]
    [InlineData(1920)]
    public void ChartsStayInsideStatusViewportAndDiagnosticsFooterScrollsFullyIntoView(int width) => Run(() =>
    {
        StatusPage status = new();
        using PerformancePage page = new();
        status.AttachPerformance(page);
        status.ShowSegment(StatusSegment.Performance);
        using PageHostWindow window = new(status) { Width = width };
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, materialLoad: true));
        page.FindControl<Expander>("PerformanceExplanation")!.IsExpanded = true;
        Settle(window);

        ScrollViewer scroll = page.FindControl<ScrollViewer>("PerformanceScroll")!;
        Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
        foreach (MetricSparkline chart in new[] { page.CpuSparkline, page.MemorySparkline, page.DiskSparkline,
            page.RecheckSparkline, page.WorkersSparkline, page.DownloadsSparkline, page.ThreadsSparkline })
        {
            Assert.Equal(72, chart.Bounds.Height);
            Assert.True(chart.Bounds.Width > 0);
            Point chartRight = chart.TranslatePoint(new Point(chart.Bounds.Width, 0), scroll)!.Value;
            Assert.InRange(chartRight.X, 0, scroll.Bounds.Width + 1);
        }

        scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        Settle(window);
        Border footer = page.FindControl<Border>("DiagnosticsFooterBar")!;
        Point footerTop = footer.TranslatePoint(default, scroll)!.Value;
        Assert.InRange(footerTop.Y, 0, scroll.Bounds.Height - footer.Bounds.Height + 1);
    });

    [Fact]
    public void SparklineAxisColumnsShareUniformWidthAcrossAllSevenCards() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        foreach (string axisTop in new[]
        {
            "CpuAxisTop", "MemoryAxisTop", "DiskAxisTop", "WorkersAxisTop",
            "RecheckAxisTop", "DownloadsAxisTop", "ThreadsAxisTop"
        })
        {
            Grid axisColumn = Assert.IsType<Grid>(page.FindControl<TextBlock>(axisTop)!.Parent);
            Assert.Equal(82d, axisColumn.Width);
        }
    });

    [Fact]
    public void ExportAndClearAvailabilityExplainWaitingStateUntilSamplesArrive() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);

        Assert.False(page.ExportButton.IsEnabled);
        Assert.False(page.ClearAvailable);
        Assert.True(ToolTip.GetShowOnDisabled(page.ExportButton));
        Assert.Equal(Texts.T("perf.export.empty"), ToolTip.GetTip(page.ExportButton));
        Assert.Equal(Texts.T("perf.export.empty"), AutomationProperties.GetHelpText(page.ExportButton));

        Texts.SetLanguage("de");
        Assert.Equal(Texts.T("perf.export.empty"), ToolTip.GetTip(page.ExportButton));

        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, canExport: false));
        Assert.False(page.ExportButton.IsEnabled);
        Assert.True(page.ClearAvailable);
        Assert.Equal(Texts.T("perf.export.empty"), ToolTip.GetTip(page.ExportButton));

        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, canExport: true));
        Assert.True(page.ExportButton.IsEnabled);
        Assert.True(page.ClearAvailable);
        Assert.Null(ToolTip.GetTip(page.ExportButton));
        Assert.Null(AutomationProperties.GetHelpText(page.ExportButton));
    });

    [Fact]
    public void StatusSegmentHeadersUseCenteredLabelsWithAccessibleNamesAndTextsCulture() => Run(() =>
    {
        StatusPage status = new();
        using PageHostWindow window = new(status);
        try
        {
            TextBlock statisticsHeader = Assert.IsType<TextBlock>(status.StatisticsTab.Header);
            Assert.Equal(VerticalAlignment.Center, statisticsHeader.VerticalAlignment);
            Assert.Equal(Texts.T("nav.statistics"), statisticsHeader.Text);
            Assert.Equal(statisticsHeader.Text, AutomationProperties.GetName(status.StatisticsTab));

            StackPanel diagnosticsHeader = Assert.IsType<StackPanel>(status.DiagnosticsTab.Header);
            Assert.Equal(VerticalAlignment.Center, diagnosticsHeader.VerticalAlignment);
            TextBlock diagnosticsLabel = Assert.IsType<TextBlock>(diagnosticsHeader.Children[0]);
            Border diagnosticsBadge = Assert.IsType<Border>(diagnosticsHeader.Children[1]);
            TextBlock diagnosticsBadgeText = Assert.IsType<TextBlock>(diagnosticsBadge.Child);
            Assert.Equal(VerticalAlignment.Center, diagnosticsLabel.VerticalAlignment);
            Assert.Equal(VerticalAlignment.Center, diagnosticsBadge.VerticalAlignment);
            Assert.Contains("tnum", diagnosticsBadgeText.Classes);
            Assert.Equal(Texts.T("nav.diagnostics"), diagnosticsLabel.Text);
            Assert.False(diagnosticsBadge.IsVisible);
            Assert.DoesNotContain("workspace-status-warning", diagnosticsBadge.Classes);
            Assert.Equal(StatusPage.DiagnosticsHeader(0), AutomationProperties.GetName(status.DiagnosticsTab));

            TextBlock performanceHeader = Assert.IsType<TextBlock>(status.PerformanceTab.Header);
            Assert.Equal(VerticalAlignment.Center, performanceHeader.VerticalAlignment);
            Assert.Equal(Texts.T("nav.performance"), performanceHeader.Text);
            Assert.Equal(performanceHeader.Text, AutomationProperties.GetName(status.PerformanceTab));

            status.ApplyCounts(1, 2, 7);
            Assert.True(diagnosticsBadge.IsVisible);
            Assert.Contains("workspace-status-warning", diagnosticsBadge.Classes);
            Assert.Equal(7.ToString(Texts.Culture), diagnosticsBadgeText.Text);
            Assert.Equal(StatusPage.DiagnosticsHeader(7), AutomationProperties.GetName(status.DiagnosticsTab));

            status.ApplyCounts(1, 2, 0);
            Assert.False(diagnosticsBadge.IsVisible);
            Assert.DoesNotContain("workspace-status-warning", diagnosticsBadge.Classes);
            Assert.Equal(StatusPage.DiagnosticsHeader(0), AutomationProperties.GetName(status.DiagnosticsTab));

            status.ApplyCounts(1, 2, 7);

            Texts.SetLanguage("de");
            Assert.Equal(Texts.T("nav.statistics"), statisticsHeader.Text);
            Assert.Equal(statisticsHeader.Text, AutomationProperties.GetName(status.StatisticsTab));
            Assert.Equal(Texts.T("nav.diagnostics"), diagnosticsLabel.Text);
            Assert.Equal(StatusPage.DiagnosticsHeader(7), AutomationProperties.GetName(status.DiagnosticsTab));
            Assert.Equal(Texts.T("nav.performance"), performanceHeader.Text);
            Assert.Equal(performanceHeader.Text, AutomationProperties.GetName(status.PerformanceTab));
        }
        finally
        {
            status.EndLifetime();
        }
    });

    [Fact]
    public void PairedCardsUseAutoStarAutoLayoutAndKeepSparklinesLevelAcrossLanguages() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);

        foreach (string cardName in new[] { "CpuCard", "MemoryCard", "DiskCard", "WorkersCard", "DownloadsCard", "ThreadsCard" })
        {
            Border card = page.FindControl<Border>(cardName)!;
            Grid layout = Assert.IsType<Grid>(card.Child);
            Assert.Equal(3, layout.RowDefinitions.Count);
            Assert.True(layout.RowDefinitions[0].Height.IsAuto, cardName);
            Assert.True(layout.RowDefinitions[1].Height.IsStar, cardName);
            Assert.True(layout.RowDefinitions[2].Height.IsAuto, cardName);
        }

        foreach (string language in new[] { "en", "de", "ru" })
        {
            Texts.SetLanguage(language);
            page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, materialLoad: true));
            Settle(window);

            AssertPairBaseline("TopCardsGrid", page.CpuSparkline, page.MemorySparkline);
            AssertPairBaseline("MiddleCardsGrid", page.DiskSparkline, page.WorkersSparkline);
            var pair = page.FindControl<Grid>("MiddleCardsGrid")!;
            var notes = Assert.IsType<StackPanel>(page.FindControl<TextBlock>("ProcessDiskReadText")!.Parent);
            Assert.Equal(2, Grid.GetColumnSpan(notes));
            Assert.True(notes.Bounds.Top >= page.FindControl<Border>("WorkersCard")!.Bounds.Bottom);
            TextBlock workerDetail = page.FindControl<TextBlock>("WorkersDetail")!;
            double gap = page.WorkersSparkline.TranslatePoint(default, pair)!.Value.Y
                - workerDetail.TranslatePoint(new Point(0, workerDetail.Bounds.Height), pair)!.Value.Y;
            Assert.InRange(gap, 0, workerDetail.Bounds.Height + WorkspaceMetrics.Space8 + 1);
            AssertPairBaseline("BottomCardsGrid", page.DownloadsSparkline, page.ThreadsSparkline);
        }

        void AssertPairBaseline(string gridName, MetricSparkline first, MetricSparkline second)
        {
            Grid host = page.FindControl<Grid>(gridName)!;
            double firstBottom = first.TranslatePoint(new Point(0, first.Bounds.Height), host)!.Value.Y;
            double secondBottom = second.TranslatePoint(new Point(0, second.Bounds.Height), host)!.Value.Y;
            Assert.Equal(firstBottom, secondBottom, precision: 1);
        }
    });

    [Fact]
    public void ChartAxesAndMetadataUseWorkspaceMetaTypographyAndWrapRecheckValues() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);

        foreach (string prefix in new[] { "Cpu", "Memory", "Disk", "Recheck", "Workers", "Downloads", "Threads" })
        {
            foreach (string suffix in new[] { "AxisTop", "AxisHalf", "AxisZero", "AxisStart", "AxisEnd" })
            {
                TextBlock label = page.FindControl<TextBlock>(prefix + suffix)!;
                Assert.Contains("workspace-meta", label.Classes);
                Assert.Contains("tnum", label.Classes);
            }

            TextBlock half = page.FindControl<TextBlock>(prefix + "AxisHalf")!;
            Assert.Equal(VerticalAlignment.Center, half.VerticalAlignment);
        }

        Assert.Equal(Texts.T("perf.recording.trayNote"), ToolTip.GetTip(page.FindControl<TextBlock>("RecordingSummaryText")!));
        Assert.Contains("workspace-meta", page.FindControl<TextBlock>("VerificationStateText")!.Classes);
        Assert.Equal(TextWrapping.Wrap, page.FindControl<TextBlock>("RecheckRoundValue")!.TextWrapping);
        Assert.Equal(TextWrapping.Wrap, page.FindControl<TextBlock>("RecheckBudgetValue")!.TextWrapping);
    });

    [Fact]
    public void DiagnosticsBadgeUsesWarningColorsInLightAndDark() => Run(() =>
    {
        StatusPage status = new();
        using PageHostWindow window = new(status);
        try
        {
            StackPanel diagnosticsHeader = Assert.IsType<StackPanel>(status.DiagnosticsTab.Header);
            Assert.Equal(WorkspaceMetrics.Space8, diagnosticsHeader.Spacing);
            Border badge = Assert.IsType<Border>(diagnosticsHeader.Children[1]);
            TextBlock badgeText = Assert.IsType<TextBlock>(badge.Child);

            status.ApplyCounts(1, 2, 4);
            Assert.True(badge.IsVisible);
            Assert.Contains("workspace-status-warning", badge.Classes);
            Assert.Contains("tnum", badgeText.Classes);

            foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                Settle(window);

                Color Resource(string key) => Assert.IsAssignableFrom<ISolidColorBrush>(
                    window.FindResource(window.ActualThemeVariant, key)).Color;
                Assert.Equal(Resource("Workspace.WarningSurface"), Assert.IsAssignableFrom<ISolidColorBrush>(badge.Background).Color);
                Assert.Equal(Resource("Workspace.Warning"), Assert.IsAssignableFrom<ISolidColorBrush>(badge.BorderBrush).Color);
                Assert.Equal(Resource("Workspace.Warning"), Assert.IsAssignableFrom<ISolidColorBrush>(badgeText.Foreground).Color);
            }
        }
        finally
        {
            status.EndLifetime();
        }
    });

    [Fact]
    public void StatusPageHostsPerformanceSegmentHandlesUnavailableTooltipAndShellKeyContext() => Run(() =>
    {
        StatusPage status = new();
        using PerformancePage performance = new();
        status.AttachPerformance(performance);
        using PageHostWindow window = new(status);
        try
        {
            status.ShowSegment(StatusSegment.Performance);
            Settle(window);
            Assert.Equal(StatusSegment.Performance, status.Segment);
            Assert.True(status.PerformanceHost.IsVisible);
            Assert.False(status.StatisticsHost.IsVisible);
            Assert.False(status.DiagnosticsHost.IsVisible);
            Assert.False(performance.FindControl<StackPanel>("PerformanceHeader")!.IsVisible);

            status.SetPerformanceAvailable(false);
            Assert.False(status.PerformanceTab.IsEnabled);
            Assert.Equal(Texts.T("status.performanceUnavailable"), ToolTip.GetTip(status.PerformanceTab));
            Assert.Equal(Texts.T("status.performanceUnavailable"), AutomationProperties.GetHelpText(status.PerformanceTab));

            status.SetPerformanceAvailable(true);
            Assert.True(status.PerformanceTab.IsEnabled);
            Assert.Equal(Texts.T("perf.subtitle"), ToolTip.GetTip(status.PerformanceTab));
            Assert.Equal(Texts.T("perf.subtitle"), AutomationProperties.GetHelpText(status.PerformanceTab));

            Assert.Equal("performance", MainWindow.ShellKeyContext(null, MainWindow.WorkspacePage.Status, false, false, StatusSegment.Performance));
        }
        finally
        {
            status.EndLifetime();
        }
    });

    [Fact]
    public void VerificationDetailsPairIndependentCountsAndBinarySizesInRussian() => Run(() =>
    {
        Texts.SetLanguage("ru");
        using PerformancePage page = new();
        TextBlock detail = page.FindControl<TextBlock>("RecheckRateDetail")!;
        foreach (int count in new[] { 0, 1, 2, 5, 11, 21, 22 })
        {
            page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64,
                completedVerifications: count));
            Assert.Equal($"За сеанс: файлов {count} · объём 128,0\u00A0MiB", detail.Text);
        }
    });

    [Fact]
    public void PerformanceTextsAreTranslatedInAllTwelveLanguagesWithValidPlaceholders()
    {
        Texts.Initialize();
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                foreach ((string key, _, _) in PerformanceCatalog.Entries)
                {
                    Assert.NotNull(Texts.Own(key));
                    string formatted = Texts.T(key, "10", "20", "30", "40", "50", "60");
                    Assert.NotEqual(key, formatted);
                    Assert.False(string.IsNullOrWhiteSpace(formatted), $"{language.Code}:{key}");
                    for (int i = 0; i < 6; i++)
                        Assert.DoesNotContain("{" + i + "}", formatted);
                }
            }
        }
        finally
        {
            Texts.SetLanguage("en");
        }
    }

    [Fact]
    public void YAxisLabelsStayVisibleWhenIdleSoEveryChartKeepsTheSameGutter() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64, idle: true));
        Settle(window);

        Assert.False(page.DiskSparkline.HasActivity);
        Assert.False(page.WorkersSparkline.HasActivity);
        Assert.True(page.FindControl<TextBlock>("DiskHistoryEmpty")!.IsEffectivelyVisible);
        var graphs = new[] { page.CpuSparkline, page.MemorySparkline, page.DiskSparkline, page.WorkersSparkline,
            page.RecheckSparkline, page.DownloadsSparkline, page.ThreadsSparkline };
        Assert.All(graphs, graph => Assert.False(graph.IsEffectivelyVisible));
        foreach (string prefix in new[] { "Cpu", "Memory", "Disk", "Recheck", "Workers", "Downloads", "Threads" })
            foreach (string suffix in new[] { "AxisTop", "AxisHalf", "AxisZero" })
            {
                TextBlock label = page.FindControl<TextBlock>(prefix + suffix)!;
                Assert.True(label.IsVisible, prefix + suffix);
                Assert.False(string.IsNullOrWhiteSpace(label.Text), prefix + suffix);
                Assert.False(label.IsEffectivelyVisible);
            }
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));
        Settle(window);
        Assert.All(graphs, graph => Assert.True(graph.IsEffectivelyVisible));
        Assert.False(page.FindControl<TextBlock>("DiskHistoryEmpty")!.IsVisible);
    });

    [Fact]
    public void MemoryDetailsAndSecondaryDiskTextsKeepUnitsTogetherAndUseSecondaryStyle() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));
        Settle(window);

        string gc = page.FindControl<TextBlock>("MemoryGcDetail")!.Text!;
        Assert.Contains("LOH\u00A0", gc);
        Assert.Contains("GC\u00A0", gc);
        foreach (string name in new[] { "ProcessDiskReadText", "UnattributedDiskReadText", "ProcessDiskReadSourceText", "DiskPeakDetail" })
            Assert.Contains("muted", page.FindControl<TextBlock>(name)!.Classes);
    });

    [Fact]
    public void SparklineGuidesUseFullPixelPensInLightAndDarkThemes() => Run(() =>
    {
        using PerformancePage page = new();
        using PageHostWindow window = new(page);
        page.Apply(BuildSnapshot(deferredInTray: false, paused: false, readBudgetMiB: 64));
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            window.RequestedThemeVariant = theme;
            Settle(window);
            foreach (MetricSparkline graph in new[] { page.CpuSparkline, page.DiskSparkline, page.WorkersSparkline })
            {
                Pen guide = Assert.IsType<Pen>(graph.RenderPens.Guide);
                Assert.Equal(1.0, guide.Thickness);
            }
        }
    });

    [Fact]
    public void PerformanceUnitsAreLocalizedAndNeverBreakBetweenNumberAndUnitInAllTwelveLanguages()
    {
        Texts.Initialize();
        try
        {
            Assert.Equal(12, Texts.Languages.Count);
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string[] samples =
                {
                    PerformanceUnits.Duration(3900), PerformanceUnits.Duration(75), PerformanceUnits.Duration(42),
                    PerformanceUnits.HistorySpanAxis(180, 2000), PerformanceUnits.HistorySpanAxis(45, 2000),
                    PerformanceUnits.RatePerMinuteFromMiB(64), PerformanceUnits.SizeFromMiB(3.5), PerformanceUnits.Percent(12.5),
                };
                foreach (string sample in samples)
                    Assert.DoesNotContain(' ', sample);
                foreach (string template in new[] { "perf.recording.active", "perf.memory.details" })
                {
                    string text = Texts.T(template, "10", "20", "30", "40", "50", "60");
                    Assert.DoesNotContain("LOH ", text);
                    Assert.DoesNotContain("GC ", text);
                    Assert.DoesNotContain("0 ms", text);
                    Assert.DoesNotContain("0 мс", text);
                }
            }

            Texts.SetLanguage("ru");
            Assert.Equal("1\u00A0ч\u00A005\u00A0мин", PerformanceUnits.Duration(3900));
            Assert.Equal("1\u00A0мин\u00A015\u00A0с", PerformanceUnits.Duration(75));
            Assert.Equal("\u22126\u00A0мин", PerformanceUnits.HistorySpanAxis(180, 2000));
            Assert.EndsWith("/мин", PerformanceUnits.RatePerMinuteFromMiB(64));
            Texts.SetLanguage("ja");
            Assert.Equal("\u22126分", PerformanceUnits.HistorySpanAxis(180, 2000));
        }
        finally
        {
            Texts.SetLanguage("en");
        }
    }

    private static PerformanceMonitorSnapshot BuildSnapshot(bool deferredInTray, bool paused, int readBudgetMiB,
        int completedVerifications = 18, bool processDiskReadAvailable = true, bool canExport = true, bool idle = false,
        bool materialLoad = false, bool singleCore = false, SqliteReadRates sqliteReadEstimate = default)
    {
        static float[] Series(bool idle, float[] values) => idle ? new float[values.Length] : values;
        VerificationDiagnosticsSnapshot verification = new(
            PendingScheduledVerifications: 12,
            PendingProvisionalRenewals: 3,
            PendingLegacyTargets: 1,
            LeftToNextCheck: 4,
            RoundDone: 25,
            RoundTotal: 40,
            CompletedSessionVerifications: completedVerifications,
            CompletedSessionBytes: 128L << 20,
            ReadBudgetMiBPerMinute: readBudgetMiB,
            FilesPerMinuteLimit: 60,
            NextDelay: TimeSpan.Zero,
            DeferredInTray: deferredInTray,
            Paused: paused,
            SessionVerifiedOriginals: 30);

        PerformancePhaseSummary phases = new(
            TotalEvents: 42,
            OverflowEvents: 0,
            ProjectionCount: 4,
            ProjectionMs: 5.0,
            WorkCacheCount: 2,
            WorkCacheMs: 2.0,
            WorkSqlCount: 10,
            WorkSqlMs: 3.0,
            QueueWorkerCount: 8,
            QueueWorkerMs: 12.5,
            FileHashes: 6,
            ManifestOps: 2,
            TopPhases: "queue.worker:12.5ms,host.projection.capture:5.0ms");

        PerformanceLiveSample latest = new(
            TimestampUtc: BaseUtc.AddMinutes(2),
            UptimeSeconds: 120,
            ElapsedSeconds: 2.0,
            CpuPct: 200,
            RssBytes: 420L << 20,
            PeakRssBytes: 460L << 20,
            ManagedHeapBytes: 180L << 20,
            ManagedLiveBytes: 120L << 20,
            ManagedCommittedBytes: 240L << 20,
            ManagedLohBytes: 16L << 20,
            GcGen0: 20,
            GcGen1: 5,
            GcGen2: 1,
            DiskReadBytesPerMinute: 64L << 20,
            DiskWriteBytesPerMinute: 16L << 20,
            RecheckBytesPerMinute: 32L << 20,
            RawDiskReadBytes: 2L << 20,
            RawDiskWriteBytes: 512L << 10,
            RawRecheckBytes: 1L << 20,
            ActiveDownloads: 4,
            PendingDownloads: 9,
            WaitingAdmissionDownloads: 2,
            ProcessThreads: 38,
            ThreadPoolThreads: 12,
            ThreadPoolQueue: 1,
            WorkerProcesses: 2,
            WorkerSlots: 3,
            WorkerRssBytes: 96L << 20,
            WorkerTempBytes: 4L << 20,
            Verification: verification,
            Phases: phases)
        {
            SqliteReadEstimatePerMinute = sqliteReadEstimate,
            ProcessDiskReadBytesPerMinute = processDiskReadAvailable ? 1536L << 20 : null,
            RawProcessDiskRead = processDiskReadAvailable ? new ProcessDiskReadDelta(ProcessDiskReadSource.LinuxReadBytes, 50L << 20) : null
        };

        PerformanceSeries series = new(
            capacity: 30,
            count: 3,
            cpuPct: Series(idle, [100f, 180f, 200f]),
            rssMiB: Series(idle, [400f, 410f, 420f]),
            managedHeapMiB: Series(idle, [160f, 170f, 180f]),
            diskReadMiBPerMin: Series(idle, [30f, 50f, 64f]),
            diskWriteMiBPerMin: Series(idle, [8f, 12f, 16f]),
            recheckMiBPerMin: Series(idle, [16f, 24f, 32f]),
            workerRssMiB: Series(idle, [80f, 88f, 96f]),
            activeDownloads: Series(idle, [2f, 3f, 4f]),
            processThreads: Series(idle, [34f, 36f, 38f]))
        {
            SpanSeconds = 4,
            Positions = [0, 0.5, 1],
            SegmentStarts = [true, false, false]
        };

        return new PerformanceMonitorSnapshot
        {
            HasBaseline = true,
            HasRates = true,
            Mode = PerformanceMonitorMode.Visible,
            SampleIntervalMs = 2000,
            HistoryCapacity = 30,
            LogicalCores = 10,
            CpuSingleCore = singleCore,
            SampleCount = 3,
            CompletedMinutesCount = 1,
            CanExport = canExport,
            RecordingStartedUtc = BaseUtc,
            Latest = latest,
            Series = series,
            PeakCpuPct = 200,
            PeakRssBytes = 460L << 20,
            PeakDiskReadBytesPerMinute = 64L << 20,
            PeakRecheckBytesPerMinute = 32L << 20,
            HasSustainedUnattributedDiskRead = processDiskReadAvailable,
            HasSustainedWindowMaterialLoad = materialLoad
        };
    }

    private static void Run(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        try { test(); }
        finally { Texts.SetLanguage("en"); }
    });

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class PageHostWindow : Window, IDisposable
    {
        internal PageHostWindow(Control page)
        {
            Width = 1280;
            Height = 900;
            Content = page;
            Show();
            Settle(this);
        }

        public void Dispose() => Close();
    }

    private sealed class StaticProbe(DateTimeOffset startUtc) : IPerformanceProbe
    {
        private TimeSpan _uptime = TimeSpan.FromSeconds(5);
        private long _cpuMs = 500;
        private long _diskRead = 4L << 20;

        internal void Advance(TimeSpan delta)
        {
            _uptime += delta;
            _cpuMs += 150;
            _diskRead += 1L << 20;
        }

        public PerformanceProbeReading Capture(PerformanceMonitorMode mode)
        {
            PerformanceMinuteReading minute = new(
                TimestampUtc: startUtc + _uptime,
                Uptime: _uptime,
                Work: new PerformanceWorkTotals(2, 4L << 20, 0, 0, 5, 2, 1L << 20, 512L << 10, 4, 4, 0, 0, 8L << 20, 10, 0, 0),
                Transfer: new TransferMeterTotals(8L << 20, 64L << 10, 2L << 20, _diskRead, 10, 0),
                Queue: new QueueOccupancyReading(2, 1, 0, 8L << 20, 4),
                Runtime: new GcAndProcessReading(120L << 20, 160L << 20, 90L << 20, 200L << 20, 4L << 20, 8L << 20, 10, 2, 1, 5, 0, 0, 300L << 20, _cpuMs, 28, 8, 0),
                Workers: new PluginWorkerResourceSample(1, 1, 48L << 20, 500, 1L << 20));
            return new PerformanceProbeReading(minute, 320L << 20, default);
        }
    }

    private sealed class FakeProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => true;
        public bool CanPickFolder => false;
        public Task<IStorageFile?> Result { get; init; } = Task.FromResult<IStorageFile?>(null);
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Result;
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

    private sealed class MemoryFile : IStorageFile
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
