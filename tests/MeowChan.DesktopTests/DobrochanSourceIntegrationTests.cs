using System.Collections.Concurrent;
using System.Net;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.PluginHost.Sources;
using MeowChan.Rules;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class DobrochanSourceIntegrationTests
{
    private const string SourceId = "dobrochan";
    private const string Owner = ChanSourceFamilies.Vichan;
    private const string BoardUrl = "https://rf.dobrochan.net/vichan/demo/";
    private const string ThreadUrl = BoardUrl + "res/123.html";
    private const string ThreadJsonUrl = BoardUrl + "res/123.json";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(45);

    [Fact]
    public async Task BundledSiteSwitchEnablesOnePrefixedThreadThroughTheDeliveredWorker()
    {
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), DownloadsPaused = true,
            AutomaticUpdateChecks = false, RecheckTimer = 3600, MinimumFreeSpaceGiB = 0
        }.SaveConfig(profile.Path);
        using FixtureTransport fixture = new();
        await using DesktopSessionHost host = new(profile.Path,
            updateSessionFactory: (path, config) => new UpdateSession(path, config, fixture.Client(), disableEnvironment: () => "1"),
            pluginTransportFactory: fixture.Client);
        await host.StartAsync().WaitAsync(Deadline);
        Assert.True(host.State == DesktopSessionState.Ready, host.StartupError);

        BundledSourceInfo site = Assert.Single(host.GetBundledSources(), row => row.SourceId == SourceId);
        Assert.Equal((Owner, "Dobrochan Refuge", BundledSourceKind.Chan, false, true),
            (site.PluginId, site.DisplayName, site.Kind, site.IsEnabledNow, site.HasSiteSwitch));
        PluginSourceImageBoard provider = Assert.Single(host.Plugins!.Sources, source => source.CanHandle(new Uri(ThreadUrl)));
        Assert.Equal(SourceId, provider.Name);
        Assert.True(provider.IsBoardUri(new Uri(BoardUrl)));
        Assert.False(provider.CanHandle(new Uri("https://rf.dobrochan.net/demo/res/123.html")));
        Assert.False(provider.CanHandle(new Uri("https://dobrochan.net/vichan/demo/res/123.html")));
        Assert.False(provider.CanHandle(new Uri(BoardUrl + "res/cats.html")));
        var activation = await host.ProjectExperimentalSourceActivationAsync(ThreadUrl);
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, activation.Status);
        Assert.Equal((Owner, SourceId, false), (activation.Target!.PluginOwnerId, activation.Target.SourceId, activation.Target.RequestsMismatchPermission));
        Assert.Empty(fixture.Requests);

        Assert.True(await host.SetSourceSiteEnabledAsync(SourceId, true));
        Assert.True(Assert.Single(host.GetBundledSources(), row => row.SourceId == SourceId).IsEnabledNow);
        Assert.True(new ChanSiteSwitches(profile.Path).IsEnabled(Owner, SourceId));
        Assert.Empty(host.Config.SourceMediaIntegrityPermissions);
        await host.SaveRulesAsync([new MediaRule(MediaRuleScope.ForSource(SourceId),
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, ["jpg"]))], host.MediaRules.Revision);
        Assert.Equal(AdmissionStatus.Added, (await host.AddAsync(ThreadUrl)).Status);
        await host.SetPausedAsync(false);
        using CancellationTokenSource timeout = new(Deadline);
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        ResourceId thread = new(SourceId, "demo", "123");
        ArchiveExportSnapshot? captured;
        // Type exclusions are persisted in the archive before a job can enter the download queue.
        while ((captured = await reader.ReadExportAsync(thread, timeout.Token, includeMedia: false)) is null || captured.Decisions.Count < 2)
            await Task.Delay(25, timeout.Token);
        await host.SetPausedAsync(true);

        Assert.Equal(new[] { "123-0", "123-2" }, captured.Decisions.Select(decision => decision.Metadata.Key.MediaId));
        Assert.All(captured.Decisions, decision => Assert.Equal((MediaSelectionOutcome.Excluded, MediaSelectionReason.TypeExcluded),
            (decision.Selection.Outcome, decision.Selection.Reason)));
        ArchivedThreadView archived = captured.View;
        Assert.Equal(ThreadSourceState.Active, archived.Summary.SourceState);
        var posts = archived.GetPosts();
        Assert.Equal(new[] { "123", "124" }, posts.Select(post => post.PostId));
        Assert.Contains("windowsill", posts[0].Html);
        Assert.Collection(posts[0].Attachments!,
            first => Assert.Equal((0, "123-0", BoardUrl + "src/1700000000000-0.png"), (first.Position, first.MediaId, first.Url)),
            deleted =>
            {
                Assert.Equal(1, deleted.Position);
                Assert.True(deleted.IsDeleted);
                Assert.Null(deleted.Url);
            },
            last => Assert.Equal((2, "123-2", BoardUrl + "src/1700000000000-2.png"), (last.Position, last.MediaId, last.Url)));
        Assert.Equal(ThreadJsonUrl, Assert.Single(fixture.Requests));
    }

    private sealed class FixtureTransport : HttpMessageHandler
    {
        private readonly byte[] _thread = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dobrochan-thread.json"));
        internal ConcurrentQueue<string> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            if (request.Method != HttpMethod.Get || url != ThreadJsonUrl)
                throw new InvalidOperationException("Request outside the Dobrochan metadata fixture: " + url);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(_thread) { Headers = { ContentType = new("application/json") } }
            });
        }
    }
}
