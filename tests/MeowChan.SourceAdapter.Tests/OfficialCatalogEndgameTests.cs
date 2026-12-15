using System.Net;
using System.Reflection;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.OfficialSources.FourChan;
using MeowChan.OfficialSources.EightKun;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.SourceAdapter.Tests;

public sealed class OfficialCatalogEndgameTests
{
    [Theory]
    [InlineData("4chan", false)]
    [InlineData("4chan", true)]
    [InlineData("8kun", false)]
    [InlineData("8kun", true)]
    public async Task OfficialAdapterRevalidatesOnlyItsAcceptedLiveCatalogPosition(string source, bool differentFirstValidator)
    {
        bool eightKun = source == "8kun";
        ISourcePlugin plugin = eightKun ? new EightKunPlugin() : new FourChanPlugin();
        PluginDescription description = plugin.Describe();
        Clock clock = new();
        using CatalogTransport transport = new(new Uri(eightKun ? "https://8kun.top/g/catalog.json" : "https://a.4cdn.org/g/catalog.json"));
        using HttpClient client = new(transport);
        using PluginHostHttp host = new(client, new RequestPolicyState(clock), description.Sources);
        await using SourceAdapterTests.TestWorker worker = new((_, _, _) => throw new InvalidOperationException("No thread check."),
            description, async (request, operation, token) =>
            {
                CatalogReadResult result = await plugin.ReadCatalogAsync(request,
                    new PluginCallContext(null!, new OperationHttp(host, operation), null!, null!, null!), token);
                return differentFirstValidator && !request.HasSnapshot && result is CatalogSnapshot snapshot
                    ? new CatalogSnapshot(snapshot.Snapshot with { Validators = new(LastModified: CatalogTransport.Modified.AddHours(1)) })
                    : result;
            });
        using PluginSourceImageBoard provider = new(description, source, _ => Task.FromResult<IPluginWorkerClient>(worker));
        var board = (BaseBoard)provider.GetBoard(new Uri(eightKun ? "https://8kun.top/g/" : "https://boards.4chan.org/g/"));
        await using var queue = new DownloadQueue(1, 1 << 20, timeProvider: clock);
        var adaptiveType = typeof(DownloadQueue).GetProperty("AdaptiveRecheck", BindingFlags.Instance | BindingFlags.NonPublic)!;
        adaptiveType.SetValue(queue, Activator.CreateInstance(adaptiveType.PropertyType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [10, 60, 900], null));

        // Access the preexisting internal board/session seams without changing assembly visibility.
        const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(BaseBoard).GetMethod("AttachSessionQueue", Internal)!.Invoke(board, [queue]);
        List<object?> observations = [];
        Action<object?> record = observations.Add;
        typeof(BaseBoard).GetProperty("CatalogPagesChanged", Internal)!.SetValue(board, record);
        try
        {
            Assert.Equal(new[] { "124", "123" }, (await board.GetThreadsAsync()).Select(thread => thread.ThreadId));
            Assert.Equal("123", Assert.Single(LastPageIds(observations[0]!)));
            Assert.Equal(clock.GetUtcNow(), Time(observations[0]!));

            clock.Advance();
            Assert.Equal(2, (await board.GetThreadsAsync()).Count());
            if (differentFirstValidator) Assert.Null(observations[1]);
            else
            {
                Assert.Equal("123", Assert.Single(LastPageIds(observations[1]!)));
                Assert.Equal(clock.GetUtcNow(), Time(observations[1]!));
            }

            clock.Advance();
            Assert.Equal(2, (await board.GetThreadsAsync()).Count());
            Assert.Null(observations[2]); // The worker still discovers threads from an unnumbered legacy catalog.
            DateTimeOffset firstValidator = differentFirstValidator ? CatalogTransport.Modified.AddHours(1) : CatalogTransport.Modified;
            Assert.Equal(new DateTimeOffset?[] { null, firstValidator, CatalogTransport.Modified }, transport.Validators);
        }
        finally { await queue.StopAllAsync(); }
    }

    private static DateTimeOffset Time(object report) =>
        (DateTimeOffset)report.GetType().GetProperty("ObservedAtUtc")!.GetValue(report)!;

    private static IEnumerable<string> LastPageIds(object report) =>
        (IEnumerable<string>)report.GetType().GetProperty("LastPageThreads")!.GetValue(report)!;

    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);
        internal void Advance() => _ticks += TimeSpan.FromSeconds(60).Ticks;
    }

    private sealed class OperationHttp(PluginHostHttp http, PluginOperationContext operation) : IHostHttp
    {
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
            => http.SendAsync(request, operation, cancellationToken);
    }

    private sealed class CatalogTransport(Uri expectedEndpoint) : HttpMessageHandler
    {
        internal static readonly DateTimeOffset Modified = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        internal readonly List<DateTimeOffset?> Validators = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(expectedEndpoint, request.RequestUri);
            Validators.Add(request.Headers.IfModifiedSince);
            if (Validators.Count == 2)
            {
                var unchanged = new HttpResponseMessage(HttpStatusCode.NotModified) { Content = new StringContent("") };
                unchanged.Content.Headers.LastModified = Modified;
                return Task.FromResult(unchanged);
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Validators.Count == 1
                    ? """[{"page":1,"threads":[{"no":124}]},{"page":2,"threads":[{"no":123}]}]"""
                    : """[{"threads":[{"no":123},{"no":124}]}]""")
            };
            response.Content.Headers.LastModified = Modified;
            return Task.FromResult(response);
        }
    }
}
