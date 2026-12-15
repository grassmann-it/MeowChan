using System.Diagnostics;
using System.Net;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using Xunit.Abstractions;

namespace MeowChan.PluginRuntime.Tests;

// Composition teardown disposes the preview path while thumbnails may still be queued behind its request gate.
public sealed class BooruPreviewLifetimeTests(ITestOutputHelper output)
{
    private const int MiB = 1024 * 1024;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly Uri MediaUri = new("https://cdn.example.test/body.png");

    [Theory]
    [InlineData(false, 512, MiB)]
    [InlineData(false, MiB, MiB)]
    [InlineData(true, 2 * MiB, 8 * MiB)]
    [InlineData(true, 8 * MiB, 8 * MiB)]
    public async Task KnownIdentityMediaReadsDirectlyIntoTheDeliveredImage(bool sample, int length, int limit)
    {
        string label = sample ? "Sample" : "Thumbnail";
        byte[] payload = ImageBytes(length);
        IdentityBodyFixture.CompareReaders(label, payload, limit, preview: true, sensitive: false, output: output);

        using IdentityBodyFixture body = new(payload);
        using BodyHandler handler = new(body, length, "IDENTITY");
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp previews = new(transport, Source());
        long start = Stopwatch.GetTimestamp();
        Task<byte[]?> pending = sample ? previews.LoadSampleAsync(MediaUri, limit, cacheBytes: 0) : previews.LoadAsync(MediaUri);
        byte[] result = Assert.IsType<byte[]>(await pending.WaitAsync(Deadline));
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        body.AssertDirectBody(result);
        output.WriteLine($"{label}, {length} bytes: delivered by the HTTP preview path in {elapsed.TotalMilliseconds:F3} ms.");
    }

