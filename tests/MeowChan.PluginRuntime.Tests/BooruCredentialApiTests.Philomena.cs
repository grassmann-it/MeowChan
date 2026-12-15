using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.PluginRuntime.Tests;

public sealed partial class BooruCredentialApiTests
{
    [Theory]
    [InlineData("rating:safe", "safe")]
    [InlineData("-rating:semi_grimdark", "-semi-grimdark")]
    public async Task PhilomenaSendsEightLiteralTagsAndOneRating(string rating, string wireRating)
    {
        using Rig rig = new();
        rig.Network.Reply = () => Json("{\"images\":[],\"total\":0}");
        string query = "rainbow_dash -comic pony wings cloud sky cloudsdale flight " + rating;

        Assert.IsType<HostHttpResponse>(await rig.SendAsync(rig.Derpibooru, query: query).WaitAsync(Timeout));

        var sent = Assert.Single(rig.Network.Requests);
        Assert.Equal("\"rainbow dash\", -comic, pony, wings, cloud, sky, cloudsdale, flight, " + wireRating,
            Value(sent.Uri, "q"));
    }

    [Theory]
    [InlineData("cat dog pony wings cloud sky cloudsdale flight meadow")]
    [InlineData("cat dog pony wings cloud sky cloudsdale flight meadow rating:safe")]
    [InlineData("cat dog pony wings cloud sky cloudsdale flight rating:safe -rating:explicit")]
    public async Task PhilomenaRejectsQueriesOverTheTagOrRatingLimit(string query)
    {
        using Rig rig = new();

        Assert.Equal("http-request", Failure(await rig.SendAsync(rig.Derpibooru, query: query).WaitAsync(Timeout)));
        Assert.Empty(rig.Network.Requests);
    }

