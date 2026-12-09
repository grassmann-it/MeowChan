using System.Diagnostics;
using MeowChan.Downloader;
using Xunit.Abstractions;

namespace MeowChan.Tests;

public sealed class IdleTimeoutReadStreamReuseTests(ITestOutputHelper output)
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(1);

    [Fact]
    public void SequentialHundredMiBReadsReuseOneTimerAndAllocateLess()
    {
        const int readCount = 1280;
        const int chunkSize = 80 * 1024;
        using RepeatingBody body = new();
        using CancellationTokenSource caller = new();
        byte[] buffer = new byte[chunkSize];

        // Warm both paths before tracking allocations on this thread.
        Measure(readCount: 16, reuse: false);
        Measure(readCount: 16, reuse: true);
        var before = Measure(readCount, reuse: false);
        var after = Measure(readCount, reuse: true);

        Assert.Equal(readCount, before.Created);
        Assert.InRange(after.Created, 0, 1);
        Assert.Equal(0, before.Live);
        Assert.Equal(0, after.Live);
        Assert.True(after.Bytes < before.Bytes);
        output.WriteLine($"100 MiB / {readCount} reads: timers {before.Created} -> {after.Created}, "
            + $"live after disposal {before.Live} -> {after.Live}, "
            + $"allocated bytes {before.Bytes} -> {after.Bytes} ({before.Bytes / (double)readCount:F2} -> "
            + $"{after.Bytes / (double)readCount:F2} per read).");

        (long Bytes, int Created, int Live) Measure(int readCount, bool reuse)
        {
            ManualTime clock = new();
            long start = GC.GetAllocatedBytesForCurrentThread();
            int transferred = 0;
            using (IdleTimeoutReadStream? stream = reuse ? new(body, IdleTimeout, clock) : null)
                for (int index = 0; index < readCount; index++)
                    transferred += stream == null
                        ? ReadWithOriginalDeadline(body, buffer, clock, caller.Token)
                        : stream.ReadAsync(buffer.AsMemory(), caller.Token).Result;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal(chunkSize * readCount, transferred);
            Assert.Equal(0x5A, buffer[^1]);
            return (bytes, clock.Created, clock.Live);
        }
    }

    // The original synchronous-completion path, with the same body, caller token and clock.
    private static int ReadWithOriginalDeadline(Stream body, Memory<byte> buffer, TimeProvider clock, CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        using CancellationTokenSource deadline = new(IdleTimeout, clock);
        using AsyncCancellationLink linked = new(caller, deadline.Token);
        return body.ReadAsync(buffer, linked.Token).Result;
    }

    [Fact]
    public async Task EarlyWindowsTimerCallbackCannotExpireTheFirstRead()
    {
        if (!OperatingSystem.IsWindows()) return;

        TimeSpan callbackLead = TimeSpan.FromMilliseconds(10);
        TimeSpan lastMillisecond = TimeSpan.FromMilliseconds(1);
        ManualTime clock = new(initialCallbackLead: callbackLead);
        using BlockingBody body = new();
        using IdleTimeoutReadStream stream = new(body, IdleTimeout, clock);

        Task<int> read = stream.ReadAsync(new byte[1].AsMemory()).AsTask();
        Action early = Assert.Single(clock.Elapse(IdleTimeout - callbackLead));
        early();

        Assert.Empty(clock.Elapse(callbackLead - lastMillisecond));
        Assert.False(read.IsCompleted);
        Assert.False(body.Token.IsCancellationRequested);
        Assert.True(stream.CanReturnReadBuffer);
        Assert.Equal(1, clock.Created);

        Action due = Assert.Single(clock.Elapse(lastMillisecond));
        due();
        await Assert.ThrowsAsync<TimeoutException>(() => read.WaitAsync(TestWait.Timeout));
        Assert.True(body.Token.IsCancellationRequested);
        Assert.False(stream.CanReturnReadBuffer);
        body.Pending.SetResult(0);
    }

    [Fact]
    public async Task QueuedCallbackAndLongPauseCannotExpireTheNextReadEarly()
    {
        ManualTime clock = new();
        using BlockingBody body = new();
        using IdleTimeoutReadStream stream = new(body, IdleTimeout, clock);
        Memory<byte> buffer = new byte[1];

        Task<int> first = stream.ReadAsync(buffer).AsTask();
        Action stale = Assert.Single(clock.Elapse(IdleTimeout));
        body.Pending.SetResult(1);
        Assert.Equal(1, await first.WaitAsync(TestWait.Timeout));
        Assert.True(stream.CanReturnReadBuffer);
        clock.Advance(TimeSpan.FromMinutes(1));

        Task<int> next = stream.ReadAsync(buffer).AsTask();
        stale();
        clock.Advance(IdleTimeout - TimeSpan.FromMilliseconds(1));
        Assert.False(body.Token.IsCancellationRequested);
        Assert.False(next.IsCompleted);
        Assert.Equal(1, clock.Created);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(TestWait.Timeout));
        Assert.False(stream.CanReturnReadBuffer);
        Assert.True(body.Token.IsCancellationRequested);
        TaskCompletionSource<int> late = body.Pending;
        Assert.False(late.Task.IsCompleted);

        Task<int> third = stream.ReadAsync(buffer).AsTask();
        late.SetException(new IOException("Late body failure."));
        stale();
        Assert.False(body.Token.IsCancellationRequested);
        body.Pending.SetResult(1);
        Assert.Equal(1, await third.WaitAsync(TestWait.Timeout));
        Assert.Equal(1, clock.Live);
        Assert.False(stream.CanReturnReadBuffer);
    }

    [Fact]
    public async Task CallerCancellationWaitsForCleanupAndLeavesTheTimerReusable()
    {
        ManualTime clock = new();
        using BlockingBody body = new();
        using IdleTimeoutReadStream stream = new(body, IdleTimeout, clock);
        using CancellationTokenSource caller = new();
        Memory<byte> buffer = new byte[1];

        Task<int> cancelled = stream.ReadAsync(buffer, caller.Token).AsTask();
        caller.Cancel();
        Assert.True(body.Token.IsCancellationRequested);
        Assert.False(cancelled.IsCompleted);
        body.Pending.SetCanceled(body.Token);
        OperationCanceledException failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelled.WaitAsync(TestWait.Timeout));
        Assert.Equal(caller.Token, failure.CancellationToken);
        Assert.True(stream.CanReturnReadBuffer);

        Task<int> next = stream.ReadAsync(buffer).AsTask();
        Assert.False(body.Token.IsCancellationRequested);
        body.Pending.SetResult(1);
        Assert.Equal(1, await next.WaitAsync(TestWait.Timeout));
        Assert.Equal(1, clock.Created);
    }

    [Fact]
    public async Task OverlappingReadsKeepSeparateDeadlines()
    {
        ManualTime clock = new();
        using BlockingBody body = new();
        using IdleTimeoutReadStream stream = new(body, IdleTimeout, clock);

        Task<int> first = stream.ReadAsync(new byte[1].AsMemory()).AsTask();
        TaskCompletionSource<int> firstBody = body.Pending;
        CancellationToken firstToken = body.Token;
        TimeSpan half = IdleTimeout / 2;
        clock.Advance(half);
        Task<int> second = stream.ReadAsync(new byte[1].AsMemory()).AsTask();
        clock.Advance(half);

        await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TestWait.Timeout));
        Assert.True(firstToken.IsCancellationRequested);
        Assert.False(body.Token.IsCancellationRequested);
        Assert.False(second.IsCompleted);
        firstBody.SetResult(0);
        body.Pending.SetResult(1);
        Assert.Equal(1, await second.WaitAsync(TestWait.Timeout));
    }

    [Fact]
    public async Task SystemTimerBoundsANonCooperativeRead()
    {
        using BlockingBody body = new();
        TimeSpan timeout = TimeSpan.FromMilliseconds(40);
        using IdleTimeoutReadStream stream = new(body, timeout, TimeProvider.System);
        Stopwatch elapsed = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => stream.ReadAsync(new byte[1].AsMemory()).AsTask().WaitAsync(TestWait.Timeout));
        Assert.True(elapsed.Elapsed >= timeout - TimeSpan.FromMilliseconds(5));
        Assert.True(body.Token.IsCancellationRequested);
        body.Pending.SetResult(0);
    }

    [Fact]
    public async Task DisposeRetiresAnActiveTimerAndLeavesTheBorrowedBodyOpen()
    {
        ManualTime clock = new();
        using BlockingBody body = new();
        using IdleTimeoutReadStream stream = new(body, IdleTimeout, clock);
        Memory<byte> buffer = new byte[1];
        Task<int> read = stream.ReadAsync(buffer).AsTask();
        Action stale = Assert.Single(clock.Elapse(IdleTimeout));

        await stream.DisposeAsync();
        Assert.Equal(0, clock.Live);
        stale();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TestWait.Timeout));
        Assert.True(body.Token.IsCancellationRequested);
        Assert.True(body.CanRead);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.ReadAsync(buffer).AsTask());
        body.Pending.SetResult(0);
    }

    private sealed class RepeatingBody : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buffer.Span.Fill(0x5A);
            return ValueTask.FromResult(buffer.Length);
        }
    }

    private sealed class BlockingBody : MemoryStream
    {
        internal TaskCompletionSource<int> Pending { get; private set; } = null!;
        internal CancellationToken Token { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(Pending.Task);
        }
    }

    private sealed class ManualTime(TimeSpan initialCallbackLead = default) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<Timer> _timers = new();
        private long _ticks;
        internal int Created { get; private set; }
        internal int Live { get { lock (_gate) return _timers.Count; } }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_gate) return _ticks; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer timer = new(this, callback, state);
            lock (_gate)
            {
                Created++;
                _timers.Add(timer);
                timer.Change(dueTime - initialCallbackLead, period);
            }
            return timer;
        }

        internal void Advance(TimeSpan elapsed)
        {
            foreach (Action callback in Elapse(elapsed))
                callback();
        }

        internal List<Action> Elapse(TimeSpan elapsed)
        {
            List<Action> due = new();
            lock (_gate)
            {
                _ticks += elapsed.Ticks;
                foreach (Timer timer in _timers)
                {
                    if (timer.Due > _ticks) continue;
                    timer.Due = long.MaxValue;
                    due.Add(timer.Fire);
                }
            }
            return due;
        }

        private sealed class Timer(ManualTime owner, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            internal long Due { get; set; }
            internal void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected a one-shot timer.");
                lock (owner._gate)
                {
                    if (_disposed) return false;
                    Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                    return true;
                }
            }

            public void Dispose()
            {
                lock (owner._gate)
                {
                    _disposed = true;
                    owner._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
