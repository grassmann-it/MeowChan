using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.OfficialSources.Szurubooru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Storage;

namespace MeowChan.PluginRuntime.Tests;

public sealed class SzurubooruSourceTests
{
    private const string Origin = "https://booru.example/";
    private const string Original = Origin + "data/posts/42_4567890123456789.png";
    private const string Preview = Origin + "data/generated-thumbnails/42_4567890123456789.jpg";
    private static readonly SzurubooruPlugin Plugin = new(Origin);
    private static readonly SourceDescription Source = Plugin.Describe().Sources.Single();

    [Theory]
    [InlineData("")]
    [InlineData("http://booru.example/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://booru.example:80/")]
    [InlineData("https://booru.example:8443/")]
    [InlineData("https://booru.example:0443/")]
    [InlineData("https://booru.example:/")]
    [InlineData("https://user@booru.example/")]
    [InlineData("https://booru.example/api/")]
    [InlineData("https://booru.example:443/api/")]
    [InlineData("https://booru.example/?key=value")]
    public void TemplateWithoutAnAdmissibleOriginExposesNoCapability(string origin)
    {
        PluginDescription description = (origin.Length == 0 ? new SzurubooruPlugin() : new SzurubooruPlugin(origin)).Describe();
        Assert.Empty(SdkValidation.ValidateDescription(description));
        Assert.Equal(PluginDeclarationStatus.Blocked, description.DeclarationStatus);
        Assert.Empty(description.Sources);
        Assert.Empty(description.Filters);
    }

    [Theory]
    [InlineData(Origin)]
    [InlineData("HTTPS://BOORU.EXAMPLE")]
    [InlineData("https://booru.example:443/")]
    [InlineData("HTTPS://BOORU.EXAMPLE:443")]
    public void SelectedInstanceHasItsOwnIdentityAndExactlyTheDeclaredCapabilities(string origin)
    {
        PluginDescription description = new SzurubooruPlugin(origin).Describe();
        Assert.Empty(SdkValidation.ValidateDescription(description));
        Assert.Equal(PluginDeclarationStatus.Available, description.DeclarationStatus);
        SourceDescription source = Assert.Single(description.Sources);
        Assert.Equal(Origin, source.BaseUri.AbsoluteUri);
        Assert.Equal("szurubooru.booru.example", source.SourceId);
        Assert.NotEqual(source.SourceId, new SzurubooruPlugin("https://other.example/").Describe().Sources.Single().SourceId);
        Assert.Equal(SourceCapabilities.PostSearch | SourceCapabilities.Previews | SourceCapabilities.OriginalMedia, source.Capabilities);
        Assert.Empty(source.Routes);
        Assert.Null(source.Account);
        Assert.Null(source.BooruProfile!.Query.BeforeCursorPrefix);
        Assert.Equal(PostOrderKind.StableOrdinal, source.PostOrder);
        Assert.Equal(new HttpHostDeclaration("booru.example", HttpHostPurpose.Metadata | HttpHostPurpose.PreviewMedia | HttpHostPurpose.OriginalMedia),
            Assert.Single(source.HttpHosts));
        Assert.Equal(Origin + "post/42", BooruPostInput.CanonicalUrl(source.SourceId, "42"));
        Assert.Equal("42", BooruPostInput.ReadId(source.SourceId, Origin + "post/42"));
        Assert.Null(BooruPostInput.ReadId(source.SourceId, "https://other.example/post/42"));
    }

