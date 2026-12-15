using System.Net;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.OfficialSources.EightKun;
using MeowChan.OfficialSources.FourChan;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;

namespace MeowChan.SourceAdapter.Tests;

public sealed class OfficialThreadRedirectTests
{
    [Theory]
    [InlineData("4chan", "https://boards.4chan.org/g/thread/123", "https://a.4cdn.org/g/thread/123.json")]
    [InlineData("8kun", "https://8kun.top/g/res/123.html", "https://8kun.top/g/res/123.json")]
    public async Task Redirected404KeepsWatchActiveUntilTheThreadItselfReturns404(string source, string url, string endpoint)
    {
        ISourcePlugin plugin = source == "4chan" ? new FourChanPlugin() : new EightKunPlugin();
        PluginDescription description = plugin.Describe();
        using Transport transport = new((_, count) => count == 1
            ? Redirect("/error") : new HttpResponseMessage(HttpStatusCode.NotFound));
        using HttpClient client = new(transport);
        using PluginHostHttp host = new(client, new RequestPolicyState(new AdmissionClock()), description.Sources);
        await using SourceAdapterTests.TestWorker worker = new((request, _, token) =>
            plugin.ReadThreadAsync(request, new PluginCallContext(null!, host, null!, null!, null!), token), description);
        using PluginSourceImageBoard provider = new(description, source, _ => Task.FromResult<IPluginWorkerClient>(worker), client);
        IThread thread = provider.GetThread(new Uri(url));
        WatchClock clock = new();
        await using DownloadQueue queue = new(1, 1 << 20, timeProvider: clock);

        PluginWorkerException failure = await Assert.ThrowsAsync<PluginWorkerException>(() => thread.checkThreadAsync(queue));
        Assert.Equal("unexpected_endpoint", failure.Code);
        Assert.Equal(HttpStatusCode.NotFound, failure.FailureInfo.HttpStatusCode);
        Assert.Equal(ThreadSourceState.Active, thread.SourceState);
        Assert.Equal(new[] { new Uri(endpoint), new Uri(new Uri(endpoint), "/error") }, transport.Requests);

        Exception? early = await Record.ExceptionAsync(() => thread.checkThreadAsync(queue));
        Assert.Equal("SourceCheckDeferredException", early?.GetType().Name);
        Assert.Equal(2, transport.Requests.Count);
        clock.Advance();
        await thread.checkThreadAsync(queue);
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal(new Uri(endpoint), transport.Requests.Last());
        Assert.Equal(ThreadSourceState.NotFound, thread.SourceState);
        await thread.checkThreadAsync(queue);
        Assert.Equal(3, transport.Requests.Count);
    }

    [Theory]
    [InlineData("4chan", "/loop", 6)]
    [InlineData("8kun", "/loop", 6)]
    [InlineData("4chan", "https://foreign.invalid/error", 1)]
    [InlineData("8kun", "https://foreign.invalid/error", 1)]
    [InlineData("4chan", "https://i.4cdn.org/error", 1)]
    [InlineData("8kun", "https://nerv.8kun.top/error", 1)]
    public async Task RedirectsAreBoundedAndNeverSentToNonMetadataHosts(string source, string target, int sends)
    {
        ISourcePlugin plugin = source == "4chan" ? new FourChanPlugin() : new EightKunPlugin();
        using Transport transport = new((_, _) => Redirect(target));
        using HttpClient client = new(transport);
        using PluginHostHttp host = new(client, new RequestPolicyState(new AdmissionClock()), plugin.Describe().Sources);
        ThreadReadResult result = await plugin.ReadThreadAsync(new(new SourceThreadId(source, "g", "123")),
            new PluginCallContext(null!, host, null!, null!, null!));

        Assert.Equal("http-redirect", Assert.IsType<ThreadFailure>(result).Failure.Code);
        Assert.Equal(sends, transport.Requests.Count);
        Assert.All(transport.Requests, uri => Assert.Equal(source == "4chan" ? "a.4cdn.org" : "8kun.top", uri.Host));
    }

    [Theory]
    [InlineData("4chan")]
    [InlineData("8kun")]
    public async Task RedirectBackToTheRequestedThreadCanConfirmAbsence(string source)
    {
        ISourcePlugin plugin = source == "4chan" ? new FourChanPlugin() : new EightKunPlugin();
        using Transport transport = new((uri, count) => count == 1
            ? Redirect(uri.AbsolutePath) : new HttpResponseMessage(HttpStatusCode.NotFound));
        using HttpClient client = new(transport);
        using PluginHostHttp host = new(client, new RequestPolicyState(new AdmissionClock()), plugin.Describe().Sources);
        ThreadReadResult result = await plugin.ReadThreadAsync(new(new SourceThreadId(source, "g", "123")),
            new PluginCallContext(null!, host, null!, null!, null!));

        Assert.Equal(404, Assert.IsType<ThreadNotFound>(result).HttpStatusCode);
        Assert.Equal(2, transport.Requests.Count);
    }

    private static HttpResponseMessage Redirect(string target) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) }
    };

    private sealed class Transport(Func<Uri, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!, Requests.Count));
        }
    }

    // Let each HTTP hop clear the provider's spacing independently of the watch retry deadline.
    private sealed class AdmissionClock : TimeProvider
    {
        private long _seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Interlocked.Add(ref _seconds, 11);
    }

    private sealed class WatchClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance() => _now = _now.AddSeconds(10);
    }
}
