using System.Text;
using MeowChan.PluginSdk;
using MeowChan.Plugins.Examples.ExperimentalImageboards;
using Xunit;

namespace MeowChan.ExamplePlugins.Tests;

public sealed class ExperimentalImageboardsTests
{
    [Fact]
    public void DescriptionDeclaresOnlyExperimentalOrigins()
    {
        PluginDescription description = new ExperimentalImageboardsPlugin().Describe();
        Assert.Empty(SdkValidation.ValidateDescriptions([description]));
        Assert.Equal(new[]
        {
            "kissu", "tvchan", "fourchonme", "cuatrochan", "wired7", "nichan",
            "diochan", "netherchan", "rainchan", "gnfos", "ponyville", "thesquarty",
            "arisuchan", "qa2triots", "alogs", "bandada", "induschan", "junkuchan",
            "marzichan", "smuglo", "ziemniachan", "sportschan", "ourchan", "erischan",
            "anthro", "heolkek", "averi", "mintboard", "39chan", "wapchan"
        }, description.Sources.Select(site => site.SourceId));
        Assert.All(description.Sources, site =>
        {
            Assert.Equal(SourceMaturity.Experimental, site.Maturity);
            Assert.Equal(site.BaseUri.Host, Assert.Single(site.HttpHosts).Host);
            Assert.All(site.Routes, route => Assert.Equal(site.BaseUri.Host, route.Host));
        });
        Assert.Equal("447224248eaaf11098436a1f63cd2494d1f3569f86641df94589a6b1fb3bdbdb",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(SdkJson.Serialize(description))));
    }

    private const string Op = """{"posts":[{"no":123,"resto":0,"time":1,"com":"synthetic"}]}""";
    private const int OversizedBytes = SdkLimits.MaximumMetadataBytes + 1;

    [Theory]
    [InlineData("mintboard", "https://mintboard.org/vichan/")]
    [InlineData("kissu", "https://original.kissu.moe/")]
    [InlineData("tvchan", "https://tvch.moe/")]
    public async Task ThreadUsesExactUrlsAndCleanIds(string id, string origin)
    {
        var (plugin, source) = Site(id);
        Assert.Equal(origin, source.BaseUri.AbsoluteUri);
        Http http = Json("""{"posts":[{"no":123,"resto":0,"time":1},{"no":124,"resto":123,"time":2}]}""");
        ThreadReadRequest request = new(new SourceThreadId(id, "demo", "123"));

        var result = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(request, Context(id, http)));

        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        Assert.Equal(request.Thread, result.Snapshot.Thread);
        Assert.Equal(new[] { "123", "124" }, result.Snapshot.Posts.Select(p => p.PostId));
        Assert.Equal(origin + "demo/res/123.html", result.Snapshot.Url.AbsoluteUri);
        var sent = Assert.Single(http.Requests);
        Assert.Equal(id, sent.SourceId);
        Assert.Equal(origin + "demo/res/123.json", sent.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    public async Task CatalogUsesExactUrlAndCleanIds(string id)
    {
        var (plugin, source) = Site(id);
        Http http = Json("""[{"page":0,"threads":[{"no":123,"resto":0,"time":1}]}]""");
        CatalogReadRequest request = new(new SourceBoardId(id, "demo"));

        var result = Assert.IsType<CatalogSnapshot>(await plugin.ReadCatalogAsync(request, Context(id, http)));

        Assert.Empty(SdkValidation.ValidateCatalogResult(request, result, source));
        Assert.Equal(new SourceThreadId(id, "demo", "123"), Assert.Single(result.Snapshot.Threads).Id);
        var sent = Assert.Single(http.Requests);
        Assert.Equal(id, sent.SourceId);
        Assert.Equal(new Uri(source.BaseUri, "demo/catalog.json").AbsoluteUri, sent.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("kissu", 302)]
    [InlineData("kissu", 304)]
    [InlineData("kissu", 404)]
    [InlineData("kissu", 410)]
    [InlineData("kissu", 500)]
    [InlineData("tvchan", 302)]
    [InlineData("tvchan", 304)]
    [InlineData("tvchan", 404)]
    [InlineData("tvchan", 410)]
    [InlineData("tvchan", 500)]
    public async Task RejectsStatusWithoutSnapshot(string id, int status)
    {
        await AssertFailure(id, new Http(Encoding.UTF8.GetBytes(Op), status));
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    public async Task RejectsUnexpectedFinalUrl(string id)
    {
        var (_, source) = Site(id);
        Uri exact = new(source.BaseUri, "demo/res/123.json");
        Uri[] finals =
        [
            new("https://foreign.invalid/demo/res/123.json"),
            new($"https://{source.BaseUri.Host}.foreign.invalid/demo/res/123.json"),
            new($"http://{source.BaseUri.Host}/demo/res/123.json"),
            new($"https://{source.BaseUri.Host}:444/demo/res/123.json"),
            new(exact.AbsoluteUri + "?x=1"),
            new(source.BaseUri, "other/res/123.json"),
            new(source.BaseUri, "demo/res/999.json")
        ];
        foreach (Uri final in finals)
            await AssertFailure(id, new Http(Encoding.UTF8.GetBytes(Op), finalUri: final));
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    public async Task RejectsInvalidThreadData(string id)
    {
        string[] bodies =
        [
            "",
            "{",
            "[]",
            "{}",
            """{"posts":null}""",
            """{"posts":[]}""",
            """{"posts":[{"no":124,"resto":123,"time":2}]}""",
            """{"posts":[{"no":999,"resto":0,"time":1}]}""",
            """{"posts":[{"no":-123,"resto":0,"time":1}]}""",
            """{"posts":[{"no":"0123","resto":0,"time":1}]}""",
            """{"posts":[{"no":123.5,"resto":0,"time":1}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1},{"no":123,"resto":123,"time":2}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1},{"no":124,"resto":999,"time":2}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1},{"no":0,"resto":123,"time":2}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1,"tim":"../x","ext":".png","filename":"a"}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1,"tim":"1","ext":".png?x=1","filename":"a"}]}""",
            """{"posts":[{"no":123,"resto":0,"time":1,"tim":"1","ext":".png","filename":"a","extra_files":[{"tim":"//foreign.invalid/x","ext":".png","filename":"b"}]}]}"""
        ];
        foreach (string body in bodies)
            await AssertFailure(id, Json(body));
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    public async Task RejectsOversizedResponse(string id)
    {
        byte[] body = new byte[OversizedBytes];
        Array.Fill(body, (byte)' ');
        Encoding.UTF8.GetBytes(Op).CopyTo(body, 0);
        await AssertFailure(id, new Http(body));
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    [InlineData("mintboard")]
    public async Task MapsNumberedAndExtraAttachmentsInOrder(string id)
    {
        var (plugin, source) = Site(id);
        Http http = Json("""
            {"posts":[{"no":123,"resto":0,"time":1,
            "tim":"1700000000000-0","ext":".jpg","filename":"one","fsize":10,"w":2,"h":2,
            "extra_files":[
            {"tim":"1700000000000-1","ext":".png","filename":"two","fsize":20,"w":2,"h":2},
            {"tim":"1700000000000-2","ext":".webm","filename":"three","fsize":30,"w":2,"h":2}]}]}
            """);
        ThreadReadRequest request = new(new SourceThreadId(id, "demo", "123"));

        var result = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(request, Context(id, http)));

        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        var files = (Assert.Single(result.Snapshot.Posts).Attachments ?? []).ToArray();
        string root = source.BaseUri.AbsoluteUri + "demo/src/1700000000000-";
        Assert.Equal(
            new[] { root + "0.jpg", root + "1.png", root + "2.webm" },
            files.Select(f => f.Url!.AbsoluteUri));
        Assert.Single(http.Requests);
    }

    [Theory]
    [InlineData("kissu", "00112233445566778899aabbccddeeff", "ABEiM0RVZneImaq7zN3u/w==")]
    [InlineData("kissu", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("tvchan", "ABEiM0RVZneImaq7zN3u/w==", "ABEiM0RVZneImaq7zN3u/w==")]
    public async Task NormalizesSupportedHashForms(string id, string value, string expected)
    {
        string wire = id == "kissu" ? AsciiBase64(value) : value;
        var file = Assert.Single(await ReadFiles(id, $$"""
            {"posts":[{"no":123,"resto":0,"time":1,"tim":"17-0","ext":".png",
            "filename":"a","fsize":10,"w":2,"h":2,"md5":"{{wire}}"}]}
            """));

        Assert.Equal(expected.Length == 64 ? null : expected, file.ExpectedMd5);
        Assert.Equal(expected.Length == 64 ? expected : null, file.ExpectedSha256);
    }

    [Theory]
    [InlineData("kissu")]
    [InlineData("tvchan")]
    public async Task ReadsExtraWithoutPrimaryAndOmitsDeletedUrl(string id)
    {
        var files = await ReadFiles(id, """
            {"posts":[{"no":123,"resto":0,"time":1,"extra_files":[
            {"tim":"17-1","ext":".png","filename":"b","fsize":10,"w":2,"h":2},
            {"tim":"17-2","ext":".png","filename":"c","fsize":10,"w":2,"h":2,"filedeleted":1}]}]}
            """);

        var available = Assert.Single(files, f => f.Url is not null);
        Assert.Equal(1, available.Position);
        Assert.EndsWith("/demo/src/17-1.png", available.Url!.AbsoluteUri);
        var deleted = Assert.Single(files, f => f.IsDeleted);
        Assert.Equal(2, deleted.Position);
        Assert.Null(deleted.Url);
    }

    [Theory]
    [InlineData("kissu", "!!!!")]
    [InlineData("tvchan", "!!!!")]
    [InlineData("kissu", "enp6enp6enp6enp6enp6enp6enp6enp6enp6enp6eno=")]
    [InlineData("tvchan", "enp6enp6enp6enp6enp6enp6enp6enp6enp6enp6eno=")]
    public Task RejectsInvalidHashEncoding(string id, string wire) =>
        AssertFailure(id, Json($$"""
            {"posts":[{"no":123,"resto":0,"time":1,"tim":"17-0","ext":".png",
            "filename":"a","fsize":10,"w":2,"h":2,"md5":"{{wire}}"}]}
            """));

    private static string AsciiBase64(string value) =>
        Convert.ToBase64String(Encoding.ASCII.GetBytes(value));

    private static async Task<SourceAttachment[]> ReadFiles(string id, string json)
    {
        var (plugin, source) = Site(id);
        ThreadReadRequest request = new(new SourceThreadId(id, "demo", "123"));
        var result = Assert.IsType<ThreadSnapshot>(
            await plugin.ReadThreadAsync(request, Context(id, Json(json))));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        return (Assert.Single(result.Snapshot.Posts).Attachments ?? []).ToArray();
    }

    [Fact]
    public async Task JschanCatalogUsesExactUrlAndCleanIds()
    {
        var (plugin, source) = Site("junkuchan");
        Assert.Equal("https://junkuchan.org/", source.BaseUri.AbsoluteUri);
        Http http = Json("""[{"board":"demo","postId":123,"thread":null,"subject":"Topic","nomarkup":"synthetic","date":"2025-01-02T03:04:05Z","replyposts":1,"replyfiles":1}]""");
        CatalogReadRequest request = new(new SourceBoardId("junkuchan", "demo"));
        var result = Assert.IsType<CatalogSnapshot>(await plugin.ReadCatalogAsync(request, Context("junkuchan", http)));
        Assert.Empty(SdkValidation.ValidateCatalogResult(request, result, source));
        var item = Assert.Single(result.Snapshot.Threads);
        Assert.Equal(new SourceThreadId("junkuchan", "demo", "123"), item.Id);
        Assert.Equal("https://junkuchan.org/demo/thread/123.html", item.Url.AbsoluteUri);
        Assert.Equal(1, item.ReplyCount);
        var sent = Assert.Single(http.Requests);
        Assert.Equal("junkuchan", sent.SourceId);
        Assert.Equal("https://junkuchan.org/demo/catalog.json", sent.Url.AbsoluteUri);
    }

    [Fact]
    public async Task JschanThreadParsesReplyAndFile()
    {
        var (plugin, source) = Site("junkuchan");
        Assert.Equal("https://junkuchan.org/", source.BaseUri.AbsoluteUri);
        Http http = Json("""{"board":"demo","postId":123,"thread":null,"subject":"Topic","name":"Anon","date":"2025-01-02T03:04:05Z","message":"<p>op</p>","files":[{"filename":"id.png","originalFilename":"sample.png","extension":".png","size":42,"mimetype":"image/png"}],"replies":[{"board":"demo","postId":124,"thread":123,"name":"Anon","date":"2025-01-02T03:05:06Z","nomarkup":"reply"}]}""");
        ThreadReadRequest request = new(new SourceThreadId("junkuchan", "demo", "123"));
        var result = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(request, Context("junkuchan", http)));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        Assert.Equal(request.Thread, result.Snapshot.Thread);
        Assert.Equal(new[] { "123", "124" }, result.Snapshot.Posts.Select(p => p.PostId));
        Assert.Equal("https://junkuchan.org/demo/thread/123.html", result.Snapshot.Url.AbsoluteUri);
        var file = Assert.Single(result.Snapshot.Posts[0].Attachments!);
        Assert.Equal("https://junkuchan.org/file/id.png", file.Url?.AbsoluteUri);
        Assert.Equal("sample.png", file.OriginalFileName);
        Assert.Equal(".png", file.Extension);
        Assert.Equal(42, file.ExpectedSize);
        Assert.Equal("image/png", file.MimeType);
        var sent = Assert.Single(http.Requests);
        Assert.Equal("junkuchan", sent.SourceId);
        Assert.Equal("https://junkuchan.org/demo/thread/123.json", sent.Url.AbsoluteUri);
    }

    [Fact]
    public async Task LynxChanCatalogUsesExactUrlAndCleanIds()
    {
        var (plugin, source) = Site("bandada");
        Assert.Equal("https://bandada.club/", source.BaseUri.AbsoluteUri);
        Http http = Json("""[{"threadId":123,"subject":"Topic","message":"synthetic","postCount":1}]""");
        CatalogReadRequest request = new(new SourceBoardId("bandada", "demo"));
        var result = Assert.IsType<CatalogSnapshot>(await plugin.ReadCatalogAsync(request, Context("bandada", http)));
        Assert.Empty(SdkValidation.ValidateCatalogResult(request, result, source));
        var item = Assert.Single(result.Snapshot.Threads);
        Assert.Equal(new SourceThreadId("bandada", "demo", "123"), item.Id);
        Assert.Equal("https://bandada.club/demo/res/123.html", item.Url.AbsoluteUri);
        Assert.Equal(1, item.ReplyCount);
        var sent = Assert.Single(http.Requests);
        Assert.Equal("bandada", sent.SourceId);
        Assert.Equal("https://bandada.club/demo/catalog.json", sent.Url.AbsoluteUri);
    }

    [Fact]
    public async Task LynxChanThreadParsesReplyAndFile()
    {
        var (plugin, source) = Site("bandada");
        Assert.Equal("https://bandada.club/", source.BaseUri.AbsoluteUri);
        Http http = Json("""{"boardUri":"demo","threadId":123,"subject":"Topic","name":"Anon","creation":"2025-01-02T03:04:05Z","message":"op","files":[{"path":"/.media/id.png","originalName":"sample.png","mime":"image/png","size":42}],"posts":[{"postId":124,"name":"Anon","creation":"2025-01-02T03:05:06Z","message":"reply"}]}""");
        ThreadReadRequest request = new(new SourceThreadId("bandada", "demo", "123"));
        var result = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(request, Context("bandada", http)));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, source));
        Assert.Equal(request.Thread, result.Snapshot.Thread);
        Assert.Equal(new[] { "123", "124" }, result.Snapshot.Posts.Select(p => p.PostId));
        Assert.Equal("https://bandada.club/demo/res/123.html", result.Snapshot.Url.AbsoluteUri);
        var file = Assert.Single(result.Snapshot.Posts[0].Attachments!);
        Assert.Equal("https://bandada.club/.media/id.png", file.Url?.AbsoluteUri);
        var sent = Assert.Single(http.Requests);
        Assert.Equal("bandada", sent.SourceId);
        Assert.Equal("https://bandada.club/demo/res/123.json", sent.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("junkuchan", "../demo", "123")]
    [InlineData("junkuchan", "demo/sub", "123")]
    [InlineData("junkuchan", "123", "demo")]
    [InlineData("bandada", "../demo", "123")]
    [InlineData("bandada", "demo/sub", "123")]
    [InlineData("bandada", "123", "demo")]
    public async Task InvalidBoardOrSwappedThreadIdsFailWithoutHttp(string id, string board, string threadId)
    {
        var (plugin, source) = Site(id);
        Http http = Json("""{}""");
        ThreadReadRequest request = new(new SourceThreadId(id, board, threadId));
        var result = Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(request, Context(id, http)));
        Assert.Equal("invalid_resource", result.Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData("junkuchan", "../demo")]
    [InlineData("bandada", "../demo")]
    public async Task InvalidCatalogBoardFailsWithoutHttp(string id, string board)
    {
        var (plugin, source) = Site(id);
        Http http = Json("""[]""");
        CatalogReadRequest request = new(new SourceBoardId(id, board));
        var result = Assert.IsType<CatalogFailure>(await plugin.ReadCatalogAsync(request, Context(id, http)));
        Assert.Equal("invalid_resource", result.Failure.Code);
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData("junkuchan", """{"board":"demo","postId":123,"files":[{"filename":"https://other.invalid/id.png","extension":".png"}]}""")]
    [InlineData("junkuchan", """{"board":"demo","postId":123,"files":[{"filename":"../id.png","extension":".png"}]}""")]
    [InlineData("junkuchan", """{"board":"demo","postId":124}""")]
    [InlineData("junkuchan", """{"board":"other","postId":123}""")]
    [InlineData("junkuchan", """{"board":"demo","postId":123,"thread":999}""")]
    [InlineData("junkuchan", """{"board":"demo","postId":123,"replies":[{"board":"demo","postId":124,"thread":999}]}""")]
    [InlineData("junkuchan", """{"boardUri":"demo","threadId":123,"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"demo","threadId":123,"files":[{"path":"https://other.invalid/.media/id.png"}],"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"demo","threadId":123,"files":[{"path":"//other.invalid/.media/id.png"}],"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"demo","threadId":123,"files":[{"path":"/.media/../id.png"}],"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"demo","threadId":123,"files":[{"path":"/other/id.png"}],"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"demo","threadId":124,"posts":[]}""")]
    [InlineData("bandada", """{"boardUri":"other","threadId":123,"posts":[]}""")]
    [InlineData("bandada", """{"board":"demo","postId":123,"replies":[]}""")]
    public async Task ForeignMediaAndMismatchedThreadPayloadsFail(string id, string payload)
    {
        var (plugin, source) = Site(id);
        Http http = Json(payload);
        ThreadReadRequest request = new(new SourceThreadId(id, "demo", "123"));
        var result = Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(request, Context(id, http)));
        Assert.Equal("invalid_payload", result.Failure.Code);
    }

    [Theory]
    [InlineData("""[{"board":"other","postId":123}]""")]
    [InlineData("""[{"board":"demo","postId":124,"thread":123}]""")]
    public async Task JschanCatalogRejectsMismatchedBoardOrReply(string payload)
    {
        var (plugin, source) = Site("junkuchan");
        Http http = Json(payload);
        CatalogReadRequest request = new(new SourceBoardId("junkuchan", "demo"));
        var result = Assert.IsType<CatalogFailure>(await plugin.ReadCatalogAsync(request, Context("junkuchan", http)));
        Assert.Empty(SdkValidation.ValidateCatalogResult(request, result, source));
    }

    [Theory]
    [InlineData("wapchan", "https://wapchan.org/")]
    [InlineData("39chan", "https://39chan.moe/")]
    public async Task LynxThreadUsesExactUrlsAndCleanIds(string id, string origin)
    {
        var (plugin, source) = Site(id);
        Assert.Equal(origin, source.BaseUri.AbsoluteUri);
        string s = new('a', 64);
        Http http = Json($$"""{"threadId":123,"thread":{"threadId":123,"boardUri":"demo","name":"Anon","creation":"2025-01-01T00:00:00Z","subject":"S","message":"M","markdown":"<p>M</p>","files":[{"path":"/demo/src/a.png","originalName":"a.png","mime":"image/png","size":123,"sha256":"{{s}}","deleted":false,"isYouTube":false}]},"posts":[{"postId":124,"threadId":123,"boardUri":"demo","creation":"2025-01-01T00:01:00Z","message":"R","files":[]}]}""");
        ThreadReadRequest req = new(new SourceThreadId(id, "demo", "123"));
        var res = Assert.IsType<ThreadSnapshot>(await plugin.ReadThreadAsync(req, Context(id, http)));
        Assert.Empty(SdkValidation.ValidateThreadResult(req, res, source));
        Assert.Equal(req.Thread, res.Snapshot.Thread);
        Assert.Equal(new[] { "123", "124" }, res.Snapshot.Posts.Select(p => p.PostId));
        Assert.Equal(origin + "demo/thread/123", res.Snapshot.Url.AbsoluteUri);
        var file = Assert.Single(res.Snapshot.Posts[0].Attachments!);
        Assert.Equal(s, file.ExpectedSha256);
        Assert.Equal(origin + "demo/src/a.png", file.Url!.AbsoluteUri);
        var sent = Assert.Single(http.Requests);
        Assert.Equal(id, sent.SourceId);
        Assert.Equal(origin + "demo/thread/123.json", sent.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("wapchan")]
    [InlineData("39chan")]
    public async Task LynxCatalogUsesExactUrlAndCleanIds(string id)
    {
        var (plugin, source) = Site(id);
        string s = new('a', 64);
        Http http = Json($$"""{"board":{"uri":"demo"},"threads":[{"threadId":123,"subject":"S","message":"M","markdown":"<p>M</p>","replyCount":1,"imageCount":1,"files":[{"path":"/demo/src/a.png","originalName":"a.png","mime":"image/png","size":123,"sha256":"{{s}}","deleted":false,"isYouTube":false}]}]}""");
        CatalogReadRequest req = new(new SourceBoardId(id, "demo"));
        var res = Assert.IsType<CatalogSnapshot>(await plugin.ReadCatalogAsync(req, Context(id, http)));
        Assert.Empty(SdkValidation.ValidateCatalogResult(req, res, source));
        Assert.Equal(new SourceThreadId(id, "demo", "123"), Assert.Single(res.Snapshot.Threads).Id);
        var sent = Assert.Single(http.Requests);
        Assert.Equal(id, sent.SourceId);
        Assert.Equal(new Uri(source.BaseUri, "demo/catalog.json").AbsoluteUri, sent.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("wapchan")]
    [InlineData("39chan")]
    public async Task LynxRejectsInvalidThreadPayloads(string id)
    {
        string s = new('a', 64);
        foreach (var (tid, path) in new[] { (999, "/demo/src/a.png"), (123, "/other/src/a.png"), (123, "https://evil.example/demo/src/a.png") })
            await AssertFailure(id, Json($$"""{"threadId":{{tid}},"thread":{"threadId":{{tid}},"boardUri":"demo","name":"Anon","creation":"2025-01-01T00:00:00Z","subject":"S","message":"M","markdown":"<p>M</p>","files":[{"path":"{{path}}","originalName":"a.png","mime":"image/png","size":123,"sha256":"{{s}}","deleted":false,"isYouTube":false}]},"posts":[]}"""));
    }

    [Theory]
    [InlineData("wapchan")]
    [InlineData("39chan")]
    public async Task LynxRejectsWrongCatalogBoard(string id)
    {
        var (plugin, source) = Site(id);
        Http http = Json("""{"board":{"uri":"other"},"threads":[{"threadId":123,"subject":"S","message":"M","markdown":"<p>M</p>","replyCount":1,"imageCount":1,"files":[]}]}""");
        CatalogReadRequest req = new(new SourceBoardId(id, "demo"));
        var res = await plugin.ReadCatalogAsync(req, Context(id, http));
        Assert.IsType<CatalogFailure>(res);
        Assert.Empty(SdkValidation.ValidateCatalogResult(req, res, source));
    }

    private static async Task AssertFailure(string id, Http http)
    {
        var (plugin, _) = Site(id);
        ThreadReadRequest request = new(new SourceThreadId(id, "demo", "123"));
        Assert.IsType<ThreadFailure>(await plugin.ReadThreadAsync(request, Context(id, http)));
        Assert.Single(http.Requests);
    }

    private static (ISourcePlugin Plugin, SourceDescription Source) Site(string id)
    {
        ISourcePlugin plugin = new ExperimentalImageboardsPlugin();
        var source = Assert.Single(plugin.Describe().Sources, s => s.SourceId == id);
        return (plugin, source);
    }

    private static Http Json(string body) => new(Encoding.UTF8.GetBytes(body));

    private static PluginCallContext Context(string sourceId, IHostHttp http)
    {
        SettingsSnapshot empty = new("1", Array.Empty<SettingValue>());
        NoOtherServices none = new();
        return new(new PluginConfiguration("fixture", empty,
            new Dictionary<string, SettingsSnapshot> { [sourceId] = empty }), http, none, none, none);
    }

    private sealed class Http(byte[] body, int statusCode = 200, Uri? finalUri = null) : IHostHttp
    {
        internal List<HostHttpRequest> Requests { get; } = new();

        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult<HostHttpResult>(new HostHttpResponse(statusCode, finalUri ?? request.Url,
                new Dictionary<string, string>(), body, new SourceValidators(EntityTag: "\"fixture\"")));
        }
    }

    private sealed class NoOtherServices : IImageAssetReader, IPluginResources, IPluginLog
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("No image reads.");

        public string? ResolvePath(string logicalName) => throw new InvalidOperationException("No resources.");

        public void Write(PluginLogLevel level, string message) => throw new InvalidOperationException("No logging.");
    }
}
