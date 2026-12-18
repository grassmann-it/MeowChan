using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

// P-084: stable archive rows cost no inventory; counts are kept per revision/work stamp and read in one batch.
public partial class ReaderAndRasterDeltaTests
{
    private static readonly ResourceId ArchiveListMediaThread = new("fixture", "g", "8400");
    private static readonly ResourceId ArchiveListEmptyThread = new("fixture", "g", "8401");

    [Fact]
    public void ArchiveListCacheKeepsCountsPerRevisionAndWorkStamp()
    {
        ArchiveMediaCountCache cache = new();
        ArchiveThreadSummary summary = new(ArchiveListMediaThread, ArchiveListUrl(ArchiveListMediaThread), "t", "/media/a",
            ThreadSourceState.Active, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 3, Revision: 7);
        ThreadWorkSnapshot work = ArchiveListWork(ArchiveListMediaThread, "/media/a/0.png", MediaWorkStatus.Succeeded);
        ArchiveMediaCountWorkStamp? stamp = cache.Stamp(work);
        Assert.Same(stamp, cache.Stamp(work)); // the same snapshot instance is not restamped
        Assert.Equal(1, cache.StampsBuilt);
        Assert.Equal(1, cache.StampsReused);
        Assert.True(cache.Store(cache.Epoch, summary, stamp, new ArchiveThreadMediaCount(2)));

        // A fresh catalog read of the same revision and an equal work snapshot are hits.
        Assert.True(cache.TryGet(summary with { Title = "renamed" }, cache.Stamp(work with { }), out ArchiveThreadMediaCount? hit));
        Assert.Equal(2, hit.SavedVersions);
        // A new revision, another primary directory, a repair or a new download state invalidate the row.
        Assert.False(cache.TryGet(summary with { Revision = 8 }, stamp, out _));
        Assert.False(cache.TryGet(summary with { MediaDirectory = "/media/b" }, stamp, out _));
        Assert.False(cache.TryGet(summary, cache.Stamp(work with { Intent = WorkIntent.Repairing }), out _));
        Assert.False(cache.TryGet(summary, cache.Stamp(ArchiveListWork(ArchiveListMediaThread, "/media/a/0.png", MediaWorkStatus.Waiting)), out _));
        Assert.False(cache.TryGet(summary, null, out _));

        // Unknown or failed counts are retried, never kept; an old epoch cannot store after a refresh.
        Assert.False(cache.Store(cache.Epoch, summary, stamp, new ArchiveThreadMediaCount(null, Error: "offline")));
        Assert.False(cache.TryGet(summary, stamp, out _));
        int epoch = cache.Epoch;
        cache.Clear();
        Assert.False(cache.Store(epoch, summary, stamp, new ArchiveThreadMediaCount(2)));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void ArchiveListStableRowsSkipInventoryAndChangedRowsAreRecountedInOneBatch()
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media-a"), empty = Path.Combine(profile.Path, "media-b");
        Directory.CreateDirectory(media);
        Directory.CreateDirectory(empty);
        MediaAssetReference[] files = Enumerable.Range(0, 2).Select(index =>
        {
            string path = Path.Combine(media, index + ".png");
            File.WriteAllBytes(path, [1, 2, 3]);
            return new MediaAssetReference(index.ToString("x64"), "m" + index, "original", index + ".png", path, 3,
                new string('a', 64), "https://fixture.invalid/" + index, index + ".png", true);
        }).ToArray();
        MediaAssetSnapshot manifest = new(media, MediaManifestStatus.Available, 3, "fixture", files);
        Task<MediaAssetSnapshot> Open(string path, CancellationToken token) => Task.FromResult(
            ArchiveThreadMediaInventory.Canonical(path) == ArchiveThreadMediaInventory.Canonical(media)
                ? manifest : new MediaAssetSnapshot(path, MediaManifestStatus.Missing, null, null, []));
        ThreadWorkSnapshot[] work = [];
        ArchiveListRun(profile.Path, media, empty, (page, window, border, catalog) =>
        {
            page.GetWorkSnapshots = () => work;
            page.ReadArchiveMediaInventoryAsync = (directories, token) => ArchiveThreadMediaInventory.ReadAsync(directories, token, Open);
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            ArchiveListSettle(page, window);
            Assert.Equal(2, page.ArchiveMediaCountInventories);
            Assert.Equal(1, page.ArchiveMediaCountDirectoryBatches);
            Assert.Equal(2, ArchiveListRow(page, ArchiveListMediaThread).SavedMediaCount);
            Assert.Equal(0, ArchiveListRow(page, ArchiveListEmptyThread).SavedMediaCount);
            Assert.False(page.ArchiveMediaCountLayoutSubscribed); // the visibility request was answered

            // Work of one row changes: only that row is inventoried, the stable row is a cache hit.
            long hits = page.ArchiveMediaCountCacheHits;
            work = [ArchiveListWork(ArchiveListEmptyThread, Path.Combine(empty, "x.png"), MediaWorkStatus.Waiting)];
            page.NotifyArchiveMediaCountsChanged();
            ArchiveListSettle(page, window);
            Assert.Equal(3, page.ArchiveMediaCountInventories);
            Assert.Equal(2, page.ArchiveMediaCountDirectoryBatches);
            Assert.Equal(hits + 1, page.ArchiveMediaCountCacheHits);
            Assert.False(page.ArchiveMediaCountLayoutSubscribed);

            // Equal work in new instances and a forced re-request: every row from the cache, no reader and no scan.
            work = [work[0] with { }];
            page.NotifyArchiveMediaCountsChanged();
            long starts = page.ArchiveMediaCountScanStarts, cached = page.ArchiveMediaCountCachedApplications;
            page.SetObscuredByGallery(true);
            page.SetObscuredByGallery(false);
            ArchiveListSettle(page, window);
            Assert.Equal(3, page.ArchiveMediaCountInventories);
            Assert.Equal(2, page.ArchiveMediaCountDirectoryBatches);
            Assert.Equal(starts, page.ArchiveMediaCountScanStarts);
            Assert.Equal(cached + 1, page.ArchiveMediaCountCachedApplications);

            // A repair (new work state) after a lost file recounts that row and shows the missing version.
            File.Delete(files[1].Path);
            work = [work[0], ArchiveListWork(ArchiveListMediaThread, files[1].Path, MediaWorkStatus.Ready) with { Intent = WorkIntent.Repairing }];
            page.NotifyArchiveMediaCountsChanged();
            ArchiveListSettle(page, window);
            Assert.Equal(4, page.ArchiveMediaCountInventories);
            ArchiveThreadMediaCount lost = Assert.IsType<ArchiveThreadMediaCount>(ArchiveListRow(page, ArchiveListMediaThread).MediaCount);
            Assert.Equal(1, lost.SavedVersions);
            Assert.Equal(1, lost.MissingOrChangedFiles);

            // A new archive revision of one thread, reloaded under the same query, recounts only that thread.
            BooruComponentDispatcher.Wait(catalog.CaptureAsync(ArchiveListSnapshot(ArchiveListEmptyThread, empty, posts: 2)));
            BooruComponentDispatcher.Wait(ArchiveListReload(page));
            ArchiveListSettle(page, window);
            Assert.Equal(5, page.ArchiveMediaCountInventories);
            Assert.Equal(1, ArchiveListRow(page, ArchiveListMediaThread).MediaCount?.MissingOrChangedFiles);

            // An explicit refresh re-reads every shown row (files lost outside the work journal).
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            ArchiveListSettle(page, window);
            Assert.Equal(7, page.ArchiveMediaCountInventories);
        });
    }

