using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.PluginHost.Http;
using MeowChan.Tests.Shared;
using System.Net;

namespace MeowChan.DesktopTests;

public sealed class BooruContentBoundaryTests
{
    [Fact]
    public async Task ACompletelyHiddenPageKeepsTheNextPageAndBulkQueuesOnlyAllowedPosts()
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Sensitive, "blocked_tag"));
        BooruPostView explicitPost = Post("41", rating: BooruRating.Explicit);
        BooruPostView blacklisted = Post("42", tags: ["blocked_tag"]);
        BooruPostView unknown = Post("43", rating: BooruRating.Unknown);
        BooruPostView control = Post("44");
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(page == 1
            ? BooruUiFixtures.Page(query, page, false, explicitPost, blacklisted, unknown)
            : BooruUiFixtures.Page(query, page, true, control)));
        using BooruSearchModel model = Create(harness, content);

        await BooruTestSupport.SearchAsync(model, "cat");
        Assert.Empty(model.View.Rows);
        Assert.Equal(3, model.View.HiddenCount);
        Assert.True(model.View.HasNextPage);
        Assert.Equal(0, harness.Previews.Requests);
        await model.GoToPageAsync(2);
        Assert.Equal("44", Assert.Single(model.View.Rows).Post.PostId);
        await BooruTestSupport.WaitAsync(() => model.View.Rows[0].Preview == BooruPreviewState.Ready, "the allowed thumbnail");
        Assert.Equal(1, harness.Previews.Requests);

        await model.DownloadAllAsync();
        Assert.Equal(3, model.Bulk.HiddenCount);
        Assert.Equal("44", Assert.Single(harness.Queue.Loads).PostId);
    }

    [Fact]
    public async Task UnconfirmedChoiceAndSinglePostLookupSendNoMedia()
    {
        BooruUiHarness harness = new();
        BooruPostView post = Post("41", rating: BooruRating.Explicit, sample: true);
        harness.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(post));
        BooruWorkspaceContent content = new(Rules(0, null));
        using BooruSearchModel model = Create(harness, content);

        await BooruTestSupport.SearchAsync(model, "41", BooruInputMode.Post);
        Assert.Empty(model.View.Rows);
        content.Publish(Rules(1, BooruPostClaimRating.Sensitive));
        await BooruTestSupport.SearchAsync(model, "41", BooruInputMode.Post);
        await model.LoadOriginalAsync("41");
        await model.RetryOriginalAsync("41");

        Assert.Equal(1, model.View.HiddenCount);
        Assert.Empty(model.View.Rows);
        Assert.Equal(0, harness.Previews.Requests);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Empty(harness.Queue.Loads);
        Assert.Empty(harness.Queue.Retries);
    }

    [Fact]
    public void OfflineRestoreFiltersEmbeddedBytesAndRetainsKnownEndPage()
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Sensitive));
        using BooruSearchModel model = Create(harness, content);
        BooruSearchTabTarget target = new(null, null, null, "cat", Page: 2, IsEnd: false, LastResultPage: 3,
            Rows: [new(Post("41", rating: BooruRating.Explicit).Post, [1, 2, 3]),
                new(Post("42").Post, [4, 5, 6])]);

        BooruSearchView cached = model.ViewFromTarget(target, 10, null);
        Assert.Equal("42", Assert.Single(cached.Rows).Post.PostId);
        Assert.Equal(1, cached.HiddenCount);
        Assert.Equal(3, cached.LastResultPage);
        content.Publish(Rules(2, BooruPostClaimRating.Sensitive, "cat"));
        model.Restore(cached, 1);

        Assert.Empty(model.View.Rows);
        Assert.Equal(2, model.View.HiddenCount);
        Assert.Equal(3, model.View.LastResultPage);
        Assert.True(model.View.HasNextPage);
        Assert.Empty(harness.Search.Searches);
        Assert.Equal(0, harness.Previews.Requests);
    }

    [Fact]
    public async Task AIBooruRestoresItsOwnTabAndFiltersAmbiguousCachedAndFreshPostsBeforeMedia()
    {
        SourceDescription source = DanbooruTestPlugin.Plugin.Describe().Sources.Single(value => value.SourceId == AIBooruSource.Id);
        BooruPostKey aibooru = new(AIBooruSource.Id, BooruPostKey.DefaultInstance, "42");
        BooruPostKey danbooru = BooruPostKey.FromLegacy("danbooru", "42");
        Assert.NotEqual(BooruMediaKey.Original(danbooru).StorageId, BooruMediaKey.Original(aibooru).StorageId);

        BooruPost general = new(new(AIBooruSource.Id, "42"), BooruFieldPresence.Rating, new("https://aibooru.online/posts/42"),
            Rating: BooruRating.General, RawRating: "g");
        BooruPost conflicting = general with
        {
            Id = new(AIBooruSource.Id, "43"), RawRating = "e", PostUrl = new("https://aibooru.online/posts/43"),
            Fields = BooruFieldPresence.Rating | BooruFieldPresence.Media,
            Media =
            [
                new(BooruMediaRole.Preview, new Uri("https://cdn.aibooru.download/43-preview.jpg")),
                new(BooruMediaRole.Original, new Uri("https://cdn.aibooru.download/43.png"), ".png", 4,
                    ExpectedMd5: Convert.ToBase64String(new byte[16]))
            ]
        };
        BooruPost missing = general with { Id = new(AIBooruSource.Id, "44"), Rating = BooruRating.Unknown, RawRating = null,
            Fields = BooruFieldPresence.None, PostUrl = new("https://aibooru.online/posts/44") };
        BooruPost sensitive = general with { Id = new(AIBooruSource.Id, "45"), Rating = BooruRating.Sensitive, RawRating = "s",
            PostUrl = new("https://aibooru.online/posts/45") };
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        store.Write(new(1,
        [
            new(null, null, "42", null, Rows: [new(new BooruPost(new("danbooru", "42"), BooruFieldPresence.Rating, Rating: BooruRating.General), null)]),
            new(aibooru.SourceId, aibooru.InstanceId, null, "cat",
                Rows: [new(general, null), new(conflicting, [1, 2, 3]), new(missing, [1, 2, 3]), new(sensitive, [1, 2, 3])])
        ]));

        BooruUiHarness legacy = new();
        BooruUiHarness other = new();
        FakeBooruSearchPort search = new() { ProviderId = source.SourceId, ProviderName = source.Name };
        search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(BooruPostView.From(conflicting)));
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.General));
        using BooruSearchModel model = new(
            [new(legacy.Search, legacy.Queue, legacy.Previews, Content: content), new(search, other.Queue, other.Previews, source, content)],
            legacy.Clock);
        BooruSearchTabs tabs = new(model);
        tabs.RestoreTargets(Assert.IsType<BooruSearchTabState>(store.Read()));
        Assert.Equal((aibooru.SourceId, aibooru.InstanceId, "cat"), (model.View.ProviderId, model.View.InstanceId, model.View.ExecutedQuery));
        Assert.Equal(aibooru, Assert.Single(model.View.Rows).Post.Identity);
        Assert.Equal(3, model.View.HiddenCount);
        const string safeBrowserUrl = "https://aibooru.online/posts?tags=cat%20rating%3Ag&page=1";
        Assert.Equal(safeBrowserUrl, BooruSearchLinks.ForSearch(model.View));
        content.Publish(Rules(2, BooruPostClaimRating.Explicit));
        Assert.Equal(safeBrowserUrl, BooruSearchLinks.ForSearch(model.View));
        content.Publish(Rules(3, BooruPostClaimRating.General));
        Assert.Equal("AIB", BooruTabTitles.Prefix(aibooru.SourceId, aibooru.InstanceId, source.Name, null));
        Assert.True(BooruPostLinks.TryCanonical(aibooru, out string url));
        Assert.Equal("https://aibooru.online/posts/42", url);
        Assert.True(tabs.Select(BooruSearchTabs.PrimaryId));
        Assert.Equal(danbooru, Assert.Single(model.View.Rows).Post.Identity);

        Assert.Equal(0, search.Requests);
        Assert.Equal(0, legacy.Search.Requests);
        Assert.True(tabs.Select(1));
        await BooruTestSupport.SearchAsync(model, "43", BooruInputMode.Post);
        await model.LoadOriginalAsync("43");
        Assert.Equal(1, model.View.HiddenCount);
        Assert.Empty(model.View.Rows);
        Assert.Equal(0, other.Previews.Requests);
        Assert.Empty(other.Previews.SampleRequests);
        Assert.Empty(other.Queue.Loads);
    }

    [Theory]
    [InlineData(true, "cat%20rating%3Ag")]
    [InlineData(false, "cat")]
    public async Task AIBooruBrowserSearchRetainsTheExecutedRestrictionAfterRestart(bool generalOnly, string escaped)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        BooruUiHarness harness = new();
        FakeBooruSearchPort port = new() { ProviderId = AIBooruSource.Id };
        BooruWorkspaceContent content = new(Rules(1, generalOnly ? BooruPostClaimRating.General : BooruPostClaimRating.Explicit));
        string expected = $"https://aibooru.online/posts?tags={escaped}&page=1";
        using (ProfileLease lease = ProfileLease.Acquire(profile))
        {
            lease.Admission.CompleteStartup();
            using BooruSearchModel search = Open(port, content);
            BooruSearchTabs tabs = new(search);
            await BooruTestSupport.SearchAsync(search, "cat");
            Assert.Equal(("cat", 1), Assert.Single(port.Searches));
            content.Publish(Rules(2, BooruPostClaimRating.Explicit));
            search.SetInput("unsent_draft");
            Assert.Equal(expected, BooruSearchLinks.ForSearch(search.View));
            Assert.True(await new BooruSearchTabStore(lease).Save(tabs.CaptureTargets()));

            foreach (bool upgrade in new[] { false, true })
            {
                string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", upgrade ? "upgrade" : "manual")).FullName;
                ProfileSnapshot snapshot = BooruTestSupport.CaptureProfileBackup(lease, backup, root.Path, upgrade);
                string restored = Path.Combine(root.Path, upgrade ? "restored-upgrade" : "restored-manual");
                snapshot.Restore(backup, restored, default);
                await AssertReopened(restored);
            }
        }
        await AssertReopened(profile);

        async Task AssertReopened(string directory)
        {
            using ProfileLease reopened = ProfileLease.Acquire(directory);
            reopened.Admission.CompleteStartup();
            FakeBooruSearchPort offline = new() { ProviderId = AIBooruSource.Id };
            using BooruSearchModel restored = Open(offline, new(Rules(2, BooruPostClaimRating.Explicit)));
            BooruSearchTabs restoredTabs = new(restored);
            BooruSearchTabState saved = Assert.IsType<BooruSearchTabState>(await new BooruSearchTabStore(reopened).RestoreAsync());
            restoredTabs.RestoreTargets(saved);
            Assert.Equal(generalOnly, restored.View.AIBooruGeneralOnly);
            Assert.Equal("unsent_draft", restored.View.Input);
            Assert.Equal("cat", restored.View.ExecutedQuery);
            Assert.Equal(expected, BooruSearchLinks.ForSearch(restored.View));
            Assert.Equal(0, offline.Requests);
        }

        BooruSearchModel Open(FakeBooruSearchPort search, BooruWorkspaceContent rules) =>
            new([new(search, harness.Queue, harness.Previews, Content: rules)], harness.Clock);
    }

    [Theory]
    [InlineData("cat rating:g", "cat%20rating%3Ag")]
    [InlineData("cat -rating:e", "cat%20rating%3Ag")]
    [InlineData("cat rating:s", null)]
    [InlineData("cat -rating:g", null)]
    public void AIBooruBrowserSearchUsesTheSameGeneralIntersectionAsTheApi(string query, string? escaped)
    {
        var view = new BooruSearchView(AIBooruSource.Id, AIBooruSource.Name, BooruInputMode.Tags, query,
            BooruInput.Parse(BooruInputMode.Tags, query, AIBooruSource.Id), BooruSearchStatus.Results,
            query, null, 2, true, [], null, null, null) { AIBooruGeneralOnly = true };
        Assert.Equal(escaped is not null, BooruSearchLinks.CanOpen(view));
        Assert.Equal(escaped is null ? null : $"https://aibooru.online/posts?tags={escaped}&page=2", BooruSearchLinks.ForSearch(view));
    }

    [Fact]
    public void AIBooruAccountScopeRejectsOtherOwnersAliasesAndAdditionalMetadataHosts()
    {
        var plugin = DanbooruTestPlugin.Plugin.Describe();
        SourceDescription source = plugin.Sources.Single(value => value.SourceId == AIBooruSource.Id);
        var scope = Assert.IsType<BooruAccountScope>(PluginSession.CreateBooruAccountScope(plugin.PluginId, "revision", source));
        var sibling = Assert.IsType<BooruAccountScope>(PluginSession.CreateBooruAccountScope(plugin.PluginId, "revision",
            plugin.Sources.Single(value => value.SourceId == "danbooru")));
        Assert.Equal((AIBooruSource.Id, BooruPostKey.DefaultInstance, "https://aibooru.online"), (scope.SourceId, scope.InstanceId, scope.Origin));
        Assert.NotEqual(scope.Slot, sibling.Slot);
        Assert.Null(PluginSession.CreateBooruAccountScope("example.local", "revision", source));
        Assert.Null(PluginSession.CreateBooruAccountScope(plugin.PluginId, "revision", source with { BaseUri = new("https://aibooru.ovh/") }));
        var mirror = source with { HttpHosts = [..source.HttpHosts, new("aibooru.ovh", HttpHostPurpose.Metadata)] };
        Assert.Null(BooruEndpointPolicy.Resolve(mirror));
        Assert.Null(PluginSession.CreateBooruAccountScope(plugin.PluginId, "revision", mirror));
    }

    [Fact]
    public async Task TighteningRulesDropsAnInFlightPreviewAndBlocksTheStaleRowActions()
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Explicit));
        BooruPostView post = Post("41", rating: BooruRating.Explicit, sample: true);
        harness.Search.OnPost = (_, _) => Task.FromResult(BooruCallResult<BooruPostView>.Ok(post));
        TaskCompletionSource<byte[]?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Previews.OnPreviewAsync = (_, _) => pending.Task;
        using BooruSearchModel model = Create(harness, content);

        await BooruTestSupport.SearchAsync(model, "41", BooruInputMode.Post);
        await BooruTestSupport.WaitAsync(() => harness.Previews.Requests == 1, "the in-flight thumbnail");
        BooruResultTarget target = BooruResultTarget.From(model.View, Assert.Single(model.View.Rows));
        content.Publish(Rules(2, BooruPostClaimRating.Sensitive));
        pending.SetResult([1, 2, 3]);
        await model.LoadOriginalAsync("41", target);
        await model.RetryOriginalAsync("41", target);

        Assert.Empty(model.View.Rows);
        Assert.Equal(1, model.View.HiddenCount);
        Assert.Equal(1, harness.Previews.Requests);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Empty(harness.Queue.Loads);
        Assert.Empty(harness.Queue.Retries);
    }

    [Fact]
    public async Task MetadataCompletingAfterTighteningDoesNotStartMedia()
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Explicit));
        using BooruSearchModel model = Create(harness, content);
        BooruSearchTabs tabs = new(model);
        TaskCompletionSource<BooruCallResult<BooruPostView>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Search.OnPost = (_, _) => pending.Task;

        Task lookup = BooruTestSupport.SearchAsync(model, "41", BooruInputMode.Post);
        try
        {
            await BooruTestSupport.WaitAsync(() => harness.Search.Requests == 1, "the pending post lookup");
            content.Publish(Rules(2, BooruPostClaimRating.General));
        }
        finally
        {
            pending.TrySetResult(BooruCallResult<BooruPostView>.Ok(Post("41", rating: BooruRating.Explicit, sample: true)));
        }
        await lookup.WaitAsync(TimeSpan.FromSeconds(5));
        await model.RetryAsync();
        await model.RetryOriginalAsync("41");

        Assert.Equal("41", Assert.Single(harness.Search.PostReads));
        Assert.Empty(model.View.Rows);
        Assert.Equal(1, model.View.HiddenCount);
        Assert.Equal(0, harness.Previews.Requests);
        Assert.Empty(harness.Previews.SampleRequests);
        Assert.Empty(harness.Queue.Loads);
        Assert.Empty(harness.Queue.Retries);
        BooruSearchTabRow saved = Assert.Single(Assert.Single(tabs.CaptureTargets().Tabs)!.Rows!);
        Assert.Equal(new BooruPost(new("danbooru", "41"), BooruFieldPresence.None), saved.Post);
        Assert.Null(saved.Preview);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductionPortsDropMediaAlreadyInFlightAfterTightening(bool sample)
    {
        using SuspendedPreviewTransport transport = new();
        using HttpClient client = new(transport, disposeHandler: false);
        SourceDescription source = DanbooruTestPlugin.Plugin.Describe().Sources.Single(source => source.SourceId == "danbooru");
        using BooruPreviewHttp http = new(client, source);
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Explicit));
        BooruHostPreviewPort port = new(http, source.SourceId, content: content);
        BooruPostView post = Post("41", rating: BooruRating.Explicit, sample: true);

        Task<byte[]?> pending = ReadMediaAsync();
        try
        {
            CancellationToken onWire = await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            content.Publish(Rules(2, BooruPostClaimRating.General));
            Assert.True(onWire.IsCancellationRequested);
        }
        finally { transport.Release.TrySetResult(); }

        Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(await ReadMediaAsync());
        Assert.Equal(1, http.RequestCount);

        async Task<byte[]?> ReadMediaAsync() => sample
            ? (await port.LoadSampleAsync(post, 1024 * 1024, 1024 * 1024, TimeSpan.FromSeconds(10), CancellationToken.None)).Bytes
            : await port.LoadPreviewAsync(post, CancellationToken.None);
    }

    [Fact]
    public async Task AFollowTagTargetCannotBeReusedAfterTighteningTheContentRules()
    {
        BooruUiHarness harness = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Sensitive));
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        { Content = content };
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Post("101"))));
        harness.Queue.States["101"] = BooruLocalState.Loaded;
        using BooruWorkbenchModel model = new(services);
        await BooruTestSupport.SearchAsync(model.Search, "sky");
        await model.Search.RefreshLocalStatesAsync();
        model.Search.SetLoadFilter(BooruLoadFilter.Saved);
        BooruSearchView result = model.Search.View;
        BooruResultTarget target = BooruResultTarget.From(result, Assert.Single(result.VisibleRows));
        Assert.True(model.CanFollowTag("cat", target));

        content.Publish(Rules(2, BooruPostClaimRating.Sensitive, "cat"));
        Assert.Empty(model.Search.View.VisibleRows);
        model.Search.SetLoadFilter(BooruLoadFilter.All);
        Assert.Empty(model.Search.View.VisibleRows);
        Assert.Equal(1, model.Search.View.HiddenCount);
        Assert.False(await model.FollowTagAsync("cat", target));
        Assert.Empty(harness.Watchers.Snapshot);
    }

    [Fact]
    public async Task ProductionPortsRefuseMediaAlreadyInTheirCachesAfterATightening()
    {
        using PreviewTransport transport = new();
        using HttpClient client = new(transport, disposeHandler: false);
        SourceDescription source = DanbooruTestPlugin.Plugin.Describe().Sources.Single(source => source.SourceId == "danbooru");
        using BooruPreviewHttp http = new(client, source);
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Explicit));
        BooruHostPreviewPort port = new(http, source.SourceId, content: content);
        BooruPostView post = Post("41", rating: BooruRating.Explicit, sample: true);

        Assert.NotNull(await port.LoadPreviewAsync(post, CancellationToken.None));
        Assert.NotNull((await port.LoadSampleAsync(post, 1024 * 1024, 1024 * 1024,
            TimeSpan.FromSeconds(5), CancellationToken.None)).Bytes);
        Assert.Equal(2, http.RequestCount);
        content.Publish(Rules(2, BooruPostClaimRating.Sensitive));

        Assert.Null(await port.LoadPreviewAsync(post, CancellationToken.None));
        Assert.Null((await port.LoadSampleAsync(post, 1024 * 1024, 1024 * 1024,
            TimeSpan.FromSeconds(5), CancellationToken.None)).Bytes);
        Assert.Equal(2, http.RequestCount);
    }

    [Fact]
    public void GallerySampleLoaderDoesNotStartForABlockedPost()
    {
        FakeBooruPreviewPort previews = new();
        BooruWorkspaceContent content = new(Rules(1, BooruPostClaimRating.Sensitive));
        BooruGallerySampleLoader loader = new() { AllowsMedia = content.Allows };
        loader.Reset(offered: true);
        Assert.Null(loader.Start(previews, Post("41", rating: BooruRating.Explicit, sample: true),
            null, TimeSpan.Zero, (bytes, width, pixels) => BooruGalleryPanel.DecodeBitmap(bytes, width, pixels),
            _ => false, () => { }));
        Assert.Empty(previews.SampleRequests);
    }

    private sealed class SuspendedPreviewTransport : HttpMessageHandler
    {
        internal TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult(cancellationToken);
            // Return a late success even after cancellation to exercise the media publication boundary.
            await Release.Task.ConfigureAwait(false);
            return new(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(BooruUiFixtures.Png(3))
            };
        }
    }

    private sealed class PreviewTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(BooruUiFixtures.Png(3))
            });
    }

    private static BooruPostView Post(string id, BooruRating rating = BooruRating.General, string[]? tags = null, bool sample = false)
    {
        BooruPost post = BooruUiFixtures.Post(id, rating: rating, tags: tags, sample: sample).Post;
        // The production SDK accepts only dot-prefixed extensions.
        return BooruPostView.From(post with
        {
            Media = post.Media!.Select(media => media.Extension is { } extension
                ? media with { Extension = "." + extension.TrimStart('.') } : media).ToArray()
        });
    }

    private static BooruSearchModel Create(BooruUiHarness harness, BooruWorkspaceContent content) =>
        new([new(harness.Search, harness.Queue, harness.Previews, Content: content)], harness.Clock);

    private static BooruContentProfileSnapshot Rules(long revision, BooruPostClaimRating? rating, string blacklist = "")
    {
        BooruContentSettings settings = new(rating, blacklist, []);
        return new(rating is null ? BooruContentProfileState.Missing : BooruContentProfileState.Ready,
            settings, new BooruContentFilter(revision, settings));
    }
}
