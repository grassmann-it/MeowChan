using System.Globalization;
using System.Text;
using System.Text.Json;
using MeowChan.OfficialSources.Gelbooru02;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialPlugins.Tests;

// Offline tests: a recording fake host answers with canned responses; no test contacts a booru site.
public sealed class Gelbooru02SourceTests
{
    private static readonly Gelbooru02Plugin Plugin = new();
    private static readonly SourceDescription Source = Plugin.Describe().Sources.Single(source => source.SourceId == "safebooruorg");
    private static readonly SourceDescription Gelbooru = Plugin.Describe().Sources.Single(source => source.SourceId == "gelbooru");
    private static readonly BooruPostId Post5003 = new("safebooruorg", "5003");
    private const string Metadata = "https://safebooru.org/index.php?page=dapi&s=post&q=index&json=1";
    private const string GelbooruMetadata = "https://gelbooru.com/index.php?page=dapi&s=post&q=index&json=1";
    private const string Md5A = "ABEiM0RVZneImaq7zN3u/w=="; // 00112233445566778899aabbccddeeff
    private const string Md5B = "/+7dzLuqmYh3ZlVEMyIRAA=="; // ffeeddccbbaa99887766554433221100
    private const string HexA = "00112233445566778899aabbccddeeff";

    // ---- description and instance table ------------------------------------------------------------

    [Fact]
    public void DescriptionValidatesIsInertAndDeclaresTheFamilyContract()
    {
        PluginDescription description = Plugin.Describe();
        Assert.Empty(SdkValidation.ValidateDescriptions(new[] { description }));
        Assert.Equal("meowchan.official.gelbooru02", description.PluginId);
        Assert.Equal("Gelbooru 0.2 family", description.Name);
        Assert.Equal(SdkContract.Version, description.SdkVersion);
        Assert.Equal("MeowChan", description.Author);
        Assert.Empty(description.Filters);
        Assert.Empty(description.Settings.Fields);
        Assert.Contains(description.Information, entry => entry.Key == "access" && entry.Value!.Contains("Safebooru.org uses anonymous access"));
        InformationEntry limits = Assert.Single(description.Information, entry => entry.Key == "limits");
        Assert.Contains(limits.Items!, item => item.Contains("requires size and MD5"));
        Assert.Contains(limits.Items!, item => item.Contains("numbered pages"));

        Assert.Equal("safebooruorg", Source.SourceId);
        Assert.Equal(new Uri("https://safebooru.org/"), Source.BaseUri);
        Assert.Equal(SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, Source.Capabilities);
        // Weak data: experimental, no cursor, opaque ids.
        Assert.Equal(SourceMaturity.Experimental, Source.Maturity);
        Assert.Equal(PostOrderKind.StableOrdinal, Source.PostOrder);
        Assert.Null(Source.Account);
        Assert.Empty(Source.Routes);
        Assert.Empty(Source.Settings.Fields);
        // One declaration for the one host, with the merged purposes.
        Assert.Equal(new[] { new HttpHostDeclaration("safebooru.org", HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia) }, Source.HttpHosts);
        InformationEntry scope = Assert.Single(description.Information, entry => entry.SourceId == "safebooruorg");
        Assert.Contains("checks the provider's rating", scope.Value);
        Assert.Contains("starts disabled", scope.Value);
    }

    [Fact]
    public void TheVettedInstanceTableContainsExactlySafebooruAndGelbooru()
    {
        PluginDescription description = Plugin.Describe();
        Assert.Equal(new[] { "safebooruorg", "gelbooru" }, description.Sources.Select(source => source.SourceId));
        string everything = JsonSerializer.Serialize(description).ToLowerInvariant();
        foreach (string forbidden in new[] { "rule34", "allthefallen", "realbooru", "xbooru", "tbib", "hypnohub" })
            Assert.DoesNotContain(forbidden, everything);
        foreach (SourceDescription source in description.Sources)
        {
            // Every declared host is exact and lower-case; no wildcard, scheme, port or path.
            Assert.All(source.HttpHosts, host => Assert.Matches("^[a-z0-9.-]+$", host.Host));
            Assert.Equal(SourceMaturity.Experimental, source.Maturity);
        }
        Assert.Equal(new Uri("https://safebooru.org/index.php?page=post&s=view&id=123"), Gelbooru02Instances.Find(Source.SourceId)!.PostUrl("123"));
        Assert.Equal(new Uri("https://gelbooru.com/index.php?page=post&s=view&id=123"), Gelbooru02Instances.Find(Gelbooru.SourceId)!.PostUrl("123"));
        Assert.All(Gelbooru02Instances.All, instance => Assert.Equal("index.php?page=post&s=view&id={post}", instance.PostUrlTemplate));
        Assert.All(Gelbooru02Instances.All, instance => Assert.False(instance.DefaultEnabled));
        Assert.All(Gelbooru02Instances.All, instance => Assert.True(instance.Experimental));
        Assert.Equal(Gelbooru02Instances.All.Count, Gelbooru02Instances.All.Select(instance => instance.SourceId).Distinct().Count());
        Assert.Null(Gelbooru02Instances.Find("rule34"));
        Assert.Null(Gelbooru02Instances.Find("SafebooruOrg"));
    }

    [Fact]
    public void GelbooruDeclaresOnlyTheDapiOriginAndHostOwnedAccountFields()
    {
        Assert.Equal(new Uri("https://gelbooru.com/"), Gelbooru.BaseUri);
        Assert.Equal(PostOrderKind.DecimalPostId, Gelbooru.PostOrder);
        Assert.Equal("id:<", Gelbooru.BooruProfile!.Query.BeforeCursorPrefix);
        Assert.Equal(1000, Gelbooru.BooruProfile.MinimumRequestSpacingMilliseconds);
        Assert.Collection(Gelbooru.HttpHosts.Where(host => host.Purpose.HasFlag(HttpHostPurpose.Metadata)),
            host => Assert.Equal(new HttpHostDeclaration("gelbooru.com", HttpHostPurpose.Metadata), host));
        Assert.DoesNotContain(Gelbooru.HttpHosts, host => host.Host == "safebooru.org");
        BooruAccountDescriptor account = Assert.IsType<BooruAccountDescriptor>(Gelbooru.Account);
        Assert.Equal(BooruAccountAccess.Required, account.Access);
        Assert.Equal(BooruAccountScheme.Query, account.Scheme);
        // The operator's approval for automatic hourly authenticated checks is open: no Watcher operation in 1.2.0.
        Assert.Equal(BooruAccountOperations.Search | BooruAccountOperations.ReadPost, account.Operations);
        Assert.Equal(new Uri("https://gelbooru.com/index.php?page=account&s=options"), account.HelpUri);
        Assert.Collection(account.Fields,
            field => Assert.Equal(("api_key", BooruAccountFieldKind.ApiKey, true, "api_key"),
                (field.Id, field.Kind, field.Required, field.QueryParameter)),
            field => Assert.Equal(("user_id", BooruAccountFieldKind.UserId, true, "user_id"),
                (field.Id, field.Kind, field.Required, field.QueryParameter)));
        Assert.Empty(Gelbooru.Settings.Fields);
        Assert.All(Gelbooru.BooruProfile.Endpoints, endpoint =>
            Assert.DoesNotContain(endpoint.Parameters, parameter => parameter.Name is "api_key" or "user_id"));
    }

