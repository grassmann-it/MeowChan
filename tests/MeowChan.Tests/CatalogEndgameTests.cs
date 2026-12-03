using System.Collections.Concurrent;
using System.Net;
using MeowChan.Boards.Base;
using MeowChan.Boards.FourChan;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Tests;

public sealed class CatalogEndgameTests
{
    private static readonly DateTimeOffset Observed = DateTimeOffset.FromUnixTimeSeconds(1700000000);

    [Theory]
    [InlineData("""[{"page":1,"threads":[{"no":123}]}]""", 1)]
    [InlineData("""[{"page":1,"threads":[{"no":999}]},{"page":2,"threads":[{"no":123},{"no":124,"sticky":1}]}]""", 2)]
    [InlineData("""[{"threads":[{"no":123}]}]""", null)]
    [InlineData("""[{"page":1,"threads":[]},{"page":3,"threads":[{"no":123}]}]""", null)]
    [InlineData("""[{"page":1,"threads":[]},{"page":2,"page":3,"threads":[{"no":123}]}]""", null)]
    public void OnlyCompleteNumberedPagesProvideAThreadPosition(string payload, int? lastPage)
    {
        ObservedCatalogPages? result = FourChanCatalogPages.Read(payload, Observed, default);
        Assert.Equal(lastPage, result?.LastPage);
        if (result != null)
        {
            Assert.Equal(Observed, result.ObservedAtUtc);
            Assert.Equal("123", Assert.Single(result.LastPageThreads));
        }
    }

    [Fact]
    public async Task AwaitedPollUsesTheConfiguredMinimumAndKeepsTimeAlreadySpentWaiting()
    {
        using TempDirectory folder = new();
        BudgetTime clock = new();
        var queue = new DownloadQueue(1, 1 << 20, timeProvider: clock) { AdaptiveRecheck = new(15, 60, 900) };
        using HttpClient client = new(new DelegateHandler((_, _) => throw new InvalidOperationException("No provider HTTP.")));
        var provider = new FourChanImageBoard(client);
        ClockedThread thread = new(provider.GetBoard(new Uri("https://boards.4chan.org/g/")), clock);
        try
        {
            thread.StartMonitoring(queue, folder.Path, TimeSpan.FromSeconds(75));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(60));
            Assert.Null(thread.GetSnapshot(default).Endgame);
            clock.Advance(TimeSpan.FromSeconds(5));
            thread.ObserveEndgame(new(10, Observed));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(1, thread.Checks);
            Assert.Equal(10, thread.GetSnapshot(default).Endgame?.LastPage);

            clock.Advance(TimeSpan.FromSeconds(10));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(2, thread.Checks);
            thread.ObserveEndgame(null);
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(135)); // Normal 120s after the second check.
            Assert.Null(thread.GetSnapshot(default).Endgame);
            Assert.Equal(2, thread.Checks);

