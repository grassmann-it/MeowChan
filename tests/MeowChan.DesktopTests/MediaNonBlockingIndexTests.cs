using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using Xunit.Abstractions;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaNonBlockingIndexTests(ITestOutputHelper output)
{
    // A warm on-disk index can be the first activation of the visual tree in
    // this process. Keep a separate, tighter limit on gaps between UI replies.
    private const double MaxUiGapMs = 500;
    private const double FirstLayoutBudgetMs = 1500;
    private const double FirstThumbnailBudgetMs = 3000;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [Fact]
    public void GalleryCatalogResolutionHasNoSynchronousReadOnTheUiThread() => BooruComponentDispatcher.Run(async () =>
    {
        MediaLibraryEntry entry = new(new ResourceId("fixture", "import", "1"), "Fixture", 1, DateTimeOffset.UnixEpoch,
            null, null, null, null, null, null, null, null, null, null, null, "original", "image.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, true, false) { ImportItemId = "fixture" };
        using CancellationTokenSource cancelled = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int reads = 0, uiReads = 0;
        Task<IReadOnlyList<GalleryEntry>> gallery = MediaLibraryGallery.ResolveInBackgroundAsync([entry],
            _ => throw new InvalidOperationException("Import-only gallery read the archive."),
            (_, _) => throw new InvalidOperationException("Missing import opened a manifest."),
            cancelled.Token, null, () =>
            {
                Interlocked.Increment(ref reads);
                if (Dispatcher.UIThread.CheckAccess())
                {
                    Interlocked.Increment(ref uiReads);
                    return null;
                }
                entered.SetResult();
                release.Wait(Deadline);
                return null;
            }, folderStart: 0, folderHashWindow: 0);

        try
        {
            Assert.Equal(0, Volatile.Read(ref uiReads));
            await entered.Task.WaitAsync(Deadline);
            Assert.Equal(1, Volatile.Read(ref reads));
            Assert.False(gallery.IsCompleted);
            cancelled.Cancel();
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gallery.WaitAsync(Deadline));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmIndexStaysInteractiveDuringHeldRefresh(bool enforceFrameBudget) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalogWriter = await ArchiveCatalog.OpenAsync(profile, lease);

        await CaptureFileAsync(catalogWriter, downloads, 1, "alpha-cat.bmp");
        await CaptureFileAsync(catalogWriter, downloads, 2, "beta-cat.bmp");
        string brokenPath = await CaptureFileAsync(catalogWriter, downloads, 3, "broken-cat.bmp");
        // Corrupt one thread manifest so the saved index has Complete=false (matching real profiles with warnings).
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(brokenPath)!, ".meowchan-manifest.json"), "{ invalid");

        using CancellationTokenSource lifetime = new(Deadline);
        ArchiveIndexSession warmWriter = CreateIndex(profile, downloads,
            token => ArchiveReader.OpenAsync(profile, token), lifetime.Token);
        MediaLibrarySnapshot seeded = await warmWriter.RefreshAsync().WaitAsync(Deadline);
        Assert.False(seeded.Complete);
        Assert.Equal(2, seeded.Entries.Count(entry => entry.Presence == MediaLibraryPresence.Present));
        await warmWriter.DrainAsync().WaitAsync(Deadline);

        TaskCompletionSource liveReaderEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseLiveReader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveIndexSession index = CreateIndex(profile, downloads, async token =>
        {
            liveReaderEntered.TrySetResult();
            await releaseLiveReader.Task.WaitAsync(token);
            return await ArchiveReader.OpenAsync(profile, token);
        }, lifetime.Token);

        // Start an in-flight background index refresh (as Archive/Tagging/Reconcile can trigger) before Media opens.
        Task<MediaLibrarySnapshot> runningRefresh = index.RefreshAsync(force: true);
        await liveReaderEntered.Task.WaitAsync(Deadline);
        Assert.False(runningRefresh.IsCompleted);

        List<MediaLibraryEntry> openedGallery = new();
        List<string> executedCommands = new();
        MediaPage page = new(token => ArchiveReader.OpenAsync(profile, token), profileDirectory: profile, deferSetup: true)
        {
            ArchiveIndex = index,
            IsAvailable = true,
            OpenGallery = (entries, start) =>
            {
                openedGallery.Add(entries[start]);
                return Task.CompletedTask;
            },
            ExecuteMediaMenuActionAsync = (id, entry, current) =>
            {
                if (current()) executedCommands.Add(id + ":" + entry.Name);
                return Task.CompletedTask;
            }
        };
        // Non-default sort used to skip cached preview and wait on the full rebuild.
        page.RestoreSort(MediaLibrarySort.Name, MediaLibrarySortDirection.Default);
        page.CompleteInitialSetup();

        Window window = new()
        {
            Width = 1280, Height = 820, Content = page, ShowInTaskbar = false,
            Classes = { MotionPolicy.OffClass }
        };

        using UiResponsivenessProbe probe = new(
            action => Dispatcher.UIThread.Post(action, DispatcherPriority.Input),
            TimeSpan.FromMilliseconds(5),
            TimeSpan.FromSeconds(2));
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(window);
            using var diagnostics = PerformanceDiagnostics.BeginRun("warm-media-index", "", "two-warm-entries", countEveryEvent: true);
            int uiThread = Environment.CurrentManagedThreadId;
            long probeStart = Stopwatch.GetTimestamp();
            probe.Start();
            void Mark(string phase) => PerformanceDiagnostics.Record(phase, "mark");
            window.LayoutUpdated += (_, _) => PerformanceDiagnostics.Record("test.layout", "layout");

            // Activate Media while the live refresh is held open: ReadAsync loads the warm cache without blocking.
            Mark("test.activate");
            await page.ActivateAsync().WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            Mark("test.presented");

            Assert.Equal(2, page.ShownEntries.Count);
            // The on-disk archive cache retains complete thread blocks. The corrupt block
            // still makes the live refresh partial, and its absence must not block warm tiles.
            Assert.Equal(seeded.Entries.Where(entry => entry.Presence == MediaLibraryPresence.Present).Select(entry => entry.Name).Order(),
                page.ShownEntries.Select(entry => entry.Name).Order());
            Assert.False(page.IsIndexBlockingActions);

            WorkspaceEmptyState indexState = Find<WorkspaceEmptyState>(page, "MediaIndexState");
            Assert.False(indexState.IsVisible);

            // Trigger a forced refresh on the shared ArchiveIndex-backed page and keep it held open.
            Button refreshButton = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MediaRefresh");
            Mark("test.refresh");
            refreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Mark("test.refresh.dispatched");
            ContextGestures.Settle(window);
            Mark("test.refresh.settled");

            Assert.False(page.BuildTask.IsCompleted);
            Assert.False(page.IsIndexBlockingActions);
            Assert.False(indexState.IsVisible);

            ProgressBar progressBar = Find<ProgressBar>(page, "MediaIndexProgressBar");
            TextBlock progressCaption = Find<TextBlock>(page, "MediaIndexProgress");
            Assert.True(progressBar.IsVisible);
            Assert.False(string.IsNullOrEmpty(progressCaption.Text));

            // Immediate interaction while index update is still running: select, open in gallery, favorite, tag.
            Mark("test.select");
            page.Grid.SelectedIndex = 0;
            Mark("test.select.changed");
            ContextGestures.Settle(window);
            Mark("test.select.settled");
            MediaLibraryTileRow firstRow = Assert.IsType<MediaLibraryTileRow>(page.Grid.SelectedItem);

            await page.OpenSelectedAsync().WaitAsync(Deadline);
            Assert.Single(openedGallery);
            Assert.Equal(firstRow.Entry, openedGallery[0]);

            await page.RunMediaCommandOnTileAsync("favorites.add", firstRow).WaitAsync(Deadline);
            Assert.Contains("favorites.add:" + firstRow.Entry.Name, executedCommands);

            await page.RunMediaCommandOnTileAsync("media.tags.edit", firstRow).WaitAsync(Deadline);
            Assert.Contains("media.tags.edit:" + firstRow.Entry.Name, executedCommands);

            await BooruTestSupport.WaitAsync(() => ReferenceEquals(page.PanelRow, firstRow)
                && page.Panel?.Frame.IsAttachedToVisualTree() == true && page.PanelTask.IsCompleted,
                "the selected stage while the shared refresh is held");
            Assert.False(page.BuildTask.IsCompleted);

            await BooruTestSupport.WaitAsync(() => page.Grid.GetVisualDescendants().OfType<MediaLibraryTileView>()
                .Any(tile => tile.IsEffectivelyVisible && tile.HasThumbnail && tile.Bounds.Width > 0 && tile.Bounds.Height > 0),
                "a visible warm-index thumbnail before releasing the live reader");
            PerformanceEvent[] events = diagnostics.Snapshot().Events;
            double SinceActivation(string phase) => Stopwatch.GetElapsedTime(probeStart,
                Assert.Single(events, item => item.Thread == uiThread && item.Phase == phase && item.Outcome == "end").Timestamp).TotalMilliseconds;
            double firstLayout = SinceActivation("media.grid.firstLayout");
            double firstImage = SinceActivation("media.panel.firstThumbnailAssigned");
            output.WriteLine($"First tile layout {firstLayout:F1} ms, first thumbnail {firstImage:F1} ms from activation.");

            // Capture under the same writer lease so the held refresh also keeps its reader generation.
            await Task.Run(() => CaptureFileAsync(catalogWriter, downloads, 4, "zeta-cat.bmp"));
            Mark("test.release");
            releaseLiveReader.TrySetResult();

            Assert.False((await runningRefresh.WaitAsync(Deadline)).Complete);
            await page.BuildTask.WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            await page.PanelTask.WaitAsync(Deadline);
            ContextGestures.Settle(window);
            await BooruTestSupport.WaitAsync(() => page.Grid.ContainerFromIndex(2) is { IsEffectivelyVisible: true, Bounds.Width: > 0 },
                "the added warm-index tile after refresh");

            Assert.Equal(3, page.ShownEntries.Count);
            Assert.Same(page.Grid.SelectedItem, page.PanelRow);
            Assert.False(progressBar.IsVisible);
            Assert.Null(progressCaption.Text);
            Assert.Equal(firstRow.Entry.Name, Assert.IsType<MediaLibraryTileRow>(page.Grid.SelectedItem).Entry.Name);

            UiResponsivenessSummary responsiveness = probe.Summarize();
            WriteResponsiveness(output, probeStart, uiThread, probe.Samples, responsiveness, diagnostics.Snapshot(), page.ToolbarWidthProbes);
            Assert.True(responsiveness.Samples >= 2, "The UI probe needs at least two replies to measure a gap.");
            Assert.True(responsiveness.HardStalls == 0,
                $"The Media UI watchdog recorded {responsiveness.HardStalls} stalls. The longest gap was {responsiveness.MaxGapMilliseconds:F1} ms.");
            // Both deadlines start at activation. The asynchronous decoder may
            // finish later, but its budget must never delay the first grid layout.
            Assert.InRange(firstLayout, 0, FirstLayoutBudgetMs);
            Assert.InRange(firstImage, 0, FirstThumbnailBudgetMs);
            if (enforceFrameBudget)
                Assert.True(responsiveness.MaxGapMilliseconds <= MaxUiGapMs,
                    $"UI thread max gap during Media activation, interaction and index update was {responsiveness.MaxGapMilliseconds:F1} ms (> {MaxUiGapMs} ms).");
        }
        finally
        {
            releaseLiveReader.TrySetResult();
            page.EndLifetime();
            window.Close();
            lifetime.Cancel();
            try { await index.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
        }
    });

    private static void WriteResponsiveness(ITestOutputHelper output, long startedAt, int uiThread,
        IReadOnlyList<UiPingSample> samples, UiResponsivenessSummary summary, PerformanceSnapshot diagnostics, int toolbarWidthProbes)
    {
        output.WriteLine($"Warm Media: UI max gap {summary.MaxGapMilliseconds:F1} ms, max ping lag "
            + $"{summary.MaxLagMilliseconds:F1} ms, {toolbarWidthProbes} toolbar width probes.");
        long previous = startedAt;
        var gaps = new List<(long Start, long End)>();
        foreach (UiPingSample sample in samples)
        {
            gaps.Add((previous, sample.ExecutedAt));
            previous = sample.ExecutedAt;
        }
        foreach (var gap in gaps.OrderByDescending(gap => gap.End - gap.Start).Take(3))
        {
            output.WriteLine($"Gap {Stopwatch.GetElapsedTime(gap.Start, gap.End).TotalMilliseconds:F1} ms at "
                + $"{Stopwatch.GetElapsedTime(startedAt, gap.Start).TotalMilliseconds:F1} ms:");
            foreach (PerformanceEvent item in diagnostics.Events.Where(item => item.Thread == uiThread
                && item.Timestamp >= gap.Start && item.Timestamp <= gap.End
                && (item.Outcome is "mark" or "layout" || item.Outcome == "end" && Stopwatch.GetElapsedTime(0, item.Value).TotalMilliseconds >= 2)))
            {
                output.WriteLine($"  {Stopwatch.GetElapsedTime(startedAt, item.Timestamp).TotalMilliseconds:F1} ms "
                    + $"{item.Phase} {Stopwatch.GetElapsedTime(0, item.Value).TotalMilliseconds:F1} ms");
            }
        }
        // These phases need not fall in the three longest gaps. First layout spans binding
        // through realization, so its elapsed time includes work reported by other scopes.
        foreach (PerformanceEvent phase in diagnostics.Events.Where(item => item.Thread == uiThread
            && item.Outcome == "end" && item.Phase is "media.page.dataCallback.cached" or "media.grid.firstLayout"
                or "media.panel.create" or "media.panel.configure" or "media.panel.mountDeferred" or "media.panel.attach"
                or "media.panel.prepareStage" or "media.panel.applySelection" or "media.header.selection.mount" or "media.page.dataCallback.publish"))
            output.WriteLine($"  {phase.Phase} ended at {Stopwatch.GetElapsedTime(startedAt, phase.Timestamp).TotalMilliseconds:F1} ms "
                + $"after {Stopwatch.GetElapsedTime(0, phase.Value).TotalMilliseconds:F1} ms");
        foreach (PerformanceEvent marker in diagnostics.Events.Where(item => item.Outcome == "mark"))
            output.WriteLine($"  {Stopwatch.GetElapsedTime(startedAt, marker.Timestamp).TotalMilliseconds:F1} ms {marker.Phase}");
    }

    [Fact]
    public void DeferredPanelMountsOnlyTheLatestSelectionAfterItsEmptyShell() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = new(_ => throw new FileNotFoundException(), deferSetup: true)
        {
            IsAvailable = true,
            PanelThumbnailWaitMsSource = () => 0,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null)
        };
        Window window = new() { Content = page, Width = 1280, Height = 820, ShowInTaskbar = false };
        try
        {
            page.CompleteInitialSetup();
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            page.ShowSnapshotForTests(new MediaLibrarySnapshot(
                [MediaTagCountsTests.Entry(1), MediaTagCountsTests.Entry(2)], [], [], complete: true));
            await page.PresentTask;
            await BooruTestSupport.WaitAsync(() => page.Panel is { IsEffectivelyVisible: true } visible
                && visible.IsAttachedToVisualTree(), "the initial Media shell");
            ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
            WorkspaceEmptyState empty = Find<WorkspaceEmptyState>(panel, "ReaderMediaSidebarEmptyState");
            Assert.True(empty.IsEffectivelyVisible);
            Assert.True(empty.Action?.IsEffectivelyEnabled);
            Assert.False(panel.Frame.IsAttachedToVisualTree());
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<Control>(), control => control.Name == "MediaSelectionRow");

            page.Grid.SelectedIndex = 0;
            page.Grid.SelectedIndex = 1;
            Assert.False(panel.Frame.IsAttachedToVisualTree());
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == 1 && panel.Frame.IsAttachedToVisualTree(),
                "the latest choice after mounting the stage");
            Assert.Same(page.Grid.SelectedItem, page.PanelRow);
            Assert.Same(panel, page.Panel);
            Assert.True(Find<Grid>(page, "MediaSelectionRow").IsEffectivelyVisible);
            await page.PanelTask.WaitAsync(Deadline);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    // The stage is prepared in turns of its own; the choice made before them must survive a tab switch and a reload in the middle.
    [Fact]
    public void ASelectionMadeBeforeTheStageIsPreparedSurvivesATabSwitchAndAppliesOnce() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = NewDeferredPage();
        Window window = new() { Content = page, Width = 1280, Height = 820, ShowInTaskbar = false };
        try
        {
            await ShowDeferredShellAsync(page, window);
            using var diagnostics = PerformanceDiagnostics.BeginRun("stage-tab-switch", "", "two-entries", countEveryEvent: true);
            page.Grid.SelectedIndex = 1;
            page.SuspendHiddenPanel();
            ContextGestures.Settle(window);
            page.ResumeVisiblePanel();
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == 1 && page.Panel!.Frame.IsAttachedToVisualTree(),
                "the choice made before the tab switch");
            Assert.Same(page.Grid.SelectedItem, page.PanelRow);
            await page.PanelTask.WaitAsync(Deadline);
            Assert.True(diagnostics.Snapshot().Events.Count(item => item.Phase == "media.panel.applySelection" && item.Outcome == "end") <= 1);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Fact]
    public void ASelectionAppliesOnceAfterItsStageStepsAndAReloadInTheMiddleLeavesNoEmptyTurn() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaPage page = NewDeferredPage();
        Window window = new() { Content = page, Width = 1280, Height = 820, ShowInTaskbar = false };
        try
        {
            await ShowDeferredShellAsync(page, window);
            using (var once = PerformanceDiagnostics.BeginRun("stage-once", "", "two-entries", countEveryEvent: true))
            {
                page.Grid.SelectedIndex = 0;
                await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == 0 && page.Panel!.Frame.IsAttachedToVisualTree(), "the first choice");
                await page.PanelTask.WaitAsync(Deadline);
                PerformanceEvent[] events = once.Snapshot().Events;
                Assert.True(events.Count(item => item.Phase == "media.panel.prepareStage" && item.Outcome == "end") >= 1);
                Assert.Equal(1, events.Count(item => item.Phase == "media.panel.applySelection" && item.Outcome == "end"));
            }
            using var reload = PerformanceDiagnostics.BeginRun("stage-reload", "", "three-entries", countEveryEvent: true);
            page.Grid.SelectedIndex = 1;
            page.ShowSnapshotForTests(new MediaLibrarySnapshot(
                [MediaTagCountsTests.Entry(1), MediaTagCountsTests.Entry(2), MediaTagCountsTests.Entry(3)], [], [], complete: true));
            await page.PresentTask;
            ContextGestures.Settle(window);
            await BooruTestSupport.WaitAsync(() => page.PanelRow != null && ReferenceEquals(page.PanelRow, page.Grid.SelectedItem),
                "the panel follows the selection after the reload");
            await page.PanelTask.WaitAsync(Deadline);
            Assert.True(reload.Snapshot().Events.Count(item => item.Phase == "media.panel.applySelection" && item.Outcome == "end") <= 1);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    private static MediaPage NewDeferredPage() => new(_ => throw new FileNotFoundException(), deferSetup: true)
    {
        IsAvailable = true,
        PanelThumbnailWaitMsSource = () => 0,
        TileThumbnailDecoder = (_, _) => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null)
    };

    private static async Task ShowDeferredShellAsync(MediaPage page, Window window)
    {
        page.CompleteInitialSetup();
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        page.ShowSnapshotForTests(new MediaLibrarySnapshot(
            [MediaTagCountsTests.Entry(1), MediaTagCountsTests.Entry(2)], [], [], complete: true));
        await page.PresentTask;
        await BooruTestSupport.WaitAsync(() => page.Panel is { IsEffectivelyVisible: true } visible && visible.IsAttachedToVisualTree(),
            "the initial Media shell");
    }

    [Fact]
    public void BooruHandoffLandsImmediatelyOnAlreadyIndexedPostDuringHeldIndexRefresh() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
        string profile = Path.Combine(root, "profile");
        string downloads = Path.Combine(root, "downloads");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(downloads);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalogWriter = await ArchiveCatalog.OpenAsync(profile, lease);
        await CaptureFileAsync(catalogWriter, downloads, 1, "archive-seed.bmp");

        using CancellationTokenSource lifetime = new(Deadline);
        ArchiveIndexSession seed = CreateIndex(profile, downloads,
            token => ArchiveReader.OpenAsync(profile, token), lifetime.Token);
        await seed.RefreshAsync().WaitAsync(Deadline);
        await seed.DrainAsync().WaitAsync(Deadline);

        TaskCompletionSource readerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseReader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ArchiveIndexSession index = CreateIndex(profile, downloads, async token =>
        {
            readerEntered.TrySetResult();
            await releaseReader.Task.WaitAsync(token);
            return await ArchiveReader.OpenAsync(profile, token);
        }, lifetime.Token);

        BooruPostKey target = new(BooruMediaIdentity.Source, "watcher-instance", "777");
        string booruDir = Path.Combine(downloads, "booru-777");
        string booruPath = Path.Combine(booruDir, "777.bmp");
        byte[] bmp = CreateBmp(77);
        await ArchiveCleanupFixtures.AssetsAsync(booruDir,
            new ArchiveCleanupFixtures.Asset(BooruMediaKey.Original(target).StorageId,
                BooruOriginalDownloadPlan.Variant, "777.bmp", "777.bmp", bmp));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(booruDir, profile, lifetime.Token);
        string localAssetId = Assert.Single(manifest.GetPage()).AssetId;

        DateTimeOffset seenAt = DateTimeOffset.UnixEpoch.AddHours(1);
        BooruPostClaim claim = new(target.SourceId, target.PostId, BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.General, InstanceId: target.InstanceId);
        BooruPostRecord record = new(
            target.SourceId,
            target.PostId,
            claim,
            seenAt,
            seenAt,
            LocalAssetId: localAssetId,
            LocalPath: booruPath,
            Findings: [],
            OriginalIntent: BooruOriginalIntent.Linked,
            InstanceId: target.InstanceId);
        BooruCatalogSnapshot catalog = new(1, [record], []);

        MediaPage page = new(token => ArchiveReader.OpenAsync(profile, token), profileDirectory: profile)
        {
            ArchiveIndex = index,
            IsAvailable = true,
            ReadBooruCatalog = () => catalog
        };
        Window window = new()
        {
            Width = 1080, Height = 720, Content = page, ShowInTaskbar = false,
            Classes = { MotionPolicy.OffClass }
        };
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await page.ActivateAsync().WaitAsync(Deadline);
            await page.PresentTask.WaitAsync(Deadline);
            Assert.Contains(page.ShownEntries, entry => MediaPage.IsSavedBooruEntry(entry, target));

            // Start a forced refresh on the shared index that blocks inside OpenReader.
            Button refreshButton = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MediaRefresh");
            refreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await readerEntered.Task.WaitAsync(Deadline);
            Assert.False(page.BuildTask.IsCompleted);
            Assert.False(page.IsIndexBlockingActions);

            // Booru-Watcher / Booru cross-link must land right away without awaiting the held archive build.
            bool landed = await page.ShowBooruPostAsync(target).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(landed);
            Assert.False(page.BuildTask.IsCompleted);
            MediaLibraryTileRow selected = Assert.IsType<MediaLibraryTileRow>(Assert.Single(page.Grid.Selection.SelectedItems));
            Assert.True(MediaPage.IsSavedBooruEntry(selected.Entry, target));
        }
        finally
        {
            releaseReader.TrySetResult();
            page.EndLifetime();
            window.Close();
            lifetime.Cancel();
            try { await index.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
        }
    });

    [Fact]
    public void SubtleIndexProgressStringsAreLocalizedAcrossAllTwelveLanguages()
    {
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            string[] codes = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.Equal(12, codes.Length);
            foreach (string code in codes)
            {
                Texts.SetLanguage(code);
                string shortText = Texts.T("archive.index.updatingShort");
                string percentText = Texts.T("archive.index.updatingPercent", "42");
                Assert.False(string.IsNullOrWhiteSpace(shortText));
                Assert.NotEqual("archive.index.updatingShort", shortText);
                Assert.Contains("42", percentText, StringComparison.Ordinal);
                Assert.NotEqual("archive.index.updatingPercent", percentText);
            }
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    private static ArchiveIndexSession CreateIndex(string profile, string mediaRoot,
        Func<CancellationToken, Task<ArchiveReader>> openReader, CancellationToken lifetime) =>
        new(profile, openReader, () => mediaRoot,
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
                MediaLibraryIndexCache.DefaultThreadLimit), lifetime);

    private static async Task<string> CaptureFileAsync(ArchiveCatalog catalog, string downloads, int number, string fileName)
    {
        ResourceId id = ArchiveCleanupFixtures.Id(number.ToString());
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, id);
        string path = Path.Combine(directory, fileName);
        byte[] bmp = CreateBmp((byte)number);
        string mediaId = "media-" + number;
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new ArchiveCleanupFixtures.Asset(mediaId, "original", fileName, fileName, bmp));
        CapturedPost post = new(id.Thread!, number, PostFieldPresence.Attachments, Attachments:
            [new(0, mediaId, Url: "https://offline.invalid/" + fileName, OriginalFileName: fileName,
                PlannedPath: path, ExpectedSize: bmp.Length)]);
        await catalog.CapturePreservingRevisionsAsync(new(id, "https://offline.invalid/" + id.Thread,
            "Thread " + number, ThreadSourceState.Archived, DateTimeOffset.UnixEpoch.AddMinutes(number), directory, [post]));
        return path;
    }

    private static byte[] CreateBmp(byte seed)
    {
        byte[] bmp = Convert.FromHexString(
            "424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
        bmp[54] = seed;
        return bmp;
    }

    private static T Find<T>(Control parent, string id) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(),
            control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
}
