using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MeowChan.Boards.Base;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class BoardArchiveHostTests
{
    internal const string BoardUrl = "https://boards.4chan.org/g/";
    internal static readonly DateTimeOffset Modified = DateTimeOffset.FromUnixTimeSeconds(1700000000);

    [Fact]
    public async Task TheDeliveredHostUsesArchiveValidatorsAndAdmitsOnlyExplicitlyChosenThreads()
    {
        using TempDirectory profile = new();
        using ArchiveTransport transport = new();
        Configure(profile.Path);
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => CreateHost(profile.Path, transport));
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        CancellationToken token = deadline.Token;

        BoardArchiveLocation fromRow = Assert.IsType<BoardArchiveLocation>(host.FindBoardArchive(BoardUrl, fromBoard: true));
        Assert.Equal(fromRow, host.FindBoardArchive("http://boards.4channel.org/G/archive/?x=ignored#top"));
        Assert.Null(host.FindBoardArchive(BoardUrl));
        Assert.Null(host.FindBoardArchive("https://boards.4chan.org.evil.test/g/archive"));
        Assert.Null(host.FindBoardArchive("https://boards.4chan.org/g%2Ftest/archive"));
        Assert.Null(host.ClassifyAdmission(fromRow.Uri.AbsoluteUri));

        var live = await host.PreviewBoardAdmissionAsync(BoardUrl, token);
        Assert.Equal("777", Assert.Single(live.Threads).Id);
        var initial = await host.ReadBoardArchiveAsync(fromRow, token);
        Assert.NotNull(initial);
        Assert.Equal(new[] { "123", "124" }, initial.Select(thread => thread.Id));
        Assert.Equal(new[] { new Request("/g/catalog.json", null), new Request("/g/archive.json", null) }, transport.Requests.ToArray());
        Assert.Empty(host.GetView().Threads);
        Assert.Empty(host.GetView().Boards);

        Assert.Same(initial, await host.ReadBoardArchiveAsync(fromRow, token));
        Assert.Same(initial, await host.ReadBoardArchiveAsync(fromRow, token));
        Assert.Equal(new DateTimeOffset?[] { null, Modified, Modified },
            transport.Requests.Where(call => call.Path == "/g/archive.json").Select(call => call.Modified));
        Assert.Empty((await host.ReadBoardArchiveAsync(Archive(host, "empty"), token))!);
        Assert.Null(Assert.Single(transport.Requests, call => call.Path == "/empty/archive.json").Modified);
        Assert.Null(await host.ReadBoardArchiveAsync(Archive(host, "unsupported"), token));
        Assert.Equal("unexpected_304", (await Assert.ThrowsAsync<PluginWorkerException>(() =>
            host.ReadBoardArchiveAsync(Archive(host, "no_baseline"), token))).Code);
        Assert.Equal("invalid_metadata", (await Assert.ThrowsAsync<PluginWorkerException>(() =>
            host.ReadBoardArchiveAsync(Archive(host, "bad"), token))).Code);
        Assert.Equal("unexpected_304", (await Assert.ThrowsAsync<PluginWorkerException>(() =>
            host.ReadBoardArchiveAsync(Archive(host, "bad"), token))).Code);
        Assert.All(transport.Requests.Where(call => call.Path == "/bad/archive.json"), call => Assert.Null(call.Modified));
        Assert.DoesNotContain(transport.Requests, call => call.Path.Contains("/thread/", StringComparison.Ordinal));

        Assert.Null(await host.ReadBoardArchiveThreadAsync(initial[1], token));
        BoardArchiveThreadDetails details = Assert.IsType<BoardArchiveThreadDetails>(await host.ReadBoardArchiveThreadAsync(initial[0], token));
        Assert.Equal("Fixture title", details.Title);
        Assert.Equal("Opening post", details.OpeningPost);
        Assert.Equal(SourceThreadState.Archived, details.State);
        Assert.False(details.AlreadyWatching);
        Assert.Empty(host.GetView().Threads);
        DesktopAdmissionResult added = await host.AddAsync(initial[0].Url);
        DesktopAdmissionResult duplicate = await host.AddAsync(initial[0].Url);
        Assert.Equal(AdmissionStatus.Added, added.Status);
        Assert.Equal(AdmissionStatus.AlreadyPresent, duplicate.Status);
        Assert.NotNull(added.WatchId);
        Assert.Equal(added.WatchId, duplicate.WatchId);
        Assert.Equal(initial[0].Url, Assert.Single(host.GetView().Threads).Snapshot.Url);
        Assert.Empty(host.GetView().Boards);

        using CancellationTokenSource abort = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<IReadOnlyList<BoardArchiveThread>?> pending = host.ReadBoardArchiveAsync(Archive(host, "aborted"), abort.Token);
        await transport.AbortedStarted.Task.WaitAsync(token);
        abort.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await transport.AbortedCanceled.Task.WaitAsync(token);

        SourceCheckDeferredException deferred = await Assert.ThrowsAsync<SourceCheckDeferredException>(() =>
            host.ReadBoardArchiveAsync(Archive(host, "limited"), token));
        Assert.Equal("cooldown", deferred.ReasonCode);
        Assert.True(deferred.RetryAt > DateTimeOffset.UtcNow.AddSeconds(20));
        Assert.Equal(HttpStatusCode.TooManyRequests, (deferred.Failure as IFailureInfoProvider)?.FailureInfo.HttpStatusCode);
        var fenced = await Assert.ThrowsAsync<SourceCheckDeferredException>(() =>
            host.ReadBoardArchiveAsync(fromRow, token));
        Assert.True(fenced.InitialNoSend);
        Assert.Equal("cooldown", fenced.ReasonCode);
        Assert.Single(transport.Requests, call => call.Path == "/limited/archive.json");
        Assert.Equal(3, transport.Requests.Count(call => call.Path == "/g/archive.json"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(64)]
    // Applying a profile publishes shortcuts again after construction. Keep all
    // publications on this fixture's dispatcher, including the async continuation.
    public void ProfileArchiveLimitControlsConditionalSnapshots(int limit) => BooruComponentDispatcher.Run(async () =>
    {
        using TempDirectory profile = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        CancellationToken token = deadline.Token;
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), BoardArchiveCacheLimit = limit,
            AutomaticUpdateChecks = false, FirstRunSetupVersion = 1
        }.SaveConfig(profile.Path);
        await using ArchiveWorker worker = new()
        {
            UseCatalogValidators = true,
            ReadIds = (_, _) => Task.FromResult<string[]>(["123"])
        };
        using PluginSourceImageBoard source = worker.CreateSource();
        await using DesktopSessionHost host = new(profile.Path, [source],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        await host.StartAsync().WaitAsync(token);
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);

        Task<IReadOnlyList<BoardArchiveThread>?> Read(int index) =>
            host.ReadBoardArchiveAsync(Assert.IsType<BoardArchiveLocation>(
                host.FindBoardArchive($"https://archive.test/board{index}/archive")), token);

        var first = await Read(0);
        var last = first;
        for (int board = 1; board < limit; board++) last = await Read(board);
        Assert.Same(first, await Read(0));
        var newest = await Read(limit);
        Assert.Same(newest, await Read(limit));
        if (limit > 1) Assert.Same(last, await Read(limit - 1));
        var refreshedFirst = await Read(0);
        Assert.NotSame(first, refreshedFirst);
        if (limit == 1) return;

        Config draft = host.Config.Clone();
        draft.BoardArchiveCacheLimit = 1;
        long revision = ShortcutService.Revision;
        await host.ApplySettingsAsync(draft).WaitAsync(token);
        await BooruTestSupport.WaitAsync(() => ShortcutService.Revision > revision, "the settings shortcut publication");
        Assert.Same(last, await Read(limit - 1));
        Assert.NotSame(refreshedFirst, await Read(0));
        Assert.NotSame(last, await Read(limit - 1));
    }, TimeSpan.FromSeconds(35));

    [Theory]
    [InlineData(PostOrderKind.StableOrdinal, "later", "a1", 10)]
    [InlineData(PostOrderKind.StableOrdinal, "123", "a1", 10)]
    [InlineData(PostOrderKind.DecimalPostId, "100000000000000000000", "99999999999999999999", 30)]
    public async Task PreviewUsesTheDeclaredPostOrder(PostOrderKind order, string last, string first, int firstOrdinal)
    {
        await using var worker = new ArchiveWorker(order: order)
        {
            ReadPosts = (_, _) => Task.FromResult<SourcePost[]>(
                [new(last, 20, SourceFieldPresence.Text, Text: last),
                 new(first, firstOrdinal, SourceFieldPresence.Text, Text: $"<b>{first}</b>")])
        };
        using PluginSourceImageBoard source = worker.CreateSource();

        BoardArchiveThreadDetails details = Assert.IsType<BoardArchiveThreadDetails>(
            await source.ReadBoardArchiveThreadAsync("https://archive.test/g/thread/123", CancellationToken.None));
        Assert.Equal(first, details.OpeningPost);
    }

    [Theory]
    [InlineData("archive-fixture", false)]
    [InlineData("4chan", true)]
    [InlineData("8kun", true)]
    public async Task PreviewHasNoOpeningTextForAnEmptySnapshotOrAMissingNumberedOp(string sourceId, bool hasReply)
    {
        await using var worker = new ArchiveWorker(sourceId)
        {
            ReadPosts = (_, _) => Task.FromResult<SourcePost[]>(hasReply
                ? [new("124", 0, SourceFieldPresence.Text, Text: "Only a reply")] : [])
        };
        using PluginSourceImageBoard source = worker.CreateSource();

        BoardArchiveThreadDetails details = Assert.IsType<BoardArchiveThreadDetails>(
            await source.ReadBoardArchiveThreadAsync("https://archive.test/g/thread/123", CancellationToken.None));
        Assert.Equal(string.Empty, details.OpeningPost);
    }

    [Fact]
    public async Task RepeatedPreviewSendsScopedValidatorsAndReusesTheConfirmedBaselineWithoutABody()
    {
        const string url = "https://archive.test/g/thread/123";
        SourceValidators served = new("\"thread-v1\"", Modified);
        await using var worker = new ArchiveWorker
        {
            ThreadValidators = served,
            // A headerless 304 confirms only Last-Modified; the entity tag must survive field by field.
            ConfirmWith = new SourceValidators(LastModified: Modified.AddHours(1)),
            ReadPosts = (_, _) => Task.FromResult<SourcePost[]>([new("123", 0, SourceFieldPresence.Text, Text: "Opening post")])
        };
        using PluginSourceImageBoard source = worker.CreateSource();
        Func<int> limit = () => 8;

        BoardArchiveThreadDetails first = Assert.IsType<BoardArchiveThreadDetails>(
            await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit));
        Assert.Same(first, await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit));
        Assert.Same(first, await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit));
        Assert.Equal(1, worker.ThreadBodies);
        ThreadReadRequest[] sent = worker.ThreadRequests.ToArray();
        Assert.Equal(new[] { false, true, true }, sent.Select(request => request.HasSnapshot));
        Assert.Null(sent[0].Validators);
        Assert.Equal(served, sent[1].Validators);
        Assert.Equal(new SourceValidators("\"thread-v1\"", Modified.AddHours(1)), sent[2].Validators);

        // Another endpoint has no baseline of its own.
        Assert.NotNull(await source.ReadBoardArchiveThreadAsync("https://archive.test/g/thread/124", CancellationToken.None, limit));
        ThreadReadRequest other = worker.ThreadRequests.Last();
        Assert.False(other.HasSnapshot);
        Assert.Null(other.Validators);
        Assert.Equal(2, worker.ThreadBodies);
    }

    [Fact]
    public async Task ChangedWorkerGenerationOrALostThreadInvalidatesThePreviewBaseline()
    {
        const string url = "https://archive.test/g/thread/123";
        await using var worker = new ArchiveWorker
        {
            ThreadValidators = new SourceValidators("\"thread-v1\"", Modified),
            ConfirmWith = new SourceValidators("\"thread-v1\""),
            ReadPosts = (_, _) => Task.FromResult<SourcePost[]>([new("123", 0, SourceFieldPresence.Text, Text: "Opening post")])
        };
        using PluginSourceImageBoard source = worker.CreateSource();
        Func<int> limit = () => 8;

        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit);
        worker.Identity = new("test", "build", "config-2");
        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit);
        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit);
        Assert.Equal(new[] { false, false, true }, worker.ThreadRequests.Select(request => request.HasSnapshot));
        Assert.Equal(2, worker.ThreadBodies);

        worker.ThreadGone = true;
        Assert.Null(await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit));
        worker.ThreadGone = false;
        Assert.NotNull(await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, limit));
        ThreadReadRequest[] sent = worker.ThreadRequests.ToArray();
        Assert.True(sent[3].HasSnapshot);
        Assert.False(sent[4].HasSnapshot);
        Assert.Null(sent[4].Validators);
        Assert.Equal(3, worker.ThreadBodies);
    }

    [Fact]
    public async Task PreviewWithoutALocalBaseNeverAcceptsUnchangedOrSendsValidators()
    {
        const string url = "https://archive.test/g/thread/123";
        await using var worker = new ArchiveWorker
        {
            ThreadValidators = new SourceValidators("\"thread-v1\"", Modified),
            ReadPosts = (_, _) => Task.FromResult<SourcePost[]>([new("123", 0, SourceFieldPresence.Text, Text: "Opening post")])
        };
        using PluginSourceImageBoard source = worker.CreateSource();

        // Without a cache limit nothing becomes a baseline.
        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None);
        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None);
        Assert.All(worker.ThreadRequests, request => Assert.False(request.HasSnapshot));
        Assert.All(worker.ThreadRequests, request => Assert.Null(request.Validators));

        worker.ForceUnchanged = true;
        Assert.Equal("invalid_source_result", (await Assert.ThrowsAsync<PluginWorkerException>(() =>
            source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, () => 8))).Code);
        worker.ForceUnchanged = false;
        await source.ReadBoardArchiveThreadAsync(url, CancellationToken.None, () => 8);
        Assert.False(worker.ThreadRequests.Last().HasSnapshot);
    }

    [Fact]
    public async Task DeliveredFourChanPreviewRevalidatesARepeatedSelectionWithoutABody()
    {
        using TempDirectory profile = new();
        using ArchiveTransport transport = new() { ThreadValidators = true };
        Configure(profile.Path);
        await using DesktopSessionHost host = OwnedUiDispatcher.CreateHost(() => CreateHost(profile.Path, transport));
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(45));
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        CancellationToken token = deadline.Token;

        var threads = await host.ReadBoardArchiveAsync(Archive(host, "g"), token);
        BoardArchiveThread selected = Assert.IsType<BoardArchiveThread>(threads?[0]);
        BoardArchiveThreadDetails first = Assert.IsType<BoardArchiveThreadDetails>(await host.ReadBoardArchiveThreadAsync(selected, token));
        BoardArchiveThreadDetails second = Assert.IsType<BoardArchiveThreadDetails>(await host.ReadBoardArchiveThreadAsync(selected, token));
        Assert.Equal(first, second);
        Assert.Equal("Opening post", second.OpeningPost);
        Request[] previews = transport.Requests.Where(call => call.Path == "/g/thread/123.json").ToArray();
        Assert.Equal(new DateTimeOffset?[] { null, Modified }, previews.Select(call => call.Modified));
        Assert.Equal(new[] { false, true }, previews.Select(call => call.EntityTag));
        Assert.Equal(1, transport.ThreadBodies);
    }

    private static BoardArchiveLocation Archive(DesktopSessionHost host, string board)
        => Assert.IsType<BoardArchiveLocation>(host.FindBoardArchive("https://boards.4chan.org/" + board + "/archive"));

    internal static void Configure(string path) => new Config
    {
        DownloadPath = Path.Combine(path, "media"), AutomaticUpdateChecks = false,
        RecheckTimer = 3600, MinimumFreeSpaceGiB = 0, FirstRunSetupVersion = 1
    }.SaveConfig(path);

    internal static DesktopSessionHost CreateHost(string path, ArchiveTransport transport) => new(path,
        updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"),
        pluginTransportFactory: transport.Client);

    internal sealed class ArchiveWorker : IPluginWorkerClient
    {
        private const string Host = "archive.test";

        internal ArchiveWorker(string sourceId = "archive-fixture", PostOrderKind order = PostOrderKind.StableOrdinal)
        {
            SettingsSchema settings = new("1", []);
            SourceDescription source = new(sourceId, sourceId, new Uri($"https://{Host}/"),
                SourceCapabilities.ThreadRead | SourceCapabilities.BoardCatalog,
                [new(SourceResourceKind.Board, Host, "/{board}/", IsCanonical: true),
                 new(SourceResourceKind.BoardArchive, Host, "/{board}/archive", IsCanonical: true),
                 new(SourceResourceKind.Thread, Host, "/{board}/thread/{thread}", IsCanonical: true)],
                [new(Host, HttpHostPurpose.Metadata)], settings, order);
            Description = new("test.board.archive", "Board archive fixture", "1.0.0", SdkContract.Version, "Offline archive fixture",
                [source], [], settings, []);
        }

        public PluginDescription Description { get; }
        public PluginWorkerIdentity Identity { get; set; } = new("test", "build", "config");
        public PluginWorkerSnapshot Snapshot => new(Identity, "ready", null, null, null, []);
        internal bool UseCatalogValidators { get; init; }
        internal Func<string, CancellationToken, Task<string[]>> ReadIds { get; init; } = (_, _) => Task.FromResult<string[]>([]);
        internal Func<string, CancellationToken, Task<SourcePost[]>> ReadPosts { get; init; } = (_, _) => Task.FromResult<SourcePost[]>([]);
        internal SourceValidators? ThreadValidators { get; init; }
        internal SourceValidators? ConfirmWith { get; init; }
        internal bool ThreadGone { get; set; }
        internal bool ForceUnchanged { get; set; }
        internal ConcurrentQueue<ThreadReadRequest> ThreadRequests { get; } = new();
        private int _threadBodies;
        internal int ThreadBodies => Volatile.Read(ref _threadBodies);

        internal PluginSourceImageBoard CreateSource() =>
            new(Description, Description.Sources[0].SourceId, _ => Task.FromResult<IPluginWorkerClient>(this));

        public async Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken = default)
        {
            Assert.True(request.IsArchive);
            SourceValidators? validators = UseCatalogValidators ? new(LastModified: Modified) : null;
            if (request.HasSnapshot && validators != null)
            {
                Assert.Equal(validators, request.Validators);
                return new CatalogUnchanged(request.Board, validators);
            }
            string[] ids = await ReadIds(request.Board.BoardId, cancellationToken);
            return new CatalogSnapshot(new SourceCatalogSnapshot(request.Board, ids.Select(id =>
            {
                SourceThreadId thread = new(request.Board.SourceId, request.Board.BoardId, id);
                return new SourceThreadReference(thread, ThreadUri(thread));
            }).ToArray(), IsComplete: true, Validators: validators));
        }

        public async Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken = default)
        {
            ThreadRequests.Enqueue(request);
            if (ThreadGone) return new ThreadNotFound(request.Thread, 404);
            if (ForceUnchanged || (request.HasSnapshot && ConfirmWith != null))
                return new ThreadUnchanged(request.Thread, ConfirmWith ?? new SourceValidators(Revision: "forced"));
            SourcePost[] posts = await ReadPosts(request.Thread.ThreadId, cancellationToken);
            Interlocked.Increment(ref _threadBodies);
            return new PluginSdk.ThreadSnapshot(new SourceThreadSnapshot(request.Thread, ThreadUri(request.Thread),
                $"Thread {request.Thread.ThreadId}", SourceThreadState.Archived, posts, ThreadValidators));
        }

        private static Uri ThreadUri(SourceThreadId id) => new($"https://{Host}/{id.BoardId}/thread/{id.ThreadId}");
        public Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RetryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed record Request(string Path, DateTimeOffset? Modified, bool EntityTag = false);

    internal sealed class ArchiveTransport : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> _counts = new();
        internal ConcurrentQueue<Request> Requests { get; } = new();
        internal TaskCompletionSource AbortedStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AbortedCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool EmptyLiveCatalog { get; init; }
        internal bool ThreadValidators { get; init; }
        private int _threadBodies;
        internal int ThreadBodies => Volatile.Read(ref _threadBodies);
        internal HttpClient Client() => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("a.4cdn.org", request.RequestUri!.Host);
            string path = request.RequestUri.AbsolutePath;
            Requests.Enqueue(new Request(path, request.Headers.IfModifiedSince, request.Headers.IfNoneMatch.Count != 0));
            if (ThreadValidators && path == "/g/thread/123.json")
            {
                EntityTagHeaderValue tag = new("\"thread-123\"");
                if (request.Headers.IfNoneMatch.Contains(tag) && request.Headers.IfModifiedSince == Modified)
                    return new HttpResponseMessage(HttpStatusCode.NotModified) { RequestMessage = request };
                Interlocked.Increment(ref _threadBodies);
                HttpResponseMessage full = new(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"posts":[{"no":123,"sub":"Fixture title","com":"<p>Opening post</p>","archived":1}]}""",
                        Encoding.UTF8, "application/json"),
                    RequestMessage = request
                };
                full.Headers.ETag = tag;
                full.Content.Headers.LastModified = Modified;
                return full;
            }
            int count = _counts.AddOrUpdate(path, 1, (_, previous) => previous + 1);
            if (path == "/aborted/archive.json")
            {
                using CancellationTokenRegistration registration = token.Register(() => AbortedCanceled.TrySetResult());
                AbortedStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            var (status, body, modified) = path switch
            {
                "/g/catalog.json" => (HttpStatusCode.OK, EmptyLiveCatalog ? "[]" : """[{"threads":[{"no":777}]}]""", Modified.AddDays(1)),
                "/g/archive.json" when count == 1 => (HttpStatusCode.OK, "[123,124,123]", (DateTimeOffset?)Modified),
                "/g/archive.json" or "/no_baseline/archive.json" => (HttpStatusCode.NotModified, "", null),
                "/empty/archive.json" => (HttpStatusCode.OK, "[]", null),
                "/unsupported/archive.json" or "/g/thread/124.json" => (HttpStatusCode.NotFound, "", null),
                "/bad/archive.json" when count == 1 => (HttpStatusCode.OK, "[3,0]", Modified),
                "/bad/archive.json" => (HttpStatusCode.NotModified, "", null),
                "/g/thread/123.json" => (HttpStatusCode.OK, """{"posts":[{"no":123,"sub":"Fixture title","com":"<p>Opening post</p>","archived":1}]}""", null),
                "/limited/archive.json" => (HttpStatusCode.TooManyRequests, "", null),
                _ => throw new InvalidOperationException("No fixture response for " + path)
            };
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json"), RequestMessage = request };
            response.Content.Headers.LastModified = modified;
            if (status == HttpStatusCode.TooManyRequests) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(40));
            return response;
        }
    }
}
