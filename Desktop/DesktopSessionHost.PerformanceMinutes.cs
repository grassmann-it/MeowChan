using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Stats;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop;

/// <summary>
/// For measurement runs only (<c>MEOWCHAN_PERF_MINUTES=1</c>): one log line per minute with the background work that
/// explains start and idle disk reads, next to an external per-minute sampler of CPU, RSS and read bytes. Off by
/// default, so ordinary sessions write no extra log lines.
/// </summary>
internal sealed partial class DesktopSessionHost
{
    internal const string PerformanceMinutesVariable = "MEOWCHAN_PERF_MINUTES";
    private Task _performanceMinutesTask = Task.CompletedTask;

    private void StartPerformanceMinutes()
    {
        if (Environment.GetEnvironmentVariable(PerformanceMinutesVariable) != "1") return;
        _performanceMinutesTask = Task.Run(RunPerformanceMinutesAsync);
    }

    private async Task RunPerformanceMinutesAsync()
    {
        CancellationToken token = _startupCancellation.Token;
        try
        {
            DateTime processStart;
            using (Process process = Process.GetCurrentProcess()) processStart = process.StartTime.ToUniversalTime();
            using PeriodicTimer timer = new(TimeSpan.FromMinutes(1));
            BackgroundWorkTotals previous = BackgroundWorkCounters.Shared.Read();
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                BackgroundWorkTotals current = BackgroundWorkCounters.Shared.Read();
                _logger.Information("{PerformanceMinute}", FormatPerformanceMinute(DateTime.UtcNow - processStart, current.Since(previous), current));
                previous = current;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _logger.Warning(error, "The performance minute log stopped"); }
    }

    /// <summary>
    /// One tab-free, culture-independent line: uptime in seconds (as the external sampler), then the last minute and the
    /// session totals. Sizes in binary units. Capture content counts characters of the captured posts.
    /// </summary>
    internal static string FormatPerformanceMinute(TimeSpan uptime, BackgroundWorkTotals minute, BackgroundWorkTotals total)
    {
        CultureInfo invariant = CultureInfo.InvariantCulture;
        string Size(long bytes) => ByteUnits.Size(bytes, invariant);
        return string.Create(invariant,
            $"Performance minute uptime_s={(long)uptime.TotalSeconds}: rechecks {minute.RecheckFiles} files {Size(minute.RecheckBytes)}, "
            + $"legacy targets {minute.LegacyTargetFiles} files {Size(minute.LegacyTargetBytes)}, first checks {minute.FirstChecks}, "
            + $"captures {minute.Captures} content {Size(minute.CaptureBytes)}; session: rechecks {total.RecheckFiles} files "
            + $"{Size(total.RecheckBytes)}, legacy targets {total.LegacyTargetFiles} files {Size(total.LegacyTargetBytes)}, "
            + $"first checks {total.FirstChecks}, captures {total.Captures} content {Size(total.CaptureBytes)}");
    }
}
