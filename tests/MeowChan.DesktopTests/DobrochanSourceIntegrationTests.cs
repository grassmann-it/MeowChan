using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Updates;
using MeowChan.Interfaces;
using MeowChan.PluginHost.Sources;
using MeowChan.Rules;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Delivered plugin hosts")]
public sealed class DobrochanSourceIntegrationTests
{
    private const string SourceId = "dobrochan";
    private const string Owner = ChanSourceFamilies.Vichan;
    private const string BoardUrl = "https://rf.dobrochan.net/vichan/demo/";
    private const string ThreadUrl = BoardUrl + "res/123.html";
    private const string PaddedThreadUrl = BoardUrl + "res/000123.html";
    private const string ThreadJsonUrl = BoardUrl + "res/123.json";
    private const string OriginalUrl = BoardUrl + "src/1700000000001.gif";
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
        Assert.False(provider.CanHandle(new Uri("https://dobrochan.net/vichan/demo/res/000123.html")));
        Assert.False(provider.CanHandle(new Uri("https://rf.dobrochan.net:444/vichan/demo/res/000123.html")));
        Assert.False(provider.CanHandle(new Uri("https://user@rf.dobrochan.net/vichan/demo/res/000123.html")));
        Assert.False(provider.CanHandle(new Uri(BoardUrl + "res/000123cats.html")));
        IThread canonical = provider.GetThread(new Uri(ThreadUrl));
        IThread padded = provider.GetThread(new Uri(PaddedThreadUrl));
        Assert.Equal("123", padded.ThreadId);
        Assert.Equal(canonical.ThreadUri, padded.ThreadUri);
        PluginSourceImageBoard uboachan = Assert.Single(host.Plugins!.Sources, source => source.Name == "uboachan");
        Assert.Equal("000123", uboachan.GetThread(new Uri("https://uboachan.net/demo/res/000123.html")).ThreadId);
        bool? neighborEnabled = host.GetChanSiteEnabled(Owner, "uboachan");
        var activation = await host.ProjectExperimentalSourceActivationAsync(PaddedThreadUrl);
        Assert.Equal(ExperimentalSourceActivationProjectionStatus.ConfirmationRequired, activation.Status);
        Assert.Equal((Owner, SourceId, false), (activation.Target!.PluginOwnerId, activation.Target.SourceId, activation.Target.RequestsMismatchPermission));
        Assert.Empty(fixture.Requests);

        Assert.True(await host.SetSourceSiteEnabledAsync(SourceId, true));
        Assert.True(Assert.Single(host.GetBundledSources(), row => row.SourceId == SourceId).IsEnabledNow);
        Assert.True(new ChanSiteSwitches(profile.Path).IsEnabled(Owner, SourceId));
        Assert.Equal(neighborEnabled, host.GetChanSiteEnabled(Owner, "uboachan"));
        Assert.Empty(host.Config.SourceMediaIntegrityPermissions);
        await host.SaveRulesAsync([new MediaRule(MediaRuleScope.ForSource(SourceId),
            types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, ["gif"]))], host.MediaRules.Revision);
        Assert.Equal(AdmissionStatus.Added, (await host.AddAsync(PaddedThreadUrl)).Status);
        Assert.Equal(AdmissionStatus.AlreadyPresent, (await host.AddAsync(ThreadUrl)).Status);
        await host.SetPausedAsync(false);
        using CancellationTokenSource timeout = new(Deadline);
        await using ArchiveReader reader = await host.OpenArchiveReaderAsync();
        ResourceId thread = new(SourceId, "demo", "123");
        ArchiveExportSnapshot captured;
        MediaAssetSnapshot assets;
        while (true)
        {
            // Exclusions are persisted before queue admission; the allowed original must reach the media store.
            if (await reader.ReadExportAsync(thread, timeout.Token, includeMedia: false) is { } snapshot
                && snapshot.Decisions.Count >= 3)
            {
                assets = await MediaAssetReader.OpenAsync(snapshot.View.Summary.MediaDirectory, timeout.Token);
                if (assets.AttachmentBindings.Count > 0) { captured = snapshot; break; }
            }
            await Task.Delay(25, timeout.Token);
        }
        await host.SetPausedAsync(true);

        var excluded = captured.Decisions.Where(decision => decision.Selection.Outcome == MediaSelectionOutcome.Excluded).ToArray();
        Assert.Equal(new[] { "123-0", "123-2" }, excluded.Select(decision => decision.Metadata.Key.MediaId));
        Assert.All(excluded, decision => Assert.Equal(MediaSelectionReason.TypeExcluded, decision.Selection.Reason));
        Assert.Equal("124-0", Assert.Single(captured.Decisions,
            decision => decision.Selection.Outcome == MediaSelectionOutcome.Selected).Metadata.Key.MediaId);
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
        Assert.Equal(new[] { ThreadJsonUrl, OriginalUrl }, fixture.Requests.ToArray());
        var binding = Assert.Single(assets.AttachmentBindings).Value;
        Assert.Equal((thread, "124", 0), (binding.Reference.Resource, binding.Reference.PostId, binding.Reference.Position));
        Assert.Equal((MediaAcceptanceKind.Strict, false, false),
            (binding.Acceptance.Kind, binding.Acceptance.SizeMismatch, binding.Acceptance.Md5Mismatch));
        Assert.Equal((long?)fixture.Original.LongLength, binding.Provider.ExpectedSize);
        Assert.Equal(fixture.OriginalMd5, binding.Provider.ExpectedMd5);
        await using Stream verified = await assets.OpenVerifiedReadAsync(binding.AssetId, timeout.Token);
        using MemoryStream bytes = new();
        await verified.CopyToAsync(bytes, timeout.Token);
        Assert.Equal(fixture.Original, bytes.ToArray());
    }

    private sealed class FixtureTransport : HttpMessageHandler
    {
        private readonly byte[] _thread;
        internal byte[] Original { get; } = Convert.FromBase64String(
            "R0lGODdhEQALAIEAANwoUAAAAAAAAAAAACwAAAAAEQALAAAIGAABCBxIsKDBgwgTKlzIsKHDhxAjSoQYEAA7");
        internal string OriginalMd5 { get; }
        internal ConcurrentQueue<string> Requests { get; } = new();
        internal HttpClient Client() => new(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

        internal FixtureTransport()
        {
            OriginalMd5 = Convert.ToBase64String(MD5.HashData(Original));
            JsonNode root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dobrochan-thread.json")))!;
            JsonObject reply = root["posts"]![1]!.AsObject();
            reply["tim"] = "1700000000001";
            reply["ext"] = ".gif";
            reply["filename"] = "sunny-spot";
            reply["fsize"] = Original.LongLength;
            reply["md5"] = OriginalMd5;
            _thread = JsonSerializer.SerializeToUtf8Bytes(root);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Enqueue(url);
            if (request.Method != HttpMethod.Get || url is not (ThreadJsonUrl or OriginalUrl))
                throw new InvalidOperationException("Request outside the Dobrochan fixture: " + url);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = url == ThreadJsonUrl
                    ? new ByteArrayContent(_thread) { Headers = { ContentType = new("application/json") } }
                    : new ByteArrayContent(Original) { Headers = { ContentType = new("image/gif") } }
            });
        }
    }
}
