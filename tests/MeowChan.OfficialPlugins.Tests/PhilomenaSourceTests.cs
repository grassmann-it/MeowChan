using System.Text;
using System.Text.Json.Nodes;
using MeowChan.OfficialSources.Philomena;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialPlugins.Tests;

public sealed class PhilomenaSourceTests
{
    private static readonly PhilomenaPlugin Plugin = new();
    private static SourceDescription Source => Plugin.Describe().Sources.Single();
    private static readonly BooruPostRequest Post = new(new("derpibooru", "42"));

    [Fact]
    public void DescriptionDeclaresOptionalHostOwnedKeyAndNumberedSearch()
    {
        Assert.Empty(SdkValidation.ValidateDescription(Plugin.Describe()));
        Assert.Equal("https://derpibooru.org/", Source.BaseUri.AbsoluteUri);
        Assert.Equal(PostOrderKind.StableOrdinal, Source.PostOrder);
        Assert.Equal(BooruAccountAccess.Optional, Source.Account!.Access);
        Assert.Equal(BooruAccountScheme.Query, Source.Account.Scheme);
        Assert.Equal("key", Assert.Single(Source.Account.Fields).QueryParameter);
        Assert.Equal("https://derpibooru.org/registrations/edit", Source.Account.HelpUri!.AbsoluteUri);
        Assert.Equal(BooruAccountOperations.Search | BooruAccountOperations.ReadPost, Source.Account.Operations);
        Assert.Equal(BooruTagCategory.Artist, Assert.Single(Source.BooruProfile!.TagCategories));
        Assert.Empty(Source.Settings.Fields);
        Assert.Empty(Plugin.Describe().Settings.Fields);
        Assert.DoesNotContain(typeof(PhilomenaPlugin).Assembly.GetReferencedAssemblies(), reference => reference.Name == "libmeowchan");
    }