    [Fact]
    public void ArchiveListDirtyVisibilityBuildsOneStampMapForFiftyWorkRows()
    {
        using TempDirectory profile = new();
        ResourceId[] ids = Enumerable.Range(0, 50).Select(i => new ResourceId("count-fixture", "g", (9000 + i).ToString())).ToArray();
        var work = ids.Select(id => ArchiveListWork(id, Path.Combine(profile.Path, id.Thread + ".png"), MediaWorkStatus.Waiting)).ToArray();
        ArchiveListRun(profile.Path, profile.Path, profile.Path, (page, window, _, catalog) =>
        {
            foreach (ResourceId id in ids)
                BooruComponentDispatcher.Wait(catalog.CaptureAsync(ArchiveListSnapshot(id, profile.Path, posts: 1)));
            page.ArchivePageSizePreference = 50;
            page.GetWorkSnapshots = () => work;
            page.ReadArchiveMediaInventoryAsync = (_, _) => Task.FromResult(new ArchiveThreadMediaCount(0));
            Assert.True(BooruComponentDispatcher.Wait(page.ApplySearchSpecAsync(new(sources: ["count-fixture"], hasPosts: true))));
            ArchiveListSettle(page, window);
            Assert.Equal(50, page.ArchiveMediaCountCache.RetainedWorkSnapshotCount);
            Assert.Equal(50, page.ArchiveMediaCountCache.Count);

            var cache = page.ArchiveMediaCountCache;
            (long Maps, long Built, long Reused) Before() => (page.ArchiveMediaCountStampMaps, cache.StampsBuilt, cache.StampsReused);
            var before = Before();
            int epoch = cache.Epoch;
            long starts = page.ArchiveMediaCountScanStarts;
            page.SetObscuredByGallery(true);
            page.NotifyArchiveMediaCountsChanged();
            Assert.Equal(before, Before());
            page.SetObscuredByGallery(false);
            Assert.Equal((before.Maps + 1, before.Built, before.Reused + 50), Before());
            Assert.Equal(starts, page.ArchiveMediaCountScanStarts);
            Assert.Equal(epoch, cache.Epoch);

            before = Before();
            page.NotifyArchiveMediaCountsChanged();
            Assert.Equal((before.Maps + 1, before.Built, before.Reused + 50), Before());
            Assert.Equal(starts, page.ArchiveMediaCountScanStarts);

            // Explicit refresh and an intervening work generation are both visible after uncovering.
            page.SetObscuredByGallery(true);
            work[0] = ArchiveListWork(ids[0], Path.Combine(profile.Path, "new.png"), MediaWorkStatus.Succeeded);
            page.InvalidateArchiveMediaCountCache();
            before = Before();
            page.SetObscuredByGallery(false);
            ArchiveListSettle(page, window);
            Assert.Equal((before.Maps + 1, before.Built + 50, before.Reused), Before());
            Assert.Equal(epoch + 1, cache.Epoch);
            Assert.Equal(starts + 1, page.ArchiveMediaCountScanStarts);
            Assert.Equal(0, ArchiveListRow(page, ids[0]).SavedMediaCount);

            epoch = cache.Epoch;
            Assert.True(BooruComponentDispatcher.Wait(page.ApplySearchSpecAsync(new(sources: ["absent"]))));
            ArchiveListSettle(page, window);
            Assert.Empty(page.FindControl<DataGrid>("ArchiveThreadTable")!.ItemsSource!.Cast<ArchiveThreadRow>());
            // Applying a nonempty new query scopes the next stamp to the new epoch.
            Assert.True(BooruComponentDispatcher.Wait(page.ApplySearchSpecAsync(new(sources: ["count-fixture"], sort: ArchiveThreadSort.OldestFirst))));
            ArchiveListSettle(page, window);
            Assert.True(cache.Epoch > epoch);
            Assert.Equal(50, cache.Count);
        });
    }

