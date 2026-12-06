using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;
using MeowChan.Downloader;

namespace MeowChan;

/// <summary>
/// Live performance monitoring view hosted under Status › Performance.
/// Owns no sampling timer or counter activation of its own: the shell manages the subscription on
/// <see cref="PerformanceMonitorHub"/> and feeds snapshots via <see cref="Apply"/> only while visible.
/// </summary>
public partial class PerformancePage : UserControl, IDisposable
{
    private const string Dash = "\u2014";
    private const double BytesPerMiB = 1048576.0;

    private readonly IDisposable _pageKeyContext;
    private readonly Thickness _pageMargin;
    private PerformanceMonitorHub? _hub;
    private Func<bool>? _canApplySnapshot;
    private PerformanceMonitorSnapshot? _last;
    private string? _cpuGraphName, _memoryGraphName, _diskGraphName, _recheckGraphName, _workersGraphName, _downloadsGraphName, _threadsGraphName;
    private Func<string>? _formatStatus;
    private bool _exporting;
    private bool _ended;
    private IDisposable? _statusHide;
    private CancellationTokenSource? _exportCancellation;
    private ConfirmPopover? _clearConfirmation;
    private bool _canClear;

    public PerformancePage()
    {
        _pageKeyContext = KeyContextHost.Install(this, _ => "performance");
        InitializeComponent();
        _pageMargin = PerformanceContent.Margin;
        PerformanceHelpButton.Source = () => new HelpContent(Texts.T("nav.performance"),
            [Texts.T("perf.footnote"), Texts.T("perf.windowMaterial.help")], []);
        ToolTip.SetShowOnDisabled(ExportTsvButton, true);
        BuildClearConfirmation();
        ApplyIcons();
        ApplyLanguage();
        ApplyEmptyValues();
        AttachedToVisualTree += (_, _) => Texts.Changed += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
    }

    internal Button ExportButton => ExportTsvButton;
    internal Button MenuButton => ClearHistoryButton;
    internal ConfirmPopover ClearConfirmation => _clearConfirmation!;
    internal bool ClearAvailable => !_ended && !_exporting && _canClear;
    internal MetricSparkline CpuSparkline => CpuGraph;
    internal MetricSparkline MemorySparkline => MemoryGraph;
    internal MetricSparkline DiskSparkline => DiskGraph;
    internal MetricSparkline RecheckSparkline => RecheckGraph;
    internal MetricSparkline WorkersSparkline => WorkersGraph;
    internal MetricSparkline DownloadsSparkline => DownloadsGraph;
    internal MetricSparkline ThreadsSparkline => ThreadsGraph;
    internal Border StatusOverlay => ExportStatusPanel;
    internal TextBlock StatusMessage => PerformanceStatus;

    /// <summary>Hosted in the Status page: hides the duplicate page title and keeps the horizontal page inset aligned.</summary>
    internal void SetHosted(bool hosted)
    {
        PerformanceHeader.IsVisible = !hosted;
        PerformanceContent.Margin = hosted ? new Thickness(_pageMargin.Left, 8, _pageMargin.Right, _pageMargin.Bottom) : _pageMargin;
    }

