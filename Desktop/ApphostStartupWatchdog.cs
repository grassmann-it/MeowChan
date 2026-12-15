#if DEBUG
using System;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>Separate bounded waits for shell readiness, acceptance work and native shutdown.</summary>
internal sealed class ApphostStartupWatchdog : IDisposable
{
    private enum Phase { Startup, Active, Closing, Finished, Expired }

    private readonly object _sync = new();
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private readonly Action _onTimeout;
    private readonly TimeSpan _dwellBudget;
    private Phase _phase;
    private long _phaseStart;
    private TimeSpan _budget = TimeSpan.FromSeconds(40);

    internal ApphostStartupWatchdog(TimeSpan dwell, Action onTimeout, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _onTimeout = onTimeout;
        _dwellBudget = dwell + TimeSpan.FromSeconds(5);
        _phaseStart = _clock.GetTimestamp();
        _timer = _clock.CreateTimer(OnTimer, null, _budget, Timeout.InfiniteTimeSpan);
    }

    internal void StartDwell() => Advance(Phase.Startup, Phase.Active, _dwellBudget);

    // The full media sequence has its own cap. The playback runner still enforces a
    // 120-second process limit, and progress within the sequence never resets this phase.
    internal void StartPlayback() => Advance(Phase.Startup, Phase.Active, TimeSpan.FromSeconds(50));

    internal void StartClosing() => Advance(Phase.Active, Phase.Closing,
        TimeSpan.FromSeconds(Config.ShutdownTimeLimitSecondsDefault) + ShutdownExit.WatchdogGrace);

    internal bool StopBeforeDeadline()
    {
        lock (_sync)
        {
            if (!TryReadRemaining(_clock.GetTimestamp(), out _)) return false;
            _phase = Phase.Finished;
            return true;
        }
    }

    private void Advance(Phase previous, Phase next, TimeSpan budget)
    {
        lock (_sync)
        {
            long now = _clock.GetTimestamp();
            if (!TryReadRemaining(now, out _)) throw new TimeoutException("The apphost acceptance deadline elapsed.");
            if (_phase != previous) throw new InvalidOperationException("The apphost acceptance advanced out of sequence.");
            _phase = next;
            _phaseStart = now;
            _budget = budget;
            _timer.Change(_budget, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer(object? state)
    {
        lock (_sync)
        {
            // A callback queued before a phase change observes the current monotonic deadline.
            if (TryReadRemaining(_clock.GetTimestamp(), out TimeSpan remaining))
                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
        }
    }

    private bool TryReadRemaining(long now, out TimeSpan remaining)
    {
        remaining = default;
        if (_phase is Phase.Finished or Phase.Expired) return false;
        remaining = _budget - _clock.GetElapsedTime(_phaseStart, now);
        if (remaining > TimeSpan.Zero) return true;
        _phase = Phase.Expired;
        _onTimeout();
        return false;
    }

    public void Dispose()
    {
        lock (_sync) _phase = Phase.Finished;
        _timer.Dispose();
    }
}
#endif
