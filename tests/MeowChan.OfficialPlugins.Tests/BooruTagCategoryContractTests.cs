using System.Text;
using MeowChan.OfficialSources.Danbooru;
using MeowChan.OfficialSources.E621;
using MeowChan.OfficialSources.Gelbooru02;
using MeowChan.OfficialSources.Moebooru;
using MeowChan.OfficialSources.Philomena;
using MeowChan.PluginSdk;

namespace MeowChan.OfficialPlugins.Tests;

// Offline contract tests (TA-03): grouped, flat, missing and unknown tag categories across all five
// official Booru adapters, with strictly one GET per call and unchanged published enum values.
public sealed class BooruTagCategoryContractTests
{
    private static readonly DanbooruPlugin Danbooru = new();
    private static readonly E621Plugin E621 = new();
    private static readonly MoebooruPlugin Moebooru = new();
    private static readonly Gelbooru02Plugin Gelbooru02 = new();
    private static readonly PhilomenaPlugin Philomena = new();

    [Fact]
    public void PublishedTagCategoryEnumValuesRemainUnchanged()
    {
        BooruTagCategory[] values = Enum.GetValues<BooruTagCategory>();
        Assert.Equal(6, values.Length);
        Assert.Equal(new[]
        {
            (BooruTagCategory.Unknown, 0),
            (BooruTagCategory.General, 1),
            (BooruTagCategory.Artist, 2),
            (BooruTagCategory.Copyright, 3),
            (BooruTagCategory.Character, 4),
            (BooruTagCategory.Meta, 5)
        }, values.Select(value => (value, (int)value)).ToArray());
    }

