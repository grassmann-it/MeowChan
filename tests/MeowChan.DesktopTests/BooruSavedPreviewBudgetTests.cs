using System.Globalization;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Diagnostics;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using SkiaSharp;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruSavedPreviewBudgetTests(ITestOutputHelper output)
{
    [Fact]
    public void BudgetSettingsValidateAndRoundTripIndependently()
    {
        Config config = new();
        Assert.Equal(2048, config.BooruActiveTabPreviewKiB);
        Assert.Equal(448, config.BooruOtherTabPreviewKiB);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruActiveTabPreviewKiB = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruActiveTabPreviewKiB = 4097 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruOtherTabPreviewKiB = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Config { BooruOtherTabPreviewKiB = 1025 }.Validate());

        using TempDirectory profile = new();
        config.BooruActiveTabPreviewKiB = 0;
        config.BooruOtherTabPreviewKiB = 1024;
        config.Clone().SaveConfig(profile.Path);
        Config loaded = Config.LoadConfig(profile.Path);
        Assert.Equal(0, loaded.BooruActiveTabPreviewKiB);
        Assert.Equal(1024, loaded.BooruOtherTabPreviewKiB);
    }

    [Fact]
    public void TheActiveTabWinsTheFileBudgetThenOtherTabsFollowStripOrder()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        // 700 KiB encodes to just under 1 MiB. At most one preview per background tab fits.
        byte[] preview = new byte[700 * 1024];
        BooruSearchTabTarget[] tabs = Enumerable.Range(0, Config.BooruSavedTabsMaximum)
            .Select(_ => Target(preview, count: 6)).ToArray();
        int active = tabs.Length - 1;
        store.Write(new(active, tabs), new BooruSearchTabStore.PreviewBudget(4096, 1024));

        BooruSearchTabState saved = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.Equal(active, saved.ActiveIndex);
        Assert.Equal(4, saved.Tabs[active]!.Rows!.Count(row => row.Preview is not null));
        int[] background = saved.Tabs.Take(active).Select(tab => tab!.Rows!.Count(row => row.Preview is not null)).ToArray();
        Assert.Contains(1, background);
        Assert.Contains(0, background);
        Assert.Equal(background.OrderDescending().ToArray(), background);
        Assert.All(saved.Tabs, tab =>
        {
            Assert.Equal(6, tab!.Rows!.Length);
            Assert.All(tab.Rows, row => Assert.False(row.IsKeyOnly));
        });
        Assert.InRange(new FileInfo(Path.Combine(profile.Path, BooruSearchTabStore.FileName)).Length,
            11L * 1024 * 1024, BooruSearchTabStore.MaximumSavedBytes);

        store.Write(new(active, tabs), new BooruSearchTabStore.PreviewBudget(0, 0));
        saved = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.All(saved.Tabs, tab =>
        {
            Assert.Equal(6, tab!.Rows!.Length);
            Assert.All(tab.Rows, row =>
            {
                Assert.False(row.IsKeyOnly);
                Assert.Null(row.Preview);
            });
        });
    }

    [Fact]
    public void UnverifiedAccountRowsAreRedactedOnReadAndCannotBeWrittenBack()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabTarget old = Target(BooruUiFixtures.Png(1), count: 1) with { CustomTitle = "Old search" };
        BooruSearchTabTarget anonymous = old with { AccountIndependent = true, Query = "bird" };
        BooruSearchTabState original = new(1, [old, anonymous, old]);
        BooruSearchTabStore legacy = new(lease);
        legacy.Write(original);

        BooruSearchTabStore store = new(lease, requiresAnonymousEvidence: tab => tab.Source == "danbooru");
        AssertRedacted(Assert.IsType<BooruSearchTabState>(store.Read(migrateLegacy: false)));
        AssertRedacted(Assert.IsType<BooruSearchTabState>(legacy.Read())); // inspect the rewritten file
        store.Write(original); // a queued snapshot can predate the change
        AssertRedacted(Assert.IsType<BooruSearchTabState>(legacy.Read()));

        void AssertRedacted(BooruSearchTabState saved)
        {
            Assert.Equal(1, saved.ActiveIndex);
            Assert.All(saved.Tabs, tab => Assert.Equal("Old search", tab!.CustomTitle));
            Assert.True(Assert.Single(saved.Tabs[0]!.Rows!).IsKeyOnly);
            Assert.Equal(old.Rows![0].Post.Id, Assert.Single(saved.Tabs[0]!.Rows!).Post.Id);
            Assert.Equal(anonymous.Rows![0].Preview, Assert.Single(saved.Tabs[1]!.Rows!).Preview);
            Assert.True(Assert.Single(saved.Tabs[2]!.Rows!).IsKeyOnly);
        }
    }

    [Fact]
    public void AccountBoundSearchesSaveOnlyKeysEvenBeforeAnAccountChange() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(
            BooruCallResult<BooruResultPage>.Ok(BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101")))
                with { AccountIndependent = false });
        using BooruPage page = new(harness.Services);
        BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, new Config()));
        BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(page.Model.Search, "cat"));
        BooruComponentDispatcher.Wait(BooruTestSupport.SettleAsync(page.Model.Search));
        Assert.Equal(BooruPreviewState.Ready, Assert.Single(page.Model.Search.View.Rows).Preview);
        page.FlushSearchTabs();
        Assert.True(BooruComponentDispatcher.Wait(store.PendingSave));

        BooruSearchTabState saved = Assert.IsType<BooruSearchTabState>(store.Read());
        Assert.Equal("cat", saved.Tabs[saved.ActiveIndex]!.Query);
        BooruSearchTabRow row = Assert.Single(saved.Tabs[saved.ActiveIndex]!.Rows!);
        Assert.Equal("101", row.Post.Id.PostId);
        Assert.True(row.IsKeyOnly);
    });

    [Fact]
    public void BothStoreBoundariesRedactDisallowedSavedMetadataAndPreviews()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruSearchTabStore store = new(lease);
        byte[] png = BooruUiFixtures.Png(3);
        BooruSearchTabState original = new(1, [
            new(null, null, null, "cat", Rows: [
                new(BooruUiFixtures.Post("101", rating: BooruRating.Explicit).Post, png),
                new(BooruUiFixtures.Post("102", tags: ["blocked"]).Post, png),
                new(BooruUiFixtures.Post("103").Post, png)]),
            Target(png, count: 1)]);
        store.Write(original);

        string path = Path.Combine(profile.Path, BooruSearchTabStore.FileName);
        byte[] beforeFilter = File.ReadAllBytes(path);
        BooruContentProfileStore filters = new(lease);
        using (ProfileAdmissionToken admission = lease.Admission.EnterOrdinaryWriter())
            _ = filters.SaveEditAdmitted(new(filters.Load(), BooruPostClaimRating.General, "blocked"), admission);
        // A tab file from before the restriction can arrive later (for example after a profile restore).
        File.WriteAllBytes(path, beforeFilter);
        AssertRedacted(Assert.IsType<BooruSearchTabState>(store.Read()));
        store.Write(original);
        AssertRedacted(Assert.IsType<BooruSearchTabState>(store.Read()));

        static void AssertRedacted(BooruSearchTabState saved)
        {
            BooruSearchTabRow[] rows = saved.Tabs[0]!.Rows!;
            Assert.True(rows[0].IsKeyOnly);
            Assert.True(rows[1].IsKeyOnly);
            Assert.NotNull(rows[2].Preview);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoredTilesUseTheNormalPreviewPrivacyTreatment(bool hide) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            lease.Admission.CompleteStartup();
            BooruSearchTabStore store = new(lease);
            store.Write(new(0, [new(null, null, null, "cat", Rows:
                [new(BooruUiFixtures.Post("101", rating: BooruRating.Sensitive).Post, BooruUiFixtures.Png(1))])]));
            BooruContentSettings rules = new(BooruPostClaimRating.Explicit, string.Empty, [])
                { SensitivePreviewTreatment = hide ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Blur };
            BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
            BooruUiHarness offline = new();
            using BooruPage page = new(new BooruWorkbenchServices(offline.Search, offline.Queue, offline.Watchers,
                offline.Previews, offline.Clock) { Content = content });
            page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
            BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, new Config()));
            Assert.NotNull(Assert.Single(page.Model.Search.View.Rows).PreviewBytes);
            Window window = new() { Content = page, Width = 1280, Height = 750 };
            window.Show();
            try
            {
                Border? picture = null;
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    window.UpdateLayout();
                    var frame = page.GetVisualDescendants().OfType<Border>().SingleOrDefault(border => border.Name == "BooruPreviewFrame:101");
                    picture = (frame?.Child as BooruPreviewPresentation)?.Children[0] as Border;
                    return picture is not null && (hide
                        || picture.GetVisualDescendants().OfType<Image>().Any(image => image.Source is not null));
                }, "the restored preview privacy presentation");
                if (hide)
                {
                    Assert.False(picture!.IsVisible);
                    Assert.DoesNotContain(page.GetVisualDescendants().OfType<Image>(), image => image.Source is not null
                        && image.GetVisualAncestors().Contains(picture));
                }
                else Assert.IsType<BlurEffect>(picture!.Effect);
                Assert.Equal(0, offline.Previews.Requests);
                Assert.Equal(0, offline.ProviderRequests);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void AHiddenRestoredPageDoesNotRequestItsMissingPreviews()
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            lease.Admission.CompleteStartup();
            BooruSearchTabStore store = new(lease);
            store.Write(new(0, [Target(null, count: 1)]));
            BooruUiHarness offline = new();
            using BooruPage page = new(offline.Services) { IsVisible = false };
            page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
            Window window = new() { Content = page, Width = 1280, Height = 750 };
            window.Show();
            try
            {
                BooruComponentDispatcher.Wait(page.RestoreSearchTabs(store, new Config()));
                ContextGestures.Settle(window);
                Assert.Equal(BooruPreviewState.Pending, Assert.Single(page.Model.Search.View.Rows).Preview);
                Assert.Equal(0, offline.Previews.Requests);
                Assert.Equal(0, offline.ProviderRequests);

                page.IsVisible = true;
                BooruComponentDispatcher.Wait(page.ActivateAsync());
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    window.UpdateLayout();
                    return VisiblePictures(page) == 1;
                }, "the missing preview after opening Booru");
                Assert.Equal(1, offline.Previews.Requests);
                Assert.Equal(0, offline.ProviderRequests);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TwentySavedPreviewsRenderOfflineAndReportRestartTimings() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        byte[] preview = MeasurementPng();
        string fixtureHash = Convert.ToHexString(SHA256.HashData(preview));
        string source = Environment.GetEnvironmentVariable("MEOWCHAN_PERF_SOURCE_HASH")
            ?? "assembly-mvid:" + typeof(BooruPage).Module.ModuleVersionId;
        output.WriteLine("commit\tfixture\tbudget\trun\tload1\tfirst_tile_ms\tlast_preview_ms\tfile_previews\tpreview_requests\tfile_bytes\twrite_ms");
        Measure("448-KiB-control", new(448, 448));
        Measure("default", BooruSearchTabStore.PreviewBudget.Default);

        void Measure(string name, BooruSearchTabStore.PreviewBudget budget)
        {
            const int runs = 5;
            double[][] values = new double[runs][];
            for (int run = 0; run < runs; run++)
            {
                using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun(
                    $"booru-saved-tabs-{name}-{run + 1}", source, fixtureHash, countEveryEvent: true);
                string load = OperatingSystem.IsLinux() ? File.ReadAllText("/proc/loadavg").Split(' ')[0]
                    : Environment.GetEnvironmentVariable("MEOWCHAN_PERF_SYSTEM_LOAD") ?? "unavailable";
                using TempDirectory profile = new();
                using (ProfileLease writer = ProfileLease.Acquire(profile.Path))
                {
                    writer.Admission.CompleteStartup();
                    new BooruSearchTabStore(writer).Write(new(0, [Target(preview, count: 20)]), budget);
                }
                long write = Assert.Single(trace.Snapshot().Events, e => e.Phase == "booru.tabs.write" && e.Outcome == "end").Value;
                long fileBytes = new FileInfo(Path.Combine(profile.Path, BooruSearchTabStore.FileName)).Length;

                using ProfileLease reader = ProfileLease.Acquire(profile.Path);
                reader.Admission.CompleteStartup();
                BooruUiHarness offline = new();
                offline.Previews.OnPreview = _ => preview;
                using BooruPage page = new(offline.Services);
                page.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
                Task restore = page.RestoreSearchTabs(new BooruSearchTabStore(reader), new Config
                {
                    BooruActiveTabPreviewKiB = budget.ActiveKiB,
                    BooruOtherTabPreviewKiB = budget.OtherKiB
                });
                // The balanced grid fills the viewport. Keep every row intersecting it so the measurement
                // includes all twenty previews without a scroll or a resize after the first tile appears.
                Window window = new() { Content = page, Width = 2000, Height = 900 };
                window.Show();
                try
                {
                    BooruComponentDispatcher.Wait(restore);
                    BooruComponentDispatcher.Wait(page.ActivateAsync());
                    Assert.Equal(20, page.Model.Search.View.Rows.Length);
                    PerformanceEvent shown = Assert.Single(trace.Snapshot().Events, e => e.Phase == "booru.tabs.page.shown");
                    long filePreviews = Assert.Single(trace.Snapshot().Events,
                        e => e.Phase == "booru.tabs.preview.file" && e.Request == shown.Request).Value;
                    if (name == "default") Assert.Equal(20L, filePreviews);
                    else Assert.InRange(filePreviews, 1, 19);
                    try
                    {
                        BooruComponentDispatcher.WaitUntil(() =>
                        {
                            window.UpdateLayout();
                            return VisiblePictures(page) == 20 && VisibleEvents(trace.Snapshot(), shown.Request) == 20;
                        }, "all 20 restored thumbnails");
                    }
                    catch (TimeoutException)
                    {
                        var rows = page.Model.Search.View.Rows;
                        var (waiting, decoding) = BooruPreviewWork.Usage;
                        output.WriteLine($"{name} run {run + 1}, file previews {filePreviews}, restored bodies {rows.Count(row => row.PreviewBytes is not null)}, "
                            + $"fallback requests {offline.Previews.Requests}, decode queue {waiting}, in flight {decoding}, "
                            + $"mounted pictures {VisiblePictures(page)}, viewport events {VisibleEvents(trace.Snapshot(), shown.Request)}, "
                            + $"grid rows {page.View.TilePanel?.MeasuredRows}, window {window.ClientSize}");
                        output.WriteLine(string.Join(", ", rows.Select(row => $"{row.Post.PostId}={row.Preview}")));
                        throw;
                    }
                    Assert.Equal(0, offline.ProviderRequests);
                    Assert.Empty(offline.Previews.SampleRequests);

                    PerformanceSnapshot recorded = trace.Snapshot();
                    PerformanceEvent tile = Assert.Single(recorded.Events, e => e.Phase == "booru.tabs.tile.visible" && e.Request == shown.Request);
                    PerformanceEvent last = recorded.Events.Last(e => e.Phase == "booru.tabs.preview.visible" && e.Request == shown.Request);
                    Assert.Equal(20 - filePreviews, offline.Previews.Requests);
                    double ms = 1000d / recorded.Frequency;
                    values[run] = [(tile.Timestamp - shown.Timestamp) * ms, (last.Timestamp - shown.Timestamp) * ms, filePreviews,
                        offline.Previews.Requests, fileBytes, write * ms];
                    WriteRow(name, (run + 1).ToString(CultureInfo.InvariantCulture), load, values[run]);
                }
                finally { window.Close(); }
            }

            var columns = Enumerable.Range(0, values[0].Length).Select(index => values.Select(row => row[index]).Order().ToArray()).ToArray();
            WriteRow(name, "median", "-", columns.Select(column => column[runs / 2]));
            WriteRow(name, "max", "-", columns.Select(column => column[^1]));
        }

        static int VisibleEvents(PerformanceSnapshot snapshot, long request) =>
            snapshot.Events.Count(e => e.Phase == "booru.tabs.preview.visible" && e.Request == request);

        void WriteRow(string budget, string run, string load, IEnumerable<double> values) =>
            output.WriteLine(string.Join('\t', new[] { source, fixtureHash, budget, run, load }
                .Concat(values.Select(value => value.ToString("0.###", CultureInfo.InvariantCulture)))));
    }, timeout: TimeSpan.FromSeconds(90));

    private static BooruSearchTabTarget Target(byte[]? preview, int count) => new(null, null, null, "cat",
        Rows: Enumerable.Range(101, count).Select(id =>
            new BooruSearchTabRow(BooruUiFixtures.Post(id.ToString(CultureInfo.InvariantCulture)).Post, preview)).ToArray());

    private static int VisiblePictures(Control page) => page.GetVisualDescendants().OfType<Image>()
        .Count(image => image.IsEffectivelyVisible && image.Source is not null
            && Avalonia.Automation.AutomationProperties.GetAutomationId(image)?.StartsWith("BooruPreview:", StringComparison.Ordinal) == true);

    private static byte[] MeasurementPng()
    {
        using SKBitmap bitmap = new(144, 144);
        Random random = new(39);
        byte[] bytes = new byte[bitmap.Width * bitmap.Height * 3];
        random.NextBytes(bytes);
        SKColor[] pixels = new SKColor[bitmap.Width * bitmap.Height];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new SKColor(bytes[i * 3], bytes[i * 3 + 1], bytes[i * 3 + 2]);
        bitmap.Pixels = pixels;
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
