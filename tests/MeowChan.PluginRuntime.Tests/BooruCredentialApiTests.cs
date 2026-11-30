using System.Net;
using System.Text;
using System.Text.Json;
using MeowChan.OfficialSources.Philomena;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginProtocol;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruCredentialApiTests
{
    private const string Canary = "MC-Account-Credential+/%=";
    private const string Login = "MC-Credential-Login";
    private const string UserId = "987654321012";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RequiredQuerySendsOnlyAfterTheApplicableConsentAndOnlyToTheBoundEndpoint()
    {
        using Rig rig = new();
        var source = rig.Query;
        await rig.SaveAsync(source);
        Assert.Empty(rig.Network.Requests);
        Assert.Equal("account_required", Failure(await rig.SendAsync(source)));
        Assert.Empty(rig.Network.Requests);
        Assert.Equal(0, rig.Store.ReadCount);

        Assert.Equal(BooruAccountTestState.Reachable, (await rig.Services.TestAccountAsync(source, default)).State);
        Assert.Equal(UserId, Value(Assert.Single(rig.Network.Requests).Uri, "user_id"));
        Assert.Equal(Canary, Value(rig.Network.Requests[0].Uri, "api_key"));
        Assert.Equal("account_required", Failure(await rig.SendAsync(source)));
        Assert.Single(rig.Network.Requests);

        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Advance();
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source));
        Assert.Equal(2, rig.Network.Requests.Count);
        Assert.Equal("account_required", Failure(await rig.SendAsync(source, watcher: true)));

        foreach (string invalid in new[]
        {
            "https://mirror.test/posts.json?tags=cat&limit=1",
            "https://cdn.test/posts.json?tags=cat&limit=1",
            "http://primary.test/posts.json?tags=cat&limit=1",
            "https://primary.test:8443/posts.json?tags=cat&limit=1",
            "https://primary.test/other.json?tags=cat&limit=1",
            "https://primary.test/posts.json?tags=cat&limit=1&api_key=worker",
            "https://primary.test/posts.json?tags=dog&limit=1",
        })
            Assert.Equal("http-request", Failure(await rig.SendAsync(source, new Uri(invalid))));
        Assert.Equal("http-request", Failure(await rig.SendAsync(source, method: HostHttpMethod.Head)));
        Assert.Equal(2, rig.Network.Requests.Count);

        await rig.GrantAsync(source, BooruAccountGrant.Watcher);
        rig.Advance();
        rig.Network.Reply = () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://mirror.test/posts.json");
            return response;
        };
        Assert.Equal("http-redirect", Failure(await rig.SendAsync(source, watcher: true)));
        Assert.Equal(3, rig.Network.Requests.Count);
        Assert.All(rig.Network.Requests, request => Assert.Equal("primary.test", request.Uri.Host));
        rig.Network.Reply = () => Json("{}");
        rig.Advance();
        HostHttpResponse post = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source, postId: "123"));
        Assert.Equal("https://primary.test/posts/123.json", post.FinalUri.AbsoluteUri);
        Assert.Equal(Canary, Value(rig.Network.Requests[^1].Uri, "api_key"));
    }

    [Fact]
    public async Task ForegroundAndWatcherGrantsAreIndependentForSiblingOrigins()
    {
        using Rig rig = new();
        await rig.SaveAsync(rig.E621);
        await rig.SaveAsync(rig.E926);
        await rig.GrantAsync(rig.E621, BooruAccountGrant.Foreground);
        await rig.GrantAsync(rig.E926, BooruAccountGrant.Watcher);

        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.E621));
        rig.Advance();
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.E621, watcher: true));
        rig.Advance();
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.E926));
        rig.Advance();
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.E926, watcher: true));

        string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Login + ":" + Canary));
        Assert.Collection(rig.Network.Requests,
            request => { Assert.Equal("e621.net", request.Uri.Host); Assert.Equal(expected, request.Auth); },
            request => { Assert.Equal("e621.net", request.Uri.Host); Assert.Null(request.Auth); },
            request => { Assert.Equal("e926.net", request.Uri.Host); Assert.Null(request.Auth); },
            request => { Assert.Equal("e926.net", request.Uri.Host); Assert.Equal(expected, request.Auth); });
    }

    [Fact]
    public async Task RevocationStopsRetryAndPersistsLockedKeyringCleanupWithoutChangingSiblingGrant()
    {
        using Rig rig = new();
        await rig.SaveAsync(rig.E621);
        await rig.SaveAsync(rig.E926);
        await rig.GrantAsync(rig.E621, BooruAccountGrant.Foreground);
        await rig.GrantAsync(rig.E926, BooruAccountGrant.Foreground);
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Task<HostHttpResult> inFlight = rig.SendAsync(rig.E621);
        await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay, Timeout);

        rig.Store.Status = SecretStoreStatus.Locked;
        BooruAccountChange removed = await rig.Accounts.RevokeAsync(Rig.Scope(rig.E621));
        Assert.Equal(SecretStoreStatus.Locked, removed.Cleanup);
        Assert.Equal("source_unavailable", Failure(await inFlight.WaitAsync(Timeout)));
        rig.Advance();
        Assert.Single(rig.Network.Requests);

        BooruAccountBinding reopened = new(rig.Lease, rig.Store);
        BooruAccountStatus status = await reopened.GetStatusAsync(Rig.Scope(rig.E621), rig.E621.Account!);
        Assert.Equal(new(BooruAccountState.Anonymous, BooruAccountGrant.None, true), status);
        rig.Store.Status = SecretStoreStatus.Available;
        Assert.Equal(BooruAccountGrant.Foreground,
            (await reopened.GetStatusAsync(Rig.Scope(rig.E926), rig.E926.Account!)).Grants);
        Assert.Null((await reopened.RevokeAsync(Rig.Scope(rig.E621))).Cleanup);
        Assert.False((await reopened.GetStatusAsync(Rig.Scope(rig.E621), rig.E621.Account!)).DeletionPending);
        Assert.Single(rig.Store.Entries);
    }

    [Theory]
    [InlineData("url")]
    [InlineData("percent")]
    [InlineData("plain")]
    [InlineData("base64")]
    [InlineData("base64url")]
    [InlineData("base64-diagnostic")]
    [InlineData("base64url-diagnostic")]
    [InlineData("json")]
    [InlineData("etag")]
    [InlineData("exception")]
    public async Task QueryCredentialsAndEchoesAreKeptOutOfHostServicePayloads(string format)
    {
        using Rig rig = new();
        await rig.SaveAsync(rig.Query);
        await rig.GrantAsync(rig.Query, BooruAccountGrant.Foreground);
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Canary));
        string escaped = Uri.EscapeDataString(Canary);
        string diagnostic = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $"GET failed: https://primary.test/posts.json?tags=cat&api_key={escaped}&user_id={UserId}"));
        string wire = format switch
        {
            "url" => JsonSerializer.Serialize(escaped),
            "percent" => JsonSerializer.Serialize(string.Concat(Canary.Select(c => $"%{(int)c:x2}"))),
            "base64" => JsonSerializer.Serialize(base64),
            "base64url" => JsonSerializer.Serialize(base64.TrimEnd('=').Replace('/', '_').Replace('+', '-')),
            "base64-diagnostic" => JsonSerializer.Serialize("upstream diagnostic: " + diagnostic),
            "base64url-diagnostic" => JsonSerializer.Serialize(diagnostic.TrimEnd('=').Replace('/', '_').Replace('+', '-')),
            "json" => "\"\\u004d" + Canary[1..] + "\"",
            _ => JsonSerializer.Serialize(Canary)
        };
        rig.Network.Reply = () =>
        {
            if (format == "exception") throw new HttpRequestException(Canary + " " + escaped);
            var response = format == "etag" ? Json("[]") : Json("[" + wire + "]");
            if (format == "etag") response.Headers.TryAddWithoutValidation("ETag", "\"" + base64 + "\"");
            return response;
        };

        Task<HostHttpResult> pending = rig.SendAsync(rig.Query);
        if (format == "exception")
        {
            await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay, Timeout);
            rig.Advance();
        }
        HostHttpResult result = await pending.WaitAsync(Timeout);
        Assert.Equal("http-network", Failure(result));
        using MemoryStream pipe = new();
        using FrameCodec codec = new(pipe, pipe, leaveOpen: true);
        using CancellationTokenSource deadline = new(Timeout);
        WireEnvelope request = new(ProtocolVersion.Major, "service", "http", "metadata", "worker", "revision",
            "config", "test", 1, null, null, "parent", WireJson.Element("request"));
        await WorkerConnection.WriteHttpServiceReplyAsync(codec, request, result, null, deadline.Token);
        pipe.Position = 0;
        WireEnvelope reply = Assert.IsType<WireEnvelope>(await codec.ReadAsync(deadline.Token));
        Assert.Equal("serviceResult", reply.Direction);
        Assert.Equal("http-network", Failure(WireJson.Read<HostHttpResult>(reply.Payload)));
        string ipc = reply.Payload.GetRawText();
        Assert.DoesNotContain(Canary, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(escaped, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(base64, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostic.TrimEnd('='), ipc, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, BooruAccountTestState.Verified)]
    [InlineData(401, BooruAccountTestState.Rejected)]
    [InlineData(429, BooruAccountTestState.Throttled)]
    [InlineData(503, BooruAccountTestState.Failed)]
    public async Task DanbooruTestUsesProfileProofAndNeverRetriesOrGrants(int status, object expected)
    {
        using Rig rig = new();
        SourceDescription danbooru = rig.Danbooru;
        await rig.SaveAsync(danbooru);
        rig.Network.Reply = () => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = JsonContent("{\"id\":53,\"name\":\"" + Login + "\",\"ignored\":\"" + Canary + "\"}"),
            Headers = { RetryAfter = new(TimeSpan.FromMinutes(2)) }
        };
        BooruAccountTestResult result = await rig.Services.TestAccountAsync(danbooru, default).WaitAsync(Timeout);
        Assert.Equal(expected, result.State);
        var request = Assert.Single(rig.Network.Requests);
        Assert.Equal("https://danbooru.donmai.us/profile.json", request.Uri.AbsoluteUri);
        Assert.NotNull(request.Auth);
        Assert.Equal(BooruAccountGrant.None, (await rig.Accounts.GetStatusAsync(Rig.Scope(danbooru), danbooru.Account!)).Grants);
    }

    [Fact]
    public async Task RevisionOriginAndProfileChangesRequireNewApproval()
    {
        using Rig rig = new();
        await rig.SaveAsync(rig.Query);
        await rig.GrantAsync(rig.Query, BooruAccountGrant.Foreground);
        var changed = BooruAccountScope.Create("fixture", "new-revision", rig.Query.SourceId, "default", rig.Query.BaseUri);
        var moved = BooruAccountScope.Create("fixture", "revision", rig.Query.SourceId, "default", new("https://mirror.test/"));
        Assert.Equal(BooruAccountState.ConfirmationRequired, (await rig.Accounts.GetStatusAsync(changed, rig.Query.Account!)).State);
        Assert.Equal(BooruAccountState.ConfirmationRequired, (await rig.Accounts.GetStatusAsync(moved, rig.Query.Account!)).State);
        Assert.Equal(BooruAccountState.ConfirmationRequired, (await rig.Accounts.GetStatusAsync(Rig.Scope(rig.Query),
            rig.Query.Account! with { Operations = BooruAccountOperations.Watcher })).State);

        string copy = Path.Combine(rig.Root, "copy");
        Directory.CreateDirectory(copy);
        foreach (var file in Directory.GetFiles(rig.Lease.ProfileDirectory).Where(path =>
            BooruSecretReference.IsLocalProfileFile(Path.GetFileName(path)) || Path.GetFileName(path) == ProfileInstanceIdentity.FileName))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        using ProfileLease copied = ProfileLease.Acquire(copy);
        BooruAccountBinding accounts = new(copied, rig.Store);
        Assert.Equal(BooruAccountState.ConfirmationRequired,
            (await accounts.GetStatusAsync(Rig.Scope(rig.Query), rig.Query.Account!)).State);
        Assert.Empty(rig.Network.Requests);
    }

    private static string? Value(Uri uri, string name) => uri.Query[1..].Split('&')
        .Where(field => field.StartsWith(name + "=", StringComparison.Ordinal))
        .Select(field => Uri.UnescapeDataString(field[(name.Length + 1)..])).SingleOrDefault();

    private static string Failure(HostHttpResult result) => Assert.IsType<HostHttpFailure>(result).Failure.Code;
    private static HttpContent JsonContent(string body) => new StringContent(body, Encoding.UTF8, "application/json");
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = JsonContent(body) };

    private sealed class Rig : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("credapi-offline-").FullName;
        internal readonly BooruSecretStoreTests.FakeStore Store = new();
        internal readonly ManualClock Clock = new();
        internal readonly FakeTransport Network = new();
        internal readonly ProfileLease Lease;
        internal readonly BooruAccountBinding Accounts;
        internal readonly BooruHostServices Services;
        internal readonly HttpClient Client;
        internal readonly BooruHostHttp Http;

        internal SourceDescription Query { get; } = Source("query-test", "primary.test", BooruAccountAccess.Required, BooruAccountScheme.Query);
        internal SourceDescription E621 { get; } = Source("e621", "e621.net", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription E926 { get; } = Source("e926", "e926.net", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription Danbooru { get; } = Source("danbooru", "danbooru.donmai.us", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription Derpibooru { get; } = new PhilomenaPlugin().Describe().Sources.Single();

        internal Rig()
        {
            string profile = Directory.CreateDirectory(Path.Combine(Root, "profile")).FullName;
            Lease = ProfileLease.Acquire(profile);
            Accounts = new(Lease, Store);
            Client = new(Network, disposeHandler: false);
            Http = new(Client, new RequestPolicyState(Clock), [Query, E621, E926, Danbooru, Derpibooru]);
            Services = new(new NoInner(), Http, Accounts, Scope);
        }

        internal static BooruAccountScope Scope(SourceDescription source) =>
            BooruAccountScope.Create(source.SourceId switch
                { "danbooru" => "meowchan.official.danbooru", "derpibooru" => "meowchan.official.philomena", _ => "fixture" },
                "revision", source.SourceId, "default", source.BaseUri);

        internal async Task SaveAsync(SourceDescription source)
        {
            var values = source.Account!.Fields.ToDictionary(field => field.Id, field => field.Kind switch
            {
                BooruAccountFieldKind.UserId => UserId,
                BooruAccountFieldKind.LoginName => Login,
                _ => Canary
            }, StringComparer.Ordinal);
            Assert.Equal(BooruAccountState.Saved, (await Accounts.SaveAsync(Scope(source), source.Account, values)).State);
        }

        internal async Task GrantAsync(SourceDescription source, BooruAccountGrant grant) =>
            Assert.Equal(BooruAccountState.Ready, (await Accounts.GrantAsync(Scope(source), source.Account!, grant)).State);

        internal async Task<HostHttpResult> SendAsync(SourceDescription source, Uri? uri = null, bool watcher = false,
            HostHttpMethod method = HostHttpMethod.Get, string? postId = null, string query = "cat",
            string? before = null)
        {
            BooruJob job = Services.OpenJob();
            try
            {
                object operation = postId is null ? new BooruSearchRequest(source.SourceId, query, 1, 1, before)
                    : new BooruPostRequest(new(source.SourceId, postId));
                PluginOperationContext context;
                try { context = Services.BindOperation(job.Operation, operation, source, default, watcher); }
                catch (BooruAccountRequiredException) { return BooruHostHttp.AccountRequired(); }
                Uri? address = uri ?? BooruEndpointPolicy.CreateCanonicalUri(source, operation);
                if (address is null) return BooruEndpointPolicy.OperationDenied();
                HostHttpRequest request = new(source.SourceId, method, address,
                    source == Derpibooru ? new Dictionary<string, string> { ["Accept"] = "application/json" } : null);
                return await Services.SendHttpAsync(request, context, default);
            }
            finally { Services.CloseJob(job); }
        }

        internal void Advance() => Clock.Advance(TimeSpan.FromSeconds(3));

        public void Dispose()
        {
            Http.Dispose();
            Client.Dispose();
            Network.Dispose();
            Lease.Dispose();
            Directory.Delete(Root, recursive: true);
        }

        private static SourceDescription Source(string id, string host, BooruAccountAccess access, BooruAccountScheme scheme) =>
            new(id, id, new Uri("https://" + host + "/"), SourceCapabilities.PostSearch, [],
                [new(host, HttpHostPurpose.Metadata), new("mirror.test", HttpHostPurpose.Metadata),
                    new("cdn.test", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia)], new("1", []))
            {
                Account = new(access, scheme,
                    scheme == BooruAccountScheme.Query
                        ? [new("key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key"),
                            new("uid", BooruAccountFieldKind.UserId, "User ID", true, "user_id")]
                        : [new("key", BooruAccountFieldKind.ApiKey, "API key", true),
                            new("login", BooruAccountFieldKind.LoginName, "Username", true)],
                    BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
                    new Uri("https://" + host + "/account")),
                BooruProfile = new([
                    new(BooruEndpointKind.Search, "/posts.json", [new("tags", BooruParameterKind.TagQuery), new("limit", BooruParameterKind.Limit)]),
                    new(BooruEndpointKind.Post, "/posts/{post}.json", [])
                ], new(4, ["g"]), [BooruTagCategory.General], [BooruRating.General], 10, 20)
            };
    }

    private sealed class FakeTransport : HttpMessageHandler
    {
        internal readonly List<(Uri Uri, string? Auth, string UserAgent)> Requests = [];
        internal Func<HttpResponseMessage> Reply { get; set; } = () => Json("[]");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), request.Headers.UserAgent.ToString()));
            HttpResponseMessage result = Reply();
            result.RequestMessage = request;
            return Task.FromResult(result);
        }
    }

    private sealed class NoInner : IPluginHostServices
    {
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken)
            => throw new InvalidOperationException();

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
