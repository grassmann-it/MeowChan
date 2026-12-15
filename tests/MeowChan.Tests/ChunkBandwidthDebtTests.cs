using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MeowChan.Downloader;

namespace MeowChan.Tests;

/// <summary>
/// P-076: small debts are carried in the shared budget instead of costing every
/// chunk a timer, without giving up the total rate, FIFO order or unpaid debt.
/// </summary>
public sealed class ChunkBandwidthDebtTests
{
    private const int Chunk = 16 * 1024;
    private const long MiB = 1024 * 1024;

    [Fact]
    public async Task SixteenKiBChunksAtAHighLimitNeedFarFewerTimersThanChunks()
    {
        ManualClock clock = new ManualClock();
        long rate = 100 * MiB;
        BandwidthLimiter limiter = new BandwidthLimiter(rate, clock);
        const int chunks = 640;

        int timers = 0;
        for (int index = 0; index < chunks; index++)
        {
            Task transfer = limiter.ThrottleAsync(Chunk, CancellationToken.None);
            while (!transfer.IsCompleted)
            {
                TimeSpan delay = await clock.NextTimerAsync();
                timers++;
                clock.Advance(delay);
                await transfer.WaitAsync(TestWait.Timeout);
            }

            await transfer;
            Assert.True(limiter.OutstandingBytes <= limiter.BurstBytes);
        }

        // Previously every chunk created a timer of at least one millisecond, which
        // capped a serialized limiter at about 1,000 chunks per second.
        Assert.InRange(timers, 1, chunks / 32);
        decimal paidBytes = (decimal)clock.Elapsed.Ticks / TimeSpan.TicksPerSecond * rate;
        Assert.True(paidBytes + limiter.BurstBytes >= (decimal)chunks * Chunk,
            $"Only {paidBytes} of {chunks * (long)Chunk} bytes were paid by time.");
    }

    [Fact]
    public async Task AtOneMiBPerSecondEveryChunkWaitsAndTheDebtStaysWithinTheBurst()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(MiB, clock);
        Assert.True(limiter.BurstBytes < Chunk);

        for (int index = 0; index < 64; index++)
        {
            Task transfer = limiter.ThrottleAsync(Chunk, CancellationToken.None);
            Assert.False(transfer.IsCompleted);
            Assert.Equal(TimeSpan.FromMilliseconds(15.625), await clock.NextTimerAsync());
            clock.Advance(TimeSpan.FromMilliseconds(15.625));
            await transfer.WaitAsync(TestWait.Timeout);
            Assert.True(limiter.OutstandingBytes <= limiter.BurstBytes);
        }