    [Fact]
    public void ArchiveListRecountsAnEqualRowWhenTheDatabaseScopeChanges()
    {
        using TempDirectory first = new(), second = new();
        BooruComponentDispatcher.Run(async () =>
        {
            using ProfileLease secondLease = ProfileLease.Acquire(second.Path);
            await using ArchiveCatalog secondCatalog = await ArchiveCatalog.OpenAsync(second.Path, secondLease);
            await secondCatalog.CaptureAsync(ArchiveListSnapshot(ArchiveListMediaThread, first.Path, posts: 1));
        });
        bool secondScope = false;
        ArchiveListRun(first.Path, first.Path, first.Path, (page, window, _, _) =>
        {
            page.ReadArchiveMediaInventoryAsync = (_, _) => Task.FromResult(new ArchiveThreadMediaCount(secondScope ? 3 : 1));
            Assert.True(BooruComponentDispatcher.Wait(page.ApplySearchSpecAsync(new())));
            ArchiveListSettle(page, window);
            Assert.Equal(1, ArchiveListRow(page, ArchiveListMediaThread).SavedMediaCount);
            ArchiveSearchSpec applied = page.AppliedSearchSpec!;
            var oldSummary = ArchiveListRow(page, ArchiveListMediaThread).Summary;
            int epoch = page.ArchiveMediaCountCache.Epoch;

            secondScope = true;
            Assert.True(BooruComponentDispatcher.Wait(ArchiveListReload(page)));
            ArchiveListSettle(page, window);
            var current = ArchiveListRow(page, ArchiveListMediaThread);
            Assert.Same(applied, page.AppliedSearchSpec);
            Assert.True(ArchiveMediaCountCache.SameSummary(oldSummary, current.Summary));
            Assert.Equal(epoch + 1, page.ArchiveMediaCountCache.Epoch);
            Assert.Equal(3, current.SavedMediaCount);
        }, token => ArchiveReader.OpenAsync(secondScope ? second.Path : first.Path, token));
    }

