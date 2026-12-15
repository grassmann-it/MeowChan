using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginRuntime.Fixture;
using MeowChan.PluginSdk;
using Xunit.Abstractions;

namespace MeowChan.PluginRuntime.Tests;

public sealed class MetadataBufferMemoryTests(ITestOutputHelper output)
{
    private const int MiB = 1024 * 1024;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false, 2 * MiB)]
    [InlineData(false, SdkLimits.MaximumMetadataBytes)]
    [InlineData(true, BooruHostHttp.MaximumWireBytes)]
    public async Task KnownIdentityMetadataReadsDirectlyIntoTheReturnedBody(bool booru, int length)
    {
        byte[] payload = new byte[length];
        new Random(6307).NextBytes(payload);
        payload[0] = (byte)'{';
        int limit = booru ? BooruHostHttp.MaximumWireBytes : SdkLimits.MaximumMetadataBytes;
        IdentityBodyFixture.CompareReaders(booru ? "Booru metadata" : "Chan metadata", payload, limit,
            preview: false, sensitive: booru, output: output);

        using IdentityBodyFixture body = new(payload);
        using Handler handler = new(request => body.Response(request, length, "IDENTITY"));
        using HttpClient transport = new(handler, disposeHandler: false);
        HostHttpResult result;
        if (booru)
        {
            SourceDescription source = Danbooru();
            using BooruHostHttp host = new(transport, new RequestPolicyState(), [source]);
            using BooruJob job = new(TimeProvider.System, CancellationToken.None);
            result = await host.SendAsync(new("danbooru", HostHttpMethod.Get,
                new("https://danbooru.donmai.us/posts.json?tags=cat&page=1&limit=20")), source, job, default).WaitAsync(Deadline);
        }
        else
        {
            using PluginHostHttp host = new(transport, new RequestPolicyState(), new FixturePlugin().Describe().Sources);
            result = await host.SendAsync(new("fixture", HostHttpMethod.Get, new("https://fixture.test/thread.json"))).WaitAsync(Deadline);
        }

        body.AssertDirectBody(Assert.IsType<HostHttpResponse>(result).Body);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, 8192)]
    [InlineData(0, 8192)]
    [InlineData(8192, 0)]
    [InlineData(8192, 555)]
    [InlineData(2 * MiB, 555)]
    [InlineData(2 * MiB, 100000)]
    [InlineData(3, 8192)]
    [InlineData(3, 2 * MiB)]
    [InlineData(null, 2 * MiB + 1)]
    [InlineData(3, 2 * MiB + 1)]
    [InlineData(2 * MiB, 2 * MiB + 1)]
    public async Task IdentityLengthHintNeverOverridesActualEofOrLimit(int? declared, int length)
    {
        const int limit = 2 * MiB;
        byte[] payload = new byte[length];
        new Random(6308).NextBytes(payload);
        TrackingPool pool = new();
        using IdentityBodyFixture body = new(payload);
        byte[]? result = await PooledMetadataBuffer.ReadIdentityAsync(body, declared, limit, default, clearOnReturn: true, pool: pool);
        if (length <= limit) Assert.Equal(payload, result);
        else Assert.Null(result);
        Assert.Equal((long)Math.Min(length, limit + 1), body.Position);
        AssertScrubbed(pool);
    }

    [Theory]
    [InlineData(null, 1024)]
    [InlineData(2 * MiB, 1024)]
    [InlineData(2 * MiB, 128 * 1024)]
    [InlineData(8, 1024)]
    public async Task CancellationScrubsStagingChunksAndAnyUnpublishedPrivateBody(int? declared, int pauseAt)
    {
        byte[] payload = new byte[2 * MiB];
        Array.Fill(payload, (byte)0xAF);
        TrackingPool pool = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IdentityBodyFixture body = new(payload, release.Task, pauseAt);
        using CancellationTokenSource cancellation = new();
        Task<byte[]?> pending = PooledMetadataBuffer.ReadIdentityAsync(body, declared, payload.Length, cancellation.Token,
            clearOnReturn: true, pool: pool).AsTask();
        try
        {
            await body.Blocked.Task.WaitAsync(Deadline);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Deadline));
        }
        finally { release.TrySetResult(); }
        AssertScrubbed(pool);
        Assert.All(body.WrittenBuffers, buffer => Assert.Equal(-1, buffer.AsSpan().IndexOfAnyExcept((byte)0)));
    }

    [Fact]
    public async Task ParallelLargeAnnouncementsKeepBodyBuffersOffTheLohUntilDataArrives()
    {
        const int parallel = 16;
        const int declared = SdkLimits.MaximumMetadataBytes;
        byte[] payload = new byte[1024];
        var old = await Measure(former: true);
        var current = await Measure(former: false);
        Assert.Equal(0, current.Loh);
        Assert.InRange(current.Total, payload.Length * parallel, old.Total / 2);
        output.WriteLine($"{parallel} parallel metadata reads with {declared} declared bytes: {old.Total} -> {current.Total} "
            + $"active body-buffer bytes, {old.Loh} -> {current.Loh} LOH body-buffer bytes while held after {payload.Length} bytes each.");

        async Task<(int Total, int Loh)> Measure(bool former)
        {
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TrackingPool[] pools = Enumerable.Range(0, parallel).Select(_ => new TrackingPool()).ToArray();
            IdentityBodyFixture[] bodies = pools.Select(_ => new IdentityBodyFixture(payload, release.Task, 1)).ToArray();
            Task[] reads = bodies.Select((body, index) => Read(body, pools[index])).ToArray();
            try
            {
                byte[][] destinations = await Task.WhenAll(bodies.Select(body => body.Blocked.Task)).WaitAsync(Deadline);
                Assert.All(reads, read => Assert.False(read.IsCompleted));
                // Include each held transport destination and all accumulation storage, once per array.
                byte[][] active = destinations.Concat(pools.SelectMany(pool => pool.Rented)).Distinct().ToArray();
                return (active.Sum(buffer => buffer.Length), active.Where(buffer => buffer.Length >= 85_000).Sum(buffer => buffer.Length));
            }
            finally
            {
                release.TrySetResult();
                try { await Task.WhenAll(reads).WaitAsync(Deadline); }
                finally { foreach (IdentityBodyFixture body in bodies) body.Dispose(); }
            }

            async Task Read(IdentityBodyFixture body, TrackingPool pool)
            {
                byte[]? result = former
                    ? await IdentityBodyFixture.ReadFormerBodyAsync(body, declared, preview: false, sensitive: true, pool: pool)
                    : await PooledMetadataBuffer.ReadIdentityAsync(body, declared, declared, default, clearOnReturn: true, pool: pool);
                Assert.Equal(payload, result);
                AssertScrubbed(pool);
            }
        }
    }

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
    [InlineData(null)]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task PluginHostHttpReadsMultiChunkResponsesAboveLohThresholdWithExactBytes(string? encoding)
    {
        byte[] payload = new byte[300 * 1024];
        for (int index = 0; index < payload.Length; index++)
            payload[index] = (byte)('a' + (index % 26));

        byte[] wire = encoding is null ? payload : Compress(payload, encoding);
        using IdentityBodyFixture body = new(wire);
        using Handler handler = new(request => body.Response(request, null, encoding));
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
        SourceDescription source = Danbooru();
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

        byte[] wire = gzip ? Compress(payload, "gzip") : payload;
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

    private static SourceDescription Danbooru() => new("danbooru", "Danbooru", new("https://danbooru.donmai.us/"),
        SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)],
        new("1", []), PostOrderKind.DecimalPostId);

    private static byte[] Compress(byte[] payload, string encoding)
    {
        using MemoryStream output = new();
        using (Stream stream = encoding == "gzip"
            ? new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)
            : new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
            stream.Write(payload);
        return output.ToArray();
    }

    private static void AssertScrubbed(TrackingPool pool)
    {
        Assert.Equal(pool.Rented.Count, pool.Returned.Count);
        Assert.All(pool.Rented, buffer => Assert.Single(pool.Returned, returned => ReferenceEquals(buffer, returned.Array)));
        Assert.All(pool.Returned, returned =>
        {
            Assert.True(returned.Cleared);
            Assert.All(returned.Array, value => Assert.Equal(0, value));
        });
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
            Array.Fill(buffer, (byte)0xA5);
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

internal sealed class IdentityBodyFixture(byte[] payload, Task? resume = null, int pauseAt = 0) : MemoryStream(payload, writable: false)
{
    private readonly Dictionary<byte[], int> _written = new();
    internal TaskCompletionSource<byte[]> Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal IEnumerable<byte[]> WrittenBuffers => _written.Keys;

    internal HttpResponseMessage Response(HttpRequestMessage request, long? declared, string? encoding = null)
    {
        HttpContent content = new FixtureContent(this, declared);
        if (encoding != null) content.Headers.ContentEncoding.Add(encoding);
        return new(HttpStatusCode.OK) { RequestMessage = request, Content = content };
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.True(MemoryMarshal.TryGetArray<byte>(buffer, out ArraySegment<byte> destination));
        if (resume is { IsCompleted: false } && Position >= pauseAt)
        {
            Blocked.TrySetResult(destination.Array!);
            return ReadAfterReleaseAsync(destination, resume, cancellationToken);
        }
        return ValueTask.FromResult(ReadPart(destination));
    }

    private async ValueTask<int> ReadAfterReleaseAsync(ArraySegment<byte> destination, Task release, CancellationToken token)
    {
        await release.WaitAsync(token);
        return ReadPart(destination);
    }

    private int ReadPart(ArraySegment<byte> destination)
    {
        byte[] array = destination.Array!;
        int read = base.Read(array, destination.Offset, Math.Min(destination.Count, 4093));
        if (read > 0) _written[array] = _written.GetValueOrDefault(array) + read;
        return read;
    }

    internal void AssertDirectBody(byte[] result)
    {
        Assert.NotSame(payload, result);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(result));
        int staged = payload.Length > PooledMetadataBuffer.ChunkSize ? PooledMetadataBuffer.ChunkSize : 0;
        Assert.Equal(payload.Length - staged, _written.GetValueOrDefault(result));
    }

    internal static void CompareReaders(string label, byte[] payload, int limit, bool preview, bool sensitive, ITestOutputHelper output)
    {
        ValueTask<byte[]> Former(Stream body) => ReadFormerBodyAsync(body, limit, preview, sensitive);
        async ValueTask<byte[]> Current(Stream body) => (await PooledMetadataBuffer.ReadIdentityAsync(body,
            payload.Length, limit, default, sensitive))!;

        // Warm both readers before measuring the same synchronous transport fixture on the calling thread.
        Measure(Former);
        Measure(Current);
        var old = Measure(Former);
        var current = Measure(Current);
        byte[] hash = SHA256.HashData(old.Body);
        Assert.Equal(SHA256.HashData(payload), hash);
        Assert.Equal(hash, SHA256.HashData(current.Body));
        Assert.Equal(0, old.Direct);
        Assert.True(current.Direct > 0);
        if (preview) Assert.True(old.Allocated - current.Allocated >= payload.Length);

        // The former readers copied each byte into accumulation storage and then into the result.
        // MemoryStream growth could add more copies, so its number is a lower bound.
        output.WriteLine($"{label}, {payload.Length} bytes, SHA-256 {Convert.ToHexString(hash)}: "
            + $"payload bytes copied after transport >= {2 * payload.Length} -> {payload.Length - current.Direct}, "
            + $"thread allocations {old.Allocated} -> {current.Allocated} bytes/response, "
            + $"body ready in {old.Elapsed.TotalMilliseconds:F3} -> {current.Elapsed.TotalMilliseconds:F3} ms.");

        (byte[] Body, int Direct, long Allocated, TimeSpan Elapsed) Measure(Func<Stream, ValueTask<byte[]>> read)
        {
            using IdentityBodyFixture fixture = new(payload);
            long start = Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            ValueTask<byte[]> pending = read(fixture);
            Assert.True(pending.IsCompletedSuccessfully);
            byte[] result = pending.Result;
            if (preview && !BooruPreviewHttp.LooksLikeImage(result)) throw new InvalidDataException();
            return (result, fixture._written.GetValueOrDefault(result), GC.GetAllocatedBytesForCurrentThread() - allocated,
                Stopwatch.GetElapsedTime(start));
        }
    }

    internal static async ValueTask<byte[]> ReadFormerBodyAsync(Stream body, int limit, bool preview, bool sensitive, ArrayPool<byte>? pool = null)
    {
        if (preview)
        {
            using MemoryStream output = new();
            byte[] scratch = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(scratch.AsMemory())) != 0)
                output.Write(scratch, 0, read);
            return output.ToArray();
        }

        pool ??= ArrayPool<byte>.Shared;
        using PooledMetadataBuffer chunks = new(limit, clearOnReturn: sensitive, pool: pool);
        byte[] rented = pool.Rent(PooledMetadataBuffer.ChunkSize);
        try
        {
            int read;
            while ((read = await body.ReadAsync(rented.AsMemory(0, PooledMetadataBuffer.ChunkSize))) != 0)
                Assert.True(chunks.TryAppend(rented.AsSpan(0, read)));
            return chunks.ToArray();
        }
        finally { pool.Return(rented, clearArray: sensitive); }
    }

    private sealed class FixtureContent(IdentityBodyFixture body, long? declared) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => body.CopyToAsync(stream);
        protected override bool TryComputeLength(out long length)
        {
            length = declared.GetValueOrDefault();
            return declared.HasValue;
        }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(body);
    }
}