    [Fact]
    public async Task NumberedSearchBindsTheExactRecordOffsetAndAppliesContentRules()
    {
        using FixtureTransport transport = new("search.json");
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruHostHttp http = new(client, new RequestPolicyState(), [Source]);
        BooruHostServices services = new(new NoInner(), http);
        BooruSearchService search = new(services);
        await using InProcessDanbooruWorker worker = new(Plugin, services);
        BooruSearchRequest operation = new(Source.SourceId, "cat -dog", 2, 2);
        HostHttpRequest wrongOffset = new(Source.SourceId, HostHttpMethod.Get,
            new Uri(Origin + "api/posts/?query=cat%20-dog&offset=1&limit=2"));
        Assert.Null(BooruEndpointPolicy.Bind(wrongOffset, Source, operation));
        Assert.Null(BooruEndpointPolicy.Bind(wrongOffset with
        {
            Url = new Uri("https://other.example/api/posts/?query=cat%20-dog&offset=2&limit=2")
        }, Source, operation));
        Assert.IsType<BooruSearchFailure>(await search.SearchAsync(worker, Source.SourceId, "sort:random", 1));
        Assert.Empty(transport.Requests);

        BooruSearchSnapshot result = Assert.IsType<BooruSearchSnapshot>(
            await search.SearchAsync(worker, Source.SourceId, operation.Query, operation.Page, operation.Limit, default));

        Assert.Equal(Origin + "api/posts/?query=cat%20-dog&offset=2&limit=2", Assert.Single(transport.Requests));
        Assert.True(result.Page.IsEnd);
        Assert.Null(result.Page.NextBeforePostId);
        Assert.Equal(new[] { "42", "41" }, result.Page.Posts.Select(post => post.Id.PostId));
        BooruPostClaim safe = BooruClaimMapper.Map(result.Page.Posts[0], Source.SourceId);
        BooruPostClaim sketchy = BooruClaimMapper.Map(result.Page.Posts[1], Source.SourceId);
        BooruContentFilter safeOnly = new(1, new(BooruPostClaimRating.General, "", []));
        Assert.True(safeOnly.Evaluate(safe).IsAllowed);
        Assert.Equal(BooruContentReason.AboveRatingCeiling, safeOnly.Evaluate(sketchy).Reason);
        Assert.Equal(BooruContentReason.UnknownRating, safeOnly.Evaluate(safe with { RawRating = null }).Reason);
        Assert.Equal(BooruContentReason.UnknownRating, safeOnly.Evaluate(safe with { RawRating = "unsafe" }).Reason);
        BooruContentFilter blacklist = new(2, new(BooruPostClaimRating.Explicit, "", [new(Source.SourceId, "default", "kitten")]));
        Assert.Equal(BooruContentReason.Blacklisted, blacklist.Evaluate(safe).Reason);
        Assert.Null(Assert.Single(sketchy.Media).Url);
    }