    [Fact]
    public async Task PhilomenaSendsOnlyGuestMetadataUntilTheSeparateAccountGrant()
    {
        using Rig rig = new();
        SourceDescription source = rig.Derpibooru;
        await rig.SaveAsync(source);
        Assert.Empty(rig.Network.Requests);

        rig.Network.Reply = () => Json("{\"images\":[],\"total\":0}");
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source, query: "rainbow_dash -comic rating:safe").WaitAsync(Timeout));
        var guest = Assert.Single(rig.Network.Requests);
        Assert.Equal("/api/v1/json/search/images", guest.Uri.AbsolutePath);
        Assert.Equal("\"rainbow dash\", -comic, safe", Value(guest.Uri, "q"));
        Assert.Null(Value(guest.Uri, "key"));
        Assert.Null(Value(guest.Uri, "filter_id"));
        Assert.StartsWith("MeowChan/", guest.UserAgent);
        Assert.Contains("github.com/grassmann-it/MeowChan", guest.UserAgent, StringComparison.Ordinal);

        rig.Advance();
        rig.Network.Reply = () => Json("{\"filters\":[],\"total\":0}");
        Assert.Equal(BooruAccountTestState.Verified, (await rig.Services.TestAccountAsync(source, default).WaitAsync(Timeout)).State);
        var probe = rig.Network.Requests[^1];
        Assert.Equal("/api/v1/json/filters/user", probe.Uri.AbsolutePath);
        Assert.Equal(Canary, Value(probe.Uri, "key"));
        Assert.Null(probe.Auth);
        Assert.Equal(BooruAccountGrant.None, (await rig.Accounts.GetStatusAsync(Rig.Scope(source), source.Account!)).Grants);

        rig.Advance();
        rig.Network.Reply = () => Json("{\"images\":[],\"total\":0}");
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Null(Value(rig.Network.Requests[^1].Uri, "key"));
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);

        rig.Advance();
        rig.Network.Reply = () => Json("{\"image\":{\"id\":42},\"interactions\":[{\"user_id\":9182}]}");
        HostHttpResponse post = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source, postId: "42").WaitAsync(Timeout));
        Assert.Equal(Canary, Value(rig.Network.Requests[^1].Uri, "key"));
        Assert.Equal("https://derpibooru.org/api/v1/json/images/42", post.FinalUri.AbsoluteUri);
        Assert.Equal("{\"image\":{\"id\":42}}", Encoding.UTF8.GetString(post.Body));

        rig.Advance();
        rig.Network.Reply = () => Json("{\"images\":[{\"id\":42}],\"total\":1,\"interactions\":[{\"user_id\":9182}]}");
        HostHttpResponse page = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal("{\"images\":[{\"id\":42}],\"total\":1}", Encoding.UTF8.GetString(page.Body));
        Assert.Null(Value(page.FinalUri, "key"));

        rig.Advance();
        rig.Network.Reply = () => Json("{\"image\":{\"id\":42},\"diagnostic\":\"" + Uri.EscapeDataString(Canary) + "\"}");
        Assert.Equal("http-network", Failure(await rig.SendAsync(source, postId: "42").WaitAsync(Timeout)));

        int sends = rig.Network.Requests.Count;
        Assert.Equal("http-request", Failure(await rig.SendAsync(source, before: "42")));
        Assert.Equal("http-request", Failure(await rig.SendAsync(source, uri: new(
            "https://derpibooru.org/api/v1/json/search/images?q=cat&page=1&per_page=1&sf=id&sd=desc&key=worker"))));
        Assert.Equal("http-request", Failure(await rig.SendAsync(source, uri: new(
            "https://derpicdn.net/api/v1/json/search/images?q=cat&page=1&per_page=1&sf=id&sd=desc"))));
        Assert.Equal(sends, rig.Network.Requests.Count);
    }

    [Theory]
    [InlineData(200, "{}", BooruAccountTestState.Reachable)]
    [InlineData(403, "", BooruAccountTestState.Rejected)]
    public async Task PhilomenaAccountProbeRequiresFilterResponseProof(int status, string body, object expected)
    {
        using Rig rig = new();
        await rig.SaveAsync(rig.Derpibooru);
        rig.Network.Reply = () => new HttpResponseMessage((HttpStatusCode)status) { Content = JsonContent(body) };
        var result = await rig.Services.TestAccountAsync(rig.Derpibooru, default).WaitAsync(Timeout);
        Assert.Equal(expected, result.State);
        Assert.Equal("/api/v1/json/filters/user", Assert.Single(rig.Network.Requests).Uri.AbsolutePath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhilomenaRevocationOrAccountSuspensionStopsReservedRetry(bool revoke)
    {
        using Rig rig = new();
        SourceDescription source = rig.Derpibooru;
        await rig.SaveAsync(source);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Task<HostHttpResult> pending = rig.SendAsync(source);
        await rig.Clock.WaitForTimerAsync(BooruHostHttp.RetryDelay, Timeout);
        if (revoke) await rig.Accounts.RevokeAsync(Rig.Scope(source));
        else rig.Accounts.SetEnabled(false);
        Assert.Equal("source_unavailable", Failure(await pending.WaitAsync(Timeout)));
        Assert.Equal(Canary, Value(Assert.Single(rig.Network.Requests).Uri, "key"));

        rig.Advance();
        rig.Network.Reply = () => Json("{\"images\":[],\"total\":0}");
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal(2, rig.Network.Requests.Count);
        Assert.Null(Value(rig.Network.Requests[^1].Uri, "key"));
    }

    [Theory]
    [InlineData(501, 5)]
    [InlineData(500, 900)]
    public async Task PhilomenaChallengeStopsMetadataAndCdnAcrossHostReplacementAndReset(int status, int seconds)
    {
        using Rig rig = new();
        SourceDescription source = rig.Derpibooru;
        rig.Network.Reply = () => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = status == 501 ? new StringContent("<html>challenge</html>", Encoding.UTF8, "text/html") : new ByteArrayContent([])
        };
        HostHttpDeferred wait = Assert.IsType<HostHttpDeferred>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal("provider-challenge", wait.ReasonCode);
        Assert.Equal(status, wait.HttpStatusCode);
        Assert.Equal(rig.Clock.GetUtcNow().AddSeconds(seconds), wait.RetryAt);

        using BooruHostHttp reopened = new(rig.Client, new RequestPolicyState(rig.Clock), [source]);
        using BooruPreviewHttp previews = new(rig.Client, source, reopened);
        Uri cdn = new("https://derpicdn.net/img/2024/1/2/42/thumb.png");
        Assert.True(reopened.ResetCooldown(source.SourceId));
        Assert.True(reopened.TryGetCooldown(source.SourceId, out DateTimeOffset until));
        Assert.Equal(wait.RetryAt, until);
        rig.Clock.Advance(TimeSpan.FromSeconds(seconds - 1));
        Assert.IsType<HostHttpDeferred>(await rig.SendAsync(source, postId: "42").WaitAsync(Timeout));
        Assert.Null(await previews.LoadAsync(cdn).WaitAsync(Timeout));
        Assert.Single(rig.Network.Requests);

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("GIF89a"u8.ToArray()) };
        Assert.NotNull(await previews.LoadAsync(cdn).WaitAsync(Timeout));
        var media = rig.Network.Requests[^1];
        Assert.Equal(cdn, media.Uri);
        Assert.Null(media.Auth);
        Assert.Empty(media.Uri.Query);
        Assert.StartsWith("MeowChan/", media.UserAgent);
    }

    [Fact]
    public async Task PhilomenaThrottlingHonorsRetryAfterAndNeverRetriesThe429()
    {
        using Rig rig = new();
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new(TimeSpan.FromMinutes(3)) }
        };
        var wait = Assert.IsType<HostHttpDeferred>(await rig.SendAsync(rig.Derpibooru).WaitAsync(Timeout));
        Assert.Equal(429, wait.HttpStatusCode);
        Assert.Equal(rig.Clock.GetUtcNow().AddMinutes(3), wait.RetryAt);
        Assert.Equal(wait, await rig.SendAsync(rig.Derpibooru, postId: "42").WaitAsync(Timeout));
        Assert.Single(rig.Network.Requests);
    }

    [Fact]
    public async Task PhilomenaCacheUsesAgeAndExpiryAndSkipsApprovedRequests()
    {
        using Rig rig = new();
        SourceDescription source = rig.Derpibooru;
        rig.Network.Reply = () =>
        {
            HttpResponseMessage response = Json("{\"images\":[],\"total\":0}");
            response.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(10) };
            response.Headers.Age = TimeSpan.FromSeconds(6);
            return response;
        };

        HostHttpResponse guest = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        guest.Body[0] = 0;
        rig.Clock.Advance(TimeSpan.FromSeconds(3));
        HostHttpResponse cached = Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal((byte)'{', cached.Body[0]);
        Assert.Single(rig.Network.Requests);

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal(2, rig.Network.Requests.Count);

        await rig.SaveAsync(source);
        await rig.GrantAsync(source, BooruAccountGrant.Foreground);
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal(3, rig.Network.Requests.Count);
        Assert.Equal(Canary, Value(rig.Network.Requests[^1].Uri, "key"));
        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsType<HostHttpResponse>(await rig.SendAsync(source).WaitAsync(Timeout));
        Assert.Equal(4, rig.Network.Requests.Count);
    }

    [Fact]
    public async Task PhilomenaPreviewAndSampleCachesObeyServerFreshness()
    {
        using Rig rig = new();
        using BooruPreviewHttp previews = new(rig.Client, rig.Derpibooru, rig.Http);
        Uri cdn = new("https://derpicdn.net/img/2024/1/2/42/thumb.png");
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("GIF89a"u8.ToArray()),
            Headers = { CacheControl = new CacheControlHeaderValue { NoStore = true } }
        };
        Assert.NotNull(await previews.LoadAsync(cdn).WaitAsync(Timeout));
        rig.Advance();
        Assert.NotNull(await previews.LoadAsync(cdn).WaitAsync(Timeout));
        Assert.Equal(2, rig.Network.Requests.Count);
        rig.Advance();
        Uri sample = new("https://derpicdn.net/img/2024/1/2/42/large.png");
        rig.Network.Reply = () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("GIF89a"u8.ToArray()),
            Headers = { CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromSeconds(3) } }
        };
        Assert.NotNull(await previews.LoadSampleAsync(sample, 128, 128).WaitAsync(Timeout));
        Assert.NotNull(await previews.LoadSampleAsync(sample, 128, 128).WaitAsync(Timeout));
        Assert.Equal(3, rig.Network.Requests.Count);
        rig.Advance();
        Assert.NotNull(await previews.LoadSampleAsync(sample, 128, 128).WaitAsync(Timeout));
        Assert.Equal(4, rig.Network.Requests.Count);
    }
}
