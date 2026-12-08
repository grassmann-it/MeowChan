using System.Reflection;
using System.Text;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

public sealed class BooruDapiPostAbsenceTests
{
    [Theory]
    [InlineData("safebooruorg", "safebooru.org", "[]")]
    [InlineData("gelbooru", "gelbooru.com", """{"@attributes":{"limit":1,"offset":0,"count":0}}""")]
    public async Task FailedDapiReadsPreserveTheFindingAndPendingOriginalUntilAbsenceIsConfirmed(
        string sourceId, string host, string emptyDapiResult)
    {
        const string postId = "42";
        BooruPostId id = new(sourceId, postId);
        Uri endpoint = new($"https://{host}/index.php?page=dapi&s=post&q=index&json=1&id={postId}&limit=1");
        IBooruSourcePlugin plugin = LoadPlugin();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(profile.Path, lease);
        BooruPostClaim oldPost = new(sourceId, postId, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General);
        // Seed an existing original request without going through today's DAPI size and MD5 admission.
        BooruPostRecord previous = catalog.RecordObservation(oldPost, DateTimeOffset.UtcNow, BooruFindingKind.Search,
            watcherId: null, query: "scenery", decideIntent: _ => new(BooruOriginalIntent.Requested, profile.Path));
        Assert.NotNull(previous.OriginalOutputRoot);

        await using DownloadQueue downloads = new(1, 1L << 30);
        using RejectMediaRequests mediaHandler = new();
        using HttpClient media = new(mediaHandler, disposeHandler: false);
        SourceDescription source = plugin.Describe().Sources.Single(candidate => candidate.SourceId == sourceId);
        IEnumerable<string> mediaHosts = source.HttpHosts.Where(declaration => declaration.Purpose.HasFlag(HttpHostPurpose.OriginalMedia))
            .Select(declaration => declaration.Host);
        BooruOriginalQueue originals = new(downloads, catalog, profile.Path, media, mediaHosts, sourceId: sourceId);
        using BooruOriginalQueuePort queue = new(originals, catalog, sourceId);

        HostHttpResponse Response(int status, string body, string contentType) =>
            new(status, endpoint, new Dictionary<string, string> { ["Content-Type"] = contentType }, Encoding.UTF8.GetBytes(body));

        Task<BooruCallResult<BooruPostView>> Observe(HostHttpResult response)
        {
            IBooruSearchPort search = new DapiPostPort(plugin, sourceId, response);
            return search.ReadObservedPostAsync(postId, queue, default);
        }

        foreach (var (response, expectedStatus, code) in new (HostHttpResult, BooruCallStatus, string)[]
        {
            (Response(404, "<html><title>404 Not Found</title></html>", "text/html"), BooruCallStatus.Failed, "http-404"),
            (Response(404, "", "text/plain"), BooruCallStatus.Failed, "http-404"),
            (new HostHttpFailure(new("http-network", "The host could not verify the response.", 404)),
                BooruCallStatus.Failed, "http-404"),
            (Response(401, "", "text/plain"), BooruCallStatus.Denied, "access-denied"),
            (new HostHttpFailure(new("browser-challenge", "The host detected a marked challenge.")),
                BooruCallStatus.Failed, "browser-challenge")
        })
        {
            var failure = await Observe(response);
            Assert.Equal(expectedStatus, failure.Status);
            Assert.Equal(code, failure.Code);
            Assert.Null(failure.ConfirmedMissingPost);

            var retained = Assert.IsType<BooruPostRecord>(catalog.TryGetPost(oldPost.Identity));
            Assert.Equal(Assert.Single(previous.Findings), Assert.Single(retained.Findings));
            Assert.Equal(BooruOriginalIntent.Requested, retained.OriginalIntent);
            Assert.Equal(previous.OriginalOutputRoot, retained.OriginalOutputRoot);
            Assert.False(retained.OriginalWasWithdrawn);
        }

        var absent = await Observe(Response(200, emptyDapiResult, "application/json"));
        Assert.Equal(BooruCallStatus.NotFound, absent.Status);
        Assert.NotNull(absent.ConfirmedMissingPost);
        Assert.Equal(id, absent.ConfirmedMissingPost.Value.Post);
        var withdrawn = Assert.IsType<BooruPostRecord>(catalog.TryGetPost(oldPost.Identity));
        Assert.Equal(BooruOriginalIntent.Unavailable, withdrawn.OriginalIntent);
        Assert.True(withdrawn.OriginalWasWithdrawn);
    }

    private static IBooruSourcePlugin LoadPlugin()
    {
        string path = Path.Combine(ProcessEntry.PayloadDirectory(), "plugins", "assemblies", "MeowChan.Plugin.Gelbooru02.dll");
        Type type = Assembly.LoadFrom(path).GetType("MeowChan.OfficialSources.Gelbooru02.Gelbooru02Plugin", throwOnError: true)!;
        return Assert.IsAssignableFrom<IBooruSourcePlugin>(Activator.CreateInstance(type));
    }

    private sealed class RejectMediaRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class DapiPostPort(IBooruSourcePlugin plugin, string sourceId, HostHttpResult response)
        : IBooruSearchPort, IHostHttp, IImageAssetReader, IPluginResources, IPluginLog
    {
        public string ProviderId => sourceId;
        public string ProviderName => sourceId;

        public Task<BooruCallResult<BooruResultPage>> SearchAsync(string canonicalQuery, int page, int limit,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public async Task<BooruCallResult<BooruPostView>> ReadPostAsync(string postId, CancellationToken cancellationToken)
        {
            PluginCallContext context = new(new("test", new("1", []), new Dictionary<string, SettingsSnapshot>()),
                this, this, this, this);
            return BooruSdkMapper.Map(await plugin.ReadPostAsync(new(new(sourceId, postId)), context, cancellationToken));
        }

        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(response);
        }

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public string? ResolvePath(string logicalName) => throw new NotSupportedException();
        public void Write(PluginLogLevel level, string message) { }
    }
}
