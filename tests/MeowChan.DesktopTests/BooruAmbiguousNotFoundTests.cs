using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Downloader;
using MeowChan.OfficialSources.Szurubooru;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class BooruAmbiguousNotFoundTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly byte[] Image = [0xff, 0xd8, 0xff, 1, 2, 3, 4];

    [Theory]
    [InlineData("danbooru", "cdn.donmai.us")]
    [InlineData("e621", "static1.e621.net")]
    [InlineData("derpibooru", "derpicdn.net")]
    public async Task AmbiguousHttp404PreservesPendingOriginalWhileConfirmedAbsenceWithdrawsIt(string sourceId, string mediaHost)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        BooruCatalogStore catalog = new(root.Path, lease);
        catalog.Read();
        await using DownloadQueue queue = new(1, 1L << 30);
        try
        {
            queue.ConfigureWorkState(new WorkStateStore(root.Path, lease));
            lease.Admission.CompleteStartup();
            await queue.SetPausedAsync(true);
            using StubImageHandler handler = new();
            using HttpClient client = new(handler, disposeHandler: false);
            string mediaRoot = Path.Combine(root.Path, "media");
            Directory.CreateDirectory(mediaRoot);
            BooruOriginalQueue originals = new(queue, catalog, mediaRoot, client, [mediaHost], sourceId: sourceId);
            using BooruOriginalQueuePort queuePort = new(originals, catalog, sourceId);
            BooruPostKey key = BooruPostKey.FromLegacy(sourceId, "42");
            string postHost = sourceId == "danbooru" ? "danbooru.donmai.us" : mediaHost;
            BooruPost full = new(new(sourceId, "42"), BooruFieldPresence.Media | BooruFieldPresence.Rating,
                new($"https://{postHost}/posts/42"), Rating: BooruRating.General, RawRating: "g",
                Media: [new(BooruMediaRole.Original, new($"https://{mediaHost}/data/42.jpg"), ".jpg",
                    Image.Length, 10, 10, Convert.ToBase64String(MD5.HashData(Image)))]);

            BooruLoadResult admitted = await queuePort.LoadOriginalAsync(BooruPostView.From(full), BooruLoadOrigin.OneShot, null, default);
            Assert.Equal(BooruLoadStatus.Queued, admitted.Status);
            BooruPostRecord accepted = Assert.Single(catalog.Read().Posts);
            Assert.Equal(BooruOriginalIntent.Requested, accepted.OriginalIntent);
            Assert.NotNull(accepted.OriginalOutputRoot);

            StubSearchPort searchPort = new(sourceId)
            {
                Next = BooruSdkMapper.Map(new BooruPostFailure(full.Id, new FailureDetail("http-404", "HTTP 404", 404)))
            };
            BooruCallResult<BooruPostView> ambiguous = await ((IBooruSearchPort)searchPort).ReadObservedPostAsync("42", queuePort, default);
            Assert.Equal(BooruCallStatus.Failed, ambiguous.Status);
            Assert.Equal("http-404", ambiguous.Code);
            Assert.Null(ambiguous.ConfirmedMissingPost);

            BooruPostRecord afterAmbiguous = catalog.TryGetPost(key)!;
            Assert.Equal(BooruOriginalIntent.Requested, afterAmbiguous.OriginalIntent);
            Assert.Equal(accepted.OriginalOutputRoot, afterAmbiguous.OriginalOutputRoot);
            Assert.False(afterAmbiguous.OriginalWasWithdrawn);

            searchPort.Next = BooruSdkMapper.Map(new BooruPostNotFound(full.Id, 404));
            BooruCallResult<BooruPostView> confirmed = await ((IBooruSearchPort)searchPort).ReadObservedPostAsync("42", queuePort, default);
            Assert.Equal(BooruCallStatus.NotFound, confirmed.Status);
            Assert.NotNull(confirmed.ConfirmedMissingPost);
            Assert.Equal(full.Id, confirmed.ConfirmedMissingPost.Value.Post);
            Assert.True(confirmed.ConfirmedMissingPost.Value.ObservationStamp > 0);

            BooruPostRecord afterConfirmed = catalog.TryGetPost(key)!;
            Assert.Equal(BooruOriginalIntent.Unavailable, afterConfirmed.OriginalIntent);
            Assert.True(afterConfirmed.OriginalWasWithdrawn);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
        }
    }

    [Theory]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.jpg","fileSize":7,"type":"image"}""")]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.jpg","checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f","type":"image"}""")]
    [InlineData("""{"id":42,"safety":"safe","contentUrl":"data/posts/42.jpg","fileSize":7,"checksumMD5":"b71b55d0ea995aaf79bfde695b65e88f"}""")]
    public async Task SzurubooruPartialResponseNeverTriggersDesktopWithdrawal(string partialJson)
    {
        const string origin = "https://booru.example/";
        SzurubooruPlugin plugin = new(origin);
        SourceDescription source = Assert.Single(plugin.Describe().Sources);
        BooruPostId postId = new(source.SourceId, "42");
        string md5Hex = Convert.ToHexStringLower(MD5.HashData(Image));
        string fullJson = $$"""{"id":42,"safety":"safe","contentUrl":"data/posts/42.jpg","fileSize":{{Image.Length}},"checksumMD5":"{{md5Hex}}","type":"image"}""";

        BooruPostSnapshot fullSnap = Assert.IsType<BooruPostSnapshot>(
            await plugin.ReadPostAsync(new(postId), new StubPluginHttp(fullJson).Context));
        BooruPostSnapshot partialSnap = Assert.IsType<BooruPostSnapshot>(
            await plugin.ReadPostAsync(new(postId), new StubPluginHttp(partialJson).Context));

        BooruPostView partialView = BooruPostView.From(partialSnap.Post);
        Assert.False(partialView.WithdrawsOriginal);
        Assert.Equal(BooruOriginalAccess.NotOffered, partialView.OriginalAccess);

        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        BooruCatalogStore catalog = new(root.Path, lease);
        catalog.Read();
        await using DownloadQueue queue = new(1, 1L << 30);
        try
        {
            queue.ConfigureWorkState(new WorkStateStore(root.Path, lease));
            lease.Admission.CompleteStartup();
            await queue.SetPausedAsync(true);
            using StubImageHandler handler = new();
            using HttpClient client = new(handler, disposeHandler: false);
            string mediaRoot = Path.Combine(root.Path, "media");
            Directory.CreateDirectory(mediaRoot);
            BooruOriginalQueue originals = new(queue, catalog, mediaRoot, client, ["booru.example"], sourceId: source.SourceId);
            using BooruOriginalQueuePort queuePort = new(originals, catalog, source.SourceId);

            Assert.Equal(BooruLoadStatus.Queued,
                (await queuePort.LoadOriginalAsync(BooruPostView.From(fullSnap.Post), BooruLoadOrigin.OneShot, null, default)).Status);
            BooruPostRecord accepted = Assert.Single(catalog.Read().Posts);
            Assert.NotNull(accepted.OriginalOutputRoot);

            IBooruSearchPort search = new StubSearchPort(source.SourceId) { Next = BooruSdkMapper.Map(partialSnap) };
            var observed = await search.ReadObservedPostAsync("42", queuePort, default);
            Assert.Equal(BooruCallStatus.Ok, observed.Status);
            BooruPostRecord afterPartial = Assert.Single(catalog.Read().Posts);
            Assert.Equal(BooruOriginalIntent.Requested, afterPartial.OriginalIntent);
            Assert.Equal(accepted.OriginalOutputRoot, afterPartial.OriginalOutputRoot);
            Assert.False(afterPartial.OriginalWasWithdrawn);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
        }
    }

    [Fact]
    public async Task ReadObservedPostHoldsPageEvidenceDuringObservation()
    {
        BooruPost post = new(new("danbooru", "42"), BooruFieldPresence.Rating,
            new("https://danbooru.donmai.us/posts/42"), Rating: BooruRating.Explicit, RawRating: "e");
        StubSearchPort searchPort = new("danbooru")
        {
            Next = BooruCallResult<BooruPostView>.Ok(BooruPostView.From(post))
        };
        TrackingHoldQueuePort queuePort = new();

        BooruCallResult<BooruPostView> observed = await ((IBooruSearchPort)searchPort).ReadObservedPostAsync("42", queuePort, default);
        Assert.Equal(BooruCallStatus.Ok, observed.Status);
        Assert.True(queuePort.HeldDuringObserve);
        Assert.Equal(0, queuePort.ActiveHolds);
    }

    [Fact]
    public async Task RetryOriginalAdmitsDirectlyWhenFirstAttemptFailedBeforeStoringPost()
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        BooruCatalogStore catalog = new(root.Path, lease);
        catalog.Read();
        await using DownloadQueue queue = new(1, 1L << 30);
        try
        {
            queue.ConfigureWorkState(new WorkStateStore(root.Path, lease));
            lease.Admission.CompleteStartup();
            await queue.SetPausedAsync(true);
            using StubImageHandler handler = new();
            using HttpClient client = new(handler, disposeHandler: false);
            string mediaRoot = Path.Combine(root.Path, "media");
            Directory.CreateDirectory(mediaRoot);
            BooruOriginalQueue originals = new(queue, catalog, mediaRoot, client);
            using BooruOriginalQueuePort queuePort = new(originals, catalog, "danbooru");
            BooruPost full = new(new("danbooru", "42"), BooruFieldPresence.Media | BooruFieldPresence.Rating,
                new("https://danbooru.donmai.us/posts/42"), Rating: BooruRating.General, RawRating: "g",
                Media: [new(BooruMediaRole.Original, new("https://cdn.donmai.us/data/42.jpg"), ".jpg",
                    Image.Length, 10, 10, Convert.ToBase64String(MD5.HashData(Image)))]);
            BooruPostView view = BooruPostView.From(full);

            // Post 42 has no catalog record yet (simulating an earlier failed/offline initial LoadOriginalAsync).
            Assert.Null(catalog.TryGetPost(view.Identity));
            BooruLoadResult retried = await ((IBooruQueuePort)queuePort).RetryOriginalAsync(view, BooruLoadOrigin.Search, "cat", default);
            Assert.Equal(BooruLoadStatus.Queued, retried.Status);
            Assert.Equal(BooruOriginalIntent.Requested, catalog.TryGetPost(view.Identity)!.OriginalIntent);

            // After cancelling the now-stored post, RetryOriginalAsync re-admits the stored claim cleanly.
            Assert.True(await queuePort.CancelOriginalAsync("42", default));
            Assert.Equal(BooruOriginalIntent.Cancelled, catalog.TryGetPost(view.Identity)!.OriginalIntent);
            BooruLoadResult retriedStored = await ((IBooruQueuePort)queuePort).RetryOriginalAsync(view, BooruLoadOrigin.Search, "cat", default);
            Assert.Equal(BooruLoadStatus.Queued, retriedStored.Status);
            Assert.Equal(BooruOriginalIntent.Requested, catalog.TryGetPost(view.Identity)!.OriginalIntent);
        }
        finally
        {
            await queue.StopAllAsync().WaitAsync(Deadline);
        }
    }

    private sealed class TrackingHoldQueuePort : IBooruQueuePort
    {
        public event Action? LocalStatesChanged { add { } remove { } }
        internal int ActiveHolds { get; private set; }
        internal bool HeldDuringObserve { get; private set; }

        public IDisposable HoldObservedPage(IReadOnlyList<BooruPostView> posts)
        {
            Assert.Single(posts);
            ActiveHolds++;
            return new HoldScope(this);
        }

        public Task<string?> ObservePostAsync(BooruPostView post, CancellationToken cancellationToken)
        {
            HeldDuringObserve = ActiveHolds > 0;
            return Task.FromResult<string?>(null);
        }

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(
            IReadOnlyList<string> postIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private sealed class HoldScope(TrackingHoldQueuePort owner) : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                owner.ActiveHolds--;
            }
        }
    }

    private sealed class StubSearchPort(string providerId) : IBooruSearchPort
    {
        public string ProviderId { get; } = providerId;
        public string ProviderName => ProviderId;
        public bool IsAvailable => true;
        internal BooruCallResult<BooruPostView>? Next { get; set; }

        public Task<BooruCallResult<BooruResultPage>> SearchAsync(string canonicalQuery, int page, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<BooruCallResult<BooruPostView>> ReadPostAsync(string postId, CancellationToken cancellationToken) =>
            Task.FromResult(Next ?? throw new InvalidOperationException());
    }

    private sealed class StubImageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ByteArrayContent? content = new(Image);
            try
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                HttpResponseMessage response = new(HttpStatusCode.OK) { Content = content };
                content = null;
                return Task.FromResult(response);
            }
            finally { content?.Dispose(); }
        }
    }

    private sealed class StubPluginHttp(string body) : IHostHttp, IImageAssetReader, IPluginResources, IPluginLog
    {
        internal PluginCallContext Context => new(new("test", new("1", []), new Dictionary<string, SettingsSnapshot>()),
            this, this, this, this);

        public Task<HostHttpResult> SendAsync(HostHttpRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<HostHttpResult>(new HostHttpResponse(200, request.Url,
                new Dictionary<string, string> { ["Content-Type"] = "application/json" }, Encoding.UTF8.GetBytes(body)));

        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public string? ResolvePath(string logicalName) => null;
        public void Write(PluginLogLevel level, string message) { }
    }
}
