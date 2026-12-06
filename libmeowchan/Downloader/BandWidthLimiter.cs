namespace MeowChan.Downloader;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Serilog;

/// <summary>
/// Shares a byte budget across transfers. There is no accumulated idle credit.
/// A small unpaid debt, bounded by <see cref="BurstBytes"/>, is carried forward in
/// the shared budget instead of costing every chunk a timer of at least one
/// millisecond. Once a chunk would exceed that burst, it waits until the complete
/// debt is paid, so the configured rate holds over any interval except for at most
/// one burst. A rate of zero disables throttling and discards any unpaid debt.
/// </summary>
public class BandwidthLimiter
{
    // The system timer supports at most this interval. Longer debts are
    // paid in several waits rather than overflowing a duration or timer argument.
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);
    // A carried debt may correspond to at most this much transfer time at the current
    // rate and never to more than MaximumBurstBytes. At 1 MiB/s a 16 KiB chunk still
    // waits for its budget, while at high limits many chunks share one timer.
    private static readonly decimal BurstSeconds = 0.010m;
    private const long MaximumBurstBytes = 1024 * 1024;
    private readonly Channel<bool> _turn = Channel.CreateBounded<bool>(1);
    private readonly object _budgetLock = new object();
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private TaskCompletionSource _budgetChanged = CreateCompletionSource();
    private long _maxBytesPerSecond;
    private long _accountedAt;
    private decimal _outstandingBytes;
    // Callers that entered the waiting path, including those queued for the turn.
    // While any exists, new chunks queue behind them to keep FIFO fairness.
    private int _waitingCallers;

    public long MaxBytesPerSecond => Interlocked.Read(ref _maxBytesPerSecond);

    /// <summary>Largest unpaid debt that is carried forward without a timer.</summary>
    internal decimal BurstBytes
    {
        get
        {
            lock (_budgetLock)
            {
                return GetBurstBytesLocked();
            }
        }
    }

    /// <summary>Currently unpaid bytes after accounting the elapsed time.</summary>
    internal decimal OutstandingBytes
    {
        get
        {
            lock (_budgetLock)
            {
                AccountElapsedBudgetLocked();
                return _outstandingBytes;
            }
        }
    }

    public BandwidthLimiter(long maxBytesPerSecond, TimeProvider? timeProvider = null, ILogger? logger = null)
    {
        if (maxBytesPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytesPerSecond), "Max bytes per second must be nonnegative; zero means unlimited.");
        }

        _maxBytesPerSecond = maxBytesPerSecond;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Serilog.Core.Logger.None;
        _accountedAt = _timeProvider.GetTimestamp();
        _turn.Writer.TryWrite(true);
    }

    public void UpdateMaxBytesPerSecond(long newMax)
    {
        if (newMax < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(newMax), "Max bytes per second must be nonnegative; zero means unlimited.");
        }

        TaskCompletionSource changed;
        long previousMax;
        lock (_budgetLock)
        {
            AccountElapsedBudgetLocked();
            previousMax = Interlocked.Exchange(ref _maxBytesPerSecond, newMax);
            if (newMax == 0) _outstandingBytes = 0;
            changed = _budgetChanged;
            _budgetChanged = CreateCompletionSource();
        }

        changed.TrySetResult();
        _logger.Debug("Updated bandwidth from {OldMax} to {NewMax} bytes per second", previousMax, newMax);
    }

    public async Task ThrottleAsync(int bytesDownloaded, CancellationToken cancellationToken)
    {
        if (bytesDownloaded < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bytesDownloaded));
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Unlimited chunks do not acquire a turn, consult the clock, or accrue debt.
        if (bytesDownloaded == 0 || MaxBytesPerSecond == 0)
        {
            return;
        }

        lock (_budgetLock)
        {
            if (_maxBytesPerSecond == 0) return;
            AccountElapsedBudgetLocked();
            // Fast path: nobody waits and the debt stays within one burst. The bytes
            // are charged immediately and paid by elapsed time or by the next waiter.
            if (_waitingCallers == 0 && _outstandingBytes + bytesDownloaded <= GetBurstBytesLocked())
            {
                _outstandingBytes += bytesDownloaded;
                return;
            }

            _waitingCallers++;
        }

        try
        {
            await WaitForBudgetAsync(bytesDownloaded, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_budgetLock)
            {
                _waitingCallers--;
            }
        }
    }

    private async Task WaitForBudgetAsync(int bytesDownloaded, CancellationToken cancellationToken)
    {
        await _turn.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_budgetLock)
            {
                if (_maxBytesPerSecond == 0) return;
                AccountElapsedBudgetLocked();
                _outstandingBytes += bytesDownloaded;
                // The turn preserved arrival order. If the debt now fits the burst,
                // this chunk needs no timer of its own either.
                if (_outstandingBytes <= GetBurstBytesLocked())
                {
                    return;
                }
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TimeSpan delay;
                Task changed;
                lock (_budgetLock)
                {
                    AccountElapsedBudgetLocked();
                    if (_outstandingBytes == 0)
                    {
                        return;
                    }

                    delay = GetDelayLocked();
                    changed = _budgetChanged.Task;
                }

                // Preserve the clock's requested precision. The timer belongs to this wait
                // and is disposed if the rate changes or the caller cancels.
                TaskCompletionSource elapsed = CreateCompletionSource();
                using ITimer timer = _timeProvider.CreateTimer(static state => ((TaskCompletionSource)state!).TrySetResult(),
                    elapsed, delay, Timeout.InfiniteTimeSpan);
                await Task.WhenAny(elapsed.Task, changed).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Bytes are already read by the caller. Cancelling its wait therefore
            // leaves unpaid debt for the following transfer instead of resetting it.
            if (!_turn.Writer.TryWrite(true)) throw new InvalidOperationException("The bandwidth turn was returned twice.");
        }
    }

    private void AccountElapsedBudgetLocked()
    {
        long now = _timeProvider.GetTimestamp();
        TimeSpan elapsed = _timeProvider.GetElapsedTime(_accountedAt, now);
        _accountedAt = now;
        if (_outstandingBytes == 0 || elapsed <= TimeSpan.Zero)
        {
            return;
        }

        decimal seconds = (decimal)elapsed.Ticks / TimeSpan.TicksPerSecond;
        // Compare before multiplying, including at long.MaxValue rates and after
        // long idle periods, to keep the accounting arithmetic within its range.
        if (seconds >= _outstandingBytes / _maxBytesPerSecond)
        {
            _outstandingBytes = 0;
        }
        else
        {
            _outstandingBytes -= seconds * _maxBytesPerSecond;
        }
    }

    private decimal GetBurstBytesLocked()
    {
        decimal byRate = _maxBytesPerSecond * BurstSeconds;
        return byRate < MaximumBurstBytes ? byRate : MaximumBurstBytes;
    }

    private TimeSpan GetDelayLocked()
    {
        decimal seconds = _outstandingBytes / _maxBytesPerSecond;
        decimal maximumSeconds = (decimal)MaximumDelay.Ticks / TimeSpan.TicksPerSecond;
        if (seconds >= maximumSeconds)
        {
            return MaximumDelay;
        }

        // Round up at the system timer's granularity so it pays the whole debt
        // without scheduling a second timer for a fractional millisecond.
        return ReferenceEquals(_timeProvider, TimeProvider.System)
            ? TimeSpan.FromMilliseconds((long)decimal.Ceiling(seconds * 1000))
            : TimeSpan.FromTicks((long)decimal.Ceiling(seconds * TimeSpan.TicksPerSecond));
    }

    private static TaskCompletionSource CreateCompletionSource()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
