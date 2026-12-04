using System.Net;
using MeowChan.Downloader;
using Xunit.Abstractions;

namespace MeowChan.Tests;

public sealed class DownloadTargetGateChangeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task WarmReadyProbesStillCheckTheTargetWithoutPublishingChanges()
    {
        BudgetTime clock = new();
        DownloadTargetGate gate = new(clock, default);
        int probes = 0;
        int events = 0;
        gate.ProbeOverride = (_, _, _, _) =>
        {
            Interlocked.Increment(ref probes);
            return Task.FromResult<string?>(null);
        };
        gate.Changed += () => Interlocked.Increment(ref events);
        string path = Path.GetTempPath();
        Assert.True(await gate.CheckAsync(path, 42, default));
        int warmEvents = events;
        Task changed = gate.ChangeTask;

        for (int i = 0; i < 100; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True(await gate.CheckAsync(path, 42, default));
        }

        Assert.Equal(101, probes);
        Assert.Equal(0, events - warmEvents);
        Assert.Same(changed, gate.ChangeTask);
        Assert.Null(gate.NextCheckAt);
        output.WriteLine($"100 warm Ready probes: {events - warmEvents} Changed events, {probes - 1} physical probes.");
    }

    [Fact]
    public async Task BlockReasonRetryDeadlineReserveAndSmallerDemandAreObservableChanges()
    {
        BudgetTime clock = new();
        DownloadTargetGate gate = new(clock, default);
        string path = Path.GetTempPath();
        string? reason = null;
        gate.ProbeOverride = (_, _, size, _) =>
            Task.FromResult(size <= 10 && reason == "free-space-reserve" ? null : reason);
        int events = 0;
        gate.Changed += () => Interlocked.Increment(ref events);
        Assert.True(await gate.CheckAsync(path, 50, default));

        reason = "free-space-reserve";
        await ObserveChangeAsync(async () => Assert.False(await gate.CheckAsync(path, 50, default)));
        Assert.Equal(reason, Assert.Single(gate.Snapshot()).Reason);
        Assert.True(gate.IsBlocked(path, 10));

        await ObserveChangeAsync(async () =>
            Assert.True((await gate.ProbeTargetAsync(path, 10, default, allowSmallerReserveProbe: true)).Ready));
        Assert.False(gate.IsBlocked(path, 10));
        Assert.True(gate.IsBlocked(path, 50));
        Assert.Equal(reason, Assert.Single(gate.Snapshot()).Reason);
        Task unchanged = gate.ChangeTask;
        int previousEvents = events;
        Assert.True(await gate.CheckAsync(path, 10, default));
        Assert.Same(unchanged, gate.ChangeTask);
        Assert.Equal(previousEvents, events);

        clock.Advance(TimeSpan.FromSeconds(1));
        await ObserveChangeAsync(() => gate.CheckBlockedAsync(force: true, cancellationToken: default));
        Assert.Equal(clock.GetUtcNow() + DownloadTargetGate.RecheckInterval, Assert.Single(gate.Snapshot()).NextCheckAt);
        unchanged = gate.ChangeTask;
        previousEvents = events;
        await gate.CheckBlockedAsync(force: true, cancellationToken: default);
        Assert.Same(unchanged, gate.ChangeTask);
        Assert.Equal(previousEvents, events);

        reason = "target-unavailable";
        await ObserveChangeAsync(() => gate.CheckBlockedAsync(force: true, cancellationToken: default));
        Assert.Equal(reason, Assert.Single(gate.Snapshot()).Reason);
        Assert.True(gate.IsBlocked(path, 10));

        clock.Advance(DownloadTargetGate.RecheckInterval);
        await ObserveChangeAsync(() => gate.CheckBlockedAsync(force: false, cancellationToken: default, authorized: _ => false));
        Assert.Equal(clock.GetUtcNow() + DownloadTargetGate.RecheckInterval, Assert.Single(gate.Snapshot()).NextCheckAt);

        await ObserveChangeAsync(() => { gate.UpdateReserve(123); return Task.CompletedTask; });
        Assert.Equal(123, gate.Reserve);
        Assert.Equal(clock.GetUtcNow(), Assert.Single(gate.Snapshot()).NextCheckAt);
        unchanged = gate.ChangeTask;
        previousEvents = events;
        gate.UpdateReserve(123);
        Assert.Same(unchanged, gate.ChangeTask);
        Assert.Equal(previousEvents, events);

        reason = null;
        await ObserveChangeAsync(() => gate.CheckBlockedAsync(force: true, cancellationToken: default));
        Assert.Empty(gate.Snapshot());
        Assert.False(gate.IsBlocked(path, 50));

        async Task ObserveChangeAsync(Func<Task> action)
        {
            int before = events;
            Task signal = gate.ChangeTask;
            await action();
            await signal.WaitAsync(TestWait.Timeout);
            Assert.Equal(before + 1, events);
        }
    }

    [Fact]
    public async Task QueueAdmitsSmallerDownloadKeepsLargerWaitingAndResumesItAfterReserveChange()
    {
        using TempDirectory directory = new();
        using DelegateHandler transport = new((request, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri!.AbsolutePath.EndsWith("/small", StringComparison.Ordinal)
                    ? [1, 2, 3] : [1, 2, 3, 4, 5, 6])
            }));
        using StubImageBoard board = new(transport);
        DownloadQueue queue = new(1, 1L << 30);
        queue.UpdateMinimumFreeSpaceBytes(7);
        queue.TargetGate.ProbeOverride = (_, reserve, size, _) =>
            Task.FromResult<string?>((size ?? 0) > 10 - reserve ? "free-space-reserve" : null);
        DownloadItem large = Item("large", 1, 6);
        DownloadItem small = Item("small", 2, 3);
        try
        {
            Task<bool> waiting = queue.EnqueueAsync(large);
            await TestWait.UntilAsync(() => queue.TargetWaitStates.Count == 1);
            Assert.False(waiting.IsCompleted);

            Assert.True(await queue.EnqueueAsync(small).WaitAsync(TestWait.Timeout));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(small.DestinationPath));
            Assert.False(waiting.IsCompleted);
            Assert.Equal("free-space-reserve", Assert.Single(queue.TargetWaitStates).Reason);

            queue.UpdateMinimumFreeSpaceBytes(4);
            await queue.CheckTargetsAsync().WaitAsync(TestWait.Timeout);
            Assert.True(await waiting.WaitAsync(TestWait.Timeout));
            await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, File.ReadAllBytes(large.DestinationPath));
            Assert.Empty(queue.TargetWaitStates);
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }

        DownloadItem Item(string name, int thread, long size) =>
            new(new($"https://stub.test/media/{name}"), Path.Combine(directory.Path, name + ".bin"),
                board, board.GetThread(new($"https://stub.test/g/thread/{thread}")), name, expectedSize: size);
    }

    [Fact]
    public async Task SharedReadyProbeDrainsAfterCancellationAndStopWithoutPublishingAChange()
    {
        using CancellationTokenSource firstCaller = new();
        using CancellationTokenSource secondCaller = new();
        DownloadTargetGate gate = new(TimeProvider.System, default);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int probes = 0;
        int events = 0;
        gate.Changed += () => Interlocked.Increment(ref events);
        gate.ProbeOverride = async (_, _, _, _) =>
        {
            Interlocked.Increment(ref probes);
            started.TrySetResult();
            await release.Task;
            return null;
        };

        string path = Path.GetTempPath();
        try
        {
            Task<bool> first = gate.CheckAsync(path, 10, firstCaller.Token);
            await started.Task.WaitAsync(TestWait.Timeout);
            Task<bool> second = gate.CheckAsync(path, 10, secondCaller.Token);
            Assert.False(second.IsCompleted);
            await firstCaller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TestWait.Timeout));
            await secondCaller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TestWait.Timeout));

            Task stopped = gate.StopAsync();
            Assert.False(stopped.IsCompleted);
            Assert.Same(stopped, gate.StopAsync());
            Assert.False(await gate.CheckAsync(path, 10, default));
            release.TrySetResult();
            await stopped.WaitAsync(TestWait.Timeout);
            Assert.Equal(1, probes);
            Assert.Equal(0, events);
        }
        finally
        {
            release.TrySetResult();
            await gate.StopAsync().WaitAsync(TestWait.Timeout);
        }
    }
}