    [Fact]
    public void ArchiveListObservesLayoutOnlyWhileAVisibilityRequestIsOpen()
    {
        using TempDirectory profile = new();
        string media = Path.Combine(profile.Path, "media-a"), empty = Path.Combine(profile.Path, "media-b");
        Directory.CreateDirectory(media);
        Directory.CreateDirectory(empty);
        ThreadWorkSnapshot[] work = [];
        ArchiveListRun(profile.Path, media, empty, (page, window, border, _) =>
        {
            page.GetWorkSnapshots = () => work;
            page.ReadArchiveMediaInventoryAsync = (_, _) => Task.FromResult(new ArchiveThreadMediaCount(0));
            BooruComponentDispatcher.Wait(page.ActivateAsync());
            ArchiveListSettle(page, window);
            long subscriptions = page.ArchiveMediaCountLayoutSubscriptions;
            Assert.False(page.ArchiveMediaCountLayoutSubscribed);
            for (int frame = 0; frame < 5; frame++) { page.NotifyArchiveMediaCountsChanged(); ArchiveListSettle(page, window); }
            Assert.False(page.ArchiveMediaCountLayoutSubscribed); // ordinary frames do not observe layout
            Assert.Equal(subscriptions, page.ArchiveMediaCountLayoutSubscriptions);

            long maps = page.ArchiveMediaCountStampMaps;
            page.SetObscuredByGallery(true);
            page.SetObscuredByGallery(false);
            Assert.Equal(maps + 1, page.ArchiveMediaCountStampMaps); // nonempty list, no intersecting work

            // Hidden by an ancestor: a change opens a visibility request and waits without inventory.
            long inventories = page.ArchiveMediaCountInventories;
            border.IsVisible = false;
            ArchiveListSettle(page, window);
            work = [ArchiveListWork(ArchiveListMediaThread, Path.Combine(media, "0.png"), MediaWorkStatus.Succeeded)];
            page.NotifyArchiveMediaCountsChanged();
            ArchiveListSettle(page, window);
            Assert.True(page.ArchiveMediaCountLayoutSubscribed);
            Assert.Equal(inventories, page.ArchiveMediaCountInventories);

            // Shown again: layout delivers the edge, the changed row is counted, and the subscription ends.
            border.IsVisible = true;
            ArchiveListSettle(page, window);
            BooruComponentDispatcher.WaitUntil(() => page.ArchiveMediaCountInventories == inventories + 1
                && !page.ArchiveMediaCountLayoutSubscribed, "a counted row and a released LayoutUpdated subscription");
        });
    }

