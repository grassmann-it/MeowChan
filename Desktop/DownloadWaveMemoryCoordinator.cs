using System;
using System.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// Coordinates idle memory cleanup and debounced post-wave compaction after download bursts drain.
/// While downloads run, no blocking GC is triggered and any pending quiet wait is cancelled immediately.
/// Once a wave drains past the configured MiB or job-count threshold, transient caches and wave-sized
/// queue tables are released right away, and after the configured quiet delay (when visible) a single
/// compacting collection + native heap trim returns the memory to the operating system.
/// </summary>
internal sealed class DownloadWaveMemoryCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly Func<bool> _isTransferIdle;
    private readonly Func<long> _readReceivedBytes;
    private readonly Func<(int Active, long Finished)> _readProgress;
    private readonly Action _releaseIdleMemory;
    private readonly Action _requestVisibleTrim;
    private readonly Action _rearmHiddenTrim;

    private long _thresholdBytes = Config.DownloadWaveTrimThresholdMiBDefault * 1024L * 1024;
    private TimeSpan _delay = TimeSpan.FromSeconds(Config.DownloadWaveTrimDelaySecondsDefault);
    private int _afterJobs = Config.DownloadTrimAfterJobsDefault;
    private bool _visible = true;
    private bool _burstActive;
    private bool _disposed;
    private long _lastTrimReceivedBytes;
    private long _lastTrimFinishedJobs;
    private ITimer? _quietTimer;
    private long _timerGeneration;
    private long _armedFinishedJobs;
    private long _armedReceivedBytes;

    internal DownloadWaveMemoryCoordinator(
        TimeProvider clock,
        Func<bool> isTransferIdle,
        Func<long> readReceivedBytes,
        Func<(int Active, long Finished)> readProgress,
        Action releaseIdleMemory,
        Action? requestVisibleTrim = null,
        Action? rearmHiddenTrim = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _isTransferIdle = isTransferIdle ?? throw new ArgumentNullException(nameof(isTransferIdle));
        _readReceivedBytes = readReceivedBytes ?? throw new ArgumentNullException(nameof(readReceivedBytes));
        _readProgress = readProgress ?? throw new ArgumentNullException(nameof(readProgress));
        _releaseIdleMemory = releaseIdleMemory ?? throw new ArgumentNullException(nameof(releaseIdleMemory));
        _requestVisibleTrim = requestVisibleTrim ?? HiddenMemoryTrim.RequestPostBurstTrim;
        _rearmHiddenTrim = rearmHiddenTrim ?? PixelBufferRelease.Shared.RearmHiddenMemoryReturn;
    }

    internal bool HasPendingQuietTrim { get { lock (_gate) return _quietTimer != null; } }

    internal void Configure(int thresholdMiB, int delaySeconds, int afterJobs)
    {
        ITimer? cancelled = null;
        lock (_gate)
        {
            if (_disposed) return;
            _thresholdBytes = Math.Max(0, (long)thresholdMiB) * 1024L * 1024;
            _delay = TimeSpan.FromSeconds(Math.Max(0, delaySeconds));
            _afterJobs = Math.Max(0, afterJobs);
            if (_thresholdBytes == 0 && _quietTimer != null)
                cancelled = DetachTimerLocked();
        }
        cancelled?.Dispose();
    }

    internal void SetWindowVisible(bool visible)
    {
        ITimer? cancelled = null;
        bool releaseOnHide = false;
        lock (_gate)
        {
            if (_disposed || _visible == visible) return;
            _visible = visible;
            if (!visible)
            {
                cancelled = DetachTimerLocked();
                releaseOnHide = true;
            }
        }
        cancelled?.Dispose();
        if (releaseOnHide) _releaseIdleMemory();
    }

    internal void Observe(int activeDownloads)
    {
        if (activeDownloads > 0 || !_isTransferIdle())
        {
            MarkBurstActive();
            return;
        }

        (int activeJobs, long finished) = _readProgress();
        if (activeJobs > 0)
        {
            MarkBurstActive();
            return;
        }

        long received = _readReceivedBytes();
        ITimer? replaced = null;
        bool releaseNow = false;
        bool requestVisibleNow = false;
        bool rearmHiddenNow = false;

        lock (_gate)
        {
            if (_disposed) return;
            if (!_burstActive && finished == _lastTrimFinishedJobs && received == _lastTrimReceivedBytes)
                return;

            _burstActive = false;
            long receivedDelta = received - _lastTrimReceivedBytes;
            long finishedDelta = finished - _lastTrimFinishedJobs;

            if (!_visible)
            {
                bool hiddenTrigger = (_thresholdBytes > 0 && receivedDelta >= _thresholdBytes)
                    || (_afterJobs > 0 && finishedDelta >= _afterJobs);
                if (!hiddenTrigger) return;
                _lastTrimReceivedBytes = received;
                _lastTrimFinishedJobs = finished;
                releaseNow = true;
                rearmHiddenNow = true;
            }
            else
            {
                bool visibleTrigger = _thresholdBytes > 0
                    && (receivedDelta >= _thresholdBytes || (_afterJobs > 0 && finishedDelta >= _afterJobs));
                if (!visibleTrigger) return;

                if (_delay == TimeSpan.Zero)
                {
                    replaced = DetachTimerLocked();
                    _lastTrimReceivedBytes = received;
                    _lastTrimFinishedJobs = finished;
                    releaseNow = true;
                    requestVisibleNow = true;
                }
                else if (_quietTimer == null || _armedFinishedJobs != finished || _armedReceivedBytes != received)
                {
                    replaced = ArmQuietTimerLocked(finished, received);
                    releaseNow = true;
                }
            }
        }

        replaced?.Dispose();
        if (releaseNow) _releaseIdleMemory();
        if (requestVisibleNow) _requestVisibleTrim();
        else if (rearmHiddenNow) _rearmHiddenTrim();
    }

    private void MarkBurstActive()
    {
        ITimer? cancelled;
        lock (_gate)
        {
            if (_disposed) return;
            _burstActive = true;
            cancelled = DetachTimerLocked();
        }
        cancelled?.Dispose();
    }

    private ITimer? ArmQuietTimerLocked(long finished, long received)
    {
        ITimer? previous = DetachTimerLocked();
        long generation = _timerGeneration;
        _armedFinishedJobs = finished;
        _armedReceivedBytes = received;
        _quietTimer = _clock.CreateTimer(OnQuietTimerElapsed, generation, _delay, Timeout.InfiniteTimeSpan);
        return previous;
    }

    private ITimer? DetachTimerLocked()
    {
        _timerGeneration++;
        ITimer? timer = _quietTimer;
        _quietTimer = null;
        return timer;
    }

    private void OnQuietTimerElapsed(object? state)
    {
        long generation = (long)state!;
        lock (_gate)
        {
            if (_disposed || !_visible || generation != _timerGeneration) return;
        }

        bool idle;
        (int activeJobs, long finished) progress;
        long received;
        try
        {
            idle = _isTransferIdle();
            progress = _readProgress();
            received = _readReceivedBytes();
        }
        catch (Exception)
        {
            return;
        }

        ITimer? completed = null;
        bool runTrim = false;
        lock (_gate)
        {
            if (_disposed || !_visible || generation != _timerGeneration) return;
            if (!idle || progress.activeJobs > 0)
            {
                completed = DetachTimerLocked();
                _burstActive = true;
            }
            else if (progress.finished != _armedFinishedJobs || received != _armedReceivedBytes)
            {
                // Additional downloads completed during the quiet window; wait one fresh quiet delay.
                completed = _thresholdBytes > 0 && _delay > TimeSpan.Zero
                    ? ArmQuietTimerLocked(progress.finished, received)
                    : DetachTimerLocked();
            }
            else
            {
                completed = DetachTimerLocked();
                _lastTrimReceivedBytes = received;
                _lastTrimFinishedJobs = progress.finished;
                runTrim = _thresholdBytes > 0;
            }
        }

        completed?.Dispose();
        if (runTrim)
        {
            try { _releaseIdleMemory(); } catch (Exception) { }
            _requestVisibleTrim();
        }
    }

    public void Dispose()
    {
        ITimer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            timer = DetachTimerLocked();
        }
        timer?.Dispose();
    }
}
