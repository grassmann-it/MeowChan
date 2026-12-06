using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using Xunit.Abstractions;

namespace MeowChan.PluginRuntime.Tests;

/// <summary>
/// Independent B1 contract proofs for the booru host transport: send budget (20 incl. retries),
/// 120-second job deadline, 429 cooldown, 502/503 single retry, no redirects, wire/decoded limits,
/// attempt timeout and cancellation, and non-interference with ordinary chan sources.
/// Fake transports and a manual clock only; no network.
/// </summary>
public sealed class BooruHostHttpContractTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ExplicitBrowserChallengeStopsBeforeOrdinaryStatusHandling(HttpStatusCode status)
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(status, "<html>Browser check</html>");
            try
            {
                response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            var failure = Assert.IsType<HostHttpFailure>(await rig.Send(job).WaitAsync(Bound));
            Assert.Equal("browser-challenge", failure.Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Marked429KeepsRetryAfterForSecondJob(bool fromMedia)
    {
        TimeSpan retryAfter = TimeSpan.FromSeconds(90);
        using Rig rig = new((n, _, _) =>
        {
            if (n != 1) return Task.FromResult(Response(HttpStatusCode.OK, "[]"));
            HttpResponseMessage response = new(HttpStatusCode.TooManyRequests);
            try
            {
                response.Content = new StreamContent(new ThrowingBody(httpException: false));
                response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
                response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        DateTimeOffset retryAt = rig.Clock.GetUtcNow() + retryAfter;
        if (fromMedia)
        {
            SourceDescription source = Source();
            Uri uri = new(source.BaseUri, "original.jpg");
            using HttpResponseMessage response = await rig.Http.SendMediaAsync(source, uri,
                () => rig.Transport.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead), waitForCooldown: false, default)
                .WaitAsync(Bound);
            Assert.Throws<BrowserChallengeException>(() => BrowserChallengeException.ThrowIfPresent(response));
        }
        else
        {
            BooruJob first = rig.Services.OpenJob();
            try
            {
                HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(first).WaitAsync(Bound));
                Assert.Equal(BrowserChallengeException.Code, failure.Failure.Code);
                Assert.Null(first.CooldownStop);
            }
            finally { rig.Services.CloseJob(first); }
        }

        rig.Clock.Advance(retryAfter - TimeSpan.FromSeconds(1));
        BooruJob second = rig.Services.OpenJob();
        try
        {
            HostHttpDeferred deferred = Assert.IsType<HostHttpDeferred>(await rig.Send(second).WaitAsync(Bound));
            Assert.Equal("booru-cooldown", deferred.ReasonCode);
            Assert.Equal(429, deferred.HttpStatusCode);
            Assert.Equal(retryAt, deferred.RetryAt);
            Assert.Equal(0, second.Sends);
            Assert.Equal(1, rig.Sends);

            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.IsType<HostHttpResponse>(await rig.Send(second).WaitAsync(Bound));
            Assert.Equal(2, rig.Sends);
        }
        finally { rig.Services.CloseJob(second); }
    }

    [Fact]
    public async Task MarkedHtml200ReturnsBrowserChallengeAndFencesSecondJobForSixtySeconds()
    {
        using Rig rig = new((n, _, _) =>
        {
            if (n != 1) return Task.FromResult(Response(HttpStatusCode.OK, "[]"));
            HttpResponseMessage response = new(HttpStatusCode.OK);
            try
            {
                response.Content = new StreamContent(new ThrowingBody(httpException: false));
                response.Content.Headers.ContentType = new("text/html");
                response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                return Task.FromResult(response);
            }
            catch { response.Dispose(); throw; }
        });
        BooruJob first = rig.Services.OpenJob();
        try
        {
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(first).WaitAsync(Bound));
            Assert.Equal(BrowserChallengeException.Code, failure.Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(first); }

        rig.Clock.Advance(TimeSpan.FromSeconds(59));
        BooruJob second = rig.Services.OpenJob();
        try
        {
            HostHttpFailure blocked = Assert.IsType<HostHttpFailure>(await rig.Send(second).WaitAsync(Bound));
            Assert.Equal("http-challenge", blocked.Failure.Code);
            Assert.Equal(0, second.Sends);
            Assert.Equal(1, rig.Sends);

            rig.Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.IsType<HostHttpResponse>(await rig.Send(second).WaitAsync(Bound));
            Assert.Equal(1, second.Sends);
            Assert.Equal(2, rig.Sends);
        }
        finally { rig.Services.CloseJob(second); }
    }

    [Fact]
    public async Task SafebooruDapiEmptyHtml200FailsClosed()
    {
        SourceDescription source = new("safebooruorg", "Safebooru", new("https://safebooru.org/"),
            SourceCapabilities.PostSearch, [], [new("safebooru.org", HttpHostPurpose.Metadata)],
            new("1", []), PostOrderKind.DecimalPostId) { BooruProfile = BooruMultiSourceHostTests.EngineProfile() };
        BooruSearchRequest search = new(source.SourceId, "cat", 1, 1);
        HostHttpRequest request = new(source.SourceId, HostHttpMethod.Get,
            new("https://safebooru.org/index.php?page=dapi&s=post&q=index&json=1&tags=cat&pid=0&limit=1"));
        List<Uri> sent = [];
        using Handler handler = new((outgoing, _) =>
        {
            sent.Add(outgoing.RequestUri!);
            HttpResponseMessage response = Response(HttpStatusCode.OK, string.Empty);
            response.Content.Headers.ContentType = new("text/html");
            return Task.FromResult(response);
        });
        using HttpClient transport = new(handler);
        using BooruHostHttp host = new(transport, new RequestPolicyState(new ManualClock()), [source]);
        BooruHostServices services = new(new Inner(), host);
        BooruJob job = services.OpenJob();
        try
        {
            PluginOperationContext operation = services.BindOperation(job.Operation, search, source, default);
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(
                await services.SendHttpAsync(request, operation, default).WaitAsync(Bound));
            Assert.Equal("http-challenge", failure.Failure.Code);
            Assert.Equal(200, failure.Failure.HttpStatusCode);
            Assert.Equal(request.Url, Assert.Single(sent));
            Assert.True(services.TryGetCooldown(source.SourceId, out _));
        }
        finally { services.CloseJob(job); }
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("application/json")]
    public async Task ChallengeTerminatesRetryAndTemporarilyFencesNewJobs(string contentType)
    {
        using Rig rig = new((attempt, _, _) =>
        {
            if (attempt == 1) return Task.FromResult(Response(HttpStatusCode.ServiceUnavailable, "{}"));
            HttpResponseMessage response = Response(HttpStatusCode.OK, "\uFEFF \n<!DOCTYPE html><html>challenge</html>");
            response.Content.Headers.ContentType = new(contentType);
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        BooruJob replacement = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay, Bound);
            rig.Clock.Advance(BooruHostHttp.RetryDelay);
            AssertChallenge(await pending.WaitAsync(Bound));
            AssertChallenge(await rig.Send(job).WaitAsync(Bound));
            AssertChallenge(await rig.Send(replacement).WaitAsync(Bound));
            Assert.Equal(2, rig.Sends);

            rig.Clock.Advance(BooruHostHttp.MinimumCooldown);
            AssertChallenge(await rig.Send(replacement).WaitAsync(Bound));
            Assert.Equal(3, rig.Sends);
        }
        finally
        {
            rig.Services.CloseJob(job);
            rig.Services.CloseJob(replacement);
        }

        static void AssertChallenge(HostHttpResult result)
        {
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(result);
            Assert.Equal("http-challenge", failure.Failure.Code);
            Assert.Equal(200, failure.Failure.HttpStatusCode);
        }
    }

    [Fact]
    public async Task CredentialsReachOnlyBoundMetadataAndNeverOriginalMedia()
    {
        SourceDescription source = Source() with
        {
            HttpHosts = [new("danbooru.test", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia),
                new("second.test", HttpHostPurpose.Metadata)]
        };
        Uri origin = source.BaseUri;
        ManualClock clock = new();
        RequestPolicyState policy = new(clock);
        AuthenticationHeaderValue credential = new("Basic", "Zml4dHVyZTp4");
        List<(Uri Uri, AuthenticationHeaderValue? Authorization)> seen = [];
        using Handler handler = new((request, _) =>
        {
            seen.Add((request.RequestUri!, request.Headers.Authorization));
            if (request.RequestUri!.AbsolutePath == "/posts/42.json")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri("https://second.test/posts/42.json") }
                });
            if (request.Headers.IfNoneMatch.Count != 0)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified)
                {
                    Headers = { ETag = new("\"x\"") }
                });
            string? encoding = request.RequestUri.AbsolutePath == "/posts.json" ? "identity" : null;
            return Task.FromResult(Response(HttpStatusCode.OK, "{}"u8.ToArray(), encoding));
        });
        using HttpClient transport = new(handler);
        using AccountFixture account = new(source);
        await account.ConfirmAsync();
        using BooruHostHttp host = new(transport, policy, [source]);
        BooruHostServices services = new(new Inner(), host, account.Binding, _ => account.Scope);
        using HttpClient media = PluginOriginalMediaHttp.CreateClient(transport, source, policy);
        BooruJob job = services.OpenJob();
        try
        {
            BooruSearchRequest typed = new(source.SourceId, "cat", 1, 20);
            HostHttpRequest metadata = new(source.SourceId, HostHttpMethod.Get, new(origin, "posts.json?tags=cat&page=1&limit=20"));
            HostHttpRequest secondTarget = metadata with { Url = new("https://second.test/posts.json?tags=cat&page=1&limit=20") };
            Assert.IsType<HostHttpFailure>(await SendBoundAsync(secondTarget, typed));
            Assert.IsType<HostHttpFailure>(await SendBoundAsync(metadata, typed with { Query = "dog" }));
            Assert.IsType<HostHttpFailure>(await SendBoundAsync(metadata with { Url = new(origin, "image.jpg") }, typed));
            Assert.Equal(0, account.Store.ReadCount);
            Assert.Empty(seen);

            HostHttpResponse authenticated = Assert.IsType<HostHttpResponse>(await SendBoundAsync(metadata, typed));
            Assert.Equal("{}"u8.ToArray(), authenticated.Body);
            Assert.Equal((metadata.Url, credential), Assert.Single(seen));

            using HttpResponseMessage downloaded = await media.GetAsync(new Uri(origin, "image.jpg")).WaitAsync(Bound);
            Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
            Assert.Null(seen[^1].Authorization);

            clock.Advance(BooruHostHttp.MinimumStartSpacing);
            Assert.IsType<HostHttpResponse>(await host.SendAsync(metadata, source, job, default));
            Assert.Null(seen[^1].Authorization);

            clock.Advance(BooruHostHttp.MinimumStartSpacing);
            HostHttpRequest post = metadata with { Url = new(origin, "posts/42.json") };
            HostHttpFailure redirected = Assert.IsType<HostHttpFailure>(await SendBoundAsync(post,
                new BooruPostRequest(new(source.SourceId, "42"))));
            Assert.Equal("http-redirect", redirected.Failure.Code);
            Assert.Equal((post.Url, credential), seen[^1]);
            Assert.Equal(4, seen.Count);
            Assert.Equal(2, account.Store.ReadCount);

            clock.Advance(BooruHostHttp.MinimumStartSpacing);
            HostHttpFailure echoedValidator = Assert.IsType<HostHttpFailure>(await SendBoundAsync(
                metadata with { Validators = new SourceValidators("\"old\"", null) }, typed));
            Assert.Equal("http-network", echoedValidator.Failure.Code);
            Assert.Equal(304, echoedValidator.Failure.HttpStatusCode);
            Assert.Equal(3, account.Store.ReadCount);
        }
        finally { services.CloseJob(job); }

        Task<HostHttpResult> SendBoundAsync(HostHttpRequest request, object typed) =>
            services.SendHttpAsync(request, services.BindOperation(job.Operation, typed, source, default), default);
    }

    [Theory]
    [InlineData("spacing")]
    [InlineData("transport")]
    [InlineData("late-result")]
    public async Task AccountGenerationChangeRefusesWaitingSendsAndLateResults(string phase)
    {
        bool waitingForSpacing = phase == "spacing";
        ManualClock clock = new();
        SourceDescription source = Source();
        using AccountFixture account = new(source);
        await account.ConfirmAsync();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int sends = 0;
        using Handler handler = new(async (_, token) =>
        {
            Interlocked.Increment(ref sends);
            if (!waitingForSpacing)
            {
                entered.TrySetResult();
                if (phase == "transport") await reply.Task.WaitAsync(token);
                else await reply.Task;
            }
            return Response(HttpStatusCode.OK, "{}");
        });
        using HttpClient transport = new(handler);
        using BooruHostHttp host = new(transport, new RequestPolicyState(clock), [source]);
        BooruHostServices services = new(new Inner(), host, account.Binding, _ => account.Scope);
        BooruJob job = services.OpenJob();
        try
        {
            if (waitingForSpacing) Assert.IsType<HostHttpResponse>(await host.SendAsync(Get(), source, job, default));
            HostHttpRequest request = Get() with { Url = new(source.BaseUri, "posts.json?tags=cat&page=1&limit=20") };
            PluginOperationContext operation = services.BindOperation(job.Operation,
                new BooruSearchRequest(source.SourceId, "cat", 1, 20), source, default);
            Task<HostHttpResult> pending = services.SendHttpAsync(request, operation, default);
            if (waitingForSpacing) await clock.WaitForTimerAsync(BooruHostHttp.MinimumStartSpacing, Bound);
            else await entered.Task.WaitAsync(Bound);

            Assert.Equal(BooruAccountState.Anonymous, (await account.Binding.RevokeAsync()).State);
            if (phase == "late-result") reply.TrySetResult();
            HostHttpFailure invalidated = Assert.IsType<HostHttpFailure>(await pending.WaitAsync(Bound));
            Assert.Equal("source_unavailable", invalidated.Failure.Code);
            Assert.Equal(1, Volatile.Read(ref sends));
        }
        finally
        {
            reply.TrySetResult();
            services.CloseJob(job);
        }
    }

    private sealed class AccountFixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("booru-account-contract-").FullName;
        private readonly ProfileLease _lease;
        internal BooruSecretStoreTests.FakeStore Store { get; } = new();
        internal BooruAccountBinding Binding { get; }
        internal BooruAccountScope Scope { get; }

        internal AccountFixture(SourceDescription source)
        {
            Scope = BooruAccountScope.Create("plugin", "revision", source.SourceId, "default", source.BaseUri);
            _lease = ProfileLease.Acquire(_root);
            Binding = new(_lease, Store);
        }

        internal async Task ConfirmAsync() =>
            Assert.Equal(BooruAccountState.Ready, (await Binding.ConfirmAsync(Scope, "fixture", "x"u8.ToArray())).State);

        public void Dispose()
        {
            _lease.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class Rig : IDisposable
    {
        internal readonly ManualClock Clock = new();
        private readonly Handler _handler;
        internal readonly HttpClient Transport;
        internal readonly BooruHostHttp Http;
        internal readonly BooruHostServices Services;
        internal readonly List<HttpRequestMessage> Seen = [];
        internal int Sends;

        internal Rig(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            Func<TimeSpan>? maximumCooldownProvider = null)
        {
            _handler = new Handler((request, token) =>
            {
                int n = Interlocked.Increment(ref Sends);
                lock (Seen) Seen.Add(request);
                return respond(n, request, token);
            });
            Transport = new HttpClient(_handler, disposeHandler: false);
            Http = new BooruHostHttp(Transport, new RequestPolicyState(Clock), [Source(), Other(), ChanSource()],
                maximumCooldownProvider: maximumCooldownProvider);
            Services = new BooruHostServices(new Inner(), Http);
        }

        internal Task<HostHttpResult> Send(BooruJob job, HostHttpRequest? request = null, CancellationToken token = default) =>
            Services.SendHttpAsync(request ?? Get(), job.Operation, token);

        public void Dispose() { Http.Dispose(); Transport.Dispose(); _handler.Dispose(); }
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    [InlineData(410, false)]
    [InlineData(401, true)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(410, true)]
    public async Task TerminalStatusDoesNotRetryWhenItsBodyThrows(int status, bool httpException)
    {
        using Rig rig = new((_, _, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        { Content = new StreamContent(new ThrowingBody(httpException)) }));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            // No clock advance: a mistaken retry cannot finish this await.
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(job).WaitAsync(Bound));
            Assert.Equal("http-network", failure.Failure.Code);
            Assert.Equal(status, failure.Failure.HttpStatusCode);
            Assert.Equal(1, rig.Sends);
            Assert.Equal(1, job.Sends);
            Assert.False(rig.Clock.HasTimer(BooruHostHttp.RetryDelay));
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task RateLimitedJobNeverResumesButNewJobsRespectSourceCooldown()
    {
        using Rig rig = new((n, _, _) => Task.FromResult(Response(n == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, "[]")));
        BooruJob old = rig.Services.OpenJob();
        BooruJob? fresh = null;
        try
        {
            HostHttpDeferred deferred = Assert.IsType<HostHttpDeferred>(await rig.Send(old));
            Assert.False(old.IsOpen);
            Assert.True(old.Token.IsCancellationRequested);
            fresh = rig.Services.OpenJob();
            Assert.Equal(deferred.RetryAt, Assert.IsType<HostHttpDeferred>(await rig.Send(fresh)).RetryAt);
            Assert.Equal(0, fresh.Sends);
            Assert.Equal(1, rig.Sends);
            rig.Clock.Advance(BooruHostHttp.MinimumCooldown);
            Assert.Equal("booru-job", Assert.IsType<HostHttpFailure>(await rig.Send(old)).Failure.Code);
            Assert.IsType<HostHttpResponse>(await rig.Send(fresh));
            Assert.Equal(2, rig.Sends);
            Assert.Equal(1, old.Sends);
        }
        finally
        {
            rig.Services.CloseJob(old);
            if (fresh is not null) rig.Services.CloseJob(fresh);
        }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task UnsupportedOuterEncodingAfterBuildingADecoderIsTerminal(string inner)
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.OK, Encode([1, 2, 3], inner));
            response.Content.Headers.ContentEncoding.Add("zstd");
            response.Content.Headers.ContentEncoding.Add(inner);
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("http-encoding", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public void PartialDecoderChainDisposesItsInputExactlyOnce(string inner)
    {
        using DisposalStream input = new();
        Assert.NotNull(Record.Exception(() => BooruHostHttp.CreateDecoder(input, ["zstd", inner])));
        Assert.Equal(1, input.DisposeCalls); // proves disposal traversed the already constructed wrapper
    }

    private sealed class DisposalStream : MemoryStream
    {
        internal int DisposeCalls;
        protected override void Dispose(bool disposing) { if (disposing) ++DisposeCalls; base.Dispose(disposing); }
    }

    private sealed class ThrowingBody(bool httpException) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(httpException ? new HttpRequestException("synthetic body failure") : new IOException("synthetic body failure"));
    }

    // ---------- Redirect = 0 ----------

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task EveryRedirectStatusIsTerminalAndSentExactlyOnce(HttpStatusCode status)
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(status, "r");
            response.Headers.Location = new("https://danbooru.test/posts.json?page=2");
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(job));
            Assert.Equal("http-redirect", failure.Failure.Code);
            Assert.Equal((int)status, failure.Failure.HttpStatusCode);
            Assert.Equal(1, rig.Sends);
            Assert.Equal(1, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task TransportThatFollowedARedirectIsRejectedEvenWithOkStatus()
    {
        using HttpRequestMessage redirectedRequest = new(HttpMethod.Get, "https://evil.test/posts.json");
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.OK, "{}");
            response.RequestMessage = redirectedRequest;
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("http-redirect", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task OffHostEndpointNeverReachesTransport()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "{}")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            HostHttpRequest request = new("danbooru", HostHttpMethod.Get, new("https://evil.test/posts.json"));
            Assert.IsType<HostHttpFailure>(await rig.Send(job, request));
            Assert.Equal(0, rig.Sends);
            Assert.Equal(0, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- Endpoint allowlist: fail closed ----------

    [Theory]
    [InlineData("https://danbooru.test/posts.json")]
    [InlineData("https://danbooru.test/posts.json?tags=cat%20rating%3Ag&page=b123&limit=20")]
    [InlineData("https://danbooru.test/posts/12345.json")]
    public async Task DanbooruEndpointsAreAllowedAsBefore(string url)
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "{}")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpResponse>(await rig.Send(job, new("danbooru", HostHttpMethod.Get, new(url))));
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData("https://danbooru.test/users.json")]
    [InlineData("https://danbooru.test/posts.json?login=x")]
    public async Task DanbooruPathsOutsideTheProfileAreStillRefused(string url)
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "{}")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpFailure>(await rig.Send(job, new("danbooru", HostHttpMethod.Get, new(url))));
            Assert.Equal(0, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData("https://other.test/posts.json")]
    [InlineData("https://other.test/index.php?page=dapi&s=post&q=index")]
    public async Task PostSearchSourceWithoutEndpointProfileIsRejectedBeforeTheTransport(string url)
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "{}")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(job, new("other", HostHttpMethod.Get, new(url))));
            Assert.Equal("http-request", failure.Failure.Code);
            Assert.Equal(0, rig.Sends);
            Assert.Equal(0, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- Retry budget: max 20 sends including retries ----------

    [Fact]
    public async Task RetryConsumesTheTwentySendBudgetAndIsRefusedWhenExhausted()
    {
        using Rig rig = new((n, _, _) => Task.FromResult(Response(
            n < BooruHostHttp.MaximumSendsPerJob ? HttpStatusCode.OK : HttpStatusCode.BadGateway, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            for (int i = 1; i < BooruHostHttp.MaximumSendsPerJob; ++i)
            {
                Assert.IsType<HostHttpResponse>(await rig.Send(job));
                rig.Clock.Advance(TimeSpan.FromSeconds(1));
            }
            Task<HostHttpResult> last = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == BooruHostHttp.MaximumSendsPerJob);
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay);
            rig.Clock.Advance(BooruHostHttp.RetryDelay);
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await last.WaitAsync(Bound));
            Assert.Equal("booru-budget", failure.Failure.Code);
            Assert.Equal(502, failure.Failure.HttpStatusCode);
            Assert.Equal(20, rig.Sends);
            Assert.Equal(20, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task TransportRetryAlsoConsumesBudgetAndCountsAsASecondSend()
    {
        using Rig rig = new((n, _, _) => n == 1
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("boom"))
            : Task.FromResult(Response(HttpStatusCode.OK, "ok")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay);
            rig.Clock.Advance(BooruHostHttp.RetryDelay);
            Assert.IsType<HostHttpResponse>(await pending.WaitAsync(Bound));
            Assert.Equal(2, rig.Sends);
            Assert.Equal(2, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task SecondTransportFailureIsNetworkFailureWithoutThirdSend()
    {
        using Rig rig = new((_, _, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("boom")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay);
            rig.Clock.Advance(BooruHostHttp.RetryDelay);
            Assert.Equal("http-network", Assert.IsType<HostHttpFailure>(await pending.WaitAsync(Bound)).Failure.Code);
            Assert.Equal(2, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- 502/503 retry timing ----------

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, 0)]
    [InlineData(HttpStatusCode.BadGateway, 10)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 10)]
    public async Task RetryAfterLongerThanTwoSecondsIsHonoredAndZeroStillWaitsTwoSeconds(HttpStatusCode status,
        int retryAfterSeconds)
    {
        TimeSpan header = TimeSpan.FromSeconds(retryAfterSeconds);
        TimeSpan expected = retryAfterSeconds == 0 ? BooruHostHttp.RetryDelay : header;
        using Rig rig = new((n, _, _) =>
        {
            HttpResponseMessage response = Response(n == 1 ? status : HttpStatusCode.OK, "x");
            if (n == 1) response.Headers.RetryAfter = new RetryConditionHeaderValue(header);
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            await rig.Clock.WaitForTimerAsync(expected);
            rig.Clock.Advance(expected - TimeSpan.FromMilliseconds(1));
            await Task.Delay(20);
            Assert.Equal(1, rig.Sends);
            rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.IsType<HostHttpResponse>(await pending.WaitAsync(Bound));
            Assert.Equal(2, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task FinalFiveOhThreeRetryAfterIsNormalizedToTheLiveCap()
    {
        using Rig rig = new((n, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.ServiceUnavailable, "x");
            if (n == 2) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromDays(30));
            return Task.FromResult(response);
        }, () => TimeSpan.FromHours(1));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay);
            rig.Clock.Advance(BooruHostHttp.RetryDelay);
            HostHttpResponse response = Assert.IsType<HostHttpResponse>(await pending.WaitAsync(Bound));
            Assert.Equal(503, response.StatusCode);
            Assert.Equal("3600", response.Headers["Retry-After"]);
            Assert.Equal(2, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task RetryAfterBeyondTheJobDeadlineFailsAsBudgetWithoutWaitingOrRetrying()
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.ServiceUnavailable, "x");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            HostHttpFailure failure = Assert.IsType<HostHttpFailure>(await rig.Send(job).WaitAsync(Bound));
            Assert.Equal("booru-budget", failure.Failure.Code);
            Assert.Equal(503, failure.Failure.HttpStatusCode);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task RetryWouldLandOnTheDeadlineIsRefusedAtTheEdge()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.BadGateway, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            // now + 2 s == deadline: retryAt >= deadline is a refusal.
            rig.Clock.Advance(BooruHostHttp.MaximumJobLifetime - BooruHostHttp.RetryDelay);
            Assert.Equal("booru-budget", Assert.IsType<HostHttpFailure>(await rig.Send(job).WaitAsync(Bound)).Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task OtherServerErrorsAreNeverRetried()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.GatewayTimeout, HttpStatusCode.BadRequest })
        {
            using Rig rig = new((_, _, _) => Task.FromResult(Response(status, "x")));
            BooruJob job = rig.Services.OpenJob();
            try
            {
                Assert.Equal((int)status, Assert.IsType<HostHttpResponse>(await rig.Send(job).WaitAsync(Bound)).StatusCode);
                Assert.Equal(1, rig.Sends);
            }
            finally { rig.Services.CloseJob(job); }
        }
    }

    // ---------- 120 s deadline ----------

    [Fact]
    public async Task JobDeadlineAbortsAnInFlightHeaderWaitBeforeTheFifteenSecondWindow()
    {
        using Rig rig = new((_, _, token) => BlockUntilCancelled(token));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(110));
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            rig.Clock.Advance(TimeSpan.FromSeconds(10)); // 15 s window is clamped to the 120 s deadline
            Assert.Equal("booru-budget", Assert.IsType<HostHttpFailure>(await pending.WaitAsync(Bound)).Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task ExactlyAtDeadlineNoSendIsReserved()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            rig.Clock.Advance(BooruHostHttp.MaximumJobLifetime);
            Assert.Equal("booru-budget", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.Equal(0, rig.Sends);
            Assert.Equal(0, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- 429 cooldown ----------

    [Fact]
    public async Task TooManyRequestsEnforcesSixtySecondFloorAndIsNotRetried()
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests, "x");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            DateTimeOffset start = rig.Clock.GetUtcNow();
            HostHttpDeferred deferred = Assert.IsType<HostHttpDeferred>(await rig.Send(job));
            Assert.Equal(start + BooruHostHttp.MinimumCooldown, deferred.RetryAt);
            Assert.Equal("booru-cooldown", deferred.ReasonCode);
            Assert.Equal(429, deferred.HttpStatusCode);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData(1, 3600)]
    [InlineData(24, 86400)]
    [InlineData(168, 604800)]
    public async Task RetryAfterCooldownIsCappedByTheConfiguredBound(int configuredHours, int expectedSeconds)
    {
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests, "busy");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromDays(30));
            return Task.FromResult(response);
        }, () => TimeSpan.FromHours(configuredHours));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            DateTimeOffset now = rig.Clock.GetUtcNow();
            HostHttpDeferred deferred = Assert.IsType<HostHttpDeferred>(await rig.Send(job));
            Assert.Equal(now.AddSeconds(expectedSeconds), deferred.RetryAt);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task LoweringTheLiveCapShortensAnExistingInMemoryFence()
    {
        TimeSpan maximum = TimeSpan.FromHours(168);
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.TooManyRequests, "busy");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromDays(30));
            return Task.FromResult(response);
        }, () => maximum);
        BooruJob first = rig.Services.OpenJob();
        try
        {
            Assert.Equal(rig.Clock.GetUtcNow() + TimeSpan.FromHours(168),
                Assert.IsType<HostHttpDeferred>(await rig.Send(first)).RetryAt);
        }
        finally { rig.Services.CloseJob(first); }

        maximum = TimeSpan.FromHours(1);
        BooruJob shortened = rig.Services.OpenJob();
        try
        {
            HostHttpDeferred deferred = Assert.IsType<HostHttpDeferred>(await rig.Send(shortened));
            Assert.Equal(rig.Clock.GetUtcNow() + TimeSpan.FromHours(1), deferred.RetryAt);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(shortened); }
    }

    [Fact]
    public async Task ResetCooldownClearsOnlyTheHostFenceAndPreservesPacing()
    {
        using Rig rig = new((n, _, _) => Task.FromResult(Response(
            n == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, "ok")));
        BooruJob limited = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpDeferred>(await rig.Send(limited));
            Assert.True(rig.Services.ResetCooldown("danbooru"));
            Assert.Equal(1, rig.Sends); // reset itself never starts HTTP
            BooruJob fresh = rig.Services.OpenJob();
            try
            {
                Task<HostHttpResult> pending = rig.Send(fresh);
                await rig.Clock.WaitForTimerAsync(BooruHostHttp.MinimumStartSpacing);
                Assert.Equal(1, rig.Sends); // the existing start-spacing fence survived reset
                rig.Clock.Advance(BooruHostHttp.MinimumStartSpacing);
                Assert.IsType<HostHttpResponse>(await pending.WaitAsync(Bound));
                Assert.Equal(2, rig.Sends);
            }
            finally { rig.Services.CloseJob(fresh); }
        }
        finally { rig.Services.CloseJob(limited); }
    }

    [Fact]
    public async Task ResetTransactionHoldsTheHostGateUntilDurableCallerCommits()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "ok")));
        BooruHostHttp.CooldownReset reset = rig.Http.BeginCooldownReset("danbooru")
            ?? throw new InvalidOperationException("The declared Danbooru source must have a reset transaction.");
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await Task.Yield();
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, rig.Sends);

            Assert.True(reset.Commit());
            Assert.IsType<HostHttpResponse>(await pending.WaitAsync(Bound));
            Assert.Equal(1, rig.Sends);
        }
        finally
        {
            reset.Dispose();
            rig.Services.CloseJob(job);
        }
    }

    [Fact]
    public async Task CooldownHonorsRetryAfterDateAndSpansJobsUntilItElapses()
    {
        bool limited = true;
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(limited ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, "x");
            if (limited) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(300));
            return Task.FromResult(response);
        });
        DateTimeOffset start = rig.Clock.GetUtcNow();
        BooruJob first = rig.Services.OpenJob();
        try { Assert.Equal(start.AddSeconds(300), Assert.IsType<HostHttpDeferred>(await rig.Send(first)).RetryAt); }
        finally { rig.Services.CloseJob(first); }

        limited = false;
        rig.Clock.Advance(TimeSpan.FromSeconds(299));
        BooruJob second = rig.Services.OpenJob();
        try
        {
            HostHttpDeferred still = Assert.IsType<HostHttpDeferred>(await rig.Send(second));
            Assert.Equal(start.AddSeconds(300), still.RetryAt);
            Assert.Equal(1, rig.Sends);
            Assert.Equal(0, second.Sends);
            Assert.True(rig.Http.TryGetCooldown("danbooru", out DateTimeOffset reported));
            Assert.Equal(start.AddSeconds(300), reported);
        }
        finally { rig.Services.CloseJob(second); }

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        BooruJob third = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpResponse>(await rig.Send(third));
            Assert.Equal(2, rig.Sends);
            Assert.False(rig.Http.TryGetCooldown("danbooru", out _));
        }
        finally { rig.Services.CloseJob(third); }
    }

    [Fact]
    public async Task CooldownIsPerSourceAndDoesNotBlockChanForwarding()
    {
        using Rig rig = new((_, request, _) => Task.FromResult(Response(
            request.RequestUri!.Host == "danbooru.test" ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpDeferred>(await rig.Send(job));
            rig.Clock.Advance(BooruHostHttp.MinimumStartSpacing);
            // A PostSearch source without a host endpoint profile is refused before the transport (fail closed),
            // so it neither sends nor shares the Danbooru cooldown.
            HostHttpRequest other = new("other", HostHttpMethod.Get, new("https://other.test/index.php"));
            BooruJob otherJob = rig.Services.OpenJob();
            try { Assert.Equal("http-request", Assert.IsType<HostHttpFailure>(await rig.Send(otherJob, other)).Failure.Code); }
            finally { rig.Services.CloseJob(otherJob); }
            Assert.False(rig.Http.TryGetCooldown("other", out _));
            Assert.Equal(1, rig.Sends);

            int before = job.Sends;
            HostHttpRequest ordinary = new("chan", HostHttpMethod.Get, new("https://chan.test/a"));
            Assert.IsType<HostHttpFailure>(await rig.Send(job, ordinary));
            HostHttpResponse chan = Assert.IsType<HostHttpResponse>(
                await rig.Services.SendHttpAsync(ordinary, new("chan-resource", 1), default));
            Assert.Equal("inner", Encoding.UTF8.GetString(chan.Body));
            Assert.Equal(before, job.Sends); // chan traffic never spends the booru job budget
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- Wire / decompression limits ----------

    [Fact]
    public async Task AcceptEncodingIsIdentityOnly()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "{}")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpResponse>(await rig.Send(job));
            HttpRequestMessage seen = rig.Seen[0];
            Assert.Equal(["identity"], seen.Headers.AcceptEncoding.Select(static e => e.Value));
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task BodiesExactlyAtTheWireAndDecodedLimitsAreAccepted()
    {
        byte[] wire = new byte[BooruHostHttp.MaximumWireBytes];
        using (Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, wire))))
        {
            BooruJob job = rig.Services.OpenJob();
            try { Assert.Equal(wire.Length, Assert.IsType<HostHttpResponse>(await rig.Send(job)).Body.Length); }
            finally { rig.Services.CloseJob(job); }
        }

        byte[] decoded = new byte[BooruHostHttp.MaximumDecodedBytes];
        byte[] compressed = Encode(decoded, "gzip");
        Assert.True(compressed.Length < BooruHostHttp.MaximumWireBytes);
        using Rig gz = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, compressed, "gzip")));
        BooruJob gzJob = gz.Services.OpenJob();
        try { Assert.Equal(decoded.Length, Assert.IsType<HostHttpResponse>(await gz.Send(gzJob)).Body.Length); }
        finally { gz.Services.CloseJob(gzJob); }
    }

    [Fact]
    public async Task IdentityBodyIsByteExactAndAvoidsAtLeastOneBodyOfAllocationsPerResponse()
    {
        const int repeats = 8;
        byte[] body = new byte[BooruHostHttp.MaximumWireBytes];
        new Random(6302).NextBytes(body);
        body[0] = (byte)'{';
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, body, "identity")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.IsType<HostHttpResponse>(await rig.Send(job).WaitAsync(Bound)); // Warm regular host path.
            MeasureOriginalIdentityBuffers(body);
            long original = 0;
            long current = 0;
            for (int index = 0; index < repeats; index++)
            {
                original += MeasureOriginalIdentityBuffers(body);
                rig.Clock.Advance(BooruHostHttp.MinimumStartSpacing);
                long start = GC.GetAllocatedBytesForCurrentThread();
                Task<HostHttpResult> pending = rig.Send(job);
                Assert.True(pending.IsCompletedSuccessfully);
                HostHttpResult result = await pending;
                current += GC.GetAllocatedBytesForCurrentThread() - start;
                Assert.Equal(body, Assert.IsType<HostHttpResponse>(result).Body);
            }

            Assert.True(original - current >= (long)body.Length * repeats);
            output.WriteLine($"{repeats} responses of {body.Length} bytes: "
                + $"{original / repeats} allocated bytes per original buffer path -> {current / repeats} per full host call.");
        }
        finally { rig.Services.CloseJob(job); }
    }

    // Measure the original two-pass buffering separately. This leaves the original
    // host overhead out of the comparison and therefore understates the saving.
    private static long MeasureOriginalIdentityBuffers(byte[] body)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        using MemoryStream raw = new(body, writable: false);
        using MemoryStream wire = new();
        byte[] chunk = new byte[64 * 1024];
        Copy(raw, wire, chunk);
        using MemoryStream decoded = new(wire.ToArray(), writable: false);
        using MemoryStream output = new();
        Copy(decoded, output, chunk);
        GC.KeepAlive(output.ToArray());
        return GC.GetAllocatedBytesForCurrentThread() - start;

        static void Copy(MemoryStream input, MemoryStream target, byte[] chunk)
        {
            int count;
            while ((count = input.Read(chunk)) != 0)
                target.Write(chunk.AsSpan(0, count));
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("identity", 0)]
    [InlineData("IDENTITY, identity", 200)]
    public async Task IdentityAndAbsentEncodingPreserveHeadersWithMissingOrInaccurateLengths(string? encodings, int? length)
    {
        byte[] body = "{\"known\":true}"u8.ToArray();
        DateTimeOffset modified = DateTimeOffset.UnixEpoch;
        using Rig rig = new((_, _, _) =>
        {
            TrackingContent content = new() { DeclaredLength = length, Body = body };
            foreach (string encoding in encodings?.Split(", ") ?? [])
                content.Headers.ContentEncoding.Add(encoding);
            content.Headers.ContentType = new("application/json");
            content.Headers.LastModified = modified;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
                Headers = { ETag = new("\"metadata\""), CacheControl = new() { MaxAge = TimeSpan.FromSeconds(30) } }
            });
        });
        BooruJob job = rig.Services.OpenJob();
        try
        {
            HostHttpResponse response = Assert.IsType<HostHttpResponse>(await rig.Send(job));
            Assert.Equal(body, response.Body);
            Assert.Equal(new SourceValidators("\"metadata\"", modified), response.Validators);
            Assert.Equal("application/json", response.Headers["Content-Type"]);
            Assert.Equal("max-age=30", response.Headers["Cache-Control"]);
            Assert.False(response.Headers.ContainsKey("Content-Length"));
            Assert.False(response.Headers.ContainsKey("Content-Encoding"));
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task ActualIdentityBodyOneByteOverWireLimitIsRejectedDespiteLengthHint(int? length)
    {
        byte[] body = new byte[BooruHostHttp.MaximumWireBytes + 1];
        using TrackingContent content = new() { DeclaredLength = length, Body = body };
        content.Headers.ContentEncoding.Add("identity");
        using Rig rig = new((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("metadata-too-large", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.True(content.StreamOpened);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    [InlineData("GZIP")]
    public async Task SupportedEncodingsDecodeAndDecodedLimitIsEnforcedForEach(string encoding)
    {
        byte[] small = Encoding.UTF8.GetBytes("{\"ok\":true}");
        using (Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, Encode(small, encoding), encoding))))
        {
            BooruJob job = rig.Services.OpenJob();
            try { Assert.Equal(small, Assert.IsType<HostHttpResponse>(await rig.Send(job)).Body); }
            finally { rig.Services.CloseJob(job); }
        }

        byte[] bomb = Encode(new byte[BooruHostHttp.MaximumDecodedBytes + 1], encoding);
        using Rig big = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, bomb, encoding)));
        BooruJob bigJob = big.Services.OpenJob();
        try { Assert.Equal("metadata-too-large", Assert.IsType<HostHttpFailure>(await big.Send(bigJob)).Failure.Code); }
        finally { big.Services.CloseJob(bigJob); }
    }

    [Theory]
    [InlineData("br", "gzip")]
    [InlineData("identity", "identity")]
    public async Task StackedEncodingsDecodeInReverseOrderButMoreThanTwoAreRejected(string outer, string excess)
    {
        byte[] small = Encoding.UTF8.GetBytes("{\"stacked\":1}");
        byte[] gzip = Encode(small, "gzip");
        byte[] twice = outer == "identity" ? gzip : Encode(gzip, outer);
        using (Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.OK, twice);
            response.Content.Headers.ContentEncoding.Add("gzip");
            response.Content.Headers.ContentEncoding.Add(outer);
            return Task.FromResult(response);
        }))
        {
            BooruJob job = rig.Services.OpenJob();
            try { Assert.Equal(small, Assert.IsType<HostHttpResponse>(await rig.Send(job)).Body); }
            finally { rig.Services.CloseJob(job); }
        }

        using Rig three = new((_, _, _) =>
        {
            HttpResponseMessage response = Response(HttpStatusCode.OK, small);
            for (int index = 0; index < 3; index++) response.Content.Headers.ContentEncoding.Add(excess);
            return Task.FromResult(response);
        });
        BooruJob threeJob = three.Services.OpenJob();
        try { Assert.Equal("http-encoding", Assert.IsType<HostHttpFailure>(await three.Send(threeJob)).Failure.Code); }
        finally { three.Services.CloseJob(threeJob); }
    }

    [Theory]
    [InlineData("zstd")]
    [InlineData("compress")]
    public async Task UnknownEncodingIsRejectedAsEncodingFailure(string encoding)
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, [1, 2, 3], encoding)));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("http-encoding", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.Equal(1, rig.Sends); // not a transport failure: no retry
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task CorruptCompressedBodyIsEncodingFailureWithoutRetry(string encoding)
    {
        byte[] garbage = Enumerable.Range(0, 64).Select(static i => (byte)(0xA5 ^ i)).ToArray();
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, garbage, encoding)));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("http-encoding", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task OversizedDeclaredContentLengthIsRejectedBeforeAnyBodyByte()
    {
        using TrackingContent content = new() { DeclaredLength = BooruHostHttp.MaximumWireBytes + 1 };
        using Rig rig = new((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Assert.Equal("metadata-too-large", Assert.IsType<HostHttpFailure>(await rig.Send(job)).Failure.Code);
            Assert.False(content.StreamOpened);
            Assert.Equal(1, rig.Sends); // oversize is terminal, not retried
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- Timeout / cancellation ----------

    [Fact]
    public async Task HeaderWaitIsBoundedByFifteenSecondsAndNotRetried()
    {
        using Rig rig = new((_, _, token) => BlockUntilCancelled(token));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job);
            await EventuallyAsync(() => rig.Sends == 1);
            rig.Clock.Advance(BooruHostHttp.ResponseTimeout - TimeSpan.FromMilliseconds(1));
            await Task.Delay(20);
            Assert.False(pending.IsCompleted);
            rig.Clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal("http-timeout", Assert.IsType<HostHttpFailure>(await pending.WaitAsync(Bound)).Failure.Code);
            Assert.Equal(1, rig.Sends);
            Assert.Equal(1, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task HeadersCompletingAfterResponseDeadlineCannotReadBodyRetryOrStartCooldown(HttpStatusCode status)
    {
        ManualClock clock = new();
        using TrackingContent content = new();
        int sends = 0;
        using Handler transportHandler = new((_, token) =>
        {
            ++sends;
            // Model a transport completing successfully despite its cancellation token.
            clock.Advance(BooruHostHttp.ResponseTimeout);
            Assert.True(token.IsCancellationRequested);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        });
        using HttpClient transport = new(transportHandler, disposeHandler: false);
        using BooruHostHttp http = new(transport, new RequestPolicyState(clock), [Source()]);
        BooruHostServices services = new(new Inner(), http);
        BooruJob job = services.OpenJob();
        try
        {
            // A conditional 304 must not bypass the expired window either.
            HostHttpRequest request = Get() with { Validators = new SourceValidators("\"v1\"", null) };
            Task<HostHttpResult> pending = services.SendHttpAsync(request, job.Operation, default);
            Assert.True(pending.IsCompleted, "Expired headers must fail without a retry wait.");
            Assert.Equal("http-timeout", Assert.IsType<HostHttpFailure>(await pending.WaitAsync(Bound)).Failure.Code);
            Assert.Equal(1, sends);
            Assert.Equal(1, job.Sends);
            Assert.True(job.IsOpen);
            Assert.False(content.StreamOpened);
            Assert.False(clock.HasTimer(BooruHostHttp.RetryDelay));
            Assert.False(services.TryGetCooldown("danbooru", out _));
        }
        finally { services.CloseJob(job); }
    }

    [Fact]
    public async Task PreCancelledCallerNeverReachesTransportOrReservesASend()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.OK, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            using CancellationTokenSource cts = new();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Send(job, token: cts.Token));
            Assert.Equal(0, rig.Sends);
            Assert.Equal(0, job.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task CallerCancellationDuringIdentityBodyReadPropagatesWithoutRetry()
    {
        using BlockingIdentityBody body = new();
        using Rig rig = new((_, _, _) =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(body) };
            response.Content.Headers.ContentEncoding.Add("identity");
            return Task.FromResult(response);
        });
        BooruJob job = rig.Services.OpenJob();
        using CancellationTokenSource cancellation = new();
        try
        {
            Task<HostHttpResult> pending = rig.Send(job, token: cancellation.Token);
            await body.Started.Task.WaitAsync(Bound);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Bound));
            Assert.Equal(1, rig.Sends);
            Assert.True(body.WasDisposed);
        }
        finally { rig.Services.CloseJob(job); }
    }

    [Fact]
    public async Task CallerCancellationDuringRetryDelayPropagatesAndNeverSendsAgain()
    {
        using Rig rig = new((_, _, _) => Task.FromResult(Response(HttpStatusCode.BadGateway, "x")));
        BooruJob job = rig.Services.OpenJob();
        try
        {
            using CancellationTokenSource cts = new();
            Task<HostHttpResult> pending = rig.Send(job, token: cts.Token);
            await EventuallyAsync(() => rig.Sends == 1);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            rig.Clock.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(1, rig.Sends);
        }
        finally { rig.Services.CloseJob(job); }
    }

    // ---------- Chan non-regression ----------

    [Fact]
    public async Task ChanSourceIsForwardedUntouchedWithoutJobTransportOrBooruPolicy()
    {
        Inner inner = new();
        using Handler transportHandler = new((_, _) => throw new InvalidOperationException("booru transport must not see chan traffic"));
        using HttpClient transport = new(transportHandler, disposeHandler: false);
        using BooruHostHttp http = new(transport, new RequestPolicyState(), [Source(), ChanSource()]);
        BooruHostServices services = new(inner, http);
        HostHttpRequest request = new("chan", HostHttpMethod.Get, new("https://chan.test/a"),
            new Dictionary<string, string> { ["Accept-Encoding"] = "gzip" });
        for (int i = 0; i < 25; ++i) // far above the booru 20-send budget: chan has no job and no budget
        {
            HostHttpResponse response = Assert.IsType<HostHttpResponse>(
                await services.SendHttpAsync(request, new("chan-resource", 1), default));
            Assert.Equal("inner", Encoding.UTF8.GetString(response.Body));
        }
        Assert.Equal(25, inner.HttpCalls);
        Assert.Same(request, inner.LastRequest);
    }

    // ---------- helpers ----------

    private static HostHttpRequest Get() => new("danbooru", HostHttpMethod.Get, new("https://danbooru.test/posts.json"));
    private static SourceDescription Source() => new("danbooru", "Danbooru", new("https://danbooru.test/"),
        SourceCapabilities.PostSearch, [], [new("danbooru.test", HttpHostPurpose.Metadata)], new("1", []));
    private static SourceDescription Other() => new("other", "Other", new("https://other.test/"),
        SourceCapabilities.PostSearch, [], [new("other.test", HttpHostPurpose.Metadata)], new("1", []));
    private static SourceDescription ChanSource() => new("chan", "Chan", new("https://chan.test/"),
        SourceCapabilities.ThreadRead, [], [new("chan.test", HttpHostPurpose.Metadata)], new("1", []));

    private static HttpResponseMessage Response(HttpStatusCode status, string body) => Response(status, Encoding.UTF8.GetBytes(body));
    private static HttpResponseMessage Response(HttpStatusCode status, byte[] body, string? encoding = null)
    {
        HttpResponseMessage response = new(status) { Content = new ByteArrayContent(body) };
        if (encoding is not null) response.Content.Headers.ContentEncoding.Add(encoding);
        return response;
    }

    private static byte[] Encode(byte[] data, string encoding)
    {
        using MemoryStream buffer = new();
        using (Stream stream = encoding.ToLowerInvariant() switch
        {
            "gzip" => new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true),
            "deflate" => new DeflateStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true),
            "br" => new BrotliStream(buffer, CompressionLevel.Fastest, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(encoding))
        }) stream.Write(data);
        return buffer.ToArray();
    }

    private static async Task<HttpResponseMessage> BlockUntilCancelled(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException("unreachable");
    }

    // Only a hang guard: every wait below ends on a signal or on the awaited state, never on this limit.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    private static async Task EventuallyAsync(Func<bool> predicate)
    {
        using CancellationTokenSource guard = new(Bound);
        while (!predicate() && !guard.IsCancellationRequested) await Task.Delay(2);
        Assert.True(predicate());
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => callback(request, cancellationToken);
    }

    private sealed class Inner : IPluginHostServices
    {
        public int HttpCalls { get; private set; }
        public HostHttpRequest? LastRequest { get; private set; }
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            ++HttpCalls; LastRequest = request;
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url, new Dictionary<string, string>(), Encoding.UTF8.GetBytes("inner")));
        }
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken)
            => Task.FromResult(new ImageAssetChunk(offset, [], true));
    }

    private sealed class TrackingContent : HttpContent
    {
        internal long? DeclaredLength { get; init; }
        internal byte[] Body { get; init; } = [];
        internal bool StreamOpened { get; private set; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(Body).AsTask();
        protected override bool TryComputeLength(out long length) { length = DeclaredLength.GetValueOrDefault(); return DeclaredLength.HasValue; }
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            StreamOpened = true;
            return Task.FromResult<Stream>(new MemoryStream(Body, writable: false));
        }
    }

    private sealed class BlockingIdentityBody : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool WasDisposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) WasDisposed = true;
            base.Dispose(disposing);
        }
    }
}
