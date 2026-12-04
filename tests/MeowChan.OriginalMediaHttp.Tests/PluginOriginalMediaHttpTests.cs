using System.Net;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.OriginalMedia.Tests;

public sealed class PluginOriginalMediaHttpTests
{
    [Fact]
    public async Task RangeAndIfRangeReachTheDeclaredRedirectDestination()
    {
        SourceDescription source = new("2ch", "2ch", new("https://2ch.hk/"), SourceCapabilities.OriginalMedia,
            [], [new("2ch.hk", HttpHostPurpose.OriginalMedia), new("2ch.su", HttpHostPurpose.OriginalMedia)], new("1", []));
        using RangeTransport handler = new();
        using HttpClient transport = new(handler, disposeHandler: false);
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, source, new RequestPolicyState());
        using HttpRequestMessage request = new(HttpMethod.Get, "https://2ch.hk/demo/src/123/file.png");
        request.Headers.Range = new RangeHeaderValue(2, null);
        request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"original\""));
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(2, handler.Requests);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new byte[] { 3, 4 }, await response.Content.ReadAsByteArrayAsync());
    }

    private sealed class RangeTransport : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("bytes=2-", request.Headers.Range?.ToString());
            Assert.Equal("\"original\"", request.Headers.IfRange?.ToString());
            if (++Requests == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { RequestMessage = request };
                redirect.Headers.Location = new Uri("https://2ch.su/demo/src/123/file.png");
                return Task.FromResult(redirect);
            }
            Assert.Equal("2ch.su", request.RequestUri?.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            { RequestMessage = request, Content = new ByteArrayContent([3, 4]) });
        }
    }
}