    /// <summary>Connects the session's <see cref="PerformanceMonitorHub"/> for TSV export and history clearing.</summary>
    internal void Attach(PerformanceMonitorHub hub, Func<bool>? canApplySnapshot = null)
    {
        _hub = hub;
        _canApplySnapshot = canApplySnapshot;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _ended) return;
        _ended = true;
        _pageKeyContext.Dispose();
        _statusHide?.Dispose();
        _statusHide = null;
        CancelAndDisposeExport();
        _clearConfirmation?.Hide();
        PopupToggle.Close(ClearHistoryButton);
        Texts.Changed -= OnLanguageChanged;
    }

    internal void Deactivate()
    {
        _clearConfirmation?.Hide();
        PopupToggle.Close(ClearHistoryButton);
        ExportStatusPanel.IsVisible = false;
        _formatStatus = null;
        _statusHide?.Dispose();
        _statusHide = null;
    }

    internal void FocusContent(NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (ExportTsvButton.IsEnabled && ExportTsvButton.IsEffectivelyVisible) ExportTsvButton.Focus(method);
        else if (ClearHistoryButton.IsEffectivelyVisible) ClearHistoryButton.Focus(method);
        else PerformanceHelpButton.Focus(method);
    }

    private void ApplyIcons()
    {
        SummaryIcon.Content ??= CommandBindings.NamedIcon("activity");
        CpuCardIcon.Content ??= CommandBindings.NamedIcon("activity");
        MemoryCardIcon.Content ??= CommandBindings.NamedIcon("layers");
        DiskCardIcon.Content ??= CommandBindings.NamedIcon("hard-drive");
        VerificationCardIcon.Content ??= CommandBindings.NamedIcon("folder-check");
        WorkersCardIcon.Content ??= CommandBindings.NamedIcon("tool");
        DownloadsCardIcon.Content ??= CommandBindings.NamedIcon("download");
        ThreadsCardIcon.Content ??= CommandBindings.NamedIcon("list");
        PhasesFooterIcon.Content ??= CommandBindings.NamedIcon("info");
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_ended) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e)); return; }
        ApplyLanguage();
        if (_last != null) Apply(_last);
        else ApplyEmptyValues();
    }

    private void ApplyLanguage()
    {
        PerformanceTitle.Text = Texts.T("nav.performance");
        PerformanceSubtitle.Text = Texts.T("perf.subtitle");
        RecordingTrayHintText.Text = Texts.T("perf.recording.trayNote");
        WindowMaterialLoadHint.Text = Texts.T("perf.windowMaterial.hint");
        ExportTsvButton.Content = Texts.T("perf.export");
        CommandBindings.EnsureIconBeforeText(ExportTsvButton, "save");
        ClearHistoryButton.Content = Texts.T("nav.performance") + "…";
        CommandBindings.EnsureIconBeforeText(ClearHistoryButton, "more-horizontal");
        PerformanceHelpButton.Refresh();
        ApplyClearConfirmationTexts();

        CpuCardTitle.Text = Texts.T("perf.cpu.title");
        CpuCaption.Text = Texts.T("perf.cpu.caption");
        MemoryCardTitle.Text = Texts.T("perf.memory.title");
        MemoryRssCaption.Text = Texts.T("perf.memory.rss");
        MemoryHeapCaption.Text = Texts.T("perf.memory.heap");
        DiskCardTitle.Text = Texts.T("perf.disk.title");
        DiskReadCaption.Text = Texts.T("perf.disk.read");
        DiskWriteCaption.Text = Texts.T("perf.disk.write");
        VerificationCardTitle.Text = Texts.T("perf.recheck.title");
        RecheckRateCaption.Text = Texts.T("perf.recheck.rate");
        RecheckPendingCaption.Text = Texts.T("perf.recheck.pending");
        RecheckRoundCaption.Text = Texts.T("perf.recheck.round");
        RecheckBudgetCaption.Text = Texts.T("perf.recheck.budget");
        WorkersCardTitle.Text = Texts.T("perf.workers.title");
        WorkersCountCaption.Text = Texts.T("perf.workers.count");
        WorkersRamCaption.Text = Texts.T("perf.workers.ram");
        DownloadsCardTitle.Text = Texts.T("perf.downloads.title");
        DownloadsActiveCaption.Text = Texts.T("perf.downloads.active");
        ThreadsCardTitle.Text = Texts.T("perf.threads.title");
        ThreadsProcessCaption.Text = Texts.T("perf.threads.process");

        foreach (TextBlock label in new[]
        {
            CpuCardTitle, MemoryCardTitle, DiskCardTitle, VerificationCardTitle,
            WorkersCardTitle, DownloadsCardTitle, ThreadsCardTitle,
            CpuCaption, MemoryRssCaption, MemoryHeapCaption, DiskReadCaption, DiskWriteCaption,
            RecheckRateCaption, RecheckPendingCaption, RecheckRoundCaption, RecheckBudgetCaption,
            WorkersCountCaption, WorkersRamCaption, DownloadsActiveCaption, ThreadsProcessCaption
        })
            ToolTip.SetTip(label, label.Text);

        string now = Texts.T("perf.now");
        foreach (TextBlock end in new[]
        {
            CpuAxisEnd, MemoryAxisEnd, DiskAxisEnd, RecheckAxisEnd,
            WorkersAxisEnd, DownloadsAxisEnd, ThreadsAxisEnd
        })
            end.Text = now;

        if (_formatStatus is { } formatStatus) PerformanceStatus.Text = formatStatus();
        RefreshActionTooltips();
    }

    private void ApplyEmptyValues()
    {
        RecordingSummaryText.Text = Texts.T("perf.recording.waiting");
        WindowMaterialLoadHint.IsVisible = false;
        CpuValue.Text = MemoryRssValue.Text = MemoryHeapValue.Text = Dash;
        DiskReadValue.Text = DiskWriteValue.Text = Dash;
        ApplyProcessDiskRead(default, false, false);
        RecheckRateValue.Text = RecheckPendingValue.Text = RecheckRoundValue.Text = RecheckBudgetValue.Text = Dash;
        WorkersCountValue.Text = WorkersRamValue.Text = DownloadsActiveValue.Text = ThreadsProcessValue.Text = Dash;
        CpuPeakDetail.Text = MemoryPeakRssDetail.Text = MemoryGcDetail.Text = DiskPeakDetail.Text = string.Empty;
        RecheckRateDetail.Text = RecheckPendingDetail.Text = RecheckRoundDetail.Text = RecheckBudgetDetail.Text = string.Empty;
        WorkersDetail.Text = DownloadsQueueDetail.Text = ThreadsPoolDetail.Text = string.Empty;
        RecheckRoundProgress.Value = 0;
        RecheckBudgetProgress.Value = 0;
        SetVerificationBadge(Texts.T("perf.recheck.state.idle"), BadgeTone.Neutral);
        PhasesSummaryText.Text = Texts.T("perf.phases.none");
        ApplyActionStates(canExport: false, canClear: false);
        string span = PerformanceUnits.HistorySpanAxis(Config.PerfHistorySamplesDefault, Config.PerfSampleIntervalMsDefault);
        ApplyAxisSpan(span);
    }

    private void ApplyActionStates(bool canExport, bool canClear)
    {
        _canClear = canClear;
        ExportTsvButton.IsEnabled = !_exporting && canExport;
        RefreshActionTooltips();
    }

    private void RefreshActionTooltips()
    {
        string? exportReason = !ExportTsvButton.IsEnabled && !_exporting ? Texts.T("perf.export.empty") : null;
        ToolTip.SetTip(ExportTsvButton, exportReason);
        AutomationProperties.SetHelpText(ExportTsvButton, exportReason);
    }

    /// <summary>Updates all live numbers, verification progress indicators, and sparklines from a hub snapshot.</summary>
    internal void Apply(PerformanceMonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_ended || _canApplySnapshot?.Invoke() == false) return;
        _last = snapshot;

        string span = PerformanceUnits.HistorySpanAxis(snapshot.HistoryCapacity, snapshot.SampleIntervalMs);
        ApplyAxisSpan(span);

        if (!snapshot.HasBaseline)
        {
            ApplyEmptyValues();
            ApplyActionStates(snapshot.CanExport, snapshot.SampleCount > 0 || snapshot.CompletedMinutesCount > 0);
            ApplyAxisSpan(span);
            return;
        }

        ApplyActionStates(snapshot.CanExport, snapshot.HasBaseline || snapshot.SampleCount > 0 || snapshot.CompletedMinutesCount > 0);

        PerformanceLiveSample latest = snapshot.Latest;
        RecordingSummaryText.Text = Texts.T(
            "perf.recording.active",
            snapshot.SampleIntervalMs.ToString("N0", Texts.Culture),
            snapshot.SampleCount.ToString("N0", Texts.Culture),
            snapshot.HistoryCapacity.ToString("N0", Texts.Culture),
            snapshot.CompletedMinutesCount.ToString("N0", Texts.Culture),
            PerformanceUnits.Duration(latest.UptimeSeconds));

        // 1. CPU
        WindowMaterialLoadHint.IsVisible = snapshot.HasSustainedWindowMaterialLoad;
        SetText(CpuValue, snapshot.HasRates ? PerformanceUnits.Percent(latest.CpuPct) : Dash);
        SetText(CpuPeakDetail, snapshot.HasRates ? Texts.T("perf.cpu.peak", PerformanceUnits.Percent(snapshot.PeakCpuPct)) : string.Empty);
        ApplySparkline(CpuGraph, CpuScaleText, CpuAxisTop, CpuAxisHalf, "perf.cpu.title",
            snapshot.Series.CpuPct, null, snapshot.Series.Capacity,
            v => PerformanceUnits.Percent(v), ref _cpuGraphName);

        // 2. Memory (RSS + Managed Heap)
        SetText(MemoryRssValue, PerformanceUnits.Size(latest.RssBytes));
        SetText(MemoryPeakRssDetail, Texts.T("perf.memory.peakRss", PerformanceUnits.Size(Math.Max(snapshot.PeakRssBytes, latest.PeakRssBytes))));
        SetText(MemoryHeapValue, PerformanceUnits.Size(latest.ManagedHeapBytes));
        SetText(MemoryGcDetail, Texts.T(
            "perf.memory.details",
            PerformanceUnits.Size(latest.ManagedLiveBytes),
            PerformanceUnits.Size(latest.ManagedCommittedBytes),
            PerformanceUnits.Size(latest.ManagedLohBytes),
            latest.GcGen0.ToString("N0", Texts.Culture),
            latest.GcGen1.ToString("N0", Texts.Culture),
            latest.GcGen2.ToString("N0", Texts.Culture)));
        ApplySparkline(MemoryGraph, MemoryScaleText, MemoryAxisTop, MemoryAxisHalf, "perf.memory.title",
            snapshot.Series.RssMiB, snapshot.Series.ManagedHeapMiB, snapshot.Series.Capacity,
            v => PerformanceUnits.SizeFromMiB(v), ref _memoryGraphName);

        // 3. Disk I/O per minute (Read solid + Write dashed)
        SetText(DiskReadValue, snapshot.HasRates ? PerformanceUnits.RatePerMinute(latest.DiskReadBytesPerMinute) : Dash);
        SetText(DiskWriteValue, snapshot.HasRates ? PerformanceUnits.RatePerMinute(latest.DiskWriteBytesPerMinute) : Dash);
        ApplyProcessDiskRead(latest, snapshot.HasRates, snapshot.HasSustainedUnattributedDiskRead);
        SetText(DiskPeakDetail, snapshot.HasRates ? Texts.T("perf.disk.peak", PerformanceUnits.RatePerMinute(snapshot.PeakDiskReadBytesPerMinute)) : string.Empty);
        ApplySparkline(DiskGraph, DiskScaleText, DiskAxisTop, DiskAxisHalf, "perf.disk.title",
            snapshot.Series.DiskReadMiBPerMin, snapshot.Series.DiskWriteMiBPerMin, snapshot.Series.Capacity,
            v => PerformanceUnits.RatePerMinuteFromMiB(v), ref _diskGraphName);

        // 4. Plugin Workers (Count + RAM)
        SetText(WorkersCountValue, PerformanceUnits.Count(latest.WorkerProcesses));
        SetText(WorkersRamValue, PerformanceUnits.Size(latest.WorkerRssBytes));
        SetText(WorkersDetail, Texts.T("perf.workers.details", latest.WorkerSlots.ToString("N0", Texts.Culture), PerformanceUnits.Size(latest.WorkerTempBytes)));
        ApplySparkline(WorkersGraph, WorkersScaleText, WorkersAxisTop, WorkersAxisHalf, "perf.workers.title",
            snapshot.Series.WorkerRssMiB, null, snapshot.Series.Capacity,
            v => PerformanceUnits.SizeFromMiB(v), ref _workersGraphName);

        // 5. Background Verification / Nachprüfung
        ApplyVerification(snapshot, latest);

        // 6. Active Downloads
        SetText(DownloadsActiveValue, PerformanceUnits.Count(latest.ActiveDownloads));
        SetText(DownloadsQueueDetail, Texts.T(
            "perf.downloads.details",
            latest.PendingDownloads.ToString("N0", Texts.Culture),
            latest.WaitingAdmissionDownloads.ToString("N0", Texts.Culture)));
        ApplySparkline(DownloadsGraph, DownloadsScaleText, DownloadsAxisTop, DownloadsAxisHalf, "perf.downloads.title",
            snapshot.Series.ActiveDownloads, null, snapshot.Series.Capacity,
            v => PerformanceUnits.Count(v), ref _downloadsGraphName);

        // 7. Threads
        SetText(ThreadsProcessValue, PerformanceUnits.Count(latest.ProcessThreads));
        SetText(ThreadsPoolDetail, Texts.T(
            "perf.threads.details",
            latest.ThreadPoolThreads.ToString("N0", Texts.Culture),
            latest.ThreadPoolQueue.ToString("N0", Texts.Culture)));
        ApplySparkline(ThreadsGraph, ThreadsScaleText, ThreadsAxisTop, ThreadsAxisHalf, "perf.threads.title",
            snapshot.Series.ProcessThreads, null, snapshot.Series.Capacity,
            v => PerformanceUnits.Count(v), ref _threadsGraphName);

        // 8. Diagnostics phases footer
        string phasesText = latest.Phases.TotalEvents > 0 && !string.Equals(latest.Phases.TopPhases, "none", StringComparison.Ordinal)
            ? Texts.T("perf.phases.summary", latest.Phases.TotalEvents.ToString("N0", Texts.Culture), latest.Phases.TopPhases)
            : Texts.T("perf.phases.none");
        SetText(PhasesSummaryText, phasesText);
    }

    private void ApplyProcessDiskRead(PerformanceLiveSample sample, bool hasRates, bool sustained)
    {
        string unavailable = hasRates ? Texts.T("perf.disk.unavailable") : Dash;
        SetText(ProcessDiskReadText, Texts.T("perf.disk.process",
            hasRates && sample.ProcessDiskReadBytesPerMinute is double read ? PerformanceUnits.RatePerMinute(read) : unavailable));
        SetText(UnattributedDiskReadText, Texts.T("perf.disk.unattributed",
            hasRates && sample.UnattributedDiskReadBytesPerMinute is double remainder ? PerformanceUnits.RatePerMinute(remainder) : unavailable));

        ProcessDiskReadSourceText.IsVisible = hasRates && sample.ProcessDiskReadBytesPerMinute.HasValue;
        if (ProcessDiskReadSourceText.IsVisible)
        {
            bool usesTransferCounter = sample.RawProcessDiskRead?.Source is ProcessDiskReadSource.LinuxRchar or ProcessDiskReadSource.WindowsReadTransferCount;
            SetText(ProcessDiskReadSourceText, Texts.T(usesTransferCounter ? "perf.disk.source.transfer" : "perf.disk.source.storage"));
        }

        UnattributedDiskReadDiagnostic.IsVisible = hasRates && sustained;
        if (UnattributedDiskReadDiagnostic.IsVisible) SetText(UnattributedDiskReadDiagnostic, Texts.T("perf.disk.diagnostic"));
    }

    private void ApplyVerification(PerformanceMonitorSnapshot snapshot, PerformanceLiveSample latest)
    {
        VerificationDiagnosticsSnapshot v = latest.Verification;

        if (v.Paused)
            SetVerificationBadge(Texts.T("perf.recheck.state.paused"), BadgeTone.Warning);
        else if (v.DeferredInTray)
            SetVerificationBadge(Texts.T("perf.recheck.state.deferredTray"), BadgeTone.Warning);
        else if (v.NextDelay.TotalSeconds >= 1.0)
            SetVerificationBadge(Texts.T("perf.recheck.state.delayed", PerformanceUnits.Duration((long)Math.Ceiling(v.NextDelay.TotalSeconds))), BadgeTone.Active);
        else if (v.PendingTotal > 0 || latest.RecheckBytesPerMinute > 0.0)
            SetVerificationBadge(Texts.T("perf.recheck.state.active"), BadgeTone.Success);
        else
            SetVerificationBadge(Texts.T("perf.recheck.state.idle"), BadgeTone.Neutral);

        SetText(RecheckRateValue, snapshot.HasRates ? PerformanceUnits.RatePerMinute(latest.RecheckBytesPerMinute) : Dash);
        SetText(RecheckRateDetail, Texts.T(
            "perf.recheck.rateDetail",
            v.CompletedSessionVerifications.ToString("N0", Texts.Culture),
            PerformanceUnits.Size(v.CompletedSessionBytes)));

        SetText(RecheckPendingValue, PerformanceUnits.Count(v.PendingTotal));
        SetText(RecheckPendingDetail, Texts.T(
            "perf.recheck.pendingDetail",
            v.PendingScheduledVerifications.ToString("N0", Texts.Culture),
            v.PendingProvisionalRenewals.ToString("N0", Texts.Culture),
            v.PendingLegacyTargets.ToString("N0", Texts.Culture),
            v.LeftToNextCheck.ToString("N0", Texts.Culture)));

        if (v.RoundTotal > 0)
        {
            double pct = Math.Clamp(v.RoundDone * 100.0 / v.RoundTotal, 0.0, 100.0);
            string roundValue = string.Format(
                Texts.Culture,
                "{0} / {1} ({2})",
                v.RoundDone.ToString("N0", Texts.Culture),
                v.RoundTotal.ToString("N0", Texts.Culture),
                PerformanceUnits.Percent(pct));
            SetText(RecheckRoundValue, roundValue);
            RecheckRoundProgress.Value = pct;
            AutomationProperties.SetName(RecheckRoundProgress, Texts.T("perf.recheck.round") + ": " + roundValue);
        }
        else
        {
            string idle = Texts.T("perf.recheck.roundIdle");
            SetText(RecheckRoundValue, idle);
            RecheckRoundProgress.Value = 0;
            AutomationProperties.SetName(RecheckRoundProgress, Texts.T("perf.recheck.round") + ": " + idle);
        }
        SetText(RecheckRoundDetail, Texts.T("perf.recheck.roundDetail", v.SessionVerifiedOriginals.ToString("N0", Texts.Culture)));

        if (v.ReadBudgetMiBPerMinute > 0)
        {
            double budgetBytes = v.ReadBudgetMiBPerMinute * BytesPerMiB;
            double pct = snapshot.HasRates ? Math.Clamp(latest.RecheckBytesPerMinute * 100.0 / budgetBytes, 0.0, 100.0) : 0.0;
            string budgetRate = PerformanceUnits.RatePerMinuteFromMiB(v.ReadBudgetMiBPerMinute);
            string pctText = PerformanceUnits.Percent(pct);
            SetText(RecheckBudgetValue, budgetRate);
            RecheckBudgetProgress.Value = pct;
            SetText(RecheckBudgetDetail, Texts.T("perf.recheck.budgetDetail", pctText, budgetRate, v.FilesPerMinuteLimit.ToString("N0", Texts.Culture)));
            AutomationProperties.SetName(RecheckBudgetProgress, Texts.T("perf.recheck.budget") + ": " + pctText);
        }
        else
        {
            string unlimited = Texts.T("perf.recheck.budgetUnlimited");
            SetText(RecheckBudgetValue, unlimited);
            RecheckBudgetProgress.Value = 0;
            SetText(RecheckBudgetDetail, Texts.T("perf.recheck.budgetDetailUnlimited", v.FilesPerMinuteLimit.ToString("N0", Texts.Culture)));
            AutomationProperties.SetName(RecheckBudgetProgress, Texts.T("perf.recheck.budget") + ": " + unlimited);
        }

        ApplySparkline(RecheckGraph, RecheckScaleText, RecheckAxisTop, RecheckAxisHalf, "perf.recheck.title",
            snapshot.Series.RecheckMiBPerMin, null, snapshot.Series.Capacity,
            val => PerformanceUnits.RatePerMinuteFromMiB(val), ref _recheckGraphName);
    }

    private enum BadgeTone { Neutral, Active, Success, Warning }

    private void SetVerificationBadge(string text, BadgeTone tone)
    {
        SetText(VerificationStateText, text);
        VerificationStateBadge.Classes.Set("workspace-status-active", tone == BadgeTone.Active);
        VerificationStateBadge.Classes.Set("workspace-status-success", tone == BadgeTone.Success);
        VerificationStateBadge.Classes.Set("workspace-status-warning", tone == BadgeTone.Warning);
    }

    private void ApplyAxisSpan(string span)
    {
        foreach (TextBlock start in new[]
        {
            CpuAxisStart, MemoryAxisStart, DiskAxisStart, RecheckAxisStart,
            WorkersAxisStart, DownloadsAxisStart, ThreadsAxisStart
        })
            SetText(start, span);
    }

    private static void ApplySparkline(
        MetricSparkline graph,
        TextBlock scaleText,
        TextBlock axisTop,
        TextBlock axisHalf,
        string metricKey,
        float[] primary,
        float[]? secondary,
        int capacity,
        Func<double, string> format,
        ref string? cachedName)
    {
        graph.SetSeries(primary, secondary, capacity);
        string top = format(graph.Peak);
        string half = format(graph.Peak / 2.0);
        SetText(scaleText, Texts.T("perf.scale", top));
        // Y-axis labels stay visible when idle so every chart keeps the same left gutter.
        axisTop.IsVisible = true;
        axisHalf.IsVisible = true;
        SetText(axisTop, top);
        SetText(axisHalf, half);
        string graphName = Texts.T("perf.graph.name", Texts.T(metricKey), top);
        if (string.Equals(graphName, cachedName, StringComparison.Ordinal)) return;
        cachedName = graphName;
        AutomationProperties.SetName(graph, graphName);
    }

    private static void SetText(TextBlock block, string value)
    {
        if (!string.Equals(block.Text, value, StringComparison.Ordinal)) block.Text = value;
    }

    private void OnContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        bool narrowSummary = width < 720;
        PerformanceSummaryGrid.ColumnDefinitions = ColumnDefinitions.Parse(narrowSummary ? "*" : "*,Auto");
        Grid.SetRow(PerformanceActions, narrowSummary ? 1 : 0);
        Grid.SetColumn(PerformanceActions, narrowSummary ? 0 : 1);
        PerformanceActions.HorizontalAlignment = narrowSummary
            ? Avalonia.Layout.HorizontalAlignment.Left
            : Avalonia.Layout.HorizontalAlignment.Right;

        bool stackCards = width < 900;
        ApplyCardPairLayout(TopCardsGrid, CpuCard, MemoryCard, stackCards);
        ApplyCardPairLayout(MiddleCardsGrid, DiskCard, WorkersCard, stackCards);
        ApplyCardPairLayout(BottomCardsGrid, DownloadsCard, ThreadsCard, stackCards);

        ApplyVerificationGridLayout(width);
    }

    private static void ApplyCardPairLayout(Grid grid, Control first, Control second, bool stacked)
    {
        grid.ColumnDefinitions = ColumnDefinitions.Parse(stacked ? "*" : "*,*");
        Grid.SetRow(first, 0);
        Grid.SetColumn(first, 0);
        Grid.SetRow(second, stacked ? 1 : 0);
        Grid.SetColumn(second, stacked ? 0 : 1);
    }

    private void ApplyVerificationGridLayout(double width)
    {
        if (width < 560)
        {
            VerificationMetricsGrid.ColumnDefinitions = ColumnDefinitions.Parse("*");
            SetCell(RecheckRateBlock, 0, 0);
            SetCell(RecheckPendingBlock, 1, 0);
            SetCell(RecheckRoundBlock, 2, 0);
            SetCell(RecheckBudgetBlock, 3, 0);
        }
        else if (width < 900)
        {
            VerificationMetricsGrid.ColumnDefinitions = ColumnDefinitions.Parse("*,*");
            SetCell(RecheckRateBlock, 0, 0);
            SetCell(RecheckPendingBlock, 0, 1);
            SetCell(RecheckRoundBlock, 1, 0);
            SetCell(RecheckBudgetBlock, 1, 1);
        }
        else
        {
            VerificationMetricsGrid.ColumnDefinitions = ColumnDefinitions.Parse("*,*,*,*");
            SetCell(RecheckRateBlock, 0, 0);
            SetCell(RecheckPendingBlock, 0, 1);
            SetCell(RecheckRoundBlock, 0, 2);
            SetCell(RecheckBudgetBlock, 0, 3);
        }

        static void SetCell(Control control, int row, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
        }
    }

    private void OnExportTsvClick(object? sender, RoutedEventArgs e) =>
        OpenActions.Start(() => ExportTsvAsync(), "perf.export");

    internal async Task<bool> ExportTsvAsync(IStorageProvider? storageProvider = null)
    {
        PerformanceMonitorHub? hub = _hub;
        if (_ended || hub == null || _exporting) return false;
        (string content, int rowCount) = hub.BuildExportTsv();
        if (rowCount == 0)
        {
            ShowTransientStatus(static () => Texts.T("perf.export.empty"));
            return false;
        }

        IStorageProvider? provider = storageProvider ?? TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider == null || !provider.CanSave)
        {
            ShowTransientStatus(static () => Texts.T("perf.export.failed", Texts.T("perf.export.unavailable")));
            return false;
        }

        _exporting = true;
        ApplyActionStates(canExport: false, canClear: false);
        CancelAndDisposeExport();
        _exportCancellation = new CancellationTokenSource();
        CancellationToken token = _exportCancellation.Token;
        try
        {
            bool saved = await PerformanceTsvExport.ExportAsync(content, provider, DateTime.Now, token);
            if (_ended) return false;
            if (saved)
                ShowTransientStatus(() => Texts.T("perf.export.done", rowCount.ToString("N0", Texts.Culture)));
            return saved;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            string detail = error.Message;
            ShowTransientStatus(() => Texts.T("perf.export.failed", detail));
            return false;
        }
        finally
        {
            _exporting = false;
            if (!_ended)
            {
                PerformanceMonitorSnapshot latest = hub.Snapshot();
                if (_canApplySnapshot?.Invoke() != false) Apply(latest);
                else
                {
                    ApplyActionStates(latest.CanExport, latest.HasBaseline || latest.SampleCount > 0 || latest.CompletedMinutesCount > 0);
                }
            }
        }
    }

    private void OnPerformanceMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || PopupToggle.ConsumeActivation(ClearHistoryButton)) return;
        ContextMenu menu = ContextMenuBuilder.Empty();
        if (!BuildPerformanceMenu(menu)) return;
        PopupToggle.Track(ClearHistoryButton, menu);
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        menu.Open(ClearHistoryButton);
    }

    private bool BuildPerformanceMenu(ContextMenu menu)
    {
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("nav.performance"));
        builder.Item("perf.clear", Texts.T("perf.clear") + "…", OpenClearConfirmation,
            available: CanClearHistory,
            reason: CanClearHistory ? null : Texts.T("perf.recording.waiting"),
            icon: "rotate-ccw");
        return builder.Populate(menu);
    }

    private void BuildClearConfirmation()
    {
        _clearConfirmation = new ConfirmPopover(
            Texts.T("perf.clear"),
            Texts.T("perf.clear") + "?",
            Texts.T("perf.clear"),
            Texts.T("action.cancel"),
            confirmId: "perf.clear.confirm",
            cancelId: "perf.clear.cancel");
        _clearConfirmation.Confirmed += OnClearHistoryConfirmed;
    }

    private void ApplyClearConfirmationTexts() =>
        _clearConfirmation?.SetTexts(
            Texts.T("perf.clear"),
            Texts.T("perf.clear") + "?",
            Texts.T("perf.clear"),
            Texts.T("action.cancel"));

    private bool CanClearHistory => ClearAvailable && _hub != null;

    internal void OpenClearConfirmation()
    {
        if (_ended || _clearConfirmation == null || !CanClearHistory) return;
        ApplyClearConfirmationTexts();
        _clearConfirmation.Show(ClearHistoryButton);
    }

    private void OnClearHistoryConfirmed()
    {
        _clearConfirmation?.Hide();
        ClearHistory();
    }

    internal void ClearHistory()
    {
        PerformanceMonitorHub? hub = _hub;
        if (_ended || hub == null || _exporting) return;
        hub.Clear();
        foreach (MetricSparkline graph in new[]
        {
            CpuGraph, MemoryGraph, DiskGraph, RecheckGraph, WorkersGraph, DownloadsGraph, ThreadsGraph
        })
            graph.Clear();
        ShowTransientStatus(static () => Texts.T("perf.clear.done"));
        if (_canApplySnapshot?.Invoke() != false) Apply(hub.Snapshot());
    }

    private void ShowTransientStatus(Func<string> format)
    {
        if (_ended) return;
        _formatStatus = format;
        PerformanceStatus.Text = format();
        ExportStatusPanel.IsVisible = true;
        _statusHide?.Dispose();
        _statusHide = DispatcherTimer.RunOnce(() =>
        {
            if (_ended) return;
            ExportStatusPanel.IsVisible = false;
            _formatStatus = null;
        }, TimeSpan.FromSeconds(5));
    }

    private void CancelAndDisposeExport()
    {
        CancellationTokenSource? cts = _exportCancellation;
        _exportCancellation = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        cts.Dispose();
    }
}
