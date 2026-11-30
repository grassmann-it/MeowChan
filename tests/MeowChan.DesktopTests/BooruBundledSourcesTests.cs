using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruBundledSourcesTests
{
    private static readonly (string Id, string Host, string Name, string Prefix)[] Sources =
    [
        ("safebooruorg", "safebooru.org", "Safebooru (safebooru.org)", "SB"),
        ("konachan", "konachan.com", "Konachan (konachan.com)", "KO"),
        ("yandere", "yande.re", "yande.re", "YR")
    ];

    [Theory]
    [InlineData("safebooruorg")]
    [InlineData("gelbooru")]
    [InlineData("konachan")]
    [InlineData("yandere")]
    public void CopiedPostLinkCanBePastedIntoItsSource(string sourceId)
    {
        Assert.True(BooruPostLinks.TryCanonical(BooruPostKey.FromLegacy(sourceId, "42"), out string link));
        Assert.Equal("42", BooruInput.Parse(BooruInputMode.Tags, link, sourceId).PostId);
        Assert.Equal(BooruInputIssue.PostLink, BooruInput.Parse(BooruInputMode.Post, link + "#fragment", sourceId).Issue);
    }

    [Fact]
    public void BundledWorkersAreDiscoverableAndSafeOnlyBlocksMediaBeforeTransport() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using FixtureTransport network = new();
        string media = Path.Combine(profile.Path, "media");
        new Config
        {
            DownloadPath = media, FirstRunSetupVersion = 1, AutomaticUpdateChecks = false, WorkspaceMode = "Advanced"
        }.SaveConfig(profile.Path);
        Directory.CreateDirectory(media);

        await using DesktopSessionHost host = new(profile.Path, providers: null,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, network.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: network.Client);
        await using MainWindow window = new(host);
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        BooruReviewTestPlatform.Resize(window, 1920);
        await BooruTestSupport.WaitAsync(() => host.ActiveBooruServices.Any(), "the built-in Booru services");

        BooruWorkspaceContent content = Assert.IsType<BooruWorkspaceContent>(host.BooruContent);
        await host.SaveBooruContentAsync(new(content.Snapshot, BooruPostClaimRating.General, ""));
        Assert.True(await window.UseAsBooruSearch("cat"));
        window.UpdateLayout();
        BooruPage disabledPage = Assert.IsType<BooruPage>(window.BooruPageForTests);
        foreach (var (id, _, name, prefix) in Sources)
        {
            Assert.False(host.Plugins!.BooruSources[id].IsSourceEnabled);
            Assert.Contains(PickerItems(disabledPage), item => item.IsEnabled && item.Opacity < 1.0 && (string?)item.Content == name + " · " + Texts.T("plugins.state.disabled"));
            Assert.Equal(prefix, BooruTabTitles.Prefix(id, BooruPostKey.DefaultInstance, name, null));
            Assert.True((await host.SetSourceEnabledAsync(host.Plugins.BooruSources[id].PluginId!, id, true)).Succeeded);
        }
        Assert.Empty(network.Requests);
        await BooruTestSupport.WaitAsync(() => Sources.All(expected =>
            host.ActiveBooruServices.Any(services => services.Search.ProviderId == expected.Id)), "the three enabled sources");

        Assert.True(await window.UseAsBooruSearch("cat"));
        window.UpdateLayout();
        BooruPage page = Assert.IsType<BooruPage>(window.BooruPageForTests);
        await page.SearchTabsReady;
        BooruSearchModel search = page.Model.Search;
        foreach (var (id, site, name, _) in Sources)
        {
            ComboBox picker = Picker(page);
            picker.SelectedItem = Assert.Single(PickerItems(page), item => item.IsEnabled && (string?)item.Content == name);
            Assert.Equal(id, search.View.ProviderId);
            BooruWorkbenchServices ports = page.Model.Sources.Single(item => item.Search.ProviderId == id);
            Assert.Equal(id != "safebooruorg", ports.SupportsWatchers);

            await BooruTestSupport.SearchAsync(search, "cat");
            Assert.Equal(BooruSearchStatus.Results, search.View.Status);
            Assert.Equal(1, search.View.HiddenCount);
            Assert.Empty(search.View.Rows);

            await BooruTestSupport.SearchAsync(search, "42", BooruInputMode.Post);
            Assert.Equal(BooruSearchStatus.Results, search.View.Status);
            Assert.Equal(1, search.View.HiddenCount);
            Assert.Empty(search.View.Rows);
            await search.LoadOriginalAsync("42");

            var sent = network.Requests.Where(item => item.Url.Host == site).ToArray();
            Assert.Collection(sent, first =>
            {
                Assert.Contains(id == "safebooruorg" ? "pid=0" : "page=1", first.Url.Query);
                Assert.Contains("tags=cat", first.Url.Query);
            }, exact => Assert.Contains(id == "safebooruorg" ? "id=42" : "tags=id%3A42", exact.Url.Query));
        }
        Assert.Equal(6, network.Requests.Count);
        Assert.All(network.Requests, item =>
        {
            Assert.StartsWith("MeowChan/", item.UserAgent);
            Assert.Contains("github.com/grassmann-it/MeowChan", item.UserAgent);
            Assert.False(item.HasCredentials);
            Assert.DoesNotContain("api_key", item.Url.Query);
            Assert.DoesNotContain("user_id", item.Url.Query);
        });

        await host.SaveBooruContentAsync(new(content.Snapshot, BooruPostClaimRating.General, "blocked_tag"));
        foreach (var (id, _, name, _) in Sources.Where(source => source.Id != "yandere"))
        {
            Picker(page).SelectedItem = Assert.Single(PickerItems(page), item => item.IsEnabled && (string?)item.Content == name);
            BooruWorkbenchServices ports = page.Model.Sources.Single(item => item.Search.ProviderId == id);
            foreach (string query in new[] { "unknown_tags", "duplicate_tags" })
            {
                await BooruTestSupport.SearchAsync(search, query);
                Assert.Equal(BooruSearchStatus.Results, search.View.Status);
                Assert.Equal(1, search.View.HiddenCount);
                Assert.Empty(search.View.Rows);
                var result = await ports.Search.SearchAsync(query, 1, 1, default);
                Assert.Equal(BooruCallStatus.Ok, result.Status);
                BooruPostView post = Assert.Single(result.Value!.Posts);
                Assert.Equal(BooruRating.General, post.Post.Rating);
                BooruPostClaim claim = BooruClaimMapper.Map(post.Post, id, post.Identity.InstanceId);
                Assert.Equal(BooruContentReason.InsufficientMetadata, content.Snapshot.Filter.Evaluate(claim).Reason);
                Assert.NotNull(post.PreviewUrl);
                Assert.Null(await ports.Previews.LoadPreviewAsync(post, default));
                await search.LoadOriginalAsync("42");
            }
        }
        Assert.Equal(0, network.Requests.Count(item => item.IsMedia));

        BooruWorkbenchServices safebooru = page.Model.Sources.Single(item => item.Search.ProviderId == "safebooruorg");
        Assert.Equal(BooruCallStatus.Ok, (await safebooru.Search.SearchAsync("cat", 2, 1, default)).Status);
        Assert.Contains("pid=1", network.Requests.Last().Url.Query);
        Assert.Equal(BooruCodes.SourceUnavailable, (await safebooru.Watchers.CreateAsync("cat", default)).Code);
        var mislabeled = await safebooru.Search.SearchAsync("json_as_html", 1, 1, default);
        Assert.Equal(BooruCallStatus.Ok, mislabeled.Status);
        Assert.Empty(mislabeled.Value!.Posts);
        Assert.Equal("http-challenge", (await safebooru.Search.SearchAsync("challenge", 1, 1, default)).Code);
        int afterChallenge = network.Requests.Count;
        await safebooru.Search.SearchAsync("cat", 1, 1, default);
        Assert.Equal(afterChallenge, network.Requests.Count);

        foreach (string sourceId in new[] { "konachan", "yandere" })
        {
            BooruProviderBinding binding = host.Plugins!.BooruSources[sourceId];
            BooruPostRequest post = new(new(sourceId, "42"));
            HostHttpRequest otherId = new(sourceId, HostHttpMethod.Get,
                new Uri(binding.Source.BaseUri, "post.json?tags=id%3A41&page=1&limit=1&api_version=2&include_tags=1"));
            Assert.Null(BooruEndpointPolicy.Bind(otherId, binding.Source, post));
            var worker = await binding.GetWorkerAsync(default);
            Assert.NotNull(worker);
            BooruSearchService service = new(binding.Services);
            BooruSearchSnapshot next = Assert.IsType<BooruSearchSnapshot>(
                await service.SearchBeforeAsync(worker, sourceId, "cat", "42"));
            Assert.Equal("41", Assert.Single(next.Page.Posts).Id.PostId);
            Assert.Contains("tags=cat%20id%3A%3C42", network.Requests.Last().Url.Query);

            BooruWorkbenchServices ports = page.Model.Sources.Single(item => item.Search.ProviderId == sourceId);
            BooruPostView? uncached = null;
            if (sourceId == "konachan")
            {
                await VerifyKonachanWatcherAsync(ports.Watchers, network);
                uncached = await VerifyKonachanMediaAsync(binding, ports, network);
            }
            DateTimeOffset earliestRetry = DateTimeOffset.UtcNow.AddMinutes(2);
            BooruSearchDeferred throttled = Assert.IsType<BooruSearchDeferred>(
                await service.SearchAsync(worker, sourceId, "throttle", 1));
            Assert.Equal(421, throttled.HttpStatusCode);
            Assert.InRange(throttled.RetryAt, earliestRetry, DateTimeOffset.UtcNow.AddMinutes(2));
            int starts = network.Requests.Count;
            BooruSearchDeferred paused = Assert.IsType<BooruSearchDeferred>(
                await service.SearchAsync(worker, sourceId, "cat", 1));
            Assert.Equal(throttled.RetryAt, paused.RetryAt);
            Assert.Equal("booru-cooldown", paused.ReasonCode);
            Assert.Null(paused.HttpStatusCode);
            if (uncached is not null)
            {
                // Let the one-second start interval elapse while Retry-After is still in effect.
                await Task.Delay(TimeSpan.FromMilliseconds(1100), BooruComponentDispatcher.Cancellation);
                Assert.Null(await ports.Previews.LoadPreviewAsync(uncached, default));
                using HttpClient original = binding.CreateOriginalMediaClient(binding.Transport);
                using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(200));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    original.GetAsync(uncached.Original!.Url, cancellation.Token));
            }
            Assert.Equal(starts, network.Requests.Count);
        }

        PluginSession plugins = host.Plugins!;
        foreach (string owner in plugins.BooruSources.Values.Select(binding => binding.PluginId!).Distinct())
        {
            var profileBeforeDisable = await plugins.ProfileStore.ReadAsync();
            await plugins.SetPluginEnabledAsync(owner, false, profileBeforeDisable.Revision, default);
        }
        await BooruTestSupport.WaitAsync(() => host.ActiveBooruServices.Count == 0 && host.DisabledBooruWorkbenchServices is not null,
            "workbench retained with all Booru sources disabled");
        int beforeReaderLink = network.Requests.Count;
        Assert.True(await window.OpenBooruLinkFromReaderAsync(new Uri("https://yande.re/post/show/42")));
        BooruPage disabled = Assert.IsType<BooruPage>(window.BooruPageForTests);
        window.UpdateLayout();
        Assert.Equal(("yandere", BooruInputMode.Post, "42"), (disabled.Model.Search.View.ProviderId,
            disabled.Model.Search.View.Mode, disabled.Model.Search.View.Input));
        Assert.False(plugins.BooruSources["yandere"].IsSourceEnabled);
        Button enable = Assert.Single(disabled.GetVisualDescendants().OfType<Button>(),
            control => control.Name == BooruWorkbenchView.DisabledSourceEnableName);
        Assert.True(enable.IsEffectivelyVisible && enable.IsEffectivelyEnabled);
        enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => window.BooruPageForTests is { } enabled
            && enabled.Model.Search.View is { ProviderId: "yandere", Mode: BooruInputMode.Post, Input: "42" }
            && enabled.Model.Search.CanSubmit, "enabled Reader target preserves its post in the workbench");
        Assert.Equal(beforeReaderLink, network.Requests.Count);
    }, timeout: TimeSpan.FromMinutes(2));

    private static async Task VerifyKonachanWatcherAsync(IBooruWatcherPort watchers, FixtureTransport network)
    {
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.CreateAsync("watcher_cat", default)).Status);
        BooruWatcherView watcher = Assert.Single(await watchers.ListAsync(default));
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (!watcher.BaselineEstablished && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(20);
            watcher = Assert.Single(await watchers.ListAsync(default));
        }
        Assert.True(watcher.BaselineEstablished);
        Assert.Equal(0, watcher.HiddenCount);
        Assert.Equal(BooruWatcherCommandStatus.Done, (await watchers.PauseAsync(watcher.WatcherId, default)).Status);

        network.PublishWatcherPosts();
        var check = await watchers.CheckNowAsync(watcher.WatcherId, default);
        Assert.Equal((BooruWatcherCommandStatus.Done, 0, 0), (check.Status, check.NewPosts, check.Queued));
        Assert.Equal(2, Assert.Single(await watchers.ListAsync(default)).HiddenCount);
        Assert.Equal(0, network.Requests.Count(item => item.IsMedia));
    }

    private static async Task<BooruPostView> VerifyKonachanMediaAsync(BooruProviderBinding binding,
        BooruWorkbenchServices ports, FixtureTransport network)
    {
        var result = await ports.Search.SearchAsync("allowed_previews", 1, 3, default);
        Assert.Equal(BooruCallStatus.Ok, result.Status);
        var posts = result.Value!.Posts;
        Assert.Equal(3, posts.Length);
        var previews = await Task.WhenAll(ports.Previews.LoadPreviewAsync(posts[0], default), ports.Previews.LoadPreviewAsync(posts[1], default));
        Assert.All(previews, bytes => Assert.Equal(FixtureTransport.Image, bytes));
        var starts = network.Requests.Where(item => item.IsMedia).ToArray();
        Assert.Equal(2, starts.Length);
        Assert.True(Stopwatch.GetElapsedTime(starts[0].Started, starts[1].Started) >= TimeSpan.FromSeconds(1));

        // The same URL is cached. A fresh post claim with a missing or inconsistent rating cannot read it.
        foreach (BooruPost invalid in new[]
        {
            posts[0].Post with { Rating = BooruRating.Unknown, RawRating = null, Fields = posts[0].Post.Fields & ~BooruFieldPresence.Rating },
            posts[0].Post with { RawRating = "e" }
        })
            Assert.Null(await ports.Previews.LoadPreviewAsync(BooruPostView.From(invalid), default));
        Assert.Equal(2, network.Requests.Count(item => item.IsMedia));

        using HttpClient original = binding.CreateOriginalMediaClient(binding.Transport);
        Assert.Equal(FixtureTransport.Image, await original.GetByteArrayAsync(posts[0].Original!.Url));
        var originalStart = network.Requests.Last();
        Assert.True(Stopwatch.GetElapsedTime(starts[1].Started, originalStart.Started) >= TimeSpan.FromSeconds(1));
        Assert.Equal(BooruUserAgent.Build(BooruUserAgent.ProductVersion()), originalStart.UserAgent);
        return posts[2];
    }

    private static ComboBox Picker(BooruPage page) => Assert.Single(page.GetVisualDescendants().OfType<ComboBox>(),
        control => control.Name == "BooruSourcePicker");

    private static ComboBoxItem[] PickerItems(BooruPage page) => Assert.IsType<ComboBoxItem[]>(Picker(page).ItemsSource);

    private sealed class FixtureTransport : HttpMessageHandler
    {
        private const string Md5 = "0123456789abcdef0123456789abcdef";
        private volatile bool _watcherPostsPublished;
        internal static readonly byte[] Image = [0xFF, 0xD8, 0xFF, 0x00];
        internal ConcurrentQueue<(Uri Url, string UserAgent, bool HasCredentials, bool IsMedia, long Started)> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false);
        internal void PublishWatcherPosts() => _watcherPostsPublished = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri url = request.RequestUri!;
            bool media = url.AbsolutePath is not ("/post.json" or "/index.php");
            Requests.Enqueue((url, request.Headers.UserAgent.ToString(),
                request.Headers.Contains("Authorization") || request.Headers.Contains("Cookie"), media, Stopwatch.GetTimestamp()));
            if (media)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) });
            if (url.Query.Contains("tags=throttle", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)421)
                    { Headers = { RetryAfter = new(TimeSpan.FromMinutes(2)) } });
            string contentType = "application/json";
            string body = (url.Host, url.AbsolutePath) switch
            {
                ("safebooru.org", "/index.php") => $$"""
                    [{"id":42,"rating":"s","md5":"{{Md5}}","file_url":"https://safebooru.org/images/1/42.png","preview_url":"https://safebooru.org/thumbnails/1/42.jpg"}]
                    """,
                ("konachan.com", "/post.json") => $$"""
                    [{"id":42,"rating":"e","md5":"{{Md5}}","file_size":12,"file_ext":"png","file_url":"https://konachan.com/image/42.png","preview_url":"https://konachan.com/data/preview/42.jpg"}]
                    """,
                ("yande.re", "/post.json") => $$"""
                    {"posts":[{"id":42,"rating":"e","rating":"s","md5":"{{Md5}}","file_size":12,"file_ext":"png","file_url":"https://files.yande.re/image/42.png","preview_url":"https://assets.yande.re/data/preview/42.jpg"}]}
                    """,
                _ => throw new InvalidOperationException("An unexpected request reached the offline transport.")
            };
            bool duplicateTags = url.Query.Contains("tags=duplicate_tags", StringComparison.Ordinal);
            if (duplicateTags || url.Query.Contains("tags=unknown_tags", StringComparison.Ordinal))
            {
                bool konachan = url.Host == "konachan.com";
                string rating = konachan ? "\"rating\":\"s\"" : "\"rating\":\"safe\"";
                string tags = duplicateTags ? "\"tags\":\"blocked_tag\",\"tags\":\"\"" : "\"tags\":null";
                body = body.Replace(konachan ? "\"rating\":\"e\"" : "\"rating\":\"s\"", rating + "," + tags, StringComparison.Ordinal);
            }
            if (url.Query.Contains("tags=allowed_previews", StringComparison.Ordinal))
                body = "[" + string.Join(",", Enumerable.Range(42, 3).Reverse().Select(id => $$"""
                    {"id":{{id}},"rating":"s","tags":"","md5":"{{Md5}}","file_size":4,"file_ext":"png","file_url":"https://konachan.com/image/{{id}}.png","preview_url":"https://konachan.com/data/preview/{{id}}.jpg"}
                    """)) + "]";
            if (url.Query.Contains("tags=watcher_cat", StringComparison.Ordinal))
                body = _watcherPostsPublished ? $$"""
                    [{"id":44,"tags":"","md5":"{{Md5}}","file_size":4,"file_url":"https://konachan.com/image/44.png"},
                    {"id":43,"rating":"s","rating":"e","tags":"","md5":"{{Md5}}","file_size":4,"file_url":"https://konachan.com/image/43.png"}]
                    """
                    : """[{"id":42,"rating":"s","tags":""}]""";
            if (url.Query.Contains("tags=json_as_html", StringComparison.Ordinal))
                (body, contentType) = ("[]", "text/html");
            if (url.Query.Contains("tags=challenge", StringComparison.Ordinal))
                (body, contentType) = ("<!doctype html><html>Provider challenge</html>", "text/html");
            if (url.Query.Contains("id%3A%3C42", StringComparison.Ordinal))
                body = body.Replace("\"id\":42", "\"id\":41", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, null, contentType) });
        }
    }
}
