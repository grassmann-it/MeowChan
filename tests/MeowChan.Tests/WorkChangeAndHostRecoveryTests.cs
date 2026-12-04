using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V3: configurable dirty-resource budget (P-072) and host recovery under backlog (P-075).</summary>
public sealed class WorkChangeAndHostRecoveryTests
{
    private static string Url(int index) => $"https://stub.test/g/thread/{index}";

    // P-072 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(300, 512, false)]
    [InlineData(512, 512, false)]
    [InlineData(513, 512, true)]
    [InlineData(32, 32, false)]
    [InlineData(33, 32, true)]
    public void DirtyBudgetRebuildsOnlyBeyondItsDistinctResources(int distinct, int budget, bool full)
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        access.DirtyResourceBudget = budget;
        Assert.True(access.TakeDirty().Full); // the initial view is always built in full
        for (int i = 0; i < distinct; i++) access.MarkDirty(Url(i));

        (bool takenFull, string[] urls) = access.TakeDirty();
        Assert.Equal(full, takenFull);
        Assert.Equal(full ? 1 : 0, access.DirtyOverflows);
        if (full) Assert.Empty(urls);
        else Assert.Equal(Enumerable.Range(0, distinct).Select(Url).Order(StringComparer.Ordinal), urls.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RepeatedChangesOfOneResourceCountOnceAndOverflowHappensExactlyOnce()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        access.DirtyResourceBudget = 512;
        Assert.True(access.TakeDirty().Full);

        // 148 watches changing again and again stay far below the budget (FB-21).
        for (int round = 0; round < 20; round++)
            for (int i = 0; i < 148; i++) access.MarkDirty(Url(i));
        Assert.Equal((false, 148), access.DirtyCount);

        for (int i = 148; i < 600; i++) access.MarkDirty(Url(i));
        Assert.Equal((true, 0), access.DirtyCount);
        Assert.Equal(1, access.DirtyOverflows);
        Assert.True(access.TakeDirty().Full);

        // After the consistent full reread, targeted delivery resumes with the latest change set.
        access.MarkDirty(Url(1));
        access.MarkDirty(Url(1));
        (bool full, string[] urls) = access.TakeDirty();
        Assert.False(full);
        Assert.Equal([Url(1)], urls);
        Assert.Equal(1, access.DirtyOverflows);
    }

