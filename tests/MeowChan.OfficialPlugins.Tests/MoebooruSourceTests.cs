using System.Globalization;
using System.Text;
using System.Text.Json;
using MeowChan.OfficialSources.Moebooru;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialPlugins.Tests;

// Offline tests: a recording fake host answers with canned responses; no test contacts a booru site.
public sealed class MoebooruSourceTests
{
    private static readonly MoebooruPlugin Plugin = new();
    private static readonly SourceDescription Yandere = Plugin.Describe().Sources.Single(source => source.SourceId == "yandere");
    private static readonly SourceDescription Konachan = Plugin.Describe().Sources.Single(source => source.SourceId == "konachan");
    private static readonly BooruPostId Seven = new("yandere", "7");
    private const string Envelope = "&api_version=2&include_tags=1";

    private static SourceDescription SourceOf(string sourceId) => sourceId == "yandere" ? Yandere : Konachan;

    // ---- description -------------------------------------------------------------------------------

    [Fact]
    public void DescriptionValidatesIsInertAndDeclaresTheExactBooruContract()
    {
        PluginDescription description = Plugin.Describe();
        Assert.Empty(SdkValidation.ValidateDescriptions(new[] { description }));
        Assert.Equal("meowchan.official.moebooru", description.PluginId);
        Assert.Equal("Moebooru", description.Name);
        Assert.Equal("1.0.0", description.PluginVersion);
        Assert.Equal(SdkContract.Version, description.SdkVersion);
        Assert.Equal("MeowChan", description.Author);
        Assert.Contains("Experimental", description.Description);
        Assert.Empty(description.Filters);
        Assert.Empty(description.Settings.Fields);
        Assert.Equal(new[] { "access", "limits", "instance-yandere", "instance-konachan" }, description.Information.Select(entry => entry.Key));
        InformationEntry access = description.Information.Single(entry => entry.Key == "access");
        Assert.Contains("Experimental", access.Value);
        Assert.Contains("read-only", access.Value);
        Assert.Contains("API key", access.Value);
        Assert.Contains("source tags", access.Value);
        Assert.Contains("media queue", access.Value);
        InformationEntry limits = description.Information.Single(entry => entry.Key == "limits");
        Assert.Equal(InformationKind.List, limits.Kind);
        Assert.Contains(limits.Items!, item => item.Contains("id:<post id>"));
        Assert.Contains(limits.Items!, item => item.Contains("HTTP 421"));

        Assert.Equal(new[] { "yandere", "konachan" }, description.Sources.Select(source => source.SourceId));
        Assert.All(description.Sources, source =>
        {
            Assert.Equal(SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia | SourceCapabilities.Previews, source.Capabilities);
            // Experimental, and listed in descending post id order for a search and an "id:<N" continuation.
            Assert.Equal(SourceMaturity.Experimental, source.Maturity);
            Assert.Equal(PostOrderKind.DecimalPostId, source.PostOrder);
            Assert.Empty(source.Routes);
            Assert.Empty(source.Settings.Fields);
        });
        Assert.Equal("yande.re", Yandere.Name);
        Assert.Equal(new Uri("https://yande.re/"), Yandere.BaseUri);
        Assert.Equal(new[]
        {
            new HttpHostDeclaration("yande.re", HttpHostPurpose.Metadata),
            new HttpHostDeclaration("files.yande.re", HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia),
            new HttpHostDeclaration("assets.yande.re", HttpHostPurpose.PreviewMedia)
        }, Yandere.HttpHosts);
        Assert.Equal(new Uri("https://konachan.com/"), Konachan.BaseUri);
        const HttpHostPurpose all = HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia;
        Assert.Equal(new[] { new HttpHostDeclaration("konachan.com", all) }, Konachan.HttpHosts);
    }

    [Fact]
    public void EachInstanceRowIsExperimentalDisabledByDefaultAndDescribedByItsOwnEntry()
    {
        PluginDescription description = Plugin.Describe();
        InformationEntry yandere = description.Information.Single(entry => entry.SourceId == "yandere");
        Assert.Equal("yande.re", yandere.Label);
        Assert.Equal("Moebooru instance yande.re, experimental, disabled by default.", yandere.Value);
        InformationEntry konachan = description.Information.Single(entry => entry.SourceId == "konachan");
        Assert.Equal("Moebooru instance konachan.com, experimental, disabled by default.", konachan.Value);
        Assert.Equal(2, description.Sources.Count);
        Assert.All(description.Sources, source => Assert.Equal(SourceMaturity.Experimental, source.Maturity));
    }

    [Fact]
    public void OnlyVettedInstancesAreDeclaredNeverTheExcludedFamilies()
    {
        string[] excluded = { "rule34", "allthefallen", "sankaku", "gelbooru", "e621", "e926" };
        foreach (SourceDescription source in Plugin.Describe().Sources)
        {
            Assert.DoesNotContain(excluded, word => source.SourceId.Contains(word, StringComparison.OrdinalIgnoreCase) || source.BaseUri.Host.Contains(word, StringComparison.OrdinalIgnoreCase));
            Assert.All(source.HttpHosts, host => Assert.DoesNotContain(excluded, word => host.Host.Contains(word, StringComparison.OrdinalIgnoreCase)));
        }
        // Exact hosts only: no wildcard, port, scheme or path in any declaration.
        Assert.All(Plugin.Describe().Sources.SelectMany(source => source.HttpHosts), host => Assert.Matches("^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$", host.Host));
    }

    [Fact]
    public void DescribeIsPassiveAndRepeatable()
        => Assert.Equal(Plugin.Describe(), new MoebooruPlugin().Describe());