    private static string ArchiveListUrl(ResourceId id) => "https://fixture.invalid/g/thread/" + id.Thread;

    private static ThreadWorkSnapshot ArchiveListWork(ResourceId id, string destination, MediaWorkStatus status) =>
        new(ArchiveListUrl(id), WorkIntent.Watching, ThreadSourceStateValue.Active, null, false,
        [new MediaWork { ResourceUrl = ArchiveListUrl(id), Generation = 1, MediaIdentifier = "m", DestinationPath = destination,
            DownloadUrl = ArchiveListUrl(id) + "/m", Status = status, Attempts = 1 }]);

    private static CapturedThreadSnapshot ArchiveListSnapshot(ResourceId id, string media, int posts) =>
        new(id, ArchiveListUrl(id), "Thread " + id.Thread, ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, media,
            Enumerable.Range(1, posts).Select(post => new CapturedPost(post.ToString(), post, PostFieldPresence.All, Html: "post " + post)).ToArray());

    private static ArchiveThreadRow ArchiveListRow(ArchivePage page, ResourceId id) =>
        page.FindControl<DataGrid>("ArchiveThreadTable")!.ItemsSource!.Cast<ArchiveThreadRow>().Single(row => row.Summary.Id == id);

    // A plain list reload under the same applied query, as a live/work refresh does (no explicit cache invalidation).
    private static Task<bool> ArchiveListReload(ArchivePage page) => (Task<bool>)typeof(ArchivePage)
        .GetMethod("LoadListAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(page, [null, CancellationToken.None, false, false])!;

    private static void ArchiveListSettle(ArchivePage page, Window window)
    {
        BooruComponentDispatcher.Wait(page.ArchiveMediaCountTask);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ArchiveListRun(string profile, string media, string empty, Action<ArchivePage, Window, Border, ArchiveCatalog> test,
        Func<CancellationToken, Task<ArchiveReader>>? openReader = null) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable scope = AvaloniaLocator.EnterScope();
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
            using ProfileLease lease = ProfileLease.Acquire(profile);
            ArchiveCatalog catalog = BooruComponentDispatcher.Wait(ArchiveCatalog.OpenAsync(profile, lease));
            BooruComponentDispatcher.Wait(catalog.CaptureAsync(ArchiveListSnapshot(ArchiveListMediaThread, media, posts: 1)));
            BooruComponentDispatcher.Wait(catalog.CaptureAsync(ArchiveListSnapshot(ArchiveListEmptyThread, empty, posts: 1)));
            ArchivePage page = new(openReader ?? (token => ArchiveReader.OpenAsync(profile, token)), (_, _) => Task.CompletedTask, _ => { })
            { ArchiveLayoutPreference = "Table" };
            Border border = new() { Child = page };
            Window window = new() { Width = 1500, Height = 900, Content = border };
            try
            {
                page.IsReadable = true;
                page.IsAvailable = true;
                window.Show();
                test(page, window, border, catalog);
            }
            finally
            {
                page.EndLifetime();
                BooruComponentDispatcher.Wait(page.MediaLoadTask);
                BooruComponentDispatcher.Wait(page.ArchiveMediaCountTask);
                window.Close();
                BooruComponentDispatcher.Wait(catalog.DisposeAsync().AsTask());
            }
        });
}
