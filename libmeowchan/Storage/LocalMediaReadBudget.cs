using System;

namespace MeowChan.Storage;

/// <summary>One token bucket for background folder SHA and all photo-index original reads.</summary>
internal sealed class LocalMediaReadBudget(TimeProvider clock)
{
    internal const int BlockBytes = 256 * 1024;
    internal const int DefaultMiBPerMinute = 64, MinimumMiBPerMinute = 1, MaximumMiBPerMinute = 4096;
    private readonly object _gate = new();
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
            lock (_gate) { Refill(); _rate = value; }
        }
    }

    // Reserve at most a block before reading. Charging the request is conservative on a short read;
    // failed/short reads cannot subsidize another consumer or manufacture bucket credit.
    internal bool TryTake(int bytes, out TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, BlockBytes);
        lock (_gate)
        {
            Refill();
            if (_credit >= bytes)
            {
                _credit -= bytes;
                delay = TimeSpan.Zero;
                return true;
            }
            delay = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling((bytes - _credit) * 60_000 / (_rate * 1048576d))));
            return false;
        }
    }

    private void Refill()
    {
        long now = clock.GetTimestamp();
        _credit = Math.Min(BlockBytes, _credit + clock.GetElapsedTime(_last, now).TotalMinutes * _rate * 1048576);
        _last = now;
    }
}
