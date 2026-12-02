using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Http;
using MeowChan.PluginHost.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;
using MeowChan.Tests.Shared;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

// G1 through the production plugin runtime: the real PluginSession compiles/describes the Danbooru plugin, starts it
// in a real worker process with the booru host services, and the session composes from that binding. Until the
// plugin is delivered with the app (B8 packaging), it is installed as the user would: Danbooru.cs in the profile's
// plugins folder. All traffic goes to the in-memory DanbooruStub through the session's transport seam.
[Collection("Delivered plugin hosts")]
public sealed partial class BooruPluginRuntimeCompositionTests
{
    private const string PluginId = "meowchan.official.danbooru";
    private const string DanbooruManifest = "MeowChan.Plugin.Danbooru.plugin.json";
    internal const string ReleasedProfileVariable = "MEOWCHAN_RELEASED110_DANBOORU_PROFILE";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(180);

    [Fact]
    public async Task PluginSessionShutsDownWhenTheOptionalTransportFactoryReturnsNull()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        Config config = new();
        DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: static () => null!);
            await session.DisposeAsync();
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task PluginSessionShutdownCancelsAnonymousDanbooruRetryWithoutAdvancingTime()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using AccountTransport network = new(retryFirst: true);
        FakeTimeProvider clock = new();
        StageDanbooru(profile.Path);
        Config config = new();
        DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            await session.StartAsync(CancellationToken.None).WaitAsync(Deadline);
            BooruProviderBinding binding = Assert.IsType<BooruProviderBinding>(session.Booru);
            BooruJob job = binding.Services.OpenJob();
            try
            {
                DateTimeOffset started = clock.GetUtcNow();
                BooruSearchRequest search = new(binding.Source.SourceId, "cat", 1, 10);
                PluginOperationContext context = binding.Services.BindOperation(job.Operation, search, binding.Source, CancellationToken.None);
                Assert.Null(context.BooruCall!.Account);
                Task<HostHttpResult> pending = binding.Services.SendHttpAsync(new(search.SourceId, HostHttpMethod.Get,
                    new(binding.Source.BaseUri, "posts.json?tags=cat&page=1&limit=10")), context, CancellationToken.None);
                Assert.Equal("danbooru.donmai.us", Assert.Single(network.Requests).Url.Host);
                Assert.False(pending.IsCompleted);

                TimeSpan bound = TimeSpan.FromSeconds(10);
                await session.DisposeAsync().AsTask().WaitAsync(bound);
                Assert.Equal("source_unavailable", Assert.IsType<HostHttpFailure>(await pending.WaitAsync(bound)).Failure.Code);
                Assert.Equal(started, clock.GetUtcNow());
                Assert.True(job.IsOpen);
                Assert.Equal(1, job.Sends);
                Assert.Single(network.Requests);
            }
            finally { binding.Services.CloseJob(job); }
        }
        finally { await queue.StopAllAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmedDanbooruAccountIsSentOnlyWithAnExplicitGrant(bool approved)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using AccountTransport network = new();
        FakeTimeProvider clock = new();
        StageDanbooru(profile.Path);
        Config config = new();
        DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            AccountStore store = new();
            session.ConfigureBooruAccounts(lease, () => store);
            await session.StartAsync(CancellationToken.None).WaitAsync(Deadline);

            BooruProviderBinding binding = Assert.IsType<BooruProviderBinding>(session.Booru);
            BooruAccountManagement account = Assert.Single(session.GetBooruAccounts(), value => value.Source.SourceId == binding.Source.SourceId);
            Assert.Equal(BooruAccountState.Saved, (await account.SaveAsync(
                new Dictionary<string, string> { ["login"] = "fixture-user", ["api-key"] = "fixture-key" }, default)).State);
            if (approved)
                Assert.Equal(BooruAccountState.Ready, (await account.GrantAsync(BooruAccountGrant.Foreground, default)).State);
            Assert.Empty(network.Requests);
            int readsBeforeSearch = store.Reads;

            var worker = await binding.GetWorkerAsync(CancellationToken.None).WaitAsync(Deadline);
            Assert.NotNull(worker);
            BooruSearchService search = new(binding.Services);
            Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, binding.Source.SourceId, "cat", 1).WaitAsync(Deadline));
            var request = Assert.Single(network.Requests);
            Assert.Equal("danbooru.donmai.us", request.Url.Host);
            Assert.Equal(approved ? new AuthenticationHeaderValue("Basic", Convert.ToBase64String("fixture-user:fixture-key"u8)) : null,
                request.Authorization);
            Assert.Equal(approved ? 1 : 0, store.Reads - readsBeforeSearch);

            BooruJob job = binding.Services.OpenJob();
            try
            {
                BooruSearchRequest searchRequest = new(binding.Source.SourceId, "cat", 1, 10);
                PluginOperationContext context = binding.Services.BindOperation(job.Operation, searchRequest,
                    binding.Source, CancellationToken.None);
                BooruAccountBinding.Operation operation = Assert.IsType<BooruAccountBinding.Operation>(context.BooruCall!.Account);
                Assert.True(operation.IsCurrent());
                Assert.Equal(approved, operation.CanAttempt);
                if (!approved) return;
                Assert.False(operation.GenerationEnded.IsCompleted);
                clock.Advance(TimeSpan.FromSeconds(1));
                Task arrived = network.HoldNextResponse();
                Task<HostHttpResult> inFlight = binding.Services.SendHttpAsync(new(binding.Source.SourceId, HostHttpMethod.Get,
                    new(binding.Source.BaseUri, "posts.json?tags=cat&page=1&limit=10")), context, CancellationToken.None);
                TimeSpan bound = TimeSpan.FromSeconds(10);
                await arrived.WaitAsync(bound);
                Assert.Equal(request.Authorization, network.Requests.Last().Authorization);
                Assert.False(inFlight.IsCompleted);

                ValueTask disposal = session.DisposeAsync();
                try
                {
                    Assert.True(lease.IsHeld);
                    Assert.False(operation.IsCurrent());
                    Assert.True(operation.GenerationEnded.IsCompletedSuccessfully);
                    Assert.Equal("source_unavailable", Assert.IsType<HostHttpFailure>(await inFlight.WaitAsync(bound)).Failure.Code);
                }
                finally { await disposal; }
            }
            finally { binding.Services.CloseJob(job); }
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task DanbooruSessionUsesTheLocalUserAgentPreferenceIndependentlyOfAccountAccess()
    {
        await CheckDanbooruLocalUserAgentAsync(reopenWithAlternateSpelling: false);
    }

    [CaseInsensitiveProfileVolumeFact]
    public async Task DanbooruFirstMetadataRequestUsesConsentAfterReopeningThroughAnotherSpelling()
    {
        await CheckDanbooruLocalUserAgentAsync(reopenWithAlternateSpelling: true);
    }

    private static async Task CheckDanbooruLocalUserAgentAsync(bool reopenWithAlternateSpelling)
    {
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "Profile")).FullName;
        if (reopenWithAlternateSpelling)
        {
            using ProfileLease original = ProfileLease.Acquire(profile);
            new DanbooruUserAgentPreference(original, new object()).SetUserId("42");
            string alternate = Path.Combine(root.Path, "PROFILE");
            Assert.True(ProfileDirectoryIdentity.Capture(profile).Matches(alternate));
            profile = alternate;
        }
        using ProfileLease lease = ProfileLease.Acquire(profile);
        StageDanbooru(profile);
        using AccountTransport network = new();
        FakeTimeProvider clock = new();
        Config config = new();
        DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            AccountStore store = new();
            session.ConfigureBooruAccounts(lease, () => store);
            await session.StartAsync(CancellationToken.None).WaitAsync(Deadline);

            BooruProviderBinding binding = Assert.IsType<BooruProviderBinding>(session.Booru);
            BooruAccountManagement account = Assert.Single(session.GetBooruAccounts(), entry => entry.Source.SourceId == binding.Source.SourceId);
            IPluginWorkerClient worker = Assert.IsAssignableFrom<IPluginWorkerClient>(await binding.GetWorkerAsync(default).WaitAsync(Deadline));
            BooruSearchService search = new(binding.Services);
            string generic = BooruUserAgent.Build(BooruUserAgent.ProductVersion());
            Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, binding.Source.SourceId, "cat", 1).WaitAsync(Deadline));
            Assert.Equal(reopenWithAlternateSpelling ? generic + " (user #42)" : generic, Assert.Single(network.Requests).UserAgent);

            session.DanbooruUserAgent.SetUserId("42");
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, binding.Source.SourceId, "dog", 1).WaitAsync(Deadline));
            Assert.Equal(generic + " (user #42)", network.Requests.Last().UserAgent);

            session.DanbooruUserAgent.SetUserId(null);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, binding.Source.SourceId, "fox", 1).WaitAsync(Deadline));
            Assert.Equal(generic, network.Requests.Last().UserAgent);
            Assert.All(network.Requests, request => Assert.Null(request.Authorization));
            Assert.Equal(new BooruAccountStatus(BooruAccountState.Anonymous, BooruAccountGrant.None, false), await account.StatusAsync(default));
            Assert.Equal(0, store.Reads);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public async Task BundledGelbooruUsesIndependentGrantsAndSharesItsMediaBudgetThroughRevocation()
    {
        const string apiKey = "fixture-gelbooru+/%=";
        const string userId = "987654321012";
        const string sourceId = "gelbooru";
        TimeSpan bound = TimeSpan.FromSeconds(15);
        TimeSpan spacing = TimeSpan.FromSeconds(1);
        TimeSpan retry = TimeSpan.FromSeconds(30);
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        GelbooruClock clock = new();
        using GelbooruTransport network = new(clock);
        Config config = new();
        DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            session.ConfigureBooruAccounts(lease, () => new AccountStore());
            await session.StartAsync(CancellationToken.None).WaitAsync(Deadline);
            BooruProviderBinding binding = session.BooruSources[sourceId];
            Assert.False(binding.IsSourceEnabled);
            Assert.True(binding.SupportsWatchers);
            Assert.Null(session.BooruSources["safebooruorg"].Source.Account);
            BooruAccountManagement account = Assert.Single(session.GetBooruAccounts(), entry => entry.Source.SourceId == sourceId);
            Assert.Equal("https://gelbooru.com", account.Scope.Origin);
            Assert.Null(PluginSession.CreateBooruAccountScope("fixture", "revision", binding.Source));
            const string otherHost = "mirror.invalid";
            Assert.Null(PluginSession.CreateBooruAccountScope("meowchan.official.gelbooru02", "revision", binding.Source with
            {
                BaseUri = new("https://" + otherHost),
                HttpHosts = [new(otherHost, HttpHostPurpose.Metadata)]
            }));
            Assert.True(session.SetBooruSiteEnabled(sourceId, true));

            string longestQuery = string.Join(' ', new string('a', 256), new string('b', 256), new string('c', 256), new string('d', 253));
            var boundedCursor = new BooruSearchRequest(sourceId, longestQuery, 1, 1, "123456789012345678");
            Assert.NotNull(BooruEndpointPolicy.CreateCanonicalUri(binding.Source, boundedCursor));
            Assert.Null(BooruEndpointPolicy.CreateCanonicalUri(binding.Source, boundedCursor with { Query = longestQuery + "d" }));

            Dictionary<string, string> Fields(string id) => new() { ["api_key"] = apiKey, ["user_id"] = id };
            await Assert.ThrowsAsync<ArgumentException>(() => account.SaveAsync(Fields("123x"), default));
            Assert.Equal(BooruAccountState.Saved, (await account.SaveAsync(Fields(userId), default)).State);
            IPluginWorkerClient worker = Assert.IsAssignableFrom<IPluginWorkerClient>(await binding.GetWorkerAsync(default).WaitAsync(Deadline));
            BooruSearchService search = new(binding.Services);
            BooruWatcherSearchPort watcherPort = new(search, binding.Services, binding.GetWorkerAsync, sourceId, clock);
            using IDanbooruWatcherSearchSession watcher = ((IDanbooruWatcherSearchPort)watcherPort).OpenCheck();
            BooruPostId id = new(sourceId, "103");
            Assert.Equal("account_required", Assert.IsType<BooruSearchFailure>(
                await search.SearchAsync(worker, sourceId, "scenery", 2)).Failure.Code);
            Assert.Equal("account_required", Assert.IsType<BooruPostFailure>(await search.ReadPostAsync(worker, id)).Failure.Code);
            Assert.Equal("account_required", Assert.IsType<DanbooruWatcherSearchFailed>(await watcher.SearchAsync("scenery", null, default)).Code);
            Assert.Empty(network.Requests);

            Assert.Equal(BooruAccountTestState.Reachable, (await account.TestAsync(default).WaitAsync(bound)).State);
            Assert.Equal(BooruAccountGrant.None, (await account.StatusAsync(default)).Grants);
            Assert.Equal(BooruAccountGrant.Foreground, (await account.GrantAsync(BooruAccountGrant.Foreground, default)).Grants);
            Assert.Equal("account_required", Assert.IsType<DanbooruWatcherSearchFailed>(await watcher.SearchAsync("scenery", null, default)).Code);
            Assert.Single(network.Requests);

            BooruJob deniedJob = binding.Services.OpenJob();
            try
            {
                var operation = new BooruSearchRequest(sourceId, "scenery", 1, 1);
                var context = binding.Services.BindOperation(deniedJob.Operation, operation, binding.Source, default);
                foreach (string url in new[]
                {
                    "https://img3.gelbooru.com/index.php?page=dapi&s=post&q=index&json=1&tags=scenery&limit=1&pid=0",
                    "https://gelbooru.com/index.php?page=dapi&s=tag&q=index&json=1&tags=scenery&limit=1&pid=0",
                    "https://gelbooru.com/index.php?page=dapi&s=post&q=index&json=1&tags=scenery&limit=1&pid=0&api_key=worker-fixture",
                    "https://gelbooru.com/index.php?page=dapi&s=post&q=index&json=1&tags=scenery&limit=1&pid=1"
                })
                {
                    var rejected = await binding.Services.SendHttpAsync(new(sourceId, HostHttpMethod.Get, new(url)), context, default);
                    Assert.Equal("http-request", Assert.IsType<HostHttpFailure>(rejected).Failure.Code);
                }
                Assert.Single(network.Requests);
            }
            finally { binding.Services.CloseJob(deniedJob); }

            clock.Advance(spacing);
            var numbered = Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, sourceId, "scenery", 2).WaitAsync(bound));
            Assert.Equal("1", GelbooruTransport.Field(network.Requests.Last().Url, "pid"));
            BooruPostView sensitive = BooruPostView.From(Assert.Single(numbered.Page.Posts));
            Assert.Equal(BooruRating.Sensitive, sensitive.Rating);
            using BooruPreviewHttp preview = binding.CreatePreviewHttp(clock);
            BooruContentSettings safeSettings = new(BooruPostClaimRating.General, "", []);
            BooruWorkspaceContent safeOnly = new(new(BooruContentProfileState.Ready, safeSettings, new(1, safeSettings)));
            BooruHostPreviewPort previews = new(preview, sourceId, content: safeOnly);
            Assert.NotNull(sensitive.PreviewUrl);
            Assert.Null(await previews.LoadPreviewAsync(sensitive, default).WaitAsync(bound));
            Assert.Equal(2, network.Requests.Count);
            Assert.Null(await preview.LoadAsync(new("https://img3.gelbooru.com/thumbnails/fixture.jpg?api_key=synthetic")).WaitAsync(bound));
            Assert.Equal(2, network.Requests.Count);

            clock.Advance(spacing);
            BooruPostView general = BooruPostView.From(Assert.IsType<BooruPostSnapshot>(await search.ReadPostAsync(worker, id).WaitAsync(bound)).Post);
            Assert.Equal("103", GelbooruTransport.Field(network.Requests.Last().Url, "id"));
            Assert.Equal(BooruRating.General, general.Rating);
            Assert.Null(general.Original!.ExpectedSize);
            Task waitForSpacing = clock.ObserveDelay(spacing);
            Task<byte[]?> pendingPreview = previews.LoadPreviewAsync(general, default);
            await waitForSpacing.WaitAsync(bound);
            Assert.Equal(3, network.Requests.Count);
            clock.Advance(spacing);
            Assert.NotNull(await pendingPreview.WaitAsync(bound));
            Assert.Equal("img3.gelbooru.com", network.Requests.Last().Url.Host);

            clock.Advance(spacing);
            using HttpClient originals = binding.CreateOriginalMediaClient(binding.Transport);
            using (HttpResponseMessage original = await originals.GetAsync(general.Original.Url).WaitAsync(bound))
                Assert.Equal(HttpStatusCode.OK, original.StatusCode);
            Assert.Equal("img4.gelbooru.com", network.Requests.Last().Url.Host);

            clock.Advance(spacing);
            network.NextStatus = (HttpStatusCode)429;
            Assert.Null(await preview.LoadAsync(new("https://img3.gelbooru.com/thumbnails/throttle.jpg")).WaitAsync(bound));
            Assert.True(binding.Services.TryGetCooldown(sourceId, out DateTimeOffset retryAt));
            Assert.Equal(clock.GetUtcNow() + BooruHostHttp.MinimumCooldown, retryAt);
            Assert.False(binding.Services.TryGetCooldown("safebooruorg", out _));
            Assert.IsType<BooruSearchDeferred>(await search.SearchAsync(worker, sourceId, "scenery", 1));
            Assert.Equal(6, network.Requests.Count);

            clock.Advance(BooruHostHttp.MinimumCooldown);
            Assert.Equal(BooruAccountGrant.Foreground | BooruAccountGrant.Watcher,
                (await account.GrantAsync(BooruAccountGrant.Watcher, default)).Grants);
            network.NextStatus = HttpStatusCode.ServiceUnavailable;
            Task retryWaiting = clock.ObserveDelay(retry);
            Task<DanbooruWatcherSearchOutcome> checking = watcher.SearchAsync("scenery", "103", default);
            await retryWaiting.WaitAsync(bound);
            var cursor = network.Requests.Last();
            Assert.Equal("scenery id:<103", GelbooruTransport.Field(cursor.Url, "tags"));
            Assert.Equal("0", GelbooruTransport.Field(cursor.Url, "pid"));
            Assert.Equal(BooruAccountState.Anonymous, (await account.RevokeAsync().WaitAsync(bound)).State);
            Assert.Equal("source_unavailable", Assert.IsType<DanbooruWatcherSearchUnavailable>(await checking.WaitAsync(bound)).Code);
            clock.Advance(retry);
            Assert.Equal(7, network.Requests.Count);

            Assert.Equal(BooruAccountState.Saved, (await account.SaveAsync(Fields(userId), default)).State);
            Assert.Equal(BooruAccountGrant.Watcher, (await account.GrantAsync(BooruAccountGrant.Watcher, default)).Grants);
            Assert.Equal("account_required", Assert.IsType<BooruPostFailure>(await search.ReadPostAsync(worker, id)).Failure.Code);
            using IDanbooruWatcherSearchSession approved = ((IDanbooruWatcherSearchPort)watcherPort).OpenCheck();
            var result = Assert.IsType<DanbooruWatcherSearchSnapshot>(await approved.SearchAsync("scenery", "103", default).WaitAsync(bound));
            Assert.Equal("102", Assert.Single(result.Posts).PostId);
            Assert.True(result.IsEnd);

            var sent = network.Requests.ToArray();
            Assert.Equal(8, sent.Length);
            Assert.All(sent, request =>
            {
                Assert.StartsWith("MeowChan/", request.UserAgent);
                Assert.Contains("github.com/grassmann-it/MeowChan", request.UserAgent);
                Assert.False(request.HasCredentialsInHeaders);
                Assert.Equal(Uri.UriSchemeHttps, request.Url.Scheme);
                if (request.Url.Host == "gelbooru.com")
                {
                    Assert.Equal("/index.php", request.Url.AbsolutePath);
                    Assert.Equal("dapi", GelbooruTransport.Field(request.Url, "page"));
                    Assert.Equal("post", GelbooruTransport.Field(request.Url, "s"));
                    Assert.Equal("index", GelbooruTransport.Field(request.Url, "q"));
                    Assert.Equal(apiKey, GelbooruTransport.Field(request.Url, "api_key"));
                    Assert.Equal(userId, GelbooruTransport.Field(request.Url, "user_id"));
                }
                else Assert.Empty(request.Url.Query);
            });
            for (int index = 1; index < sent.Length; index++)
                Assert.True(sent[index].At - sent[index - 1].At >= spacing);

            Assert.True(session.SetBooruSiteEnabled("safebooruorg", true));
            Assert.IsType<BooruSearchSnapshot>(await search.SearchAsync(worker, "safebooruorg", "scenery", 1).WaitAsync(bound));
            var sibling = network.Requests.Last();
            Assert.Equal("safebooru.org", sibling.Url.Host);
            Assert.DoesNotContain("api_key", sibling.Url.Query);
            Assert.DoesNotContain("user_id", sibling.Url.Query);
            Assert.False(sibling.HasCredentialsInHeaders);
        }
        finally { await queue.StopAllAsync(); }
    }

    [Theory]
    [InlineData(PluginId, "danbooru.donmai.us", true)]
    [InlineData(PluginId, "other.invalid", false)]
    [InlineData("fixture.local.plugin", "danbooru.donmai.us", false)]
    [InlineData("fixture.local.plugin", "other.invalid", false)]
    public void DanbooruAccountScopeRequiresTheOfficialPluginAndCanonicalMetadataOrigin(string pluginId, string host, bool admitted)
    {
        SourceDescription source = new("danbooru", "Danbooru", new($"https://{host}/"), SourceCapabilities.PostSearch,
            [], [new(host, HttpHostPurpose.Metadata)], new("1", []), PostOrderKind.DecimalPostId)
        {
            Account = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("api-key", BooruAccountFieldKind.ApiKey, "API key", true)],
                BooruAccountOperations.Search, new Uri($"https://{host}/account"))
        };

        BooruAccountScope? scope = PluginSession.CreateBooruAccountScope(pluginId, "revision", source);

        if (admitted) Assert.Equal("https://danbooru.donmai.us", Assert.IsType<BooruAccountScope>(scope).Origin);
        else Assert.Null(scope);
    }

    [Fact]
    public void BooruAccountConsentShowsTheDestinationBeforeTheOneTimeSend() => BooruComponentDispatcher.Run(async () =>
    {
        const string canary = "MC-ui-credential+/%";
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using AccountTransport network = new();
        using HttpClient transport = network.Client();
        var descriptor = new BooruAccountDescriptor(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
            [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
            BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
            new Uri("https://danbooru.donmai.us/profile"));
        var source = new SourceDescription("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)], new("1", []))
            { Account = descriptor };
        BooruAccountScope scope = BooruAccountScope.Create(PluginId, "revision", source.SourceId, "default", source.BaseUri);
        BooruAccountBinding accounts = new(lease, new AccountStore());
        using BooruHostHttp http = new(transport, new RequestPolicyState(), [source]);
        var services = new BooruHostServices(new UnusedServices(), http, accounts, _ => scope);
        using var panel = new BooruAccountsPanel();
        Window window = new() { Content = panel, Width = 760, Height = 520 };
        window.Show();
        try
        {
            panel.ShowSources([new(source, descriptor, scope, accounts, services)]);
            window.UpdateLayout();
            TextBox login = ById<TextBox>(panel, "BooruAccountField-login");
            TextBox key = ById<TextBox>(panel, "BooruAccountField-key");
            Assert.NotEqual(default, key.PasswordChar);
            Assert.False(key.IsUndoEnabled);
            login.Text = "test-user";
            key.Text = canary;
            Click(ById<Button>(panel, "BooruAccountSave"));
            Button test = ById<Button>(panel, "BooruAccountTest");
            await BooruTestSupport.WaitAsync(() => test.IsEnabled, "the saved local account");
            Assert.Empty(network.Requests);
            Assert.True(string.IsNullOrEmpty(key.Text));

            Click(test);
            Window consent = Consent();
            string prompt = ById<TextBlock>(consent, "BooruAccountConsent.message").Text!;
            Assert.Contains("danbooru.donmai.us", prompt, StringComparison.Ordinal);
            Assert.Contains(Texts.T("booru.accounts.apiKey"), prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(canary, prompt, StringComparison.Ordinal);
            Assert.Empty(network.Requests);
            consent.Close(false);
            await BooruTestSupport.WaitAsync(() => test.IsEnabled, "the denied test to close");
            Assert.Empty(network.Requests);

            Click(test);
            Click(ById<Button>(Consent(), "BooruAccountConsent.accept"));
            TextBlock result = ById<TextBlock>(panel, "BooruAccountTestResult");
            await BooruTestSupport.WaitAsync(() => result.Text?.Contains(Texts.T("booru.accounts.reachable"), StringComparison.Ordinal) == true,
                "the visible test result");
            Assert.NotNull(Assert.Single(network.Requests).Authorization);
            Assert.Equal(BooruAccountGrant.None, (await accounts.GetStatusAsync(scope, descriptor)).Grants);
        }
        finally { window.Close(); }

        Window Consent() => Assert.Single(window.OwnedWindows, child => AutomationProperties.GetAutomationId(child) == "BooruAccountConsent");

        static T ById<T>(Control root, string id) where T : Control =>
            Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    private sealed class UnusedServices : IPluginHostServices
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SettingsExportAndProfileSnapshotsExcludeAccountsAndTheirReferences()
    {
        const string canary = "MC-backup-credential+/%";
        using TempDirectory root = new();
        string profile = Directory.CreateDirectory(Path.Combine(root.Path, "profile")).FullName;
        Config config = new() { DownloadPath = profile, AutomaticUpdateChecks = false };
        config.SaveConfig(profile);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        AccountStore keyring = new();
        BooruAccountBinding accounts = new(lease, keyring);
        BooruAccountScope scope = BooruAccountScope.Create(PluginId, "revision", "danbooru", "default",
            new Uri("https://danbooru.donmai.us/"));
        BooruAccountDescriptor descriptor = new(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
            [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
            BooruAccountOperations.Search, new Uri("https://danbooru.donmai.us/profile"));
        Assert.Equal(BooruAccountState.Ready, (await accounts.ConfirmAsync(scope, "test-user",
            System.Text.Encoding.UTF8.GetBytes(canary))).State);
        Assert.Equal(BooruAccountState.Saved, (await accounts.SaveAsync(scope, descriptor,
            new Dictionary<string, string> { ["login"] = "test-user", ["key"] = canary })).State);
        Assert.Equal(BooruAccountState.Ready, (await accounts.GrantAsync(scope, descriptor, BooruAccountGrant.Foreground)).State);
        Assert.Equal(2, Directory.GetFiles(profile).Count(file => BooruSecretReference.IsLocalProfileFile(Path.GetFileName(file))));
        string scopedReference = BooruSecretReference.FileName + "-" + scope.Slot;
        string pendingReference = scopedReference + ".pending-" + Guid.NewGuid().ToString("N");
        File.Copy(Path.Combine(profile, scopedReference), Path.Combine(profile, pendingReference));
        var payload = new Dictionary<string, byte[]>
        {
            ["booru-account-ref-notizen.txt"] = [0x10, 0x80, 0xf1],
            ["booru-account-ref.notes"] = [0x11, 0x81, 0xf2],
            [Path.Combine("booru-account-ref-archiv", "datei.txt")] = [0x12, 0x82, 0xf3],
            [Path.Combine(BooruSecretReference.FileName + "-" + new string('A', 64), BooruSecretReference.FileName)] = [0x13, 0x83, 0xf4]
        };
        foreach (var (name, bytes) in payload)
        {
            string path = Path.Combine(profile, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        string export = SettingsTransfer.Export(config).ToJsonString();
        AssertClean(export);

        ProfileManifest manifest = ProfileManifest.New(Guid.NewGuid(), ProfileManifest.Ready,
            new Dictionary<string, ProfilePartFormat>(), []);
        foreach (bool upgrade in new[] { false, true })
        {
            string backup = Directory.CreateDirectory(Path.Combine(root.Path, "backups", upgrade ? "upgrade" : "manual")).FullName;
            ProfileSnapshot snapshot = upgrade ? ProfileSnapshot.CaptureUpgrade(lease, backup, manifest, profile,
                _ => long.MaxValue, default) : ProfileSnapshot.CaptureManual(lease, backup, manifest, profile, _ => long.MaxValue, default);
            snapshot.Write(backup);
            Assert.DoesNotContain(snapshot.Files, file => BooruSecretReference.IsLocalProfileFile(file.Name));
            AssertClean(File.ReadAllText(Path.Combine(backup, ProfileSnapshot.FileName)));
            foreach (var (name, bytes) in payload)
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(backup, ProfileSnapshot.DataName, name)));
            foreach (string file in Directory.EnumerateFiles(Path.Combine(backup, ProfileSnapshot.DataName), "*", SearchOption.AllDirectories))
                AssertClean(File.ReadAllText(file));
            string restored = Path.Combine(root.Path, upgrade ? "working-copy" : "restored-profile");
            ProfileSnapshot.Read(backup).Restore(backup, restored, default);
            foreach (var (name, bytes) in payload)
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(restored, name)));
            using ProfileLease reopened = ProfileLease.Acquire(restored);
            Assert.Null(BooruSecretReference.Read(reopened));
            Assert.Equal(BooruAccountState.Anonymous, (await new BooruAccountBinding(reopened, keyring)
                .GetStatusAsync(scope, descriptor)).State);

            if (!upgrade)
            {
                // Legacy backups may already have a file with this exact name in their verified inventory.
                byte[] legacyPayload = [0x14, 0x84, 0xf5];
                File.WriteAllBytes(Path.Combine(backup, ProfileSnapshot.DataName, BooruSecretReference.FileName), legacyPayload);
                var legacyFile = new ProfileSnapshotFile(BooruSecretReference.FileName, legacyPayload.Length,
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(legacyPayload)));
                (snapshot with { Files = snapshot.Files.Append(legacyFile).OrderBy(file => file.Name, StringComparer.Ordinal).ToArray() })
                    .Write(backup);
                string legacyRestored = Path.Combine(root.Path, "restored-legacy");
                ProfileSnapshot.Read(backup).Restore(backup, legacyRestored);
                Assert.Equal(legacyPayload, File.ReadAllBytes(Path.Combine(legacyRestored, legacyFile.Name)));
            }
        }

        static void AssertClean(string text)
        {
            Assert.DoesNotContain(canary, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Uri.EscapeDataString(canary), text, StringComparison.Ordinal);
            Assert.DoesNotContain(JsonSerializer.Serialize(canary), text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(canary)), text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheRealPluginWorkerServesTheWindowAndADisabledPluginComposesNothingAfterRestart()
    {
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        DanbooruStubPost post = stub.Add(new(7001, Color: 0xFFE0A030));
        stub.Publish("cat_ears", post.Id);
        Configure(profile.Path); // a fresh profile directory first gets its settings, then the local plugin
        StageDanbooru(profile.Path);

        DesktopSessionHost host = Create(profile.Path, stub);
        try
        {
            await host.StartAsync().WaitAsync(Deadline);
            Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
            Assert.NotNull(host.Plugins!.Booru);
            Assert.DoesNotContain(host.Plugins.Sources, source => source.Name == "danbooru"); // never a chan board adapter
            PluginProfileSnapshot plugins = await host.Plugins.ProfileStore.ReadAsync();
            PluginActivationSnapshot danbooru = Assert.Single(plugins.Plugins, plugin => plugin.PluginId == PluginId);
            Assert.NotNull(danbooru.Active);
            Assert.True(danbooru.Enabled);
            Assert.Null(host.Plugins.StartupRepairWarning);
            await BooruCompositionHostTests.WaitAsync(() => host.BooruServices != null, "the composition from the real plugin");
            Assert.Empty(stub.Requests);
            BooruWorkbenchServices services = host.BooruServices!;
            BooruWorkspaceContent content = Assert.IsType<BooruWorkspaceContent>(host.BooruContent);
            await host.SaveBooruContentAsync(new(content.Snapshot, BooruPostClaimRating.General, ""));

            BooruCallResult<BooruResultPage> result = await services.Search.SearchAsync("cat_ears", 1, BooruSearchModel.PageSize, CancellationToken.None).WaitAsync(Deadline);
            Assert.True(result.Status == BooruCallStatus.Ok, result.Status + " " + result.Code);
            BooruPostView found = Assert.Single(result.Value!.Posts);
            Assert.Equal("7001", found.PostId);
            Assert.Contains(host.Plugins.Runtime.GetSnapshots(), worker => worker.ProcessId is > 0);
            Assert.Equal(post.Preview, await services.Previews.LoadPreviewAsync(found, CancellationToken.None).WaitAsync(Deadline));
            Assert.Equal(BooruLoadStatus.Queued,
                (await services.Queue.LoadOriginalAsync(found, BooruLoadOrigin.Search, CancellationToken.None).WaitAsync(Deadline)).Status);
            await BooruCompositionHostTests.WaitAsync(async () => (await services.Queue.GetLocalStatesAsync(new[] { "7001" }, CancellationToken.None))
                .GetValueOrDefault("7001") == BooruLocalState.Loaded, "the original from the real worker path");
            Assert.Equal(1, stub.OriginalRequests);
            Assert.Equal(1, stub.MetadataRequests);
            Assert.Empty(stub.Violations);

            // Disabling the plugin hides the window at once and stops the worker path.
            plugins = await host.Plugins.ProfileStore.ReadAsync();
            await host.Plugins.ProfileStore.SetEnabledAsync(PluginId, false, plugins.Revision);
            Assert.DoesNotContain(host.ActiveBooruServices, active => active.Search.ProviderId == services.Search.ProviderId);
            Assert.Equal(BooruCallStatus.Unavailable,
                (await services.Search.SearchAsync("cat_ears", 1, BooruSearchModel.PageSize, CancellationToken.None).WaitAsync(Deadline)).Status);
            Assert.Equal(1, stub.MetadataRequests);
        }
        finally { await StopAsync(host); }

        DesktopSessionHost restarted = Create(profile.Path, stub);
        try
        {
            await restarted.StartAsync().WaitAsync(Deadline);
            Assert.True(restarted.State == DesktopSessionState.Ready, restarted.StartupError);
            Assert.NotNull(restarted.Plugins!.Booru);
            await Task.Delay(500);
            Assert.Null(restarted.BooruComposition);
            Assert.DoesNotContain(restarted.ActiveBooruServices, active => active.Search.ProviderId == "danbooru");
            Assert.Equal(1, stub.MetadataRequests);
        }
        finally { await StopAsync(restarted); }
    }

    [Released110DanbooruProfileFact]
    public async Task ReleasedDanbooruFamilyExpansionRequiresReviewAndCanRunTheReleasedBuildAfterRollback()
    {
        string releasedProfile = Environment.GetEnvironmentVariable(ReleasedProfileVariable)!;
        string fixtureStatePath = new PluginProfileStore(releasedProfile).StorePath;
        byte[] fixtureState = await File.ReadAllBytesAsync(fixtureStatePath);
        using TempDirectory profile = new();
        using DanbooruStub stub = new();
        Configure(profile.Path);
        var store = new PluginProfileStore(profile.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(store.StorePath)!);
        // Keep delivery proofs and path-derived IDs in the original envelope, but only
        // open a profile-store lock on the isolated copy. Other families are out of scope.
        await File.WriteAllBytesAsync(store.StorePath, fixtureState);
        PluginProfileSnapshot released = await store.ReadAsync();
        PluginActivationSnapshot old = Danbooru(released);
        PluginReleaseSnapshot prior = Assert.IsType<PluginReleaseSnapshot>(old.Active);
        const string releasedHash = "10eaae9cb54a21eee157887e09bce0fdd791a5ba739c980a8b301ee6e3420f27";
        string oldManifest = Assert.Single(old.Candidates, item => item.CandidateId == prior.CandidateId).CandidatePath!;
        Assert.Equal(DanbooruManifest, Path.GetFileName(oldManifest));
        Assert.Equal(releasedHash, ManifestAssemblyHash(oldManifest));
        Assert.Equal(releasedHash, prior.Artifact.AssemblySha256);
        Assert.Equal(releasedHash, AssemblyHash(prior.Artifact.AssemblyPath));
        Assert.Null(old.Pinned);
        Assert.DoesNotContain(released.Grants, grant => grant.PluginId == PluginId);
        Assert.True(old.Enabled);

        string newManifest = Path.Combine(ProcessEntry.PayloadDirectory(), "plugins", DanbooruManifest);
        string assemblyHash = ManifestAssemblyHash(newManifest);
        Assert.NotEqual(oldManifest, newManifest);
        Assert.NotEqual(releasedHash, assemblyHash);

        Assert.Equal("1.1.0", prior.Description.SdkVersion);
        Assert.Equal("danbooru", Assert.Single(prior.Description.Sources).SourceId);
        DesktopSessionHost reviewHost = Create(profile.Path, stub);
        try
        {
            await reviewHost.StartAsync().WaitAsync(Deadline);
            Assert.True(reviewHost.State == DesktopSessionState.Ready, reviewHost.StartupError);
            var profileStore = reviewHost.Plugins!.ProfileStore;
            var blocked = Danbooru(await profileStore.ReadAsync());
            Assert.Null(blocked.Active);
            if (blocked.Pending is { } pending)
                Assert.Equal(prior.ExecutionRevision, pending.ExecutionRevision);
            Assert.Equal(prior.ExecutionRevision, blocked.LastGood!.ExecutionRevision);
            var preview = await profileStore.PreviewBundledRepairsAsync();
            var row = Assert.Single(preview.Rows, item => item.PluginId == PluginId);
            Assert.True(PluginsPage.TryReadBundledChangeReview(row, out var review));
            Assert.Equal("aibooru", review.AddedSourceId);
            var target = Assert.Single(blocked.Candidates, item => item.CandidateId == row.NewCandidateId);
            Assert.True(target.IsPresent);
            Assert.Equal(newManifest, target.CandidatePath);
            Assert.Equal(assemblyHash, target.Artifact!.AssemblySha256);
            var configuration = new MeowChan.Desktop.Plugins.BundledPluginChangeDraft(review).Configuration(out var errors);
            Assert.Empty(errors);
            var confirmed = Danbooru(await profileStore.ConfirmBundledChangeAsync(row, configuration, true, true, preview.ProfileRevision));
            Assert.Null(confirmed.Active);
            Assert.Equal(target.Artifact.ExecutionRevision, confirmed.Pending!.ExecutionRevision);
            Assert.Empty(stub.Requests);
        }
        finally { await StopAsync(reviewHost); }

        string? revision = null;
        for (int start = 0; start < 2; start++)
        {
            DesktopSessionHost host = Create(profile.Path, stub);
            try
            {
                await host.StartAsync().WaitAsync(Deadline);
                Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);
                await BooruCompositionHostTests.WaitAsync(() => host.BooruServices != null, "Booru services after the packaged upgrade");
                var plugins = host.Plugins!;
                PluginProfileSnapshot state = await plugins.ProfileStore.ReadAsync();
                PluginActivationSnapshot current = Danbooru(state);
                PluginReleaseSnapshot active = Assert.IsType<PluginReleaseSnapshot>(current.Active);
                Assert.Equal(newManifest, Assert.Single(current.Candidates, item => item.CandidateId == active.CandidateId).CandidatePath);
                Assert.Equal(assemblyHash, active.Artifact.AssemblySha256);
                Assert.Equal(prior.CandidateId, current.SelectedCandidateId);
                Assert.NotEqual(prior.ExecutionRevision, active.ExecutionRevision);
                Assert.Equal(revision ??= active.ExecutionRevision, active.ExecutionRevision);
                Assert.Equal(prior.ExecutionRevision, current.LastGood!.ExecutionRevision);
                Assert.Equal(releasedHash, current.LastGood.Artifact.AssemblySha256);
                Assert.Equal("1.2.0", active.Description.SdkVersion);
                Assert.Equal(["danbooru", "aibooru"], active.Description.Sources.Select(source => source.SourceId));
                Assert.True(plugins.BooruSources["danbooru"].IsSourceEnabled);
                Assert.False(plugins.BooruSources["aibooru"].IsSourceEnabled);
                Assert.False(state.SelectedSourceOwners.ContainsKey("aibooru"));
                Assert.Null(current.Pinned);
                // Unrelated candidates in the released profile may still offer repairs.
                Assert.Null(current.Problem);
                Assert.DoesNotContain((await plugins.ProfileStore.PreviewBundledRepairsAsync()).Rows,
                    row => row.PluginId == PluginId && (row.CanConfirm || row.CanReauthorize || row.CanReviewChanges));
                Assert.DoesNotContain((await plugins.ProfileStore.PreviewBundledReselectionsAsync()).Rows,
                    row => row.PluginId == PluginId && row.CanConfirm);
                Assert.Empty(stub.Requests);
                if (start == 1)
                {
                    var selection = Danbooru(await plugins.ProfileStore.SelectRollbackAsync(PluginId, state.Revision));
                    Assert.Equal(active.ExecutionRevision, selection.Active!.ExecutionRevision);
                    Assert.Equal(prior.ExecutionRevision, selection.Pending!.ExecutionRevision);
                    Assert.Equal(prior.ExecutionRevision, selection.Pinned!.ExecutionRevision);
                }
            }
            finally { await StopAsync(host); }
        }

        DesktopSessionHost rolledBack = Create(profile.Path, stub);
        try
        {
            await rolledBack.StartAsync().WaitAsync(Deadline);
            Assert.True(rolledBack.State == DesktopSessionState.Ready, rolledBack.StartupError);
            var plugins = rolledBack.Plugins!;
            var state = await plugins.ProfileStore.ReadAsync();
            PluginActivationSnapshot current = Danbooru(state);
            var restored = Assert.IsType<PluginReleaseSnapshot>(current.Active);
            Assert.Equal(prior.ExecutionRevision, restored.ExecutionRevision);
            Assert.Equal(prior.ExecutionRevision, current.Pinned!.ExecutionRevision);
            Assert.Equal(prior.CandidateId, current.SelectedCandidateId);
            Assert.Null(current.Pending);
            Assert.Equal("1.1.0", restored.Description.SdkVersion);
            Assert.Equal("danbooru", Assert.Single(restored.Description.Sources).SourceId);
            Assert.Equal(releasedHash, restored.Artifact.AssemblySha256);
            Assert.Equal(releasedHash, AssemblyHash(restored.Artifact.AssemblyPath));
            Assert.Equal(PluginId, state.SelectedSourceOwners["danbooru"]);
            Assert.False(state.SelectedSourceOwners.ContainsKey("aibooru"));
            Assert.False(plugins.BooruSources.ContainsKey("aibooru"));
            Assert.DoesNotContain(plugins.GetBooruAccounts(), account => account.Source.SourceId is "danbooru" or "aibooru");
            await BooruCompositionHostTests.WaitAsync(() => rolledBack.BooruComposition?.IsAvailable == true, "the restored Danbooru workbench");
            Assert.Empty(stub.Requests);
            var post = stub.Add(new(7001));
            var read = await rolledBack.BooruComposition!.Services.Search.ReadPostAsync(post.PostId, default).WaitAsync(Deadline);
            Assert.True(read.Status == BooruCallStatus.Ok, $"Released worker post read: {read.Status} {read.Code}");
            Assert.Equal(post.PostId, read.Value!.PostId);
            var worker = Assert.Single(plugins.GetProductionWorkerSnapshots(), item => item.PluginId == PluginId).Worker;
            Assert.True(worker.ProcessId is > 0);
            Assert.Equal(prior.ExecutionRevision, worker.Identity.ExecutionRevision);
            Assert.Equal(prior.Configuration.Revision, worker.Identity.ConfigurationRevision);
            Assert.Equal("https://danbooru.donmai.us/posts/7001.json", Assert.Single(stub.Requests));
            Assert.Empty(stub.Violations);
        }
        finally { await StopAsync(rolledBack); }
        Assert.Equal(fixtureState, await File.ReadAllBytesAsync(fixtureStatePath));

        static string AssemblyHash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
    }

    private static PluginActivationSnapshot Danbooru(PluginProfileSnapshot state) =>
        Assert.Single(state.Plugins, plugin => plugin.PluginId == PluginId);

    private static void StageDanbooru(string profile)
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "plugins", DanbooruManifest))) return;
        string plugins = Path.Combine(profile, "plugins");
        Directory.CreateDirectory(plugins);
        File.Copy(DanbooruTestPlugin.SourcePath, Path.Combine(plugins, "Danbooru.cs"));
    }

    private static string ManifestAssemblyHash(string file)
    {
        Assert.True(File.Exists(file), file);
        return JsonSerializer.Deserialize<PluginBundleManifest>(File.ReadAllBytes(file))!.AssemblySha256;
    }

    private static void Configure(string profile) => new Config
    {
        DownloadPath = Path.Combine(profile, "media"), DownloadsPaused = false, SaveUrlsOnExit = true,
        AutomaticUpdateChecks = false, MinimizeToTray = false, CloseToTray = false,
        MaxParallelDownloads = 1, RecheckTimer = 3600, MinimumFreeSpaceGiB = 0
    }.SaveConfig(profile);

    private static DesktopSessionHost Create(string profile, DanbooruStub stub)
    {
        Directory.CreateDirectory(Path.Combine(profile, "media"));
        return new DesktopSessionHost(profile, providers: null,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, stub.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: stub.Client);
    }

    private static async Task StopAsync(DesktopSessionHost host)
    {
        await host.StopAsync().WaitAsync(Deadline);
        await host.DisposeAsync();
    }

    private sealed class AccountTransport(bool retryFirst = false) : HttpMessageHandler
    {
        private TaskCompletionSource? _holdNextResponse;
        private int _retry = retryFirst ? 1 : 0;
        internal System.Collections.Concurrent.ConcurrentQueue<(Uri Url, AuthenticationHeaderValue? Authorization, string UserAgent)> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false);
        internal Task HoldNextResponse() => (_holdNextResponse = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue((request.RequestUri!, request.Headers.Authorization, request.Headers.UserAgent.ToString()));
            if (Interlocked.Exchange(ref _retry, 0) == 1)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    { Headers = { RetryAfter = new(TimeSpan.FromSeconds(30)) } };
            if (Interlocked.Exchange(ref _holdNextResponse, null) is { } held)
            {
                held.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", null, "application/json") };
        }
    }

    private sealed class GelbooruClock : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new();
        private DelayObservation? _observation;

        private sealed record DelayObservation(TimeSpan Delay, TaskCompletionSource Seen);

        internal Task ObserveDelay(TimeSpan delay)
        {
            var observation = new DelayObservation(delay, new(TaskCreationOptions.RunContinuationsAsynchronously));
            Volatile.Write(ref _observation, observation);
            return observation.Seen.Task;
        }

        internal void Advance(TimeSpan by) => _clock.Advance(by);
        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
        public override long GetTimestamp() => _clock.GetTimestamp();
        public override long TimestampFrequency => _clock.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _clock.CreateTimer(callback, state, dueTime, period);
            if (Volatile.Read(ref _observation) is { } observation && dueTime == observation.Delay)
                observation.Seen.TrySetResult();
            return timer;
        }
    }

    private sealed class GelbooruTransport(TimeProvider clock) : HttpMessageHandler
    {
        private int _nextStatus;
        internal HttpStatusCode NextStatus { set => Volatile.Write(ref _nextStatus, (int)value); }

        internal System.Collections.Concurrent.ConcurrentQueue<(Uri Url, string UserAgent, bool HasCredentialsInHeaders, DateTimeOffset At)> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false);

        internal static string? Field(Uri uri, string name) =>
            uri.Query.TrimStart('?').Split('&').Where(pair => pair.StartsWith(name + "=", StringComparison.Ordinal))
                .Select(pair => Uri.UnescapeDataString(pair[(name.Length + 1)..])).SingleOrDefault();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri uri = request.RequestUri!;
            Requests.Enqueue((uri, request.Headers.UserAgent.ToString(), request.Headers.Contains("Authorization")
                || request.Headers.Contains("Proxy-Authorization") || request.Headers.Contains("Cookie"), clock.GetUtcNow()));
            int status = Interlocked.Exchange(ref _nextStatus, 0);
            if (status != 0)
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                    { Headers = { RetryAfter = new(TimeSpan.FromSeconds(30)) } });
            if (uri.Host is "img3.gelbooru.com" or "img4.gelbooru.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("GIF89a"u8.ToArray()) });

            string body = Field(uri, "id") == "103" ? """
                {"post":[{"id":103,"rating":"general","tags":"scenery","preview_url":"https://img3.gelbooru.com/thumbnails/fixture.jpg","file_url":"https://img4.gelbooru.com/images/fixture.png"}]}
                """ : Field(uri, "tags") is "scenery" or "scenery id:<103" ? """
                [{"id":102,"rating":"s","tags":"scenery","preview_url":"https://img3.gelbooru.com/thumbnails/sensitive.jpg"}]
                """ : "[]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, null, "application/json") });
        }
    }

    private sealed class AccountStore : IBooruSecretStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _secrets = new();
        internal int Reads;

        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            _secrets[target] = secret.ToArray();
            return SecretStoreStatus.Available;
        }

        public SecretStoreRead Read(string target, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Reads);
            return _secrets.TryGetValue(target, out byte[]? secret)
                ? new(SecretStoreStatus.Available, secret.ToArray()) : new(SecretStoreStatus.Missing);
        }

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken) =>
            _secrets.TryRemove(target, out _) ? SecretStoreStatus.Available : SecretStoreStatus.Missing;
    }
}

public sealed class Released110DanbooruProfileFactAttribute : FactAttribute
{
    public Released110DanbooruProfileFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(BooruPluginRuntimeCompositionTests.ReleasedProfileVariable)))
            Skip = "Requires a fresh profile created by the v1.1.0 release and a staged current Danbooru bundle.";
    }
}
