using System.Collections;
using System.Reflection;
using MeowChan.Downloader;
using Xunit.Abstractions;

namespace MeowChan.Tests;

public sealed class MetadataAdmissionTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ReleasingOneSlotOnlySignalsTheChosenRegisteredWaiter()
    {
        MetadataAdmission admission = new();
        using IDisposable first = await admission.AcquireAsync("held-1", DownloadPriority.Manual, default);
        using IDisposable second = await admission.AcquireAsync("held-2", DownloadPriority.Manual, default);
        using IDisposable third = await admission.AcquireAsync("held-3", DownloadPriority.Manual, default);
        using IDisposable fourth = await admission.AcquireAsync("held-4", DownloadPriority.Manual, default);
        Task<IDisposable>[] waiting = Enumerable.Range(0, 30)
            .Select(i => admission.AcquireAsync($"watch-{i}", DownloadPriority.BoardDiscovery, default)).ToArray();
        Assert.Equal((4, 30), admission.Snapshot);

        // Inspect the signals that resume registered acquires, rather than only
        // counting returned leases (a broadcast also allowed just one lease).
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var registered = (IEnumerable)typeof(MetadataAdmission).GetField("_waiting", fields)!.GetValue(admission)!;
        Task[] signals = registered.Cast<object>().Select(waiter =>
            ((TaskCompletionSource)waiter.GetType().GetProperty("Admitted")!.GetValue(waiter)!).Task).ToArray();
        Assert.Equal(30, signals.Length);
        Assert.All(signals, signal => Assert.False(signal.IsCompleted));

        first.Dispose();
        using IDisposable selected = await waiting[0].WaitAsync(TestWait.Timeout);
        Assert.Equal((4, 29), admission.Snapshot);
        Assert.Single(waiting, task => task.IsCompletedSuccessfully);
        int signaled = signals.Count(signal => signal.IsCompleted);
        Assert.Equal(1, signaled);
        output.WriteLine($"One free slot with 30 eligible registered waiters: 1 admission, {signaled} signaled continuation.");

        admission.Close();
        foreach (Task<IDisposable> unselected in waiting.Skip(1))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => unselected.WaitAsync(TestWait.Timeout));
    }

    [Fact]
    public async Task FourSourcesRunConcurrentlyButOneSourceIsSerialAndBothPrioritiesProgress()
    {
        MetadataAdmission admission = new();
        IDisposable[] held = new IDisposable[4];
        for (int i = 0; i < 4; i++) held[i] = await admission.AcquireAsync($"source{i}", DownloadPriority.Manual, default);
        Task<IDisposable> manual = admission.AcquireAsync("source0", DownloadPriority.Manual, default);
        Task<IDisposable> board = admission.AcquireAsync("source0", DownloadPriority.BoardDiscovery, default);
        Task<IDisposable> other = admission.AcquireAsync("other", DownloadPriority.Manual, default);
        Assert.Equal((4, 3), admission.Snapshot);
        held[1].Dispose();
        using IDisposable otherLease = await other.WaitAsync(TestWait.Timeout);
        Assert.False(manual.IsCompleted);
        Assert.False(board.IsCompleted);
        held[0].Dispose();
        // Both classes receive service; a continuously present manual request cannot starve board work.
        using (IDisposable boardLease = await board.WaitAsync(TestWait.Timeout)) Assert.False(manual.IsCompleted);
        using IDisposable manualLease = await manual.WaitAsync(TestWait.Timeout);
        held[2].Dispose(); held[3].Dispose();
        Assert.Equal((2, 0), admission.Snapshot);
    }

    [Fact]
    public async Task FiveHundredWatchesUseBoundedWaitersAndCancellationReleasesEverySlot()
    {
        MetadataAdmission admission = new();
        using IDisposable held = await admission.AcquireAsync("one", DownloadPriority.Manual, default);
        using CancellationTokenSource cancellation = new();
        Task<IDisposable>[] watches = Enumerable.Range(0, 500).Select(i => admission.AcquireAsync("one",
            i % 2 == 0 ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery, cancellation.Token)).ToArray();
        Assert.Equal((1, 256), admission.Snapshot);
        cancellation.Cancel();
        foreach (Task<IDisposable> watch in watches)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.WaitAsync(TestWait.Timeout));
        Assert.Equal((1, 0), admission.Snapshot);
        held.Dispose();
        Assert.Equal((0, 0), admission.Snapshot);
    }

    [Fact]
    public async Task FiveHundredMixedWatchesCompleteWithinGlobalAndPerSourceBudgets()
    {
        MetadataAdmission admission = new();
        admission.SetPaused(true);
        int active = 0;
        int peak = 0;
        int[] sourceActive = new int[8];
        int manual = 0, board = 0;
        Task[] watches = Enumerable.Range(0, 500).Select(async i =>
        {
            int source = i % sourceActive.Length;
            DownloadPriority priority = i % 3 == 0 ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery;
            using IDisposable slot = await admission.AcquireAsync($"source{source}", priority, default);
            Assert.Equal(1, Interlocked.Increment(ref sourceActive[source]));
            int current = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); }
            while (current > previous && Interlocked.CompareExchange(ref peak, current, previous) != previous);
            await Task.Yield();
            if (priority == DownloadPriority.Manual) Interlocked.Increment(ref manual); else Interlocked.Increment(ref board);
            Interlocked.Decrement(ref active);
            Interlocked.Decrement(ref sourceActive[source]);
        }).ToArray();
        Assert.Equal((0, 256), admission.Snapshot);
        Assert.All(watches, watch => Assert.False(watch.IsCompleted));
        admission.SetPaused(false);
        await Task.WhenAll(watches).WaitAsync(TestWait.Timeout);
        Assert.InRange(peak, 1, 4);
        Assert.Equal(167, manual);
        Assert.Equal(333, board);
        Assert.Equal((0, 0), admission.Snapshot);
    }

    [Fact]
    public async Task CancellationOfNextEligibleWaiterHandsItsSlotToTheNextWaiter()
    {
        MetadataAdmission admission = new();
        using CancellationTokenSource cancellation = new();
        using IDisposable held = await admission.AcquireAsync("source", DownloadPriority.Manual, default);
        Task<IDisposable> selected = admission.AcquireAsync("source", DownloadPriority.BoardDiscovery, cancellation.Token);
        Task<IDisposable> next = admission.AcquireAsync("source", DownloadPriority.Manual, default);
        Assert.Equal((1, 2), admission.Snapshot);

        // Cancellation callbacks run in reverse registration order. Release
        // while the chosen waiter is cancelled but still registered with admission.
        using CancellationTokenRegistration release = cancellation.Token.Register(held.Dispose);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selected.WaitAsync(TestWait.Timeout));
        using IDisposable admitted = await next.WaitAsync(TestWait.Timeout);
        Assert.Equal((1, 0), admission.Snapshot);
        admitted.Dispose();
        Assert.Equal((0, 0), admission.Snapshot);
    }

    [Fact]
    public async Task CloseWhilePausedEndsAllFiveHundredRegisteredAndOverflowWatches()
    {
        MetadataAdmission admission = new();
        using IDisposable held = await admission.AcquireAsync("held", DownloadPriority.Manual, default);
        admission.SetPaused(true);
        Task<IDisposable>[] waiting = Enumerable.Range(0, 500)
            .Select(i => admission.AcquireAsync($"watch-{i % 8}",
                i % 2 == 0 ? DownloadPriority.Manual : DownloadPriority.BoardDiscovery, default)).ToArray();
        Assert.Equal((1, 256), admission.Snapshot);

        admission.Close();
        admission.SetPaused(false);
        foreach (Task<IDisposable> watch in waiting)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watch.WaitAsync(TestWait.Timeout));
        Assert.Equal((1, 0), admission.Snapshot);
        held.Dispose();
        Assert.Equal((0, 0), admission.Snapshot);
    }

    [Fact]
    public async Task PauseKeepsAlreadyWaitingMetadataOutOfFreedSlotsUntilResume()
    {
        await using DownloadQueue queue = new(1, 1024);
        using IDisposable held = await queue.AcquireMetadataAsync("one", DownloadPriority.Manual);
        Task<IDisposable> pending = queue.AcquireMetadataAsync("one", DownloadPriority.BoardDiscovery);
        await queue.SetPausedAsync(true);
        held.Dispose();
        Assert.Equal((0, 1), queue.GetMetadataCapacitySnapshot());
        Assert.False(pending.IsCompleted);
        await queue.SetPausedAsync(false);
        using IDisposable next = await pending.WaitAsync(TestWait.Timeout);
        await queue.StopAllAsync();
    }

    [Fact]
    public async Task StopClosesPendingAndFutureMetadataCalls()
    {
        await using DownloadQueue queue = new(1, 1024);
        using IDisposable held = await queue.AcquireMetadataAsync("one", DownloadPriority.Manual);
        Task<IDisposable> pending = queue.AcquireMetadataAsync("one", DownloadPriority.BoardDiscovery);
        await queue.StopAllAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.AcquireMetadataAsync("two", DownloadPriority.Manual));
    }
}
