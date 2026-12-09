using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Boards.Base;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.FolderSources;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

/// <summary>P53-PERF-V3: dirty-resource budget (P-072), host recovery under backlog (P-075) and the background profile (P-096).</summary>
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
            await backlog.AdvanceToAdmissionAsync(second);
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"one send per second under recovery (t={second})");
        }
        Assert.True(backlog.Host.Recovering);

        // The first admissible send after 60 error-free seconds normalizes the host: the rest follow without spacing.
        await backlog.AdvanceToAdmissionAsync(60);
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
        Assert.True(backlog.Host.Recovering);
        Assert.Equal(TimeSpan.FromSeconds(60).Ticks, backlog.Host.RecoveredAt);
        backlog.Start(150);
        for (int second = 1; second <= 30; second++)
        {
            await backlog.AdvanceToAdmissionAsync(second);
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"recovery pace before the new 429 (t={second})");
        }

        // The second failure wakes a head already waiting for t=31. Its old timer cannot drive the next step.
        await backlog.Clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(31));
        int timersBeforeFailure = backlog.Clock.TimerCount;
        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1); // a new 429 at t=30: recovery now at t=90
        Assert.True(backlog.Host.Recovering);
        Assert.Equal(TimeSpan.FromSeconds(31).Ticks, backlog.Host.CooldownUntil);
        Assert.Equal(TimeSpan.FromSeconds(90).Ticks, backlog.Host.RecoveredAt);
        for (int second = 31; second < 90; second++)
        {
            await backlog.AdvanceToAdmissionAsync(second, timersBeforeFailure);
            await TestWait.UntilAsync(() => backlog.Sends.Count == second, $"recovery pace after the new 429 (t={second})");
        }
        Assert.True(backlog.Host.Recovering);
        await backlog.AdvanceToAdmissionAsync(90, timersBeforeFailure);
        await TestWait.UntilAsync(() => backlog.Sends.Count == 150, "normal pace 60 s after the last failure");
        await backlog.CompleteAsync();
        (int Index, TimeSpan At)[] sends = backlog.Sends.ToArray();
        Assert.Equal(Enumerable.Range(0, 150), sends.Select(send => send.Index));
        Assert.Equal(Enumerable.Range(1, 89).Select(second => TimeSpan.FromSeconds(second)), sends.Take(89).Select(send => send.At));
        Assert.All(sends.Skip(89), send => Assert.Equal(TimeSpan.FromSeconds(90), send.At));
        Assert.False(backlog.Host.Recovering);
    }

    [Fact]
    public async Task RecoveryNeverStartsBeforeTheProviderRetryAfter()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(60));
        backlog.Policy.RecordFailure(backlog.Host, new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)), attempt: 1);
        backlog.Start(20);

        await backlog.Clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(120));
        backlog.Clock.Advance(TimeSpan.FromSeconds(119));
        Assert.True(backlog.Clock.HasTimerAt(TimeSpan.FromSeconds(120)));
        Assert.Empty(backlog.Sends);
        Assert.True(backlog.Host.Recovering);
        Assert.Equal(TimeSpan.FromSeconds(120).Ticks, backlog.Host.RecoveredAt);

        await backlog.AdvanceToAdmissionAsync(120);
        await TestWait.UntilAsync(() => backlog.Sends.Count == 20, "the queue after the provider cooldown");
        await backlog.CompleteAsync();
        Assert.All(backlog.Sends, send => Assert.Equal(TimeSpan.FromSeconds(120), send.At));
        Assert.False(backlog.Host.Recovering);
    }

    [Fact]
    public async Task ApiHostsKeepTheirProviderSpacingAfterRecovery()
    {
        Backlog backlog = new(quiet: TimeSpan.FromSeconds(5), uri: new Uri("https://a.4cdn.org/g/catalog.json"));
        backlog.Policy.RecordFailure(backlog.Host, null, attempt: 1);
        backlog.Start(10);
        for (int second = 1; second <= 10; second++)
        {
            await backlog.AdvanceToAdmissionAsync(second);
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

    // P-096 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(60, 30, 1.0, 90)]
    [InlineData(60, 30, 0.5, 75)]
    [InlineData(60, 30, 0.0, 60)]
    [InlineData(880, 30, 1.0, 900)] // never beyond the configured maximum
    [InlineData(900, 30, 1.0, 900)] // already at the maximum: unchanged
    [InlineData(60, 0, 1.0, 60)]    // default: no jitter
    [InlineData(60, 30, 7.0, 90)]   // samples outside [0, 1] are clamped
    [InlineData(60, 30, -3.0, 60)]
    public void FollowUpJitterIsPositiveAndBoundedByTheMaximumInterval(int interval, int jitter, double sample, int expected)
    {
        AdaptiveRecheckSettings settings = new(10, 60, 900) { FollowUpJitter = TimeSpan.FromSeconds(jitter), JitterSample = () => sample };
        Assert.Equal(TimeSpan.FromSeconds(expected), settings.WithFollowUpJitter(TimeSpan.FromSeconds(interval)));
    }

    [Fact]
    public void FollowUpJitterIsClampedAndDoesNotResetTheLearnedInterval()
    {
        AdaptiveRecheckSettings plain = new(10, 60, 900);
        AdaptiveRecheckSettings jittered = plain with { FollowUpJitter = TimeSpan.FromSeconds(30) };
        Assert.Equal(plain, jittered); // the policy identity ignores the jitter
        Assert.Equal(plain.GetHashCode(), jittered.GetHashCode());
        Assert.NotEqual(plain, new AdaptiveRecheckSettings(10, 60, 600));
        Assert.Equal(TimeSpan.FromSeconds(AdaptiveRecheckSettings.FollowUpJitterMaximumSeconds),
            new AdaptiveRecheckSettings(10, 60, 900) { FollowUpJitter = TimeSpan.FromHours(1) }.FollowUpJitter);
        Assert.Equal(TimeSpan.Zero, new AdaptiveRecheckSettings(10, 60, 900) { FollowUpJitter = TimeSpan.FromSeconds(-5) }.FollowUpJitter);
    }

    [Fact]
    public async Task AutomaticFollowUpChecksAreJitteredWithoutChangingRequests()
    {
        using TempDirectory directory = new();
        int checks = 0;
        using DelegateHandler handler = new((request, _) =>
        {
            if (Interlocked.Increment(ref checks) != 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"posts":[{"no":123}]}""") });
        });
        using StubImageBoard provider = new(handler);
        await using DownloadQueue queue = new(1, 1024 * 1024)
        {
            AdaptiveRecheck = new(10, 60, 900) { FollowUpJitter = TimeSpan.FromSeconds(30), JitterSample = () => 1.0 }
        };
        JitterClockedThread thread = new(provider.Board);
        try
        {
            thread.StartMonitoring(queue, directory.Path, TimeSpan.FromSeconds(75));
            // The learned sequence 60, 120, 240, 480, 900 keeps its shape; the extra wait stops at the 900 s maximum.
            int[] expected = [90, 150, 270, 510, 900];
            for (int index = 0; index < expected.Length; index++)
            {
                await TestWait.UntilAsync(() => thread.Clock.Waits > index);
                Assert.Equal(TimeSpan.FromSeconds(expected[index]), thread.Intervals.Last());
                Assert.Equal(index + 1, Volatile.Read(ref checks)); // one request per check, nothing extra
                if (index < expected.Length - 1) thread.Clock.Advance();
            }
        }
        finally
        {
            await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task BackgroundProfileDefersOnlyTheBackgroundPassAndCatchesUpOnLeaving()
    {
        using TempDirectory temp = new();
        string profile = Path.Combine(temp.Path, "profile"), media = Path.Combine(temp.Path, "media");
        Directory.CreateDirectory(media);
        for (int index = 0; index < 4; index++)
            File.WriteAllBytes(Path.Combine(media, index + ".png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)index]);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        FolderSourceCatalog catalog = new(profile, lease);
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-04T12:00:00Z");
        FolderSourceRoot root = catalog.AddRoot(media, "Tray", true, now);
        catalog.ApplyScan(root.Id, FolderSourceScanner.Scan(root.Path, root.IncludeSubfolders, 1_000, [profile]), now);
        await using FolderSourceHasher hasher = new(catalog) { Parallelism = 2 };

        hasher.BackgroundDeferred = true;
        hasher.StartBackground();
        await TestWait.UntilAsync(() => hasher.BackgroundDeferrals > 0, "the background pass to wait for the profile");
        await Task.Delay(200);
        Assert.All(catalog.Read().Items, item => Assert.Equal(FolderSourceItemState.Seen, item.State));
        Assert.False(hasher.Status.Paused); // not the user's pause

        // Opening a medium still hashes at once.
        FolderSourceItem opened = catalog.Read().Items.OrderBy(item => item.RelativePath, StringComparer.Ordinal).First();
        Assert.Equal(FolderSourceHashOutcome.Hashed, (await hasher.HashAsync(opened.Id, FolderSourceHashPriority.View)).Outcome);

        hasher.BackgroundDeferred = false;
        await TestWait.UntilAsync(() => catalog.Read().Items.All(item => item.State == FolderSourceItemState.Hashed),
            "the deferred background pass to catch up");
        await hasher.StopBackgroundAsync();
        Assert.Equal(4, hasher.Status.HashedThisSession);
    }

    private sealed class JitterClockedThread(IBoard board) : FourChanThread(board, new Uri("https://boards.4chan.org/g/thread/123"))
    {
        internal AsyncStepGate Clock { get; } = new();
        internal ConcurrentQueue<TimeSpan> Intervals { get; } = new();

        protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
        {
            Intervals.Enqueue(interval);
            return Clock.WaitAsync(cancellationToken);
        }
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

        internal async Task AdvanceToAdmissionAsync(int second, int after = 0)
        {
            // A recorded send precedes the next FIFO head registering its admission timer.
            TimeSpan due = TimeSpan.FromSeconds(second);
            await Clock.WaitForTimerAtAsync(due, after);
            Clock.Advance(due - TimeSpan.FromTicks(Clock.GetTimestamp()));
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