    [Fact]
    public async Task SearchTranslatesLiteralTermsAndBindsNumberedPaging()
    {
        FixtureHttp http = new(SearchResult(Image(), total: 3));
        BooruSearchRequest request = new("derpibooru", "rainbow_dash -comic rating:safe", 2, 1);
        BooruSearchSnapshot result = Assert.IsType<BooruSearchSnapshot>(await Plugin.SearchPostsAsync(request, http.Context));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, result, Source));
        Assert.False(result.Page.IsEnd);
        Assert.Null(result.Page.NextBeforePostId);
        Assert.Equal("42", Assert.Single(result.Page.Posts).Id.PostId);

        HostHttpRequest wire = Assert.Single(http.Requests);
        Assert.Equal("https://derpibooru.org/api/v1/json/search/images", wire.Url.GetLeftPart(UriPartial.Path));
        Assert.Equal("?q=\"rainbow dash\", -comic, safe&page=2&per_page=1&sf=id&sd=desc", Uri.UnescapeDataString(wire.Url.Query));
        Assert.Equal(new KeyValuePair<string, string>("Accept", "application/json"), Assert.Single(wire.Headers!));
    }

    [Theory]
    [InlineData("123", "cat", 1, 1)]
    [InlineData(null, "cat", 201, 1)]
    [InlineData(null, "cat", 1, 51)]
    [InlineData(null, "cat OR dog", 1, 1)]
    [InlineData(null, "cat, dog", 1, 1)]
    [InlineData(null, "id.lt:42", 1, 1)]
    public async Task RejectsCursorOutOfBoundsAndUnsupportedExpressionsBeforeSending(string? cursor, string query, int page, int limit)
    {
        FixtureHttp http = new(new JsonObject());
        BooruSearchRequest request = new("derpibooru", query, page, limit, cursor);
        Assert.Equal("invalid-request", Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request, http.Context)).Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SearchReturnsDistinctImagesInResponseOrder()
    {
        BooruSearchRequest request = new("derpibooru", "pony", 1, 2);
        FixtureHttp http = new(ReadFixture("search.json"));

        BooruSearchSnapshot result = Assert.IsType<BooruSearchSnapshot>(await Plugin.SearchPostsAsync(request, http.Context));

        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, result, Source));
        // The fixture uses ascending IDs so sorting by descending ID would change the response order.
        Assert.Equal(new[] { "42", "43" }, result.Page.Posts.Select(post => post.Id.PostId));
        Assert.False(result.Page.IsEnd);
        Assert.Null(result.Page.NextBeforePostId);
    }

    [Fact]
    public async Task MaximumPageIsFinalEvenWhenTheProviderReportsMoreImages()
    {
        BooruSearchRequest request = new("derpibooru", "cat", 200, 1);
        FixtureHttp last = new(SearchResult(Image(), total: 8000));
        Assert.True(Assert.IsType<BooruSearchSnapshot>(await Plugin.SearchPostsAsync(request, last.Context)).Page.IsEnd);
    }

    [Fact]
    public async Task SearchRejectsDuplicateImageIdsAsMalformed()
    {
        BooruSearchRequest request = new("derpibooru", "cat", 1, 2);
        JsonObject duplicate = SearchResult(Image(), total: 2);
        duplicate["images"]!.AsArray().Add(Image());

        BooruSearchFailure result = Assert.IsType<BooruSearchFailure>(await Plugin.SearchPostsAsync(request,
            new FixtureHttp(duplicate).Context));

        Assert.Equal("malformed", result.Failure.Code);
    }

    [Fact]
    public async Task MapsAttributionAndServedSizeAndKeepsSha512SeparateFromMd5()
    {
        FixtureHttp http = new(new JsonObject { ["image"] = Image() });
        BooruPostSnapshot result = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(Post, http.Context));
        Assert.Empty(SdkValidation.ValidateBooruPostResult(Post, result, Source));
        Assert.Equal("https://derpibooru.org/api/v1/json/images/42", Assert.Single(http.Requests).Url.AbsoluteUri);
        Assert.Equal("https://derpibooru.org/images/42", result.Post.PostUrl!.AbsoluteUri);
        Assert.Equal("https://example.com/art/42", result.Post.SourceClaim);
        Assert.Equal(new[]
        {
            new BooruTag("safe", BooruTagCategory.Unknown),
            new BooruTag("rainbow_dash", BooruTagCategory.Unknown),
            new BooruTag("artist:sample_artist", BooruTagCategory.Artist)
        }, result.Post.Tags!);
        Assert.Equal(BooruRating.General, result.Post.Rating);
        Assert.Equal(-3, result.Post.Score);
        BooruMediaVariant original = Assert.Single(result.Post.Media!, value => value.Role == BooruMediaRole.Original);
        Assert.Equal(32768L, original.ExpectedSize);
        Assert.Null(original.ExpectedMd5);
        Assert.EndsWith("/medium.png", Assert.Single(result.Post.Media!, value => value.Role == BooruMediaRole.Sample).Url!.AbsolutePath);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF", "ASNFZ4mrze8BI0VniavN7w==")]
    [InlineData("bad-digest", null)]
    public async Task MapsOnlyExplicitWellFormedMd5(string hash, string? expected)
    {
        JsonObject image = Image();
        image["md5"] = hash;
        BooruPost post = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["image"] = image }).Context)).Post;
        Assert.Equal(expected, Assert.Single(post.Media!, value => value.Role == BooruMediaRole.Original).ExpectedMd5);
    }

    [Theory]
    [InlineData("safe", "explicit", BooruRating.Unknown)]
    [InlineData("safe", "suggestive", BooruRating.Unknown)]
    [InlineData("safe", "semi-grimdark", BooruRating.Unknown)]
    [InlineData("safe", "graphic violence", BooruRating.Unknown)]
    [InlineData("safe", "blood", BooruRating.Unknown)]
    [InlineData("safe", "pony", BooruRating.General)]
    [InlineData("pony", "cute", BooruRating.Unknown)]
    [InlineData("suggestive", "grotesque", BooruRating.Explicit)]
    public async Task SafeIsOnlyGrantedWhenRatingAndViolenceTagsAgree(string first, string second, BooruRating expected)
    {
        JsonObject image = Image();
        image["tags"] = new JsonArray(JsonValue.Create(first), JsonValue.Create(second));
        BooruPost post = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["image"] = image }).Context)).Post;
        Assert.Equal(expected, post.Rating);
        if (expected == BooruRating.Unknown) Assert.Empty(post.Media!);
    }

    [Theory]
    [InlineData("hidden_from_users", true)]
    [InlineData("thumbnails_generated", false)]
    [InlineData("spoilered", true)]
    public async Task SuppressesMediaForWithdrawnUnprocessedOrSpoileredImage(string field, bool value)
    {
        JsonObject image = Image();
        image[field] = value;
        BooruPost post = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["image"] = image }).Context)).Post;
        Assert.Equal(field == "hidden_from_users", post.IsDeleted);
        Assert.Empty(post.Media!);
    }

    [Fact]
    public async Task RejectsMismatchedPostAndDropsOffHostMedia()
    {
        JsonObject image = Image();
        image["representations"]!.AsObject()["thumb"] = "https://derpicdn.net.example.com/img/2024/1/2/42/thumb.png";
        FixtureHttp http = new(new JsonObject { ["image"] = image });
        BooruPost post = Assert.IsType<BooruPostSnapshot>(await Plugin.ReadPostAsync(Post, http.Context)).Post;
        Assert.DoesNotContain(post.Media!, value => value.Role == BooruMediaRole.Preview);
        image["id"] = 43;
        Assert.Equal("wrong-post", Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(Post, http.Context)).Failure.Code);
    }

    [Fact]
    public async Task HostDeferralRemainsAWaitAnd404RequiresProviderAbsenceSignal()
    {
        DateTimeOffset retry = DateTimeOffset.Parse("2026-01-01T00:00:05Z", System.Globalization.CultureInfo.InvariantCulture);
        FixtureHttp wait = new(new HostHttpDeferred(retry, "provider-challenge", 501));
        var deferred = Assert.IsType<BooruPostDeferred>(await Plugin.ReadPostAsync(Post, wait.Context));
        Assert.Equal((retry, "provider-challenge", (int?)501), (deferred.RetryAt, deferred.ReasonCode, deferred.HttpStatusCode));

        Assert.IsType<BooruPostNotFound>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["message"] = "Not Found" }, 404).Context));
        Assert.IsType<BooruPostNotFound>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["errors"] = new JsonObject { ["detail"] = "Not Found" } }, 404).Context));

        BooruPostFailure html = Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp("<html><body>404 Not Found</body></html>", "text/html", 404).Context));
        Assert.Equal(("http-404", (int?)404), (html.Failure.Code, html.Failure.HttpStatusCode));

        BooruPostFailure empty = Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject(), 404).Context));
        Assert.Equal(("http-404", (int?)404), (empty.Failure.Code, empty.Failure.HttpStatusCode));

        BooruPostFailure withImage = Assert.IsType<BooruPostFailure>(await Plugin.ReadPostAsync(Post,
            new FixtureHttp(new JsonObject { ["message"] = "Not Found", ["image"] = Image() }, 404).Context));
        Assert.Equal(("http-404", (int?)404), (withImage.Failure.Code, withImage.Failure.HttpStatusCode));
    }

    private static JsonObject Image() => ReadFixture("image.json")["image"]!.DeepClone().AsObject();

    private static JsonObject ReadFixture(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "philomena", name)))!.AsObject();

    private static JsonObject SearchResult(JsonObject image, int total) =>
        new() { ["images"] = new JsonArray(image), ["total"] = total, ["interactions"] = new JsonArray() };

    private sealed class FixtureHttp : IHostHttp, IImageAssetReader, IPluginResources, IPluginLog
    {
        private readonly Func<HostHttpRequest, HostHttpResult> _make;
        internal FixtureHttp(HostHttpResult response) => _make = _ => response;
        internal FixtureHttp(JsonObject payload, int status = 200) =>
            _make = request => new HostHttpResponse(status, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = "application/json" }, Encoding.UTF8.GetBytes(payload.ToJsonString()));
        internal FixtureHttp(string body, string contentType, int status) =>
            _make = request => new HostHttpResponse(status, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = contentType }, Encoding.UTF8.GetBytes(body));

        internal List<HostHttpRequest> Requests { get; } = [];
        internal PluginCallContext Context => new(new("test", new("1", []), new Dictionary<string, SettingsSnapshot>()),
            this, this, this, this);

        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(_make(request));
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException();
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException();
    }
}
