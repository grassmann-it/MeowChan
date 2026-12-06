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
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

public sealed class BooruAmbiguousNotFoundTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly byte[] Image = [0xff, 0xd8, 0xff, 1, 2, 3, 4];

    [Theory]
    [InlineData("""{"id":42,"rating":"g","tag_count":1,"tag_string_meta":""}""")]
    [InlineData("""{"id":42,"rating":"g","tag_count":2,"tag_string_general":"ordinary","tag_string":"ordinary"}""")]
    [InlineData("""{"id":42,"rating":"g","tag_count":1}""")]
    [InlineData("""{"id":42,"rating":"g","tag_count_general":1,"tag_string_meta":""}""")]
    [InlineData("""{"id":42,"rating":"g","tag_count_artist":1,"tag_count_character":1,"tag_string":"ordinary"}""")]
    [InlineData("""{"id":42,"rating":"g","tag_count_meta":2,"tag_string_general":"a b","tag_string_meta":"c"}""")]
    public async Task IncompleteDanbooruTagsCannotClearAStoredBlacklistBlock(string partialJson)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(root.Path, lease);
        BooruPostClaim old = new("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g", Tags: [new("excluded_tag", BooruPostClaimTagCategory.General)]);
        catalog.UpsertPost(old, DateTimeOffset.UnixEpoch);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "excluded_tag", []));
        BooruCatalogSnapshot View() => catalog.Read() with { PresentationFilter = filter };
        Assert.Null(View().VisiblePost(old.Identity));

        BlockingObservationPort queue = new(catalog);
        queue.Resume.TrySetResult();
        StubSearchPort search = new("danbooru");
        async Task<BooruCallResult<BooruPostView>> Observe(string json)
        {
            search.Next = BooruSdkMapper.Map(await DanbooruTestPlugin.Plugin.ReadPostAsync(
                new(new("danbooru", "42")), new StubPluginHttp(json).Context));
            return await ((IBooruSearchPort)search).ReadObservedPostAsync("42", queue, default);
        }

        var partial = await Observe(partialJson);
        Assert.Null(View().VisiblePost(old.Identity));
        var stored = catalog.TryGetPost(old.Identity)!.Post;
        Assert.Equal("excluded_tag", Assert.Single(stored.Tags).Name);
        Assert.True(stored.TagsIncomplete);
        Assert.Equal(BooruContentReason.InsufficientMetadata, filter.Evaluate(stored).Reason);
        Assert.True(new BooruContentFilter(1, new(BooruPostClaimRating.General, "", [])).Evaluate(stored).IsAllowed);
        Assert.Equal(BooruCallStatus.Ok, partial.Status);

        Assert.Equal(BooruCallStatus.Ok, (await Observe("""{"id":42,"rating":"g","tag_count":0,"tag_string":""}""")).Status);
        var complete = Assert.IsType<BooruPostRecord>(View().VisiblePost(old.Identity)).Post;
        Assert.False(complete.TagsIncomplete);
        Assert.Empty(complete.Tags);
    }

    [Theory]
    [InlineData("""{"id":42,"rating":"e","tag_count":1,"tag_string":""}""")]
    [InlineData("""{"id":42,"rating":"e","tag_count_general":"invalid","tag_string":""}""")]
    public async Task BadDanbooruTagCountDoesNotDiscardRestrictiveRating(string json)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(root.Path, lease);
        var old = new BooruPostClaim("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General);
        catalog.UpsertPost(old, DateTimeOffset.UnixEpoch);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "", []));
        BooruCatalogSnapshot View() => catalog.Read() with { PresentationFilter = filter };
        Assert.NotNull(View().VisiblePost(old.Identity));

        await using DownloadQueue downloads = new(1, 1L << 30);
        BooruOriginalQueue queue = new(downloads, catalog, root.Path, allowsContent: claim => filter.Evaluate(claim).IsAllowed);
        using BooruOriginalQueuePort port = new(queue, catalog, "danbooru");
        IBooruSearchPort search = new StubSearchPort("danbooru")
        {
            Next = BooruSdkMapper.Map(await DanbooruTestPlugin.Plugin.ReadPostAsync(
                new(new("danbooru", "42")), new StubPluginHttp(json).Context))
        };
        Assert.Equal(BooruCallStatus.Ok, (await search.ReadObservedPostAsync("42", port, default)).Status);
        var stored = catalog.TryGetPost(old.Identity)!.Post;
        Assert.True(stored.TagsIncomplete);
        Assert.Equal(BooruPostClaimRating.Explicit, stored.Rating);
        Assert.Null(View().VisiblePost(old.Identity));
    }

    [Theory]
    [InlineData(BooruRating.Explicit, "e", "ordinary")]
    [InlineData(BooruRating.General, "g", "excluded_tag")]
    public async Task SinglePostReadHidesOldClaimWhileStricterEvidenceWaitsToBeSaved(BooruRating rating, string raw,
        string tag)
    {
        using TempDirectory root = new();
        using ProfileLease lease = ProfileLease.Acquire(root.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(root.Path, lease);
        BooruPostClaim old = new("danbooru", "42", BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g", Tags: []);
        catalog.UpsertPost(old, DateTimeOffset.UtcNow);
        catalog.UpsertPost(old with { PostId = "43" }, DateTimeOffset.UtcNow);
        BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "excluded_tag", []));
        BooruCatalogSnapshot View() => catalog.Read() with { PresentationFilter = filter };
        Assert.NotNull(View().VisiblePost(old.Identity));
        BooruPost incoming = new(new("danbooru", "42"), BooruFieldPresence.Rating | BooruFieldPresence.Tags,
            Rating: rating, RawRating: raw, Tags: [new(tag, BooruTagCategory.General)]);
        IBooruSearchPort search = new StubSearchPort("danbooru") { Next = BooruSdkMapper.Map(new BooruPostSnapshot(incoming)) };
        BlockingObservationPort queue = new(catalog);
        Task<BooruCallResult<BooruPostView>> read = search.ReadObservedPostAsync("42", queue, default);
        try
        {
            await queue.Entered.Task.WaitAsync(Deadline);
            Assert.Equal(BooruPostClaimRating.General, catalog.TryGetPost(old.Identity)!.Post.Rating);
            Assert.Empty(catalog.TryGetPost(old.Identity)!.Post.Tags);
            Assert.Null(View().VisiblePost(old.Identity));
            Assert.NotNull(View().VisiblePost(old.Identity with { PostId = "43" }));
        }
        finally
        {
            queue.Resume.TrySetResult();
            await read.WaitAsync(Deadline);
        }
        Assert.Equal(BooruCallStatus.Ok, (await read).Status);
        Assert.False(catalog.HasObservationsInProgress);
        Assert.Null(View().VisiblePost(old.Identity));
    }

    private sealed class BlockingObservationPort(BooruCatalogStore catalog) : IBooruQueuePort
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable BeginContentRequest(string? postId = null) => catalog.BeginContentRequest("danbooru", postId: postId);
        public IDisposable HoldObservedPage(IReadOnlyList<BooruPostView> posts) =>
            catalog.HoldObservedPage(posts.Select(post => BooruClaimMapper.Map(post.ObservedPost)).ToArray());

        public async Task<string?> ObservePostAsync(BooruPostView post, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Resume.Task.WaitAsync(Deadline, cancellationToken);
            catalog.UpsertPost(BooruClaimMapper.Map(post.ObservedPost), DateTimeOffset.UtcNow, cancellationToken);
            return null;
        }

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(IReadOnlyList<string> postIds,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public event Action? LocalStatesChanged { add { } remove { } }
    }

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

    [Theory]
    [InlineData(null, false)]
    [InlineData("g", false)]
    [InlineData("g", true)]
    [InlineData("e", false)]
    [InlineData("media-without-original", false)]
    public async Task RetryOriginalUsesResultForMissingOrMetadataOnlyRecordSubjectToContentBoundary(
        string? storedEvidence, bool previousStoredRetry)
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
            BooruContentFilter filter = new(1, new(BooruPostClaimRating.General, "", []));
            BooruOriginalQueue originals = new(queue, catalog, mediaRoot, client,
                allowsContent: post => filter.Evaluate(post).IsAllowed);
            using BooruOriginalQueuePort queuePort = new(originals, catalog, "danbooru");
            BooruPost full = new(new("danbooru", "42"), BooruFieldPresence.Media | BooruFieldPresence.Rating,
                new("https://danbooru.donmai.us/posts/42"), Rating: BooruRating.General, RawRating: "g",
                Media: [new(BooruMediaRole.Original, new("https://cdn.donmai.us/data/42.jpg"), ".jpg",
                    Image.Length, 10, 10, Convert.ToBase64String(MD5.HashData(Image)))]);
            BooruPostView view = BooruPostView.From(full, BooruPostKey.DefaultInstance, cached: storedEvidence == "e");

            if (storedEvidence is null)
                Assert.Null(catalog.TryGetPost(view.Identity));
            else
            {
                var fields = BooruPostClaimPresence.Rating;
                if (storedEvidence == "media-without-original") fields |= BooruPostClaimPresence.Media;
                catalog.UpsertPost(new("danbooru", "42", fields, RawRating: storedEvidence == "e" ? "e" : "g",
                    Rating: storedEvidence == "e" ? BooruPostClaimRating.Explicit : BooruPostClaimRating.General), DateTimeOffset.UnixEpoch);
            }
            if (previousStoredRetry)
            {
                Assert.Equal(BooruLoadStatus.NoOriginal, (await queuePort.RetryOriginalAsync("42", default)).Status);
                BooruPostRecord metadata = catalog.TryGetPost(view.Identity)!;
                Assert.Equal(BooruOriginalIntent.Unavailable, metadata.OriginalIntent);
                Assert.False(metadata.OriginalWasWithdrawn);

                BooruUiHarness offline = new();
                using BooruSearchModel search = new(offline.Search, queuePort, offline.Previews, offline.Clock);
                BooruSearchTabs tabs = new(search);
                tabs.RestoreTargets(new(0, [new("danbooru", BooruPostKey.DefaultInstance, null, "cat", Rows: [new(full, null)])]));
                await search.RefreshLocalStatesAsync().WaitAsync(Deadline);
                await BooruTestSupport.WaitAsync(() => search.View.Rows is [{ LocalState: not BooruLocalState.Unknown }],
                    "the restored row's local state");
                BooruSearchView result = search.View;
                BooruResultRowView row = Assert.Single(result.Rows);
                Assert.Equal(0L, row.Post.ObservationStamp);
                Assert.False(row.CanLoad);
                Assert.True(row.CanRetry);
                await search.RetryOriginalAsync("42", BooruResultTarget.From(result, row)).WaitAsync(Deadline);
                Assert.Equal(BooruRowLoad.Queued, Assert.Single(search.View.Rows).Load);
                Assert.Equal(0, offline.Search.Requests);
            }
            else
            {
                BooruLoadResult retried = await ((IBooruQueuePort)queuePort).RetryOriginalAsync(view, BooruLoadOrigin.Search, "cat", default);
                if (storedEvidence == "e")
                {
                    Assert.Equal((BooruLoadStatus.Failed, BooruCodes.ContentBlocked), (retried.Status, retried.Code));
                    BooruPostRecord blocked = catalog.TryGetPost(view.Identity)!;
                    Assert.Equal(BooruPostClaimRating.Explicit, blocked.Post.Rating);
                    Assert.Equal(BooruOriginalIntent.None, blocked.OriginalIntent);
                    Assert.Empty(blocked.Post.Media);
                    Assert.Empty(blocked.Findings);
                    return;
                }
                if (storedEvidence == "media-without-original")
                {
                    Assert.Equal(BooruLoadStatus.NoOriginal, retried.Status);
                    BooruPostRecord withoutOriginal = catalog.TryGetPost(view.Identity)!;
                    Assert.Equal(BooruOriginalIntent.Unavailable, withoutOriginal.OriginalIntent);
                    Assert.Empty(withoutOriginal.Post.Media);
                    Assert.Empty(withoutOriginal.Findings);
                    return;
                }
                Assert.Equal(BooruLoadStatus.Queued, retried.Status);
            }
            BooruPostRecord admitted = catalog.TryGetPost(view.Identity)!;
            Assert.Equal(BooruOriginalIntent.Requested, admitted.OriginalIntent);
            Assert.Equal("cat", Assert.Single(admitted.Findings).Query);

            // After cancelling the now-stored post, RetryOriginalAsync re-admits the stored claim cleanly.
            Assert.True(await queuePort.CancelOriginalAsync("42", default));
            Assert.Equal(BooruOriginalIntent.Cancelled, catalog.TryGetPost(view.Identity)!.OriginalIntent);
            BooruPostView otherRow = BooruPostView.From(full with
            {
                Media = [Assert.Single(full.Media!) with { Url = new("https://cdn.donmai.us/data/other.jpg") }]
            });
            BooruLoadResult retriedStored = await ((IBooruQueuePort)queuePort).RetryOriginalAsync(otherRow, BooruLoadOrigin.Search, "dog", default);
            Assert.Equal(BooruLoadStatus.Queued, retriedStored.Status);
            BooruPostRecord stored = catalog.TryGetPost(view.Identity)!;
            Assert.Equal(BooruOriginalIntent.Requested, stored.OriginalIntent);
            Assert.Equal("cat", Assert.Single(stored.Findings).Query);
            Assert.Equal(Assert.Single(admitted.Post.Media).Url, Assert.Single(stored.Post.Media).Url);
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
