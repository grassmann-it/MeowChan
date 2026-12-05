using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.OfficialSources.FourChan;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.SourceAdapter.Tests;

/// <summary>
/// A 304 confirms only the validators its hop sent. Headerless and partial answers keep each sent field;
/// a redirect to another authority never carries or confirms the original validators.
/// </summary>
public sealed class ConditionalRequestTests
{
    private static readonly DateTimeOffset Modified = DateTimeOffset.FromUnixTimeSeconds(1700000000);
    private static readonly SourceValidators Sent = new("\"thread-v1\"", Modified, "r1");

    [Fact]
    public async Task Headerless304KeepsEverySentValidatorField()
    {
        using Harness harness = new(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        HostHttpResponse response = Assert.IsType<HostHttpResponse>(await harness.Get("/g/thread/1.json", Sent));
        Assert.Equal(304, response.StatusCode);
        Assert.Empty(response.Body);
        Assert.Equal(Sent, response.Validators);
        Seen request = Assert.Single(harness.Requests);
        Assert.True(request.EntityTag);
        Assert.Equal(Modified, request.Modified);
    }

    [Fact]
    public async Task Partial304ReplacesOnlyTheReturnedField()
    {
        using Harness harness = new(_ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.NotModified);
            response.Headers.ETag = new EntityTagHeaderValue("\"thread-v2\"");
            return response;
        });
        HostHttpResponse response = Assert.IsType<HostHttpResponse>(await harness.Get("/g/thread/1.json", Sent));
        Assert.Equal(new SourceValidators("\"thread-v2\"", Modified, "r1"), response.Validators);
    }

    [Fact]
    public async Task UnconditionalHeaderless304CarriesNoEmptyValidatorObject()
    {
        using Harness harness = new(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        HostHttpResponse response = Assert.IsType<HostHttpResponse>(await harness.Get("/g/thread/1.json", null));
        Assert.Equal(304, response.StatusCode);
        Assert.Null(response.Validators);
        Assert.False(Assert.Single(harness.Requests).EntityTag);
    }

    [Fact]
    public async Task RedirectToAnotherAuthorityDropsValidatorsAndRefusesItsNotModified()
    {
        using Harness harness = new(request => request.RequestUri!.AbsolutePath == "/redirect"
            ? Redirect("https://8kun.top/destination")
            : new HttpResponseMessage(HttpStatusCode.NotModified));
        HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await harness.Get("/redirect", Sent));
        Assert.Equal("http-redirect", failure.Failure.Code);
        Seen[] requests = harness.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.True(requests[0].EntityTag);
        Assert.Equal("8kun.top", requests[1].Host);
        Assert.False(requests[1].EntityTag);
        Assert.Null(requests[1].Modified);
    }

    [Fact]
    public async Task RedirectToAnotherAuthorityIsFetchedInFull()
    {
        using Harness harness = new(request => request.RequestUri!.AbsolutePath == "/redirect"
            ? Redirect("https://8kun.top/destination")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        HostHttpResponse response = Assert.IsType<HostHttpResponse>(await harness.Get("/redirect", Sent));
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("{}"u8.ToArray(), response.Body);
        Assert.False(harness.Requests.Last().EntityTag);
        Assert.Null(harness.Requests.Last().Modified);
    }

    [Fact]
    public async Task RedirectWithinTheSameAuthorityKeepsTheValidators()
    {
        using Harness harness = new(request => request.RequestUri!.AbsolutePath == "/redirect"
            ? Redirect("https://a.4cdn.org/destination")
            : new HttpResponseMessage(HttpStatusCode.NotModified));
        HostHttpResponse response = Assert.IsType<HostHttpResponse>(await harness.Get("/redirect", Sent));
        Assert.Equal(Sent, response.Validators);
        Assert.All(harness.Requests, request => Assert.True(request.EntityTag));
    }

    private static HttpResponseMessage Redirect(string location)
    {
        HttpResponseMessage response = new(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private sealed record Seen(string Host, string Path, bool EntityTag, DateTimeOffset? Modified);

    private sealed class Harness : IDisposable
    {
        private readonly HttpClient _transport;
        private readonly PluginHostHttp _http;
        private readonly Transport _handler;

        internal Harness(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            SourceDescription source = new FourChanPlugin().Describe().Sources[0] with
            {
                HttpHosts = new[] { new HttpHostDeclaration("a.4cdn.org", HttpHostPurpose.Metadata),
                    new HttpHostDeclaration("8kun.top", HttpHostPurpose.Metadata) }
            };
            _handler = new Transport(respond);
            _transport = new HttpClient(_handler, disposeHandler: false);
            _http = new PluginHostHttp(_transport, new RequestPolicyState(), new[] { source });
        }

        internal ConcurrentQueue<Seen> Requests => _handler.Requests;

        internal Task<HostHttpResult> Get(string path, SourceValidators? validators) =>
            _http.SendAsync(new HostHttpRequest("4chan", HostHttpMethod.Get, new Uri("https://a.4cdn.org" + path), Validators: validators));

        public void Dispose()
        {
            _http.Dispose();
            _transport.Dispose();
            _handler.Dispose();
        }
    }

    private sealed class Transport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal ConcurrentQueue<Seen> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Enqueue(new Seen(request.RequestUri!.Host, request.RequestUri.AbsolutePath,
                request.Headers.IfNoneMatch.Count != 0, request.Headers.IfModifiedSince));
            HttpResponseMessage response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