    [Theory]
    [InlineData("""{"id":42,"safety":"safe"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","thumbnailUrl":"/thumb.jpg"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":false}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.png","fileSize":69,"type":"image"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.png","checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f","type":"image"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.png","fileSize":69,"checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.png","fileSize":69,"checksumMD5":null,"type":"image"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.png","fileSize":0,"checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f","type":"image"}""", false)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":null}""", true)]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.swf","fileSize":69,"checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f","type":"flash"}""", true)]
    public async Task PartialPostOnlyReportsMissingOriginalWhenTheSourceProvidesItsField(string body, bool mediaKnown)
    {
        using FixtureTransport transport = new(json: body);
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruHostHttp http = new(client, new RequestPolicyState(), [Source]);
        BooruHostServices services = new(new NoInner(), http);
        BooruSearchService search = new(services);
        await using InProcessDanbooruWorker worker = new(Plugin, services);

        BooruPostSnapshot result = Assert.IsType<BooruPostSnapshot>(await search.ReadPostAsync(worker, new(Source.SourceId, "42")));
        BooruPostClaim claim = BooruClaimMapper.Map(result.Post, Source.SourceId);
        Assert.Equal(BooruPostClaimRating.General, claim.Rating);
        Assert.Equal(mediaKnown, claim.Fields.HasFlag(BooruPostClaimPresence.Media));
        if (mediaKnown) Assert.Null(Assert.Single(claim.Media, media => media.Role == BooruPostClaimMediaRole.Original).Url);
        else Assert.Null(result.Post.Media);
    }

    [Theory]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42_4567890123456789.png","fileSize":69,"type":"image"}""")]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42_4567890123456789.png","checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f","type":"image"}""")]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42_4567890123456789.png","fileSize":69,"checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f"}""")]
    public async Task PartialVerificationResponsePreservesPendingOriginalAndBlocksUnverifiedAdmission(string partialJson)
    {
        byte[] bytes = Convert.FromBase64String(Fixture("original.png.base64"));
        using FixtureTransport fullTransport = new("post.json", original: bytes);
        using HttpClient fullClient = new(fullTransport, disposeHandler: false);
        B9Clock clock = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        RequestPolicyState policy = new(clock);
        using BooruHostHttp fullHttp = new(fullClient, policy, [Source]);
        BooruHostServices fullServices = new(new NoInner(), fullHttp);
        BooruSearchService fullSearch = new(fullServices);
        await using InProcessDanbooruWorker fullWorker = new(Plugin, fullServices);

        BooruPostSnapshot fullResult = Assert.IsType<BooruPostSnapshot>(await fullSearch.ReadPostAsync(fullWorker, new(Source.SourceId, "42")));
        BooruPostClaim fullClaim = BooruClaimMapper.Map(fullResult.Post, Source.SourceId);

        using FixtureTransport partialTransport = new(json: partialJson);
        using HttpClient partialClient = new(partialTransport, disposeHandler: false);
        using BooruHostHttp partialHttp = new(partialClient, new RequestPolicyState(clock), [Source]);
        BooruHostServices partialServices = new(new NoInner(), partialHttp);
        BooruSearchService partialSearch = new(partialServices);
        await using InProcessDanbooruWorker partialWorker = new(Plugin, partialServices);

        BooruPostSnapshot partialResult = Assert.IsType<BooruPostSnapshot>(await partialSearch.ReadPostAsync(partialWorker, new(Source.SourceId, "42")));
        BooruPostClaim partialClaim = BooruClaimMapper.Map(partialResult.Post, Source.SourceId);
        Assert.False(partialResult.Post.Fields.HasFlag(BooruFieldPresence.Media));

        using HttpClient guarded = BooruOriginalRequestGuard.CreateClient(fullClient);
        using HttpClient mediaClient = PluginOriginalMediaHttp.CreateClient(guarded, Source, policy, null,
            (request, token) => fullHttp.SendMediaAsync(Source, request.RequestUri!,
                () => guarded.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), waitForCooldown: true, token));
        DirectoryInfo temp = Directory.CreateTempSubdirectory("meowchan-szurubooru-partial-");
        try
        {
            string profile = Directory.CreateDirectory(Path.Combine(temp.FullName, "profile")).FullName;
            string mediaRoot = Path.Combine(temp.FullName, "media");
            using ProfileLease lease = ProfileLease.Acquire(profile);
            BooruCatalogStore catalog = new(profile, lease);
            catalog.Read();
            await using DownloadQueue queue = new(1, 1L << 30);
            try
            {
                queue.ConfigureWorkState(new WorkStateStore(profile, lease));
                lease.Admission.CompleteStartup();
                await queue.SetPausedAsync(true);
                BooruContentFilter content = new(1, new(BooruPostClaimRating.General, "", []));
                BooruOriginalQueue originals = new(queue, catalog, mediaRoot, mediaClient,
                    ["booru.example"], timeProvider: clock, sourceId: Source.SourceId, allowsContent: post => content.Evaluate(post).IsAllowed);

                // Unverified partial response alone cannot plan an original download.
                Assert.False(originals.CanPlanOriginal(partialClaim));

                // Admitting the full response queues it with a durable output root while paused.
                clock.Advance(TimeSpan.FromSeconds(2));
                BooruOriginalAdmission admission = await originals.AdmitAsync(fullClaim, BooruFindingKind.OneShot);
                Assert.Equal(BooruOriginalAdmissionStatus.Queued, admission.Status);
                BooruPostRecord accepted = Assert.Single(catalog.Read().Posts);
                Assert.Equal(BooruOriginalIntent.Requested, accepted.OriginalIntent);
                Assert.NotNull(accepted.OriginalOutputRoot);

                // Observing the partial response merges without erasing media or withdrawing the pending original.
                clock.Advance(TimeSpan.FromSeconds(2));
                catalog.UpsertPost(partialClaim, clock.GetUtcNow());
                BooruPostRecord afterPartial = Assert.Single(catalog.Read().Posts);
                Assert.Equal(BooruOriginalIntent.Requested, afterPartial.OriginalIntent);
                Assert.Equal(accepted.OriginalOutputRoot, afterPartial.OriginalOutputRoot);
                Assert.False(afterPartial.OriginalWasWithdrawn);
                Assert.True(originals.CanPlanOriginal(afterPartial.Post));

                // Resuming completes and links the original cleanly.
                await queue.SetPausedAsync(false);
                BooruOriginalDownloadOutcome outcome = await admission.Completion.WaitAsync(B9Wait.Timeout);
                Assert.Equal(BooruOriginalDownloadState.Linked, outcome.State);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), outcome.Sha256);
            }
            finally { await queue.StopAllAsync().WaitAsync(B9Wait.Timeout); }
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("missing.json", HttpStatusCode.NotFound, null)]
    [InlineData("post.json", HttpStatusCode.NotFound, "http-404")]
    [InlineData("gateway-error.html", HttpStatusCode.NotFound, "http-404")]
    [InlineData("gateway-error.html", (HttpStatusCode)523, "http-523")]
    [InlineData("post.json", HttpStatusCode.Forbidden, "access-denied")]
    [InlineData("post.json", HttpStatusCode.OK, "wrong-post")]
    public async Task SinglePostDistinguishesProviderAbsenceFromAnUnusableResponse(string fixture, HttpStatusCode status, string? code)
    {
        using FixtureTransport transport = new(fixture, status);
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruHostHttp http = new(client, new RequestPolicyState(), [Source]);
        BooruHostServices services = new(new NoInner(), http);
        BooruSearchService search = new(services);
        await using InProcessDanbooruWorker worker = new(Plugin, services);
        BooruPostId id = new(Source.SourceId, "43");

        BooruPostResult result = await search.ReadPostAsync(worker, id);

        Assert.Equal(Origin + "api/post/43", Assert.Single(transport.Requests));
        if (code is null)
        {
            Assert.Equal(new BooruPostNotFound(id, 404), Assert.IsType<BooruPostNotFound>(result));
            return;
        }
        FailureDetail failure = Assert.IsType<BooruPostFailure>(result).Failure;
        Assert.Equal(code, failure.Code);
        if (status != HttpStatusCode.OK) Assert.Equal((int)status, failure.HttpStatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "http-404")]
    [InlineData((HttpStatusCode)523, "http-523")]
    public async Task SearchReturnsTheHttpStatusWhenTheGatewayFails(HttpStatusCode status, string code)
    {
        using FixtureTransport transport = new("gateway-error.html", status);
        using HttpClient client = new(transport, disposeHandler: false);
        using BooruHostHttp http = new(client, new RequestPolicyState(), [Source]);
        BooruHostServices services = new(new NoInner(), http);
        BooruSearchService search = new(services);
        await using InProcessDanbooruWorker worker = new(Plugin, services);

        BooruSearchFailure result = Assert.IsType<BooruSearchFailure>(await search.SearchAsync(worker, Source.SourceId, "cat", 1));

        Assert.Single(transport.Requests);
        Assert.Equal(code, result.Failure.Code);
        Assert.Equal((int)status, result.Failure.HttpStatusCode);
    }

    [Fact]
    public async Task PostFixtureUsesTheApprovedMediaPipelineAndCommitsOnlyTheOriginal()
    {
        byte[] bytes = Convert.FromBase64String(Fixture("original.png.base64"));
        using FixtureTransport transport = new("post.json", original: bytes);
        using HttpClient client = new(transport, disposeHandler: false);
        B9Clock clock = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        RequestPolicyState policy = new(clock);
        using BooruHostHttp http = new(client, policy, [Source]);
        BooruHostServices services = new(new NoInner(), http);
        BooruSearchService search = new(services);
        await using InProcessDanbooruWorker worker = new(Plugin, services);
        BooruPostSnapshot result = Assert.IsType<BooruPostSnapshot>(await search.ReadPostAsync(worker, new(Source.SourceId, "42")));
        BooruPostClaim claim = BooruClaimMapper.Map(result.Post, Source.SourceId);
        Assert.Equal(Origin + "post/42", claim.PostUrl);
        Assert.Equal("https://artist.example/works/42", claim.SourceClaim);
        Assert.Equal(Preview, Assert.Single(claim.Media, media => media.Role == BooruPostClaimMediaRole.Preview).Url);
        Assert.DoesNotContain(claim.Media, media => media.Role == BooruPostClaimMediaRole.Sample);
        Assert.Equal(Origin + "api/post/42", Assert.Single(transport.Requests));

        using HttpClient guarded = BooruOriginalRequestGuard.CreateClient(client);
        using HttpClient mediaClient = PluginOriginalMediaHttp.CreateClient(guarded, Source, policy, null,
            (request, token) => http.SendMediaAsync(Source, request.RequestUri!,
                () => guarded.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token), waitForCooldown: true, token));
        DirectoryInfo temp = Directory.CreateTempSubdirectory("meowchan-szurubooru-");
        try
        {
            string profile = Directory.CreateDirectory(Path.Combine(temp.FullName, "profile")).FullName;
            using ProfileLease lease = ProfileLease.Acquire(profile);
            BooruCatalogStore catalog = new(profile, lease);
            catalog.Read();
            await using DownloadQueue queue = new(1, 1L << 30);
            try
            {
                queue.ConfigureWorkState(new WorkStateStore(profile, lease));
                lease.Admission.CompleteStartup();
                BooruContentFilter content = new(1, new(BooruPostClaimRating.General, "", []));
                BooruOriginalQueue originals = new(queue, catalog, Path.Combine(temp.FullName, "media"), mediaClient,
                    ["booru.example"], timeProvider: clock, sourceId: Source.SourceId, allowsContent: post => content.Evaluate(post).IsAllowed);
                clock.Advance(TimeSpan.FromSeconds(2));
                BooruOriginalAdmission admission = await originals.AdmitAsync(claim, BooruFindingKind.OneShot);
                Assert.Equal(BooruOriginalAdmissionStatus.Queued, admission.Status);
                BooruOriginalDownloadOutcome outcome = await admission.Completion.WaitAsync(B9Wait.Timeout);
                Assert.Equal(BooruOriginalDownloadState.Linked, outcome.State);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), outcome.Sha256);
                Assert.Equal(new[] { Origin + "api/post/42", Original }, transport.Requests);
                BooruPostRecord saved = Assert.Single(catalog.Read().Posts);
                Assert.Equal(claim.SourceClaim, saved.Post.SourceClaim);
                Assert.Equal(outcome.AssetId, saved.LocalAssetId);
                MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(outcome.LocalPath!)!);
                await using Stream file = await manifest.OpenVerifiedReadAsync(outcome.AssetId!);
                using MemoryStream copy = new();
                await file.CopyToAsync(copy);
                Assert.Equal(bytes, copy.ToArray());
            }
            finally { await queue.StopAllAsync().WaitAsync(B9Wait.Timeout); }
        }
        finally { temp.Delete(recursive: true); }
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "szurubooru", name));

    private sealed class FixtureTransport(string fixture = "post.json", HttpStatusCode status = HttpStatusCode.OK, byte[]? original = null,
        string? json = null) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (url == Original && original is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(original) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } } });

            Assert.StartsWith(Origin + "api/", url, StringComparison.Ordinal);
            Assert.Contains(request.Headers.Accept, type => type.MediaType == "application/json");
            string contentType = fixture.EndsWith(".html", StringComparison.Ordinal) ? "text/html" : "application/json";
            return Task.FromResult(new HttpResponseMessage(status)
            { Content = new StringContent(json ?? Fixture(fixture), Encoding.UTF8, contentType) });
        }
    }

    private sealed class NoInner : IPluginHostServices
    {
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The Booru request reached the ordinary plugin HTTP path.");

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            PluginOperationContext operation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The adapter cannot read image bytes.");
    }
}
