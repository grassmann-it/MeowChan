using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.WorkViews;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.Tests.Shared;
using SkiaSharp;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruResultActionsTests(ITestOutputHelper output)
{
    private const int WatcherSamples = 20;
    private const int LegacyFirstId = 300;

    // Measure each host separately. Both exercise the original 100 cards and 20 concurrent commits.
    [Fact]
    public void ListActionsUseOneWorkerReadAndNoUiProbesForOneHundredResults() => CheckListActions(measureLegacy: false);

    [Fact]
    public void LegacyListActionsUseTheExpectedUiProbesForOneHundredResults() => CheckListActions(measureLegacy: true);

    // The native Mac runner exhausted two minutes during the 20 full renders.
    // Keep both the sample count and the per-write rendezvous deadlines intact.
    private void CheckListActions(bool measureLegacy) => Run(() =>
        WithCatalogResults((catalog, port, posts, settings, content, now) =>
        {
            Dictionary<BooruPostView, BooruResultMediaStatus> media = new(ReferenceEqualityComparer.Instance);
            long before = Reads(catalog);
            CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
            var states = BooruComponentDispatcher.Wait(port.ReadResultLocalStatesAsync(posts, cancellation, media, content.Snapshot.Filter));
            long workerReads = Reads(catalog) - before;
            Assert.Equal(1, workerReads);
            Assert.Equal(100, states.Count);
            Assert.Equal(40, media.Count);
            Assert.Equal(BooruResultMediaStatus.SavedPhoto, media[posts[0]]);
            Assert.Equal(BooruResultMediaStatus.SavedNotPhoto, media[posts[20]]);
            Assert.False(media.ContainsKey(posts[40]));
            Assert.False(media.ContainsKey(posts[60]));
            media.Clear();
            BooruPostView otherInstance = BooruPostView.From(posts[0].Post, "other");
            BooruComponentDispatcher.Wait(port.ReadResultLocalStatesAsync([otherInstance], cancellation, media, content.Snapshot.Filter));
            Assert.Empty(media);

            int showReads = 0, similarityReads = 0, similarityInvocations = 0;
            void SetHosts(Fixture fixture)
            {
                fixture.View.RestoreMediaSidebar(false);
                fixture.View.ShowInMedia = (identity, _) =>
                {
                    fixture.LocallyOpened.Add(identity.PostId);
                    return Task.FromResult(true);
                };
                fixture.View.FindSimilar = (_, _) =>
                {
                    similarityInvocations++;
                    return Task.FromResult(true);
                };
                fixture.View.IsPostSavedInMedia = identity =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    showReads++;
                    return catalog.Read().VisiblePost(identity) is { LocalAssetId.Length: > 0 };
                };
                fixture.View.CanFindSimilar = identity =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    similarityReads++;
                    BooruPostRecord? record = catalog.Read().VisiblePost(identity);
                    return record is { LocalAssetId.Length: > 0 }
                        && BooruOriginalQueuePort.ClassifySavedMedia(record) == BooruResultMediaStatus.SavedPhoto
                        ? (true, null) : (false, Texts.T("phash.menu.reason.notPhoto"));
                };
            }

            BooruComponentDispatcher.Checkpoint("creating legacy Booru results fixture");
            using (Fixture fallback = new(grid: false))
            {
                foreach (BooruPostView post in posts.Take(40)) fallback.Queue.States[post.PostId] = BooruLocalState.Loaded;
                SetHosts(fallback);
                fallback.RestoreResults(posts);
                fallback.Until(() => fallback.Row("140").Load == BooruRowLoad.AlreadyLoaded, "alternate host local states");
                showReads = similarityReads = 0;
                Border firstFallbackCard = fallback.Hit("101");
                Assert.True(fallback.View.ChooseTileSize(MediaTileSize.Small));
                Assert.Equal(0, showReads);
                Assert.Equal(0, similarityReads);
                Assert.Same(firstFallbackCard, fallback.Hit("101"));
                fallback.View.ForceRebuildForTests();
                Assert.Equal(120, showReads);
                Assert.Equal(40, similarityReads);
                output.WriteLine($"UI catalog probes per 100-card list render, legacy hosts: {showReads} media, {similarityReads} similarity");
                if (measureLegacy)
                    MeasureWatcherCommits(fallback, catalog, now, firstId: LegacyFirstId, label: "legacy probes");
                else
                {
                    // Keep the host transition and the same catalog revisions before the production measurement.
                    for (int index = 0; index < WatcherSamples; index++)
                    {
                        BooruComponentDispatcher.Checkpoint($"preparing watcher history {index + 1}/{WatcherSamples}");
                        BooruCatalogPageBatch batch = StageWatcherPost(catalog, now, LegacyFirstId + index);
                        Assert.True(catalog.CommitPageBatch(batch, admission: null, cancellationToken: cancellation));
                    }
                    fallback.View.ForceRebuildForTests();
                    fallback.Settle("legacy watcher history before switching hosts");
                }
                ContextMenu menu = OpenContext(fallback.Window, fallback.Hit("101"));
                Assert.True(Item(menu, BooruWorkbenchView.MenuShowInMedia).IsEnabled);
                Assert.True(Item(menu, BooruWorkbenchView.MenuFindSimilar).IsEnabled);
                menu.Close();
                Assert.Empty(fallback.LocallyOpened);
                Assert.Equal(0, similarityInvocations);
            }
            if (measureLegacy) return;

            BooruComponentDispatcher.Checkpoint("creating production Booru results fixture");
            using Fixture production = new(grid: false, queue: port, content: content);
            SetHosts(production);
            production.RestoreResults(posts);
            production.Until(() => production.View.Model.Search.ResultMediaEvidenceCurrent(production.View.Model.Search.View),
                "production result media facts");
            showReads = similarityReads = 0;
            Border firstProductionCard = production.Hit("101");
            Assert.True(production.View.ChooseTileSize(MediaTileSize.Small));
            Assert.Same(firstProductionCard, production.Hit("101"));
            production.View.ForceRebuildForTests();
            Assert.Equal(0, showReads);
            Assert.Equal(0, similarityReads);
            output.WriteLine($"UI catalog probes per 100-card list render, production: {showReads} media, {similarityReads} similarity; worker reads per refresh: {workerReads}");
            MeasureWatcherCommits(production, catalog, now, firstId: 400, label: "published facts");
            Assert.Equal(0, showReads);
            Assert.Equal(0, similarityReads);

            AssertPublishedMenus(production, settings, content);
            Assert.Empty(production.LocallyOpened);
            Assert.Equal(0, similarityInvocations);
        }), timeout: TimeSpan.FromMinutes(OperatingSystem.IsMacOS() ? 4 : 2));

    // Verify the live menu independently of the longer concurrent watcher measurements.
    [Fact]
    public void PublishedResultMenusRejectActionsRevokedWhileThePhotoMenuIsOpen() => Run(() =>
        WithCatalogResults((_, port, posts, settings, content, _) =>
        {
            using Fixture fixture = new(grid: false, queue: port, content: content);
            fixture.View.RestoreMediaSidebar(false);
            int calls = 0;
            fixture.View.ShowInMedia = (_, _) => { calls++; return Task.FromResult(true); };
            fixture.View.FindSimilar = (_, _) => { calls++; return Task.FromResult(true); };
            fixture.RestoreResults(posts);
            fixture.Until(() => fixture.View.Model.Search.ResultMediaEvidenceCurrent(fixture.View.Model.Search.View),
                "published media evidence for the result menu");
            fixture.View.IsPostSavedInMedia = _ => throw new InvalidOperationException("Unexpected synchronous asset lookup.");
            fixture.View.CanFindSimilar = _ => throw new InvalidOperationException("Unexpected synchronous similarity lookup.");
            AssertPublishedMenus(fixture, settings, content);
            Assert.Equal(0, calls);
        }));

    private static void WithCatalogResults(Action<BooruCatalogStore, BooruOriginalQueuePort, BooruPostView[],
        BooruContentSettings, BooruWorkspaceContent, DateTimeOffset> check)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(profile.Path, lease);
        DownloadQueue downloads = new(2, 1L << 30);
        try
        {
            BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
            BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
            BooruOriginalQueue originals = new(downloads, catalog, profile.Path, allowsContent: content.Allows);
            using BooruOriginalQueuePort port = new(originals, catalog, BooruUiFixtures.Source);
            BooruPostView[] posts = Enumerable.Range(101, 100).Select(id => BooruUiFixtures.Post(id.ToString(),
                original: id >= 161 && id <= 180 ? BooruOriginalAccess.NotOffered
                    : id >= 141 && id <= 160 ? BooruOriginalAccess.Restricted : BooruOriginalAccess.Available,
                tags: id == 101 ? ["revoked_at_click"] : ["cat"], preview: false)).ToArray();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (BooruPostView post in posts.Take(40))
            {
                catalog.UpsertPost(BooruClaimMapper.Map(post.Post), now);
                string extension = int.Parse(post.PostId) <= 120 ? ".png" : ".mp4";
                catalog.LinkLocalAsset(post.SourceId, post.PostId, "asset-" + post.PostId,
                    Path.Combine(profile.Path, "media", post.PostId + extension));
            }
            catalog.UpsertWatcher(new("watcher", BooruUiFixtures.Source, "cat", "Active", now));
            check(catalog, port, posts, settings, content, now);
        }
        finally
        {
            BooruComponentDispatcher.RecordPhase("disposing Booru result download queue");
            BooruComponentDispatcher.Wait(downloads.DisposeAsync().AsTask());
        }
    }

    private static void AssertPublishedMenus(Fixture production, BooruContentSettings settings, BooruWorkspaceContent content)
    {
        ContextMenu OpenResultMenu(string postId)
        {
            Border hit = production.Hit(postId);
            hit.BringIntoView();
            production.Settle();
            return OpenContext(production.Window, hit);
        }

        ContextMenu video = OpenResultMenu("121");
        Assert.True(Item(video, BooruWorkbenchView.MenuShowInMedia).IsEnabled);
        MenuItem videoSimilarity = Item(video, BooruWorkbenchView.MenuFindSimilar);
        Assert.False(videoSimilarity.IsEnabled);
        Assert.Contains(Texts.T("phash.menu.reason.notPhoto"), AutomationProperties.GetHelpText(videoSimilarity));
        video.Close();
        ContextMenu missing = OpenResultMenu("161");
        Assert.DoesNotContain(MediaMenuBuilder.MenuItems(missing), item => Equals(item.Tag, BooruWorkbenchView.MenuShowInMedia));
        Assert.False(Item(missing, BooruWorkbenchView.MenuFindSimilar).IsEnabled);
        missing.Close();
        ContextMenu photo = OpenResultMenu("101");
        MenuItem show = Item(photo, BooruWorkbenchView.MenuShowInMedia);
        MenuItem similar = Item(photo, BooruWorkbenchView.MenuFindSimilar);
        Assert.True(show.IsEnabled);
        Assert.True(similar.IsEnabled);
        Assert.True(show.Command!.CanExecute(show.CommandParameter));
        Assert.True(similar.Command!.CanExecute(similar.CommandParameter));
        Assert.Equal(Texts.T("booru.ui.post.title", "101"), AutomationProperties.GetName(photo));
        BooruContentSettings stricter = settings with { GlobalBlacklist = "revoked_at_click" };
        content.Publish(new(BooruContentProfileState.Ready, stricter, new(2, stricter)));
        foreach (MenuItem item in new[] { show, similar })
        {
            Assert.False(item.Command!.CanExecute(item.CommandParameter));
            item.Command.Execute(item.CommandParameter);
        }
        photo.Close();
    }

    private static long Reads(BooruCatalogStore catalog)
    {
        BooruCatalogStoreCounters counters = catalog.Counters;
        return counters.FullReads + counters.CachedReads;
    }

    private static BooruCatalogPageBatch StageWatcherPost(BooruCatalogStore catalog, DateTimeOffset now, int id)
    {
        BooruCatalogPageBatch batch = catalog.BeginPageBatch();
        catalog.RecordObservation(BooruClaimMapper.Map(BooruUiFixtures.Post(id.ToString()).Post),
            now, BooruFindingKind.Watcher, "watcher", "cat", batch: batch);
        return batch;
    }

    private void MeasureWatcherCommits(Fixture fixture, BooruCatalogStore catalog, DateTimeOffset now, int firstId, string label)
    {
        double[] gaps = new double[WatcherSamples];
        CancellationToken cancellation = BooruComponentDispatcher.Cancellation;
        for (int index = 0; index < gaps.Length; index++)
        {
            string sample = $"watcher sample {index + 1}/{gaps.Length} ({label})";
            BooruComponentDispatcher.Checkpoint($"staging {sample}");
            BooruCatalogPageBatch batch = StageWatcherPost(catalog, now, firstId + index);
            TaskCompletionSource committing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim renderStarted = new();
            catalog.BeforeAdmittedMutationForTests = _ =>
            {
                committing.TrySetResult();
                Assert.True(renderStarted.Wait(TimeSpan.FromSeconds(15), cancellation));
            };
            Task<bool> commit = Task.Run(() => catalog.CommitPageBatch(batch, admission: null, cancellationToken: cancellation), cancellation);
            BooruComponentDispatcher.RunWithCleanup(() =>
            {
                BooruComponentDispatcher.Checkpoint($"waiting for the catalog writer for {sample}");
                // The worker needs no dispatcher work to enter the catalog mutation. Start the measure
                // before pumping UI callbacks that may be waiting for this same catalog lock.
                committing.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellation).GetAwaiter().GetResult();
                BooruComponentDispatcher.Checkpoint($"rebuilding 100 result cards for {sample}");
                long started = Stopwatch.GetTimestamp();
                renderStarted.Set();
                fixture.View.ForceRebuildForTests();
                fixture.Settle(sample);
                gaps[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }, () =>
            {
                BooruComponentDispatcher.RecordPhase($"joining the catalog writer for {sample}");
                renderStarted.Set();
                try { Assert.True(BooruComponentDispatcher.Wait(commit)); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                finally { catalog.BeforeAdmittedMutationForTests = null; }
            });
        }
        Array.Sort(gaps);
        output.WriteLine($"UI gap during watcher commit ({label}, {gaps.Length} samples): p95 {gaps[18]:F2} ms, max {gaps[^1]:F2} ms");
    }

    [Fact]
    public void ClickingPlusAtCapacityLeavesEnterInTheSearchField() => Run(() =>
    {
        using Fixture fixture = new();
        fixture.View.SearchTabsLimit = () => 2;
        Assert.True(fixture.View.TryShowQueryInNewTab("first"));
        Assert.True(fixture.View.TryShowQueryInNewTab("cat"));
        fixture.Settle();
        Button plus = ByAutomationId<Button>(fixture.View, BooruWorkbenchView.NewSearchTabName);
        Assert.True(plus.Focusable);
        Assert.True(plus.IsTabStop);
        Click(plus);
        fixture.Settle();
        Assert.True(ByAutomationId<TextBox>(fixture.View, BooruWorkbenchView.InputName).IsFocused);
        Key(fixture.Window, PhysicalKey.Enter);
        fixture.Settle();
        Assert.Equal(("cat", 1), Assert.Single(fixture.Harness.Search.Searches));
        Assert.Equal(2, fixture.View.SearchTabs.Ids.Count);
    });

    [Fact]
    public void MiddleClosingBackgroundWatchersLeavesArrowKeysOnTheFocusedHit() => Run(() =>
    {
        using Fixture fixture = new();
        fixture.View.ShowWatchers();
        Assert.True(fixture.View.TryShowQueryInNewTab("cat"));
        fixture.Search("cat");
        Border hit = fixture.Hit("101");
        Assert.True(hit.Focus());
        TabItem watchers = ByAutomationId<TabItem>(fixture.View, BooruWorkbenchView.WatchersTabName);
        Button close = ByAutomationId<Button>(watchers, BooruWorkbenchView.CloseWatchersName);
        Assert.False(close.Focusable);
        Assert.False(close.IsTabStop);
        Rect bounds = Bounds(watchers, fixture.Window);
        Point header = new(bounds.Left + 8, bounds.Center.Y);
        fixture.Window.MouseDown(header, MouseButton.Middle);
        fixture.Window.MouseUp(header, MouseButton.Middle);
        fixture.Settle();
        Assert.DoesNotContain(watchers, ByAutomationId<TabControl>(fixture.View, BooruWorkbenchView.TabsName).Items);
        Assert.Same(hit, fixture.Window.FocusManager?.GetFocusedElement());
        Key(fixture.Window, PhysicalKey.ArrowRight);
        fixture.Settle();
        Assert.Same(fixture.Hit("102"), fixture.Window.FocusManager?.GetFocusedElement());
    });

    private static T ByAutomationId<T>(Visual owner, string id) where T : Control =>
        Assert.Single(owner.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGridHasOnePreviewPerHitAndKeepsFocusOnTheScrolledHitAfterAnAction(bool separate) => Run(() =>
    {
        Texts.SetLanguage("de");
        using Fixture fixture = new(separate, perPage: 10);
        fixture.Search("cat");
        ScrollViewer scroll = Find<ScrollViewer>(fixture.View, "BooruResultScroll");
        Border[] tiles = fixture.View.TilePanel!.Children.Cast<Border>().ToArray();
        Assert.Equal(10, tiles.Length);
        // The sidebar also contributes bitmaps to the window-wide count in Search.
        fixture.Until(() => tiles.All(tile => tile.GetVisualDescendants().OfType<Image>()
            .Any(image => image.Source is Bitmap)), "a decoded preview on every grid hit");
        var rows = fixture.View.Model.Search.View.Rows;
        Assert.Equal(tiles.Length, rows.Length);
        foreach (BooruResultRowView row in rows)
        {
            string postId = row.Post.PostId;
            Border tile = fixture.Hit(postId);
            Assert.Contains(tile, tiles);
            Assert.Equal(tile.Name, AutomationProperties.GetAutomationId(tile));
            string? accessibleName = AutomationProperties.GetName(tile);
            Assert.False(string.IsNullOrWhiteSpace(accessibleName));
            Assert.Contains(Texts.T("booru.ui.post.title", postId), accessibleName);
            Assert.Contains(BooruText.ProviderRating(row.Post), accessibleName);
            Assert.Single(tile.GetSelfAndVisualDescendants().OfType<Border>(), IsHit);
            Assert.Single(tile.GetSelfAndLogicalDescendants().OfType<Border>(), IsHit);
            Border frame = Assert.Single(tile.GetVisualDescendants().OfType<Border>(),
                border => border.Name?.StartsWith("BooruPreviewFrame:", StringComparison.Ordinal) == true);
            Assert.Single(tile.GetVisualDescendants().OfType<Image>(), image => image.Source is Bitmap);
            Assert.DoesNotContain(tile.GetLogicalDescendants().OfType<Button>(),
                button => button.Name?.StartsWith(BooruWorkbenchView.OpenPostPrefix, StringComparison.Ordinal) == true);
            Rect tileBounds = Bounds(tile, scroll);
            Assert.True(tileBounds.Contains(Bounds(frame, scroll)));
            Assert.InRange(frame.Bounds.Width - (tileBounds.Width - tile.BorderThickness.Left - tile.BorderThickness.Right), -1, 1);
            Assert.InRange(frame.Bounds.Width - frame.Bounds.Height, -1, 1);
        }

        Assert.True(fixture.Hit("101").Focus());
        Key(fixture.Window, PhysicalKey.End);
        fixture.Settle();
        Assert.True(scroll.Offset.Y > 0);
        Border last = fixture.Hit("110");
        Assert.Same(last, fixture.Window.FocusManager?.GetFocusedElement());
        Rect visible = Bounds(last, scroll);
        Assert.InRange(visible.Center.Y, 0, scroll.Viewport.Height);

        ContextMenu menu = OpenContext(fixture.Window, last);
        Click(Item(menu, BooruWorkbenchView.MenuLoad));
        fixture.Until(() => fixture.Row("110").Load == BooruRowLoad.Queued
            && ReferenceEquals(last, fixture.Window.FocusManager?.GetFocusedElement()), "the queued hit's focus");
        Assert.Equal(tiles, fixture.View.TilePanel!.Children.Cast<Border>());
        Assert.Equal(("110", BooruLoadOrigin.Search, "cat"), Assert.Single(fixture.Queue.Loads));
        Assert.True(fixture.Window.IsVisible);
        Assert.True(scroll.Offset.Y > 0);
        Assert.InRange(Bounds(fixture.Hit("110"), scroll).Center.Y, 0, scroll.Viewport.Height);
    });

    [Theory]
    [MemberData(nameof(BooruListLayoutTests.Languages), MemberType = typeof(BooruListLayoutTests))]
    public void PointerKeyboardMiddleAndMoreOperateOnTheirNamedGridHit(string language) => Run(() =>
    {
        using Fixture fixture = new();
        fixture.Queue.States["101"] = BooruLocalState.Loaded;
        fixture.View.ShowInMedia = (identity, _) => { fixture.LocallyOpened.Add(identity.PostId); return Task.FromResult(true); };
        fixture.Search("cat");
        Texts.SetLanguage(language);
        fixture.Settle();
        fixture.View.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        fixture.Settle();
        Border first = fixture.Hit("101"), second = fixture.Hit("102");

        ContextMenu saved = OpenContext(fixture.Window, first);
        Assert.DoesNotContain(MediaMenuBuilder.MenuItems(saved), item => Equals(item.Tag, BooruWorkbenchView.MenuLoad));
        Assert.Equal(CommandCatalog.Label("post.open-source"), Item(saved, BooruWorkbenchView.MenuOpenPost).Header);
        Click(Item(saved, BooruWorkbenchView.MenuShowInMedia));
        Assert.Equal("101", Assert.Single(fixture.LocallyOpened));

        Point a = fixture.Picture("101"), b = fixture.Picture("102");
        fixture.Window.MouseDown(a, MouseButton.Middle);
        fixture.Window.MouseUp(b, MouseButton.Middle);
        Assert.Empty(fixture.Harness.Links.Opened);
        fixture.Window.MouseDown(b, MouseButton.Middle);
        fixture.Window.MouseUp(b, MouseButton.Middle);
        Assert.Equal(Url("102"), Assert.Single(fixture.Harness.Links.Opened));

        fixture.Window.MouseDown(b, MouseButton.Right);
        fixture.Window.MouseUp(b, MouseButton.Right);
        fixture.Settle();
        ContextMenu pointerMenu = Assert.IsType<ContextMenu>(second.ContextMenu);
        Assert.True(pointerMenu.IsOpen);
        Assert.Equal(Texts.T("booru.ui.post.title", "102"), AutomationProperties.GetName(pointerMenu));
        Assert.Equal(Texts.T("booru.media.copyPost"), Item(pointerMenu, BooruWorkbenchView.MenuCopyLink).Header);
        Click(Item(pointerMenu, BooruWorkbenchView.MenuCopyLink));

        Assert.False(Find<Button>(fixture.View, "BooruMore").IsVisible);
        ContextMenu firstMenu = OpenContext(fixture.Window, first);
        Assert.Equal(Texts.T("booru.ui.post.title", "101"), AutomationProperties.GetName(firstMenu));
        MenuItem copy = Assert.Single(MediaMenuBuilder.MenuItems(firstMenu), item => Equals(item.Tag, BooruWorkbenchView.MenuCopyLink));
        if (firstMenu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Items.Contains(copy)) is { } copyGroup)
        {
            copyGroup.IsSubMenuOpen = true;
            fixture.Settle();
        }
        Click(copy);
        Assert.Equal(new[] { Url("102"), Url("101") }, fixture.Harness.Links.Copied);
        Assert.Empty(fixture.Queue.Loads);
        Assert.Single(fixture.Harness.Search.Searches);
    });

    [Fact]
    public void OldPopupAndPointerPressCannotActOnReboundRowsAndLateWorkCannotReachAnotherTab() => Run(() =>
    {
        using Fixture fixture = new();
        fixture.View.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        fixture.Search("cat");
        ContextMenu context = OpenContext(fixture.Window, fixture.Hit("102"));
        MenuItem oldLoad = Item(context, BooruWorkbenchView.MenuLoad);
        TaskCompletionSource<BooruLoadResult> load = new();
        fixture.Queue.Load = () => load.Task;
        Click(oldLoad);
        fixture.Until(() => fixture.Row("102").Load == BooruRowLoad.Handing, "the original admission");

        TaskCompletionSource copy = new();
        fixture.Harness.Links.OnCopy = url => url == Url("101") ? copy.Task : Task.CompletedTask;
        ContextMenu copyMenu = OpenContext(fixture.Window, fixture.Hit("101"));
        MenuItem oldCopy = Item(copyMenu, BooruWorkbenchView.MenuCopyLink);
        Click(oldCopy);
        Assert.Equal(Url("101"), Assert.Single(fixture.Harness.Links.Copied));

        Border oldTile = fixture.Hit("102");
        Point picture = fixture.Picture("102");
        fixture.Window.MouseDown(picture, MouseButton.Middle);
        Assert.True(fixture.View.ChooseTileSize(MediaTileSize.Medium));
        fixture.Settle();
        Assert.Same(oldTile, fixture.Hit("102"));
        fixture.Window.MouseUp(fixture.Picture("102"), MouseButton.Middle);
        Assert.Empty(fixture.Harness.Links.Opened);

        fixture.Window.MouseDown(fixture.Picture("102"), MouseButton.Middle);
        fixture.View.ForceRebuildForTests();
        fixture.Settle();
        Assert.NotSame(oldTile, fixture.Hit("102"));
        fixture.Window.MouseUp(fixture.Picture("102"), MouseButton.Middle);
        Assert.Empty(fixture.Harness.Links.Opened);

        int originalTab = Assert.IsType<int>(fixture.View.SearchTabs.ActiveId);
        Click(Find<Button>(fixture.View, BooruWorkbenchView.NewSearchTabName));
        fixture.Settle();
        Assert.NotEqual(originalTab, fixture.View.SearchTabs.ActiveId);
        fixture.Search("blue_eyes");
        Assert.Equal(BooruRowLoad.Idle, fixture.Row("102").Load);
        Assert.False(oldLoad.Command!.CanExecute(oldLoad.CommandParameter));
        Assert.False(oldCopy.Command!.CanExecute(oldCopy.CommandParameter));
        oldLoad.Command.Execute(oldLoad.CommandParameter);
        oldCopy.Command.Execute(oldCopy.CommandParameter);
        Assert.Equal(("102", BooruLoadOrigin.Search, "cat"), Assert.Single(fixture.Queue.Loads));
        Assert.Equal(Url("101"), Assert.Single(fixture.Harness.Links.Copied));

        load.SetResult(new BooruLoadResult(BooruLoadStatus.Failed, "old-admission"));
        copy.SetResult();
        fixture.Settle();
        Assert.Equal(BooruRowLoad.Idle, fixture.Row("102").Load);
        Assert.False(Find<TextBlock>(fixture.View.Footer, BooruWorkbenchView.LinkNoteName).IsVisible);

        fixture.Queue.Load = null;
        ContextMenu current = OpenContext(fixture.Window, fixture.Hit("102"));
        Click(Item(current, BooruWorkbenchView.MenuLoad));
        fixture.Until(() => fixture.Row("102").Load == BooruRowLoad.Queued, "the current admission");
        Assert.Equal(("102", BooruLoadOrigin.Search, "blue_eyes"), fixture.Queue.Loads[1]);
        ContextMenu currentCopy = OpenContext(fixture.Window, fixture.Hit("102"));
        Click(Item(currentCopy, BooruWorkbenchView.MenuCopyLink));
        Assert.Equal(Url("102"), fixture.Harness.Links.Copied[1]);
        Assert.True(Find<TextBlock>(fixture.View.Footer, BooruWorkbenchView.LinkNoteName).IsVisible);
    });

    [Fact]
    public void GridTileSizeAndFitUpdateOneHundredTilesInPlaceAndRebuildOnNewRevision() => Run(() =>
    {
        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 64 });
        try
        {
            using Fixture fixture = new(grid: true);
            fixture.View.RestoreMediaSidebar(false);
            BooruReviewTestPlatform.Resize(fixture.Window, 1280);
            fixture.Settle();

            using SKBitmap wideSource = new(512, 256);
            wideSource.Erase(SKColors.SteelBlue);
            using SKImage wideImage = SKImage.FromBitmap(wideSource);
            using SKData encoded = wideImage.Encode(SKEncodedImageFormat.Png, 100);
            byte[] widePng = encoded.ToArray();

            BooruPostView[] posts = Enumerable.Range(101, 100)
                .Select(id => BooruUiFixtures.Post(id.ToString(), preview: id <= 104))
                .ToArray();
            int probes = 0;
            fixture.View.IsPostSavedInMedia = _ => { probes++; return false; };
            fixture.View.CanFindSimilar = _ => { probes++; return (false, null); };

            Image? PreviewImage(string id) => fixture.View.GetVisualDescendants().OfType<Image>()
                .FirstOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:" + id);

            fixture.RestoreResults(posts, initialPreviewBytes: widePng, previewCount: 4);
            BooruTilePanel panel = Assert.IsType<BooruTilePanel>(fixture.View.TilePanel);
            Control[] initialTiles = panel.Children.ToArray();
            Assert.Equal(100, initialTiles.Length);
            int largeColumns = panel.MeasuredColumns;
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap bitmap && bitmap.PixelSize.Width >= 400
                && PreviewImage("102")?.Source is Bitmap && PreviewImage("103")?.Source is Bitmap
                && PreviewImage("104")?.Source is Bitmap,
                "the initial large-tile cropped previews");
            Image firstImage = Assert.IsType<Image>(PreviewImage("101"));
            int largeWidth = Assert.IsAssignableFrom<Bitmap>(firstImage.Source).PixelSize.Width;
            Assert.Equal(Stretch.UniformToFill, firstImage.Stretch);

            // Tile size changes update panel layout and preview target edge in-place without rebuilding any of the 100 tiles.
            probes = 0;
            Assert.True(fixture.View.ChooseTileSize(MediaTileSize.Small));
            fixture.Settle();
            Assert.Same(panel, fixture.View.TilePanel);
            for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
            Assert.Equal(BooruTileMetrics.CellWidth(MediaTileSize.Small), panel.MinimumColumnWidth);
            Assert.True(panel.MeasuredColumns > largeColumns);
            Assert.Equal(0, probes);
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap bitmap && bitmap.PixelSize.Width < largeWidth,
                "the smaller tile preview decode target");
            int smallWidth = Assert.IsAssignableFrom<Bitmap>(PreviewImage("101")!.Source).PixelSize.Width;

            Assert.True(fixture.View.ChooseTileSize(MediaTileSize.Medium));
            fixture.Settle();
            Assert.Same(panel, fixture.View.TilePanel);
            for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
            Assert.Equal(BooruTileMetrics.CellWidth(MediaTileSize.Medium), panel.MinimumColumnWidth);
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap bitmap && bitmap.PixelSize.Width > smallWidth,
                "the medium-tile cropped preview decode target");
            int mediumCropWidth = Assert.IsAssignableFrom<Bitmap>(PreviewImage("101")!.Source).PixelSize.Width;

            // Tile fit changes update Stretch and preview target edge in-place across the tiles.
            fixture.View.ChooseTileFit(BooruTileFit.Letterbox);
            fixture.Settle();
            Assert.Same(panel, fixture.View.TilePanel);
            for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap bitmap && bitmap.PixelSize.Width < mediumCropWidth
                && PreviewImage("102")?.Source is Bitmap && PreviewImage("103")?.Source is Bitmap
                && PreviewImage("104")?.Source is Bitmap,
                "the letterbox preview decode targets");
            foreach (string id in new[] { "101", "102", "103", "104" })
                Assert.Equal(Stretch.Uniform, Assert.IsType<Image>(PreviewImage(id)).Stretch);

            fixture.View.ChooseTileFit(BooruTileFit.Crop);
            fixture.Settle();
            Assert.Same(panel, fixture.View.TilePanel);
            for (int i = 0; i < initialTiles.Length; i++) Assert.Same(initialTiles[i], panel.Children[i]);
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap bitmap && bitmap.PixelSize.Width == mediumCropWidth,
                "the restored cropped preview decode target");
            Assert.Equal(Stretch.UniformToFill, Assert.IsType<Image>(PreviewImage("101")).Stretch);
            Assert.Equal(0, probes);

            // A new ResultRevision still performs a genuine rebuild.
            BooruResultRevision previousRevision = fixture.View.Model.Search.View.ResultRevision;
            fixture.RestoreResults(posts, initialPreviewBytes: widePng, previewCount: 4);
            Assert.NotEqual(previousRevision, fixture.View.Model.Search.View.ResultRevision);
            Assert.NotSame(panel, fixture.View.TilePanel);
            Assert.NotSame(initialTiles[0], fixture.Hit("101"));
        }
        finally { Config.MediaDecoderOptions.Configure(prior); }
    });

    [Fact]
    public void GridTileFitChangeWithInvalidArrangeKeepsBoundBitmapUntilArrangeAndRebindsLoadingTiles() => Run(() =>
    {
        Config.MediaDecoderOptions prior = Config.MediaDecoderOptions.Current;
        Config.MediaDecoderOptions.Configure(prior with { ActivePreviewMiB = 32 });
        TaskCompletionSource<byte[]?> preview102 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> preview103 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tile102Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tile102Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var fixture = new Fixture(grid: true, perPage: 3);
            fixture.View.RestoreMediaSidebar(false);
            fixture.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium, BooruTileFit.Crop);
            fixture.Settle();

            byte[] widePng = EncodePng(512, 256);
            fixture.Harness.Previews.OnPreviewAsync = (post, token) => post.PostId switch
            {
                "101" => Task.FromResult<byte[]?>(widePng),
                "102" => preview102.Task.WaitAsync(token),
                "103" => preview103.Task.WaitAsync(token),
                _ => Task.FromResult<byte[]?>(null)
            };

            Image? PreviewImage(string id) => fixture.View.GetVisualDescendants().OfType<Image>()
                .FirstOrDefault(image => AutomationProperties.GetAutomationId(image) == "BooruPreview:" + id);

            Image? image101 = null;
            Bitmap? bound101 = null;
            bool disposedWhileBound = false;
            BitmapDisposalProbe crop101Probe = new(() =>
            {
                if (image101 is not null && bound101 is not null && ReferenceEquals(image101.Source, bound101))
                    disposedWhileBound = true;
            });
            CancellationToken tile102CropToken = default;
            int letterboxDecodes101 = 0, letterboxDecodes102 = 0, letterboxDecodes103 = 0;

            fixture.View.DecodeThumbnailForTests = (post, edge, crop, decodeDefault, token) =>
            {
                if (post.PostId == "101" && crop)
                {
                    PixelSize size = BooruWorkbenchView.ThumbnailDecodeSize(new PixelSize(512, 256), edge, crop: true);
                    return (TrackedBitmap.FromPng(EncodePng(size.Width, size.Height), crop101Probe), false);
                }
                if (post.PostId == "102" && crop)
                {
                    tile102CropToken = token;
                    tile102Started.TrySetResult();
                    tile102Gate.Task.Wait(token);
                    return decodeDefault();
                }
                if (!crop)
                {
                    if (post.PostId == "101") Interlocked.Increment(ref letterboxDecodes101);
                    else if (post.PostId == "102") Interlocked.Increment(ref letterboxDecodes102);
                    else if (post.PostId == "103") Interlocked.Increment(ref letterboxDecodes103);
                }
                return decodeDefault();
            };

            int gridBitmapsBefore = PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps;
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(fixture.View.Model.Search, "cat"));
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap, "the initial cropped preview for 101");
            image101 = Assert.IsType<Image>(PreviewImage("101"));
            bound101 = Assert.IsAssignableFrom<Bitmap>(image101.Source);
            int cropWidth101 = bound101.PixelSize.Width;
            Assert.True(cropWidth101 > bound101.PixelSize.Height);
            Assert.Equal(Stretch.UniformToFill, image101.Stretch);
            BooruTilePanel panel = Assert.IsType<BooruTilePanel>(fixture.View.TilePanel);
            Size frameSizeBefore = Find<Border>(fixture.Hit("101"), "BooruPreviewFrame:101").Bounds.Size;

            // Hold tile 102's cropped thumbnail decode in flight while tile 103 is still waiting on the provider.
            preview102.SetResult(widePng);
            BooruComponentDispatcher.Wait(tile102Started.Task, "tile 102 cropped decode in flight");
            Assert.False(tile102CropToken.IsCancellationRequested);
            Assert.Null(PreviewImage("102")?.Source);
            Assert.Null(PreviewImage("103")?.Source);

            // Invalidate arrange while keeping size constant, then switch fit before arrange runs.
            panel.InvalidateArrange();
            Assert.False(panel.IsArrangeValid);
            fixture.View.ChooseTileFit(BooruTileFit.Letterbox);

            // Until arrange runs, the bound bitmap stays alive and the in-flight decode is not orphaned.
            Assert.Equal(0, crop101Probe.Disposals);
            Assert.Same(bound101, image101.Source);
            Assert.False(tile102CropToken.IsCancellationRequested);
            Assert.True(PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps - gridBitmapsBefore >= 1);

            // Arrange at the same tile size detaches and disposes the old bitmap, cancels 102's old decode, and rebinds all tiles.
            fixture.Settle();
            Assert.True(panel.IsArrangeValid);
            Assert.Same(panel, fixture.View.TilePanel);
            Assert.Equal(frameSizeBefore, Find<Border>(fixture.Hit("101"), "BooruPreviewFrame:101").Bounds.Size);
            BooruComponentDispatcher.Wait(crop101Probe.Disposed, "disposal of replaced crop bitmap for 101");
            Assert.False(disposedWhileBound);
            Assert.Equal(1, crop101Probe.Disposals);
            Assert.True(tile102CropToken.IsCancellationRequested);

            preview103.SetResult(widePng);
            fixture.Until(() => PreviewImage("101")?.Source is Bitmap b101 && b101.PixelSize.Width < cropWidth101
                && PreviewImage("102")?.Source is Bitmap b102 && b102.PixelSize.Width < cropWidth101
                && PreviewImage("103")?.Source is Bitmap b103 && b103.PixelSize.Width < cropWidth101,
                "letterbox previews for loaded and previously loading tiles");

            foreach (string id in new[] { "101", "102", "103" })
                Assert.Equal(Stretch.Uniform, Assert.IsType<Image>(PreviewImage(id)).Stretch);
            Assert.True(Volatile.Read(ref letterboxDecodes101) >= 1);
            Assert.True(Volatile.Read(ref letterboxDecodes102) >= 1);
            Assert.True(Volatile.Read(ref letterboxDecodes103) >= 1);
            Assert.Equal(3, fixture.View.DecodedBitmapCountForTests);
            Assert.Equal(3, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.BooruGrid).Bitmaps - gridBitmapsBefore);
        }
        finally
        {
            tile102Gate.TrySetResult();
            preview102.TrySetResult(null);
            preview103.TrySetResult(null);
            Config.MediaDecoderOptions.Configure(prior);
        }
    });

    [Fact]
    public void GridKeyboardTileSizeChangeKeepsFocusedMiddleCardInViewportWithoutRefocusing() => Run(() =>
    {
        using var fixture = new Fixture(grid: true);
        fixture.View.RestoreMediaSidebar(false);
        fixture.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Small);
        fixture.Settle();

        BooruPostView[] posts = Enumerable.Range(101, 100)
            .Select(id => BooruUiFixtures.Post(id.ToString(), preview: false))
            .ToArray();
        fixture.RestoreResults(posts);
        BooruTilePanel panel = Assert.IsType<BooruTilePanel>(fixture.View.TilePanel);
        Assert.Equal(100, panel.Children.Count);

        Border middle = fixture.Hit("150");
        ScrollViewer scroll = Assert.IsType<ScrollViewer>(panel.FindAncestorOfType<ScrollViewer>());
        ScrollContentPresenter presenter = middle.GetVisualAncestors().OfType<ScrollContentPresenter>().First();

        static bool IntersectsScrollViewport(Control tile, ScrollContentPresenter viewport) =>
            Bounds(tile, viewport).Intersects(new Rect(default, viewport.Bounds.Size));

        middle.BringIntoView();
        fixture.Settle();
        Assert.True(middle.Focus(NavigationMethod.Directional));
        fixture.Settle();
        Assert.Same(middle, fixture.Window.FocusManager!.GetFocusedElement());
        Assert.True(IntersectsScrollViewport(middle, presenter));

        int gotFocusCount = 0;
        middle.GotFocus += (_, _) => gotFocusCount++;
        KeyModifiers primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        void SendSizeKey(Avalonia.Input.Key key)
        {
            KeyEventArgs args = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = primary, Source = middle };
            middle.RaiseEvent(args);
            Assert.True(args.Handled);
        }

        // Enlarge Small -> Medium -> Large and shrink Large -> Medium -> Small via keyboard shortcuts.
        foreach ((Avalonia.Input.Key key, MediaTileSize expected) in new[]
        {
            (Avalonia.Input.Key.Add, MediaTileSize.Medium),
            (Avalonia.Input.Key.Add, MediaTileSize.Large),
            (Avalonia.Input.Key.Subtract, MediaTileSize.Medium),
            (Avalonia.Input.Key.Subtract, MediaTileSize.Small)
        })
        {
            SendSizeKey(key);
            fixture.Settle();
            Assert.Equal(expected, fixture.View.TileSize);
            Assert.Same(panel, fixture.View.TilePanel);
            Assert.Same(middle, fixture.Hit("150"));
            Assert.Same(middle, fixture.Window.FocusManager!.GetFocusedElement());
            Assert.Equal(0, gotFocusCount);
            Assert.True(IntersectsScrollViewport(middle, presenter),
                $"Expected focused card 150 to intersect scroll viewport at {expected}, rect={Bounds(middle, presenter)}, viewport={presenter.Bounds.Size}.");
        }

        // If focus moves elsewhere before arrange runs, the old card must not be scrolled back into view.
        double offsetBefore = scroll.Offset.Y;
        SendSizeKey(Avalonia.Input.Key.Add);
        TextBox input = Find<TextBox>(fixture.View, BooruWorkbenchView.InputName);
        Assert.True(input.Focus(NavigationMethod.Directional));
        fixture.Settle();
        Assert.Equal(MediaTileSize.Medium, fixture.View.TileSize);
        Assert.Same(input, fixture.Window.FocusManager!.GetFocusedElement());
        Assert.False(IntersectsScrollViewport(middle, presenter));
        Assert.InRange(Math.Abs(scroll.Offset.Y - offsetBefore), 0, 1);
    });

    [Fact]
    public async Task CompletingAnOriginalAdmissionAfterANewQueryCannotUpdateTheSameId()
    {
        BooruUiHarness harness = new();
        harness.Serve(pages: 1);
        TaskCompletionSource<BooruLoadResult> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Queue.OnLoad = (_, _) => pending.Task;
        using BooruWorkbenchModel model = new(harness.Services);
        BooruSearchModel search = model.Search;
        await BooruTestSupport.SearchAsync(search, "cat");
        BooruSearchView first = search.View;
        BooruResultTarget target = BooruResultTarget.From(first, first.Rows[0]);
        Task admitted = search.LoadOriginalAsync("101", target);
        await BooruTestSupport.SearchAsync(search, "blue_eyes");
        pending.SetResult(new BooruLoadResult(BooruLoadStatus.Failed, "old-admission"));
        await admitted;

        Assert.Equal("cat", Assert.Single(harness.Queue.LoadQueries));
        Assert.Equal(BooruRowLoad.Idle, search.View.Rows[0].Load);
        Assert.Null(search.View.Rows[0].LoadCode);
        await search.LoadOriginalAsync("101", target);
        Assert.Single(harness.Queue.Loads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlySavedHitsOfferLocalFileAndEditingActionsInTheContextMenu(bool grid) => Run(() =>
    {
        using var fixture = new Fixture(grid: grid);
        fixture.Queue.States["102"] = BooruLocalState.Loaded;
        fixture.Search("cat");
        fixture.Until(() => fixture.Row("102").Load == BooruRowLoad.AlreadyLoaded, "the saved hit");
        string[] localActions = ["favorites.toggle", "media.rating.edit", "media.queue.add", "media.export-original",
            "media.copy-file", "media.copy-path", "media.copy-file-name", "media.show-in-folder", "media.open-external",
            "media.details"];

        foreach (string id in new[] { "101", "102" })
        {
            Border hit = fixture.Hit(id);
            ContextGestures.MenuKey(hit);
            ContextMenu menu = Assert.IsType<ContextMenu>(hit.ContextMenu);
            var actions = MediaMenuBuilder.MenuItems(menu).Select(item => item.Tag as string).ToHashSet();
            Assert.Contains(BooruWorkbenchView.MenuOpenPost, actions);
            Assert.Contains(BooruWorkbenchView.MenuCopyLink, actions);
            Assert.DoesNotContain("gallery.show-in-thread", actions);
            foreach (string action in localActions)
            {
                if (id == "102") Assert.Contains(action, actions);
                else Assert.DoesNotContain(action, actions);
            }
            menu.Close();
        }
    });

    [Fact]
    public void RetryAndCancelInTheGridUseTheSameRowStateAsListButtons() => Run(() =>
    {
        using Fixture fixture = new(grid: false);
        fixture.Queue.States["102"] = BooruLocalState.DownloadFailed;
        fixture.Search("cat");
        Border listRow = fixture.Hit("102");
        Assert.True(Find<Button>(listRow, BooruWorkbenchView.RetryLoadPrefix + "102").IsEnabled);
        Assert.True(Find<Button>(listRow, BooruWorkbenchView.CancelLoadPrefix + "102").IsEnabled);
        fixture.View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Large);
        fixture.Settle();

        ContextMenu both = OpenContext(fixture.Window, fixture.Hit("102"));
        Assert.True(Item(both, "booru.menu.cancel-original").IsEnabled);
        Click(Item(both, BooruWorkbenchView.MenuLoad));
        fixture.Until(() => fixture.Row("102").Load == BooruRowLoad.Queued, "the retried admission");
        Assert.Equal("102", Assert.Single(fixture.Queue.Retries));
        Assert.False(Item(both, BooruWorkbenchView.MenuLoad).Command!.CanExecute(null));

        ContextMenu queued = OpenContext(fixture.Window, fixture.Hit("102"));
        Click(Item(queued, BooruWorkbenchView.MenuLoad));
        fixture.Until(() => fixture.Row("102").LoadCode == BooruCodes.Cancelled, "the cancelled admission");
        Assert.Equal("102", Assert.Single(fixture.Queue.Cancellations));
        Assert.Empty(fixture.Queue.Loads);
    });

    [Fact]
    public void WatcherContextRetainsItsCheckLinksAndLastRemoveAction() => Run(() =>
    {
        using Fixture fixture = new();
        fixture.Harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: fixture.Harness.Clock) with { LatestPostId = "102" });
        BooruComponentDispatcher.Wait(fixture.View.ActivateAsync());
        Click(Find<Button>(fixture.View, BooruWorkbenchView.OpenWatchersName));
        fixture.Settle();
        ContextMenu menu = OpenContext(fixture.Window, Find<Border>(fixture.View, "BooruWatcher:w1"));
        Assert.Equal(BooruWorkbenchView.MenuRemove, menu.Items.OfType<MenuItem>().Last().Tag);
        Assert.True(Item(menu, BooruWorkbenchView.MenuCheck).IsEnabled);
        Click(Item(menu, BooruWorkbenchView.MenuOpenPost));
        Assert.Equal(Url("102"), Assert.Single(fixture.Harness.Links.Opened));
        Assert.Empty(fixture.Queue.Loads);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeaderMoreKeepsWatcherActionsOnTheWatcherTab(bool withResults) => Run(() =>
    {
        using Fixture fixture = new();
        fixture.Harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "watcher_query", clock: fixture.Harness.Clock,
            errorCode: BooruCodes.ContinuationBlocked) with { LatestPostId = "999" });
        BooruComponentDispatcher.Wait(fixture.View.ActivateAsync());
        fixture.View.ApplyWorkView(WorkView.Barebones, viewChanged: true);
        if (withResults) fixture.Search("cat");
        TabControl tabs = ByAutomationId<TabControl>(fixture.View, BooruWorkbenchView.TabsName);
        object? searchTab = tabs.SelectedItem;
        Button more = Find<Button>(fixture.View, "BooruMore");
        // A-BO: BooruMore carries only page-level actions; hit and watcher actions stay on their own cards.
        Assert.False(more.IsVisible);

        fixture.View.ShowWatchers();
        fixture.Settle();
        TabItem watchersTab = ByAutomationId<TabItem>(fixture.View, BooruWorkbenchView.WatchersTabName);
        Assert.Same(watchersTab, tabs.SelectedItem);
        Assert.False(more.IsVisible);
        Border watcherCard = Find<Border>(fixture.View, "BooruWatcher:w1");
        Button watcherTrigger = Find<Button>(watcherCard, "BooruWatcherActions:w1");
        Click(watcherTrigger);
        fixture.Settle();
        ContextMenu watcherMenu = Assert.IsType<ContextMenu>(watcherCard.ContextMenu);
        Assert.True(watcherMenu.IsOpen);
        PopupContentAssertions.Rendered(watcherMenu, "Booru watcher actions");
        Assert.Equal(Texts.T("plugins.actions") + " · watcher_query", AutomationProperties.GetName(watcherMenu));
        MenuItem oldCopy = Item(watcherMenu, BooruWorkbenchView.MenuCopyLink);
        MenuItem oldRestart = Item(watcherMenu, BooruWorkbenchView.MenuRestart);
        Assert.True(oldRestart.IsEnabled);

        tabs.SelectedItem = searchTab;
        fixture.Settle();
        Assert.False(watcherMenu.IsOpen);
        Assert.False(more.IsVisible);
        foreach (MenuItem stale in new[] { oldCopy, oldRestart })
        {
            Assert.False(stale.Command!.CanExecute(stale.CommandParameter));
            stale.Command.Execute(stale.CommandParameter);
        }
        Assert.Empty(fixture.Harness.Links.Copied);
        if (withResults)
        {
            ContextMenu searchMenu = OpenContext(fixture.Window, fixture.Hit("101"));
            Assert.DoesNotContain(searchMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, BooruWorkbenchView.MenuRestart));
            Click(Item(searchMenu, BooruWorkbenchView.MenuCopyLink));
            Assert.Equal(Url("101"), Assert.Single(fixture.Harness.Links.Copied));
        }

        tabs.SelectedItem = watchersTab;
        fixture.Settle();
        watcherCard = Find<Border>(fixture.View, "BooruWatcher:w1");
        watcherTrigger = Find<Button>(watcherCard, "BooruWatcherActions:w1");
        Click(watcherTrigger);
        fixture.Settle();
        ContextMenu returnedMenu = Assert.IsType<ContextMenu>(watcherCard.ContextMenu);
        Assert.True(returnedMenu.IsOpen);
        PopupContentAssertions.Rendered(returnedMenu, "Booru watcher actions");
        Assert.True(Item(returnedMenu, BooruWorkbenchView.MenuRestart).IsEnabled);
        Click(Item(returnedMenu, BooruWorkbenchView.MenuCopyLink));
        Assert.Equal(Url("999"), fixture.Harness.Links.Copied.Last());
    });

    [Fact]
    public void TheContextGestureResolvesOnMacAndMenuKeyWorksOnTheWorkbench() => Run(() =>
    {
        EffectiveShortcutBindings mac = EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS);
        Assert.True(mac.Matches(new KeyEventArgs { Key = Avalonia.Input.Key.F10, KeyModifiers = KeyModifiers.Shift }, "menu.context-open", "booru"));
        using Fixture fixture = new();
        fixture.Search("cat");
        Border hit = fixture.Hit("102");
        Assert.True(hit.Focus());
        fixture.Window.KeyPress(Avalonia.Input.Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        fixture.Settle();
        Assert.True(hit.ContextMenu?.IsOpen);
        Click(Item(hit.ContextMenu!, BooruWorkbenchView.MenuOpenPost));
        Assert.Equal(Url("102"), Assert.Single(fixture.Harness.Links.Opened));
    });

    [Fact]
    public void CatalogUsageAsTheOnlyHeaderActionTogglesDirectly() => Run(() =>
    {
        using Fixture fixture = new();
        fixture.Harness.Watchers.CatalogUsage = new BooruCatalogUsageView(80, 2, 100);
        BooruComponentDispatcher.Wait(fixture.View.Model.Watchers.RefreshAsync());
        fixture.View.ShowWatchers();
        fixture.View.ApplyWorkView(WorkView.Simple, viewChanged: true);
        BooruReviewTestPlatform.Resize(fixture.Window, 1920);
        fixture.Settle();
        Button more = SidePanelDesignTests.ById<Button>(fixture.View, "BooruMore");
        Border storage = SidePanelDesignTests.ById<Border>(fixture.View, BooruWorkbenchView.CatalogStorageName);
        Assert.False(storage.IsVisible);
        Assert.True(more.Focus(NavigationMethod.Tab));
        Assert.Equal("info", IconButtons.KeyOf(more));
        Assert.Equal(Texts.T("budgets.booruCatalog"), AutomationProperties.GetName(more));

        Click(more);
        fixture.Settle();
        Assert.True(storage.IsEffectivelyVisible);
        Assert.Equal(Texts.T("shortcuts.group.expanded"), AutomationProperties.GetItemStatus(more));
        Assert.False(more.ContextMenu?.IsOpen == true);
        Click(more);
        fixture.Settle();
        Assert.False(storage.IsVisible);
        Assert.Equal(Texts.T("shortcuts.group.collapsed"), AutomationProperties.GetItemStatus(more));
        Assert.True(more.IsFocused);

        fixture.View.ApplyWorkView(WorkView.Advanced, viewChanged: true);
        fixture.Settle();
        Assert.True(storage.IsEffectivelyVisible);
        Assert.False(more.IsVisible);
    });

    internal static ContextMenu OpenContext(Window window, Border hit)
    {
        Assert.True(hit.Focus());
        Key(window, PhysicalKey.F10, RawInputModifiers.Shift);
        BooruComponentDispatcher.DrainJobs();
        ContextMenu menu = Assert.IsType<ContextMenu>(hit.ContextMenu);
        Assert.True(menu.IsOpen);
        PopupContentAssertions.Rendered(menu, "Booru result context menu");
        return menu;
    }

    internal static MenuItem Item(ContextMenu menu, string id) =>
        Assert.Single(MediaMenuBuilder.MenuItems(menu), item => Equals(item.Tag, id));

    internal static void Click(Control control)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        if (control is MenuItem item)
        {
            ContextGestures.ClickMenuItem(item, root);
            return;
        }
        root.UpdateLayout();
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
        Point point = Bounds(control, root).Center;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        BooruComponentDispatcher.DrainJobs();
    }

    private static bool IsHit(Border card) => card.Name?.StartsWith("BooruResult:", StringComparison.Ordinal) == true;
    private static string Url(string id) => "https://danbooru.donmai.us/posts/" + id;

    private static T Find<T>(Visual owner, string name) where T : Control =>
        Assert.Single(owner.GetVisualDescendants().OfType<T>(), candidate => candidate.Name == name);

    private static Rect Bounds(Control control, Visual owner) =>
        new(control.TranslatePoint(default, owner) ?? throw new InvalidOperationException(control.Name), control.Bounds.Size);

    private static void Key(TopLevel window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
    }

    private static byte[] EncodePng(int width, int height)
    {
        using SKBitmap source = new(width, height);
        source.Erase(SKColors.SteelBlue);
        using SKImage image = SKImage.FromBitmap(source);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private sealed class BitmapDisposalProbe(Action? beforeDispose = null)
    {
        private int _disposals;
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Disposals => Volatile.Read(ref _disposals);
        internal Task Disposed => _disposed.Task;

        internal bool RecordDispose()
        {
            beforeDispose?.Invoke();
            bool first = Interlocked.Increment(ref _disposals) == 1;
            _disposed.TrySetResult();
            return first;
        }
    }

    private sealed class TrackedBitmap(Stream stream, BitmapDisposalProbe probe) : Bitmap(stream)
    {
        internal static TrackedBitmap FromPng(byte[] png, BitmapDisposalProbe probe)
        {
            using MemoryStream stream = new(png, writable: false);
            return new TrackedBitmap(stream, probe);
        }

        public override void Dispose()
        {
            if (probe.RecordDispose()) base.Dispose();
        }
    }

    private static void Run(Action test, TimeSpan? timeout = null) => BooruComponentDispatcher.Run(() =>
    {
        IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruComponentDispatcher.RunWithCleanup(test, platform.Dispose);
    }, timeout: timeout);

    private sealed class Fixture : IDisposable
    {
        private static readonly Size WindowSize = new(780, 620);
        private readonly BooruPage? _page;
        internal BooruUiHarness Harness { get; } = new();
        internal QueuePort Queue { get; } = new();
        internal List<string> LocallyOpened { get; } = [];
        internal Window Window { get; }
        internal BooruWorkbenchView View { get; }

        internal Fixture(bool separate = false, int perPage = 3, bool grid = true,
            IBooruQueuePort? queue = null, BooruWorkspaceContent? content = null)
        {
            BooruComponentDispatcher.Checkpoint("constructing Booru result controls");
            Harness.Serve(pages: 1, perPage: perPage);
            BooruWorkbenchServices services = new(Harness.Search, queue ?? Queue, Harness.Watchers, Harness.Previews,
                Harness.Clock, Harness.Links.Actions) { Content = content };
            Window = separate ? new BooruWorkbenchWindow(services) : new Window { Width = WindowSize.Width, Height = WindowSize.Height };
            try
            {
                if (!separate)
                {
                    _page = new BooruPage(services);
                    Window.Content = _page;
                }
                Window.RequestedThemeVariant = ThemeVariant.Dark;
                Window.Classes.Add(MotionPolicy.OffClass);
                Window.LayoutUpdated += CheckLayoutDeadline;
                BooruComponentDispatcher.Checkpoint("showing the Booru result window");
                Window.Show();
                View = _page?.View ?? Assert.Single(Window.GetVisualDescendants().OfType<BooruWorkbenchView>());
                BooruComponentDispatcher.Checkpoint("activating and sizing the Booru result window");
                Window.Activate();
                Window.PlatformImpl!.Resize(WindowSize, WindowResizeReason.User);
                if (grid) View.RestoreResultView(BooruResultView.Grid, MediaTileSize.Large);
                Settle("initial Booru result window");
            }
            catch (Exception setupError)
            {
                try { Dispose(); }
                catch (Exception cleanupError) { throw new AggregateException(setupError, cleanupError); }
                throw;
            }
        }

        internal void RestoreResults(BooruPostView[] posts, byte[]? initialPreviewBytes = null, int previewCount = 0)
        {
            // Exercise 100 card renders in one sample while leaving the provider page limit in force.
            BooruComponentDispatcher.Checkpoint("restoring Booru result cards");
            BooruSearchModel search = View.Model.Search;
            search.Restore(search.View with
            {
                Status = BooruSearchStatus.Results, ExecutedQuery = "cat",
                Rows = posts.Select((post, index) => index < previewCount && initialPreviewBytes is not null
                    ? new BooruResultRowView(post, Preview: BooruPreviewState.Ready, PreviewBytes: initialPreviewBytes)
                    : new BooruResultRowView(post)).ToImmutableArray()
            }, View.SearchTabs.ActiveId);
            Until(() => View.GetVisualDescendants().OfType<Border>().Count(IsHit) == posts.Length, "all result cards");
        }

        internal void Search(string query)
        {
            Find<TextBox>(View, BooruWorkbenchView.InputName).Text = query;
            Settle();
            Click(Find<Button>(View, BooruWorkbenchView.SubmitName));
            Until(() => View.Model.Search.View.ExecutedQuery == query
                && View.Model.Search.View.Rows.Length > 0
                && View.Model.Search.View.Rows.All(row => row.Preview == BooruPreviewState.Ready)
                && View.GetVisualDescendants().OfType<Image>().Count(image => image.Source is Bitmap) >= View.Model.Search.View.Rows.Length,
                "the arranged search results");
        }

        internal Border Hit(string id) => Assert.Single(View.GetVisualDescendants().OfType<Border>(),
            card => AutomationProperties.GetAutomationId(card) == "BooruResult:" + id);
        internal Point Picture(string id) => Bounds(Find<Border>(Hit(id), "BooruPreviewFrame:" + id), Window).Center;
        internal BooruResultRowView Row(string id) => View.Model.Search.View.Rows.Single(row => row.Post.PostId == id);

        internal void Until(Func<bool> predicate, string description)
        {
            BooruComponentDispatcher.Wait(BooruComponentDispatcher.WaitUntilAsync(() =>
            {
                Settle(description);
                return predicate();
            }, description), description);
            Settle(description);
        }

        internal void Settle(string operation = "Booru results")
        {
            BooruComponentDispatcher.Checkpoint($"draining input and render jobs for {operation}");
            BooruComponentDispatcher.DrainJobs(DispatcherPriority.Input);
            BooruComponentDispatcher.Checkpoint($"laying out {operation}");
            Window.UpdateLayout();
            BooruComponentDispatcher.Checkpoint($"ticking headless render loop for {operation}");
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            BooruComponentDispatcher.Checkpoint($"draining follow-up jobs for {operation}");
            BooruComponentDispatcher.DrainJobs(DispatcherPriority.Input);
            BooruComponentDispatcher.Checkpoint($"laying out follow-up changes for {operation}");
            Window.UpdateLayout();
            BooruComponentDispatcher.Checkpoint($"finished laying out {operation}");
        }

        // A render job can perform several layout passes before RunJobs checks its token again.
        private static void CheckLayoutDeadline(object? sender, EventArgs e) => BooruComponentDispatcher.CheckDeadline();

        public void Dispose()
        {
            Window.LayoutUpdated -= CheckLayoutDeadline;
            BooruComponentDispatcher.RecordPhase("disposing the Booru result page");
            try { _page?.Dispose(); }
            finally
            {
                BooruComponentDispatcher.RecordPhase("closing the Booru result window");
                try
                {
                    if (Window.PlatformImpl != null) Window.Close();
                }
                finally
                {
                    BooruComponentDispatcher.RecordPhase("flushing closed Booru result window from headless compositor");
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    BooruComponentDispatcher.DrainCleanupJobs(DispatcherPriority.Render);
                }
            }
        }
    }

    private sealed class QueuePort : IBooruQueuePort
    {
        internal ConcurrentDictionary<string, BooruLocalState> States { get; } = new();
        internal List<(string Id, BooruLoadOrigin Origin, string? Query)> Loads { get; } = [];
        internal List<string> Cancellations { get; } = [];
        internal List<string> Retries { get; } = [];
        internal Func<Task<BooruLoadResult>>? Load { get; set; }

        public event Action? LocalStatesChanged { add { } remove { } }

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken) =>
            LoadOriginalAsync(post, origin, null, cancellationToken);

        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, string? query, CancellationToken cancellationToken)
        {
            Loads.Add((post.PostId, origin, query));
            return Load?.Invoke() ?? Task.FromResult(new BooruLoadResult(BooruLoadStatus.Queued));
        }

        public Task<bool> CancelOriginalAsync(string postId, CancellationToken cancellationToken)
        {
            Cancellations.Add(postId);
            return Task.FromResult(true);
        }

        public Task<BooruLoadResult> RetryOriginalAsync(string postId, CancellationToken cancellationToken)
        {
            Retries.Add(postId);
            States.TryRemove(postId, out _);
            return Task.FromResult(new BooruLoadResult(BooruLoadStatus.Queued));
        }

        public Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(IReadOnlyList<string> postIds, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<string, BooruLocalState>>(
                States.Where(pair => postIds.Contains(pair.Key)).ToDictionary());

        public Task<IReadOnlyDictionary<string, BooruResultLocalState>> GetResultLocalStatesAsync(
            IReadOnlyList<BooruPostView> posts, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<string, BooruResultLocalState>>(
                posts.ToDictionary(post => post.PostId, post => new BooruResultLocalState(
                    States.GetValueOrDefault(post.PostId, BooruLocalState.NotLoaded))));
    }
}
