using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.Tests;

/// <summary>Carbon: the page's kept manifest views are bounded by count and estimated memory, least recently used first.</summary>
public sealed class MediaManifestCacheBudgetTests
{
    [Fact]
    public async Task TheLeastRecentlyUsedViewsLeaveBeyondTheViewBudget()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache cache = new(Opener(opens), budget: new MediaManifestBudget(3, long.MaxValue));
        foreach (string directory in new[] { "a", "b", "c" }) await cache.OpenAsync(directory);
        await cache.OpenAsync("a"); // a is now the most recently used
        await cache.OpenAsync("d"); // evicts b

        Assert.Equal(3, cache.KeptForTests.Views);
        Assert.Equal(1, cache.KeptForTests.Evictions);
        await cache.OpenAsync("a");
        await cache.OpenAsync("c");
        await cache.OpenAsync("d");
        Assert.All(new[] { "a", "c", "d" }, directory => Assert.Equal(1, opens[directory]));
        await cache.OpenAsync("b");
        Assert.Equal(2, opens["b"]);
    }

    [Fact]
    public async Task TheMemoryBudgetKeepsTheMostRecentViewsThatFit()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        long one = Snapshot("x").EstimatedBytes;
        MediaManifestCache cache = new(Opener(opens), budget: new MediaManifestBudget(100, 2 * one));
        foreach (string directory in new[] { "a", "b", "c", "d" }) await cache.OpenAsync(directory);

        Assert.Equal(2, cache.KeptForTests.Views);
        Assert.Equal(2 * one, cache.KeptForTests.Bytes);
        await cache.OpenAsync("d");
        Assert.Equal(1, opens["d"]);
        await cache.OpenAsync("a");
        Assert.Equal(2, opens["a"]);
    }

    [Fact]
    public async Task ACacheOnlyLookupUsesCompletedViewsFromTheCurrentRound()
    {
        TaskCompletionSource<MediaAssetSnapshot> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int opens = 0;
        MediaManifestCache cache = new((directory, _) =>
            Interlocked.Increment(ref opens) == 1 ? pending.Task : Task.FromResult(Snapshot(directory)));

        Assert.Null(cache.TryGetCurrent("a"));
        Assert.Equal(0, Volatile.Read(ref opens));
        Task<MediaAssetSnapshot> read = cache.OpenAsync("a");
        Assert.Null(cache.TryGetCurrent("a"));
        pending.SetResult(Snapshot("a"));
        Assert.Same(await read, cache.TryGetCurrent("a"));

        cache.Invalidate();
        Assert.Null(cache.TryGetCurrent("a"));
        Assert.Equal(1, Volatile.Read(ref opens));
        Assert.Same(await cache.OpenAsync("a"), cache.TryGetCurrent("a"));
        Assert.Equal(2, Volatile.Read(ref opens));

        cache.Clear();
        Assert.Null(cache.TryGetCurrent("a"));
    }

    [Fact]
    public async Task AViewTooLargeForTheBudgetIsReturnedButNeverRetained()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache tiny = new(Opener(opens), budget: new MediaManifestBudget(100, 1));
        Assert.NotNull(await tiny.OpenAsync("e"));
        Assert.Equal(0, tiny.KeptForTests.Views);
        Assert.Equal(0, tiny.KeptForTests.Bytes);
        Assert.NotNull(await tiny.OpenAsync("e"));
        Assert.Equal(2, opens["e"]);
    }

    [Fact]
    public async Task IndexReadsAreNeverKeptAndBudgetsFromSettingsFallBackWhenOutOfRange()
    {
        Dictionary<string, int> opens = new(StringComparer.Ordinal);
        MediaManifestCache cache = new(Opener(opens));
        for (int index = 0; index < 10; index++) await cache.ReadAsync("index-" + index);
        Assert.Equal(0, cache.KeptForTests.Views);

        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(0));
        Assert.Equal(MediaManifestBudget.Default, MediaManifestBudget.FromMebibytes(100_000));
        Assert.Equal(16L * 1024 * 1024, MediaManifestBudget.FromMebibytes(16).MaximumBytes);
    }

    [Fact]
    public async Task FailedAndCancelledReadsAreNotCachedAndLaterCallsRetry()
    {
        Dictionary<string, int> attempts = new(StringComparer.Ordinal);
        MediaManifestCache cache = new((directory, _) =>
        {
            int count;
            lock (attempts) count = attempts[directory] = attempts.GetValueOrDefault(directory) + 1;
            if (directory == "a" && count == 1) return Task.FromException<MediaAssetSnapshot>(new IOException("Transient failure"));
            if (directory == "a" && count == 2) return Task.FromException<MediaAssetSnapshot>(new OperationCanceledException("Transient cancel"));
            if (directory == "b" && count == 1) return Task.FromException<MediaAssetSnapshot>(new IOException("Index retry failure"));
            return Task.FromResult(Snapshot(directory));
        });

        await Assert.ThrowsAsync<IOException>(() => cache.OpenAsync("a"));
        Assert.Equal((0, 0L, 0L), cache.KeptForTests);

        await Assert.ThrowsAsync<OperationCanceledException>(() => cache.OpenAsync("a"));
        Assert.Equal((0, 0L, 0L), cache.KeptForTests);

        await Assert.ThrowsAsync<IOException>(() => cache.OpenAsync("b"));
        Assert.Equal((0, 0L, 0L), cache.KeptForTests);
        MediaManifestRead indexRead = await cache.ReadAsync("b");
        Assert.Equal("generation-b", indexRead.Snapshot.Generation);
        Assert.Equal((0, 0L, 0L), cache.KeptForTests);
        Assert.Equal(2, attempts["b"]);

        MediaAssetSnapshot loaded = await cache.OpenAsync("a");
        Assert.Equal("generation-a", loaded.Generation);
        Assert.Equal((1, loaded.EstimatedBytes, 0L), cache.KeptForTests);
        Assert.Equal(3, attempts["a"]);

        MediaAssetSnapshot cached = await cache.OpenAsync("a");
        Assert.Same(loaded, cached);
        Assert.Equal(3, attempts["a"]);
    }

    [Fact]
    public async Task ConcurrentCallersObserveInFlightFailureAndSubsequentCallRetries()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaAssetSnapshot> firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        MediaManifestCache cache = new((directory, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                started.TrySetResult();
                return firstRead.Task;
            }
            return Task.FromResult(Snapshot(directory));
        });

        Task<MediaAssetSnapshot> first = cache.OpenAsync("a");
        Task<MediaAssetSnapshot> second = cache.OpenAsync("a");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref attempts));

        firstRead.SetException(new IOException("Transient failure"));
        await Assert.ThrowsAsync<IOException>(() => first);
        await Assert.ThrowsAsync<IOException>(() => second);
        Assert.Equal((0, 0L, 0L), cache.KeptForTests);

        MediaAssetSnapshot recovered = await cache.OpenAsync("a");
        Assert.Equal("generation-a", recovered.Generation);
        Assert.Equal(2, Volatile.Read(ref attempts));
        Assert.Equal((1, recovered.EstimatedBytes, 0L), cache.KeptForTests);
    }

    [Fact]
    public async Task LateFailureOfClearedReadDoesNotEvictReplacementSlot()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<MediaAssetSnapshot> firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        MediaManifestCache cache = new((directory, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                started.TrySetResult();
                return firstRead.Task;
            }
            return Task.FromResult(Snapshot(directory));
        });

        Task<MediaAssetSnapshot> first = cache.OpenAsync("a");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cache.Clear();

        MediaAssetSnapshot replacement = await cache.OpenAsync("a");
        Assert.Equal("generation-a", replacement.Generation);
        Assert.Equal((1, replacement.EstimatedBytes, 0L), cache.KeptForTests);

        firstRead.SetException(new IOException("Stale failure"));
        await Assert.ThrowsAsync<IOException>(() => first);

        Assert.Equal((1, replacement.EstimatedBytes, 0L), cache.KeptForTests);
        MediaAssetSnapshot reused = await cache.OpenAsync("a");
        Assert.Same(replacement, reused);
        Assert.Equal(2, Volatile.Read(ref attempts));
    }

    private static Func<string, CancellationToken, Task<MediaAssetSnapshot>> Opener(Dictionary<string, int> opens) => (directory, _) =>
    {
        lock (opens) opens[directory] = opens.GetValueOrDefault(directory) + 1;
        return Task.FromResult(Snapshot(directory));
    };

    private static MediaAssetSnapshot Snapshot(string directory) =>
        new(directory, MediaManifestStatus.Available, 4, "generation-" + directory, Array.Empty<MediaAssetReference>());
}