    [Fact]
    public async Task GelbooruUsesNumberedPagesAndAnExclusiveCursorWithStrictDescendingIds()
    {
        RecordingHttp http = new(request => Json(Fixture(request.Url.Query.Contains("id%3A%3C101", StringComparison.Ordinal)
            ? "gelbooru-cursor-next.json" : "gelbooru-cursor-first.json")));
        BooruSearchRequest numbered = new("gelbooru", "scenery rating:general", 2, 2);
        BooruSearchRequest continuation = numbered with { Page = 1, BeforePostId = "101" };
        var first = Assert.IsType<BooruSearchSnapshot>(await Plugin.SearchPostsAsync(numbered, Context(http)));
        var next = Assert.IsType<BooruSearchSnapshot>(await Plugin.SearchPostsAsync(continuation, Context(http)));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(numbered, first, Gelbooru));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(continuation, next, Gelbooru));
        Assert.Equal(new[] { "103", "101" }, first.Page.Posts.Select(post => post.Id.PostId));
        Assert.Equal("101", first.Page.NextBeforePostId);
        Assert.False(first.Page.IsEnd);
        Assert.Equal("99", Assert.Single(next.Page.Posts).Id.PostId);
        Assert.True(next.Page.IsEnd);
        Assert.Null(next.Page.NextBeforePostId);
        Assert.Equal(numbered.Query, next.Page.Query);
        Assert.Collection(http.Requests,
            request => Assert.Equal(GelbooruMetadata + "&tags=scenery%20rating%3Ageneral&limit=2&pid=1", request.Url.AbsoluteUri),
            request => Assert.Equal(GelbooruMetadata + "&tags=scenery%20rating%3Ageneral%20id%3A%3C101&limit=2&pid=0", request.Url.AbsoluteUri));
        Assert.All(http.Requests, request =>
        {
            Assert.Empty(SdkValidation.ValidateHttpRequest(request, Gelbooru));
            Assert.Equal("Accept", Assert.Single(request.Headers!).Key);
        });
    }

    [Theory]
    [InlineData("[{\"id\":101}]", "unexpected-order")]
    [InlineData("[{\"id\":102}]", "unexpected-order")]
    [InlineData("[{\"id\":98},{\"id\":99}]", "unexpected-order")]
    [InlineData("[{\"id\":99},{\"id\":99}]", "malformed")]
    [InlineData("{\"@attributes\":{\"count\":8}}", "malformed")]
    [InlineData("", "empty-response")]
    public async Task GelbooruRefusesUnusableCursorPagesWithoutReportingEnd(string body, string code)
    {
        var response = await Plugin.SearchPostsAsync(new("gelbooru", "scenery", 1, 2, "101"), Context(Returning(Json(body))));
        Assert.Equal(code, Assert.IsType<BooruSearchFailure>(response).Failure.Code);
    }

    [Theory]
    [InlineData("g", BooruRating.General)]
    [InlineData("general", BooruRating.General)]
    [InlineData("s", BooruRating.Sensitive)]
    [InlineData("sensitive", BooruRating.Sensitive)]
    [InlineData("safe", BooruRating.Unknown)]
    public async Task GelbooruPostLookupBindsIdAndParsesItsOwnRatings(string raw, BooruRating rating)
    {
        RecordingHttp http = Returning(Json("{\"post\":{\"id\":103,\"rating\":\"" + raw + "\","
            + "\"file_url\":\"https://img3.gelbooru.com/images/fixture.png\","
            + "\"preview_url\":\"https://img4.gelbooru.com/thumbnails/fixture.jpg\","
            + "\"sample_url\":\"https://simg3.gelbooru.com/samples/fixture.jpg?api_key=synthetic\"}}"));
        BooruPostRequest lookup = new(new("gelbooru", "103"));
        var found = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(lookup, Context(http)));
        Assert.Empty(SdkValidation.ValidateBooruPostResult(lookup, found, Gelbooru));
        Assert.Equal(rating, found.Post.Rating);
        Assert.Equal(raw, found.Post.RawRating);
        Assert.Equal(GelbooruMetadata + "&id=103&limit=1", Assert.Single(http.Requests).Url.AbsoluteUri);
        Assert.Collection(found.Post.Media!,
            media =>
            {
                Assert.Equal(BooruMediaRole.Original, media.Role);
                Assert.Null(media.ExpectedSize);
            },
            media => Assert.Equal(BooruMediaRole.Preview, media.Role));
        Assert.Equal("wrong-post", Assert.IsType<BooruPostFailure>(
            await Plugin.ReadPostAsync(lookup, Context(Returning(Json("[{\"id\":104}]"))))).Failure.Code);
    }

    [Fact]
    public void DescribeIsPassiveAndRepeatable()
        => Assert.Equal(Plugin.Describe(), new Gelbooru02Plugin().Describe());

    [Fact]
    public void AssemblyExportsExactlyOneBooruPluginWithoutCoreOrUiReferences()
    {
        Type type = Assert.Single(typeof(Gelbooru02Plugin).Assembly.GetExportedTypes(), candidate => typeof(IPlugin).IsAssignableFrom(candidate));
        Assert.Equal(typeof(Gelbooru02Plugin), type);
        Assert.True(typeof(IBooruSourcePlugin).IsAssignableFrom(type));
        Assert.False(typeof(ISourcePlugin).IsAssignableFrom(type));
        Assert.Equal("MeowChan.OfficialSources.Gelbooru02", type.Namespace);
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
        Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(), reference => reference.Name == "libmeowchan" || reference.Name!.StartsWith("Avalonia", StringComparison.Ordinal));
        Assert.Contains(type.Assembly.GetReferencedAssemblies(), reference => reference.Name == "MeowChan.PluginSdk");
    }

    // ---- request shape -----------------------------------------------------------------------------

    [Theory]
    [InlineData("", "", 1, 0)]
    [InlineData("cat", "cat", 1, 0)]
    [InlineData("rating:safe", "rating%3Asafe", 2, 1)]
    [InlineData("cat_ears -dog", "cat_ears%20-dog", 3, 2)]
    [InlineData("ねこ", "%E3%81%AD%E3%81%93", 1000, 999)]
    [InlineData("a&b#c", "a%26b%23c", 1, 0)]
    [InlineData("100% =x+y?", "100%25%20%3Dx%2By%3F", 1, 0)]
    public async Task SearchRequestIsOneExactGetWithTheQueryEncodedOnceAndAZeroBasedPid(string query, string encoded, int page, int pid)
    {
        (BooruSearchResult result, RecordingHttp http) = await Search(Json("[]"), query, page, limit: 40);
        BooruSearchSnapshot snapshot = Assert.IsType<BooruSearchSnapshot>(result);
        Assert.Equal(query, snapshot.Page.Query);
        Assert.Equal(page, snapshot.Page.Page);
        HostHttpRequest request = Assert.Single(http.Requests);
        string expected = $"{Metadata}&tags={encoded}&limit=40&pid={pid}";
        Assert.Equal(expected, request.Url.AbsoluteUri);
        Assert.Equal(expected, request.Url.OriginalString);
        Assert.Equal("safebooruorg", request.SourceId);
        Assert.Equal(HostHttpMethod.Get, request.Method);
        KeyValuePair<string, string> header = Assert.Single(request.Headers!);
        Assert.Equal(("Accept", "application/json"), (header.Key, header.Value));
        Assert.Null(request.Validators);
        Assert.Empty(SdkValidation.ValidateHttpRequest(request, Source));
        // No credential of any kind on the wire.
        Assert.DoesNotContain("api_key", request.Url.Query);
        Assert.DoesNotContain("user_id", request.Url.Query);
    }

    [Fact]
    public async Task PostRequestAsksForOneIdWithLimitOne()
    {
        (BooruPostResult _, RecordingHttp http) = await Read(Json(Fixture("post-single.json")), Post5003);
        HostHttpRequest request = Assert.Single(http.Requests);
        Assert.Equal($"{Metadata}&id=5003&limit=1", request.Url.AbsoluteUri);
        Assert.Equal("safebooruorg", request.SourceId);
        Assert.Empty(SdkValidation.ValidateHttpRequest(request, Source));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData(" 12")]
    [InlineData("12 ")]
    [InlineData("abc")]
    [InlineData("../1")]
    [InlineData("１２")]
    [InlineData("1234567890123456789")]
    [InlineData("")]
    public async Task InvalidPostIdsFailBeforeAnyRequest(string postId)
    {
        RecordingHttp http = Returning(Json("[]"));
        BooruPostId id = new("safebooruorg", postId);
        BooruPostFailure failure = Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(new BooruPostRequest(id), Context(http)));
        Assert.Equal("post-id", failure.Failure.Code);
        Assert.Equal(id, failure.Post);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task InvalidRequestsAndForeignSourcesFailBeforeAnyRequest()
    {
        RecordingHttp http = Returning(Json("[]"));
        foreach (BooruSearchRequest request in new BooruSearchRequest[]
        {
            new("rule34", "cat", 1, 20), new("danbooru", "cat", 1, 20), new("", "cat", 1, 20),
            new("safebooruorg", "cat", 0, 20), new("safebooruorg", "cat", 1001, 20),
            new("safebooruorg", "cat", 1, 0), new("safebooruorg", "cat", 1, 101), new("safebooruorg", null!, 1, 20),
            new("safebooruorg", "bad\nquery", 1, 20), new("safebooruorg", new string('x', 1025), 1, 20),
            // This source has no cursor (opaque ids): a host that sent one violates the contract.
            new("safebooruorg", "cat", 1, 20, "5003")
        })
            Assert.Equal("invalid-request", Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, Context(http))).Failure.Code);
        Assert.Equal("invalid-request", Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(new BooruPostRequest(new BooruPostId("rule34", "7")), Context(http))).Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task EveryCallSendsExactlyOneRequestAndNeverRetries()
    {
        foreach (int status in new[] { 200, 404, 410, 429, 500, 502, 503, 301 })
        {
            RecordingHttp search = Returning(Json("[]", status));
            await Plugin.SearchPostsAsync(new BooruSearchRequest("safebooruorg", "cat", 1, 20), Context(search));
            Assert.Single(search.Requests);
            RecordingHttp post = Returning(Json("[]", status));
            await Plugin.ReadPostAsync(new BooruPostRequest(Post5003), Context(post));
            Assert.Single(post.Requests);
        }
    }

    // ---- mapping: older generation (bare array, hash + directory + image) -----------------------------

    [Fact]
    public async Task OldGenerationFixtureMapsPostsWithDerivedAddressesAndHashIntegrity()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("search-array-old.json")), "cat", page: 2, limit: 3);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal("safebooruorg", page.SourceId);
        Assert.Equal(2, page.Page);
        // A full page with no cursor: not the end, and never a next cursor.
        Assert.False(page.IsEnd);
        Assert.Null(page.NextBeforePostId);
        Assert.Equal(new[] { "5003", "5002", "5001" }, page.Posts.Select(post => post.Id.PostId));
        Assert.All(page.Posts, post => Assert.Equal("safebooruorg", post.Id.SourceId));

        BooruPost first = page.Posts[0];
        Assert.Equal(new Uri("https://safebooru.org/index.php?page=post&s=view&id=5003"), first.PostUrl);
        // No created_at in this generation ("change" is the last-change time and is not mapped), no source, no status.
        Assert.Equal(BooruFieldPresence.Rating | BooruFieldPresence.Score | BooruFieldPresence.Tags | BooruFieldPresence.Media, first.Fields);
        Assert.Null(first.CreatedAt);
        Assert.Equal(BooruRating.General, first.Rating);
        Assert.Equal("safe", first.RawRating);
        Assert.Equal(12, first.Score);
        Assert.Null(first.FavoriteCount);
        // No categories in this software: flat DAPI tags stay Unknown. Character references are decoded.
        Assert.Equal(new BooruTag[]
        {
            new("1girl", BooruTagCategory.Unknown), new("solo", BooruTagCategory.Unknown), new("smile", BooruTagCategory.Unknown),
            new("rock_&_roll", BooruTagCategory.Unknown), new("don't_look", BooruTagCategory.Unknown)
        }, first.Tags);
        // No file size anywhere: ExpectedSize stays null (unknown), the integrity claim is the MD5.
        Assert.Equal(new BooruMediaVariant[]
        {
            new(BooruMediaRole.Original, new Uri($"https://safebooru.org/images/1234/{HexA}.jpg"), ".jpg", null, 1200, 1800, Md5A),
            new(BooruMediaRole.Preview, new Uri($"https://safebooru.org/thumbnails/1234/thumbnail_{HexA}.jpg"))
        }, first.Media);

        // Quoted numbers (id, height, width, score) are read as numbers.
        BooruPost second = page.Posts[1];
        Assert.Equal(BooruRating.Questionable, second.Rating);
        Assert.Equal(0, second.Score);
        Assert.Equal(new[] { "landscape", "no_humans" }, second.Tags!.Select(tag => tag.Name));
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://safebooru.org/images/1234/ffeeddccbbaa99887766554433221100.png"), ".png", null, 640, 480, Md5B), second.Media![0]);

        // Numeric directory; null height and zero width are "not claimed"; empty tags are an empty list.
        BooruPost third = page.Posts[2];
        Assert.Equal(BooruRating.Explicit, third.Rating);
        Assert.Equal(-4, third.Score);
        Assert.Empty(third.Tags!);
        Assert.True(third.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://safebooru.org/images/99/aabbccddeeff00112233445566778899.gif"), ".gif", null, null, null, "qrvM3e7/ABEiM0RVZneImQ=="), third.Media![0]);
        Assert.Equal(new Uri("https://safebooru.org/thumbnails/99/thumbnail_aabbccddeeff00112233445566778899.jpg"), third.Media[1].Url);
    }

    // ---- mapping: newer generation ({"@attributes", "post"}) ------------------------------------------------

    [Fact]
    public async Task NewGenerationFixtureMapsExplicitAddressesDatesStatusAndSourceClaim()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("search-wrapped-new.json")), "cat", page: 1, limit: 2);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        // count 250, two posts consumed: more pages exist.
        Assert.False(page.IsEnd);
        Assert.Null(page.NextBeforePostId);

        BooruPost first = page.Posts[0];
        Assert.Equal("7002", first.Id.PostId);
        Assert.Equal(BooruFieldPresence.CreatedAt | BooruFieldPresence.Rating | BooruFieldPresence.Score | BooruFieldPresence.Tags
            | BooruFieldPresence.SourceClaim | BooruFieldPresence.IsDeleted | BooruFieldPresence.Media, first.Fields);
        Assert.Equal(new DateTimeOffset(2016, 10, 1, 12, 34, 56, TimeSpan.FromHours(-5)), first.CreatedAt);
        Assert.Equal(BooruRating.General, first.Rating);
        Assert.Equal("general", first.RawRating);
        Assert.Equal("https://example.invalid/art/7002", first.SourceClaim);
        Assert.False(first.IsDeleted);
        Assert.Equal(3, first.Score);
        BooruMediaVariant original = first.Media![0];
        // The provider's own address is kept as given: double slash and cache-buster included.
        Assert.StartsWith("//images/7/", original.Url!.AbsolutePath);
        Assert.Equal("?7002", original.Url.Query);
        Assert.Equal((BooruMediaRole.Original, (string?)".webp", (long?)null, (int?)1000, (int?)2000, (string?)Md5B), (original.Role, original.Extension, original.ExpectedSize, original.Width, original.Height, original.ExpectedMd5));
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Sample, BooruMediaRole.Preview }, first.Media.Select(variant => variant.Role));
        Assert.Equal(new Uri("https://safebooru.org//samples/7/sample_ffeeddccbbaa99887766554433221100.jpg?7002"), first.Media[1].Url);
        Assert.Equal(new Uri("https://safebooru.org/thumbnails/7/thumbnail_ffeeddccbbaa99887766554433221100.jpg?7002"), first.Media[2].Url);

        BooruPost second = page.Posts[1];
        Assert.Equal(new DateTimeOffset(2016, 9, 30, 1, 2, 3, TimeSpan.FromHours(2)), second.CreatedAt);
        Assert.Equal(BooruRating.Sensitive, second.Rating);
        Assert.Equal("", second.SourceClaim);
        Assert.True(second.IsDeleted);
        // A sample address equal to the original is not a sample; a protocol-relative preview is read as https.
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Preview }, second.Media!.Select(variant => variant.Role));
        Assert.Equal(new Uri("https://safebooru.org/thumbnails/7/thumbnail_00112233445566778899aabbccddeeff.jpg"), second.Media[1].Url);
        Assert.Equal(Md5A, second.Media[0].ExpectedMd5);
    }

    [Fact]
    public async Task SinglePostObjectInsteadOfAnArrayIsOnePost()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("search-wrapped-single.json")), "x", 1, 100);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        BooruPost post = Assert.Single(page.Posts);
        Assert.Equal("8001", post.Id.PostId);
        Assert.True(page.IsEnd);
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri($"https://safebooru.org/images/8/{HexA}.jpg"), ".jpg", null, 10, 20, Md5A), Assert.Single(post.Media!));
    }

    [Fact]
    public async Task Md5WinsOverHashAndUppercaseHexIsAccepted()
    {
        BooruPost both = await PostFrom("\"md5\":\"ffeeddccbbaa99887766554433221100\",\"hash\":\"00112233445566778899aabbccddeeff\",\"directory\":\"1\",\"image\":\"a.jpg\"");
        Assert.Equal(Md5B, both.Media![0].ExpectedMd5);
        BooruPost upper = await PostFrom("\"hash\":\"00112233445566778899AABBCCDDEEFF\"");
        Assert.Equal(Md5A, upper.Media![0].ExpectedMd5);
    }

    // ---- weak data: nothing is an error that the family simply does not provide -----------------------------

    [Fact]
    public async Task MissingMalformedAndNullHashesAreMissingClaimsNeverErrors()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("search-weak-data.json")), "x", 1, 100);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal(new[] { "6004", "6003", "6002", "6001" }, page.Posts.Select(post => post.Id.PostId));
        foreach ((string id, string name) in new[] { ("6004", "nohash"), ("6003", "badhash"), ("6002", "nullhash") })
        {
            BooruPost post = page.Posts.Single(candidate => candidate.Id.PostId == id);
            // The original stays selectable without integrity claims; no preview is derived from an untrusted hash.
            BooruMediaVariant variant = Assert.Single(post.Media!);
            Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri($"https://safebooru.org/images/6/{name}.jpg"), ".jpg", null, 100, 100, null), variant);
        }
        // An unsafe directory or file name yields no address at all, but the hash claim stays.
        BooruPost unsafePath = page.Posts[3];
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, null, null, null, 100, 100, "ASNFZ4mrze8BI0VniavN7w=="), Assert.Single(unsafePath.Media!));
    }

    [Fact]
    public async Task AddressesOutsideTheDeclaredMediaHostAreNeverUsedAndTheLayoutAddressTakesOver()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("search-foreign-hosts.json")), "x", 1, 100);
        BooruPost post = Assert.Single(Assert.IsType<BooruSearchSnapshot>(result).Page.Posts);
        // Foreign host, http and a non-default port are dropped; the sample (http) is dropped entirely.
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Preview }, post.Media!.Select(variant => variant.Role));
        Assert.Equal(new Uri("https://safebooru.org/images/9/x.jpg"), post.Media[0].Url);
        Assert.Equal(new Uri($"https://safebooru.org/thumbnails/9/thumbnail_{HexA}.jpg"), post.Media[1].Url);
    }

    [Fact]
    public async Task NoMediaFieldsMeansNoMediaFlagAndOnlyDimensionsStillMakeAnOriginalClaim()
    {
        BooruPost none = await PostFrom("\"tags\":\"a\"");
        Assert.False(none.Fields.HasFlag(BooruFieldPresence.Media));
        Assert.Null(none.Media);
        BooruPost dimensions = await PostFrom("\"width\":5,\"height\":6");
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, null, null, null, 5, 6, null), Assert.Single(dimensions.Media!));
        BooruPost empty = await PostFrom("\"file_url\":null");
        Assert.True(empty.Fields.HasFlag(BooruFieldPresence.Media));
        Assert.Empty(empty.Media!);
    }

    [Fact]
    public async Task AbsentFieldsStayUnsetAndNullFieldsAreFlaggedNulls()
    {
        BooruPost bare = await PostFrom("");
        Assert.Equal(BooruFieldPresence.None, bare.Fields);
        Assert.Null(bare.Tags);
        Assert.Equal(BooruRating.Unknown, bare.Rating);
        BooruPost nulls = await PostFrom("\"rating\":null,\"score\":null,\"source\":null,\"tags\":null");
        Assert.Equal(BooruFieldPresence.Rating | BooruFieldPresence.Score | BooruFieldPresence.SourceClaim, nulls.Fields);
        Assert.Null(nulls.Score);
        Assert.Null(nulls.SourceClaim);
        Assert.Null(nulls.Tags);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    public async Task NonStringTagsAreUnknown(string value)
    {
        BooruPost post = await PostFrom("\"tags\":" + value);
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(post.Tags);
    }

    [Theory]
    [InlineData("blocked_tag", "")]
    [InlineData("", "blocked_tag")]
    public async Task DuplicateTagsAreUnknown(string first, string second)
    {
        BooruPost post = await PostFrom($"\"tags\":\"{first}\",\"tags\":\"{second}\"");
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(post.Tags);
    }

    [Theory]
    [InlineData("deleted", "active", true)]
    [InlineData("active", "deleted", true)]
    [InlineData("deleted", "deleted", true)]
    [InlineData("pending", "active", true)]
    [InlineData("active", "active", false)]
    public async Task ConflictingStatusesAreTreatedAsDeleted(string first, string second, bool deleted)
    {
        BooruPost post = await PostFrom($"\"status\":\"{first}\",\"status\":\"{second}\"");
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.IsDeleted));
        Assert.Equal(deleted, post.IsDeleted);
    }

    [Theory]
    [InlineData("[{\"id\":41,\"id\":42}]")]
    [InlineData("[{\"id\":\"0042\"}]")]
    public async Task ExactReadRejectsAmbiguousOrNoncanonicalResponseId(string body)
    {
        BooruPostFailure failure = Assert.IsType<BooruPostFailure>((await Read(Json(body), new("safebooruorg", "42"))).Result);
        Assert.Equal("malformed", failure.Failure.Code);
    }

    // ---- ratings, dates, tags -----------------------------------------------------------------------------

    [Theory]
    [InlineData("safe", BooruRating.General)]
    [InlineData("s", BooruRating.Unknown)]
    [InlineData("general", BooruRating.General)]
    [InlineData("g", BooruRating.General)]
    [InlineData("SAFE", BooruRating.General)]
    [InlineData("sensitive", BooruRating.Sensitive)]
    [InlineData("questionable", BooruRating.Questionable)]
    [InlineData("q", BooruRating.Questionable)]
    [InlineData("explicit", BooruRating.Explicit)]
    [InlineData("e", BooruRating.Explicit)]
    [InlineData("weird", BooruRating.Unknown)]
    public async Task RatingWordsOfTheFamilyMapAndTheRawWordIsKept(string raw, BooruRating expected)
    {
        BooruPost post = await PostFrom($"\"rating\":\"{raw}\"");
        Assert.Equal(expected, post.Rating);
        Assert.Equal(raw, post.RawRating);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Rating));
    }

    [Fact]
    public async Task OverlongUnknownRatingKeepsTheFlagButNoRawText()
    {
        BooruPost post = await PostFrom($"\"rating\":\"{new string('x', 17)}\"");
        Assert.Equal(BooruRating.Unknown, post.Rating);
        Assert.Null(post.RawRating);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Rating));
    }

    [Theory]
    [InlineData("\"Sat Oct 01 12:34:56 -0500 2016\"", 2016, 10, 1, 12, 34, 56, -5)]
    [InlineData("\"Sun Jan 7 00:00:01 +0000 2024\"", 2024, 1, 7, 0, 0, 1, 0)]
    [InlineData("\"2023-05-06T07:08:09+02:00\"", 2023, 5, 6, 7, 8, 9, 2)]
    [InlineData("\"2023-05-06T07:08:09Z\"", 2023, 5, 6, 7, 8, 9, 0)]
    [InlineData("1700000000", 2023, 11, 14, 22, 13, 20, 0)]
    [InlineData("\"1700000000\"", 2023, 11, 14, 22, 13, 20, 0)]
    public async Task CreatedAtIsReadFromTheFamilysDateFormsAndOtherwiseNotClaimed(string json, int year, int month, int day, int hour, int minute, int second, int offsetHours)
    {
        BooruPost post = await PostFrom("\"created_at\":" + json);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.FromHours(offsetHours)), post.CreatedAt);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.CreatedAt));
    }

    [Theory]
    [InlineData("\"yesterday\"")]
    [InlineData("\"Sat Oct 01 12:34:56 +9999 2016\"")]
    [InlineData("\"\"")]
    [InlineData("null")]
    [InlineData("true")]
    public async Task UnreadableDatesAreNotClaimedAndNeverAnError(string json)
    {
        BooruPost post = await PostFrom("\"created_at\":" + json);
        Assert.Null(post.CreatedAt);
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.CreatedAt));
    }

    [Fact]
    public async Task TagsKeepTheSitesSpellingFirstOccurrenceWinsAndAllAreUnknown()
    {
        BooruPost post = await PostFrom("\"tags\":\"  b a b  &amp;_x  c&#039;d_(e) \"");
        Assert.Equal(new[] { "b", "a", "&_x", "c'd_(e)" }, post.Tags!.Select(tag => tag.Name));
        Assert.All(post.Tags!, tag => Assert.Equal(BooruTagCategory.Unknown, tag.Category));
    }

    [Theory]
    [InlineData("\"tags\":\"a&#32;b\"")]
    [InlineData("\"tags\":\"a&#10;b\"")]
    public async Task TagsThatDecodeToWhitespaceOrControlsMakeTheResponseMalformed(string fields)
        => Assert.Equal("malformed", await MalformedCode("[{\"id\":7," + fields + "}]"));

    [Fact]
    public async Task TooManyOrOverlongTagsAreMalformed()
    {
        Assert.Equal("malformed", await MalformedCode("[{\"id\":7,\"tags\":\"" + string.Join(' ', Enumerable.Range(0, 4097).Select(i => "t" + i)) + "\"}]"));
        Assert.Equal("malformed", await MalformedCode("[{\"id\":7,\"tags\":\"" + new string('x', 257) + "\"}]"));
        BooruPost ok = await PostFrom("\"tags\":\"" + string.Join(' ', Enumerable.Range(0, 4096).Select(i => "t" + i)) + "\"");
        Assert.Equal(4096, ok.Tags!.Count);
    }

    // ---- empty results and paging -------------------------------------------------------------------------

    [Theory]
    [InlineData("search-empty-array.json")]
    [InlineData("search-empty-attributes.json")]
    public async Task EmptyResultsAreAnEndSnapshotNotAFailure(string fixture)
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture(fixture)), "nothing", page: 5, limit: 20);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Empty(page.Posts);
        Assert.True(page.IsEnd);
        Assert.Equal(5, page.Page);
        Assert.Null(page.NextBeforePostId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n ")]
    public async Task AnEmptyBodyOfAnOldSiteIsAnEmptyFinalPageEvenWithAHtmlContentType(string body)
    {
        foreach (string contentType in new[] { "application/json", "text/html; charset=UTF-8", "text/plain" })
        {
            (BooruSearchResult result, _) = await Search(Json(body, contentType: contentType), "nothing", 3, 20);
            BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
            Assert.Empty(page.Posts);
            Assert.True(page.IsEnd);
        }
    }

    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(4, 3, true)]
    [InlineData(100, 3, true)]
    [InlineData(2, 2, false)]
    [InlineData(3, 2, true)]
    [InlineData(1, 0, true)]
    public async Task WithoutACountIsEndIsTrueOnlyWhenFewerPostsThanTheLimitCame(int limit, int count, bool isEnd)
    {
        string body = "[" + string.Join(',', Enumerable.Range(1, count).Reverse().Select(id => $"{{\"id\":{id}}}")) + "]";
        (BooruSearchResult result, _) = await Search(Json(body), "q", 1, limit);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal(count, page.Posts.Count);
        Assert.Equal(isEnd, page.IsEnd);
        Assert.Null(page.NextBeforePostId);
    }

    [Theory]
    [InlineData(1, 2, 4, false)] // two of four consumed
    [InlineData(1, 2, 3, false)]
    [InlineData(2, 2, 4, true)]  // (2-1)*2+2 reaches the total
    [InlineData(1, 2, 2, true)]  // a full page that exactly exhausts the provider's count
    public async Task AProvidersTotalCountEndsThePassWhenThePagesSoFarReachIt(int page, int limit, int total, bool isEnd)
    {
        string posts = string.Join(',', Enumerable.Range(1, limit).Reverse().Select(id => $"{{\"id\":{id + 100 * page}}}"));
        string body = $"{{\"@attributes\":{{\"limit\":{limit},\"offset\":0,\"count\":{total}}},\"post\":[{posts}]}}";
        BooruSearchPage result = Assert.IsType<BooruSearchSnapshot>((await Search(Json(body), "q", page, limit)).Result).Page;
        Assert.Equal(isEnd, result.IsEnd);
        Assert.Null(result.NextBeforePostId);
    }

    [Fact]
    public async Task NumberedPagingNeverProducesACursorAndEveryPageEchoesItsNumber()
    {
        foreach (int number in new[] { 1, 2, 17, 1000 })
        {
            (BooruSearchResult result, RecordingHttp http) = await Search(Json(Fixture("search-wrapped-new.json")), "cat", number, 2);
            BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
            Assert.Equal(number, page.Page);
            Assert.Null(page.NextBeforePostId);
            Assert.EndsWith($"&limit=2&pid={number - 1}", Assert.Single(http.Requests).Url.AbsoluteUri);
        }
    }

    // ---- malformed, oversize and wrong-shape responses --------------------------------------------------------

    [Theory]
    [InlineData("malformed-json.json", "malformed")]
    [InlineData("wrong-shape.json", "malformed")]
    [InlineData("duplicate-ids.json", "malformed")]
    [InlineData("html-page.html", "not-json")]
    [InlineData("xml-error.xml", "access-denied")]
    public async Task UnusableBodiesAreFailuresWithConstantMessages(string fixture, string code)
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture(fixture)), "secret_tag", 1, 20);
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>(result);
        Assert.Equal(code, failure.Failure.Code);
        Assert.DoesNotContain("secret_tag", JsonSerializer.Serialize(failure));
        // The single-post read asks for one post, so a two-post body is "too many" before it is "duplicate".
        (BooruPostResult post, _) = await Read(Json(Fixture(fixture)), Post5003);
        Assert.Equal(fixture == "duplicate-ids.json" ? "too-many-posts" : code, Assert.IsType<BooruPostFailure>(post).Failure.Code);
    }

    [Fact]
    public async Task MoreThanTheRequestedLimitIsRejectedAndNothingIsTruncated()
    {
        (BooruSearchResult result, _) = await Search(Json(Fixture("too-many-posts.json")), "q", 1, 3);
        Assert.Equal("too-many-posts", Assert.IsType<BooruSearchFailure>(result).Failure.Code);
        // The single-post read asks for one post: a site that ignored the id and sent a page is rejected.
        (BooruPostResult post, _) = await Read(Json(Fixture("too-many-posts.json")), new BooruPostId("safebooruorg", "4"));
        Assert.Equal("too-many-posts", Assert.IsType<BooruPostFailure>(post).Failure.Code);
    }

    [Fact]
    public async Task AnOversizeBodyIsRejectedByLengthBeforeParsing()
    {
        byte[] big = new byte[SdkLimits.MaximumMetadataBytes + 1];
        Array.Fill(big, (byte)' ');
        HostHttpResponse response = new(200, new Uri(Metadata), new Dictionary<string, string> { ["Content-Type"] = "application/json" }, big);
        Assert.Equal("too-large", Assert.IsType<BooruSearchFailure>((await Search(response)).Result).Failure.Code);
        Assert.Equal("too-large", Assert.IsType<BooruPostFailure>((await Read(response, Post5003)).Result).Failure.Code);
    }

    [Fact]
    public async Task ABodyJustAtTheLimitIsStillParsed()
    {
        byte[] body = new byte[SdkLimits.MaximumMetadataBytes];
        Array.Fill(body, (byte)' ');
        Encoding.ASCII.GetBytes("[]").CopyTo(body, 0);
        HostHttpResponse response = new(200, new Uri(Metadata), new Dictionary<string, string> { ["Content-Type"] = "application/json" }, body);
        Assert.True(Assert.IsType<BooruSearchSnapshot>((await Search(response)).Result).Page.IsEnd);
    }

    [Fact]
    public async Task NonJsonContentTypesAreRejectedButOldSitesHtmlLabelWithAJsonBodyIsAccepted()
    {
        Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>((await Search(Json("[]", contentType: "image/png"))).Result).Failure.Code);
        Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>((await Search(Json("[]", contentType: "application/xml"))).Result).Failure.Code);
        Assert.IsType<BooruSearchSnapshot>((await Search(Json("[]", contentType: "text/html; charset=utf-8"))).Result);
        Assert.IsType<BooruSearchSnapshot>((await Search(Json("[]", contentType: "TEXT/JSON"))).Result);
        HostHttpResponse noType = new(200, new Uri(Metadata), new Dictionary<string, string>(), Encoding.UTF8.GetBytes("[]"));
        Assert.IsType<BooruSearchSnapshot>((await Search(noType)).Result);
        // A BOM before the JSON is accepted.
        HostHttpResponse bom = new(200, new Uri(Metadata), new Dictionary<string, string> { ["Content-Type"] = "application/json" }, [0xEF, 0xBB, 0xBF, (byte)'[', (byte)']']);
        Assert.IsType<BooruSearchSnapshot>((await Search(bom)).Result);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("[null]")]
    [InlineData("[\"x\"]")]
    [InlineData("[{}]")]
    [InlineData("[{\"id\":0}]")]
    [InlineData("[{\"id\":-3}]")]
    [InlineData("[{\"id\":\"abc\"}]")]
    [InlineData("[{\"id\":1.5}]")]
    [InlineData("[{\"id\":true}]")]
    [InlineData("[{\"id\":99999999999999999999}]")]
    [InlineData("[{\"id\":7,\"score\":\"high\"}]")]
    [InlineData("[{\"id\":7,\"score\":99999999999}]")]
    [InlineData("[{\"id\":7,\"score\":1.5}]")]
    [InlineData("[{\"id\":7,\"rating\":5}]")]
    [InlineData("[{\"id\":7,\"width\":\"wide\"}]")]
    [InlineData("[{\"id\":7,\"source\":5}]")]
    [InlineData("{\"@attributes\":[],\"post\":[]}")]
    [InlineData("{\"@attributes\":{\"count\":-1},\"post\":[]}")]
    [InlineData("{\"@attributes\":{\"count\":\"many\"},\"post\":[]}")]
    [InlineData("{\"post\":\"x\"}")]
    public async Task StructurallyWrongPostsMakeTheWholeResponseMalformed(string body)
        => Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search(Json(body), "q", 1, 20)).Result).Failure.Code);

    [Fact]
    public async Task AnOverlongSourceClaimIsMalformedWhileAMaximalOneIsKept()
    {
        Assert.Equal("malformed", await MalformedCode("[{\"id\":7,\"source\":\"" + new string('s', 4097) + "\"}]"));
        BooruPost post = await PostFrom("\"source\":\"" + new string('s', 4096) + "\"");
        Assert.Equal(4096, post.SourceClaim!.Length);
    }

    [Fact]
    public async Task ControlCharactersAndDeepNestingNeverEscapeAsExceptions()
    {
        Assert.Equal("malformed", await MalformedCode("[{\"id\":7,\"tags\":\"a\\u0001b\"}]"));
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search(Json(new string('[', 200) + new string(']', 200)))).Result).Failure.Code);
    }

    // ---- provider error answers and HTTP statuses --------------------------------------------------------------

    [Fact]
    public async Task SearchDownIsAWaitNotAnEmptyPageAndNeverAnError()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred search = Assert.IsType<BooruSearchDeferred>((await Search(Json(Fixture("error-search-down.json")))).Result);
        Assert.Equal("provider-unavailable", search.ReasonCode);
        Assert.Null(search.HttpStatusCode);
        Assert.InRange(search.RetryAt, before.AddSeconds(4), DateTimeOffset.UtcNow.AddSeconds(6));
        BooruPostDeferred post = Assert.IsType<BooruPostDeferred>((await Read(Json(Fixture("error-search-down.json")), Post5003)).Result);
        Assert.Equal("provider-unavailable", post.ReasonCode);
        Assert.Equal(Post5003, post.Post);
    }

    [Fact]
    public async Task AuthenticationAndDeepPagingAnswersAreFailuresWithStableCodes()
    {
        BooruSearchFailure auth = Assert.IsType<BooruSearchFailure>((await Search(Json(Fixture("error-authentication.json")))).Result);
        Assert.Equal("access-denied", auth.Failure.Code);
        Assert.DoesNotContain("example.invalid", JsonSerializer.Serialize(auth));
        Assert.Equal("page-limit", Assert.IsType<BooruSearchFailure>((await Search(Json(Fixture("error-too-deep.json")), "q", 900, 100)).Result).Failure.Code);
        Assert.Equal("access-denied", Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("error-authentication.json")), Post5003)).Result).Failure.Code);
    }

    [Fact]
    public async Task SuccessTrueOrAStringSuccessFalseAreHandledByTheSameRule()
    {
        Assert.Equal("provider-unavailable", Assert.IsType<BooruSearchDeferred>((await Search(Json("{\"success\":\"false\",\"message\":\"overloaded\"}"))).Result).ReasonCode);
        // success=true without any post key is not a page.
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search(Json("{\"success\":true}"))).Result).Failure.Code);
    }

    [Theory]
    [InlineData(404, "not-found")]
    [InlineData(410, "page-limit")]
    [InlineData(401, "access-denied")]
    [InlineData(403, "access-denied")]
    [InlineData(421, "http-421")]
    [InlineData(301, "redirect")]
    [InlineData(302, "redirect")]
    [InlineData(500, "http-500")]
    [InlineData(418, "http-418")]
    public async Task SearchStatusesMapToStableFailureCodes(int status, string code)
    {
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>((await Search(Json("<html>no</html>", status, contentType: "text/html"))).Result);
        Assert.Equal(code, failure.Failure.Code);
        Assert.Equal(status, failure.Failure.HttpStatusCode);
    }

    [Theory]
    [InlineData(429, "provider-throttled", 60)]
    [InlineData(502, "provider-unavailable", 5)]
    [InlineData(503, "provider-unavailable", 5)]
    public async Task ThrottleAndOutageStatusesAreWaitsWithTheirDefaultDelays(int status, string reason, int seconds)
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred deferred = Assert.IsType<BooruSearchDeferred>((await Search(Json("", status))).Result);
        Assert.Equal(reason, deferred.ReasonCode);
        Assert.Equal(status, deferred.HttpStatusCode);
        Assert.InRange(deferred.RetryAt, before.AddSeconds(seconds), DateTimeOffset.UtcNow.AddSeconds(seconds));
        BooruPostDeferred post = Assert.IsType<BooruPostDeferred>((await Read(Json("", status), Post5003)).Result);
        Assert.Equal((reason, status), (post.ReasonCode, post.HttpStatusCode));
    }

    [Fact]
    public async Task RetryAfterSecondsAndDatesAreHonouredAndCapped()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred seconds = Assert.IsType<BooruSearchDeferred>((await Search(Json("", 429, headers: ("Retry-After", "120")))).Result);
        Assert.InRange(seconds.RetryAt, before.AddSeconds(120), DateTimeOffset.UtcNow.AddSeconds(120));
        BooruSearchDeferred capped = Assert.IsType<BooruSearchDeferred>((await Search(Json("", 429, headers: ("Retry-After", "99999999999999999999999")))).Result);
        Assert.InRange(capped.RetryAt, before.AddHours(24), DateTimeOffset.UtcNow.AddHours(24));
        DateTimeOffset due = DateTimeOffset.UtcNow.AddMinutes(10).AddSeconds(1);
        string date = due.ToString("r", CultureInfo.InvariantCulture);
        BooruSearchDeferred dated = Assert.IsType<BooruSearchDeferred>((await Search(Json("", 503, headers: ("retry-after", date)))).Result);
        Assert.Equal(DateTimeOffset.ParseExact(date, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), dated.RetryAt);
    }

    [Fact]
    public async Task HostDeferralsAndFailuresPassThroughUnchanged()
    {
        HostHttpDeferred host = new(DateTimeOffset.UtcNow.AddMinutes(3), "host-pacing", 429);
        BooruSearchDeferred search = Assert.IsType<BooruSearchDeferred>((await Search(host)).Result);
        Assert.Equal((host.RetryAt, host.ReasonCode, host.HttpStatusCode), (search.RetryAt, search.ReasonCode, search.HttpStatusCode));
        BooruPostDeferred post = Assert.IsType<BooruPostDeferred>((await Read(host, Post5003)).Result);
        Assert.Equal((host.RetryAt, host.ReasonCode, host.HttpStatusCode), (post.RetryAt, post.ReasonCode, post.HttpStatusCode));
        FailureDetail detail = new("host-denied", "No.");
        Assert.Same(detail, Assert.IsType<BooruSearchFailure>((await Search(new HostHttpFailure(detail))).Result).Failure);
        Assert.Same(detail, Assert.IsType<BooruPostFailure>((await Read(new HostHttpFailure(detail), Post5003)).Result).Failure);
    }

    // ---- single-post reads -------------------------------------------------------------------------------------

    [Fact]
    public async Task SinglePostFixtureIsASnapshotOfTheRequestedPost()
    {
        BooruPost post = Assert.IsType<BooruPostSnapshot>((await Read(Json(Fixture("post-single.json")), Post5003)).Result).Post;
        Assert.Equal(Post5003, post.Id);
        Assert.Equal(new Uri("https://safebooru.org/index.php?page=post&s=view&id=5003"), post.PostUrl);
        Assert.Equal(Md5A, post.Media![0].ExpectedMd5);
        Assert.Null(post.Media[0].ExpectedSize);
    }

    [Fact]
    public async Task AResponseForAnotherPostIsRejected()
    {
        // The site ignored the id and answered with some other post: never returned as the requested one.
        BooruPostFailure wrong = Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("post-single.json")), new BooruPostId("safebooruorg", "42"))).Result);
        Assert.Equal("wrong-post", wrong.Failure.Code);
    }

    [Theory]
    [InlineData("safebooruorg", Metadata)]
    [InlineData("gelbooru", GelbooruMetadata)]
    public async Task EmptyDapiResultsConfirmAbsenceForTheRequestedId(string sourceId, string endpoint)
    {
        BooruPostId id = new(sourceId, "5003");
        foreach (string fixture in new[] { "search-empty-array.json", "search-empty-attributes.json" })
        {
            HostHttpResponse response = Json(Fixture(fixture)) with { FinalUri = new(endpoint + "&id=5003&limit=1") };
            (BooruPostResult result, RecordingHttp http) = await Read(response, id);
            BooruPostNotFound notFound = Assert.IsType<BooruPostNotFound>(result);
            Assert.Equal(id, notFound.Post);
            Assert.Null(notFound.HttpStatusCode);
            Assert.Equal(response.FinalUri, Assert.Single(http.Requests).Url);
        }
    }

    [Theory]
    [InlineData("safebooruorg", Metadata)]
    [InlineData("gelbooru", GelbooruMetadata)]
    public async Task UnconfirmedPost404sAreFetchFailures(string sourceId, string endpoint)
    {
        BooruPostId id = new(sourceId, "5003");
        foreach (HostHttpResponse response in new[]
        {
            Json("<html><title>404 Not Found</title></html>", 404, "text/html"),
            Json("", 404, "text/plain"),
            Json("""{"status":404,"message":"Not Found"}""", 404),
            Json("[]", 404),
            Json("<html><title>Just a moment</title></html>", 404, "text/html", ("cf-mitigated", "challenge"))
        })
        {
            BooruPostFailure failure = Assert.IsType<BooruPostFailure>((await Read(
                response with { FinalUri = new(endpoint + "&id=5003&limit=1") }, id)).Result);
            Assert.Equal(id, failure.Post);
            Assert.Equal("http-404", failure.Failure.Code);
            Assert.Equal(404, failure.Failure.HttpStatusCode);
        }

        HostHttpFailure rejected = new(new("http-network", "The host could not verify the authenticated response.", 404));
        BooruPostFailure rejectedPost = Assert.IsType<BooruPostFailure>((await Read(rejected, id)).Result);
        Assert.Equal(id, rejectedPost.Post);
        Assert.Equal("http-404", rejectedPost.Failure.Code);
        Assert.Equal(404, rejectedPost.Failure.HttpStatusCode);
    }

    [Theory]
    [InlineData("safebooruorg", Metadata)]
    [InlineData("gelbooru", GelbooruMetadata)]
    public async Task DeniedOrChallengedPostLookupsDoNotReportAbsence(string sourceId, string endpoint)
    {
        BooruPostId id = new(sourceId, "5003");
        foreach (int status in new[] { 401, 403 })
        {
            HostHttpResponse denied = Json("", status) with { FinalUri = new(endpoint + "&id=5003&limit=1") };
            BooruPostFailure failure = Assert.IsType<BooruPostFailure>((await Read(denied, id)).Result);
            Assert.Equal("access-denied", failure.Failure.Code);
            Assert.Equal(status, failure.Failure.HttpStatusCode);
        }

        FailureDetail challenge = new("browser-challenge", "The provider requires a browser challenge.");
        BooruPostFailure challenged = Assert.IsType<BooruPostFailure>((await Read(new HostHttpFailure(challenge), id)).Result);
        Assert.Same(challenge, challenged.Failure);
    }

    [Fact]
    public async Task EmptyBodyOrGoneStatusDoesNotConfirmAbsence()
    {
        // An empty body can be an overload artifact: the host keeps what it knows.
        Assert.Equal("empty-response", Assert.IsType<BooruPostFailure>((await Read(Json(""), Post5003)).Result).Failure.Code);
        Assert.Equal("http-410", Assert.IsType<BooruPostFailure>((await Read(Json("", 410), Post5003)).Result).Failure.Code);
    }

    // ---- cancellation ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task CancellationIsHonouredBeforeAndAfterTheRequest()
    {
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        RecordingHttp http = Returning(Json("[]"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.SearchPostsAsync(new BooruSearchRequest("safebooruorg", "cat", 1, 20), Context(http), cancelled.Token));
        Assert.Empty(http.Requests);
        using CancellationTokenSource late = new();
        RecordingHttp inFlight = new(_ => { late.Cancel(); return Json("[{\"id\":1}]"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.SearchPostsAsync(new BooruSearchRequest("safebooruorg", "cat", 1, 20), Context(inFlight), late.Token));
        using CancellationTokenSource latePost = new();
        RecordingHttp inFlightPost = new(_ => { latePost.Cancel(); return Json("[{\"id\":5003}]"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.ReadPostAsync(new BooruPostRequest(Post5003), Context(inFlightPost), latePost.Token));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "gelbooru02", name));

    private static HostHttpResponse Json(string body, int status = 200, string contentType = "application/json; charset=utf-8", (string Name, string Value)? headers = null)
    {
        Dictionary<string, string> map = new() { ["Content-Type"] = contentType };
        if (headers is { } header) map[header.Name] = header.Value;
        return new HostHttpResponse(status, new Uri(Metadata), map, Encoding.UTF8.GetBytes(body));
    }

    private static RecordingHttp Returning(HostHttpResult result) => new(_ => result);

    private static async Task<(BooruSearchResult Result, RecordingHttp Http)> Search(HostHttpResult response, string query = "cat", int page = 1, int limit = 20)
    {
        RecordingHttp http = Returning(response);
        BooruSearchRequest request = new("safebooruorg", query, page, limit);
        BooruSearchResult result = await Plugin.SearchPostsAsync(request, Context(http));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, result, Source));
        Assert.Single(http.Requests);
        return (result, http);
    }

    private static async Task<(BooruPostResult Result, RecordingHttp Http)> Read(HostHttpResult response, BooruPostId post)
    {
        RecordingHttp http = Returning(response);
        BooruPostRequest request = new(post);
        BooruPostResult result = await Plugin.ReadPostAsync(request, Context(http));
        SourceDescription source = Plugin.Describe().Sources.Single(candidate => candidate.SourceId == post.SourceId);
        Assert.Empty(SdkValidation.ValidateBooruPostResult(request, result, source));
        Assert.Single(http.Requests);
        return (result, http);
    }

    // A post with id 5003 and the given raw JSON fields, parsed through the single-post endpoint.
    private static async Task<BooruPost> PostFrom(string fields)
        => Assert.IsType<BooruPostSnapshot>((await Read(Json("[{\"id\":5003" + (fields.Length == 0 ? "" : "," + fields) + "}]"), Post5003)).Result).Post;

    private static async Task<string> MalformedCode(string body)
        => Assert.IsType<BooruSearchFailure>((await Search(Json(body), "q", 1, 100)).Result).Failure.Code;

    private static PluginCallContext Context(IHostHttp http) => new(new PluginConfiguration("test", new SettingsSnapshot("1", []),
        new Dictionary<string, SettingsSnapshot>()), http, new NoServices(), new NoServices(), new NoServices());

    private sealed class RecordingHttp(Func<HostHttpRequest, HostHttpResult> respond) : IHostHttp
    {
        internal List<HostHttpRequest> Requests { get; } = [];
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class NoServices : IImageAssetReader, IPluginResources, IPluginLog
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default) => throw new InvalidOperationException("A booru source cannot read image assets.");
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException("A booru source needs no local resources.");
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException("Unexpected logging");
    }
}
