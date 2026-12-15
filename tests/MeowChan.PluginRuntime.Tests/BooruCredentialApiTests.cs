using System.Net;
using System.Text;
using System.Text.Json;
using MeowChan.Booru;
using MeowChan.Http;
using MeowChan.OfficialSources.Philomena;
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
    public async Task AIBooruOptionalBasicUsesIndependentForegroundAndWatcherConsent()
    {
        IBooruSourcePlugin plugin = InProcessDanbooruWorker.Plugin;
        SourceDescription source = plugin.Describe().Sources.Single(value => value.SourceId == AIBooruSource.Id);
        using Rig rig = new(source);
        await using InProcessDanbooruWorker worker = new(plugin, rig.Services);
        BooruSearchService search = new(rig.Services);
        IDanbooruWatcherSearchPort watcher = new BooruWatcherSearchPort(search, rig.Services,
            _ => Task.FromResult<IPluginWorkerClient?>(worker), source.SourceId, rig.Clock);

        await rig.SaveAsync(source);
        Assert.Empty(rig.Network.Requests);
        Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, source.SourceId, "rating:g", 1));
        Assert.Null(Assert.Single(rig.Network.Requests).Auth);
        rig.Advance();

        Assert.Equal(BooruAccountTestState.Reachable, (await rig.Services.TestAccountAsync(source, default)).State);
        Assert.Equal(BooruAccountGrant.None, (await rig.Accounts.GetStatusAsync(Rig.Scope(source), source.Account!)).Grants);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Advance();

        using (IDanbooruWatcherSearchSession check = watcher.OpenCheck())
            Assert.IsType<DanbooruWatcherSearchSnapshot>(await check.SearchAsync("rating:g", null, default));
        Assert.Null(rig.Network.Requests[^1].Auth);
        rig.Advance();

        Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, source.SourceId, "rating:g", 1));
        rig.Advance();
        rig.Network.Reply = () => Json("""{"id":42,"rating":"g"}""");
        Assert.IsType<BooruPostSnapshot>(await search.ReadPostAsync(worker, new(source.SourceId, "42")));
        rig.Advance();
        rig.Network.Reply = () => Json("[]");

        Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, rig.Danbooru.SourceId, "rating:g", 1));
        Assert.Null(rig.Network.Requests[^1].Auth);
        foreach (string host in new[] { "aibooru.ovh", "danbooru.donmai.us", AIBooruSource.MediaHost })
            Assert.Equal("http-request", Failure(await rig.SendAsync(source,
                new Uri($"https://{host}/posts.json?tags=cat&page=1&limit=1"))));
        Assert.Equal(6, rig.Network.Requests.Count);

        await rig.GrantAsync(source, BooruAccountGrant.Watcher);
        using (IDanbooruWatcherSearchSession check = watcher.OpenCheck())
            Assert.IsType<DanbooruWatcherSearchSnapshot>(await check.SearchAsync("rating:g", null, default));
        string basic = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Login + ":" + Canary));
        Assert.Equal(new string?[] { null, basic, null, basic, basic, null, basic }, rig.Network.Requests.Select(value => value.Auth));
        Assert.Equal("/posts/42.json", rig.Network.Requests[4].Uri.AbsolutePath);
        Assert.All(rig.Network.Requests.Where(value => value.Auth is not null), value =>
        {
            Assert.Equal(AIBooruSource.MetadataHost, value.Uri.IdnHost);
            Assert.DoesNotContain(Canary, value.Uri.AbsoluteUri, StringComparison.Ordinal);
        });

        await rig.Accounts.RevokeAsync(Rig.Scope(source));
        rig.Advance();
        using (IDanbooruWatcherSearchSession check = watcher.OpenCheck())
            Assert.IsType<DanbooruWatcherSearchSnapshot>(await check.SearchAsync("rating:g", null, default));
        Assert.Equal(8, rig.Network.Requests.Count);
        Assert.Equal(AIBooruSource.MetadataHost, rig.Network.Requests[^1].Uri.IdnHost);
        Assert.Null(rig.Network.Requests[^1].Auth);
    }

    [Fact]
    public async Task AIBooruSafeOnlyNarrowsWireQueryAndKeepsCursorBoundToTheUserQuery()
    {
        IBooruSourcePlugin plugin = InProcessDanbooruWorker.Plugin;
        SourceDescription source = plugin.Describe().Sources.Single(value => value.SourceId == AIBooruSource.Id);
        using Rig rig = new(source);
        await using InProcessDanbooruWorker worker = new(plugin, rig.Services);
        bool generalOnly = true;
        BooruSearchService search = new(rig.Services) { AIBooruGeneralOnly = () => generalOnly };
        using BooruSearchScope scope = search.OpenWatcherScope();
        const string query = "cat -rating:q";
        string fullPage = "[" + string.Join(",", Enumerable.Range(42, BooruSearchService.SearchLimit).Reverse().Select(
            id => $$"""{"id":{{id}},"rating":"g"}""")) + "]";
        rig.Network.Reply = () => Json(fullPage);
        var first = Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, source.SourceId, query, 1, scope));
        Assert.Equal(query, first.Page.Query);
        Assert.Equal("42", first.Page.NextBeforePostId);
        rig.Advance();

        generalOnly = false;
        rig.Network.Reply = () => Json("""[{"id":41,"rating":"g"}]""");
        var next = Assert.IsType<BooruSearchSnapshot>(await search.SearchBeforeAsync(worker, source.SourceId, query, "42", scope));
        Assert.Equal(query, next.Page.Query);
        Assert.Equal("41", Assert.Single(next.Page.Posts).Id.PostId);
        Assert.Equal(new[] { "?tags=cat%20rating%3Ag&page=1&limit=20", "?tags=cat%20rating%3Ag&page=b42&limit=20" },
            rig.Network.Requests.Select(value => value.Uri.Query));

        generalOnly = true;
        foreach (string excluded in new[] { "cat rating:s", "rating:e", "cat -rating:g" })
        {
            var empty = Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, source.SourceId, excluded, 1));
            Assert.Equal(excluded, empty.Page.Query);
            Assert.Empty(empty.Page.Posts);
        }
        Assert.Equal(2, worker.SearchCalls);
        Assert.Equal(2, rig.Network.Requests.Count);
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
        JsonElement reply = await WorkerHttpReplyAsync(result);
        Assert.Equal("http-network", Failure(WireJson.Read<HostHttpResult>(reply)));
        string ipc = reply.GetRawText();
        Assert.DoesNotContain(Canary, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(escaped, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(base64, ipc, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostic.TrimEnd('='), ipc, StringComparison.Ordinal);
    }

    private static async Task<JsonElement> WorkerHttpReplyAsync(HostHttpResult result)
    {
        using MemoryStream pipe = new();
        using FrameCodec codec = new(pipe, pipe, leaveOpen: true);
        using CancellationTokenSource deadline = new(Timeout);
        WireEnvelope request = new(ProtocolVersion.Major, "service", "http", "metadata", "worker", "revision",
            "config", "test", 1, null, null, "parent", WireJson.Element("request"));
        await WorkerConnection.WriteHttpServiceReplyAsync(codec, request, result, null, deadline.Token);
        pipe.Position = 0;
        WireEnvelope reply = Assert.IsType<WireEnvelope>(await codec.ReadAsync(deadline.Token));
        Assert.Equal("serviceResult", reply.Direction);
        return reply.Payload;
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
        internal readonly RequestPolicyState Policy;
        internal readonly BooruHostHttp Http;

        internal SourceDescription Query { get; } = Source("query-test", "primary.test", BooruAccountAccess.Required, BooruAccountScheme.Query);
        internal SourceDescription E621 { get; } = Source("e621", "e621.net", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription E926 { get; } = Source("e926", "e926.net", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription Danbooru { get; } = Source("danbooru", "danbooru.donmai.us", BooruAccountAccess.Optional, BooruAccountScheme.Basic);
        internal SourceDescription Derpibooru { get; } = new PhilomenaPlugin().Describe().Sources.Single();

        internal Rig(SourceDescription? extra = null)
        {
            string profile = Directory.CreateDirectory(Path.Combine(Root, "profile")).FullName;
            Lease = ProfileLease.Acquire(profile);
            Accounts = new(Lease, Store);
            Client = new(Network, disposeHandler: false);
            List<SourceDescription> sources = [Query, E621, E926, Danbooru, Derpibooru];
            if (extra is not null) sources.Add(extra);
            Policy = new(Clock);
            Http = new(Client, Policy, sources);
            Services = new(new NoInner(), Http, Accounts, Scope);
        }

        internal static BooruAccountScope Scope(SourceDescription source) =>
            BooruAccountScope.Create(source.SourceId switch
            {
                "danbooru" or AIBooruSource.Id => "meowchan.official.danbooru",
                DerpibooruRules.SourceId => DerpibooruRules.PluginId,
                _ => "fixture"
            }, "revision", source.SourceId, "default", source.BaseUri,
                source.SourceId is AIBooruSource.Id or DerpibooruRules.SourceId ? BooruEndpointPolicy.Resolve(source) : null);

        internal async Task SaveAsync(SourceDescription source, string userId = UserId, string apiKey = Canary)
        {
            BooruAccountDescriptor descriptor = source.Account!;
            var values = descriptor.Fields.ToDictionary(field => field.Id, field => field.Kind switch
            {
                BooruAccountFieldKind.UserId => userId,
                BooruAccountFieldKind.LoginName => Login,
                _ => apiKey
            }, StringComparer.Ordinal);
            Assert.Equal(BooruAccountState.Saved, (await Accounts.SaveAsync(Scope(source), descriptor, values)).State);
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

        internal static SourceDescription Gelbooru()
        {
            BooruQueryParameter[] dapi =
            [
                new("page", BooruParameterKind.Fixed, FixedValue: "dapi"),
                new("s", BooruParameterKind.Fixed, FixedValue: "post"),
                new("q", BooruParameterKind.Fixed, FixedValue: "index"),
                new("json", BooruParameterKind.Fixed, FixedValue: "1")
            ];
            SourceDescription source = Source("gelbooru", "gelbooru.com", BooruAccountAccess.Required, BooruAccountScheme.Query);
            return source with
            {
                BooruProfile = source.BooruProfile! with
                {
                    Endpoints =
                    [
                        new(BooruEndpointKind.Search, "/index.php", [.. dapi,
                            new("tags", BooruParameterKind.TagQuery), new("limit", BooruParameterKind.Limit),
                            new("pid", BooruParameterKind.PageIndex, Required: true)]),
                        new(BooruEndpointKind.Post, "/index.php", [.. dapi,
                            new("id", BooruParameterKind.PostId), new("limit", BooruParameterKind.Fixed, FixedValue: "1")])
                    ]
                }
            };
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
