using System.Net;
using System.Reflection;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruTrayMemoryReleaseTests
{
    private static readonly DateTimeOffset Observed = new(2026, 4, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] MinimalJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    [Fact]
    public async Task OpenAndClosedTabsUseParkedBodiesWithinTheBudgetAndRestoreWithoutRequests()
    {
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: 20);
        harness.Previews.OnPreview = _ => new byte[BooruPreviewHttp.MaximumPreviewBytes];
        using BooruWorkbenchModel model = new(harness.Services);
        BooruSearchTabs tabs = new(model.Search);
        await BooruTestSupport.SearchAsync(model.Search, "first");
        await BooruTestSupport.SettleAsync(model.Search);
        int first = Assert.IsType<int>(tabs.ActiveId);
        int second = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(model.Search, "second");
        await BooruTestSupport.SettleAsync(model.Search);
        int third = tabs.Add(copyCurrent: false);
        await BooruTestSupport.SearchAsync(model.Search, "third");
        await BooruTestSupport.SettleAsync(model.Search);
        Assert.True(tabs.Close(second));
        var (cached, active) = model.Search.PreviewBodyUsage();
        Assert.Equal(BooruPreviewHttp.DefaultPreviewCacheBytes, cached);
        Assert.Equal(20L * BooruPreviewHttp.MaximumPreviewBytes, active);
        Assert.All(tabs.ClosedTab.Last!.View.Rows, row => Assert.Null(row.PreviewBytes));
        Assert.Contains(tabs.ViewOf(first)!.Rows, row => row.PreviewBytes == null);

        int requests = harness.Previews.Requests;
        Assert.NotNull(tabs.ReopenLast());
        Assert.Equal("second", model.Search.View.ExecutedQuery);
        Assert.Equal(20, model.Search.View.Rows.Length);
        Assert.All(model.Search.View.Rows, row => Assert.Equal(BooruPreviewState.Ready, row.Preview));
        Assert.Equal(requests, harness.Previews.Requests);
        model.Search.ReleaseParkedPreviews();
        Assert.Equal(0, model.Search.PreviewBodyUsage().Cached);
        Assert.True(tabs.Select(third));
        Assert.Equal("third", model.Search.View.ExecutedQuery);
        Assert.All(model.Search.View.Rows, row => Assert.Null(row.PreviewBytes));
        Assert.Equal(requests, harness.Previews.Requests);
    }

    [Fact]
    public void HiddenBooruReleaseRunsOnlyWhenHiddenAfterReleasingPreviews()
    {
        long now = 0;
        List<string> events = new();
        (int Active, long Finished) downloads = (0, 0);
        PixelBufferRelease release = new(() => now, work => work(), canTrim =>
        {
            if (!canTrim()) return false;
            events.Add("trim");
            return true;
        });
        release.Configure(30, downloadTrimAfterJobs: 2);

        using IDisposable previewReg = release.Register(() => 0, () => { events.Add("preview"); return 1; });
        using IDisposable booruReg = release.RegisterHiddenRelease(() => events.Add("booru"));

        // Visible: idle previews release after 30 s, but hidden-only Booru caches and HiddenMemoryTrim never run.
        release.Check();
        now = 60_000;
        release.Check();
        Assert.Equal(["preview"], events);
        events.Clear();

        // The first hide releases memory after 30 seconds even if a download is active.
        downloads = (1, 0);
        release.SetWindowHidden(true, () => downloads);
        Assert.True(release.IsWindowHidden);
        now = 100_000;
        release.Check();
        Assert.Equal(["preview", "booru", "trim"], events);

        // Subsequent checks while hidden without a download burst do not repeat hidden release.
        events.Clear();
        now = 200_000;
        release.Check();
        Assert.Equal(["preview"], events);

        // Disposing the hidden registration unregisters cleanly before a second hide cycle.
        booruReg.Dispose();
        release.SetWindowHidden(false);
        Assert.False(release.IsWindowHidden);
        release.SetWindowHidden(true);
        events.Clear();
        now = 231_000;
        release.Check();
        Assert.Equal(["preview", "trim"], events);
    }

    [Fact]
    public void ReleaseCachedSnapshotKeepsSummaryAndFailClosedContentBoundaryIntact()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        BooruCatalogStore store = new(directory.Path, lease);
        store.UpsertWatcher(new BooruWatcherRecord("w-cat", "danbooru", "cat", "Active", Observed));
        store.UpsertPost(new BooruPostClaim(
            "danbooru", "42",
            BooruPostClaimPresence.Rating | BooruPostClaimPresence.Tags,
            Rating: BooruPostClaimRating.General, RawRating: "g",
            Tags: [new BooruPostClaimTag("cat", BooruPostClaimTagCategory.General)]), Observed);

        BooruPostKey key = BooruPostKey.FromLegacy("danbooru", "42");
        store.MarkContentUnconfirmed(key, BooruPostClaimPresence.Rating);
        Assert.True(store.HasCachedSnapshot);
        Assert.True(store.NeedsContentConfirmation(key));

        // Release full catalog snapshot as happens when hidden in tray.
        Assert.True(store.ReleaseCachedSnapshot());
        Assert.False(store.ReleaseCachedSnapshot());
        Assert.False(store.HasCachedSnapshot);

        // Lightweight summary still answers watcher/usage reads without loading the full post graph.
        long fullReadsBefore = store.Counters.FullReads;
        Assert.Single(store.ReadWatchers());
        Assert.Equal(1, store.GetUsage().PostCount);
        Assert.Equal(fullReadsBefore, store.Counters.FullReads);
        Assert.False(store.HasCachedSnapshot);

        // Fail-closed content fence remains sealed both before and after lazy catalog reload.
        Assert.True(store.NeedsContentConfirmation(key));
        BooruCatalogSnapshot reloaded = store.Read();
        Assert.True(store.HasCachedSnapshot);
        Assert.Null(reloaded.VisiblePost(key));
        BooruPostRecord post = Assert.IsType<BooruPostRecord>(reloaded.TryGetPost(key));
        Assert.Equal(BooruContentReason.InsufficientMetadata, reloaded.CheckContent(post.Post).Reason);
    }

    [Fact]
    public async Task PreviewHttpReleaseCachedBytesDropsThumbnailsAndSamplesWithoutRevokingAccessOrInflight()
    {
        SourceDescription source = new("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch, [], [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)],
            new("1", []), PostOrderKind.DecimalPostId);
        TaskCompletionSource inflightStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowInflightFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using StubPreviewHandler handler = new(inflightStarted, allowInflightFinish);
        using HttpClient client = new(handler, disposeHandler: false);
        using BooruPreviewHttp previews = new(client, source);

        Uri thumbUrl = new("https://cdn.donmai.us/thumb/1.jpg");
        Uri sampleUrl = new("https://cdn.donmai.us/sample/1.jpg");
        Uri inflightUrl = new("https://cdn.donmai.us/thumb/slow.jpg");

        byte[]? thumb = await previews.LoadAsync(thumbUrl);
        byte[]? sample = await previews.LoadSampleAsync(sampleUrl, 1024 * 1024, 1024 * 1024);
        Assert.Equal(MinimalJpeg, thumb);
        Assert.Equal(MinimalJpeg, sample);
        Assert.Equal(MinimalJpeg.Length, previews.CachedPreviewBytes);
        Assert.Equal(MinimalJpeg.Length, previews.CachedSampleBytes);

        // Start an in-flight preview request, then release cached bytes while it is in progress.
        long revisionBefore = previews.AccessRevision;
        Task<byte[]?> inflight = previews.LoadAsync(inflightUrl);
        await inflightStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        long released = previews.ReleaseCachedBytes();
        Assert.Equal(MinimalJpeg.Length * 2L, released);
        Assert.Equal(0, previews.CachedPreviewBytes);
        Assert.Equal(0, previews.CachedSampleBytes);
        Assert.Equal(revisionBefore, previews.AccessRevision);

        // The in-flight transfer must still complete cleanly and not be retired as an access revocation.
        allowInflightFinish.SetResult();
        byte[]? inflightResult = await inflight.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MinimalJpeg, inflightResult);
    }

    [Fact]
    public void MediaPageReleaseHiddenStateKeepsPublishedBooruCatalog() => MediaTileEnterTests.Run(fixture =>
    {
        FieldInfo catalog = typeof(MediaPage).GetField("_booruMenuCatalog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        BooruCatalogSnapshot published = BooruCatalogSnapshot.Empty;
        catalog.SetValue(fixture.Page, published);

        fixture.Page.ReleaseHiddenState(deferAudioProbe: false);

        Assert.Same(published, catalog.GetValue(fixture.Page));
    });

    private sealed class StubPreviewHandler(TaskCompletionSource inflightStarted, TaskCompletionSource allowInflightFinish)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.Contains("slow", StringComparison.Ordinal) == true)
            {
                inflightStarted.TrySetResult();
                await allowInflightFinish.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(MinimalJpeg)
            };
        }
    }
}
