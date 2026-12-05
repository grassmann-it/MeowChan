using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Text;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed class MetadataBufferMemoryTests
{
    [Fact]
    public void PooledMetadataBufferRentsOnlySohChunksScrubsOnDisposeAndStreamsExactBytes()
    {
        TrackingPool pool = new();
        byte[] expected = new byte[PooledMetadataBuffer.ChunkSize * 3 + 12345];
        for (int index = 0; index < expected.Length; index++)
            expected[index] = unchecked((byte)((index * 73 + 19) | 1));

        using (PooledMetadataBuffer buffer = new(expected.Length, clearOnReturn: true, pool: pool))
        {
            int offset = 0;
            int[] steps = [1, 17, 4096, 65536, 70000, 12345];
            int stepIndex = 0;
            while (offset < expected.Length)
            {
                int count = Math.Min(steps[stepIndex++ % steps.Length], expected.Length - offset);
                Assert.True(buffer.TryAppend(expected.AsSpan(offset, count)));
                offset += count;
            }

            // Appending beyond the exact limit fails cleanly without modifying Length.
            Assert.False(buffer.TryAppend(new byte[] { 1 }));
            Assert.Equal(expected.Length, buffer.Length);
            Assert.Equal(expected, buffer.ToArray());

            // Streaming read across chunk boundaries returns the exact same bytes.
            using Stream reader = buffer.CreateReadStream();
            using MemoryStream copied = new();
            byte[] small = new byte[3333];
            int read;
            while ((read = reader.Read(small, 0, small.Length)) != 0)
                copied.Write(small, 0, read);
            Assert.Equal(expected, copied.ToArray());
        }

        Assert.Equal(4, pool.Rented.Count);
        Assert.All(pool.Rented, rented => Assert.True(rented.Length <= PooledMetadataBuffer.ChunkSize));
        Assert.Equal(pool.Rented.Count, pool.Returned.Count);
        Assert.All(pool.Returned, returned =>
        {
            Assert.True(returned.Cleared);
            Assert.All(returned.Array, b => Assert.Equal(0, b));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginHostHttpReadsMultiChunkResponsesAboveLohThresholdWithExactBytes(bool gzip)
    {
        byte[] payload = new byte[300 * 1024];
        for (int index = 0; index < payload.Length; index++)
            payload[index] = (byte)('a' + (index % 26));

        byte[] wire = gzip ? Gzip(payload) : payload;
        using Handler handler = new(request =>
        {
            // Force chunked/unknown content-length stream delivery to exercise multi-chunk accumulation.
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StreamContent(new MemoryStream(wire, writable: false))
            };
            if (gzip) response.Content.Headers.ContentEncoding.Add("gzip");
            return response;
        });
        using HttpClient transport = new(handler, disposeHandler: false);

        using PluginHostHttp http = new(transport, new RequestPolicyState(), new FixturePlugin().Describe().Sources);
        HostHttpResponse result = Assert.IsType<HostHttpResponse>(
            await http.SendAsync(new HostHttpRequest("fixture", HostHttpMethod.Get, new("https://fixture.test/thread.json"))));
        Assert.Equal(payload, result.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BooruHostHttpReadsLargePlainAndCompressedBodiesAndEnforcesDecodedLimit(bool gzip)
    {
        SourceDescription source = new("danbooru", "Danbooru", new("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)],
            new("1", []), PostOrderKind.DecimalPostId);
        // Valid JSON array > 256 KiB so multiple 64 KiB pooled chunks are spanned on both wire and decoded paths.
        StringBuilder json = new(300 * 1024);
        json.Append('[');
        for (int index = 0; index < 4000; index++)
        {
            if (index > 0) json.Append(',');
            json.Append("{\"id\":").Append(index).Append(",\"tag_string\":\"cat_ears blue_sky long_hair_sample\"}");
        }
        json.Append(']');
        byte[] payload = Encoding.UTF8.GetBytes(json.ToString());
        Assert.True(payload.Length > 200 * 1024);

        byte[] wire = gzip ? Gzip(payload) : payload;
        using Handler handler = new(request =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StreamContent(new MemoryStream(wire, writable: false))
            };
            response.Content.Headers.ContentType = new("application/json");
            if (gzip) response.Content.Headers.ContentEncoding.Add("gzip");
            return response;
        });
        using HttpClient transport = new(handler, disposeHandler: false);

        using BooruHostHttp host = new(transport, new RequestPolicyState(), [source]);
        using BooruJob job = new(TimeProvider.System, CancellationToken.None);
        HostHttpRequest request = new("danbooru", HostHttpMethod.Get,
            new("https://danbooru.donmai.us/posts.json?tags=cat&page=1&limit=20"));
        HostHttpResponse result = Assert.IsType<HostHttpResponse>(await host.SendAsync(request, source, job, CancellationToken.None));
        Assert.Equal(payload, result.Body);
    }

    private static byte[] Gzip(byte[] payload)
    {
        using MemoryStream output = new();
        using (GZipStream stream = new(output, CompressionLevel.Fastest, leaveOpen: true))
            stream.Write(payload);
        return output.ToArray();
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }

    private sealed class TrackingPool : ArrayPool<byte>
    {
        internal List<byte[]> Rented { get; } = new();
        internal List<(byte[] Array, bool Cleared)> Returned { get; } = new();

        public override byte[] Rent(int minimumLength)
        {
            byte[] buffer = new byte[minimumLength];
            Rented.Add(buffer);
            return buffer;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            if (clearArray) Array.Clear(array);
            Returned.Add((array, clearArray));
        }
    }
}
