using System.Net;
using System.Net.Http.Headers;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.OriginalMedia.Tests;

public sealed class OriginalMediaHttpTests
{
    private static SourceDescription Source => new("2ch", "2ch", new("https://2ch.hk/"), SourceCapabilities.OriginalMedia,
        [], [new("2ch.hk", HttpHostPurpose.OriginalMedia | HttpHostPurpose.Metadata), new("2ch.su", HttpHostPurpose.OriginalMedia),
            new("metadata.test", HttpHostPurpose.Metadata), new("preview.test", HttpHostPurpose.PreviewMedia)], new("1", []));
    private static readonly Uri Initial = new("https://2ch.hk/demo/src/123/file.png");

    [Theory]
    [InlineData(301)] [InlineData(302)] [InlineData(303)] [InlineData(307)] [InlineData(308)]
    public async Task DeclaredCrossHostOriginalRedirectPreservesBytesAndDisposesReplacedResponse(int status)
    {
        using TrackingContent redirectContent = new([99]);
        using TrackingContent finalContent = new([1, 2, 3, 4]);
        List<Uri> sent = [];
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent.Add(request.RequestUri!);
            Assert.Null(request.Headers.Authorization); Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("MeowChan", request.Headers.UserAgent.ToString());
            return Task.FromResult(sent.Count == 1 ? Redirect(request, status, "https://2ch.su/demo/src/123/file.png", redirectContent)
                : Response(request, 200, finalContent));
        });
        using HttpClient client = Client(transport);
        using HttpResponseMessage response = await client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(new[] { Initial, new Uri("https://2ch.su/demo/src/123/file.png") }, sent);
        Assert.True(redirectContent.Disposed); Assert.False(finalContent.Disposed);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await response.Content.ReadAsByteArrayAsync());
        response.Dispose(); Assert.True(finalContent.Disposed);
    }

    [Theory]
    [InlineData("/next.png", "https://2ch.hk/next.png")]
    [InlineData("//2ch.su/file.png", "https://2ch.su/file.png")]
    public async Task RelativeRedirectsResolveBeforePurposeValidation(string location, string expected)
    {
        List<Uri> sent = [];
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent.Add(request.RequestUri!);
            return Task.FromResult(sent.Count == 1 ? Redirect(request, 302, location) : Response(request));
        });
        using HttpClient client = Client(transport);
        using HttpResponseMessage response = await client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(expected, sent[1].AbsoluteUri);
    }

    [Theory]
    [InlineData("https://foreign.invalid/file")]
    [InlineData("https://metadata.test/file")]
    [InlineData("https://preview.test/file")]
    [InlineData("https://sub.2ch.su/file")]
    [InlineData("https://2ch.su.foreign.invalid/file")]
    [InlineData("http://2ch.su/file")]
    [InlineData("https://user:secret@2ch.su/file")]
    [InlineData("https://2ch.su/file#secret")]
    [InlineData("https://2ch.su:8443/file")]
    [InlineData("ftp://2ch.su/file")]
    public async Task ForbiddenRedirectNeverReachesTransport(string location)
    {
        int sent = 0;
        using TrackingContent content = new([1]);
        using HttpClient transport = CreateTransport((request, _) =>
        { sent++; return Task.FromResult(Redirect(request, 302, location, content)); });
        using HttpClient client = Client(transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead));
        Assert.Equal(1, sent); Assert.True(content.Disposed);
    }

    [Theory]
    [InlineData("https://metadata.test/file")]
    [InlineData("https://foreign.invalid/file")]
    [InlineData("https://user@2ch.hk/file")]
    public async Task InitialDestinationAlsoRequiresAnOriginalHost(string uri)
    {
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) => { sent++; return Task.FromResult(Response(request)); });
        using HttpClient client = Client(transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead));
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task LoopsAreBoundedAndAllUnreturnedResponsesDisposed()
    {
        List<TrackingContent> contents = [];
        using HttpClient transport = CreateTransport((request, _) =>
        { TrackingContent content = new([1]); contents.Add(content); return Task.FromResult(Redirect(request, 301, Initial.AbsoluteUri, content)); });
        using HttpClient client = Client(transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead));
        Assert.Equal(PluginOriginalMediaHttp.MaximumRedirects + 1, contents.Count);
        Assert.All(contents, content => Assert.True(content.Disposed));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(206)]
    public async Task NonIdentityResponseEncodingIsRejectedWithoutReturningTheBody(int status)
    {
        using TrackingContent content = new([1, 2, 3]);
        using HttpClient transport = CreateTransport((request, _) =>
        {
            HttpResponseMessage response = Response(request, status, content);
            response.Content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(response);
        });
        using HttpClient client = Client(transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead));
        Assert.True(content.Disposed);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(302)]
    [InlineData(503)]
    public async Task BrowserChallengeIsDisposedWithoutRedirectRetryOrBodyValidation(int status)
    {
        using TrackingContent content = new([1, 2, 3]);
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent++;
            HttpResponseMessage response = Response(request, status, content);
            try
            {
                response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                response.Headers.Location = new Uri("https://2ch.su/demo/src/123/file.png");
                response.Content.Headers.ContentEncoding.Add("gzip");
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        using HttpClient client = Client(transport);
        BrowserChallengeException failure = await Assert.ThrowsAsync<BrowserChallengeException>(() =>
            client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(status, (int)failure.ObservedStatus);
        Assert.True(content.Disposed);
        Assert.Equal(1, sent);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(416)]
    [InlineData(429)]
    public async Task EncodedErrorAfterRedirectPreservesStatusHostAndRetryAfter(int status)
    {
        const string cdn = "https://2ch.su/demo/src/123/file.png";
        ManualTime clock = new();
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            if (++sent == 1) return Task.FromResult(Redirect(request, 302, cdn));
            HttpResponseMessage response = Response(request, status);
            response.Content.Headers.ContentEncoding.Add("gzip");
            if (status == 429) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        });
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, Source, new RequestPolicyState(clock, () => 0));
        Task<HttpResponseMessage> pending = client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead);
        if (status == 429)
        {
            for (int attempt = 1; attempt < RequestPolicyHandler.MaximumAttempts; attempt++)
            {
                await clock.WaitForDelayAsync(TimeSpan.FromSeconds(2));
                clock.Advance(TimeSpan.FromSeconds(2));
            }
        }

        using HttpResponseMessage result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(status, (int)result.StatusCode);
        Assert.Equal(cdn, result.RequestMessage?.RequestUri?.AbsoluteUri);
        Assert.Equal(status == 429 ? TimeSpan.FromSeconds(2) : (TimeSpan?)null, result.Headers.RetryAfter?.Delta);
        Assert.Equal(status == 429 ? 1 + RequestPolicyHandler.MaximumAttempts : 2, sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingLocationAndHiddenTransportRedirectFailWithoutReturningBodies(bool hidden)
    {
        using TrackingContent content = new([1]);
        using HttpRequestMessage redirectedRequest = new(HttpMethod.Get, "https://foreign.invalid/file");
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent++;
            return Task.FromResult(Response(hidden ? redirectedRequest : request, hidden ? 200 : 302, content));
        });
        using HttpClient client = Client(transport);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead));
        Assert.True(content.Disposed);
        Assert.Equal(1, sent);
    }

    [Theory]
    [InlineData("Authorization")] [InlineData("Proxy-Authorization")] [InlineData("Cookie")] [InlineData("Host")] [InlineData("Referer")]
    public async Task SensitiveOrUnsupportedHeadersCannotReachEitherHop(string header)
    {
        await CheckAsync(onTransport: false);
        await CheckAsync(onTransport: true);

        async Task CheckAsync(bool onTransport)
        {
            int sent = 0;
            using HttpClient transport = CreateTransport((request, _) => { sent++; return Task.FromResult(Response(request)); });
            using HttpClient client = Client(transport);
            (onTransport ? transport.DefaultRequestHeaders : client.DefaultRequestHeaders).TryAddWithoutValidation(header, "secret");
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead));
            Assert.Equal(0, sent);
        }
    }

    [Fact]
    public async Task HeaderAndRequestPolicyOptionsRemainAvailableForEachHop()
    {
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent++; Assert.Equal("image/*", request.Headers.Accept.ToString());
            Assert.Single(request.Headers.AcceptEncoding);
            Assert.Equal("identity", request.Headers.AcceptEncoding.Single().Value);
            Assert.True(request.Options.TryGetValue(new HttpRequestOptionsKey<string>("fixture"), out string? value)); Assert.Equal("retained", value);
            return Task.FromResult(sent == 1 ? Redirect(request, 307, "/next") : Response(request));
        });
        using HttpClient client = Client(transport);
        client.DefaultRequestHeaders.AcceptEncoding.Add(new("gzip"));
        using HttpRequestMessage initial = new(HttpMethod.Head, Initial);
        initial.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        initial.Options.Set(new HttpRequestOptionsKey<string>("fixture"), "retained");
        using HttpResponseMessage result = await client.SendAsync(initial, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(Initial, initial.RequestUri); Assert.Equal(2, sent);
    }

    [Fact]
    public async Task CancellationBeforeSendAndAfterLateResponseCannotReturnABody()
    {
        using CancellationTokenSource before = new(); before.Cancel(); int sent = 0;
        using HttpClient untouched = CreateTransport((request, _) => { sent++; return Task.FromResult(Response(request)); });
        using (HttpClient client = Client(untouched))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead, before.Token));
        Assert.Equal(0, sent);
        using CancellationTokenSource late = new();
        using TrackingContent content = new([1]);
        using HttpClient transport = CreateTransport((request, _) =>
        { late.Cancel(); return Task.FromResult(Response(request, 200, content)); });
        using HttpClient lateClient = Client(transport);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lateClient.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead, late.Token));
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task HealthyInitialAdmissionBeyondSixtySecondsDoesNotConsumeRedirectBudget()
    {
        ManualTime clock = new();
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        { Interlocked.Increment(ref sent); return Task.FromResult(Response(request)); });
        SourceDescription source = Source with
        {
            HttpHosts = [new("a.4cdn.org", HttpHostPurpose.OriginalMedia)]
        };
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, source, new RequestPolicyState(clock));
        Task<HttpResponseMessage>[] requests = Enumerable.Range(0, 8)
            .Select(_ => client.GetAsync("https://a.4cdn.org/g/thread/123.json", HttpCompletionOption.ResponseHeadersRead)).ToArray();
        using (await requests[0].WaitAsync(TimeSpan.FromSeconds(5))) { }
        for (int index = 1; index < requests.Length; index++)
        {
            await clock.WaitForDelayAsync(TimeSpan.FromSeconds(10));
            clock.Advance(TimeSpan.FromSeconds(10));
            using (await requests[index].WaitAsync(TimeSpan.FromSeconds(5))) { }
        }
        Assert.Equal(8, sent);
        Assert.Equal(TimeSpan.FromSeconds(70).Ticks, clock.GetTimestamp());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialCooldownIsBoundedAndParentCancellationWins(bool parentCancel)
    {
        ManualTime clock = new();
        RequestPolicyState policy = new(clock, () => 0);
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent++;
            HttpResponseMessage response = Response(request, 429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2));
            return Task.FromResult(response);
        });
        using (HttpClient prime = ProviderHttpClientFactory.CreatePolicyClient(transport, Source.SourceId, policy))
        using (HttpRequestMessage request = new(HttpMethod.Get, Initial))
        {
            request.Options.Set(RequestPolicyHandler.DeferWhenWaitingKey, true);
            await Assert.ThrowsAsync<RequestPolicyDeferredException>(() => prime.SendAsync(request));
        }
        using CancellationTokenSource parent = new();
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, Source, policy);
        Task<HttpResponseMessage> pending = client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead, parent.Token);
        Assert.False(pending.IsCompleted);
        if (parentCancel)
        {
            parent.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        else
        {
            clock.Advance(TimeSpan.FromSeconds(60));
            await Assert.ThrowsAsync<TimeoutException>(async () => await pending).WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task HungHeadersStillUseTenSecondAttemptDeadlinesAfterAdmissionFix()
    {
        ManualTime clock = new();
        var starts = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        var cooldowns = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        using HttpClient transport = CreateTransport(async (_, token) =>
        {
            starts.Writer.TryWrite(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("A cancelled hang cannot produce headers.");
        });
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, Source, new RequestPolicyState(clock, () => 0));
        using HttpRequestMessage request = new(HttpMethod.Get, Initial);
        request.Options.Set(RequestPolicyHandler.ObserverKey, progress =>
        {
            if (progress.Phase == RequestPolicyPhase.Cooldown) cooldowns.Writer.TryWrite(true);
        });
        Task<HttpResponseMessage> pending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        for (int attempt = 0; attempt < RequestPolicyHandler.MaximumAttempts; attempt++)
        {
            await starts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(RequestPolicyHandler.HeaderTimeout);
            if (attempt + 1 < RequestPolicyHandler.MaximumAttempts)
            {
                await cooldowns.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                await clock.WaitForDelayAsync(TimeSpan.FromSeconds(2));
                clock.Advance(TimeSpan.FromSeconds(2));
            }
        }
        TimeoutException failure = await Assert.ThrowsAsync<TimeoutException>(async () => await pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("attempt deadline", failure.Message);
    }

    [Fact]
    public async Task AllHopsAndPolicyRetriesShareOneOverallHeaderDeadline()
    {
        ManualTime clock = new(); List<TrackingContent> contents = []; int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            sent++;
            TrackingContent content = new([1]); contents.Add(content);
            if (sent != 1)
            {
                clock.Advance(TimeSpan.FromSeconds(9));
                return Task.FromResult(Redirect(request, 302, "https://2ch.su/next-" + sent, content));
            }
            HttpResponseMessage unavailable = Response(request, 503, content);
            unavailable.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(50));
            return Task.FromResult(unavailable);
        });
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, Source, new RequestPolicyState(clock, () => 0));
        Task<HttpResponseMessage> pending = client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(1, sent); Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(50));
        await Assert.ThrowsAsync<TimeoutException>(async () => await pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, sent); Assert.All(contents, content => Assert.True(content.Disposed));
    }

    [Fact]
    public async Task ConfiguredOverallDeadlineSpansRedirectHops()
    {
        ManualTime clock = new();
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(8));
            return Task.FromResult(++sent == 1
                ? Redirect(request, 302, "https://2ch.su/demo/src/123/file.png")
                : Response(request, 200));
        });
        RequestPolicyState policy = new(clock) { OverallDeadline = TimeSpan.FromSeconds(12) };
        using HttpClient client = PluginOriginalMediaHttp.CreateClient(transport, Source, policy);
        await Assert.ThrowsAsync<TimeoutException>(() => client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task DisposingWrapperDoesNotDisposeBorrowedTransportAndFinalFailuresRemainCallerOwned()
    {
        using TrackingContent content = new([1]);
        int sent = 0;
        using HttpClient transport = CreateTransport((request, _) => Task.FromResult(Response(request, 404, ++sent == 1 ? content : new ByteArrayContent([]))));
        using (HttpClient client = Client(transport))
        {
            using HttpResponseMessage response = await client.GetAsync(Initial, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); Assert.False(content.Disposed);
        }
        Assert.True(content.Disposed);
        using HttpResponseMessage direct = await transport.GetAsync("https://foreign.invalid/direct", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
    }

    private static HttpClient CreateTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        Handler? handler = new(send);
        try
        {
            HttpClient transport = new(handler, disposeHandler: true);
            handler = null;
            return transport;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    private static HttpClient Client(HttpClient transport) => PluginOriginalMediaHttp.CreateClient(transport, Source, new RequestPolicyState());
    private static HttpResponseMessage Response(HttpRequestMessage request, int status = 200, HttpContent? content = null) =>
        new((HttpStatusCode)status) { RequestMessage = request, Content = content ?? new ByteArrayContent([]) };
    private static HttpResponseMessage Redirect(HttpRequestMessage request, int status, string location, HttpContent? content = null)
    { HttpResponseMessage response = Response(request, status, content); response.Headers.Location = new(location, UriKind.RelativeOrAbsolute); return response; }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }
    private sealed class TrackingContent(byte[] bytes) : ByteArrayContent(bytes)
    { internal bool Disposed { get; private set; } protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); } }

    private sealed class ManualTime : TimeProvider
    {
        private readonly object _sync = new(); private readonly List<Timer> _timers = []; private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_sync) return _ticks; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { lock (_sync) { Timer timer = new(this, callback, state); _timers.Add(timer); timer.Change(dueTime, period); return timer; } }
        internal async Task WaitForDelayAsync(TimeSpan maximumDelay)
        {
            using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30)); // hang guard only
            while (true)
            {
                lock (_sync)
                    if (_timers.Any(timer => !timer.Disposed && timer.Due > _ticks && timer.Due <= _ticks + maximumDelay.Ticks)) return;
                await Task.Delay(1, watchdog.Token);
            }
        }
        internal void Advance(TimeSpan duration)
        {
            List<Timer> due;
            lock (_sync) { _ticks += duration.Ticks; due = _timers.Where(timer => !timer.Disposed && timer.Due <= _ticks).ToList(); foreach (Timer timer in due) timer.Due = long.MaxValue; }
            foreach (Timer timer in due) timer.Callback(timer.State);
        }
        private sealed class Timer(ManualTime owner, TimerCallback callback, object? state) : ITimer
        {
            internal TimerCallback Callback { get; } = callback; internal object? State { get; } = state;
            internal long Due { get; set; } internal bool Disposed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            { lock (owner._sync) { Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks; return !Disposed; } }
            public void Dispose() { lock (owner._sync) Disposed = true; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
