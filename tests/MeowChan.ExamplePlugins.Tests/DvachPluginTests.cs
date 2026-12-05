using System.Text.Json.Nodes;
using MeowChan.PluginSdk;
using MeowChan.Plugins.Examples.Dvach;

namespace MeowChan.ExamplePlugins.Tests;

public sealed class DvachPluginTests
{
    private const string Thread = """
        {"current_thread":123,"is_closed":1,"threads":[{"posts":[
         {"board":"demo","num":123,"parent":0,"timestamp":1700000000,"subject":"Synthetic subject","name":"Synthetic author","comment":"<p>Inert text</p>","files":[
          {"path":"/demo/src/123/opaque.png","name":"opaque.png","fullname":"original image.png","displayname":"short.png","md5":"d0b04abd386c83f00df0b06b6583d073"},
          {"path":"/demo/src/123/opaque.webm","name":"opaque.webm","fullname":"movie.webm","md5":"00000000000000000000000000000000"}]},
         {"board":"demo","num":124,"parent":123,"comment":"","files":null},
         {"num":125,"parent":123,"files":[]}]}]}
        """;
    private static MakabaUboachanHarness Harness(string body = Thread, int status = 200) => new(new DvachPlugin(), body, status);

    [Fact]
    public void DescriptionIsPassiveSdkOnlyAndSeparatesMetadataAndMediaHosts()
    {
        var plugin = new DvachPlugin(); var description = plugin.Describe(); var source = Assert.Single(description.Sources);
        Assert.Empty(SdkValidation.ValidateDescription(description));
        Assert.Equal("meowchan.source.2ch", description.PluginId); Assert.Equal("2ch", source.SourceId);
        Assert.Equal(SourceMaturity.Experimental, source.Maturity);
        Assert.Equal(PostOrderKind.DecimalPostId, source.PostOrder);
        Assert.Equal("2ch.su", Assert.Single(source.Routes, r => r.Kind == SourceResourceKind.Thread && r.IsCanonical).Host);
        foreach (string host in new[] { "2ch.su", "2ch.hk", "2ch.life", "2ch.org" })
        {
            Assert.Contains(source.Routes, r => r.Host == host && r.Kind == SourceResourceKind.Board);
            Assert.Contains(source.Routes, r => r.Host == host && r.Kind == SourceResourceKind.Thread && r.PathTemplate == "/{board}/res/{thread}.html");
            Assert.Contains(source.Routes, r => r.Host == host && r.Kind == SourceResourceKind.Thread && !r.IsCanonical && r.PathTemplate == "/{board}/arch/{date}/res/{thread}.html");
            Assert.Contains(source.Routes, r => r.Host == host && r.Kind == SourceResourceKind.Thread && !r.IsCanonical && r.PathTemplate == "/{board}/arch/res/{thread}.html");
        }
        Assert.True(source.Capabilities.HasFlag(SourceCapabilities.Previews));
        Assert.Equal(HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia, Assert.Single(source.HttpHosts, h => h.Host == "2ch.hk").Purpose);
        Assert.Equal(HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia | HttpHostPurpose.PreviewMedia, Assert.Single(source.HttpHosts, h => h.Host == "2ch.su").Purpose);
        Assert.DoesNotContain(source.HttpHosts, h => h.Host is "2ch.life" or "2ch.org");
        Assert.Single(typeof(DvachPlugin).Assembly.GetExportedTypes(), t => typeof(IPlugin).IsAssignableFrom(t));
        Assert.DoesNotContain(typeof(DvachPlugin).Assembly.GetReferencedAssemblies(), a => a.Name is "libmeowchan" or "MeowChan.PluginHost" or "Avalonia");
    }