    [Theory]
    [InlineData(false, 512, null, null, true)]
    [InlineData(false, 512, 0, null, false)]
    [InlineData(false, 512, MiB + 1, null, false)]
    [InlineData(false, 512, MiB, null, true)]
    [InlineData(false, 512, 3, null, true)]
    [InlineData(false, 4, 512, null, false)]
    [InlineData(false, MiB + 1, MiB, null, false)]
    [InlineData(false, MiB + 1, null, null, false)]
    [InlineData(true, 2 * MiB + 1, 2 * MiB, null, false)]
    [InlineData(true, 512, 512, "gzip", false)]
    [InlineData(true, 512, 512, "br", false)]
    public async Task MediaLengthAndEncodingKeepTheTransportAndSignatureRules(bool sample, int length, int? declared,
        string? encoding, bool expectedImage)
    {
        byte[] payload = ImageBytes(length);
        using IdentityBodyFixture body = new(payload);
        using BodyHandler handler = new(body, declared, encoding);
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp previews = new(transport, Source());
        int limit = sample ? 2 * MiB : MiB;
        Task<byte[]?> pending = sample ? previews.LoadSampleAsync(MediaUri, limit, cacheBytes: 0) : previews.LoadAsync(MediaUri);
        byte[]? result = await pending.WaitAsync(Deadline);
        if (expectedImage) Assert.Equal(payload, result);
        else Assert.Null(result);
        if (declared == 0 || declared > limit || encoding != null) Assert.Empty(body.WrittenBuffers);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MediaWaitingForEofStillObservesDeadlinesAndCallerCancellation(bool sample, bool callerCancels)
    {
        ManualClock clock = new();
        byte[] payload = ImageBytes(512);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IdentityBodyFixture body = new(payload, release.Task, payload.Length);
        using BodyHandler handler = new(body, payload.Length);
        using HttpClient transport = new(handler, disposeHandler: false);
        using BooruPreviewHttp previews = new(transport, Source(), timeProvider: clock);
        using CancellationTokenSource caller = new();
        TimeSpan sampleDeadline = TimeSpan.FromSeconds(3);
        Task<BooruSampleResult> pending = LoadAsync();
        try
        {
            await body.Blocked.Task.WaitAsync(Deadline);
            Assert.False(pending.IsCompleted);
            if (callerCancels)
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Deadline));
            }
            else
            {
                clock.Advance(sample ? sampleDeadline : BooruPreviewHttp.ResponseTimeout);
                Assert.Equal(new BooruSampleResult(null, TimedOut: sample), await pending.WaitAsync(Deadline));
            }
            await previews.DrainTransfersAsync().WaitAsync(Deadline);
            Assert.Equal(0L, previews.CachedPreviewBytes + previews.CachedSampleBytes);
        }
        finally { release.TrySetResult(); }

        async Task<BooruSampleResult> LoadAsync() => sample
            ? await previews.LoadSampleAsync(MediaUri, 2 * MiB, 2 * MiB, sampleDeadline, caller.Token)
            : new(await previews.LoadAsync(MediaUri, caller.Token));
    }

    [Fact]
    public async Task DisposePreventsQueuedPreviewsFromStartingHttpAndLeavesTheTransportUsable()
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using BooruPreviewHttp previews = new(transport, Source(), productVersion: "1.1.0");
        using CancellationTokenSource deadline = new(Deadline);
        try
        {
            // Fill both request slots, then leave a third preview waiting at the gate.
            Task<byte[]?> first = previews.LoadAsync(new("https://cdn.example.test/first.png"), deadline.Token);
            Task<byte[]?> second = previews.LoadAsync(new("https://cdn.example.test/second.png"), deadline.Token);
            Task<byte[]?> queued = previews.LoadAsync(new("https://cdn.example.test/queued.png"), deadline.Token);
            Assert.Equal(BooruPreviewHttp.MaximumConcurrentRequests, previews.RequestCount);
            Assert.False(queued.IsCompleted);

            previews.Dispose(); // what BooruSessionComposition.StopAsync does
            handler.Release.TrySetResult();
            await Task.WhenAll(first, second, queued).WaitAsync(deadline.Token);

            Assert.Null(await queued);
            Assert.Equal(BooruPreviewHttp.MaximumConcurrentRequests, previews.RequestCount);
            Assert.Equal(BooruPreviewHttp.MaximumConcurrentRequests, handler.Requests);

            // In-flight bytes were not cached after disposal, and later loads never reach the transport.
            Assert.Null(await previews.LoadAsync(new("https://cdn.example.test/first.png"), deadline.Token));
            Assert.Null(await previews.LoadAsync(new("https://cdn.example.test/later.png"), deadline.Token));
            Assert.Equal(BooruPreviewHttp.MaximumConcurrentRequests, handler.Requests);

            // A second dispose is harmless, and the borrowed transport stays usable.
            previews.Dispose();
            using HttpResponseMessage response = await transport.GetAsync("https://cdn.example.test/borrowed.png", deadline.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally { handler.Release.TrySetResult(); }
    }

    [Fact]
    public async Task CancellingAQueuedPreviewAfterDisposeStillThrowsOnlyTheCallersCancellation()
    {
        using HeldPreviews handler = new();
        using HttpClient transport = new(handler);
        using BooruPreviewHttp previews = new(transport, Source(), productVersion: "1.1.0");
        using CancellationTokenSource deadline = new(Deadline);
        using CancellationTokenSource caller = new();
        try
        {
            Task<byte[]?> first = previews.LoadAsync(new("https://cdn.example.test/a.png"), deadline.Token);
            Task<byte[]?> second = previews.LoadAsync(new("https://cdn.example.test/b.png"), deadline.Token);
            Task<byte[]?> queued = previews.LoadAsync(new("https://cdn.example.test/c.png"), caller.Token);
            previews.Dispose();
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(deadline.Token));
            handler.Release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(deadline.Token);
            Assert.Equal(BooruPreviewHttp.MaximumConcurrentRequests, handler.Requests);
        }
        finally { handler.Release.TrySetResult(); }
    }

    private static SourceDescription Source() => new("example-booru", "Example booru", new("https://booru.example.test/"),
        SourceCapabilities.PostSearch, [], [new("cdn.example.test", HttpHostPurpose.PreviewMedia)], new("1", []));

    private static byte[] ImageBytes(int length)
    {
        byte[] payload = new byte[length];
        new Random(6303).NextBytes(payload);
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        png[..Math.Min(length, png.Length)].CopyTo(payload);
        return payload;
    }

    private sealed class BodyHandler(IdentityBodyFixture body, long? declared, string? encoding = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(body.Response(request, declared, encoding));
    }

    private sealed class HeldPreviews : HttpMessageHandler
    {
        private int _requests;

        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            await Release.Task.WaitAsync(cancellationToken);
            return new(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
            };
        }
    }
}