    [Theory]
    [InlineData("danbooru", "danbooru.donmai.us")]
    [InlineData("aibooru", "aibooru.online")]
    public async Task DanbooruAndAIBooruSeparateGroupedFlatMissingAndUnknownTagCategories(string sourceId, string host)
    {
        (BooruSearchPage page, HostHttpRequest request) = await SearchAsync(
            Danbooru, sourceId, Fixture("danbooru", "search-tag-categories.json"), "artist_one", limit: 3);

        Assert.Equal($"https://{host}/posts.json?tags=artist_one&page=1&limit=3", request.Url.AbsoluteUri);
        Assert.Equal(new[] { "9003", "9002", "9001" }, page.Posts.Select(post => post.Id.PostId));

        BooruPost grouped = page.Posts[0];
        Assert.True(grouped.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.False(grouped.TagsIncomplete);
        Assert.Equal(new BooruTag[]
        {
            new("artist_one", BooruTagCategory.Artist),
            new("series_x", BooruTagCategory.Copyright),
            new("char_a", BooruTagCategory.Character),
            new("1girl", BooruTagCategory.General),
            new("highres", BooruTagCategory.Meta),
            new("flat_only_tag", BooruTagCategory.Unknown),
            new("custom_only_tag", BooruTagCategory.Unknown)
        }, grouped.Tags);

        BooruPost flat = page.Posts[1];
        Assert.True(flat.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.False(flat.TagsIncomplete);
        Assert.Equal(new BooruTag[]
        {
            new("artist_flat", BooruTagCategory.Unknown),
            new("general_flat", BooruTagCategory.Unknown)
        }, flat.Tags);

        BooruPost missing = page.Posts[2];
        Assert.False(missing.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.False(missing.TagsIncomplete);
        Assert.Null(missing.Tags);
    }

    [Theory]
    [InlineData("e621", "e621.net")]
    [InlineData("e926", "e926.net")]
    public async Task E621AndE926SeparateGroupedFlatMissingAndUnknownTagCategoriesWithoutExtendedMode(string sourceId, string host)
    {
        (BooruSearchPage page, HostHttpRequest request) = await SearchAsync(
            E621, sourceId, Fixture("e621", "search-tag-categories.json"), "wolf", limit: 3);

        // No extended mode query parameter is sent without upstream contract verification, and no per-tag request.
        Assert.Equal($"https://{host}/posts.json?tags=wolf&page=1&limit=3", request.Url.AbsoluteUri);
        Assert.Equal(new[] { "4003", "4002", "4001" }, page.Posts.Select(post => post.Id.PostId));

        BooruPost grouped = page.Posts[0];
        Assert.True(grouped.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruTag[]
        {
            new("artist_one", BooruTagCategory.Artist),
            new("series_x", BooruTagCategory.Copyright),
            new("hero_a", BooruTagCategory.Character),
            new("canine", BooruTagCategory.General),
            new("forest", BooruTagCategory.General),
            new("hi_res", BooruTagCategory.Meta),
            new("lore_item", BooruTagCategory.General),
            new("colorist_a", BooruTagCategory.Unknown)
        }, grouped.Tags);
        Assert.DoesNotContain(grouped.Tags!, tag => tag.Name == "retired_tag");

        BooruPost flat = page.Posts[1];
        Assert.True(flat.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruTag[]
        {
            new("artist_flat", BooruTagCategory.Unknown),
            new("general_flat", BooruTagCategory.Unknown)
        }, flat.Tags);

        BooruPost missing = page.Posts[2];
        Assert.False(missing.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(missing.Tags);
    }

    [Theory]
    [InlineData("e621", "e621.net")]
    [InlineData("e926", "e926.net")]
    public async Task E621DistinguishesEmptyMissingDuplicateAndUnknownTagFieldsOnSinglePost(string sourceId, string host)
    {
        foreach (string missingBody in new[]
        {
            """{"post":{"id":42,"rating":"s"}}""",
            """{"post":{"id":42,"rating":"s","tags":null}}""",
            """{"post":{"id":42,"rating":"s","tags":{}}}""",
            """{"post":{"id":42,"rating":"s","tags":{"artist":null,"general":null}}}""",
            """{"post":{"id":42,"rating":"s","tags":["blocked_tag"],"tags":[]}}"""
        })
        {
            (BooruPost post, HostHttpRequest request) = await ReadPostAsync(E621, sourceId, "42", missingBody);
            Assert.Equal($"https://{host}/posts/42.json", request.Url.AbsoluteUri);
            Assert.False(post.Fields.HasFlag(BooruFieldPresence.Tags), missingBody);
            Assert.Null(post.Tags);
        }

        foreach (string emptyBody in new[]
        {
            """{"post":{"id":42,"rating":"s","tags":[]}}""",
            """{"post":{"id":42,"rating":"s","tags":{"general":[]}}}""",
            """{"post":{"id":42,"rating":"s","tags":{"invalid":["retired_tag"]}}}"""
        })
        {
            (BooruPost post, HostHttpRequest request) = await ReadPostAsync(E621, sourceId, "42", emptyBody);
            Assert.Equal($"https://{host}/posts/42.json", request.Url.AbsoluteUri);
            Assert.True(post.Fields.HasFlag(BooruFieldPresence.Tags), emptyBody);
            Assert.Empty(post.Tags!);
        }

        (BooruPost mixed, HostHttpRequest mixedRequest) = await ReadPostAsync(E621, sourceId, "42",
            """{"post":{"id":42,"rating":"s","tags":{"artist":["creator_a"],"brand_new":"metadata","contributor":["helper_b"]}}}""");
        Assert.Equal($"https://{host}/posts/42.json", mixedRequest.Url.AbsoluteUri);
        Assert.Equal(new BooruTag[]
        {
            new("creator_a", BooruTagCategory.Artist),
            new("helper_b", BooruTagCategory.Unknown)
        }, mixed.Tags);
    }

    [Theory]
    [InlineData("e621", "e621.net")]
    [InlineData("e926", "e926.net")]
    public async Task E621MarksAmbiguousRepeatedCategoryGroupsAsIncompleteAndKeepsEveryOccurrence(string sourceId, string host)
    {
        foreach (string body in new[]
        {
            """{"post":{"id":42,"rating":"s","tags":{"general":["blocked_tag"],"general":["other_tag"]}}}""",
            """{"post":{"id":42,"rating":"s","tags":{"general":["other_tag"],"general":["blocked_tag"]}}}""",
            """{"post":{"id":42,"rating":"s","tags":{"artist":["creator_a"],"artist":null,"general":["other_tag"]}}}""",
            """{"post":{"id":42,"rating":"s","tags":{"brand_new":["a"],"brand_new":["blocked_tag"]}}}"""
        })
        {
            (BooruPost post, HostHttpRequest request) = await ReadPostAsync(E621, sourceId, "42", body);
            Assert.Equal($"https://{host}/posts/42.json", request.Url.AbsoluteUri);
            Assert.True(post.Fields.HasFlag(BooruFieldPresence.Tags), body);
            Assert.True(post.TagsIncomplete, body);
        }

        (BooruPost both, _) = await ReadPostAsync(E621, sourceId, "42",
            """{"post":{"id":42,"rating":"s","tags":{"general":["first_tag"],"general":["blocked_tag"]}}}""");
        Assert.Equal(new BooruTag[]
        {
            new("first_tag", BooruTagCategory.General),
            new("blocked_tag", BooruTagCategory.General)
        }, both.Tags);

        // Unambiguous groups stay complete; an all-null repeated group publishes nothing.
        (BooruPost clean, _) = await ReadPostAsync(E621, sourceId, "42",
            """{"post":{"id":42,"rating":"s","tags":{"artist":["creator_a"],"general":["other_tag"]}}}""");
        Assert.False(clean.TagsIncomplete);
        (BooruPost nulls, _) = await ReadPostAsync(E621, sourceId, "42",
            """{"post":{"id":42,"rating":"s","tags":{"general":null,"general":null}}}""");
        Assert.False(nulls.TagsIncomplete);
        Assert.False(nulls.Fields.HasFlag(BooruFieldPresence.Tags));
    }

    [Theory]
    [InlineData("yandere", "yande.re")]
    [InlineData("konachan", "konachan.com")]
    public async Task MoebooruSeparatesGroupedFlatMissingUnknownAndConflictingTagCategories(string sourceId, string host)
    {
        (BooruSearchPage page, HostHttpRequest request) = await SearchAsync(
            Moebooru, sourceId, Fixture("moebooru", "search-tag-categories.json"), "artist_one", limit: 3);

        Assert.Equal($"https://{host}/post.json?tags=artist_one&page=1&limit=3&api_version=2&include_tags=1", request.Url.AbsoluteUri);
        Assert.Equal(new[] { "9003", "9002", "9001" }, page.Posts.Select(post => post.Id.PostId));

        BooruPost grouped = page.Posts[0];
        Assert.True(grouped.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruTag[]
        {
            new("artist_one", BooruTagCategory.Artist),
            new("circle_one", BooruTagCategory.Artist),
            new("series_x", BooruTagCategory.Copyright),
            new("char_a", BooruTagCategory.Character),
            new("general_a", BooruTagCategory.General),
            new("fault_a", BooruTagCategory.Meta),
            new("style_a", BooruTagCategory.Unknown),
            new("unlisted_a", BooruTagCategory.Unknown)
        }, grouped.Tags);

        BooruPost empty = page.Posts[1];
        Assert.True(empty.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Empty(empty.Tags!);

        BooruPost missing = page.Posts[2];
        Assert.False(missing.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(missing.Tags);

        (BooruPost conflicting, _) = await ReadPostAsync(Moebooru, sourceId, "7",
            """{"posts":[{"id":7,"tags":"a b"}],"tags":{"a":"artist","a":"general","b":"circle","b":"circle"}}""");
        Assert.Equal(new BooruTag[]
        {
            new("a", BooruTagCategory.Unknown),
            new("b", BooruTagCategory.Artist)
        }, conflicting.Tags);

        (BooruPost duplicateTables, _) = await ReadPostAsync(Moebooru, sourceId, "7",
            """{"posts":[{"id":7,"tags":"a"}],"tags":{"a":"artist"},"tags":{"a":"general"}}""");
        Assert.Equal(new BooruTag[] { new("a", BooruTagCategory.Unknown) }, duplicateTables.Tags);
    }

    [Theory]
    [InlineData("safebooruorg", "safebooru.org")]
    [InlineData("gelbooru", "gelbooru.com")]
    public async Task GelbooruAndSafebooruKeepFlatDapiTagsUnknownWithoutPrefixGuessingOrPerTagRequests(string sourceId, string host)
    {
        (BooruSearchPage page, HostHttpRequest request) = await SearchAsync(
            Gelbooru02, sourceId, Fixture("gelbooru02", "search-tag-categories.json"), "general_tag", limit: 3);

        Assert.Equal($"https://{host}/index.php?page=dapi&s=post&q=index&json=1&tags=general_tag&limit=3&pid=0", request.Url.AbsoluteUri);
        Assert.Equal(new[] { "9003", "9002", "9001" }, page.Posts.Select(post => post.Id.PostId));

        BooruPost flat = page.Posts[0];
        Assert.True(flat.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruTag[]
        {
            new("artist:sample_artist", BooruTagCategory.Unknown),
            new("meta:highres", BooruTagCategory.Unknown),
            new("rock_&_roll", BooruTagCategory.Unknown),
            new("general_tag", BooruTagCategory.Unknown)
        }, flat.Tags);

        BooruPost empty = page.Posts[1];
        Assert.True(empty.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Empty(empty.Tags!);

        BooruPost missing = page.Posts[2];
        Assert.False(missing.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Null(missing.Tags);
    }

    [Fact]
    public async Task PhilomenaSeparatesValidArtistPrefixFromWhitespaceEmptyFlatAndOtherNamespaces()
    {
        (BooruSearchPage page, HostHttpRequest request) = await SearchAsync(
            Philomena, "derpibooru", Fixture("philomena", "search-tag-categories.json"), "pony", limit: 2);

        Assert.Equal("https://derpibooru.org/api/v1/json/search/images?q=pony&page=1&per_page=2&sf=id&sd=desc", request.Url.AbsoluteUri);
        Assert.Equal(new[] { "9002", "9001" }, page.Posts.Select(post => post.Id.PostId));

        BooruPost mixed = page.Posts[0];
        Assert.True(mixed.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Equal(new BooruTag[]
        {
            new("safe", BooruTagCategory.Unknown),
            new("rainbow_dash", BooruTagCategory.Unknown),
            new("artist:sample_artist", BooruTagCategory.Artist),
            new("ARTIST:Upper_Case", BooruTagCategory.Artist),
            new("artist:", BooruTagCategory.Unknown),
            new("artist:___", BooruTagCategory.Unknown),
            new("oc:starlight", BooruTagCategory.Unknown),
            new("character:twilight_sparkle", BooruTagCategory.Unknown),
            new("spoiler:s01", BooruTagCategory.Unknown)
        }, mixed.Tags);

        BooruPost empty = page.Posts[1];
        Assert.True(empty.Fields.HasFlag(BooruFieldPresence.Tags));
        Assert.Empty(empty.Tags!);
        Assert.Equal(BooruRating.Unknown, empty.Rating);
        Assert.Empty(empty.Media!);

        foreach (string missingBody in new[]
        {
            """{"image":{"id":42,"hidden_from_users":false,"thumbnails_generated":true}}""",
            """{"image":{"id":42,"hidden_from_users":false,"thumbnails_generated":true,"tags":null}}"""
        })
        {
            RecordingHttp http = new(missingBody);
            BooruPostRequest postRequest = new(new("derpibooru", "42"));
            BooruPostResult result = await Philomena.ReadPostAsync(postRequest, Context(http));
            Assert.Empty(SdkValidation.ValidateBooruPostResult(postRequest, result, SourceOf(Philomena, "derpibooru")));
            Assert.Equal("malformed", Assert.IsType<BooruPostFailure>(result).Failure.Code);
            Assert.Single(http.Requests);
        }
    }

    private static string Fixture(string folder, string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name));

    private static SourceDescription SourceOf(IBooruSourcePlugin plugin, string sourceId) =>
        plugin.Describe().Sources.Single(source => source.SourceId == sourceId);

    private static async Task<(BooruSearchPage Page, HostHttpRequest Request)> SearchAsync(
        IBooruSourcePlugin plugin, string sourceId, string body, string query, int limit)
    {
        RecordingHttp http = new(body);
        BooruSearchRequest request = new(sourceId, query, 1, limit);
        BooruSearchResult result = await plugin.SearchPostsAsync(request, Context(http));
        Assert.Empty(SdkValidation.ValidateBooruSearchResult(request, result, SourceOf(plugin, sourceId)));
        return (Assert.IsType<BooruSearchSnapshot>(result).Page, Assert.Single(http.Requests));
    }

    private static async Task<(BooruPost Post, HostHttpRequest Request)> ReadPostAsync(
        IBooruSourcePlugin plugin, string sourceId, string postId, string body)
    {
        RecordingHttp http = new(body);
        BooruPostRequest request = new(new(sourceId, postId));
        BooruPostResult result = await plugin.ReadPostAsync(request, Context(http));
        Assert.Empty(SdkValidation.ValidateBooruPostResult(request, result, SourceOf(plugin, sourceId)));
        return (Assert.IsType<BooruPostSnapshot>(result).Post, Assert.Single(http.Requests));
    }

    private static PluginCallContext Context(IHostHttp http) => new(
        new PluginConfiguration("test", new SettingsSnapshot("1", []), new Dictionary<string, SettingsSnapshot>()),
        http, new NoServices(), new NoServices(), new NoServices());

    private sealed class RecordingHttp(string body) : IHostHttp
    {
        internal List<HostHttpRequest> Requests { get; } = [];

        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(
                200, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = "application/json; charset=utf-8" },
                Encoding.UTF8.GetBytes(body)));
        }
    }

    private sealed class NoServices : IImageAssetReader, IPluginResources, IPluginLog
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("A booru source cannot read image assets.");
        public string? ResolvePath(string logicalName) => throw new InvalidOperationException("A booru source needs no local resources.");
        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException("Unexpected logging.");
    }
}