            thread.FailNext = true;
            clock.Advance(TimeSpan.FromSeconds(120));
            await TestWait.UntilAsync(() => thread.Checks == 3);
            // This third check may already have scheduled its failed backoff. Changing the
            // catalog must never release the delay early, regardless of that interleaving.
            thread.ObserveEndgame(new(10, Observed));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(375));
            Assert.False(clock.HasTimerAt(TimeSpan.FromSeconds(150)));
        }
        finally
        {
            await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Fact]
    public async Task ExistingBoardRequestsRefreshVerifiedPositionAndClearInvalidPageEvidence()
    {
        using TestCatalogHandler transport = new();
        using HttpClient client = new(transport);
        var provider = new FourChanImageBoard(client);
        var board = (FourChanBoard)provider.GetBoard(new Uri("https://boards.4chan.org/g/"));
        BudgetTime clock = new();
        var queue = new DownloadQueue(1, 1 << 20, timeProvider: clock) { AdaptiveRecheck = new(10, 60, 900) };
        board.AttachSessionQueue(queue);
        List<ObservedCatalogPages?> observations = new();
        board.CatalogPagesChanged = observations.Add;
        try
        {
            Assert.Equal(2, (await board.GetThreadsAsync()).Count());
            Assert.Equal("123", Assert.Single(observations[0]!.LastPageThreads));
            clock.Advance(TimeSpan.FromSeconds(60));

            Assert.Equal(2, (await board.GetThreadsAsync()).Count());
            Assert.Equal("123", Assert.Single(observations[1]!.LastPageThreads));
            Assert.Equal(clock.GetUtcNow(), observations[1]!.ObservedAtUtc);

            Assert.Equal(2, (await board.GetThreadsAsync()).Count());
            Assert.Null(observations[2]);
            Assert.Equal(new DateTimeOffset?[] { null, Observed, Observed }, transport.Conditional);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task ActiveBoardObservationReachesTheSameBoardOnlyAndRetiresWithItsWatch()
    {
        using TempDirectory folder = new();
        int catalogReads = 0;
        using HttpClient client = new(new DelegateHandler((request, _) =>
        {
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/boards.json" => """{"boards":[{"board":"g","title":"Technology"}]}""",
                "/g/thread/123.json" or "/a/thread/123.json" => """{"posts":[{"no":123}]}""",
                "/g/catalog.json" => """[{"page":1,"threads":[]},{"page":2,"threads":[{"no":123}]}]""",
                _ => throw new InvalidOperationException("Unexpected source request.")
            };
            if (request.RequestUri.AbsolutePath == "/g/catalog.json") Interlocked.Increment(ref catalogReads);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }));
        var provider = new FourChanImageBoard(client);
        var queue = new DownloadQueue(1, 1 << 20) { AdaptiveRecheck = new(900, 900, 900) };
        await using var registry = new Registry([provider], queue, folder.Path, TimeSpan.FromMinutes(15), 900);
        IThread g = (await registry.AddAsync("https://boards.4chan.org/g/thread/123")).Thread!;
        IThread a = (await registry.AddAsync("https://boards.4chan.org/a/thread/123")).Thread!;
        Assert.Null(g.GetSnapshot(default).Endgame);
        IBoard watch = (await registry.AddAsync("https://boards.4chan.org/g/")).Board!;
        await TestWait.UntilAsync(() => g.GetSnapshot(default).Endgame is { LastPage: 2 });
        Assert.Null(a.GetSnapshot(default).Endgame);
        Assert.Equal(1, catalogReads);
        await registry.RemoveBoardAsync(watch).WaitAsync(TestWait.Timeout);
        Assert.Null(g.GetSnapshot(default).Endgame);
        Assert.Equal(1, catalogReads);
    }

    private sealed class ClockedThread(IBoard board, TimeProvider clock)
        : FourChanThread(board, new Uri("https://boards.4chan.org/g/thread/123"))
    {
        private int _checks;
        internal int Checks => Volatile.Read(ref _checks);
        internal volatile bool FailNext;

        public override Task checkThreadAsync(DownloadQueue queue, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _checks);
            return FailNext ? Task.FromException(new IOException("Controlled check failure.")) : Task.CompletedTask;
        }

        protected override Task WaitForNextCheckAsync(TimeSpan interval, CancellationToken cancellationToken)
            => Task.Delay(interval, clock, cancellationToken);
    }

    private sealed class TestCatalogHandler : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<DateTimeOffset?> Conditional = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/boards.json") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"boards":[{"board":"g","title":"Technology"}]}""") });

            Assert.Equal("/g/catalog.json", request.RequestUri.AbsolutePath);
            Conditional.Enqueue(request.Headers.IfModifiedSince);
            if (Conditional.Count == 2) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Conditional.Count == 1
                    ? """[{"page":1,"threads":[{"no":987}]},{"page":2,"threads":[{"no":123}]}]"""
                    : """[{"page":1,"threads":[{"no":123}]},{"threads":[{"no":987}]}]""")
            };
            response.Content.Headers.LastModified = Observed;
            return Task.FromResult(response);
        }
    }
}
