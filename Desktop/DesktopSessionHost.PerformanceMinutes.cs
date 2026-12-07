using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Performance;
using MeowChan.Diagnostics;
using MeowChan.PluginHost.Runtime;
using MeowChan.Storage;

namespace MeowChan.Desktop;

/// <summary>
/// Opt-in per-minute unified performance reporter (<c>MEOWCHAN_PERF_MINUTES=1</c> / <c>MEOWCHAN_PERF_MINUTES_FILE</c>).
/// Combines background rechecks, legacy targets, first checks, archive captures, downloads, TransferMeter I/O,
/// managed GC/heap, host process metrics, plugin workers and <see cref="PerformanceDiagnostics"/> phases into one
/// machine-parseable minute format. Off by default: normal sessions start no timer, activate no counters and allocate nothing.
/// </summary>
internal sealed partial class DesktopSessionHost
{
    internal const string PerformanceMinutesVariable = PerformanceMinuteOptions.EnabledVariable;
    private Task _performanceMinutesTask = Task.CompletedTask;
    private string _performancePhase = "startup";

    internal void SetPerformancePhase(string phase) => Volatile.Write(ref _performancePhase, phase);

    private void StartPerformanceMinutes()
    {
        if (PerformanceMinuteOptions.FromEnvironment() is not { } options) return;
        _performanceMinutesTask = RunPerformanceMinutesAsync(options);
    }

    private async Task RunPerformanceMinutesAsync(PerformanceMinuteOptions options)
    {
        // Activate shared workload counters and bounded phase aggregation synchronously before the first await
        // so startup work is captured from the beginning of the session.
        using IDisposable counterActivation = PerformanceWorkCounters.ActivateShared();
        using PerformanceDiagnostics.PhaseObserver? phaseObserver = PerformanceDiagnostics.TryBeginPhaseObservation();
        using PeriodicTimer timer = new(options.Interval);

        CancellationToken token = _startupCancellation.Token;
        PerformanceMinuteReading initial = CapturePerformanceMinuteReading();
        PerformanceMinuteReading previous = initial;
        bool tsvEnabled = options.TsvPath != null;

        void EmitMinute(PerformanceMinuteReading current, bool isFinal)
        {
            PerformancePhaseSnapshot phaseDelta = phaseObserver?.TakeDelta()
                ?? new PerformancePhaseSnapshot(Stopwatch.Frequency, 0, 0, Array.Empty<PerformancePhaseTotal>());
            PerformanceMinuteDelta delta = PerformanceMinuteDelta.Between(previous, current, phaseDelta, isFinal);
            _logger.Information("{PerformanceMinute}", PerformanceMinuteFormatter.FormatMinuteLine(in delta));
            _logger.Information("{PerformancePreview}",
                PreviewMemorySnapshot.Capture().FormatLogLine(delta.UptimeSeconds, Plugins?.BooruCachedPreviewBytes ?? 0));
            if (tsvEnabled && options.TsvPath is { } tsvPath
                && !PerformanceMinuteFileWriter.TryAppendTsvRow(tsvPath, PerformanceMinuteFormatter.FormatTsvRow(in delta), out Exception? writeError))
            {
                tsvEnabled = false;
                _logger.Warning(writeError, "Performance minute TSV output stopped for {Path}.", tsvPath);
            }
        }

        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                PerformanceMinuteReading current = CapturePerformanceMinuteReading();
                EmitMinute(current, isFinal: false);
                previous = current;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try
            {
                PerformanceMinuteReading finalReading = CapturePerformanceMinuteReading();
                if ((finalReading.Uptime - previous.Uptime).TotalSeconds >= 1.0)
                    EmitMinute(finalReading, isFinal: true);
                PerformancePhaseSnapshot phaseTotals = phaseObserver?.SnapshotTotals()
                    ?? new PerformancePhaseSnapshot(Stopwatch.Frequency, 0, 0, Array.Empty<PerformancePhaseTotal>());
                _logger.Information("{PerformanceSession}", PerformanceMinuteFormatter.FormatSessionLine(initial, finalReading, phaseTotals));
            }
            catch (Exception error)
            {
                _logger.Warning(error, "The final performance minute summary could not be written.");
            }
        }
        catch (Exception error)
        {
            _logger.Warning(error, "The performance minute log stopped.");
        }
    }

    private PerformanceMinuteReading CapturePerformanceMinuteReading()
    {
        (DateTimeOffset now, TimeSpan uptime) = Program.PerformanceClock.Read();
        (int active, int pending, int waiting) = _downloadQueue.GetCapacitySnapshot();
        (_, long finishedDownloads) = _downloadQueue.GetMemoryTrimProgress();
        long receivedBytes = _downloadQueue.ReceivedMediaBytes;
        PluginWorkerResourceSample workers = Plugins?.Runtime.SampleDetailedResources() ?? default;
        var (physical, logical) = ProcessDiskReadProbe.CaptureWithLogical();
        return new PerformanceMinuteReading(
            TimestampUtc: now,
            Uptime: uptime,
            Work: PerformanceWorkCounters.Shared.Read(),
            Transfer: TransferMeterTotals.ReadShared(),
            Queue: new QueueOccupancyReading(active, pending, waiting, receivedBytes, finishedDownloads),
            Runtime: GcAndProcessReading.SampleCurrent(),
            Workers: workers,
            ProcessDiskRead: physical)
        {
            MediaReads = MediaReadAttribution.Capture(),
            ProcessLogicalRead = logical,
            Phase = Volatile.Read(ref _performancePhase)
        };
    }
}
