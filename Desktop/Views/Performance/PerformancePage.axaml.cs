using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;
using MeowChan.Desktop.Theming;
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
    private bool _hosted;
    private PerformanceMonitorHub? _hub;
    private Func<bool>? _canApplySnapshot;
    private PerformanceMonitorSnapshot? _last;
    private int _graphColumns;
    private bool _resizeChartsQueued;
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
        PerformanceHelpButton.Source = () => new HelpContent(Texts.T("nav.performance"),
            [Texts.T("perf.footnote"), Texts.T("perf.windowMaterial.help")], []);
        ToolTip.SetShowOnDisabled(ExportTsvButton, true);
        ToolTip.SetShowOnDisabled(ClearHistoryButton, true);
        BuildClearConfirmation();
        ApplyIcons();
        ApplyLanguage();
        ApplyEmptyValues();
        AttachedToVisualTree += (_, _) =>
        {
            Texts.Changed += OnLanguageChanged;
            if (_hosted) ApplyHostedMargin();
        };
        DetachedFromVisualTree += (_, _) => Texts.Changed -= OnLanguageChanged;
        ThemeRuntime.FollowApplied(this, () =>
        {
            if (!_ended && _hosted) ApplyHostedMargin();
        });
        CpuCard.SizeChanged += OnChartWidthChanged;
        CpuGraph.SizeChanged += OnChartWidthChanged;
        void OnChartWidthChanged(object? sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged || _resizeChartsQueued || _hub == null || !IsEffectivelyVisible
                || _canApplySnapshot?.Invoke() == false) return;
            _resizeChartsQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _resizeChartsQueued = false;
                if (_ended || _hub is not { } hub || _canApplySnapshot?.Invoke() == false
                    || !IsEffectivelyVisible || _graphColumns == AvailableGraphColumns) return;
                Apply(TakeSnapshot(hub));
            }, DispatcherPriority.Background);
        }
    }

    private int AvailableGraphColumns => Math.Clamp(
        (int)Math.Ceiling(((CpuGraph.IsEffectivelyVisible ? CpuGraph.Bounds.Width : CpuCard.Bounds.Width) - 4) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1)), 1, 8192);

    internal PerformanceMonitorSnapshot TakeSnapshot(PerformanceMonitorHub hub)
    {
        _graphColumns = AvailableGraphColumns;
        return hub.Snapshot(_graphColumns);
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
        _hosted = hosted;
        PerformanceHeader.IsVisible = !hosted;
        ApplyHostedMargin();
    }

    private void ApplyHostedMargin()
    {
        if (!_hosted)
        {
            PerformanceContent[!Layoutable.MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPage);
            return;
        }
        PerformanceContent[!Layoutable.MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetHostedPage);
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
        Texts.Changed -= OnLanguageChanged;
    }

    internal void Deactivate()
    {
        _clearConfirmation?.Hide();
        ExportStatusPanel.IsVisible = false;
        _formatStatus = null;
        _statusHide?.Dispose();
        _statusHide = null;
        ReleaseChartProjection();
    }

    internal void ReleaseChartProjection()
    {
        if (_last is not { } last || ReferenceEquals(last.Series, PerformanceSeries.Empty)) return;
        _last = null;
        ApplyGraphs(PerformanceSeries.Empty, last.CpuSingleCore, last.LogicalCores);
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
        ToolTip.SetTip(PerformanceTitle, Texts.T("perf.subtitle"));
        AutomationProperties.SetHelpText(PerformanceTitle, Texts.T("perf.subtitle"));
        ToolTip.SetTip(RecordingSummaryText, Texts.T("perf.recording.trayNote"));
        AutomationProperties.SetHelpText(RecordingSummaryText, Texts.T("perf.recording.trayNote"));
        WindowMaterialLoadHint.Text = Texts.T("perf.windowMaterial.hint");
        ExportTsvButton.Content = Texts.T("perf.export");
        CommandBindings.EnsureIconBeforeText(ExportTsvButton, "save");
        ClearHistoryButton.Content = Texts.T("perf.clear") + "…";
        CommandBindings.EnsureIconBeforeText(ClearHistoryButton, "rotate-ccw", opensMenu: true);
        PerformanceHelpButton.Refresh();
        ApplyClearConfirmationTexts();

        CpuCardTitle.Text = Texts.T("perf.cpu.title");
        CpuCaption.Text = Texts.T("perf.cpu.caption");
        MemoryCardTitle.Text = Texts.T("perf.memory.title");
        MemoryRssCaption.Text = Texts.T("perf.memory.rss");
        MemoryHeapCaption.Text = Texts.T("perf.memory.heap");
        DiskCardTitle.Text = Texts.T("perf.disk.title");
        DiskHistoryEmpty.Text = Texts.T("stats.history.idle");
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

        string cpuHelp = Texts.T("perf.cpu.explanation");
        ToolTip.SetTip(CpuValue, cpuHelp);
        ToolTip.SetTip(CpuCoreValue, cpuHelp);
        AutomationProperties.SetHelpText(CpuValue, cpuHelp);
        AutomationProperties.SetHelpText(CpuCoreValue, cpuHelp);
        AutomationProperties.SetHelpText(CpuGraph, cpuHelp);
        PerformanceExplanation.Header = Texts.T("perf.explanation.title");
        CpuExplanation.Text = cpuHelp;
        MemoryExplanation.Text = Texts.T("perf.explanation.memory");
        ActivityExplanation.Text = Texts.T("perf.explanation.activity");

        if (_formatStatus is { } formatStatus) PerformanceStatus.Text = formatStatus();
        RefreshActionTooltips();
    }

    private void ApplyEmptyValues()
    {
        RecordingSummaryText.Text = Texts.T("perf.recording.waiting");
        WindowMaterialLoadHint.IsVisible = false;
        CpuValue.Text = CpuCoreValue.Text = MemoryRssValue.Text = MemoryHeapValue.Text = Dash;
        DiskReadValue.Text = DiskWriteValue.Text = Dash;
        ApplyProcessDiskRead(default, false, false);
        RecheckRateValue.Text = RecheckPendingValue.Text = RecheckRoundValue.Text = RecheckBudgetValue.Text = Dash;
        WorkersCountValue.Text = WorkersRamValue.Text = DownloadsActiveValue.Text = ThreadsProcessValue.Text = Dash;
        CpuPeakDetail.Text = MemoryPeakRssDetail.Text = MemoryGcDetail.Text = DiskPeakDetail.Text = string.Empty;
        RecheckRateDetail.Text = RecheckPendingDetail.Text = RecheckRoundDetail.Text = RecheckBudgetDetail.Text = string.Empty;
        WorkersDetail.Text = DownloadsQueueDetail.Text = ThreadsPoolDetail.Text = string.Empty;
        RecheckRoundProgress.Value = 0;
        RecheckBudgetProgress.Value = 0;
        SetVerificationState(Texts.T("perf.recheck.state.idle"), VerificationTone.Neutral);
        PhasesSummaryText.Text = Texts.T("perf.phases.none");
        ApplyActionStates(canExport: false, canClear: false);
        ApplyGraphs(_last?.Series ?? PerformanceSeries.Empty, _last?.CpuSingleCore ?? false, _last?.LogicalCores ?? Environment.ProcessorCount);
    }

    private void ApplyActionStates(bool canExport, bool canClear)
    {
        _canClear = canClear;
        ExportTsvButton.IsEnabled = !_exporting && canExport;
        ClearHistoryButton.IsEnabled = CanClearHistory;
        RefreshActionTooltips();
    }

    private void RefreshActionTooltips()
    {
        string? exportReason = !ExportTsvButton.IsEnabled && !_exporting ? Texts.T("perf.export.empty") : null;
        ToolTip.SetTip(ExportTsvButton, exportReason);
        AutomationProperties.SetHelpText(ExportTsvButton, exportReason);
        string? clearReason = CanClearHistory ? null : Texts.T("perf.recording.waiting");
        ToolTip.SetTip(ClearHistoryButton, clearReason);
        AutomationProperties.SetHelpText(ClearHistoryButton, clearReason);
    }

    /// <summary>Updates all live numbers, verification progress indicators, and sparklines from a hub snapshot.</summary>
    internal void Apply(PerformanceMonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_ended || _canApplySnapshot?.Invoke() == false) return;
        _last = snapshot;

        if (!snapshot.HasBaseline)
        {
            ApplyEmptyValues();
            ApplyActionStates(snapshot.CanExport, snapshot.SampleCount > 0 || snapshot.CompletedMinutesCount > 0);
            return;
        }

        ApplyGraphs(snapshot.Series, snapshot.CpuSingleCore, snapshot.LogicalCores);
        ApplyActionStates(snapshot.CanExport, snapshot.HasBaseline || snapshot.SampleCount > 0 || snapshot.CompletedMinutesCount > 0);

        PerformanceLiveSample latest = snapshot.Latest;
        string recording = !snapshot.HasRates ? Texts.T("perf.recording.firstInterval") : Texts.T(
            "perf.recording.active",
            snapshot.SampleIntervalMs.ToString("N0", Texts.Culture),
            snapshot.SampleCount.ToString("N0", Texts.Culture),
            snapshot.HistoryCapacity.ToString("N0", Texts.Culture),
            snapshot.CompletedMinutesCount.ToString("N0", Texts.Culture),
            PerformanceUnits.Duration(latest.UptimeSeconds));
        if (snapshot.HasRates && snapshot.RecordInBackground)
            recording += " · " + Texts.T("perf.recording.backgroundInterval",
                (snapshot.BackgroundIntervalMs / 1000).ToString("N0", Texts.Culture));
        SetText(RecordingSummaryText, snapshot.Series.Gaps.Length == 0
            ? recording : recording + " · " + Texts.T("perf.recording.gapLegend"));

        WindowMaterialLoadHint.IsVisible = snapshot.HasSustainedWindowMaterialLoad;
        SetText(CpuValue, snapshot.HasRates ? PerformanceCpu.Value(latest.CpuPct, snapshot.LogicalCores, snapshot.CpuSingleCore) : Dash);
        SetText(CpuCoreValue, snapshot.HasRates
            ? Texts.T("perf.cpu.cores", PerformanceCpu.CoreEquivalents(latest.CpuPct).ToString("0.##", Texts.Culture))
            : Dash);
        SetText(CpuPeakDetail, snapshot.HasRates
            ? Texts.T("perf.cpu.peak", PerformanceUnits.Percent(PerformanceCpu.Percent(snapshot.PeakCpuPct, snapshot.LogicalCores, snapshot.CpuSingleCore)))
            : string.Empty);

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

        SetText(DiskReadValue, snapshot.HasRates ? PerformanceUnits.RatePerMinute(latest.DiskReadBytesPerMinute) : Dash);
        SetText(DiskWriteValue, snapshot.HasRates ? PerformanceUnits.RatePerMinute(latest.DiskWriteBytesPerMinute) : Dash);
        ApplyProcessDiskRead(latest, snapshot.HasRates, snapshot.HasSustainedUnattributedDiskRead);
        SetText(DiskPeakDetail, snapshot.HasRates ? Texts.T("perf.disk.peak", PerformanceUnits.RatePerMinute(snapshot.PeakDiskReadBytesPerMinute)) : string.Empty);

        SetText(WorkersCountValue, PerformanceUnits.Count(latest.WorkerProcesses));
        SetText(WorkersRamValue, PerformanceUnits.Size(latest.WorkerRssBytes));
        SetText(WorkersDetail, Texts.T("perf.workers.details", latest.WorkerSlots.ToString("N0", Texts.Culture), PerformanceUnits.Size(latest.WorkerTempBytes)));

        ApplyVerification(snapshot, latest);

        SetText(DownloadsActiveValue, PerformanceUnits.Count(latest.ActiveDownloads));
        SetText(DownloadsQueueDetail, Texts.T(
            "perf.downloads.details",
            latest.PendingDownloads.ToString("N0", Texts.Culture),
            latest.WaitingAdmissionDownloads.ToString("N0", Texts.Culture)));

        SetText(ThreadsProcessValue, PerformanceUnits.Count(latest.ProcessThreads));
        SetText(ThreadsPoolDetail, Texts.T(
            "perf.threads.details",
            latest.ThreadPoolThreads.ToString("N0", Texts.Culture),
            latest.ThreadPoolQueue.ToString("N0", Texts.Culture)));

        string phasesText = latest.Phases.TotalEvents > 0
            ? Texts.T("perf.phases.summary", latest.Phases.TotalEvents.ToString("N0", Texts.Culture))
            : Texts.T("perf.phases.none");
        SetText(PhasesSummaryText, phasesText);
    }

    private void ApplyProcessDiskRead(PerformanceLiveSample sample, bool hasRates, bool sustained)
    {
        string unavailable = hasRates ? Texts.T("perf.disk.unavailable") : Dash;
        SetText(ProcessDiskReadText, Texts.T("perf.disk.process",
            hasRates && sample.ProcessDiskReadBytesPerMinute is double read ? PerformanceUnits.RatePerMinute(read) : unavailable));
        SqliteReadRates sqlite = sample.SqliteReadEstimatePerMinute;
        SqliteReadEstimateText.IsVisible = hasRates;
        if (hasRates)
            SetText(SqliteReadEstimateText, Texts.T("perf.disk.sqliteEstimate",
                PerformanceUnits.RatePerMinute(sqlite.ArchiveIndex), PerformanceUnits.RatePerMinute(sqlite.Journal),
                PerformanceUnits.RatePerMinute(sqlite.Catalog)));
        SetText(UnattributedDiskReadText, Texts.T(hasRates && sqlite.Total > 0
            ? "perf.disk.unattributedEstimate" : "perf.disk.unattributed",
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
            SetVerificationState(Texts.T("perf.recheck.state.paused"), VerificationTone.Warning);
        else if (v.DeferredInTray)
            SetVerificationState(Texts.T("perf.recheck.state.deferredTray"), VerificationTone.Warning);
        else if (v.NextDelay.TotalSeconds >= 1.0)
            SetVerificationState(Texts.T("perf.recheck.state.delayed", PerformanceUnits.Duration((long)Math.Ceiling(v.NextDelay.TotalSeconds))), VerificationTone.Active);
        else if (v.PendingTotal > 0 || latest.RecheckBytesPerMinute > 0.0)
            SetVerificationState(Texts.T("perf.recheck.state.active"), VerificationTone.Success);
        else
            SetVerificationState(Texts.T("perf.recheck.state.idle"), VerificationTone.Neutral);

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

    }

    private enum VerificationTone { Neutral, Active, Success, Warning }

    private void SetVerificationState(string text, VerificationTone tone)
    {
        SetText(VerificationStateText, text);
        VerificationStateDot.Classes.Set("verification-delayed", tone == VerificationTone.Active);
        VerificationStateDot.Classes.Set("verification-idle", tone == VerificationTone.Neutral);
        VerificationStateDot.Classes.Set("verification-paused", tone == VerificationTone.Warning);
    }

    private void ApplyGraphs(PerformanceSeries series, bool singleCore, int logicalCores)
    {
        string start = series.SpanSeconds > 0 ? PerformanceUnits.HistorySpanAxis(series.SpanSeconds) : string.Empty;
        string end = series.SpanSeconds > 0 ? Texts.T("perf.now") : string.Empty;
        bool inactive = Array.Exists(series.Gaps, gap => gap.Reason == PerformanceGapReason.Inactive);
        bool delayed = Array.Exists(series.Gaps, gap => gap.Reason == PerformanceGapReason.Delayed);
        string? gapHelp = inactive ? Texts.T("perf.recording.gapInactive") : null;
        if (delayed)
        {
            string delayedHelp = Texts.T("perf.recording.gapDelayed");
            gapHelp = gapHelp == null ? delayedHelp : gapHelp + "\n" + delayedHelp;
        }

        ApplyGraph(CpuGraph, CpuAxisTop, CpuAxisHalf, CpuAxisZero, CpuAxisStart, CpuAxisEnd,
            "perf.cpu.title", series.CpuPct, null,
            v => PerformanceUnits.Percent(v), PerformanceCpu.Percent(1, logicalCores, singleCore));
        ApplyGraph(MemoryGraph, MemoryAxisTop, MemoryAxisHalf, MemoryAxisZero, MemoryAxisStart, MemoryAxisEnd,
            "perf.memory.title", series.RssMiB, series.ManagedHeapMiB, binaryUnits: true);
        ApplyGraph(DiskGraph, DiskAxisTop, DiskAxisHalf, DiskAxisZero, DiskAxisStart, DiskAxisEnd,
            "perf.disk.title", series.DiskReadMiBPerMin, series.DiskWriteMiBPerMin, binaryUnits: true, perMinute: true);
        DiskHistoryEmpty.IsVisible = !DiskGraph.HasActivity;
        ApplyGraph(WorkersGraph, WorkersAxisTop, WorkersAxisHalf, WorkersAxisZero, WorkersAxisStart, WorkersAxisEnd,
            "perf.workers.ram", series.WorkerRssMiB, null, binaryUnits: true);
        ApplyGraph(RecheckGraph, RecheckAxisTop, RecheckAxisHalf, RecheckAxisZero, RecheckAxisStart, RecheckAxisEnd,
            "perf.recheck.rate", series.RecheckMiBPerMin, null, binaryUnits: true, perMinute: true);
        ApplyGraph(DownloadsGraph, DownloadsAxisTop, DownloadsAxisHalf, DownloadsAxisZero, DownloadsAxisStart, DownloadsAxisEnd,
            "perf.downloads.title", series.ActiveDownloads, null, v => PerformanceUnits.Count(v));
        ApplyGraph(ThreadsGraph, ThreadsAxisTop, ThreadsAxisHalf, ThreadsAxisZero, ThreadsAxisStart, ThreadsAxisEnd,
            "perf.threads.process", series.ProcessThreads, null, v => PerformanceUnits.Count(v));

        void ApplyGraph(MetricSparkline graph, TextBlock top, TextBlock middle, TextBlock zero,
            TextBlock left, TextBlock right, string titleKey, float[] primary, float[]? secondary,
            Func<double, string>? format = null, double multiplier = 1, bool binaryUnits = false, bool perMinute = false)
        {
            graph.SetSeries(primary, secondary, series, multiplier, binaryUnits);
            // Collapse the axes with their plot while keeping the mounted series up to date.
            if (graph.Parent is Grid plot) plot.IsVisible = graph.HasActivity;
            format ??= value => PerformanceUnits.SizeAxis(value, graph.Peak, perMinute);
            string topValue = format(graph.Peak);
            SetText(top, topValue);
            SetText(middle, format(graph.Peak / 2));
            SetText(zero, format(0));
            SetText(left, start);
            SetText(right, end);
            string title = Texts.T("perf.graph.name", Texts.T(titleKey), topValue);
            if (AutomationProperties.GetName(graph) != title) AutomationProperties.SetName(graph, title);
            if (!Equals(ToolTip.GetTip(graph), gapHelp)) ToolTip.SetTip(graph, gapHelp);
            if (AutomationProperties.GetHelpText(graph) != gapHelp) AutomationProperties.SetHelpText(graph, gapHelp);
        }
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
        if (PerformanceSummaryGrid.RowDefinitions.Count != (narrowSummary ? 2 : 1))
            PerformanceSummaryGrid.RowDefinitions = new RowDefinitions(narrowSummary ? "Auto,Auto" : "Auto");
        Grid.SetRow(PerformanceActions, narrowSummary ? 1 : 0);
        Grid.SetColumn(PerformanceActions, narrowSummary ? 0 : 1);
        PerformanceActions.HorizontalAlignment = narrowSummary
            ? Avalonia.Layout.HorizontalAlignment.Left
            : Avalonia.Layout.HorizontalAlignment.Right;

        bool stackCards = width < 900;
        ApplyCardPairLayout(TopCardsGrid, CpuCard, MemoryCard, stackCards);
        ApplyCardPairLayout(MiddleCardsGrid, DiskCard, WorkersCard, stackCards);
        // The process I/O notes span the pair, or follow Disk directly in the stacked layout.
        if (stackCards) Grid.SetRow(WorkersCard, 2);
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
                PerformanceMonitorSnapshot latest = TakeSnapshot(hub);
                if (_canApplySnapshot?.Invoke() != false) Apply(latest);
                else
                {
                    ApplyActionStates(latest.CanExport, latest.HasBaseline || latest.SampleCount > 0 || latest.CompletedMinutesCount > 0);
                }
            }
        }
    }

    private void OnClearHistoryClick(object? sender, RoutedEventArgs e) => OpenClearConfirmation();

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
        ShowTransientStatus(static () => Texts.T("perf.clear.done"));
        if (_canApplySnapshot?.Invoke() != false) Apply(TakeSnapshot(hub));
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
