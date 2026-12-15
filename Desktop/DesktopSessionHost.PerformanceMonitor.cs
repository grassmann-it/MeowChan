using System;
using MeowChan.Desktop.Performance;
using MeowChan.Diagnostics;
using MeowChan.Downloader;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// Connects <see cref="PerformanceMonitorHub"/> to this desktop session.
/// </summary>
internal sealed partial class DesktopSessionHost
{
    private PerformanceMonitorHub? _performanceMonitor;

    internal PerformanceMonitorHub PerformanceMonitor =>
        _performanceMonitor ?? throw new InvalidOperationException("The performance monitor is not initialized.");

    private void StartPerformanceMonitor()
    {
        _performanceMonitor = new PerformanceMonitorHub(
            new SessionPerformanceProbe(this),
            options: PerformanceMonitorOptions.FromConfig(Config));
        _performanceMonitor.StartSessionRecording();
    }

    private void ApplyPerformanceMonitorOptions() =>
        _performanceMonitor?.Configure(PerformanceMonitorOptions.FromConfig(Config));

    private void StopPerformanceMonitor()
    {
        PerformanceMonitorHub? monitor = _performanceMonitor;
        _performanceMonitor = null;
        monitor?.Dispose();
    }

    private sealed class SessionPerformanceProbe(DesktopSessionHost host) : IPerformanceProbe
    {
        private TimeSpan? _lastDetailedSample;
        private PluginWorkerResourceSample _workers;
        private VerificationDiagnosticsSnapshot _verification;
        private (long Rss, long PeakRss, int Threads) _processDetails;
        private long _observedPeakRssBytes;

        public PerformanceProbeReading Capture(PerformanceMonitorMode mode)
        {
            (DateTimeOffset now, TimeSpan uptime) = Program.PerformanceClock.Read();
            TimeSpan detailInterval = TimeSpan.FromSeconds(mode == PerformanceMonitorMode.Visible ? 10 : 30);
            bool refreshDetails = _lastDetailedSample is not { } last || uptime - last >= detailInterval;
            if (refreshDetails)
            {
                _workers = host.Plugins?.Runtime.SampleDetailedResources() ?? default;
                _lastDetailedSample = uptime;
            }
            if (refreshDetails || mode == PerformanceMonitorMode.Visible)
                _verification = host._downloadQueue.GetVerificationDiagnostics();

            (int active, int pending, int waiting) = host._downloadQueue.GetCapacitySnapshot();
            (_, long finishedDownloads) = host._downloadQueue.GetMemoryTrimProgress();
            long receivedBytes = host._downloadQueue.ReceivedMediaBytes;
            GcAndProcessReading runtime = PerformanceProcessProbe.SampleCurrent(
                ref _observedPeakRssBytes, out long peakRss, ref _processDetails, refreshDetails);
            var (physical, logical) = ProcessDiskReadProbe.CaptureWithLogical();
            PerformanceMinuteReading minute = new(
                TimestampUtc: now,
                Uptime: uptime,
                Work: PerformanceWorkCounters.Shared.Read(),
                Transfer: TransferMeterTotals.ReadShared(),
                Queue: new QueueOccupancyReading(active, pending, waiting, receivedBytes, finishedDownloads),
                Runtime: runtime,
                Workers: _workers,
                ProcessDiskRead: physical)
            {
                MediaReads = MediaReadAttribution.Capture(),
                ProcessLogicalRead = logical,
                Phase = Volatile.Read(ref host._performancePhase)
            };
            return new PerformanceProbeReading(minute, peakRss, _verification);
        }
    }
}
