using System;
using MeowChan.Desktop.Performance;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// Connects <see cref="PerformanceMonitorHub"/> to this desktop session. The hub stays dormant (zero timers, zero
/// counter activation, zero ring allocation) until Status › Performance is opened.
/// </summary>
internal sealed partial class DesktopSessionHost
{
    private PerformanceMonitorHub? _performanceMonitor;
    private long _performanceObservedPeakRssBytes;

    internal PerformanceMonitorHub PerformanceMonitor =>
        _performanceMonitor ?? throw new InvalidOperationException("The performance monitor is not initialized.");

    private void StartPerformanceMonitor()
    {
        _performanceMonitor = new PerformanceMonitorHub(
            new SessionPerformanceProbe(this),
            options: PerformanceMonitorOptions.FromConfig(Config));
    }

    private void ApplyPerformanceMonitorOptions() =>
        _performanceMonitor?.Configure(PerformanceMonitorOptions.FromConfig(Config));

    private void StopPerformanceMonitor()
    {
        PerformanceMonitorHub? monitor = _performanceMonitor;
        _performanceMonitor = null;
        monitor?.Dispose();
    }

    private PerformanceProbeReading CapturePerformanceProbeReading()
    {
        (DateTimeOffset now, TimeSpan uptime) = Program.PerformanceClock.Read();
        (int active, int pending, int waiting) = _downloadQueue.GetCapacitySnapshot();
        (_, long finishedDownloads) = _downloadQueue.GetMemoryTrimProgress();
        long receivedBytes = _downloadQueue.ReceivedMediaBytes;
        VerificationDiagnosticsSnapshot verification = _downloadQueue.GetVerificationDiagnostics();
        PluginWorkerResourceSample workers = Plugins?.Runtime.SampleDetailedResources() ?? default;
        GcAndProcessReading runtime = PerformanceProcessProbe.SampleCurrent(ref _performanceObservedPeakRssBytes, out long peakRss);
        var (physical, logical) = ProcessDiskReadProbe.CaptureWithLogical();
        PerformanceMinuteReading minute = new(
            TimestampUtc: now,
            Uptime: uptime,
            Work: PerformanceWorkCounters.Shared.Read(),
            Transfer: TransferMeterTotals.ReadShared(),
            Queue: new QueueOccupancyReading(active, pending, waiting, receivedBytes, finishedDownloads),
            Runtime: runtime,
            Workers: workers,
            ProcessDiskRead: physical)
        {
            MediaReads = MediaReadAttribution.Capture(),
            ProcessLogicalRead = logical,
            Phase = Volatile.Read(ref _performancePhase)
        };
        return new PerformanceProbeReading(minute, peakRss, verification);
    }

    private sealed class SessionPerformanceProbe(DesktopSessionHost host) : IPerformanceProbe
    {
        public PerformanceProbeReading Capture() => host.CapturePerformanceProbeReading();
    }
}