    [Fact]
    public async Task ParsesPostsSlotsAndNeverPassesTheProviderMd5AsAnExpectationAndPreservesUnknownNullFiles()
    {
        var h = Harness(); var result = Assert.IsType<ThreadSnapshot>(await h.ReadThread());
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, result, h.Source));
        var copy = SdkJson.Deserialize<ThreadReadResult>(SdkJson.Serialize<ThreadReadResult>(result));
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, copy, h.Source));
        Assert.Equal(new[] { "123", "124", "125" }, result.Snapshot.Posts.Select(p => p.PostId));
        Assert.Equal(SourceThreadState.Active, result.Snapshot.SourceState); // closed is not proof of archival.
        var op = result.Snapshot.Posts[0]; Assert.Equal("<p>Inert text</p>", op.Text); Assert.Equal(SourceTextFormat.Html, op.TextFormat);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), op.PostedAt);
        Assert.Equal(new[] { 0, 1 }, op.Attachments!.Select(a => a.Position));
        Assert.Equal(new[] { "123-0", "123-1" }, op.Attachments!.Select(a => a.MediaId));
        Assert.Equal("original image.png", op.Attachments[0].OriginalFileName);
        Assert.All(op.Attachments, a => { Assert.Null(a.ExpectedMd5); Assert.Null(a.ExpectedSize); Assert.Null(a.ExpectedSha256); Assert.Null(a.ExpectedSha1); });
        Assert.Equal("https://2ch.hk/demo/src/123/opaque.png", op.Attachments[0].Url!.AbsoluteUri);
        Assert.Null(result.Snapshot.Posts[1].Attachments); Assert.False(result.Snapshot.Posts[1].Fields.HasFlag(SourceFieldPresence.Attachments));
        Assert.Empty(result.Snapshot.Posts[2].Attachments!); Assert.True(result.Snapshot.Posts[2].Fields.HasFlag(SourceFieldPresence.Attachments));
        Assert.Equal("https://2ch.hk/demo/res/123.json", Assert.Single(h.Http.Requests).Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("24")][InlineData("24.50")][InlineData("2.4e1")][InlineData("0")]
    public async Task ProviderSizeIsRetainedAsRawHintWithoutInventingExactBytes(string rawSize)
    {
        var root = JsonNode.Parse(Thread)!; root["threads"]![0]!["posts"]![0]!["files"]![0]!["size"] = JsonNode.Parse(rawSize);
        var h = Harness(root.ToJsonString()); var result = Assert.IsType<ThreadSnapshot>(await h.ReadThread());
        var attachment = result.Snapshot.Posts[0].Attachments![0];
        Assert.Null(attachment.ExpectedSize);
        Assert.Equal(new SourceSizeHint(rawSize, "Кб", SourceSizePrecision.Unspecified), attachment.ProviderSizeHint);
        Assert.Null(attachment.ExpectedMd5);
        var copy = Assert.IsType<ThreadSnapshot>(SdkJson.Deserialize<ThreadReadResult>(SdkJson.Serialize<ThreadReadResult>(result)));
        Assert.Equal(attachment.ProviderSizeHint, copy.Snapshot.Posts[0].Attachments![0].ProviderSizeHint);
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, copy, h.Source));
    }

    [Theory]
    [InlineData("-1")][InlineData("\"24\"")][InlineData("true")][InlineData("1e1000")]
    public async Task InvalidRawSizeHintFailsInsteadOfBeingSilentlyDropped(string rawSize)
    {
        var root = JsonNode.Parse(Thread)!; root["threads"]![0]!["posts"]![0]!["files"]![0]!["size"] = JsonNode.Parse(rawSize);
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
    }

    [Fact]
    public async Task StableMediaIdentityDoesNotDependOnProviderNameOrRedirectHost()
    {
        var first = Assert.IsType<ThreadSnapshot>(await Harness().ReadThread()).Snapshot.Posts[0].Attachments![0];
        var root = JsonNode.Parse(Thread)!; var file = root["threads"]![0]!["posts"]![0]!["files"]![0]!;
        file["fullname"] = "new name.png"; file["path"] = "/demo/src/123/replacement.png";
        var next = Assert.IsType<ThreadSnapshot>(await Harness(root.ToJsonString()).ReadThread()).Snapshot.Posts[0].Attachments![0];
        Assert.Equal(first.MediaId, next.MediaId); Assert.NotEqual(first.Url, next.Url);
    }

    // A sticker is served from the shared /stickers/{pack}/ tree and has no checksum (md5:"").
    private const string StickerThread = """
        {"current_thread":123,"threads":[{"posts":[
         {"board":"demo","num":123,"parent":0,"timestamp":1700000000,"comment":"post 1","endless":1,"sticky":1,"files":[
          {"path":"/demo/src/123/opaque.png","name":"opaque.png","fullname":"a.png","md5":"d0b04abd386c83f00df0b06b6583d073","size":24}]},
         {"board":"demo","num":124,"parent":123,"timestamp":1700000100,"comment":"post 2","files":[
          {"displayname":"a","fullname":"a","height":480,"width":369,"install":"/makaba/stickers/show/pack0001","md5":"",
           "name":"stk00001.png","pack":"pack0001","path":"/stickers/pack0001/stk00001.png","size":255,"sticker":"stk00001",
           "thumbnail":"/stickers/pack0001/stk00001_thumb.png","tn_height":200,"tn_width":153,"type":100},
          {"path":"/demo/src/124/opaque.webm","name":"opaque.webm","fullname":"b.webm","md5":"00000000000000000000000000000000"}]}]}]}
        """;

    [Fact]
    public async Task StickerFilesWithoutChecksumAreKeptAsAttachmentsFromTheStickerTree()
    {
        var h = Harness(StickerThread); var result = Assert.IsType<ThreadSnapshot>(await h.ReadThread());
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, result, h.Source));
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, SdkJson.Deserialize<ThreadReadResult>(SdkJson.Serialize<ThreadReadResult>(result)), h.Source));
        var files = result.Snapshot.Posts[1].Attachments!; Assert.Equal(new[] { "124-0", "124-1" }, files.Select(a => a.MediaId));
        Assert.Equal("https://2ch.hk/stickers/pack0001/stk00001.png", files[0].Url!.AbsoluteUri); Assert.Equal(".png", files[0].Extension);
        Assert.Equal("https://2ch.hk/stickers/pack0001/stk00001_thumb.png", files[0].ThumbnailUrl!.AbsoluteUri);
        Assert.Null(files[0].ExpectedMd5); Assert.Null(files[0].ExpectedSize);
        // Ordinary files next to a sticker carry no checksum expectation either.
        Assert.Null(files[1].ExpectedMd5);
    }

    [Theory]
    [InlineData("/stickers/pack0001/a/b.png")][InlineData("/stickers/a.png")][InlineData("/other/pack0001/a.png")]
    [InlineData("/stickers/../a.png")][InlineData("/stickers/pack0001/%2e%2e")][InlineData("/stickers/pack0001/a%2fb.png")]
    [InlineData("/stickers/pack0001/a.png?x=1")][InlineData("//evil.test/stickers/pack0001/a.png")]
    public async Task StickerPathsStayInsideTheStickerTree(string path)
    {
        var root = JsonNode.Parse(StickerThread)!; root["threads"]![0]!["posts"]![1]!["files"]![0]!["path"] = path;
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
    }

    [Theory]
    [InlineData("")][InlineData("not-hex")][InlineData("d0b04abd386c83f00df0b06b6583d07")]
    public async Task OnlyStickersMayHaveAnEmptyChecksumAndAMalformedOneStillFailsEverywhere(string md5)
    {
        var root = JsonNode.Parse(StickerThread)!; var files = root["threads"]![0]!["posts"]![1]!["files"]!;
        files[1]!["md5"] = md5; // ordinary file: empty or malformed fails
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
        files[1]!["md5"] = "00000000000000000000000000000000"; files[0]!["md5"] = md5; // a stated sticker checksum is still validated
        var result = await Harness(root.ToJsonString()).ReadThread();
        if (md5.Length == 0) Assert.Null(Assert.IsType<ThreadSnapshot>(result).Snapshot.Posts[1].Attachments![0].ExpectedMd5);
        else Assert.IsType<ThreadFailure>(result);
    }

    [Theory]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")][InlineData("d0b04abd386c83f00df0b06b6583d07")][InlineData("d0b04abd386c83f00df0b06b6583d073aa")]
    public async Task AMalformedProviderMd5OnAnOrdinaryFileFailsTheObservationEvenThoughItIsNotCompared(string md5)
    {
        var root = JsonNode.Parse(Thread)!; root["threads"]![0]!["posts"]![0]!["files"]![0]!["md5"] = md5;
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
    }

    [Fact]
    public async Task AttachmentsDoNotDependOnWhichMd5TheProviderReports()
    {
        var first = Assert.IsType<ThreadSnapshot>(await Harness().ReadThread()).Snapshot.Posts[0].Attachments!;
        var root = JsonNode.Parse(Thread)!; var files = root["threads"]![0]!["posts"]![0]!["files"]!;
        files[0]!["md5"] = "ffffffffffffffffffffffffffffffff"; files[1]!.AsObject().Remove("md5");
        var next = Assert.IsType<ThreadSnapshot>(await Harness(root.ToJsonString()).ReadThread()).Snapshot.Posts[0].Attachments!;
        // Same records, so the host derives the same attachment revision keys whatever checksum the provider states.
        Assert.Equal(first, next);
    }

    [Fact]
    public async Task CatalogKeepsIdsUnicodeHtmlAndIncompleteCoverage()
    {
        var h = Harness("""{"threads":[{"num":123,"board":"demo","subject":"日本語","comment":"<b>text</b>","timestamp":1700000000,"files_count":2},{"num":"999999999999999999999999999999"}]}""");
        var result = Assert.IsType<CatalogSnapshot>(await h.ReadCatalog()); Assert.False(result.Snapshot.IsComplete);
        Assert.Empty(SdkValidation.ValidateCatalogResult(h.CatalogRequest, result, h.Source));
        Assert.Equal("999999999999999999999999999999", result.Snapshot.Threads[1].Id.ThreadId);
        Assert.Equal("日本語", result.Snapshot.Threads[0].Title); Assert.Equal(SourceTextFormat.Html, result.Snapshot.Threads[0].OpeningTextFormat);
        Assert.Equal("https://2ch.hk/demo/catalog.json", Assert.Single(h.Http.Requests).Url.AbsoluteUri);
    }

    [Theory]
    [InlineData("//evil.test/a.png")][InlineData("/foreign/src/123/a.png")][InlineData("/demo/src/../a.png")]
    [InlineData("/demo/src/123/%2e%2e")][InlineData("/demo/src/123/a.png?x=1")][InlineData("/demo/src/123/a%2fb.png")]
    public async Task UntrustedMediaPathsFailTheWholeObservation(string path)
    {
        var root = JsonNode.Parse(Thread)!; root["threads"]![0]!["posts"]![0]!["files"]![0]!["path"] = path;
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
    }

    [Theory]
    [InlineData("//evil.test/a.jpg")][InlineData("/foreign/thumb/123/as.jpg")][InlineData("/demo/thumb/../as.jpg")]
    [InlineData("/demo/thumb/123/%2e%2e")][InlineData("/demo/thumb/123/as.jpg?x=1")][InlineData("/demo/thumb/123/a%2fb.jpg")]
    [InlineData("/demo/src/123/as.jpg")]
    public async Task UntrustedThumbnailPathsFailTheWholeObservation(string thumbnail)
    {
        var root = JsonNode.Parse(Thread)!; root["threads"]![0]!["posts"]![0]!["files"]![0]!["thumbnail"] = thumbnail;
        Assert.Equal("invalid_payload", Assert.IsType<ThreadFailure>(await Harness(root.ToJsonString()).ReadThread()).Failure.Code);
    }

    [Fact]
    public async Task LiveThreadThumbnailPathsAreValidatedAndPreservedAcrossJsonRoundTrip()
    {
        var root = JsonNode.Parse(Thread)!;
        root["threads"]![0]!["posts"]![0]!["files"]![0]!["thumbnail"] = "/demo/thumb/123/opaques.jpg";
        var h = Harness(root.ToJsonString());
        var result = Assert.IsType<ThreadSnapshot>(await h.ReadThread());
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, result, h.Source));
        Assert.Equal("https://2ch.hk/demo/thumb/123/opaques.jpg", result.Snapshot.Posts[0].Attachments![0].ThumbnailUrl!.AbsoluteUri);
        Assert.Null(result.Snapshot.Posts[0].Attachments![1].ThumbnailUrl);
        var copy = Assert.IsType<ThreadSnapshot>(SdkJson.Deserialize<ThreadReadResult>(SdkJson.Serialize<ThreadReadResult>(result)));
        Assert.Equal("https://2ch.hk/demo/thumb/123/opaques.jpg", copy.Snapshot.Posts[0].Attachments![0].ThumbnailUrl!.AbsoluteUri);
        Assert.Empty(SdkValidation.ValidateThreadResult(h.ThreadRequest, copy, h.Source));
    }

    [Theory]
    [InlineData("{bad")][InlineData("{\"threads\":[]}")][InlineData("{\"threads\":[{\"posts\":[{\"num\":123,\"parent\":999}]}]}")]
    [InlineData("{\"threads\":[{\"posts\":[{\"num\":123},{\"num\":123}]}]}")]
    public async Task InvalidShapeOrIdentityIsNotPartialSuccess(string body) => Assert.IsType<ThreadFailure>(await Harness(body).ReadThread());

    [Theory]
    [InlineData(403)][InlineData(410)][InlineData(429)][InlineData(500)][InlineData(503)][InlineData(206)]
    public async Task HttpFailuresNeverBecomeEndSignals(int status)
    {
        var h = Harness("{}", status); Assert.IsType<ThreadFailure>(await h.ReadThread()); Assert.IsType<CatalogFailure>(await h.ReadCatalog());
    }

    [Fact]
    public async Task Exact404AndConditionalBaselineAreScopedToRequestedEndpoint()
    {
        var h = Harness("{}", 404); Assert.IsType<ThreadNotFound>(await h.ReadThread()); Assert.IsType<CatalogFailure>(await h.ReadCatalog());
        h.Http.FinalUri = new Uri("https://2ch.su/demo/res/123.json"); Assert.IsType<ThreadFailure>(await h.ReadThread());
        h = Harness("{}", 304); Assert.IsType<ThreadFailure>(await h.ReadThread());
        var request = h.ThreadRequest with { HasSnapshot = true, Validators = new SourceValidators(EntityTag: "W/\"old\"") };
        var unchanged = Assert.IsType<ThreadUnchanged>(await h.Plugin.ReadThreadAsync(request, h.Context)); Assert.Equal(request.Validators, unchanged.Validators);
        var catalog = h.CatalogRequest with { HasSnapshot = true, Validators = request.Validators };
        Assert.Equal(request.Validators, Assert.IsType<CatalogUnchanged>(await h.Plugin.ReadCatalogAsync(catalog, h.Context)).Validators);
    }

    [Fact]
    public async Task DeferralLimitsAndCancellationStayHostOwned()
    {
        var h = Harness(); h.Http.Result = new HostHttpDeferred(DateTimeOffset.UtcNow.AddMinutes(1), "rate_limit", 429);
        Assert.IsType<ThreadDeferred>(await h.ReadThread()); Assert.Single(h.Http.Requests);
        h = Harness(); h.Http.Body = new byte[SdkLimits.MaximumMetadataBytes + 1]; Assert.IsType<ThreadFailure>(await h.ReadThread());
        h = Harness(); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.ReadThread(cancelled.Token)); Assert.Empty(h.Http.Requests);
        h = Harness(); using var during = new CancellationTokenSource(); h.Http.OnSend = during.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.ReadThread(during.Token));
        h = Harness(); Assert.IsType<CatalogFailure>(await h.Plugin.ReadCatalogAsync(h.CatalogRequest with { Page = 1 }, h.Context)); Assert.Empty(h.Http.Requests);
    }

    [Fact]
    public async Task Live404FallsBackToArchiveJsonAndRewritesArchivedMediaPaths()
    {
        byte[] fixture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dvach-archive-thread.json"));
        var h = Harness();
        var request = new ThreadReadRequest(new SourceThreadId("2ch", "media", "471209"));
        h.Http.Handler = req => req.Url.AbsoluteUri switch
        {
            "https://2ch.hk/media/res/471209.json" => new HostHttpResponse(404, req.Url, new Dictionary<string, string>(), [], null),
            "https://2ch.su/media/arch/res/471209.json" => new HostHttpResponse(200,
                new Uri("https://2ch.su/media/arch/2022-09-23/res/471209.json"), new Dictionary<string, string>(), fixture, h.Validators),
            _ => throw new InvalidOperationException("Unexpected URL: " + req.Url)
        };

        var result = Assert.IsType<ThreadSnapshot>(await h.Plugin.ReadThreadAsync(request, h.Context));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, h.Source));
        var roundtrip = Assert.IsType<ThreadSnapshot>(SdkJson.Deserialize<ThreadReadResult>(SdkJson.Serialize<ThreadReadResult>(result)));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, roundtrip, h.Source));
        Assert.Equal(SourceThreadState.Archived, result.Snapshot.SourceState);
        Assert.Equal("https://2ch.su/media/res/471209.html", result.Snapshot.Url.AbsoluteUri);
        Assert.Equal("Archived media fixture", result.Snapshot.Title);
        Assert.Equal(new[] { "471209", "471210", "471211", "471212" }, result.Snapshot.Posts.Select(p => p.PostId));
        var opFiles = result.Snapshot.Posts[0].Attachments!;
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/src/471209/16639000001230.jpg", opFiles[0].Url!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/thumb/471209/16639000001230s.jpg", opFiles[0].ThumbnailUrl!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/src/471209/16639000001231.mp4", opFiles[1].Url!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/thumb/471209/16639000001231s.jpg", opFiles[1].ThumbnailUrl!.AbsoluteUri);
        var replyFiles = result.Snapshot.Posts[1].Attachments!;
        Assert.Equal("https://2ch.su/stickers/pack0001/stk00001.png", replyFiles[0].Url!.AbsoluteUri);
        Assert.Equal("https://2ch.su/stickers/pack0001/stk00001_thumb.png", replyFiles[0].ThumbnailUrl!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/src/471209/16639000012340.png", replyFiles[1].Url!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2022-09-23/thumb/471209/16639000012340s.jpg", replyFiles[1].ThumbnailUrl!.AbsoluteUri);
        Assert.Null(result.Snapshot.Posts[2].Attachments);
        Assert.Empty(result.Snapshot.Posts[3].Attachments!);
        Assert.Equal(new[] { "https://2ch.hk/media/res/471209.json", "https://2ch.su/media/arch/res/471209.json" },
            h.Http.Requests.Select(r => r.Url.AbsoluteUri));
    }

    [Fact]
    public async Task Legacy2016ArchiveRelativeSrcPathsRewriteToDatedArchiveOriginals()
    {
        byte[] fixture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dvach-archive-legacy-thread.json"));
        var h = Harness();
        var request = new ThreadReadRequest(new SourceThreadId("2ch", "media", "2239"));
        h.Http.Handler = req => req.Url.AbsoluteUri.Contains("/arch/", StringComparison.Ordinal)
            ? new HostHttpResponse(200, new Uri("https://2ch.su/media/arch/2016-08-14/res/2239.json"), new Dictionary<string, string>(), fixture, null)
            : new HostHttpResponse(404, req.Url, new Dictionary<string, string>(), [], null);

        var result = Assert.IsType<ThreadSnapshot>(await h.Plugin.ReadThreadAsync(request, h.Context));
        Assert.Empty(SdkValidation.ValidateThreadResult(request, result, h.Source));
        Assert.Equal(SourceThreadState.Archived, result.Snapshot.SourceState);
        var file = Assert.Single(result.Snapshot.Posts[0].Attachments!);
        Assert.Equal("https://2ch.su/media/arch/2016-08-14/src/2239/1355677722606.gif", file.Url!.AbsoluteUri);
        Assert.Equal("https://2ch.su/media/arch/2016-08-14/thumb/2239/1355677722606s.jpg", file.ThumbnailUrl!.AbsoluteUri);
        Assert.Equal("legacy.gif", file.OriginalFileName);
    }

    [Fact]
    public async Task ArchiveFallbackReportsAbsenceOnlyOnValidatedArchive404AndPreservesErrors()
    {
        var request = new ThreadReadRequest(new SourceThreadId("2ch", "media", "471209"));

        // Dated 404 from archive endpoint is a real ThreadNotFound.
        var missing = Harness();
        missing.Http.Handler = req => req.Url.AbsoluteUri.Contains("/arch/", StringComparison.Ordinal)
            ? new HostHttpResponse(404, new Uri("https://2ch.su/media/arch/2026-12-05/res/471209.json"), new Dictionary<string, string>(), [], null)
            : new HostHttpResponse(404, req.Url, new Dictionary<string, string>(), [], null);
        Assert.IsType<ThreadNotFound>(await missing.Plugin.ReadThreadAsync(request, missing.Context));

        // 503 on archive endpoint stays a ThreadFailure, never a false 404.
        var unavailable = Harness();
        unavailable.Http.Handler = req => req.Url.AbsoluteUri.Contains("/arch/", StringComparison.Ordinal)
            ? new HostHttpResponse(503, new Uri("https://2ch.su/media/arch/2022-09-23/res/471209.json"), new Dictionary<string, string>(), [], null)
            : new HostHttpResponse(404, req.Url, new Dictionary<string, string>(), [], null);
        Assert.IsType<ThreadFailure>(await unavailable.Plugin.ReadThreadAsync(request, unavailable.Context));

        // Foreign or wrong-thread archive redirect fails closed instead of becoming 404.
        var wrongThread = Harness();
        wrongThread.Http.Handler = req => req.Url.AbsoluteUri.Contains("/arch/", StringComparison.Ordinal)
            ? new HostHttpResponse(404, new Uri("https://2ch.su/media/arch/2022-09-23/res/999999.json"), new Dictionary<string, string>(), [], null)
            : new HostHttpResponse(404, req.Url, new Dictionary<string, string>(), [], null);
        Assert.Equal("unexpected_endpoint", Assert.IsType<ThreadFailure>(await wrongThread.Plugin.ReadThreadAsync(request, wrongThread.Context)).Failure.Code);

        // Live endpoint redirecting straight to archive JSON parses as archived in one request.
        byte[] fixture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dvach-archive-thread.json"));
        var directRedirect = Harness();
        directRedirect.Http.Handler = _ => new HostHttpResponse(200, new Uri("https://2ch.su/media/arch/2022-09-23/res/471209.json"),
            new Dictionary<string, string>(), fixture, null);
        var archived = Assert.IsType<ThreadSnapshot>(await directRedirect.Plugin.ReadThreadAsync(request, directRedirect.Context));
        Assert.Equal(SourceThreadState.Archived, archived.Snapshot.SourceState);
        Assert.Single(directRedirect.Http.Requests);
    }
}