    [Theory]
    [InlineData(0, WorkStateAccess.DirtyResourceBudgetMinimum)]
    [InlineData(31, 32)]
    [InlineData(256, 256)]
    [InlineData(4_096, 4_096)]
    [InlineData(100_000, WorkStateAccess.DirtyResourceBudgetMaximum)]
    public void DirtyBudgetIsClampedToItsVisibleRange(int value, int expected)
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.Equal(WorkStateAccess.DirtyResourceBudgetDefault, access.DirtyResourceBudget);
        access.DirtyResourceBudget = value;
        Assert.Equal(expected, access.DirtyResourceBudget);
    }

    [Fact]
    public void LoweringTheBudgetAppliesAtTheNextNewResource()
    {
        WorkStateAccess access = WorkStateAccess.For(new MemoryWorkStateStore());
        Assert.True(access.TakeDirty().Full);
        for (int i = 0; i < 100; i++) access.MarkDirty(Url(i));
        access.DirtyResourceBudget = 32;
        access.MarkDirty(Url(5)); // already tracked: no overflow
        Assert.Equal((false, 100), access.DirtyCount);
        access.MarkDirty(Url(100));
        Assert.Equal((true, 0), access.DirtyCount);
    }

    // P-075 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FullQueueReturnsToNormalPaceAfterTheQuietPeriodInOrder()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(60));
        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1); // 1 s cooldown, recovery pace starts
        backlog.Start(100);

        for (int second = 1; second < 60; second++)
        {
            backlog.Clock.Advance(TimeSpan.FromSeconds(1));
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"one send per second under recovery (t={second})");
        }
        Assert.True(backlog.Host.Recovering);

        // The first admissible send after 60 error-free seconds normalizes the host: the rest follow without spacing.
        backlog.Clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => backlog.Sends.Count == 100, "the waiting queue to drain at normal pace");
        await backlog.CompleteAsync();
        (int Index, TimeSpan At)[] sends = backlog.Sends.ToArray();
        Assert.Equal(Enumerable.Range(0, 100), sends.Select(send => send.Index)); // FIFO order is kept
        Assert.Equal(Enumerable.Range(1, 60).Select(second => TimeSpan.FromSeconds(second)), sends.Take(60).Select(send => send.At));
        Assert.All(sends.Skip(60), send => Assert.Equal(TimeSpan.FromSeconds(60), send.At));
        Assert.False(backlog.Host.Recovering);
    }

    [Fact]
    public async Task NewFailureDuringRecoveryRestartsTheQuietPeriod()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(60));
        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1);
        backlog.Start(150);
        for (int second = 1; second <= 30; second++)
        {
            backlog.Clock.Advance(TimeSpan.FromSeconds(1));
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"recovery pace before the new 429 (t={second})");
        }

        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1); // a new 429 at t=30: recovery now at t=90
        for (int second = 31; second < 90; second++)
        {
            backlog.Clock.Advance(TimeSpan.FromSeconds(1));
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"recovery pace after the new 429 (t={second})");
        }
        Assert.True(backlog.Host.Recovering);
        backlog.Clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => backlog.Sends.Count == 150, "normal pace 60 s after the last failure");
        await backlog.CompleteAsync();
        Assert.All(backlog.Sends.Skip(90), send => Assert.Equal(TimeSpan.FromSeconds(90), send.At));
    }

    [Fact]
    public async Task RecoveryNeverStartsBeforeTheProviderRetryAfter()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(60));
        backlog.Policy.RecordFailure(backlog.Host, new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)), attempt: 1);
        backlog.Start(20);

        backlog.Clock.Advance(TimeSpan.FromSeconds(119));
        await Task.Delay(50);
        Assert.Empty(backlog.Sends);
        Assert.True(backlog.Host.Recovering);

        backlog.Clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => backlog.Sends.Count == 20, "the queue after the provider cooldown");
        await backlog.CompleteAsync();
        Assert.All(backlog.Sends, send => Assert.Equal(TimeSpan.FromSeconds(120), send.At));
    }

    [Fact]
    public async Task ApiHostsKeepTheirProviderSpacingAfterRecovery()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(5), uri: new Uri("https://a.4cdn.org/g/catalog.json"));
        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1);
        backlog.Start(10);
        for (int second = 1; second <= 10; second++)
        {
            backlog.Clock.Advance(TimeSpan.FromSeconds(1));
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"API spacing (t={second})");
        }
        await backlog.CompleteAsync();
        Assert.False(backlog.Host.Recovering);
        Assert.Equal(Enumerable.Range(1, 10).Select(second => TimeSpan.FromSeconds(second)), backlog.Sends.Select(send => send.At));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(900, 900)]
    [InlineData(100_000, 900)]
    public void QuietPeriodIsClampedToItsVisibleRange(int seconds, int expected)
    {
        RequestPolicyState policy = new();
        Assert.Equal(RequestPolicyState.DefaultRecoveryQuietPeriod, policy.RecoveryQuietPeriod);
        policy.RecoveryQuietPeriod = TimeSpan.FromSeconds(seconds);
        Assert.Equal(TimeSpan.FromSeconds(expected), policy.RecoveryQuietPeriod);
    }

    private sealed class Backlog
    {
        private readonly List<Task> _dispatches = new();

        internal Backlog(TimeSpan quiet, Uri? uri = null)
        {
            Policy = new RequestPolicyState(Clock, jitter: () => 0) { RecoveryQuietPeriod = quiet };
            Host = Policy.GetHost("backlog", uri ?? new Uri("https://images.example.test/a.jpg"));
        }

        internal BudgetTime Clock { get; } = new();
        internal RequestPolicyState Policy { get; }
        internal RequestPolicyState.HostState Host { get; }
        internal ConcurrentQueue<(int Index, TimeSpan At)> Sends { get; } = new();

        // Each DispatchAsync joins the FIFO synchronously, so the start order is the admission order.
        internal void Start(int count)
        {
            for (int index = 0; index < count; index++) _dispatches.Add(DispatchAsync(index));
        }

        internal Task CompleteAsync() => Task.WhenAll(_dispatches).WaitAsync(TestWait.Timeout);

        private async Task DispatchAsync(int index)
        {
            Task<HttpResponseMessage> sending = await Policy.DispatchAsync(Host, null, () =>
            {
                Sends.Enqueue((index, TimeSpan.FromTicks(Clock.GetTimestamp())));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }, static () => { }, static (_, _) => { }, CancellationToken.None, null);
            (await sending).Dispose();
        }
    }
}
