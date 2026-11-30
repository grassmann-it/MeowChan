using System.Collections.Concurrent;
using System.Net;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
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
        BooruPage initial = Assert.IsType<BooruPage>(window.BooruPageForTests);
        foreach (var (id, _, name, prefix) in Sources)
        {
            Assert.False(host.Plugins!.BooruSources[id].IsSourceEnabled);
            Assert.Contains(PickerItems(initial), item => !item.IsEnabled && (string?)item.Content == name + " · " + Texts.T("plugins.state.disabled"));
            Assert.Equal(prefix, BooruTabTitles.Prefix(id, BooruPostKey.DefaultInstance, name, null));
            Assert.True(host.Plugins.SetBooruSiteEnabled(id, true));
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

        BooruWorkbenchServices safebooru = page.Model.Sources.Single(item => item.Search.ProviderId == "safebooruorg");
        Assert.Equal(BooruCallStatus.Ok, (await safebooru.Search.SearchAsync("cat", 2, 1, default)).Status);
        Assert.Contains("pid=1", network.Requests.Last().Url.Query);
        Assert.Equal(BooruCodes.SourceUnavailable, (await safebooru.Watchers.CreateAsync("cat", default)).Code);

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
            Assert.Equal(starts, network.Requests.Count);
        }
    }, timeout: TimeSpan.FromMinutes(2));

    private static ComboBox Picker(BooruPage page) => Assert.Single(page.GetVisualDescendants().OfType<ComboBox>(),
        control => control.Name == "BooruSourcePicker");

    private static ComboBoxItem[] PickerItems(BooruPage page) => Assert.IsType<ComboBoxItem[]>(Picker(page).ItemsSource);

    private sealed class FixtureTransport : HttpMessageHandler
    {
        private const string Md5 = "0123456789abcdef0123456789abcdef";
        internal ConcurrentQueue<(Uri Url, string UserAgent, bool HasCredentials)> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri url = request.RequestUri!;
            Requests.Enqueue((url, request.Headers.UserAgent.ToString(),
                request.Headers.Contains("Authorization") || request.Headers.Contains("Cookie")));
            if (url.Query.Contains("tags=throttle", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)421)
                    { Headers = { RetryAfter = new(TimeSpan.FromMinutes(2)) } });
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
            if (url.Query.Contains("id%3A%3C42", StringComparison.Ordinal))
                body = body.Replace("\"id\":42", "\"id\":41", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, null, "application/json") });
        }
    }
}
