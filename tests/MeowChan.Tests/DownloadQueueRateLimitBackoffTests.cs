using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class DownloadQueueRateLimitBackoffTests
{
    private const long UnthrottledBandwidth = 1L << 30;
    private const string ThreadUrl = "https://stub.test/g/thread/4290";

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 10)]
    [InlineData(false, 2)]
    [InlineData(false, 12)]
    public async Task Repeated429EscalatesAcrossExpiryAndResetsAfterNetworkSuccessOrQuietPeriod(bool recoverWithSuccess, int quietMinutes)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        using StubImageBoard board = new((request, token) =>
        {
            token.ThrowIfCancellationRequested();
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/ok.jpg")
            {
                HttpResponseMessage ok = new(HttpStatusCode.OK) { RequestMessage = request };
                try
                {
                    ByteArrayContent body = new(ChanImageFixture.Jpeg);
                    try { ok.Content = body; }
                    catch { body.Dispose(); throw; }
                    return Task.FromResult(ok);
                }
                catch { ok.Dispose(); throw; }
            }
            HttpResponseMessage response = new(HttpStatusCode.TooManyRequests) { RequestMessage = request };
            try
            {
                if (path == "/provider.jpg")
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, UnthrottledBandwidth, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        queue.UpdateHostBackoffSettings(25, 65, quietMinutes);
        DateTimeOffset start = clock.GetUtcNow();
        DownloadItem Item(string id) => new(new Uri($"https://burst.test/{id}.jpg"),
            Path.Combine(directory.Path, $"{id}.jpg"), board, thread, id);

        async Task<DateTimeOffset> ExpectBackoff(string id, DateTimeOffset sentAt, int seconds)
        {
            DateTimeOffset until = sentAt.AddSeconds(seconds);
            Assert.True(await queue.EnqueueAsync(Item(id)));
            await TestWait.UntilAsync(() => queue.GetHostBackoffUntilForTests("burst.test") == until,
                $"Expected {seconds}s backoff for {id}.");
            await clock.WaitForTimerAtAsync(until - start);
            return until;
        }

        try
        {
            DateTimeOffset until = await ExpectBackoff("first", start, 25);
            foreach ((string id, int expected) in new[] { ("second", 50), ("capped", 65), ("provider", 90) })
            {
                clock.Advance(until - clock.GetUtcNow());
                until = await ExpectBackoff(id, until, expected);
            }

            if (recoverWithSuccess)
            {
                clock.Advance(until - clock.GetUtcNow());
                Assert.True(await queue.EnqueueAsync(Item("ok")));
                await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 5,
                    "The post-cooldown network transfer did not finish.");
                Assert.True(File.Exists(Item("ok").DestinationPath));
            }
            else
            {
                clock.Advance(until - clock.GetUtcNow());
                DateTimeOffset forgetAt = until.AddMinutes(quietMinutes);
                await clock.WaitForTimerAtAsync(forgetAt - start);
                DateTimeOffset beforeReset = forgetAt.AddSeconds(-1);
                clock.Advance(beforeReset - clock.GetUtcNow());
                until = await ExpectBackoff("still-escalating", beforeReset, 65);

                clock.Advance(until - clock.GetUtcNow());
                forgetAt = until.AddMinutes(quietMinutes);
                await clock.WaitForTimerAtAsync(forgetAt - start);
                clock.Advance(forgetAt - clock.GetUtcNow());
            }
            await ExpectBackoff("reset", clock.GetUtcNow(), 25);
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    public async Task MarkedBrowserChallengeNeedsInterventionAndOnlyExplicit429PausesNextJob(HttpStatusCode status, bool hasRetryAfter)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        TimeSpan delay = TimeSpan.FromSeconds(90);
        DateTimeOffset retryAt = clock.GetUtcNow() + delay;
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true,
            Source = ThreadSourceStateValue.Archived
        });
        int requests = 0;
        using StubImageBoard board = new((request, token) =>
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref requests);
            bool challenged = request.RequestUri!.AbsolutePath == "/challenge.jpg";
            HttpResponseMessage response = new(challenged ? status : HttpStatusCode.OK) { RequestMessage = request };
            try
            {
                ByteArrayContent body = new(ChanImageFixture.Jpeg);
                try { response.Content = body; }
                catch { body.Dispose(); throw; }
                if (challenged)
                {
                    response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                    if (hasRetryAfter) response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
                }
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(1, UnthrottledBandwidth, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        string volume = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(directory.Path)).Volume;
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        queue.ConfigureWorkState(store);
        try
        {
            queue.BindWork(thread, owner);
            string destination = Path.Combine(directory.Path, "challenge.jpg");
            Assert.True(await queue.EnqueueAsync(new DownloadItem(new Uri("https://burst.test/challenge.jpg"),
                destination, board, thread, "challenge")));
            await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 1, "The challenged job did not finish.");
            MediaWork result = Assert.Single(store.LoadMedia(ThreadUrl, 1));
            Assert.Equal(MediaWorkStatus.NeedsIntervention, result.Status);
            Assert.Equal(MediaWorkFailureReason.BrowserChallenge, result.FailureReason);
            Assert.Null(result.DueAt);
            Assert.Null(result.CommittedAssetId);
            Assert.Equal(hasRetryAfter ? retryAt : (DateTimeOffset?)null, queue.GetHostBackoffUntilForTests("burst.test"));
            Assert.False(File.Exists(destination));
            Assert.Equal(1, Volatile.Read(ref requests));

            if (hasRetryAfter)
            {
                clock.Advance(delay - TimeSpan.FromSeconds(1));
                string nextDestination = Path.Combine(directory.Path, "next.jpg");
                Assert.True(await queue.EnqueueAsync(new DownloadItem(new Uri("https://burst.test/next.jpg"),
                    nextDestination, board, thread, "next")));
                await clock.WaitForTimerAtAsync(delay);
                Assert.Equal(1, Volatile.Read(ref requests));
                Assert.False(File.Exists(nextDestination));

                clock.Advance(TimeSpan.FromSeconds(1));
                await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished == 2, "The next job did not finish after Retry-After.");
                Assert.Equal(2, Volatile.Read(ref requests));
                Assert.True(File.Exists(nextDestination));
                Assert.False(File.Exists(destination));
            }
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Theory]
    [InlineData(30, 60)]
    [InlineData(90, 90)]
    public async Task Http429RespectsRetryAfterAndBacksOffOnlyTheRateLimitedHost(int retryAfterSeconds, int jobDelaySeconds)
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        MemoryWorkStateStore store = new();
        WorkResource owner = store.CommitIntent(new WorkResource
        {
            Url = ThreadUrl, OutputRoot = directory.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true
        });
        int slowFirstCalls = 0;
        ConcurrentQueue<string> requested = new();
        using StubImageBoard board = new((request, token) =>
        {
            token.ThrowIfCancellationRequested();
            string uri = request.RequestUri!.AbsoluteUri;
            requested.Enqueue(uri);
            if (uri.EndsWith("/slow-1.jpg", StringComparison.Ordinal) && Interlocked.Increment(ref slowFirstCalls) == 1)
            {
                HttpResponseMessage rateLimited = new(HttpStatusCode.TooManyRequests) { RequestMessage = request };
                try
                {
                    rateLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
                    return Task.FromResult(rateLimited);
                }
                catch { rateLimited.Dispose(); throw; }
            }
            HttpResponseMessage ok = new(HttpStatusCode.OK) { RequestMessage = request };
            try
            {
                ByteArrayContent content = new(ChanImageFixture.Jpeg);
                try { ok.Content = content; }
                catch { content.Dispose(); throw; }
                return Task.FromResult(ok);
            }
            catch { ok.Dispose(); throw; }
        });

        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(2, UnthrottledBandwidth, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        string volume = Assert.IsType<DownloadRootBinding>(DownloadRootBinding.Capture(directory.Path)).Volume;
        queue.TargetGate.VolumeOverride = _ => volume;
        queue.TargetGate.MeasureOverride = (_, _) => Task.FromResult<long?>(long.MaxValue);
        TaskCompletionSource<DateTimeOffset?> cooldownAtCommit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.ConfigureWorkState(new ObservedStore(store, () =>
            cooldownAtCommit.TrySetResult(queue.GetHostBackoffUntilForTests("slow.test"))));
        try
        {
            queue.BindWork(thread, owner);
            DateTimeOffset start = clock.GetUtcNow();

            // First item hits slow.test and receives HTTP 429 with Retry-After.
            DownloadItem slow1 = new(new Uri("https://slow.test/media/slow-1.jpg"),
                Path.Combine(directory.Path, "slow-1.jpg"), board, thread, "slow-1");
            Assert.True(await queue.EnqueueAsync(slow1));
            Assert.Null(await cooldownAtCommit.Task.WaitAsync(TestWait.Timeout));
            await TestWait.UntilAsync(() => queue.GetHostBackoffUntilForTests("slow.test") == start.AddSeconds(retryAfterSeconds),
                "Host backoff for slow.test was not recorded from Retry-After.");

            MediaWork slow1Work = Assert.Single(store.LoadMedia(ThreadUrl, 1), row => row.MediaIdentifier == "slow-1");
            Assert.Equal(MediaWorkStatus.Waiting, slow1Work.Status);
            Assert.Equal(429, slow1Work.HttpStatus);
            Assert.Equal(start.AddSeconds(jobDelaySeconds), slow1Work.DueAt);

            // While slow.test is backed off, another job on slow.test waits, while fast.test downloads immediately.
            DownloadItem slow2 = new(new Uri("https://slow.test/media/slow-2.jpg"),
                Path.Combine(directory.Path, "slow-2.jpg"), board, thread, "slow-2");
            DownloadItem fast = new(new Uri("https://fast.test/media/fast-1.jpg"),
                Path.Combine(directory.Path, "fast-1.jpg"), board, thread, "fast-1");
            Assert.True(await queue.EnqueueAsync(slow2));
            Assert.True(await queue.EnqueueAsync(fast));

            await TestWait.UntilAsync(() => File.Exists(fast.DestinationPath), "Unrelated host fast.test should not be blocked by slow.test 429.");
            Assert.DoesNotContain("https://slow.test/media/slow-2.jpg", requested);
            Assert.False(File.Exists(slow2.DestinationPath));

            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(retryAfterSeconds));
            clock.Advance(TimeSpan.FromSeconds(retryAfterSeconds));
            await TestWait.UntilAsync(() => File.Exists(slow2.DestinationPath),
                "The other slow.test item did not resume after the host cooldown.");
            if (jobDelaySeconds > retryAfterSeconds)
            {
                Assert.False(File.Exists(slow1.DestinationPath));
                await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(jobDelaySeconds));
                clock.Advance(TimeSpan.FromSeconds(jobDelaySeconds - retryAfterSeconds));
            }
            await TestWait.UntilAsync(() => File.Exists(slow1.DestinationPath),
                "The retry did not resume after its job delay.");
            Assert.Null(queue.GetHostBackoffUntilForTests("slow.test"));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }

    [Fact]
    public async Task EarlierInFlightSuccessDoesNotEndActiveRetryAfter()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        TaskCompletionSource earlyStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseEarly = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int laterRequests = 0;
        using StubImageBoard board = new(async (request, token) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/early.jpg":
                    earlyStarted.TrySetResult();
                    await releaseEarly.Task.WaitAsync(token);
                    break;
                case "/limited.jpg":
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        RequestMessage = request,
                        Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)) }
                    };
                case "/later.jpg":
                    Interlocked.Increment(ref laterRequests);
                    break;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request, Content = new ByteArrayContent(ChanImageFixture.Jpeg)
            };
        });

        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(2, UnthrottledBandwidth, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        DownloadItem Item(string id) => new(new Uri($"https://burst.test/{id}.jpg"),
            Path.Combine(directory.Path, $"{id}.jpg"), board, thread, id);

        try
        {
            DateTimeOffset retryAt = clock.GetUtcNow().AddSeconds(30);
            DownloadItem early = Item("early");
            DownloadItem later = Item("later");
            Assert.True(await queue.EnqueueAsync(early));
            await earlyStarted.Task.WaitAsync(TestWait.Timeout);
            Assert.True(await queue.EnqueueAsync(Item("limited")));
            await TestWait.UntilAsync(() => queue.GetHostBackoffUntilForTests("burst.test") == retryAt,
                "The HTTP 429 cooldown was not installed.");
            Assert.True(await queue.EnqueueAsync(later));
            releaseEarly.TrySetResult();
            await TestWait.UntilAsync(() => queue.GetMemoryTrimProgress().Finished >= 2,
                "The rate-limited and early successful workers did not finish.");

            Assert.True(File.Exists(early.DestinationPath));
            Assert.Equal(retryAt, queue.GetHostBackoffUntilForTests("burst.test"));
            Assert.Equal(0, Volatile.Read(ref laterRequests));

            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(30));
            clock.Advance(TimeSpan.FromSeconds(30));
            await TestWait.UntilAsync(() => File.Exists(later.DestinationPath),
                "The remaining request did not start after Retry-After expired.");
            Assert.Equal(1, Volatile.Read(ref laterRequests));
        }
        finally
        {
            releaseEarly.TrySetResult();
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    private sealed class ObservedStore(MemoryWorkStateStore inner, Action beforeRateLimitCommit) : IWorkStateStore
    {
        public IReadOnlyList<WorkResource> LoadResources() => inner.LoadResources();
        public IReadOnlyList<MediaWork> LoadMedia(string url, long generation) => inner.LoadMedia(url, generation);
        public WorkResource CommitIntent(WorkResource resource) => inner.CommitIntent(resource);
        public WorkResource? CommitState(WorkResource resource) => inner.CommitState(resource);
        public WorkResource? CommitEnd(string url, long generation, ThreadSourceStateValue source, DateTimeOffset at, string? snapshot = null)
            => inner.CommitEnd(url, generation, source, at, snapshot);
        public bool CommitMedia(MediaWork media)
        {
            if (media.HttpStatus == 429) beforeRateLimitCommit();
            return inner.CommitMedia(media);
        }
    }

    [Fact]
    public async Task Http429WithoutRetryAfterAppliesPerHostBackoffAndClearsOnSuccess()
    {
        using TempDirectory directory = new();
        BudgetTime clock = new();
        int calls = 0;
        using StubImageBoard board = new((request, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref calls) == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { RequestMessage = request });
            HttpResponseMessage ok = new(HttpStatusCode.OK) { RequestMessage = request };
            try
            {
                ByteArrayContent content = new(ChanImageFixture.Jpeg);
                try { ok.Content = content; }
                catch { content.Dispose(); throw; }
                return Task.FromResult(ok);
            }
            catch { ok.Dispose(); throw; }
        });

        ProbeThread thread = new(board.Board, new Uri(ThreadUrl));
        await using DownloadQueue queue = new(2, UnthrottledBandwidth, timeProvider: clock);
        queue.UpdateMinimumFreeSpaceBytes(0);
        try
        {
            DateTimeOffset start = clock.GetUtcNow();
            DownloadItem first = new(new Uri("https://burst.test/media/a.jpg"),
                Path.Combine(directory.Path, "a.jpg"), board, thread, "a");
            Assert.True(await queue.EnqueueAsync(first));
            await TestWait.UntilAsync(() => queue.GetHostBackoffUntilForTests("burst.test") is DateTimeOffset until && until >= start.AddSeconds(15),
                "Exponential per-host backoff was not set on standalone HTTP 429.");

            DownloadItem second = new(new Uri("https://burst.test/media/b.jpg"),
                Path.Combine(directory.Path, "b.jpg"), board, thread, "b");
            Assert.True(await queue.EnqueueAsync(second));
            Assert.Equal(1, Volatile.Read(ref calls));

            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(15));
            clock.Advance(TimeSpan.FromSeconds(16));
            await TestWait.UntilAsync(() => File.Exists(second.DestinationPath),
                "Queued item on burst.test did not resume after backoff expired.");
            Assert.Null(queue.GetHostBackoffUntilForTests("burst.test"));
        }
        finally { await queue.StopAllAsync().WaitAsync(TestWait.Timeout); }
    }
}
