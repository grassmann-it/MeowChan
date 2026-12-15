using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class DownloadQueueHostExpiryTests
{
    private const string ThreadUrl = "https://stub.test/g/thread/134";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullQueueResumesWhileManualRetryWaitsForAdmission(bool pauseApp)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        ConcurrentQueue<string> requests = new();
        using StubImageBoard board = new((request, token) =>
        {
            token.ThrowIfCancellationRequested();
            requests.Enqueue(request.RequestUri!.AbsolutePath);
            return Task.FromResult(requests.Count == 1 ? Limited(request, 30) : Success(request));
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, 0, maxPendingDownloads: 1, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        string volume = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(directory.Path)).Volume;
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        queue.ConfigureWorkState(store);
        queue.BindWork(thread, owner);
        DownloadItem Item(string id) => new(new Uri($"https://slow.test/{id}.jpg"),
            Path.Combine(directory.Path, $"{id}.jpg"), board, thread, id);

        Assert.True(await queue.EnqueueAsync(Item("limited")));
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(clock.GetUtcNow().AddSeconds(30), queue.GetHostBackoffUntilForTests("slow.test"));
        // r129: the host may reopen before this individual automatic retry is due.
        Assert.Equal(clock.GetUtcNow().AddMinutes(1), Assert.Single(store.LoadMedia(ThreadUrl, 1)).DueAt);

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await queue.EnqueueAsync(Item("one")).WaitAsync(TestWait.Timeout));
        Assert.True(await queue.EnqueueAsync(Item("two")).WaitAsync(TestWait.Timeout));
        Assert.Equal(2, queue.GetThreadCounts([thread])[thread].Queued);
        Assert.Equal(1, queue.RequestMediaRetry(thread, "limited"));
        await TestWait.UntilAsync(() => queue.GetCapacitySnapshot() == (0, 1, 1),
            "The manual retry did not wait behind both admitted jobs.");

        if (pauseApp) await queue.SetPausedAsync(true);
        clock.Advance(TimeSpan.FromSeconds(24));
        Assert.Single(requests);
        clock.Advance(TimeSpan.FromSeconds(1));
        if (pauseApp)
        {
            Assert.True(queue.IsPaused);
            Assert.Equal(0, queue.GetCapacitySnapshot().Active);
            Assert.Single(requests);
            await queue.SetPausedAsync(false);
        }

        await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 4,
            "The full queue and its waiting retry did not drain after host expiry.");
        Assert.Equal(4, requests.Count);
        Assert.Equal(2, requests.Count(path => path == "/limited.jpg"));
        Assert.Contains("/one.jpg", requests);
        Assert.Contains("/two.jpg", requests);
        Assert.Equal((0, 0, 0), queue.GetCapacitySnapshot());
        Assert.All(store.LoadMedia(ThreadUrl, 1), row => Assert.Equal(MediaWorkStatus.Succeeded, row.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierHostReopensFirstAndLaterExpiryRespectsOccupiedSlot(bool holdFirst)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        AsyncStepGate first = new();
        ConcurrentQueue<string> resumed = new();
        using StubImageBoard board = new(async (request, token) =>
        {
            Uri uri = request.RequestUri!;
            if (uri.AbsolutePath == "/long.jpg") return Limited(request, 40);
            if (uri.AbsolutePath == "/short.jpg") return Limited(request, null);
            resumed.Enqueue(uri.Host);
            if (uri.Host == "short.test") await first.WaitAsync(token);
            return Success(request);
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, 0, maxPendingDownloads: 1, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        DownloadItem Item(string host, string id) => new(new Uri($"https://{host}.test/{id}.jpg"),
            Path.Combine(directory.Path, $"{id}.jpg"), board, thread, id);

        Assert.True(await queue.EnqueueAsync(Item("long", "long")));
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.True(await queue.EnqueueAsync(Item("short", "short")));
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.True(await queue.EnqueueAsync(Item("long", "later")));
        Assert.True(await queue.EnqueueAsync(Item("short", "earlier")));
        clock.Advance(TimeSpan.FromSeconds(15));
        await TestWait.UntilAsync(() => first.Waits == 1);
        Assert.Equal("short.test", Assert.Single(resumed));
        if (!holdFirst)
        {
            first.Advance();
            await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 3);
            Assert.Equal(0, queue.GetConcurrencySnapshot().Active);
        }
        clock.Advance(TimeSpan.FromSeconds(25));
        if (holdFirst)
        {
            Assert.Equal(1, queue.GetConcurrencySnapshot().Active);
            Assert.Single(resumed);
            first.Advance();
        }
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(new[] { "short.test", "long.test" }, resumed.ToArray());
    }

    [Theory]
    [InlineData(40, 45)]
    [InlineData(5, 20)]
    public async Task LaterInFlight429CanOnlyExtendExistingPause(int retryAfter, int expiresAt)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        AsyncStepGate second = new();
        int resumed = 0;
        using StubImageBoard board = new(async (request, token) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/second.jpg":
                    await second.WaitAsync(token);
                    return Limited(request, retryAfter);
                case "/first.jpg":
                    return Limited(request, 20);
                default:
                    Interlocked.Increment(ref resumed);
                    return Success(request);
            }
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(2, 0, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        DownloadItem Item(string id) => new(new Uri($"https://slow.test/{id}.jpg"),
            Path.Combine(directory.Path, $"{id}.jpg"), board, thread, id);

        DateTimeOffset start = clock.GetUtcNow();
        Assert.True(await queue.EnqueueAsync(Item("second")));
        await TestWait.UntilAsync(() => second.Waits == 1);
        Assert.True(await queue.EnqueueAsync(Item("first")));
        await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 1);
        Assert.Equal(start.AddSeconds(20), queue.GetHostBackoffUntilForTests("slow.test"));
        Assert.True(await queue.EnqueueAsync(Item("next")));
        clock.Advance(TimeSpan.FromSeconds(5));
        second.Advance();
        await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 2);
        Assert.Equal(start.AddSeconds(expiresAt), queue.GetHostBackoffUntilForTests("slow.test"));
        clock.Advance(TimeSpan.FromSeconds(expiresAt - 6));
        Assert.Equal(0, queue.GetConcurrencySnapshot().Active);
        Assert.Equal(0, Volatile.Read(ref resumed));
        clock.Advance(TimeSpan.FromSeconds(1));
        await queue.WaitForIdleAsync().WaitAsync(TestWait.Timeout);
        Assert.Equal(1, Volatile.Read(ref resumed));
    }

    private static HttpResponseMessage Limited(HttpRequestMessage request, int? seconds) =>
        new(HttpStatusCode.TooManyRequests)
        {
            RequestMessage = request,
            Headers = { RetryAfter = seconds is int delay ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(delay)) : null }
        };

    private static HttpResponseMessage Success(HttpRequestMessage request) =>
        new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(ChanImageFixture.Jpeg) };
}
