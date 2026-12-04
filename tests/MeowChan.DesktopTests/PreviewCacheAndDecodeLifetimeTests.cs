using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

/// <summary>P53-PERF-V10: shared decodes, memory admission and the lifetimes of decoded previews.</summary>
public sealed class PreviewCacheAndDecodeLifetimeTests
{
    private sealed class Preview(long bytes = 1) : IDisposable
    {
        internal long Bytes { get; } = bytes;
        internal int Disposals;
        public void Dispose() => Disposals++;
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static MediaThumbnailCache<Preview> Cache(long budget = long.MaxValue) => new(preview => preview.Bytes, 16, budget);

    // ---- P-063: one running decode per key, independent leases and cancellation ----

    [Fact]
    public async Task ParallelMissesOfOneKeyRunOneDecodeAndGetOneLeaseEach()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int decodes = 0;
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => { Interlocked.Increment(ref decodes); return decoded.Task; }, CancellationToken.None);

        Task<Preview?>[] views = { Miss(), Miss(), Miss() };
        Assert.Equal(1, inflight.Running);
        Preview result = new();
        decoded.SetResult(result);
        Preview?[] shown = await Task.WhenAll(views).WaitAsync(Wait);

        Assert.Equal(1, decodes);
        Assert.All(shown, preview => Assert.Same(result, preview));
        Assert.Equal(3, cache.LeasesOf(result));
        Assert.Equal(0, inflight.Running);
        foreach (Preview? preview in shown) cache.Release(preview!);
        Assert.Equal(0, cache.LeasesOf(result));
        Assert.Equal(0, result.Disposals); // still retained for the next view
    }

    [Fact]
    public async Task OneCancelledViewDoesNotCancelTheSharedDecodeOfTheOthers()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decodeToken = default;
        using CancellationTokenSource first = new();
        Task<Preview?> Miss(CancellationToken token) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image,
            "bytes", shared => { decodeToken = shared; return decoded.Task; }, token);

        Task<Preview?> cancelled = Miss(first.Token);
        Task<Preview?> remaining = Miss(CancellationToken.None);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled).WaitAsync(Wait);
        Assert.False(decodeToken.IsCancellationRequested);

        Preview result = new();
        decoded.SetResult(result);
        Assert.Same(result, await remaining.WaitAsync(Wait));
        Assert.Equal(1, cache.LeasesOf(result));
        cache.Release(result);
    }

    [Fact]
    public async Task TheLastCancelledViewCancelsTheDecodeAndALateBitmapIsDisposed()
    {
        MediaThumbnailCache<Preview> cache = Cache(budget: 0); // nothing is retained: the late bitmap must not leak
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decodeToken = default;
        using CancellationTokenSource a = new(), b = new();
        Task<Preview?> Miss(CancellationToken token) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image,
            "bytes", shared => { decodeToken = shared; return decoded.Task; }, token);

        Task<Preview?> first = Miss(a.Token), second = Miss(b.Token);
        a.Cancel();
        Assert.False(decodeToken.IsCancellationRequested);
        b.Cancel();
        Assert.True(decodeToken.IsCancellationRequested);
        Assert.Equal(0, inflight.Running);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first).WaitAsync(Wait);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second).WaitAsync(Wait);

        // The native decode ignored the token and still delivered a bitmap: it is freed, not kept alive by nobody.
        Preview late = new();
        decoded.SetResult(late);
        await WaitUntil(() => late.Disposals == 1);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task AViewArrivingAfterTheLastCancellationStartsAFreshDecode()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> stuck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource gone = new();
        Task<Preview?> abandoned = MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => stuck.Task, gone.Token);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned).WaitAsync(Wait);

        Preview fresh = new();
        Preview? shown = await MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => Task.FromResult<Preview?>(fresh), CancellationToken.None).WaitAsync(Wait);
        Assert.Same(fresh, shown);
        cache.Release(fresh);
        stuck.SetResult(null);
    }

    [Fact]
    public async Task AnOversizedSharedDecodeIsLeasedToEveryViewAndDisposedByTheLastRelease()
    {
        MediaThumbnailCache<Preview> cache = Cache(budget: 4);
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => decoded.Task, CancellationToken.None);
        Task<Preview?> a = Miss(), b = Miss();
        Preview large = new(bytes: 100);
        decoded.SetResult(large);
        await Task.WhenAll(a, b).WaitAsync(Wait);

        Assert.Equal(0, cache.Count);
        Assert.Equal(2, cache.LeasesOf(large));
        cache.Release(large);
        Assert.Equal(0, large.Disposals);
        cache.Release(large);
        Assert.Equal(1, large.Disposals);
    }

    [Fact]
    public async Task AFailedSharedDecodeReachesEveryWaitingView()
    {
        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        TaskCompletionSource<Preview?> decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Preview?> Miss() => MediaTileThumbnails.KeepGatedAsync(cache, inflight, null, ThumbnailDecodePriority.Image, "bytes",
            _ => decoded.Task, CancellationToken.None);
        Task<Preview?> a = Miss(), b = Miss();
        decoded.SetException(new InvalidDataException("broken"));
        await Assert.ThrowsAsync<InvalidDataException>(() => a).WaitAsync(Wait);
        await Assert.ThrowsAsync<InvalidDataException>(() => b).WaitAsync(Wait);
        Assert.Equal(0, inflight.Running);
    }

    [Fact]
    public async Task AVisibleViewJoiningAQueuedPrefetchMovesTheSharedDecodeAheadOfOtherPrefetches()
    {
        ThumbnailDecodeGate gate = new(1);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task busy = gate.RunAsync(ThumbnailDecodePriority.Image, async () => { entered.SetResult(); await hold.Task; return 0; }, CancellationToken.None);
        await entered.Task.WaitAsync(Wait);

        MediaThumbnailCache<Preview> cache = Cache();
        ThumbnailInflight<Preview> inflight = new(cache);
        List<string> order = new();
        Task<Preview?> Load(string key, ThumbnailDecodePriority priority) => MediaTileThumbnails.KeepGatedAsync(cache, inflight, gate, priority, key,
            _ => { lock (order) order.Add(key); return Task.FromResult<Preview?>(new()); }, CancellationToken.None);

        Task<Preview?> other = Load("other", ThumbnailDecodePriority.Prefetch);
        Task<Preview?> prefetch = Load("shared", ThumbnailDecodePriority.Prefetch);
        Task<Preview?> visible = Load("shared", ThumbnailDecodePriority.Image);
        hold.SetResult();
        await Task.WhenAll(busy, other, prefetch, visible).WaitAsync(Wait);

        Assert.Equal(new[] { "shared", "other" }, order);
        Assert.Same(prefetch.Result, visible.Result);
    }

    [Fact]
    public async Task MemoryAdmissionRunsDecodesTogetherOnlyWhileTheirBuffersFitTheBudget()
    {
        PixelDecodeAdmission admission = new(100);
        IDisposable first = await admission.AcquireAsync(60, CancellationToken.None);
        Task<IDisposable> second = admission.AcquireAsync(60, CancellationToken.None);
        Task<IDisposable> small = admission.AcquireAsync(10, CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.False(small.IsCompleted); // arrival order: a small decode does not overtake a waiting large one
        first.Dispose();
        using IDisposable s = await second.WaitAsync(Wait);
        using IDisposable t = await small.WaitAsync(Wait);
        Assert.Equal(70, admission.BytesInUse);
    }

    [Fact]
    public async Task ADecodeLargerThanTheWholeBudgetRunsAloneAndCancellationLeavesTheQueue()
    {
        PixelDecodeAdmission admission = new(100);
        IDisposable huge = await admission.AcquireAsync(1_000, CancellationToken.None);
        Assert.Equal(100, admission.BytesInUse);
        using CancellationTokenSource cancel = new();
        Task<IDisposable> blocked = admission.AcquireAsync(50, cancel.Token);
        Task<IDisposable> next = admission.AcquireAsync(20, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked).WaitAsync(Wait);
        Assert.Equal(1, admission.Waiting);
        huge.Dispose();
        huge.Dispose(); // a second dispose returns nothing twice
        using IDisposable granted = await next.WaitAsync(Wait);
        Assert.Equal(20, admission.BytesInUse);
    }

    [Fact]
    public async Task RaisingTheBudgetAdmitsWaitingDecodes()
    {
        PixelDecodeAdmission admission = new(50);
        using IDisposable first = await admission.AcquireAsync(40, CancellationToken.None);
        Task<IDisposable> second = admission.AcquireAsync(40, CancellationToken.None);
        Assert.False(second.IsCompleted);
        admission.BudgetBytes = 100;
        using IDisposable granted = await second.WaitAsync(Wait);
        Assert.Equal(80, admission.BytesInUse);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
