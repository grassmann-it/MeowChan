using System.Collections.Concurrent;
using System.Net;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruSourceActivationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task E621SiteSwitchCancelsPendingRetryAndReleasesTheFamilyGate(bool reenable)
    {
        TimeSpan bound = TimeSpan.FromSeconds(10);
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using CountingTransport network = new(retryFirstE621: true);
        FakeTimeProvider clock = new();
        await StageE621FamilyAsync(profile.Path);

        Config config = new();
        await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            await session.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(180));
            Assert.True(session.SetBooruSiteEnabled("e621", true));
            BooruProviderBinding e621 = session.BooruSources["e621"];
            BooruProviderBinding e926 = session.BooruSources["e926"];
            BooruJob firstJob = e621.Services.OpenJob();
            BooruJob siblingJob = e926.Services.OpenJob();
            try
            {
                DateTimeOffset started = clock.GetUtcNow();
                Task<HostHttpResult> first = Send(e621, firstJob);
                Assert.Equal("e621.net", Assert.Single(network.Hosts));
                Assert.False(first.IsCompleted);
                Task<HostHttpResult> sibling = Send(e926, siblingJob);
                Assert.False(sibling.IsCompleted);
                clock.Advance(TimeSpan.FromSeconds(1)); // Normal family pacing, with 29s left on the retry timer.

                Assert.True(session.SetBooruSiteEnabled("e621", false));
                if (reenable) Assert.True(session.SetBooruSiteEnabled("e621", true));

                Assert.Equal("source_unavailable", Assert.IsType<HostHttpFailure>(await first.WaitAsync(bound)).Failure.Code);
                Assert.Equal(200, Assert.IsType<HostHttpResponse>(await sibling.WaitAsync(bound)).StatusCode);
                Assert.Equal(started.AddSeconds(1), clock.GetUtcNow());
                clock.Advance(TimeSpan.FromSeconds(30));
                Assert.Equal(new[] { "e621.net", "e926.net" }, network.Hosts);
                Assert.Equal(1, firstJob.Sends);
                Assert.Equal(1, siblingJob.Sends);
            }
            finally
            {
                e621.Services.CloseJob(firstJob);
                e926.Services.CloseJob(siblingJob);
            }
        }
        finally { await queue.StopAllAsync(); }

        static Task<HostHttpResult> Send(BooruProviderBinding binding, BooruJob job)
        {
            BooruSearchRequest search = new(binding.Source.SourceId, "cat", 1, 10);
            PluginOperationContext context = binding.Services.BindOperation(job.Operation, search, binding.Source, CancellationToken.None);
            return binding.Services.SendHttpAsync(new(search.SourceId, HostHttpMethod.Get,
                new(binding.Source.BaseUri, "posts.json?tags=cat&page=1&limit=10")), context, CancellationToken.None);
        }
    }

    [Fact]
    public async Task BoundE621OperationKeepsItsGenerationBeforeTheFirstHttpCallback()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using CountingTransport network = new(retryFirstE621: true);
        FakeTimeProvider clock = new();
        await StageE621FamilyAsync(profile.Path);
        Config config = new();
        await using DownloadQueue queue = new(config.MaxParallelDownloads, config.BandwidthLimiter);
        try
        {
            await using PluginSession session = new(profile.Path, lease, config, queue, Serilog.Core.Logger.None,
                transportFactory: network.Client, httpClock: clock);
            await session.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(180));
            Assert.True(session.SetBooruSiteEnabled("e621", true));
            BooruProviderBinding e621 = session.BooruSources["e621"];
            BooruHostServices services = session.BooruSources["e926"].Services;
            BooruJob job = services.OpenJob();
            try
            {
                BooruSearchRequest search = new("e621", "cat", 1, 10);
                HostHttpRequest request = new("e621", HostHttpMethod.Get,
                    new(e621.Source.BaseUri, "posts.json?tags=cat&page=1&limit=10"));
                PluginOperationContext stale = services.BindOperation(job.Operation, search, e621.Source, CancellationToken.None);
                Assert.True(session.SetBooruSiteEnabled("e621", false));
                PluginOperationContext boundWhileOff = services.BindOperation(job.Operation, search, e621.Source, CancellationToken.None);
                Assert.True(session.SetBooruSiteEnabled("e621", true));

                TimeSpan bound = TimeSpan.FromSeconds(10);
                Assert.Equal("source_unavailable", Assert.IsType<HostHttpFailure>(
                    await services.SendHttpAsync(request, stale, CancellationToken.None).WaitAsync(bound)).Failure.Code);
                Assert.Equal("source_unavailable", Assert.IsType<HostHttpFailure>(
                    await services.SendHttpAsync(request, boundWhileOff, CancellationToken.None).WaitAsync(bound)).Failure.Code);
                Assert.Empty(network.Hosts);
                Assert.Equal(0, job.Sends);

                PluginOperationContext current = services.BindOperation(job.Operation, search, e621.Source, CancellationToken.None);
                Task<HostHttpResult> pending = services.SendHttpAsync(request, current, CancellationToken.None);
                Assert.Equal("e621.net", Assert.Single(network.Hosts));
                Assert.False(pending.IsCompleted);
                Assert.True(session.SetBooruSiteEnabled("e621", true));
                clock.Advance(TimeSpan.FromSeconds(30));
                Assert.Equal(200, Assert.IsType<HostHttpResponse>(await pending.WaitAsync(bound)).StatusCode);
                Assert.Equal(new[] { "e621.net", "e621.net" }, network.Hosts);
                Assert.Equal(2, job.Sends);
            }
            finally { services.CloseJob(job); }
        }
        finally { await queue.StopAllAsync(); }
    }

    [Fact]
    public void SiteSwitchesControlTransportAndPersistAcrossTabRestore() => BooruComponentDispatcher.Run(async () =>
    {
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using CountingTransport network = new();
        string plugins = Path.Combine(profile.Path, "plugins");
        string media = Path.Combine(profile.Path, "media");
        new Config
        {
            DownloadPath = media, FirstRunSetupVersion = 1, AutomaticUpdateChecks = false,
            RestoreBooruSearchTabs = true, WorkspaceMode = "Advanced"
        }.SaveConfig(profile.Path);
        Directory.CreateDirectory(plugins);
        Directory.CreateDirectory(media);
        // Keep this anonymous switch fixture independent of the bundled required-account profile.
        List<string> fixtureSources = ["DescribeSource(\"gelbooru.com\", \"gelbooru.com\"), DescribeSource(\"safebooru\", \"safebooru.org\")"];
        string delivered = Path.Combine(AppContext.BaseDirectory, "plugins");
        if (!File.Exists(Path.Combine(delivered, "MeowChan.Plugin.E621.plugin.json")))
            fixtureSources.Add("DescribeSource(\"e621\", \"e621.net\"), DescribeSource(\"e926\", \"e926.net\")");
        BooruComponentDispatcher.Checkpoint("writing TestBooru fixture plugin");
        await File.WriteAllTextAsync(Path.Combine(plugins, "TestBooru.cs"),
            FixturePlugin.Replace("SOURCE_DECLARATIONS", string.Join(", ", fixtureSources), StringComparison.Ordinal),
            cancellation);

        DesktopSessionHost Create() => new(profile.Path, providers: null,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, network.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: network.Client);

        BooruComponentDispatcher.Checkpoint("creating initial desktop session host and main window");
        await using (DesktopSessionHost host = Create())
        {
            try
            {
                await using (MainWindow window = new(host) { Classes = { MotionPolicy.OffClass } })
                {
                    try
                    {
                        BooruComponentDispatcher.Checkpoint("showing main window and awaiting startup restore");
                        window.Show();
                        window.PlatformImpl!.Activated?.Invoke();
                        await window.StartupTimingRestoreTask.WaitAsync(cancellation);
                        BooruReviewTestPlatform.Resize(window, 1920);
                        BooruComponentDispatcher.Checkpoint("waiting for initial safebooru source");
                        await WaitForSourceAsync(host, "safebooru", cancellation);
                        Assert.Contains(host.ActiveBooruServices, services => services.Search.ProviderId == "e926");
                        Assert.DoesNotContain(host.ActiveBooruServices, services => services.Search.ProviderId is "e621" or "gelbooru.com");
                        Assert.Empty(network.Hosts);

                        await SearchFromSiblingWorkerAsync(host, "e926", "e621", cancellation);
                        await SearchFromSiblingWorkerAsync(host, "safebooru", "gelbooru.com", cancellation);
                        Assert.Empty(network.Hosts);

                        BooruComponentDispatcher.Checkpoint("saving Booru content rating");
                        BooruWorkspaceContent content = Assert.IsType<BooruWorkspaceContent>(host.BooruContent);
                        await host.SaveBooruContentAsync(new(content.Snapshot, BooruPostClaimRating.Sensitive, "")).WaitAsync(cancellation);
                        Button navigation = FindButton(window, "SourcesNavigationButton");
                        BooruComponentDispatcher.Checkpoint("waiting for Sources navigation button");
                        await WaitAsync(() => navigation.IsEffectivelyVisible && navigation.IsEffectivelyEnabled, "Plugins navigation", cancellation);
                        Click(navigation);
                        window.UpdateLayout();
                        SourcesPage sources = Assert.Single(window.GetVisualDescendants().OfType<SourcesPage>(), page => page.IsEffectivelyVisible);
                        BooruComponentDispatcher.Checkpoint("activating Sources page plugin inventory");
                        await sources.ActivateAsync().WaitAsync(cancellation);
                        BooruComponentDispatcher.Checkpoint("enabling e621 site switch");
                        await ToggleAsync(sources, "e621", enable: true, cancellation);
                        BooruComponentDispatcher.Checkpoint("waiting for e621 source composition");
                        await WaitForSourceAsync(host, "e621", cancellation);
                        BooruWorkbenchServices e621 = Source(host, "e621");
                        BooruComponentDispatcher.Checkpoint("searching enabled e621 source");
                        Assert.Equal(BooruCallStatus.Ok, (await e621.Search.SearchAsync("cat", 1, 10, cancellation)).Status);
                        Assert.Equal("e621.net", Assert.Single(network.Hosts));

                        BooruComponentDispatcher.Checkpoint("enabling gelbooru.com site switch");
                        await ToggleAsync(sources, "gelbooru.com", enable: true, cancellation);
                        BooruComponentDispatcher.Checkpoint("waiting for gelbooru.com source composition");
                        await WaitForSourceAsync(host, "gelbooru.com", cancellation);
                        BooruWorkbenchServices gelbooru = Source(host, "gelbooru.com");
                        BooruComponentDispatcher.Checkpoint("searching enabled gelbooru.com source");
                        Assert.Equal(BooruCallStatus.Ok, (await gelbooru.Search.SearchAsync("cat", 1, 10, cancellation)).Status);
                        Assert.Equal(new[] { "e621.net", "gelbooru.com" }, network.Hosts);

                        // A sibling worker shares the host transport, outside the disabled site's workbench lifetime.
                        BooruProviderBinding sibling = host.Plugins!.BooruSources["safebooru"];
                        BooruComponentDispatcher.Checkpoint("resolving safebooru sibling worker for held transport");
                        IPluginWorkerClient? worker = await sibling.GetWorkerAsync(cancellation);
                        Assert.NotNull(worker);
                        BooruSearchService search = new(sibling.Services);
                        using CancellationTokenSource heldSearch = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                        Task entered = network.HoldNextGelbooru();
                        BooruComponentDispatcher.Checkpoint("starting held gelbooru.com search on safebooru sibling worker");
                        Task<BooruSearchResult> pending = search.SearchAsync(worker, "gelbooru.com", "dog", 1, heldSearch.Token);
                        try
                        {
                            try
                            {
                                BooruComponentDispatcher.Checkpoint("waiting for gelbooru.com request to enter held transport");
                                await entered.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
                                BooruComponentDispatcher.Checkpoint("disabling gelbooru.com while transport request is held");
                                await ToggleAsync(sources, "gelbooru.com", enable: false, cancellation);
                            }
                            finally
                            {
                                BooruComponentDispatcher.RecordPhase("releasing held gelbooru.com transport");
                                network.ReleaseGelbooru();
                            }
                            BooruComponentDispatcher.Checkpoint("awaiting failed held gelbooru.com search");
                            Assert.IsType<BooruSearchFailure>(await pending);
                        }
                        finally
                        {
                            if (!pending.IsCompleted)
                            {
                                BooruComponentDispatcher.RecordPhase("canceling unfinished held gelbooru.com search");
                                heldSearch.Cancel();
                                network.ReleaseGelbooru();
                                try { await pending; }
                                catch (OperationCanceledException) when (heldSearch.IsCancellationRequested) { }
                            }
                        }

                        Assert.DoesNotContain(host.ActiveBooruServices, services => services.Search.ProviderId == "gelbooru.com");
                        BooruComponentDispatcher.Checkpoint("verifying stale gelbooru.com ports return unavailable");
                        await AssertStalePortsUnavailableAsync(gelbooru, cancellation);
                        Assert.Equal(new[] { "e621.net", "gelbooru.com", "gelbooru.com" }, network.Hosts);

                        BooruComponentDispatcher.Checkpoint("writing Booru search tabs before restart");
                        host.CreateBooruSearchTabStore().Write(new(0, [new("e621", null, null, "cat"), new("gelbooru.com", null, null, "cat")]));
                    }
                    finally
                    {
                        BooruComponentDispatcher.RecordPhase("disposing main window");
                    }
                }
            }
            finally
            {
                BooruComponentDispatcher.RecordPhase("disposing initial desktop session host");
            }
        }

        BooruComponentDispatcher.Checkpoint("starting restarted desktop session host");
        await using (DesktopSessionHost restarted = Create())
        {
            try
            {
                await restarted.StartAsync().WaitAsync(cancellation);
                BooruComponentDispatcher.Checkpoint("waiting for e621 source after restart");
                await WaitForSourceAsync(restarted, "e621", cancellation);
                IReadOnlyList<BooruWorkbenchServices> active = restarted.ActiveBooruServices;
                using (BooruPage page = new(Source(restarted, "e621"), active))
                {
                    try
                    {
                        BooruComponentDispatcher.Checkpoint("restoring Booru search tabs after restart");
                        await page.RestoreSearchTabs(restarted.CreateBooruSearchTabStore(), restarted.Config).WaitAsync(cancellation);
                        BooruSearchTabs tabs = page.View.SearchTabs;
                        Assert.Equal("e621", page.Model.Search.View.ProviderId);
                        Assert.NotEqual(BooruSearchStatus.Unavailable, page.Model.Search.View.Status);
                        Assert.True(tabs.Select(tabs.Ids[1]));
                        Assert.Equal("gelbooru.com", page.Model.Search.View.ProviderId);
                        Assert.Equal(BooruSearchStatus.Unavailable, page.Model.Search.View.Status);
                        BooruComponentDispatcher.Checkpoint("submitting search on unavailable gelbooru.com tab");
                        await page.Model.Search.SubmitAsync().WaitAsync(cancellation);
                        Assert.Equal(new[] { "e621.net", "gelbooru.com", "gelbooru.com" }, network.Hosts);
                    }
                    finally
                    {
                        BooruComponentDispatcher.RecordPhase("disposing restarted Booru page");
                    }
                }
            }
            finally
            {
                BooruComponentDispatcher.RecordPhase("disposing restarted desktop session host");
            }
        }
    }, timeout: TimeSpan.FromMinutes(2));

    private static async Task StageE621FamilyAsync(string profile)
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "plugins", "MeowChan.Plugin.E621.plugin.json"))) return;
        string plugins = Path.Combine(profile, "plugins");
        Directory.CreateDirectory(plugins);
        await File.WriteAllTextAsync(Path.Combine(plugins, "TestBooru.cs"), FixturePlugin.Replace("SOURCE_DECLARATIONS",
            "DescribeSource(\"e621\", \"e621.net\"), DescribeSource(\"e926\", \"e926.net\")", StringComparison.Ordinal));
    }

    private static async Task WaitAsync(Func<bool> condition, string what, CancellationToken cancellationToken, int milliseconds = 5000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!condition())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > end) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(5, cancellationToken);
        }
    }

    private static Task WaitForSourceAsync(DesktopSessionHost host, string sourceId, CancellationToken cancellationToken) =>
        WaitAsync(() => host.ActiveBooruServices.Any(services => services.Search.ProviderId == sourceId), sourceId,
            cancellationToken, milliseconds: 10_000);

    private static BooruWorkbenchServices Source(DesktopSessionHost host, string sourceId) =>
        Assert.Single(host.ActiveBooruServices, services => services.Search.ProviderId == sourceId);

    private static async Task SearchFromSiblingWorkerAsync(DesktopSessionHost host, string sibling, string disabledSource,
        CancellationToken cancellationToken)
    {
        BooruProviderBinding binding = host.Plugins!.BooruSources[sibling];
        BooruComponentDispatcher.Checkpoint($"resolving sibling worker {sibling} for disabled {disabledSource}");
        IPluginWorkerClient? worker = await binding.GetWorkerAsync(cancellationToken);
        Assert.NotNull(worker);
        BooruSearchService search = new(binding.Services);
        BooruComponentDispatcher.Checkpoint($"searching disabled {disabledSource} via sibling worker {sibling}");
        Assert.IsType<BooruSearchFailure>(await search.SearchAsync(worker, disabledSource, "cat", 1, cancellationToken));
    }

    private static async Task AssertStalePortsUnavailableAsync(BooruWorkbenchServices services, CancellationToken cancellationToken)
    {
        Uri origin = services.Source!.BaseUri;
        BooruPostView post = BooruPostView.From(new BooruPost(new(services.Search.ProviderId, "41"),
            BooruFieldPresence.Rating | BooruFieldPresence.Media, new Uri(origin, "/posts/41"),
            Rating: BooruRating.General, RawRating: "g", Media:
            [new(BooruMediaRole.Original, new Uri(origin, "/41.png"), "png"),
                new(BooruMediaRole.Sample, new Uri(origin, "/sample/41.png"), "png"),
                new(BooruMediaRole.Preview, new Uri(origin, "/preview/41.png"), "png")]));

        Assert.Equal(BooruCallStatus.Unavailable, (await services.Search.SearchAsync("cat", 1, 10, cancellationToken)).Status);
        Assert.Equal(BooruCallStatus.Unavailable, (await services.Search.ReadPostAsync("41", cancellationToken)).Status);
        Assert.Null(await services.Previews.LoadPreviewAsync(post, cancellationToken));
        IBooruSamplePort samples = Assert.IsAssignableFrom<IBooruSamplePort>(services.Previews);
        Assert.Null((await samples.LoadSampleAsync(post, 1024 * 1024, 1024 * 1024, TimeSpan.FromSeconds(5), cancellationToken)).Bytes);
        Assert.Equal(BooruCodes.SourceUnavailable, (await services.Queue.LoadOriginalAsync(post, BooruLoadOrigin.Search, cancellationToken)).Code);
        Assert.Equal(BooruCodes.SourceUnavailable, (await services.Watchers.CreateAsync("cat", cancellationToken)).Code);
    }

    private static async Task ToggleAsync(SourcesPage page, string sourceId, bool enable, CancellationToken cancellationToken)
    {
        page.SelectSource(sourceId);
        Button button = Assert.IsType<Button>(page.FindControl<Button>("SourcePluginEnabled"));
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        Assert.Equal(Texts.T(enable ? "sources.site.enable" : "sources.site.disable"), AutomationName(button));
        // The family plugin is on, the site is not: the master button's "already enabled" reason must not leak onto the site switch.
        Assert.NotEqual(Texts.T("plugins.reason.alreadyEnabled"), Avalonia.Automation.AutomationProperties.GetHelpText(button));
        Click(button);
        await WaitAsync(() => button.IsEffectivelyEnabled &&
            AutomationName(button) == Texts.T(enable ? "sources.site.disable" : "sources.site.enable"),
            "the saved site switch", cancellationToken);
        TextBlock summary = Assert.IsType<TextBlock>(page.FindControl<TextBlock>("SourceWatchSummary"));
        Assert.Equal(Texts.T(enable ? "sources.booruWatchHint" : "sources.inactiveHint"), summary.Text);
    }

    private static string AutomationName(Button button) => ControlAutomationPeer.CreatePeerForElement(button).GetName();

    private static Button FindButton(Control root, string id) => Assert.Single(root.GetVisualDescendants().OfType<Button>(),
        button => ControlAutomationPeer.CreatePeerForElement(button).GetAutomationId() == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class CountingTransport(bool retryFirstE621 = false) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _gelbooruEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gelbooruReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _holdGelbooru;
        private int _retryE621 = retryFirstE621 ? 1 : 0;

        internal ConcurrentQueue<string> Hosts { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false);

        internal Task HoldNextGelbooru()
        {
            Interlocked.Exchange(ref _holdGelbooru, 1);
            return _gelbooruEntered.Task;
        }

        internal void ReleaseGelbooru() => _gelbooruReleased.TrySetResult();

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseGelbooru();
            base.Dispose(disposing);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string host = request.RequestUri!.Host;
            Hosts.Enqueue(host);
            if (host == "e621.net" && Interlocked.Exchange(ref _retryE621, 0) == 1)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    { Headers = { RetryAfter = new(TimeSpan.FromSeconds(30)) } };
            if (host == "gelbooru.com" && Interlocked.Exchange(ref _holdGelbooru, 0) == 1)
            {
                _gelbooruEntered.TrySetResult();
                await _gelbooruReleased.Task.WaitAsync(cancellationToken);
            }
            string body = host == "gelbooru.com" ? "{\"@attributes\":{\"count\":0},\"post\":[]}" : "{\"posts\":[]}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, null, "application/json") };
        }
    }

    private const string FixturePlugin = """
        using System;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using MeowChan.PluginSdk;

        public sealed class TestBooru : IBooruSourcePlugin
        {
            private static readonly SettingsSchema Settings = new("1", []);
            private static readonly SourceDescription[] Sources = [SOURCE_DECLARATIONS];

            private static SourceDescription DescribeSource(string id, string host) => new(id, id, new Uri("https://" + host + "/"),
                SourceCapabilities.PostSearch | SourceCapabilities.OriginalMedia, [],
                [new(host, HttpHostPurpose.Metadata | HttpHostPurpose.OriginalMedia)], Settings, PostOrderKind.DecimalPostId)
            {
                BooruProfile = new(
                    [new(BooruEndpointKind.Search, "/posts.json",
                        [new("tags", BooruParameterKind.TagQuery), new("page", BooruParameterKind.PageOrBeforeCursor),
                         new("limit", BooruParameterKind.Limit)]), new(BooruEndpointKind.Post, "/posts/{post}.json", [])],
                    new(2, ["s"]), [BooruTagCategory.General], [BooruRating.General], 100, 100)
            };

            public PluginDescription Describe() => new("fixture.booru.sources", "Booru test sources", "1.0.0", SdkContract.Version,
                "Test source switches", Sources, [], Settings, []);

            public async Task<BooruSearchResult> SearchPostsAsync(BooruSearchRequest request, PluginCallContext context,
                CancellationToken cancellationToken = default)
            {
                SourceDescription source = Sources.Single(source => source.SourceId == request.SourceId);
                Uri uri = new(source.BaseUri, FormattableString.Invariant(
                    $"posts.json?tags={Uri.EscapeDataString(request.Query)}&page={request.Page}&limit={request.Limit}"));
                HostHttpResult response = await context.Http.SendAsync(new(request.SourceId, HostHttpMethod.Get, uri), cancellationToken);
                return response is HostHttpResponse
                    ? new BooruSearchSnapshot(new(request.SourceId, request.Query, request.Page, [], true))
                    : new BooruSearchFailure(request.SourceId, new FailureDetail("fixture-http", "The HTTP request was refused."));
            }

            public Task<BooruPostResult> ReadPostAsync(BooruPostRequest request, PluginCallContext context,
                CancellationToken cancellationToken = default) => Task.FromResult<BooruPostResult>(new BooruPostNotFound(request.Post, 404));
        }
        """;
}
