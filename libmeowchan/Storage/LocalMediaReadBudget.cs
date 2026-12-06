using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Storage;

/// <summary>One token bucket for background folder SHA and all photo-index original reads.</summary>
internal sealed class LocalMediaReadBudget(TimeProvider clock)
{
    internal const int BlockBytes = 256 * 1024;
    internal const int DefaultMiBPerMinute = 64, MinimumMiBPerMinute = 1, MaximumMiBPerMinute = 4096;
    private readonly object _gate = new();
    private readonly LinkedList<TaskCompletionSource> _waiters = new();
    private TaskCompletionSource? _rateChanged;
    private int _rate = DefaultMiBPerMinute;
    private double _credit = BlockBytes;
    private long _last = clock.GetTimestamp();

    internal int MiBPerMinute
    {
        get { lock (_gate) return _rate; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinimumMiBPerMinute);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaximumMiBPerMinute);
            lock (_gate)
            {
                if (_rate == value) return;
                Refill();
                _rate = value;
                _rateChanged?.TrySetResult();
                _rateChanged = null;
            }
        }
    }

    // Non-blocking fast path: never bypass a waiter. Charge the requested bytes, even on short reads.
    internal bool TryTake(int bytes, out TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, BlockBytes);
        lock (_gate)
        {
            Refill();
            if (_waiters.Count == 0 && Spend(bytes))
            {
                delay = TimeSpan.Zero;
                return true;
            }
            delay = _waiters.Count == 0 ? DelayFor(bytes) : Timeout.InfiniteTimeSpan;
            return false;
        }
    }

    // Only the FIFO head can spend or wait for refill. Everyone else waits for their turn without a timer.
    internal async Task ReserveAsync(int bytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, BlockBytes);
        LinkedListNode<TaskCompletionSource> waiter;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_waiters.Count == 0)
            {
                Refill();
                if (Spend(bytes)) return;
            }
            waiter = _waiters.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        try
        {
            while (true)
            {
                Task wake;
                TimeSpan delay;
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (_waiters.First == waiter)
                    {
                        Refill();
                        if (Spend(bytes)) return;
                        wake = (_rateChanged ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                        delay = DelayFor(bytes);
                    }
                    else
                    {
                        wake = waiter.Value.Task;
                        delay = Timeout.InfiniteTimeSpan;
                    }
                }
                try { await wake.WaitAsync(delay, clock, token).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
        finally
        {
            lock (_gate)
            {
                bool wasFirst = _waiters.First == waiter;
                _waiters.Remove(waiter);
                if (wasFirst) _waiters.First?.Value.TrySetResult();
            }
        }
    }

    private bool Spend(int bytes)
    {
        if (_credit < bytes) return false;
        _credit -= bytes;
        return true;
    }

    private TimeSpan DelayFor(int bytes) =>
        TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling((bytes - _credit) * 60_000 / (_rate * 1048576d))));

    private void Refill()
    {
        long now = clock.GetTimestamp();
        _credit = Math.Min(BlockBytes, _credit + clock.GetElapsedTime(_last, now).TotalMinutes * _rate * 1048576);
        _last = now;
    }
}
