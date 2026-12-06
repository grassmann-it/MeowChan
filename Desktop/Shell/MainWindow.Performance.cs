using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Performance;

namespace MeowChan;

public partial class MainWindow
{
    private PerformancePage? _performancePage;
    private PerformanceMonitorHub? _perfMonitor;
    private PerformanceMonitorSubscription? _perfClaim;
    private CoalescedUiUpdate? _perfUpdate;

    /// <summary>The mode claim this window currently holds on the session performance monitor.</summary>
    internal PerformanceMonitorMode PerformanceMonitorClaim => _perfClaim?.Mode ?? PerformanceMonitorMode.None;

    private void StartPerformanceSampling()
    {
        _perfMonitor = _session.PerformanceMonitor;
        _perfUpdate = new CoalescedUiUpdate(ApplyPerformanceSnapshot);
        // Zero-cost default: no timer, no counter activation and no ring allocation until Status › Performance opens.
        _perfClaim = _perfMonitor.Subscribe(PerformanceMonitorMode.None);
        UpdatePerformanceSamplingState();
    }

    private void StopPerformanceSampling()
    {
        if (_perfMonitor != null) _perfMonitor.ReadingUpdated -= OnPerformanceSampled;
        _perfClaim?.Dispose();
        _perfClaim = null;
        _perfUpdate?.Dispose();
        _perfUpdate = null;
        _perfMonitor = null;
    }

    private void EnsurePerformancePage()
    {
        if (_performancePage != null) return;
        _performancePage = new PerformancePage();
        _performancePage.Attach(_session.PerformanceMonitor, () => SpeedSamplingWanted && PerformanceSegmentShown);
        _statusPage?.AttachPerformance(_performancePage);
    }

    /// <summary>Opens the Performance segment of the Status page. False while the window cannot navigate.</summary>
    internal bool ShowPerformance()
    {
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        return ShowStatus(StatusSegment.Performance);
    }

    private void ShowPerformancePage(bool focusContent = true)
    {
        if (!SpeedSamplingWanted || _performancePage == null || _perfMonitor == null) return;
        _performancePage.Apply(_perfMonitor.Snapshot());
        if (focusContent)
            Dispatcher.UIThread.Post(() => { if (!_isClosing && PerformanceSegmentShown) _performancePage?.FocusContent(); }, DispatcherPriority.Input);
    }

    /// <summary>
    /// Updates the performance monitor mode: <see cref="PerformanceMonitorMode.None"/> whenever the Performance segment is not
    /// open (zero cost), <see cref="PerformanceMonitorMode.Hidden"/> when the window hides to the tray or minimizes while the
    /// Performance segment stays selected (keeps recording into the ring buffer with zero rendering), and
    /// <see cref="PerformanceMonitorMode.Visible"/> while shown.
    /// </summary>
    private void UpdatePerformanceSamplingState()
    {
        if (_perfClaim == null || _perfMonitor == null) return;
        PerformanceMonitorMode want = PerformanceMonitorHub.ResolveMode(
            closing: _isClosing,
            segmentSelected: PerformanceSegmentShown,
            windowShown: SpeedSamplingWanted,
            shellHidden: ShellHiddenNow);
        PerformanceMonitorMode previous = _perfClaim.Mode;
        if (previous == want) return;
        if (previous == PerformanceMonitorMode.None) _perfMonitor.ReadingUpdated += OnPerformanceSampled;
        if (want == PerformanceMonitorMode.None) _perfMonitor.ReadingUpdated -= OnPerformanceSampled;
        _perfClaim.Mode = want;
        RefreshPerformanceChrome();
        if (want == PerformanceMonitorMode.Visible)
        {
            RefreshWindowMaterialPerformance();
            _perfUpdate?.RequestImmediate();
        }
    }

    private void RefreshWindowMaterialPerformance() =>
        _perfMonitor?.SetWindowMaterialLevel(PerformanceMonitorClaim == PerformanceMonitorMode.Visible
            ? _windowMaterial?.WindowLevel ?? WindowTransparencyLevel.None
            : WindowTransparencyLevel.None);

    private void OnPerformanceSampled() => Volatile.Read(ref _perfUpdate)?.Request();

    private void ApplyPerformanceSnapshot()
    {
        if (_isClosing) return;
        RefreshPerformanceChrome();
        PerformanceMonitorHub? monitor = _perfMonitor;
        if (!SpeedSamplingWanted || !PerformanceSegmentShown || _performancePage == null || monitor == null) return;
        if (PerformanceMonitorClaim != PerformanceMonitorMode.Visible) return;
        _performancePage.Apply(monitor.Snapshot());
    }

    private string? PerformanceCpuStatus() =>
        PerformanceMonitorClaim != PerformanceMonitorMode.None && _perfMonitor?.CurrentCpu is { } cpu
            ? PerformanceCpu.Compact(cpu.OneCorePercent, Environment.ProcessorCount, cpu.SingleCore)
            : null;

    private void RefreshPerformanceChrome()
    {
        string? text = PerformanceMonitorClaim == PerformanceMonitorMode.Visible ? PerformanceCpuStatus() : null;
        bool visibilityChanged = FooterCpuUsage.IsVisible != (text != null);
        if (FooterCpuUsage.Text != text) FooterCpuUsage.Text = text;
        string? help = text == null ? null : text + "\n" + Texts.T("perf.cpu.explanation");
        if (!Equals(ToolTip.GetTip(FooterCpuUsage), help)) ToolTip.SetTip(FooterCpuUsage, help);
        if (visibilityChanged)
        {
            FooterCpuUsage.IsVisible = text != null;
            UpdateFooterStatusStrip();
        }
        _trayStats?.Refresh();
    }
}
