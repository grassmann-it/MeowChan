using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Serilog;

namespace MeowChan.Desktop;

// One real interactive startup phase reported to the startup progress dialog.
// Progress is determinate ([0, 1]) only when genuinely known; null stays indeterminate.
internal readonly record struct StartupProgressPhase(string Key, double? Progress);

// One interactive startup attempt. The shell can be displayed before the profile's writers are ready.
internal sealed class DesktopStartup
{
    private readonly TaskCompletionSource<bool> _handoff = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _phaseGate = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly ILogger _log = Log.Logger;
    private StartupProgressPhase? _currentPhase;

    internal Task<bool> Handoff => _handoff.Task;

    internal event Action<StartupProgressPhase>? PhaseChanged;

    internal StartupProgressPhase? CurrentPhase
    {
        get { lock (_phaseGate) return _currentPhase; }
    }

    internal void ReportPhase(string localizationKey, double? progress = null)
    {
        if (string.IsNullOrWhiteSpace(localizationKey)) return;
        StartupProgressPhase phase = new(localizationKey, StartupSplashPresentation.NormalizeProgress(progress));
        lock (_phaseGate) _currentPhase = phase;
        PhaseChanged?.Invoke(phase);
    }

    internal void ReleaseHandoff(bool shown) => _handoff.TrySetResult(shown);

    internal Phase Measure(string phase) => new(this, phase, Stopwatch.GetTimestamp());

    internal void Mark(string phase) => Record(phase, 0);

    internal void Mark(string phase, double durationMs) => Record(phase, durationMs);

    private void Record(string phase, double durationMs)
    {
        var (utc, uptime) = Program.PerformanceClock.Read();
        _log.Information("Startup {StartupId} {Phase} at {StartupAtUtc:O} (+{StartupElapsedMs:F1} ms), duration {StartupDurationMs:F1} ms",
            _id, phase, utc, uptime.TotalMilliseconds, durationMs);
    }

    internal readonly struct Phase(DesktopStartup startup, string phase, long started) : IDisposable
    {
        public void Dispose() => startup?.Record(phase, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    internal async Task ObserveFirstFrameAsync(Window window)
    {
        if (!window.IsVisible || window.WindowState == WindowState.Minimized)
        {
            Mark("shell-frame-skipped-hidden");
            return;
        }
        if (ElementComposition.GetElementVisual(window)?.Compositor is not { } compositor)
        {
            Mark("shell-frame-unavailable");
            return;
        }

        // Observe the batch queued by Show. A compositor may never acknowledge it (for example if
        // the window was immediately hidden), so the observation must never own session readiness.
        try
        {
            var batch = compositor.RequestCompositionBatchCommitAsync();
            bool visibleGeometry = false;
            compositor.RequestCompositionUpdate(() => visibleGeometry = window.IsVisible
                && window.WindowState != WindowState.Minimized && window.Bounds.Width > 0 && window.Bounds.Height > 0);
            await batch.Rendered.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            Mark(visibleGeometry ? "shell-first-frame" : "shell-frame-without-visible-geometry");
        }
        catch (TimeoutException) { Mark("shell-frame-timeout"); }
        catch (OperationCanceledException) { Mark("shell-frame-canceled"); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Mark("shell-frame-unavailable");
            _log.Warning(error, "Startup {StartupId} could not observe the shell's first composition batch.", _id);
        }
    }
}