        Assert.Equal(TimeSpan.FromSeconds(1), clock.Elapsed);
        Assert.Equal(0, clock.ActiveTimers);
    }

    [Fact]
    public async Task TwentyFiveConcurrentTransfersShareTheRateInArrivalOrder()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(1024, clock);
        List<Task> transfers = new List<Task>();
        for (int index = 0; index < 25; index++)
        {
            transfers.Add(limiter.ThrottleAsync(1024, CancellationToken.None));
        }

        for (int index = 0; index < 25; index++)
        {
            Assert.Equal(TimeSpan.FromSeconds(1), await clock.NextTimerAsync());
            clock.Advance(TimeSpan.FromSeconds(1));
            await transfers[index].WaitAsync(TestWait.Timeout);
            for (int later = index + 1; later < 25; later++)
            {
                Assert.False(transfers[later].IsCompleted, $"Transfer {later} overtook transfer {index}.");
            }
        }

        Assert.Equal(TimeSpan.FromSeconds(25), clock.Elapsed);
        Assert.Equal(0, clock.ActiveTimers);
    }

    [Fact]
    public async Task ASmallChunkCannotOvertakeAWaitingTransferThroughTheBurst()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(MiB, clock);
        Task waiting = limiter.ThrottleAsync(2 * Chunk, CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(31.25), await clock.NextTimerAsync());

        // Most of the debt is paid, so the remainder alone would fit the burst.
        clock.Advance(TimeSpan.FromMilliseconds(30));
        Assert.True(limiter.OutstandingBytes <= limiter.BurstBytes);
        Task small = limiter.ThrottleAsync(1, CancellationToken.None);
        Assert.False(small.IsCompleted);

        clock.Advance(TimeSpan.FromMilliseconds(1.25));
        await waiting.WaitAsync(TestWait.Timeout);
        await small.WaitAsync(TestWait.Timeout);
        Assert.Equal(0, clock.ActiveTimers);
    }

    [Fact]
    public async Task CancellingADelayKeepsTheCarriedAndTheNewDebt()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(MiB, clock);
        await limiter.ThrottleAsync(8192, CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.Equal(8192m, limiter.OutstandingBytes);
        Assert.Equal(0, clock.ActiveTimers);

        using CancellationTokenSource cancellation = new CancellationTokenSource();
        Task cancelled = limiter.ThrottleAsync(Chunk, cancellation.Token);
        Assert.Equal(TimeSpan.FromTicks(234375), await clock.NextTimerAsync());
        clock.Advance(TimeSpan.FromMilliseconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(0, clock.ActiveTimers);

        // 8 KiB carried plus 16 KiB charged, minus 10 ms at 1 MiB/s.
        Assert.Equal(8192m + Chunk - (MiB / 100m), limiter.OutstandingBytes);
    }

    [Fact]
    public async Task LoweringTheLimitKeepsTheCarriedDebtAtItsByteValue()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(MiB, clock);
        await limiter.ThrottleAsync(8192, CancellationToken.None).WaitAsync(TestWait.Timeout);
        Assert.Equal(0, clock.ActiveTimers);

        limiter.UpdateMaxBytesPerSecond(1024);
        Assert.Equal(10.24m, limiter.BurstBytes);
        Task transfer = limiter.ThrottleAsync(1, CancellationToken.None);
        // 8,193 bytes at 1 KiB/s, rounded up to the next tick.
        Assert.Equal(TimeSpan.FromTicks(80009766), await clock.NextTimerAsync());
        clock.Advance(TimeSpan.FromTicks(80009766));
        await transfer.WaitAsync(TestWait.Timeout);
        Assert.Equal(0m, limiter.OutstandingBytes);
    }

    [Fact]
    public async Task IdleTimeDoesNotCreateCreditBeyondTheBurst()
    {
        ManualClock clock = new ManualClock();
        BandwidthLimiter limiter = new BandwidthLimiter(MiB, clock);
        clock.Advance(TimeSpan.FromHours(1));
        Task transfer = limiter.ThrottleAsync(Chunk, CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(15.625), await clock.NextTimerAsync());
        clock.Advance(TimeSpan.FromMilliseconds(15.625));
        await transfer.WaitAsync(TestWait.Timeout);
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly object _stateLock = new object();
        private readonly List<ManualTimer> _timers = new List<ManualTimer>();
        private readonly Channel<TimeSpan> _createdTimers = Channel.CreateUnbounded<TimeSpan>();
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public TimeSpan Elapsed => TimeSpan.FromTicks(GetTimestamp());

        public int ActiveTimers
        {
            get
            {
                lock (_stateLock)
                {
                    return _timers.FindAll(timer => timer.DueAt != null).Count;
                }
            }
        }

        public override long GetTimestamp()
        {
            lock (_stateLock)
            {
                return _timestamp;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new ManualTimer(this, callback, state);
            lock (_stateLock)
            {
                _timers.Add(timer);
                timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _timestamp + dueTime.Ticks;
            }

            _createdTimers.Writer.TryWrite(dueTime);
            return timer;
        }

        public Task<TimeSpan> NextTimerAsync() => _createdTimers.Reader.ReadAsync().AsTask().WaitAsync(TestWait.Timeout);

        public void Advance(TimeSpan elapsed)
        {
            long target;
            lock (_stateLock)
            {
                target = _timestamp + elapsed.Ticks;
            }

            while (true)
            {
                ManualTimer? next = null;
                lock (_stateLock)
                {
                    foreach (ManualTimer timer in _timers)
                    {
                        if (timer.DueAt != null && timer.DueAt <= target && (next == null || timer.DueAt < next.DueAt))
                        {
                            next = timer;
                        }
                    }

                    if (next == null)
                    {
                        _timestamp = target;
                        return;
                    }

                    _timestamp = next.DueAt!.Value;
                    next.DueAt = null;
                }

                next.Callback(next.State);
            }
        }

        private bool Change(ManualTimer timer, TimeSpan dueTime)
        {
            lock (_stateLock)
            {
                if (!_timers.Contains(timer))
                {
                    return false;
                }

                timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _timestamp + dueTime.Ticks;
            }

            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                _createdTimers.Writer.TryWrite(dueTime);
            }

            return true;
        }

        private void Remove(ManualTimer timer)
        {
            lock (_stateLock)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class ManualTimer(ManualClock owner, TimerCallback callback, object? state) : ITimer
        {
            public TimerCallback Callback { get; } = callback;
            public object? State { get; } = state;
            public long? DueAt { get; set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => owner.Change(this, dueTime);
            public void Dispose() => owner.Remove(this);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