    [Fact]
    public void AssemblyExportsExactlyOneBooruPluginWithoutCoreOrUiReferences()
    {
        Type type = Assert.Single(typeof(MoebooruPlugin).Assembly.GetExportedTypes(), candidate => typeof(IPlugin).IsAssignableFrom(candidate));
        Assert.Equal(typeof(MoebooruPlugin), type);
        Assert.True(typeof(IBooruSourcePlugin).IsAssignableFrom(type));
        Assert.False(typeof(ISourcePlugin).IsAssignableFrom(type));
        Assert.Equal("MeowChan.OfficialSources.Moebooru", type.Namespace);
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
        Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(), reference => reference.Name == "libmeowchan" || reference.Name!.StartsWith("Avalonia", StringComparison.Ordinal));
        Assert.Contains(type.Assembly.GetReferencedAssemblies(), reference => reference.Name == "MeowChan.PluginSdk");
    }

    // ---- request shape -----------------------------------------------------------------------------

    [Theory]
    [InlineData("yandere", "yande.re", "", "")]
    [InlineData("yandere", "yande.re", "cat", "cat")]
    [InlineData("konachan", "konachan.com", "rating:s", "rating%3As")]
    [InlineData("konachan", "konachan.com", "cat_ears -dog", "cat_ears%20-dog")]
    [InlineData("yandere", "yande.re", "ねこ", "%E3%81%AD%E3%81%93")]
    [InlineData("yandere", "yande.re", "a&b#c", "a%26b%23c")]
    [InlineData("konachan", "konachan.com", "100% =x+y?", "100%25%20%3Dx%2By%3F")]
    public async Task SearchRequestIsOneExactGetWithTheQueryEncodedOnce(string sourceId, string host, string query, string encoded)
    {
        (BooruSearchResult result, RecordingHttp http) = await Search(sourceId, Json("[]"), query, page: 3, limit: 40);
        BooruSearchSnapshot snapshot = Assert.IsType<BooruSearchSnapshot>(result);
        Assert.Equal(query, snapshot.Page.Query);
        HostHttpRequest request = Assert.Single(http.Requests);
        string expected = $"https://{host}/post.json?tags={encoded}&page=3&limit=40{Envelope}";
        Assert.Equal(expected, request.Url.AbsoluteUri);
        Assert.Equal(expected, request.Url.OriginalString);
        Assert.Equal(sourceId, request.SourceId);
        Assert.Equal(HostHttpMethod.Get, request.Method);
        KeyValuePair<string, string> header = Assert.Single(request.Headers!);
        Assert.Equal("Accept", header.Key);
        Assert.Equal("application/json", header.Value);
        Assert.Null(request.Validators);
        Assert.Empty(SdkValidation.ValidateHttpRequest(request, SourceOf(sourceId)));
    }

    [Theory]
    [InlineData("yandere", "yande.re")]
    [InlineData("konachan", "konachan.com")]
    public async Task PostRequestIsOneExactIdSearchWithLimitOne(string sourceId, string host)
    {
        (BooruPostResult _, RecordingHttp http) = await Read(Json("{\"posts\":[]}"), new BooruPostId(sourceId, "12345"));
        HostHttpRequest request = Assert.Single(http.Requests);
        Assert.Equal($"https://{host}/post.json?tags=id%3A12345&page=1&limit=1{Envelope}", request.Url.AbsoluteUri);
        Assert.Equal(sourceId, request.SourceId);
        Assert.Equal(HostHttpMethod.Get, request.Method);
        KeyValuePair<string, string> header = Assert.Single(request.Headers!);
        Assert.Equal(("Accept", "application/json"), (header.Key, header.Value));
        Assert.Null(request.Validators);
        Assert.Empty(SdkValidation.ValidateHttpRequest(request, SourceOf(sourceId)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData("12 ")]
    [InlineData("abc")]
    [InlineData("../1")]
    [InlineData("１２")]
    [InlineData("1234567890123456789")]
    [InlineData("")]
    public async Task InvalidPostIdsFailBeforeAnyRequest(string postId)
    {
        RecordingHttp http = Returning(Json("{}"));
        BooruPostId id = new("konachan", postId);
        BooruPostFailure failure = Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(new BooruPostRequest(id), Context(http)));
        Assert.Equal("post-id", failure.Failure.Code);
        Assert.Equal(id, failure.Post);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task InvalidRequestsFailBeforeAnyRequest()
    {
        RecordingHttp http = Returning(Json("[]"));
        foreach (BooruSearchRequest request in new BooruSearchRequest[]
        {
            new("danbooru", "cat", 1, 20), new("yandere ", "cat", 1, 20), new("Yandere", "cat", 1, 20),
            new("yandere", "cat", 0, 20), new("yandere", "cat", 1001, 20),
            new("yandere", "cat", 1, 0), new("yandere", "cat", 1, 101), new("yandere", null!, 1, 20),
            new("yandere", "bad\nquery", 1, 20), new("yandere", new string('x', 1025), 1, 20)
        })
            Assert.Equal("invalid-request", Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, Context(http))).Failure.Code);
        Assert.Equal("invalid-request", Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(new BooruPostRequest(new BooruPostId("other", "7")), Context(http))).Failure.Code);
        Assert.Equal("invalid-request", Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(null!, Context(http))).Failure.Code);
        Assert.Equal("invalid-request", Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(null!, Context(http))).Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task EveryCallSendsExactlyOneRequestAndNeverRetries()
    {
        foreach (int status in new[] { 200, 404, 421, 424, 429, 500, 502, 503, 504, 301 })
        {
            RecordingHttp search = Returning(Json("[]", status));
            await Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "cat", 1, 20), Context(search));
            Assert.Single(search.Requests);
            RecordingHttp post = Returning(Json("{\"posts\":[]}", status));
            await Plugin.ReadPostAsync(new BooruPostRequest(Seven), Context(post));
            Assert.Single(post.Requests);
        }
    }

    // ---- fixtures: search -------------------------------------------------------------------------

    [Fact]
    public async Task SearchYandereFixtureMapsThreePostsWithTagTypesAndMediaClaims()
    {
        (BooruSearchResult result, _) = await Search("yandere", Json(Fixture("search-yandere.json")), "cat", page: 2, limit: 3);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal("yandere", page.SourceId);
        Assert.Equal("cat", page.Query);
        Assert.Equal(2, page.Page);
        Assert.False(page.IsEnd);
        // Newest first, like Moebooru's API order; a full page continues below its lowest id.
        Assert.Equal(new[] { "1003", "1002", "1001" }, page.Posts.Select(post => post.Id.PostId));
        Assert.Equal("1001", page.NextBeforePostId);
        Assert.All(page.Posts, post => Assert.Equal("yandere", post.Id.SourceId));

        BooruPost first = page.Posts[0];
        Assert.Equal(new Uri("https://yande.re/post/show/1003"), first.PostUrl);
        Assert.Equal(BooruFieldPresence.CreatedAt | BooruFieldPresence.Rating | BooruFieldPresence.Score | BooruFieldPresence.Tags
            | BooruFieldPresence.Media | BooruFieldPresence.SourceClaim | BooruFieldPresence.IsDeleted, first.Fields);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1709647629), first.CreatedAt);
        Assert.Equal(BooruRating.General, first.Rating);
        Assert.Equal("s", first.RawRating);
        Assert.Equal(12, first.Score);
        Assert.Null(first.FavoriteCount);
        Assert.Equal("https://example.invalid/art/1003", first.SourceClaim);
        Assert.False(first.IsDeleted);
        Assert.False(first.IsBanned);
        // Provider order, the duplicate "artist_one" kept once, categories from the tag type table.
        Assert.Equal(new BooruTag[]
        {
            new("artist_one", BooruTagCategory.Artist), new("series_x", BooruTagCategory.Copyright),
            new("char_a", BooruTagCategory.Character), new("1girl", BooruTagCategory.General),
            new("solo", BooruTagCategory.General), new("highres", BooruTagCategory.General)
        }, first.Tags);
        Assert.Equal(new BooruMediaVariant[]
        {
            new(BooruMediaRole.Original, new Uri("https://files.yande.re/image/00112233445566778899aabbccddeeff/yande.re%201003%20artist_one%20series_x.jpg"), ".jpg", 123456, 2000, 3000, "ABEiM0RVZneImaq7zN3u/w=="),
            new(BooruMediaRole.Sample, new Uri("https://files.yande.re/sample/00112233445566778899aabbccddeeff/yande.re%201003%20sample.jpg")),
            new(BooruMediaRole.Preview, new Uri("https://assets.yande.re/data/preview/00/11/00112233445566778899aabbccddeeff.jpg"))
        }, first.Media);

        BooruPost second = page.Posts[1];
        Assert.Equal("", second.SourceClaim);
        Assert.Equal(0, second.Score);
        Assert.Equal(BooruRating.Questionable, second.Rating);
        // "pending" is a status, not a deletion.
        Assert.True(second.Fields.HasFlag(BooruFieldPresence.IsDeleted));
        Assert.False(second.IsDeleted);
        // sample_url equals file_url: Moebooru's fallback is not a sample.
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Preview }, second.Media!.Select(variant => variant.Role));
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://files.yande.re/image/ffeeddccbbaa99887766554433221100/yande.re%201002.png"), ".png", 4096, 640, 480, "/+7dzLuqmYh3ZlVEMyIRAA=="), second.Media![0]);
        Assert.Equal(new BooruTag[]
        {
            new("artist_two", BooruTagCategory.Artist), new("original", BooruTagCategory.Copyright), new("scenery", BooruTagCategory.General)
        }, second.Tags);

        BooruPost third = page.Posts[2];
        Assert.Equal(BooruRating.Explicit, third.Rating);
        Assert.Equal(-4, third.Score);
        // faults map to Meta; a type this plugin does not know and a tag missing from the table claim nothing.
        Assert.Equal(new BooruTag[]
        {
            new("tag_one", BooruTagCategory.Meta), new("tag_two", BooruTagCategory.Unknown), new("unlisted_tag", BooruTagCategory.Unknown)
        }, third.Tags);
        Assert.False(third.Fields.HasFlag(BooruFieldPresence.SourceClaim) || third.Fields.HasFlag(BooruFieldPresence.IsDeleted));
        Assert.Null(third.SourceClaim);
        Assert.Equal(new BooruMediaVariant(BooruMediaRole.Original, new Uri("https://files.yande.re/image/0123456789abcdef0123456789abcdef/yande.re%201001.gif"), ".gif", 2048, 320, 240, "ASNFZ4mrze8BI0VniavN7w=="), third.Media![0]);
        Assert.Equal(BooruMediaRole.Preview, third.Media[1].Role);
    }

    [Fact]
    public async Task SearchKonachanVersionOneArrayMapsWithUnknownCategoriesAndDropsAliasUrls()
    {
        (BooruSearchResult result, _) = await Search("konachan", Json(Fixture("search-konachan-v1.json")), "sky", page: 1, limit: 2);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal(new[] { "2002", "2001" }, page.Posts.Select(post => post.Id.PostId));
        Assert.Equal("2001", page.NextBeforePostId);
        Assert.All(page.Posts, post => Assert.Equal("konachan", post.Id.SourceId));
        BooruPost first = page.Posts[0];
        Assert.Equal(new Uri("https://konachan.com/post/show/2002"), first.PostUrl);
        Assert.Equal(new BooruTag[] { new("sky", BooruTagCategory.Unknown), new("cloud", BooruTagCategory.Unknown) }, first.Tags);
        Assert.Equal(new BooruMediaVariant[]
        {
            new(BooruMediaRole.Original, new Uri("https://konachan.com/image/aabbccddeeff00112233445566778899/Konachan.com%20-%202002%20sky.jpg"), ".jpg", 777777, 1920, 1080, "qrvM3e7/ABEiM0RVZneImQ=="),
            new(BooruMediaRole.Sample, new Uri("https://konachan.com/sample/aabbccddeeff00112233445566778899/Konachan.com%20-%202002%20sample.jpg")),
            new(BooruMediaRole.Preview, new Uri("https://konachan.com/data/preview/aa/bb/aabbccddeeff00112233445566778899.jpg"))
        }, first.Media);
        // Both absolute and protocol-relative addresses on a sibling host are dropped.
        BooruPost second = page.Posts[1];
        Assert.Null(second.Media![0].Url);
        Assert.Null(second.Media[1].Url);
        Assert.Equal(2, second.Media.Count);
    }

    [Fact]
    public async Task SourcesNeverAcceptEachOthersMediaHosts()
    {
        // yande.re posts answered for konachan (and the reverse) keep their records but no address.
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>((await Search("konachan", Json(Fixture("search-yandere.json")), "x", 1, 3)).Result).Page;
        Assert.All(page.Posts.SelectMany(post => post.Media!), variant => Assert.Null(variant.Url));
        BooruSearchPage other = Assert.IsType<BooruSearchSnapshot>((await Search("yandere", Json(Fixture("search-konachan-v1.json")), "x", 1, 2)).Result).Page;
        Assert.All(other.Posts.SelectMany(post => post.Media!), variant => Assert.Null(variant.Url));
        // The preview host is no original host.
        BooruPost post = Assert.IsType<BooruPostSnapshot>((await Read(Json("{\"posts\":[{\"id\":7,\"file_url\":\"https://assets.yande.re/data/preview/x.jpg\",\"preview_url\":\"https://assets.yande.re/data/preview/x.jpg\"}]}"), Seven)).Result).Post;
        Assert.Null(post.Media!.Single(variant => variant.Role == BooruMediaRole.Original).Url);
        Assert.NotNull(post.Media!.Single(variant => variant.Role == BooruMediaRole.Preview).Url);
    }

    [Fact]
    public async Task SearchEmptyFixtureAndEmptyArrayAreEndSnapshotsNotFailures()
    {
        foreach (string body in new[] { Fixture("search-empty.json"), "[]" })
        {
            (BooruSearchResult result, _) = await Search("yandere", Json(body), "nothing", page: 5, limit: 20);
            BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
            Assert.Empty(page.Posts);
            Assert.True(page.IsEnd);
            Assert.Null(page.NextBeforePostId);
            Assert.Equal(5, page.Page);
        }
    }

    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(4, 3, true)]
    [InlineData(100, 3, true)]
    [InlineData(2, 2, false)]
    [InlineData(3, 2, true)]
    [InlineData(1, 0, true)]
    public async Task IsEndIsTrueOnlyWhenFewerPostsThanTheLimitCame(int limit, int count, bool isEnd)
    {
        string body = "[" + string.Join(',', Enumerable.Range(1, count).Reverse().Select(id => $"{{\"id\":{id}}}")) + "]";
        (BooruSearchResult result, _) = await Search("yandere", Json(body), "q", 1, limit);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal(count, page.Posts.Count);
        Assert.Equal(isEnd, page.IsEnd);
        Assert.Equal(isEnd ? null : "1", page.NextBeforePostId);
    }

    // ---- cursor paging and order ------------------------------------------------------------------

    [Theory]
    [InlineData("yandere", "yande.re", "cat rating:s", "cat%20rating%3As%20id%3A%3C1000")]
    [InlineData("konachan", "konachan.com", "cat", "cat%20id%3A%3C1000")]
    [InlineData("konachan", "konachan.com", "", "id%3A%3C1000")]
    [InlineData("yandere", "yande.re", "  cat  ", "cat%20id%3A%3C1000")]
    public async Task CursorRequestsAppendAnIdBelowTermOnPageOneAndContinueBelowTheLowestId(string sourceId, string host, string query, string encoded)
    {
        (BooruSearchResult result, RecordingHttp http) = await Search(sourceId, Json(Fixture("search-cursor.json")), query, 1, 2, "1000");
        Assert.Equal($"https://{host}/post.json?tags={encoded}&page=1&limit=2{Envelope}", Assert.Single(http.Requests).Url.AbsoluteUri);
        BooruSearchPage page = Assert.IsType<BooruSearchSnapshot>(result).Page;
        Assert.Equal(new[] { "999", "998" }, page.Posts.Select(post => post.Id.PostId));
        // The page echoes the request, not the appended term.
        Assert.Equal(query, page.Query);
        Assert.Equal(1, page.Page);
        Assert.False(page.IsEnd);
        Assert.Equal("998", page.NextBeforePostId);
    }

    [Fact]
    public async Task TheLastPageOfACursorHasNoCursor()
    {
        (BooruSearchResult last, _) = await Search("yandere", Json(Fixture("search-cursor.json")), "cat", 1, 3, "1000");
        BooruSearchPage end = Assert.IsType<BooruSearchSnapshot>(last).Page;
        Assert.True(end.IsEnd);
        Assert.Null(end.NextBeforePostId);
        (BooruSearchResult empty, _) = await Search("yandere", Json(Fixture("search-empty.json")), "cat", 1, 20, "5");
        Assert.True(Assert.IsType<BooruSearchSnapshot>(empty).Page.IsEnd);
    }

    [Fact]
    public async Task NumberedPagingStillSendsThePageNumberAndNoIdTerm()
    {
        (BooruSearchResult result, RecordingHttp http) = await Search("yandere", Json(Fixture("search-yandere.json")), "cat", 7, 3);
        Assert.Equal($"https://yande.re/post.json?tags=cat&page=7&limit=3{Envelope}", Assert.Single(http.Requests).Url.AbsoluteUri);
        Assert.Equal(7, Assert.IsType<BooruSearchSnapshot>(result).Page.Page);
    }

    [Theory]
    [InlineData("b1000")]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("-1")]
    [InlineData("1a")]
    [InlineData(" 1")]
    [InlineData("")]
    [InlineData("１")]
    public async Task MalformedCursorsAreInvalidRequestsBeforeAnyRequestWithoutEchoingThem(string cursor)
    {
        RecordingHttp http = Returning(Json("[]"));
        BooruSearchRequest request = new("yandere", "cat", 1, 20, cursor);
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, Context(http)));
        Assert.Equal("invalid-request", failure.Failure.Code);
        if (cursor.Length > 2) Assert.DoesNotContain(cursor, JsonSerializer.Serialize(failure));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request with { BeforePostId = "5" }, failure, Yandere));
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData("1234567890123456789")]
    [InlineData("99999999999999999999")]
    public async Task CursorsBeyondTheMoebooruIdRangeFailBeforeAnyRequestWithoutEchoingThem(string cursor)
    {
        RecordingHttp http = Returning(Json("[]"));
        BooruSearchRequest request = new("konachan", "cat", 1, 20, cursor);
        Assert.NotEmpty(SdkValidation.ValidateBooruSearchRequest(request, Konachan));
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, Context(http)));
        Assert.Equal("invalid-request", failure.Failure.Code);
        Assert.DoesNotContain(cursor, JsonSerializer.Serialize(failure));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request with { BeforePostId = "5" }, failure, Konachan));
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task CursorCombinedWithAPageNumberIsAnInvalidRequest()
    {
        RecordingHttp http = Returning(Json("[]"));
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "cat", 2, 20, "1000"), Context(http)));
        Assert.Equal("invalid-request", failure.Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task EighteenDigitCursorsAreSentAsIdBelowTerms()
    {
        (_, RecordingHttp http) = await Search("yandere", Json("[]"), "cat", 1, 20, "999999999999999999");
        Assert.Equal($"https://yande.re/post.json?tags=cat%20id%3A%3C999999999999999999&page=1&limit=20{Envelope}", Assert.Single(http.Requests).Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("order:score", false)]
    [InlineData("cat order:id", false)]
    [InlineData("-order:random", false)]
    [InlineData("~Order:Score", false)]
    [InlineData("limit:1000", false)]
    [InlineData("cat LIMIT:5", false)]
    [InlineData("order:id_desc", false)]
    [InlineData("id:>5", true)]
    [InlineData("cat -id:5", true)]
    [InlineData("ID:<9", true)]
    public async Task TermsThatBreakOrderLimitOrCursorAreRefusedBeforeAnyRequestWithoutEchoingThem(string query, bool onlyWithCursor)
    {
        foreach (string? cursor in onlyWithCursor ? new[] { "1000" } : new string?[] { null, "1000" })
        {
            RecordingHttp http = Returning(Json("[]"));
            BooruSearchRequest request = new("yandere", query, 1, 20, cursor);
            BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, Context(http)));
            Assert.Equal("unsupported-query", failure.Failure.Code);
            Assert.DoesNotContain(query, JsonSerializer.Serialize(failure));
            Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, failure, Yandere));
            Assert.Empty(http.Requests);
        }
    }

    [Theory]
    [InlineData("id:>5")]
    [InlineData("cat -id:5")]
    [InlineData("orderly limiter")]
    [InlineData("idol grid:3 rating:e")]
    public async Task OtherTermsAndIdRangesWithoutACursorAreSent(string query)
    {
        (BooruSearchResult result, RecordingHttp http) = await Search("yandere", Json("[]"), query, 1, 20);
        Assert.IsType<BooruSearchSnapshot>(result);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task PagesOutOfDescendingIdOrderAreFailuresInsteadOfBrokenOrderClaims()
    {
        Assert.Equal("unexpected-order", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("search-unordered.json")))).Result).Failure.Code);
        // An answer to "below 999" that contains 999 or more is not below the cursor.
        Assert.Equal("unexpected-order", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("search-cursor.json")), "cat", 1, 2, "999")).Result).Failure.Code);
        Assert.Equal("unexpected-order", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json("[{\"id\":5},{\"id\":4}]"), "cat", 1, 2, "4")).Result).Failure.Code);
        Assert.IsType<BooruSearchSnapshot>((await Search("yandere", Json("[{\"id\":5},{\"id\":4}]"), "cat", 1, 2, "6")).Result);
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>(
            (await Search("yandere", Json("[{\"id\":9223372036854775807}]"), "cat", 1, 2)).Result).Failure.Code);
    }

    // ---- fixtures: single post --------------------------------------------------------------------

    [Fact]
    public async Task PostNormalFixtureMapsAllClaims()
    {
        BooruPost post = await PostFixture("post-normal.json", "yandere", "3001");
        Assert.Equal(new Uri("https://yande.re/post/show/3001"), post.PostUrl);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1735787045), post.CreatedAt);
        Assert.Equal(BooruRating.Explicit, post.Rating);
        Assert.Equal(25, post.Score);
        Assert.False(post.IsDeleted);
        Assert.Equal(new[] { "artist_three", "series_y", "landscape", "sky" }, post.Tags!.Select(tag => tag.Name));
        Assert.Equal(new[] { BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.General, BooruTagCategory.General }, post.Tags!.Select(tag => tag.Category));
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Sample, BooruMediaRole.Preview }, post.Media!.Select(variant => variant.Role));
        Assert.Equal(654321, post.Media![0].ExpectedSize);
        Assert.Equal("ASNFZ4mrze8BI0VniavN7w==", post.Media[0].ExpectedMd5);
        Assert.Null(post.Media[1].ExpectedMd5);
        Assert.Null(post.Media[1].ExpectedSize);
        Assert.Null(post.Media[2].ExpectedMd5);
    }

    [Fact]
    public async Task PostDeletedFixtureHasNoFileAddressButKeepsSizeHashAndPreview()
    {
        BooruPost post = await PostFixture("post-deleted.json", "yandere", "4001");
        Assert.True(post.IsDeleted);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.IsDeleted));
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.IsBanned));
        Assert.False(post.IsBanned);
        BooruMediaVariant original = post.Media!.Single(variant => variant.Role == BooruMediaRole.Original);
        Assert.Null(original.Url);
        Assert.Equal(9999, original.ExpectedSize);
        Assert.Equal("/+7dzLuqmYh3ZlVEMyIRAA==", original.ExpectedMd5);
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Preview }, post.Media!.Select(variant => variant.Role));
        Assert.NotNull(post.Media![1].Url);
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("deleted", true)]
    public async Task AnOriginalAddressCanBeReportedEvenForADeletedPost(string status, bool deleted)
    {
        const string url = "https://files.yande.re/image/7.png";
        BooruPost post = await PostFrom($"\"status\":\"{status}\",\"file_url\":\"{url}\"");
        Assert.Equal(deleted, post.IsDeleted);
        Assert.Equal(new Uri(url), Assert.Single(post.Media!, variant => variant.Role == BooruMediaRole.Original).Url);
        Assert.Contains("Posts have no favorite count or ban flag here. Deleted posts can still list a file address, but MeowChan does not download their originals.",
            Plugin.Describe().Information.Single(entry => entry.Key == "limits").Items!);
    }

    [Fact]
    public async Task PostNullFieldsFixtureSeparatesNullEmptyAndAbsent()
    {
        BooruPost post = await PostFixture("post-null-fields.json", "konachan", "5001");
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Rating));
        Assert.Equal(BooruRating.Unknown, post.Rating);
        Assert.Null(post.RawRating);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Score));
        Assert.Null(post.Score);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.CreatedAt));
        Assert.Null(post.CreatedAt);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.SourceClaim));
        Assert.Null(post.SourceClaim);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Empty(post.Tags!);
        // A null status is no observation; neither is the (never reported) favorite count.
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.IsDeleted) || post.Fields.HasFlag(BooruFieldPresence.FavoriteCount) || post.Fields.HasFlag(BooruFieldPresence.IsBanned));
        // Media keys are present but nothing is known: flag set, no variant.
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Media));
        Assert.Empty(post.Media!);
    }

    [Fact]
    public async Task PostUnknownFieldsFixtureIgnoresEverythingItDoesNotRead()
    {
        BooruPost post = await PostFixture("post-unknown-fields.json", "yandere", "6001");
        Assert.Equal(BooruRating.General, post.Rating);
        Assert.Equal(BooruFieldPresence.Rating | BooruFieldPresence.Media, post.Fields);
        BooruMediaVariant original = Assert.Single(post.Media!);
        Assert.Equal(new Uri("https://files.yande.re/image/aabbccddeeff00112233445566778899/example6001.gif"), original.Url);
        Assert.Equal(".gif", original.Extension);
    }

    [Fact]
    public async Task PostNonCdnUrlFixtureOmitsEveryForeignAddress()
    {
        BooruPost post = await PostFixture("post-non-cdn-url.json", "yandere", "7001");
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Sample, BooruMediaRole.Preview }, post.Media!.Select(variant => variant.Role));
        Assert.All(post.Media!, variant => Assert.Null(variant.Url));
        Assert.Equal(".jpg", post.Media![0].Extension);
        Assert.Equal(1000, post.Media[0].ExpectedSize);
    }

    [Fact]
    public async Task PostNotFoundIsAnEmptyIdSearchOnly()
    {
        BooruPostNotFound missing = Assert.IsType<BooruPostNotFound>((await Read(Json(Fixture("search-empty.json")), Seven)).Result);
        Assert.Equal(Seven, missing.Post);
        Assert.Null(missing.HttpStatusCode);
        Assert.IsType<BooruPostNotFound>((await Read(Json("[]"), Seven)).Result);
        // An HTTP 404 or 410 of the search endpoint proves nothing about a post.
        Assert.IsNotType<BooruPostNotFound>((await Read(Json("{}", 404), Seven)).Result);
        Assert.IsNotType<BooruPostNotFound>((await Read(Json("{}", 410), Seven)).Result);
        Assert.IsNotType<BooruPostNotFound>((await Read(Json("{}", 500), Seven)).Result);
    }

    [Fact]
    public async Task AnotherPostOrSeveralPostsForAnIdSearchAreFailures()
    {
        Assert.Equal("wrong-post", Assert.IsType<BooruPostFailure>((await Read(Json("[{\"id\":8}]"), Seven)).Result).Failure.Code);
        // The same id on the other source is another post.
        Assert.Equal("wrong-post", Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("post-normal.json")), new BooruPostId("yandere", "3002"))).Result).Failure.Code);
        Assert.Equal("too-many-posts", Assert.IsType<BooruPostFailure>((await Read(Json("[{\"id\":7},{\"id\":6}]"), Seven)).Result).Failure.Code);
    }

    // ---- field mapping -----------------------------------------------------------------------------

    [Theory]
    [InlineData("\"s\"", BooruRating.General, "s")]
    [InlineData("\"q\"", BooruRating.Questionable, "q")]
    [InlineData("\"e\"", BooruRating.Explicit, "e")]
    [InlineData("\"g\"", BooruRating.Unknown, "g")]
    [InlineData("\"safe\"", BooruRating.Unknown, "safe")]
    [InlineData("\"S\"", BooruRating.Unknown, "S")]
    [InlineData("\"\"", BooruRating.Unknown, "")]
    [InlineData("null", BooruRating.Unknown, null)]
    public async Task RatingMapsProviderLettersAndKeepsUnknownText(string json, BooruRating expected, string? raw)
    {
        BooruPost post = await PostFrom("\"rating\":" + json);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Rating));
        Assert.Equal(expected, post.Rating);
        Assert.Equal(raw, post.RawRating);
    }

    [Fact]
    public async Task AbsentRatingLeavesTheFlagUnsetAndBadRatingsAreMalformed()
    {
        BooruPost post = await PostFrom("");
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.Rating));
        Assert.Equal(BooruRating.Unknown, post.Rating);
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"rating\":5}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"rating\":\"" + new string('x', 17) + "\"}]}"));
    }

    [Theory]
    [InlineData("{\"posts\":[{\"id\":0}]}")]
    [InlineData("{\"posts\":[{\"id\":-5}]}")]
    [InlineData("{\"posts\":[{\"id\":\"7\"}]}")]
    [InlineData("{\"posts\":[{\"id\":7.5}]}")]
    [InlineData("{\"posts\":[{\"id\":99999999999999999999}]}")]
    [InlineData("{\"posts\":[{\"id\":null}]}")]
    [InlineData("{\"posts\":[{}]}")]
    [InlineData("{\"posts\":[7]}")]
    [InlineData("{\"posts\":{\"id\":7}}")]
    [InlineData("{\"posts\":null}")]
    [InlineData("7")]
    [InlineData("\"posts\"")]
    [InlineData("null")]
    public async Task IdAndShapeMustBeValidOtherwiseTheResponseIsMalformed(string body)
        => Assert.Equal("malformed", await MalformedCode(body));

    [Fact]
    public async Task ADuplicatePostIdInOnePageMakesTheSearchMalformed()
        => Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json("{\"posts\":[{\"id\":7},{\"id\":7}]}"), "q", 1, 5)).Result).Failure.Code);

    [Theory]
    [InlineData("1709647629", 2024, 3, 5, 14, 7, 9)]
    [InlineData("0", 1970, 1, 1, 0, 0, 0)]
    [InlineData("253402300799", 9999, 12, 31, 23, 59, 59)]
    public async Task CreatedAtIsUnixSeconds(string json, int year, int month, int day, int hour, int minute, int second)
    {
        BooruPost post = await PostFrom("\"created_at\":" + json);
        Assert.Equal(new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero), post.CreatedAt);
        Assert.Equal(TimeSpan.Zero, post.CreatedAt!.Value.Offset);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("253402300800")]
    [InlineData("1.5")]
    [InlineData("\"2024-03-05T14:07:09Z\"")]
    [InlineData("{\"s\":1,\"json_class\":\"Time\"}")]
    [InlineData("99999999999999999999")]
    public async Task UnusableCreatedAtIsMalformed(string json)
        => Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"created_at\":" + json + "}]}"));

    [Fact]
    public async Task ScoreIsAnIntegerWithItsFlagAndNoFavoritesAreEverReported()
    {
        BooruPost post = await PostFrom("\"score\":-17,\"fav_count\":9");
        Assert.Equal(-17, post.Score);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.Score));
        Assert.Null(post.FavoriteCount);
        Assert.False(post.Fields.HasFlag(BooruFieldPresence.FavoriteCount));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"score\":\"3\"}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"score\":2.5}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"score\":3000000000}]}"));
    }

    [Theory]
    [InlineData("\"active\"", false, true)]
    [InlineData("\"deleted\"", true, true)]
    [InlineData("\"flagged\"", false, true)]
    [InlineData("\"pending\"", false, true)]
    [InlineData("\"somethingnew\"", false, true)]
    [InlineData("null", false, false)]
    public async Task OnlyStatusDeletedIsADeletionAndNullStatusIsNoObservation(string json, bool deleted, bool flagged)
    {
        BooruPost post = await PostFrom("\"status\":" + json);
        Assert.Equal(deleted, post.IsDeleted);
        Assert.Equal(flagged, post.Fields.HasFlag(BooruFieldPresence.IsDeleted));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"status\":true}]}"));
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

    [Fact]
    public async Task TagsKeepProviderOrderAndTheFirstOccurrenceOfADuplicate()
    {
        BooruPost post = await PostFrom("\"tags\":\"b a  c a b\"");
        Assert.Equal(new[] { "b", "a", "c" }, post.Tags!.Select(tag => tag.Name));
        Assert.All(post.Tags!, tag => Assert.Equal(BooruTagCategory.Unknown, tag.Category));
    }

    [Theory]
    [InlineData("general", BooruTagCategory.General)]
    [InlineData("artist", BooruTagCategory.Artist)]
    [InlineData("circle", BooruTagCategory.Artist)]
    [InlineData("copyright", BooruTagCategory.Copyright)]
    [InlineData("character", BooruTagCategory.Character)]
    [InlineData("faults", BooruTagCategory.Meta)]
    [InlineData("style", BooruTagCategory.Unknown)]
    [InlineData("ambiguous", BooruTagCategory.Unknown)]
    [InlineData("Artist", BooruTagCategory.Unknown)]
    [InlineData("", BooruTagCategory.Unknown)]
    public async Task TagTypeNamesMapToCategories(string type, BooruTagCategory expected)
    {
        string body = "{\"posts\":[{\"id\":7,\"tags\":\"x\"}],\"tags\":{\"x\":" + JsonSerializer.Serialize(type) + "}}";
        BooruPost post = Assert.IsType<BooruPostSnapshot>((await Read(Json(body), Seven)).Result).Post;
        Assert.Equal(new BooruTag("x", expected), Assert.Single(post.Tags!));
    }

    [Fact]
    public async Task TagTableMustBeAnObjectOfStrings()
    {
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"x\"}],\"tags\":[\"x\"]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"x\"}],\"tags\":{\"x\":3}}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"x\"}],\"tags\":\"x\"}"));
        // A null table is no table.
        BooruPost post = Assert.IsType<BooruPostSnapshot>((await Read(Json("{\"posts\":[{\"id\":7,\"tags\":\"x\"}],\"tags\":null}"), Seven)).Result).Post;
        Assert.Equal(BooruTagCategory.Unknown, post.Tags![0].Category);
    }

    [Fact]
    public async Task OnlyAStringEstablishesTagPresence()
    {
        Assert.False((await PostFrom("")).Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null((await PostFrom("")).Tags);
        BooruPost empty = await PostFrom("\"tags\":\"\"");
        Assert.True(empty.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Empty(empty.Tags!);
        BooruPost nulled = await PostFrom("\"tags\":null");
        Assert.False(nulled.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(nulled.Tags);
        BooruPost array = await PostFrom("\"tags\":[\"a\"]");
        Assert.False(array.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(array.Tags);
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
    [InlineData("[{\"id\":41,\"id\":42}]")]
    [InlineData("[{\"id\":\"0042\"}]")]
    public async Task ExactReadRejectsAmbiguousOrNoncanonicalResponseId(string body)
    {
        BooruPostFailure failure = Assert.IsType<BooruPostFailure>((await Read(Json(body), new("konachan", "42"))).Result);
        Assert.Equal("malformed", failure.Failure.Code);
    }

    [Fact]
    public async Task TagsAreBoundedToTheSdkLimitsInsteadOfTruncated()
    {
        string many = string.Join(' ', Enumerable.Range(0, 4096).Select(index => "t" + index));
        Assert.Equal(4096, (await PostFrom("\"tags\":\"" + many + "\"")).Tags!.Count);
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"" + many + " extra\"}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"" + new string('x', 257) + "\"}]}"));
        Assert.Equal(256, Assert.Single((await PostFrom("\"tags\":\"" + new string('x', 256) + "\"")).Tags!).Name.Length);
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"tags\":\"a\\tb\\u0001c\"}]}"));
    }

    [Fact]
    public async Task SourceClaimIsInertTextWithItsOwnFlag()
    {
        BooruPost post = await PostFrom("\"source\":\"https://example.invalid/x\"");
        Assert.Equal("https://example.invalid/x", post.SourceClaim);
        Assert.True(post.Fields.HasFlag(BooruFieldPresence.SourceClaim));
        Assert.False((await PostFrom("")).Fields.HasFlag(BooruFieldPresence.SourceClaim));
        Assert.Equal(4096, (await PostFrom("\"source\":\"" + new string('x', 4096) + "\"")).SourceClaim!.Length);
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"source\":\"" + new string('x', 4097) + "\"}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"source\":5}]}"));
    }

    [Theory]
    [InlineData("jpg", ".jpg")]
    [InlineData("PNG", ".PNG")]
    [InlineData("jpg.exe", null)]
    [InlineData("a/b", null)]
    [InlineData("", null)]
    [InlineData("null", null)]
    public async Task ExtensionGetsALeadingDotOrIsOmitted(string ext, string? expected)
    {
        BooruPost post = await PostFrom(ext == "null" ? "\"file_ext\":null,\"file_size\":3" : "\"file_ext\":" + JsonSerializer.Serialize(ext) + ",\"file_size\":3");
        Assert.Equal(expected, post.Media!.Single().Extension);
    }

    [Fact]
    public async Task OriginalCarriesSizeDimensionsAndBase64Md5AndZeroMeansUnknown()
    {
        BooruPost post = await PostFrom("\"file_size\":123,\"width\":40,\"height\":30,\"md5\":\"00112233445566778899AABBCCDDEEFF\"");
        BooruMediaVariant original = Assert.Single(post.Media!);
        Assert.Equal((123L, 40, 30, "ABEiM0RVZneImaq7zN3u/w=="), (original.ExpectedSize, original.Width, original.Height, original.ExpectedMd5));
        // A zero size or dimension is how an unobserved file reads: no claim, so the integrity check is not misled.
        BooruMediaVariant zero = Assert.Single((await PostFrom("\"file_size\":0,\"width\":0,\"height\":0,\"file_ext\":\"png\"")).Media!);
        Assert.Equal((null, null, null), (zero.ExpectedSize, zero.Width, zero.Height));
        Assert.Equal(".png", zero.Extension);
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"file_size\":-1}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"width\":-3}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"height\":\"3\"}]}"));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"file_size\":1.5}]}"));
    }

    [Fact]
    public async Task LargeFileSizesFitTheSixtyFourBitClaim()
        => Assert.Equal(5_000_000_000L, Assert.Single((await PostFrom("\"file_size\":5000000000")).Media!).ExpectedSize);

    [Theory]
    [InlineData("\"md5\":\"abc\"")]
    [InlineData("\"md5\":\"zz112233445566778899aabbccddeeff\"")]
    [InlineData("\"md5\":\"00112233445566778899aabbccddeeff00\"")]
    [InlineData("\"md5\":5")]
    public async Task InvalidMd5MakesTheWholeResponseMalformed(string field)
        => Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7," + field + "}]}"));

    [Fact]
    public async Task MediaFlagFollowsMediaFieldPresenceAndNothingKnownMeansNoOriginal()
    {
        BooruPost none = await PostFrom("\"rating\":\"s\"");
        Assert.False(none.Fields.HasFlag(BooruFieldPresence.Media));
        Assert.Null(none.Media);
        BooruPost previewOnly = await PostFrom("\"preview_url\":\"https://assets.yande.re/data/preview/aa/bb/x.jpg\"");
        Assert.True(previewOnly.Fields.HasFlag(BooruFieldPresence.Media));
        Assert.Equal(BooruMediaRole.Preview, Assert.Single(previewOnly.Media!).Role);
    }

    [Theory]
    [InlineData("https://files.yande.re/image/a.jpg", true)]
    [InlineData("https://FILES.Yande.Re/image/a.jpg", true)]
    [InlineData("//files.yande.re/image/a.jpg", true)]
    [InlineData("http://files.yande.re/image/a.jpg", false)]
    [InlineData("https://files.yande.re:8443/image/a.jpg", false)]
    [InlineData("https://user@files.yande.re/image/a.jpg", false)]
    [InlineData("https://files.yande.re/image/a.jpg#frag", false)]
    [InlineData("https://files.yande.re.example.invalid/a.jpg", false)]
    [InlineData("https://yande.re/image/a.jpg", false)]
    [InlineData("https://assets.yande.re/image/a.jpg", false)]
    [InlineData("ftp://files.yande.re/a.jpg", false)]
    [InlineData("/image/a.jpg", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public async Task OnlyHttpsDeclaredHostAddressesAreKeptForTheOriginal(string url, bool kept)
    {
        BooruPost post = await PostFrom("\"file_ext\":\"jpg\",\"file_url\":" + JsonSerializer.Serialize(url));
        Assert.Equal(kept, Assert.Single(post.Media!).Url is not null);
    }

    [Fact]
    public async Task OverlongAddressesAreDropped()
    {
        string url = "https://files.yande.re/image/" + new string('a', 2100) + ".jpg";
        Assert.Null(Assert.Single((await PostFrom("\"file_ext\":\"jpg\",\"file_url\":\"" + url + "\"")).Media!).Url);
    }

    [Fact]
    public async Task SampleExistsOnlyWhenItDiffersFromTheOriginal()
    {
        BooruPost same = await PostFrom("\"file_url\":\"https://files.yande.re/image/a.jpg\",\"sample_url\":\"https://files.yande.re/image/a.jpg\"");
        Assert.Equal(new[] { BooruMediaRole.Original }, same.Media!.Select(variant => variant.Role));
        BooruPost different = await PostFrom("\"file_url\":\"https://files.yande.re/image/a.jpg\",\"sample_url\":\"https://files.yande.re/sample/a.jpg\"");
        Assert.Equal(new[] { BooruMediaRole.Original, BooruMediaRole.Sample }, different.Media!.Select(variant => variant.Role));
        BooruPost nullSample = await PostFrom("\"file_url\":\"https://files.yande.re/image/a.jpg\",\"sample_url\":null,\"preview_url\":\"\"");
        Assert.Equal(new[] { BooruMediaRole.Original }, nullSample.Media!.Select(variant => variant.Role));
    }

    [Fact]
    public async Task PostUrlIsAlwaysTheCanonicalPostPageOfTheSourceHost()
    {
        Assert.Equal(new Uri("https://yande.re/post/show/7"), (await PostFrom("")).PostUrl);
        BooruPost konachan = Assert.IsType<BooruPostSnapshot>((await Read(Json("[{\"id\":7,\"file_url\":\"https://evil.invalid/x\"}]"), new BooruPostId("konachan", "7"))).Result).Post;
        Assert.Equal(new Uri("https://konachan.com/post/show/7"), konachan.PostUrl);
    }

    [Fact]
    public async Task UnknownFieldsAreIgnoredAndDepthIsBounded()
    {
        BooruPost post = await PostFrom("\"extra\":{\"a\":[1,2,{\"b\":null}]},\"extra2\":[\"x\"],\"extra3\":1.5");
        Assert.Equal(BooruFieldPresence.None, post.Fields);
        string deep = string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40));
        Assert.Equal("malformed", await MalformedCode("{\"posts\":[{\"id\":7,\"deep\":" + deep + "}]}"));
    }

    [Fact]
    public async Task OneBadPostMakesASearchMalformedInsteadOfLosingIt()
    {
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("post-missing-id.json")), "q", 1, 5)).Result);
        Assert.Equal("malformed", failure.Failure.Code);
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("post-bad-md5.json")), "q", 1, 5)).Result).Failure.Code);
    }

    [Fact]
    public async Task PostBadMd5FixtureMakesTheWholeResponseMalformed()
        => Assert.Equal("malformed", Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("post-bad-md5.json")), new BooruPostId("yandere", "8001"))).Result).Failure.Code);

    // ---- transport ---------------------------------------------------------------------------------

    [Fact]
    public async Task HtmlChallengeFixtureIsNotJson()
    {
        HostHttpResponse html = Json(Fixture("html-challenge.html"), contentType: "text/html; charset=utf-8");
        Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>((await Search("yandere", html)).Result).Failure.Code);
        Assert.Equal("not-json", Assert.IsType<BooruPostFailure>((await Read(html, Seven)).Result).Failure.Code);
        // Even an HTML body mislabelled as JSON is only malformed, never a snapshot.
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("html-challenge.html")))).Result).Failure.Code);
    }

    [Fact]
    public async Task MalformedJsonAndWrongShapeFixturesAreMalformed()
    {
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("malformed-json.json")))).Result).Failure.Code);
        Assert.Equal("malformed", Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("malformed-json.json")), Seven)).Result).Failure.Code);
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("wrong-shape.json")))).Result).Failure.Code);
        Assert.Equal("malformed", Assert.IsType<BooruPostFailure>((await Read(Json(Fixture("wrong-shape.json")), Seven)).Result).Failure.Code);
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(""))).Result).Failure.Code);
    }

    [Theory]
    [InlineData("konachan")]
    [InlineData("yandere")]
    public async Task EachInstanceRejectsInvalidPagesAndReadsPostsWithMissingMedia(string source)
    {
        HostHttpResponse duplicate = Json(Fixture("duplicate-ids.json"));
        HostHttpResponse error = Json(Fixture("error-envelope.json"));
        HostHttpResponse html = Json(Fixture("html-challenge.html"), contentType: "text/html");
        BooruPostId id = new(source, "7");
        Assert.Equal("malformed", Assert.IsType<BooruSearchFailure>((await Search(source, duplicate)).Result).Failure.Code);
        Assert.Equal("provider-error", Assert.IsType<BooruSearchFailure>((await Search(source, error)).Result).Failure.Code);
        Assert.Equal("provider-error", Assert.IsType<BooruPostFailure>((await Read(error, id)).Result).Failure.Code);
        Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>((await Search(source, html)).Result).Failure.Code);
        Assert.Equal("not-json", Assert.IsType<BooruPostFailure>((await Read(html, id)).Result).Failure.Code);
        BooruPostSnapshot missing = Assert.IsType<BooruPostSnapshot>((await Read(Json("[{\"id\":7,\"rating\":\"s\"}]"), id)).Result);
        Assert.Equal(id, missing.Post.Id);
        Assert.Null(missing.Post.Media);
    }

    [Theory]
    [InlineData("konachan", 401)]
    [InlineData("konachan", 403)]
    [InlineData("konachan", 421)]
    [InlineData("konachan", 429)]
    [InlineData("yandere", 401)]
    [InlineData("yandere", 403)]
    [InlineData("yandere", 421)]
    [InlineData("yandere", 429)]
    public async Task EachInstanceDistinguishesAccessDenialFromThrottling(string source, int status)
    {
        HostHttpResponse response = Json("{}", status);
        BooruSearchResult search = (await Search(source, response)).Result;
        BooruPostResult post = (await Read(response, new(source, "7"))).Result;
        if (status is 401 or 403)
        {
            Assert.Equal("access-denied", Assert.IsType<BooruSearchFailure>(search).Failure.Code);
            Assert.Equal("access-denied", Assert.IsType<BooruPostFailure>(post).Failure.Code);
        }
        else
        {
            Assert.Equal(status, Assert.IsType<BooruSearchDeferred>(search).HttpStatusCode);
            Assert.Equal(status, Assert.IsType<BooruPostDeferred>(post).HttpStatusCode);
        }
    }

    [Fact]
    public async Task TooManyPostsFixtureFailsInsteadOfTruncating()
    {
        BooruSearchFailure failure = Assert.IsType<BooruSearchFailure>((await Search("yandere", Json(Fixture("too-many-posts.json")), "q", 1, 3)).Result);
        Assert.Equal("too-many-posts", failure.Failure.Code);
        Assert.Equal(4, Assert.IsType<BooruSearchSnapshot>((await Search("yandere", Json(Fixture("too-many-posts.json")), "q", 1, 4)).Result).Page.Posts.Count);
    }

    [Fact]
    public async Task OversizeBodiesAreFailuresNotParsed()
    {
        HostHttpResponse big = new(200, new Uri("https://yande.re/post.json"), new Dictionary<string, string> { ["Content-Type"] = "application/json" },
            new byte[SdkLimits.MaximumMetadataBytes + 1]);
        Assert.Equal("too-large", Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "q", 1, 3), Context(Returning(big)))).Failure.Code);
        Assert.Equal("too-large", Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(new BooruPostRequest(Seven), Context(Returning(big)))).Failure.Code);
    }

    [Theory]
    [InlineData("application/json", true)]
    [InlineData("application/json; charset=utf-8", true)]
    [InlineData("APPLICATION/JSON", true)]
    [InlineData("application/vnd.api+json", false)]
    [InlineData("text/json", false)]
    [InlineData("text/html", false)]
    [InlineData("", false)]
    public async Task OnlyJsonContentTypesAreParsed(string contentType, bool accepted)
    {
        BooruSearchResult result = (await Search("yandere", Json("[]", contentType: contentType))).Result;
        if (accepted) Assert.IsType<BooruSearchSnapshot>(result);
        else Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>(result).Failure.Code);
    }

    [Fact]
    public async Task MissingContentTypeMeansNotJson()
    {
        HostHttpResponse none = new(200, new Uri("https://yande.re/post.json"), new Dictionary<string, string>(), Encoding.UTF8.GetBytes("[]"));
        Assert.Equal("not-json", Assert.IsType<BooruSearchFailure>((await Search("yandere", none)).Result).Failure.Code);
        HostHttpResponse lower = new(200, new Uri("https://yande.re/post.json"), new Dictionary<string, string> { ["content-type"] = "application/json" }, Encoding.UTF8.GetBytes("[]"));
        Assert.IsType<BooruSearchSnapshot>((await Search("yandere", lower)).Result);
    }

    [Theory]
    [InlineData(401, "access-denied")]
    [InlineData(403, "access-denied")]
    [InlineData(404, "not-found")]
    [InlineData(420, "http-420")]
    [InlineData(422, "http-422")]
    [InlineData(424, "invalid-parameters")]
    [InlineData(500, "http-500")]
    [InlineData(301, "redirect")]
    [InlineData(302, "redirect")]
    [InlineData(418, "http-418")]
    [InlineData(206, "http-206")]
    public async Task StatusesMapToFailuresForSearchAndPost(int status, string code)
    {
        BooruSearchFailure search = Assert.IsType<BooruSearchFailure>((await Search("yandere", Json("[]", status))).Result);
        Assert.Equal(code, search.Failure.Code);
        Assert.Equal(status, search.Failure.HttpStatusCode);
        BooruPostFailure post = Assert.IsType<BooruPostFailure>((await Read(Json("{\"posts\":[]}", status), Seven)).Result);
        Assert.Equal(code, post.Failure.Code);
        Assert.Equal(status, post.Failure.HttpStatusCode);
    }

    // ---- throttling --------------------------------------------------------------------------------

    [Theory]
    [InlineData(421, "provider-throttled", 60)]
    [InlineData(429, "provider-throttled", 60)]
    [InlineData(502, "provider-unavailable", 5)]
    [InlineData(503, "provider-unavailable", 5)]
    [InlineData(504, "provider-unavailable", 5)]
    public async Task ThrottleAndUnavailableDeferWithDefaultDelaysWithoutRetryAfter(int status, string reason, int seconds)
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred search = Assert.IsType<BooruSearchDeferred>((await Search("konachan", Json("User Throttled", status))).Result);
        BooruPostDeferred post = Assert.IsType<BooruPostDeferred>((await Read(Json("User Throttled", status), new BooruPostId("konachan", "7"))).Result);
        DateTimeOffset after = DateTimeOffset.UtcNow;
        foreach ((DateTimeOffset retryAt, string code, int? http) in new[] { (search.RetryAt, search.ReasonCode, search.HttpStatusCode), (post.RetryAt, post.ReasonCode, post.HttpStatusCode) })
        {
            Assert.Equal(reason, code);
            Assert.Equal(status, http);
            Assert.InRange(retryAt, before.AddSeconds(seconds), after.AddSeconds(seconds));
        }
        Assert.Equal("konachan", search.SourceId);
        Assert.Equal(new BooruPostId("konachan", "7"), post.Post);
    }

    [Theory]
    [InlineData(421, "0", 0)]
    [InlineData(421, "120", 120)]
    [InlineData(503, "  17 ", 17)]
    [InlineData(421, "86401", 86400)]
    [InlineData(421, "99999999999999999999999", 86400)]
    public async Task RetryAfterSecondsSetTheDueTime(int status, string header, int seconds)
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred deferred = Assert.IsType<BooruSearchDeferred>((await Search("yandere", Json("[]", status, headers: ("Retry-After", header)))).Result);
        Assert.InRange(deferred.RetryAt, before.AddSeconds(seconds), DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    [Fact]
    public async Task RetryAfterHttpDateSetsTheDueTimeAndAPastDateIsDueNow()
    {
        DateTimeOffset target = DateTimeOffset.UtcNow.AddMinutes(5);
        string header = target.ToString("r", CultureInfo.InvariantCulture);
        DateTimeOffset expected = DateTimeOffset.ParseExact(header, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        Assert.Equal(expected, Assert.IsType<BooruSearchDeferred>((await Search("yandere", Json("[]", 421, headers: ("Retry-After", header)))).Result).RetryAt);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        string past = before.AddHours(-1).ToString("r", CultureInfo.InvariantCulture);
        Assert.InRange(Assert.IsType<BooruSearchDeferred>((await Search("yandere", Json("[]", 421, headers: ("Retry-After", past)))).Result).RetryAt, before, DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData(421, "soon", 60)]
    [InlineData(421, "-5", 60)]
    [InlineData(421, "1.5", 60)]
    [InlineData(503, "later", 5)]
    public async Task InvalidRetryAfterFallsBackToTheDefaultDelay(int status, string header, int seconds)
    {
        DateTimeOffset before = DateTimeOffset.UtcNow;
        BooruSearchDeferred deferred = Assert.IsType<BooruSearchDeferred>((await Search("yandere", Json("[]", status, headers: ("Retry-After", header)))).Result);
        Assert.InRange(deferred.RetryAt, before.AddSeconds(seconds), DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    [Fact]
    public async Task HostDeferredAndHostFailurePassThroughUnchanged()
    {
        HostHttpDeferred host = new(new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero), "booru-cooldown", 429);
        BooruSearchDeferred search = Assert.IsType<BooruSearchDeferred>((await Search("yandere", host)).Result);
        Assert.Equal((host.RetryAt, host.ReasonCode, host.HttpStatusCode), (search.RetryAt, search.ReasonCode, search.HttpStatusCode));
        BooruPostDeferred post = Assert.IsType<BooruPostDeferred>((await Read(host, Seven)).Result);
        Assert.Equal((host.RetryAt, host.ReasonCode, host.HttpStatusCode), (post.RetryAt, post.ReasonCode, post.HttpStatusCode));
        FailureDetail detail = new("host-timeout", "The host timed out.", null, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Same(detail, Assert.IsType<BooruSearchFailure>((await Search("yandere", new HostHttpFailure(detail))).Result).Failure);
        Assert.Same(detail, Assert.IsType<BooruPostFailure>((await Read(new HostHttpFailure(detail), Seven)).Result).Failure);
    }

    [Fact]
    public async Task FailureMessagesNeverEchoTheQueryOrTagText()
    {
        const string query = "zzsecretqueryzz rating:e";
        const string leak = "zztagtextzz";
        string tagged = "{\"id\":7,\"tags\":\"" + leak + "\",\"md5\":\"bad" + leak + "\"}";
        List<FailureDetail> details = new();
        foreach (int status in new[] { 400, 401, 403, 404, 410, 301, 418, 424, 500 })
        {
            details.Add(Assert.IsType<BooruSearchFailure>((await Search("yandere", Json($"[{tagged}]", status), query)).Result).Failure);
            details.Add(Assert.IsType<BooruPostFailure>((await Read(Json("[" + tagged + "]", status), Seven)).Result).Failure);
        }
        details.Add(Assert.IsType<BooruSearchFailure>((await Search("yandere", Json($"[{tagged}]"), query)).Result).Failure);
        details.Add(Assert.IsType<BooruPostFailure>((await Read(Json("[" + tagged + "]"), Seven)).Result).Failure);
        details.Add(Assert.IsType<BooruSearchFailure>((await Search("yandere", Json($"[{tagged}]", contentType: "text/html"), query)).Result).Failure);
        details.Add(Assert.IsType<BooruSearchFailure>((await Search("yandere", Json($"[{tagged},{{\"id\":8}}]"), query, 1, 1)).Result).Failure);
        details.Add(Assert.IsType<BooruSearchFailure>((await Search("yandere", Json("[{\"id\":1,\"tags\":\"" + leak + "\\t\"}]"), query)).Result).Failure);
        Assert.True(details.Count > 18);
        foreach (FailureDetail detail in details)
        {
            string text = JsonSerializer.Serialize(detail);
            Assert.DoesNotContain(leak, text);
            Assert.DoesNotContain("zzsecretqueryzz", text);
            Assert.DoesNotContain("rating", text);
            Assert.DoesNotContain("yande.re", text);
        }
        Assert.All(details.GroupBy(detail => detail.Code), group => Assert.Single(group.Select(detail => detail.Message).Distinct()));
    }

    // ---- cancellation ------------------------------------------------------------------------------

    [Fact]
    public async Task CancellationTokenPropagatesToTheHostAndCancelledCallsThrow()
    {
        using CancellationTokenSource source = new();
        RecordingHttp http = Returning(Json("[]"));
        await Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "cat", 1, 20), Context(http), source.Token);
        Assert.Equal(source.Token, http.LastToken);
        RecordingHttp postHttp = Returning(Json("{\"posts\":[]}"));
        await Plugin.ReadPostAsync(new BooruPostRequest(Seven), Context(postHttp), source.Token);
        Assert.Equal(source.Token, postHttp.LastToken);

        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        RecordingHttp none = Returning(Json("[]"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "cat", 1, 20), Context(none), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.ReadPostAsync(new BooruPostRequest(Seven), Context(none), cancelled.Token));
        Assert.Empty(none.Requests);

        // Cancelled while the host call is in flight: the response is discarded.
        using CancellationTokenSource late = new();
        RecordingHttp inFlight = new(_ => { late.Cancel(); return Json("[{\"id\":1}]"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.SearchPostsAsync(new BooruSearchRequest("yandere", "cat", 1, 20), Context(inFlight), late.Token));
        using CancellationTokenSource latePost = new();
        RecordingHttp inFlightPost = new(_ => { latePost.Cancel(); return Json("[{\"id\":7}]"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Plugin.ReadPostAsync(new BooruPostRequest(Seven), Context(inFlightPost), latePost.Token));
    }

    [Fact]
    public async Task EveryFixtureYieldsAResultThatPassesSdkValidation()
    {
        string[] bodies = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "moebooru"))
            .Where(path => !path.EndsWith(".md", StringComparison.Ordinal)).Select(File.ReadAllText).ToArray();
        Assert.Equal(19, bodies.Length);
        foreach (string sourceId in new[] { "yandere", "konachan" })
            foreach (string body in bodies)
            {
                await Search(sourceId, Json(body), "q", 1, 3);
                await Search(sourceId, Json(body, contentType: "text/html"), "q", 1, 3);
                await Read(Json(body), new BooruPostId(sourceId, "3001"));
                await Read(Json(body, contentType: "text/html"), new BooruPostId(sourceId, "7"));
            }
    }

    // ---- helpers -----------------------------------------------------------------------------------

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "moebooru", name));

    private static HostHttpResponse Json(string body, int status = 200, string contentType = "application/json; charset=utf-8", (string Name, string Value)? headers = null)
    {
        Dictionary<string, string> map = new() { ["Content-Type"] = contentType };
        if (headers is { } header) map[header.Name] = header.Value;
        return new HostHttpResponse(status, new Uri("https://yande.re/post.json"), map, Encoding.UTF8.GetBytes(body));
    }

    private static RecordingHttp Returning(HostHttpResult result) => new(_ => result);

    private static async Task<(BooruSearchResult Result, RecordingHttp Http)> Search(string sourceId, HostHttpResult response, string query = "cat", int page = 1, int limit = 20, string? cursor = null)
    {
        RecordingHttp http = Returning(response);
        BooruSearchRequest request = new(sourceId, query, page, limit, cursor);
        BooruSearchResult result = await Plugin.SearchPostsAsync(request, Context(http));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, result, SourceOf(sourceId)));
        Assert.Single(http.Requests);
        return (result, http);
    }

    private static async Task<(BooruPostResult Result, RecordingHttp Http)> Read(HostHttpResult response, BooruPostId post)
    {
        RecordingHttp http = Returning(response);
        BooruPostRequest request = new(post);
        BooruPostResult result = await Plugin.ReadPostAsync(request, Context(http));
        Assert.Empty(SdkValidation.ValidateBooruPostResult(request, result, SourceOf(post.SourceId)));
        Assert.Single(http.Requests);
        return (result, http);
    }

    private static async Task<BooruPost> PostFixture(string fixture, string sourceId, string id)
        => Assert.IsType<BooruPostSnapshot>((await Read(Json(Fixture(fixture)), new BooruPostId(sourceId, id))).Result).Post;

    // A post with id 7 and the given raw JSON fields, parsed through the single-post read.
    private static async Task<BooruPost> PostFrom(string fields)
        => Assert.IsType<BooruPostSnapshot>((await Read(Json("{\"posts\":[{\"id\":7" + (fields.Length == 0 ? "" : "," + fields) + "}]}"), Seven)).Result).Post;

    private static async Task<string> MalformedCode(string body)
        => Assert.IsType<BooruPostFailure>((await Read(Json(body), Seven)).Result).Failure.Code;

    private static PluginCallContext Context(IHostHttp http) => new(new PluginConfiguration("test", new SettingsSnapshot("1", []),
        new Dictionary<string, SettingsSnapshot>()), http, new NoServices(), new NoServices(), new NoServices());

    private sealed class RecordingHttp(Func<HostHttpRequest, HostHttpResult> respond) : IHostHttp
    {
        internal List<HostHttpRequest> Requests { get; } = [];
        internal CancellationToken LastToken { get; private set; }
        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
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
