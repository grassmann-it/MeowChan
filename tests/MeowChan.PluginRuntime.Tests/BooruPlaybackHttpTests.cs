using System.Net;
using System.Security.Cryptography;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed class BooruPlaybackHttpTests
{
    private static readonly Uri Url = new("https://cdn.example.test/sample.webm");

    [Fact]
    public async Task KnownLimitAvoidsTheRequestAndManualPlaybackOwnsAVerifiedFile()
    {
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "gallery-playback-vp8.webm"));
        using Handler handler = new(() => new ByteArrayContent(bytes));
        using HttpClient transport = new(handler);
        using BooruPreviewHttp http = Create(transport);

        BooruPlaybackDownload limited = await http.LoadPlaybackAsync(Url, ".webm", bytes.Length, null,
            bytes.Length - 1, false, null, static () => { }, default);
        Assert.Equal(BooruPlaybackStatus.OverLimit, limited.Status);
        Assert.Equal(bytes.Length, limited.Length);
        Assert.Equal(0, handler.Requests);

        BooruPlaybackDownload result = await http.LoadPlaybackAsync(Url, ".webm", bytes.Length, null,
            bytes.Length - 1, true, null, static () => { }, default);
        Assert.Equal(BooruPlaybackStatus.Ready, result.Status);
        using BooruPlaybackFile file = Assert.IsType<BooruPlaybackFile>(result.File);
        Assert.Equal(bytes.Length, file.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256);
        Assert.True(File.Exists(file.Path));
        Assert.Equal(1, handler.Requests);
        Assert.Equal(0, http.CachedSampleBytes);
        Assert.Equal(0, http.CachedPreviewBytes);
        http.InvalidateAccess();
        Assert.True(result.Access.IsCancellationRequested);
        file.Dispose();
        file.Dispose();
        Assert.False(File.Exists(file.Path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(file.Path)));
    }

    [Fact]
    public async Task UnknownLengthStopsAtTheFirstByteOverTheLimit()
    {
        using CountingStream stream = new(new byte[4096]);
        using Handler handler = new(() => new StreamContent(stream));
        using HttpClient transport = new(handler);
        using BooruPreviewHttp http = Create(transport);
        BooruPlaybackDownload result = await http.LoadPlaybackAsync(Url, ".webm", null, null, 31, false,
            null, static () => { }, default);
        Assert.Equal(BooruPlaybackStatus.OverLimit, result.Status);
        Assert.Null(result.File);
        Assert.Null(result.Length);
        Assert.Equal(32, stream.BytesRead);
    }

    [Fact]
    public async Task AForeignRedirectAndAFalseContainerDoNotPublishFiles()
    {
        using Handler handler = new(() => new ByteArrayContent(new byte[1024]));
        using HttpClient transport = new(handler);
        using BooruPreviewHttp http = Create(transport);
        handler.Redirect = new("https://foreign.example.test/sample.webm");
        Assert.Equal(BooruPlaybackStatus.Failed, (await Load()).Status);
        handler.Redirect = null;
        Assert.Equal(BooruPlaybackStatus.Failed, (await Load()).Status);
        Assert.Equal(2, handler.Requests);

        Task<BooruPlaybackDownload> Load() => http.LoadPlaybackAsync(Url, ".webm", null, null, 2048,
            false, null, static () => { }, default);
    }

    [Fact]
    public async Task AccessRevocationCancelsAnInProgressMediaRequest()
    {
        using PendingHandler handler = new();
        using HttpClient transport = new(handler);
        using BooruPreviewHttp http = Create(transport);
        Task<BooruPlaybackDownload> pending = http.LoadPlaybackAsync(Url, ".webm", null, null, 128 * 1024,
            false, null, static () => { }, default);
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        http.InvalidateAccess();
        BooruPlaybackDownload result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(BooruPlaybackStatus.Unavailable, result.Status);
        Assert.Null(result.File);
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The request was expected to cancel.");
        }
    }

    private static BooruPreviewHttp Create(HttpClient transport) => new(transport,
        new SourceDescription("fixture", "Fixture", new("https://booru.example.test/"),
            SourceCapabilities.PostSearch, [], [new("cdn.example.test", HttpHostPurpose.PreviewMedia)], new("1", [])));

    private sealed class Handler(Func<HttpContent> body) : HttpMessageHandler
    {
        internal Uri? Redirect { get; set; }
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(Url, request.RequestUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Contains("identity", request.Headers.AcceptEncoding.Select(value => value.Value));
            Assert.Contains("MeowChan", request.Headers.UserAgent.ToString());
            if (Redirect is { } redirect) request.RequestUri = redirect;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = body()
            });
        }
    }

    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int BytesRead { get; private set; }
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = base.Read(buffer.Span);
            BytesRead += read;
            return ValueTask.FromResult(read);
        }
    }
}
