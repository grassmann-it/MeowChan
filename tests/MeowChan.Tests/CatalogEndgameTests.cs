using System.Collections.Concurrent;
using System.Net;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Boards.FourChan;
using MeowChan.Boards.EightKun;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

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
        ObservedCatalogPages? result = NumberedCatalogPages.Read(payload, Observed, default);
        Assert.Equal(lastPage, result?.LastPage);
        if (result != null)
        {
            Assert.Equal(Observed, result.ObservedAtUtc);
            Assert.Equal("123", Assert.Single(result.LastPageThreads));
        }
    }

    [Theory]
    [InlineData("4chan", "https://boards.4chan.org/g/", "https://a.4cdn.org/g/catalog.json")]
    [InlineData("8kun", "https://8kun.top/g/", "https://8kun.top/g/catalog.json")]
    [InlineData("8kun", "https://8kun.top/a/", null)]
    [InlineData("8kun", "https://8kun.top/g/?other=1", null)]
    [InlineData("8kun", "https://boards.4chan.org/g/", null)]
    [InlineData("vichan", "https://8kun.top/g/", null)]
    [InlineData("jschan", "https://8kun.top/g/", null)]
    public void OnlyTheKnownSourceAndItsExactCanonicalBoardIdentifyTheNumberedCatalog(string source, string board, string? endpoint)
        => Assert.Equal(endpoint, CatalogEndgameSource.CatalogEndpoint(source, "g", new Uri(board))?.AbsoluteUri);

    [Fact]
    public async Task AwaitedPollUsesTheConfiguredMinimumAndKeepsTimeAlreadySpentWaiting()
    {
        using TempDirectory folder = new();
        BudgetTime clock = new();
        DateTimeOffset started = clock.GetUtcNow();
        await using var queue = new DownloadQueue(1, 1 << 20, timeProvider: clock) { AdaptiveRecheck = new(15, 60, 900) };
        using DelegateHandler transport = new((_, _) => throw new InvalidOperationException("No provider HTTP."));
        using HttpClient client = new(transport, disposeHandler: false);
        var provider = new FourChanImageBoard(client);
        ClockedThread thread = new(provider.GetBoard(new Uri("https://boards.4chan.org/g/")), clock);
        try
        {
            thread.StartMonitoring(queue, folder.Path, TimeSpan.FromSeconds(75));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(60));
            Assert.Null(thread.GetSnapshot(default).Endgame);
            Assert.Equal(started + TimeSpan.FromSeconds(60), thread.NextCheckAtUtc);
            Assert.Equal(thread.NextCheckAtUtc, thread.GetSnapshot(default).NextCheckAtUtc);
            clock.Advance(TimeSpan.FromSeconds(5));
            thread.ObserveEndgame(new(10, Observed));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(1, thread.Checks);
            Assert.Equal(10, thread.GetSnapshot(default).Endgame?.LastPage);
            Assert.Equal(started + TimeSpan.FromSeconds(15), thread.NextCheckAtUtc);
            Assert.Equal(thread.NextCheckAtUtc, thread.GetSnapshot(default).NextCheckAtUtc);

            clock.Advance(TimeSpan.FromSeconds(10));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(2, thread.Checks);
            Assert.Equal(started + TimeSpan.FromSeconds(30), thread.NextCheckAtUtc);
            thread.ObserveEndgame(null);
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(135)); // Normal 120s after the second check.
            Assert.Null(thread.GetSnapshot(default).Endgame);
            Assert.Equal(2, thread.Checks);
            Assert.Equal(started + TimeSpan.FromSeconds(135), thread.NextCheckAtUtc);
            Assert.Equal(thread.NextCheckAtUtc, thread.GetSnapshot(default).NextCheckAtUtc);

            thread.FailNext = true;
            clock.Advance(TimeSpan.FromSeconds(120));
            await TestWait.UntilAsync(() => thread.Checks == 3);
            // This third check may already have scheduled its failed backoff. Changing the
            // catalog must never release the delay early, regardless of that interleaving.
            thread.ObserveEndgame(new(10, Observed));
            await clock.WaitForTimerAtAsync(TimeSpan.FromSeconds(375));
            Assert.False(clock.HasTimerAt(TimeSpan.FromSeconds(150)));
            Assert.Equal(started + TimeSpan.FromSeconds(375), thread.NextCheckAtUtc);
        }
        finally
        {
            await thread.StopMonitoringAsync().WaitAsync(TestWait.Timeout);
            await queue.StopAllAsync().WaitAsync(TestWait.Timeout);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingBoardRequestsRefreshVerifiedPositionAndClearInvalidPageEvidence(bool eightKun)
    {
        using TestCatalogHandler transport = new(eightKun);
        using HttpClient client = new(transport);
        IImageBoard provider = eightKun ? new EightKunImageBoard(client) : new FourChanImageBoard(client);
        var board = (BaseBoard)provider.GetBoard(new Uri(eightKun ? "https://8kun.top/g/" : "https://boards.4chan.org/g/"));
        BudgetTime clock = new();
        await using var queue = new DownloadQueue(1, 1 << 20, timeProvider: clock) { AdaptiveRecheck = new(10, 60, 900) };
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveBoardObservationReachesTheSameBoardOnlyAndRetiresWithItsWatch(bool eightKun)
    {
        using TempDirectory folder = new();
        string providerRoot = eightKun ? "https://8kun.top/" : "https://boards.4chan.org/";
        string threadSuffix = eightKun ? "/res/123.html" : "/thread/123";
        int catalogReads = 0;
        using DelegateHandler transport = new((request, _) =>
        {
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/boards.json" => eightKun ? "[]" : """{"boards":[{"board":"g","title":"Technology"}]}""",
                "/g/thread/123.json" or "/a/thread/123.json" or "/g/res/123.json" or "/a/res/123.json" => """{"posts":[{"no":123}]}""",
                "/g/catalog.json" => """[{"page":1,"threads":[]},{"page":2,"threads":[{"no":123}]}]""",
                _ => throw new InvalidOperationException("Unexpected source request.")
            };
            if (request.RequestUri.AbsolutePath == "/g/catalog.json") Interlocked.Increment(ref catalogReads);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        });
        using HttpClient client = new(transport, disposeHandler: false);
        IImageBoard provider = eightKun ? new EightKunImageBoard(client) : new FourChanImageBoard(client);
        await using var queue = new DownloadQueue(1, 1 << 20) { AdaptiveRecheck = new(900, 900, 900) };
        await using var registry = new Registry([provider], queue, folder.Path, TimeSpan.FromMinutes(15), 900);
        IThread g = (await registry.AddAsync(providerRoot + "g" + threadSuffix)).Thread!;
        IThread a = (await registry.AddAsync(providerRoot + "a" + threadSuffix)).Thread!;
        Assert.Null(g.GetSnapshot(default).Endgame);
        IBoard watch = (await registry.AddAsync(providerRoot + "g/")).Board!;
        await TestWait.UntilAsync(() => g.GetSnapshot(default).Endgame is { LastPage: 2 });
        Assert.Null(a.GetSnapshot(default).Endgame);
        Assert.Equal(1, catalogReads);
        await registry.RemoveBoardAsync(watch).WaitAsync(TestWait.Timeout);
        Assert.Null(g.GetSnapshot(default).Endgame);
        Assert.Equal(1, catalogReads);
    }

    [Fact]
    public async Task LastPageObservationOnlyAffectsTheRegularWatch()
    {
        using TempDirectory folder = new();
        using ProfileLease lease = ProfileLease.Acquire(folder.Path);
        await using ThreadContentRuntime content = new(folder.Path, lease);
        const string boardUrl = "https://boards.4chan.org/g/";
        const string regularUrl = boardUrl + "thread/123";
        const string archiveUrl = boardUrl + "thread/124";
        TaskCompletionSource releaseArchive = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int archiveReads = 0;
        using DelegateHandler transport = new(async (request, token) =>
        {
            string body;
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/boards.json":
                    body = """{"boards":[{"board":"g","title":"Technology"}]}""";
                    break;
                case "/g/thread/123.json":
                    body = """{"posts":[{"no":123}]}""";
                    break;
                case "/g/thread/124.json":
                    Interlocked.Increment(ref archiveReads);
                    await releaseArchive.Task.WaitAsync(token);
                    body = """{"posts":[{"no":124}]}""";
                    break;
                case "/g/catalog.json":
                    body = """[{"page":1,"threads":[]},{"page":2,"threads":[{"no":123},{"no":124}]}]""";
                    break;
                default:
                    throw new InvalidOperationException("Unexpected source request.");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        using HttpClient client = new(transport, disposeHandler: false);
        await using var queue = new DownloadQueue(1, 1 << 20) { AdaptiveRecheck = new(900, 900, 900) };
        await using var registry = new Registry([new FourChanImageBoard(client)], queue, folder.Path,
            TimeSpan.FromMinutes(15), 900, contentRuntime: content);
        await registry.StartAsync(lease);
        IThread regular = (await registry.AddAsync(regularUrl)).Thread!;
        BaseThread archive;
        using (ProfileAdmissionToken command = lease.Admission.EnterOrdinaryWriter())
            archive = Assert.IsAssignableFrom<BaseThread>((await registry.AddAdmittedAsync(archiveUrl, command, archiveOnce: true)).Thread);
        try
        {
            await TestWait.UntilAsync(() => Volatile.Read(ref archiveReads) == 1);
            await registry.AddAsync(boardUrl);
            await TestWait.UntilAsync(() => regular.GetSnapshot(default).Endgame?.LastPage == 2);
            Assert.Null(archive.GetSnapshot(default).Endgame);
            Assert.False(archive.IsInCatalogEndgame);
            AdmissionResult conflictingWatch = await registry.AddAsync(archiveUrl);
            Assert.Equal(AdmissionStatus.ArchiveOncePending, conflictingWatch.Status);
            Assert.Same(archive, conflictingWatch.Thread);
            Assert.Equal(AdmissionStatus.ArchiveOncePending,
                (await registry.LookupDownloadLinkAsync(archiveUrl, default)).Status);
        }
        finally { releaseArchive.TrySetResult(); }

        await TestWait.UntilAsync(() => registry.Threads.Count == 1);
        Assert.Same(regular, Assert.Single(registry.Threads));
        Assert.Equal(1, Volatile.Read(ref archiveReads));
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

    private sealed class TestCatalogHandler(bool eightKun) : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<DateTimeOffset?> Conditional = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/boards.json") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(eightKun ? "[]" : """{"boards":[{"board":"g","title":"Technology"}]}""") });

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
