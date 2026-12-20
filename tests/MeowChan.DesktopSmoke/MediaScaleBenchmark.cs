using MeowChan.Desktop.Commands;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Diagnostics;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using Microsoft.Data.Sqlite;
using Ursa.Controls;

namespace MeowChan.DesktopSmoke;

// Branch dispatch: MEOWCHAN_MEDIA_SCALE_BENCHMARK=1, tier MEOWCHAN_MEDIA_SCALE=S|M|L|R25, optional report directory
// MEOWCHAN_MEDIA_SCALE_REPORT. R25 measures paired five-minute Downloads windows. Set
// MEOWCHAN_ARCHIVE_INDEX_IDLE_ORDER=parked-first for the repeat, or MEOWCHAN_ARCHIVE_INDEX_IDLE_MINUTES=10 for longer windows.
// MEOWCHAN_MEDIA_SCALE_SHORT=1 omits those idle windows and retains the Media and archive timings.
// The benchmark reports performance targets and asserts functional invariants (PERFORMANCE-GROSSE-SAMMLUNG-2026-11-13, 4.2):
// the real MainWindow, host and pages on a synthetic large profile (MediaScaleFixture), managed input only, private
// Xvfb only. Every step records wall time, the synchronous UI-thread part where the step is one call, the UI probe's
// largest gap and P95 lag inside the step, RSS and the peak RSS of the step (VmHWM after clear_refs), Gen2 collections,
// allocations and the PerformanceDiagnostics phases that ended inside it. R25 reports its budget status separately.
// Only functional preconditions throw.
internal static class MediaScaleBenchmark
{
    private static int AvailableTags(MediaTagDialog dialog) => dialog.TagList.Rows.Count(row => !row.IsHeader);

    private static int AssignedTags(MediaTagDialog dialog) =>
        dialog.TagList.Rows.Count(row => !row.IsHeader && row.State == TagToggleState.All);

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(25);
    private static readonly TimeSpan Short = TimeSpan.FromMinutes(5);
    internal const int FirstViewBudgetMs = 300;
    private const int RestoreBudgetMs = 100;
    private const int UiGapBudgetMs = 50;
    private const int IdleCpuBudgetPercent = 10;
    private const double WarmRssBudgetGiB = 1.8;
    private const double MiBPerGiB = 1024;
    private static MediaScaleTier _tier = MediaScaleTier.S;
    private static MediaScaleFixtureSummary? _fixture;
    private static long _seedFinishedAt;
    private static double _seedMilliseconds;

    internal static void Configure(Config config)
    {
        config.WorkspaceMode = "Simple";
        config.DownloadsPaused = true;
        config.SaveUrlsOnExit = false;
    }

    internal static async Task SeedAsync(string profile)
    {
        _tier = MediaScaleTier.FromEnvironment();
        Stopwatch watch = Stopwatch.StartNew();
        _fixture = await MediaScaleFixture.WriteAsync(profile, _tier, line => Console.WriteLine("SMOKE " + line));
        _seedMilliseconds = watch.Elapsed.TotalMilliseconds;
        _seedFinishedAt = Stopwatch.GetTimestamp();
    }

    internal static async Task RunAsync(MainWindow window)
    {
        using Recorder recorder = new();
        recorder.Note("peakRssBeforeBenchmarkMiB", Proc("VmHWM") / 1024.0);
        DesktopSessionHost session = window.SessionHost;

        // 1. Start to usable window. The window was shown by the harness; the session starts now.
        await recorder.StepAsync("1 start", "window visible after seed", async () =>
        {
            await Task.CompletedTask;
            return (null, new { msSinceSeedEnd = Stopwatch.GetElapsedTime(_seedFinishedAt).TotalMilliseconds,
                processUptimeMs = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds });
        });
        await recorder.StepAsync("1 start", "session ready + usable", async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            await session.StartAsync();
            if (session.State != DesktopSessionState.Ready)
                throw new InvalidOperationException("Session did not reach Ready: " + session.State + " " + session.StartupError);
            double ready = watch.Elapsed.TotalMilliseconds;
            await UntilAsync(() => window.FindControl<Button>("AddUrlButton")!.IsEnabled, Short, "usable window");
            double usable = watch.Elapsed.TotalMilliseconds;
            await UntilAsync(() => session.GetPublishedPrivateTagSnapshot() is { } tags
                && (tags.State == PrivateTagLoadState.Ready || tags.Error != "Private tags are loading."), Long, "private tags");
            if (session.GetPublishedPrivateTagSnapshot() is not { State: PrivateTagLoadState.Ready } loaded)
                throw new InvalidOperationException("The generated private tag file was refused: " + session.GetPublishedPrivateTagSnapshot().Error);
            return (null, new { sessionReadyMs = ready, usableMs = usable, privateTagsReadyMs = watch.Elapsed.TotalMilliseconds,
                tags = loaded.Snapshot!.Tags.Count, msSinceSeedEnd = Stopwatch.GetElapsedTime(_seedFinishedAt).TotalMilliseconds });
        });

        Button mediaNavigation = window.FindControl<Button>("MediaNavigationButton")!;
        await UntilAsync(() => mediaNavigation.IsVisible && mediaNavigation.IsEffectivelyEnabled, Short, "media navigation");
        if (_tier == MediaScaleTier.R25)
        {
            await RunMediaReopenAsync(window, mediaNavigation, recorder);
            bool shortRun = Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_SCALE_SHORT") == "1";
            recorder.Note("downloadsIdleMeasured", !shortRun);
            if (!shortRun) await RunArchiveIndexIdleAsync(window, recorder);
            await RunArchiveIndexAsync(window, recorder);
            recorder.Write(_tier, _fixture, _seedMilliseconds);
            return;
        }

        // 2. Media page, cold: no index cache yet, so the first build reads every thread.
        string cachePath = Path.Combine(session.ProfileDirectory, "cache", ArchiveIndexCache.FileName);
        MediaPage page = null!;
        await recorder.StepAsync("2 media cold", "navigate + build + save", async () =>
        {
            double sync = Sync(() => mediaNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            page = window.MediaPageForTests ?? throw new InvalidOperationException("No media page.");
            return (sync, await BuildDetailsAsync(page, cachePath, null));
        });

        // 3. Media page, warm: a new page (as after a restart) loads the cache in the background. Twice.
        Func<MediaLibraryUserData> userData = typeof(MainWindow).GetMethod("ReadMediaLibraryUserData", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateDelegate<Func<MediaLibraryUserData>>(window);
        for (int round = 1; round <= 2; round++)
        {
            using CancellationTokenSource warmLifetime = new();
            MediaPage warm = new(session.OpenArchiveReaderAsync, profileDirectory: session.ProfileDirectory)
            {
                ArchiveIndex = BenchmarkIndex(session.ProfileDirectory, session.OpenArchiveReaderAsync, warmLifetime.Token,
                    () => session.Config.CanonicalDownloadPath),
                ReadUserData = userData, ReadBooruCatalog = session.ReadBooruCatalog
            };
            Window host = new() { Width = 1280, Height = 900, Content = warm, Title = "Media scale warm page", ShowInTaskbar = false };
            try
            {
                host.Show(window);
                warm.IsAvailable = true;
                await SettleAsync();
                await recorder.StepAsync("3 media warm", "new page #" + round + ": cache load + rebuild + save", async () =>
                {
                    Task activation = Task.CompletedTask;
                    double sync = Sync(() => activation = warm.ActivateAsync());
                    int fromCache = warm.Snapshot?.Entries.Count ?? -1;
                    object details = await BuildDetailsAsync(warm, cachePath, activation);
                    return (sync, new { cachedEntriesShownSynchronously = fromCache, build = details });
                });
            }
            finally { warm.EndLifetime(); host.Close(); warmLifetime.Cancel(); }
        }
        window.Activate();
        await SettleAsync();

        MediaLibraryTileRow[] Rows() => (MediaLibraryTileRow[])page.Grid.ItemsSource!;
        object Shown() => new { tiles = page.Tiles.Count, entries = page.ShownEntries.Count };

        // 4. Filter changes: each one runs Present() synchronously.
        FilterToggleButton filterToggle = Find<FilterToggleButton>(page, "MediaFilters");
        filterToggle.IsChecked = true;
        CheckBox missing = Find<CheckBox>(page, "MediaShowMissing");
        ComboBox kind = Find<ComboBox>(page, "MediaKindFilter");
        filterToggle.IsChecked = false;
        string[] addable = page.AddableTagNames;
        await recorder.UiStepAsync("4 filter", "show missing on", () => missing.IsChecked = true, Shown);
        await recorder.UiStepAsync("4 filter", "show missing off", () => missing.IsChecked = false, Shown);
        await recorder.UiStepAsync("4 filter", "type = images", () => kind.SelectedIndex = 1, Shown);
        await recorder.UiStepAsync("4 filter", "type = any", () => kind.SelectedIndex = 0, Shown);
        await recorder.UiStepAsync("4 filter", "tag include (first of " + addable.Length + ")", () => page.AddTagFilterByName(addable[0], include: true), Shown);
        await recorder.UiStepAsync("4 filter", "reset", () => page.ResetFilters(), Shown);

        // Read the complete current index with the overview open on each opt-in fixture tier.
        await recorder.StepAsync("4 filter", "formats and sizes for all matches", async () =>
        {
            double sync = Sync(page.ShowSizeOverview);
            try
            {
                await UntilAsync(() => page.SizeOverviewWindow?.Overview != null, Short, "media size overview");
                MediaLibrarySizeOverview overview = page.SizeOverviewWindow!.Overview!;
                return (sync, new
                {
                    tiles = page.Tiles.Count, overview.Totals.Occurrences, overview.Totals.KnownContents,
                    overview.Totals.LogicalBytes, formats = overview.Formats.Count,
                    ranked = Find<ListBox>(page.SizeOverviewWindow!, "MediaSizeLargest").ItemCount
                });
            }
            finally { page.SizeOverviewWindow?.Close(); }
        });

        // 5. Search typing, one keystroke at a time, then clearing the field.
        TextBox name = Find<TextBox>(page, "MediaNameFilter");
        string query = MediaScaleFixture.NamePrefix + "00";
        for (int length = 1; length <= query.Length; length++)
        {
            string text = query[..length];
            await recorder.UiStepAsync("5 typing", "'" + text + "'", () => name.Text = text, Shown);
        }
        await recorder.UiStepAsync("5 typing", "clear", () => name.Text = string.Empty, Shown);

        // 6. Sort changes.
        ComboBox sort = Find<ComboBox>(page, "MediaSort");
        Button shuffle = Find<Button>(page, "MediaShuffle");
        await recorder.UiStepAsync("6 sort", "newest", () => sort.SelectedIndex = 1, Shown);
        await recorder.UiStepAsync("6 sort", "random", () => sort.SelectedIndex = 2, Shown);
        await recorder.UiStepAsync("6 sort", "shuffle", () => shuffle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), Shown);
        await recorder.UiStepAsync("6 sort", "by thread", () => sort.SelectedIndex = 0, Shown);

        // 7. The shared media menu on an archived and on a Danbooru tile (keyboard-style request on the grid).
        Registry registry = (Registry)typeof(DesktopSessionHost).GetField("_registry", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!;
        int booruIndex = Array.FindIndex(Rows(), row => row.Entry.BooruPostId != null);
        foreach ((string label, int index) in new[] { ("archived tile", 0), ("Danbooru tile", booruIndex) })
        {
            if (index < 0) { recorder.Note("menu." + label, "no such tile"); continue; }
            await SelectAsync(page, index);
            BooruCatalogStoreCounters before = registry.BooruCatalog?.Counters ?? default;
            int reads = session.BooruCatalogReads;
            await recorder.StepAsync("7 menu", label, async () =>
            {
                Stopwatch watch = Stopwatch.StartNew();
                double sync = Sync(() => page.Grid.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent }));
                await UntilAsync(() => page.MediaMenu?.IsOpen == true, Short, "media menu");
                double open = watch.Elapsed.TotalMilliseconds;
                BooruCatalogStoreCounters after = registry.BooruCatalog?.Counters ?? default;
                return (sync, new { openMs = open, items = page.MediaMenu!.ItemCount, sessionBooruReads = session.BooruCatalogReads - reads,
                    storeFullReads = after.FullReads - before.FullReads, storeCachedReads = after.CachedReads - before.CachedReads });
            });
            page.MediaMenu?.Close();
            await UntilAsync(() => page.MediaMenu?.IsOpen != true, Short, "menu closed");
            await SettleAsync();
        }

        // 8. Tag dialog from the menu: open (one button per available tag), add one existing tag, close (page refresh).
        int bound = Array.FindIndex(Rows(), row => row.Entry.BooruPostId == null && row.State?.CanEditMediaTags == true);
        if (bound < 0) throw new InvalidOperationException("No taggable bound tile in the fixture.");
        await SelectAsync(page, bound);
        page.Grid.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await UntilAsync(() => page.MediaMenu?.IsOpen == true, Short, "menu for tags");
        MenuItem edit = page.MediaMenu!.Items.OfType<MenuItem>().Single(item => item.Header as string == CommandCatalog.Label("media.rating.edit"));
        await UntilAsync(() => edit.IsEffectivelyVisible && TopLevel.GetTopLevel(edit) != null, Short, "tag menu item");
        string tagFile = Path.Combine(session.ProfileDirectory, "private-tags.json");
        MediaTagDialog dialog = null!;
        await recorder.StepAsync("8 tags", "open dialog from menu", async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(() => PointerClick(edit));
            // TP3: the menu entry opens the quick tag popover; the measured dialog is its "Advanced…".
            await UntilAsync(() => window.MediaPageTagPopover is { IsOpen: true, Surface: not null }, Long, "tag popover");
            window.MediaPageTagPopover!.Surface!.AdvancedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => window.MediaPageTagWindow?.IsVisible == true, Long, "tag dialog");
            dialog = window.MediaPageTagWindow!;
            double visible = watch.Elapsed.TotalMilliseconds;
            await SettleAsync();
            return (sync, new { visibleMs = visible, settledMs = watch.Elapsed.TotalMilliseconds,
                listedTags = AvailableTags(dialog), assigned = AssignedTags(dialog), realizedRows = dialog.TagList.GetRealizedContainers().Count() });
        });
        await recorder.StepAsync("8 tags", "add one existing tag", async () =>
        {
            // The dialog lists every tag once as a toggle row; offering one means pressing Space on an unticked row.
            int assigned = AssignedTags(dialog);
            long revision = dialog.Session.Snapshot?.Revision ?? -1;
            TagToggleRow offered = dialog.TagList.Rows.First(row => !row.IsHeader && row.State == TagToggleState.None);
            string label = offered.Tag?.Name.Display ?? "?";
            dialog.TagList.Focus(offered);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Control target = dialog.TagList.ContainerFromItem(offered) ?? dialog.TagList;
            bool wasBusy = dialog.Session.Busy;
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(() => target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space }));
            // A refused write ends with a message instead of a new revision; both end the step.
            await UntilAsync(() => !dialog.Session.Busy && (dialog.Session.Snapshot?.Revision > revision || dialog.Session.MessageKey != null),
                Short, "tag saved (busy=" + wasBusy + ", button '" + label + "')");
            double saved = watch.Elapsed.TotalMilliseconds;
            bool written = dialog.Session.Snapshot?.Revision > revision;
            if (written) await UntilAsync(() => AssignedTags(dialog) > assigned, Long, "dialog refreshed");
            double refreshed = watch.Elapsed.TotalMilliseconds;
            await SettleAsync();
            return (sync, new { written, message = dialog.Session.MessageKey, tag = label, savedMs = saved, dialogRefreshedMs = refreshed,
                settledMs = watch.Elapsed.TotalMilliseconds, tagFileBytes = new FileInfo(tagFile).Length });
        });
        await recorder.StepAsync("8 tags", "close dialog + page refresh", async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(() => dialog.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }));
            await UntilAsync(() => window.MediaPageTagWindow == null, Long, "tag dialog closed");
            double closed = watch.Elapsed.TotalMilliseconds;
            await SettleAsync();
            return (sync, new { closedMs = closed, settledMs = watch.Elapsed.TotalMilliseconds });
        });

        // 9. Archive page: first page of the list, its media counts, then three page changes.
        Button archiveNavigation = window.FindControl<Button>("ArchiveNavigationButton")!;
        ArchivePage archive = window.ArchivePage;
        ListBox threads = archive.FindControl<ListBox>("ArchiveThreads")!;
        Pagination pagination = archive.FindControl<Pagination>("ArchiveResultsPagination")!;
        await recorder.StepAsync("9 archive", "open (list + media counts)", async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(() => archiveNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await UntilAsync(() => threads.ItemCount > 0 && !archive.IsBusy && !archive.IsSearchLoading, Long, "archive list");
            double listed = watch.Elapsed.TotalMilliseconds;
            await archive.ArchiveMediaCountTask.WaitAsync(Long);
            return (sync, new { listMs = listed, countsMs = watch.Elapsed.TotalMilliseconds, rows = threads.ItemCount });
        });
        for (int target = 2; target <= 4; target++)
        {
            int next = target;
            await recorder.StepAsync("9 archive", "page " + next, async () =>
            {
                object? before = threads.ItemsSource;
                Stopwatch watch = Stopwatch.StartNew();
                double sync = Sync(() => pagination.CurrentPage = next);
                await UntilAsync(() => !ReferenceEquals(threads.ItemsSource, before) && !archive.IsBusy && !archive.IsSearchLoading
                    && pagination.CurrentPage == next, Long, "archive page");
                double listed = watch.Elapsed.TotalMilliseconds;
                await archive.ArchiveMediaCountTask.WaitAsync(Long);
                return (sync, new { listMs = listed, countsMs = watch.Elapsed.TotalMilliseconds });
            });
        }

        // 3c. Back to the media page in the same process: validate the retained index.
        await recorder.StepAsync("3 media warm", "revisit in process: retained rows + validation", async () =>
        {
            object? before = page.Grid.ItemsSource;
            double sync = Sync(() => mediaNavigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            bool retainedImmediately = ReferenceEquals(before, page.Grid.ItemsSource);
            await page.BuildTask.WaitAsync(Long);
            await page.PresentTask.WaitAsync(Long);
            return (sync, new { retainedImmediately, tiles = page.Tiles.Count });
        });

        // 10. Gallery from the media page: first image, ten times next, five times previous; then "newest" first image.
        ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
        foreach ((string order, int sortIndex, int nextSteps, int previousSteps) in new[] { ("by thread", 0, 10, 5), ("newest", 1, 0, 0) })
        {
            if (sort.SelectedIndex != sortIndex) { sort.SelectedIndex = sortIndex; await SettleAsync(); }
            await SelectAsync(page, 0);
            GalleryViewer viewer = null!;
            Image image = null!;
            await recorder.StepAsync("10 gallery", order + ": open, first image", async () =>
            {
                Stopwatch watch = Stopwatch.StartNew();
                double sync = Sync(() => page.Grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter }));
                await UntilAsync(() => galleryHost.IsVisible && galleryHost.Content is GalleryViewer, Long, "gallery");
                viewer = (GalleryViewer)galleryHost.Content!;
                await UntilAsync(() => viewer.GetGalleryVisualDescendants().OfType<Image>().Any(control => control.Name == "GalleryImage"
                    && control.Source is Bitmap), Long, "first gallery image");
                image = viewer.GetGalleryVisualDescendants().OfType<Image>().Single(control => control.Name == "GalleryImage");
                return (sync, new { firstImageMs = watch.Elapsed.TotalMilliseconds });
            });
            foreach ((string button, int count) in new[] { ("GalleryNext", nextSteps), ("GalleryPrevious", previousSteps) })
                for (int step = 1; step <= count; step++)
                {
                    await recorder.StepAsync("10 gallery", order + ": " + button[7..].ToLowerInvariant() + " #" + step, async () =>
                    {
                        GalleryAssetKey? key = viewer.CaptureState().Key;
                        object? shown = image.Source;
                        Button move = viewer.GetGalleryVisualDescendants().OfType<Button>().Single(control => control.Name == button);
                        Stopwatch watch = Stopwatch.StartNew();
                        double sync = Sync(() => move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                        await UntilAsync(() => viewer.CaptureState().Key != key && image.Source is Bitmap current && !ReferenceEquals(current, shown),
                            Short, "gallery " + button);
                        return (sync, new { imageMs = watch.Elapsed.TotalMilliseconds });
                    });
                }
            for (int press = 0; press < 3 && galleryHost.IsVisible; press++)
            {
                viewer.Focus();
                viewer.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                await SettleAsync();
            }
            await UntilAsync(() => !galleryHost.IsVisible, Short, "gallery closed");
            await window.GalleryCleanupTask;
            await SettleAsync();
        }
        if (sort.SelectedIndex != 0) sort.SelectedIndex = 0;

        recorder.Note("peakRssWholeRunMiB", recorder.PeakMiB);
        recorder.Write(_tier, _fixture, _seedMilliseconds);
    }

    private static async Task RunMediaReopenAsync(MainWindow window, Button navigation, Recorder recorder)
    {
        long beforeBytes = await Task.Run(() => GC.GetTotalMemory(forceFullCollection: true));
        MediaPage page = null!;
        await recorder.StepAsync("2 media cold", "navigate to first tile and thumbnail", async () =>
        {
            recorder.BeginUiSpan();
            var geometry = new { width = window.ClientSize.Width, height = window.ClientSize.Height, scaling = window.RenderScaling };
            long startedAt = Stopwatch.GetTimestamp();
            PerformanceDiagnostics.Record("benchmark.media.cold", "click");
            double sync = Sync(() => navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            PerformanceDiagnostics.Record("benchmark.media.cold", "click-returned");
            page = window.MediaPageForTests ?? throw new InvalidOperationException("No media page.");
            int firstBatchEntries = 0;
            long firstTileAt = await ObserveVisibleLayoutAsync(page.Grid, () =>
            {
                if (!RealizedPresentTiles(page).Any()) return false;
                firstBatchEntries = page.Snapshot?.Entries.Count ?? 0;
                return true;
            }, "benchmark.media.cold", "tile-visible", Long);
            double firstTileMs = Stopwatch.GetElapsedTime(startedAt, firstTileAt).TotalMilliseconds;
            await UntilAsync(() => RealizedPresentTiles(page).Any(tile => tile.HasThumbnail), Long, "first decoded media tile");
            double firstThumbnailMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            PerformanceDiagnostics.Record("benchmark.media.cold", "thumbnail-visible");
            bool tileTargetMet = recorder.Budget("mediaColdTile", firstTileMs < FirstViewBudgetMs);
            bool thumbnailTargetMet = recorder.Budget("mediaColdThumbnail", firstThumbnailMs < FirstViewBudgetMs);
            return (sync, new { firstTileMs, firstThumbnailMs, firstBatchEntries, geometry,
                targetMs = FirstViewBudgetMs, tileTargetMet, thumbnailTargetMet });
        });
        await recorder.StepAsync("2 media cold", "finish index and publish", async () =>
        {
            await page.BuildTask.WaitAsync(Long);
            await page.PresentTask.WaitAsync(Long);
            if (page.Snapshot is not { Complete: true } index || index.Threads.Count != 800 || index.Entries.Count != 50_000
                || page.Tiles.Count != 47_868)
                throw new InvalidOperationException("The generated 800-thread, 50,000-media, 47,868-tile index was not published completely.");
            PerformanceDiagnostics.Record("benchmark.media.cold", "full-presentation", value: page.Tiles.Count);
            await SettleAsync();
            double coldUiMaxGapMs = recorder.EndUiSpan();
            return (null, new { threads = index.Threads.Count, entries = index.Entries.Count, tiles = page.Tiles.Count,
                coldUiMaxGapMs, coldUiGapBudgetMs = UiGapBudgetMs,
                coldUiGapTargetMet = recorder.Budget("mediaColdUiGap", coldUiMaxGapMs <= UiGapBudgetMs) });
        });

        await page.AudioScanTask.WaitAsync(Long);
        var snapshot = page.Snapshot!;
        object? rows = page.Grid.ItemsSource;
        int publishes = page.PresentCount;
        string cachePath = Path.Combine(window.SessionHost.ProfileDirectory, "cache", ArchiveIndexCache.FileName);
        DateTime cachedBefore = File.GetLastWriteTimeUtc(cachePath);
        page.Grid.SelectedIndex = 0;
        MediaLibraryTileView[] visibleTiles = RealizedTiles(page).ToArray();
        WindowState shownState = window.WindowState;
        window.WindowState = WindowState.Minimized;
        await UntilAsync(() => window.ShellHidden && visibleTiles.All(tile => !tile.HasThumbnail), Short, "released media leases");
        long hiddenBytes = await Task.Run(() => GC.GetTotalMemory(forceFullCollection: true));
        recorder.Note("coldManagedBytes", beforeBytes);
        recorder.Note("minimizedManagedBytes", hiddenBytes);
        recorder.Note("retainedManagedBytesDelta", hiddenBytes - beforeBytes);
        // Same coefficients as the previous inactive-Media eviction heuristic. This estimates the index and rows only.
        recorder.Note("estimatedMediaIndexAndRowsBytes", snapshot.Entries.Count * 768L + snapshot.Threads.Count * 384L + page.Tiles.Count * 256L);

        await recorder.StepAsync("3 media restore", "taskbar restore to accepted selection", async () =>
        {
            double inputDispatchMs = 0, usableMs = 0;
            window.PropertyChanged += RecordRestoreProperty;
            window.LayoutUpdated += RecordRestoreLayout;
            Stopwatch watch = Stopwatch.StartNew();
            PerformanceDiagnostics.Record("benchmark.media.restore", "restore-request");
            double sync;
            try
            {
                sync = Sync(() => window.WindowState = shownState);
                PerformanceDiagnostics.Record("benchmark.media.restore", "input-queued");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    inputDispatchMs = watch.Elapsed.TotalMilliseconds;
                    PerformanceDiagnostics.Record("benchmark.media.restore", "input-dispatched");
                    if (window.ShellHidden || !page.Grid.IsEffectivelyVisible || !page.Grid.IsEffectivelyEnabled
                        || !ReferenceEquals(snapshot, page.Snapshot) || !ReferenceEquals(rows, page.Grid.ItemsSource)
                        || page.Grid.SelectedIndex != 0)
                        throw new InvalidOperationException("Restore lost the visible media index, rows or selection.");
                    if (page.Grid.ContainerFromIndex(0) is not ListBoxItem selected || !IsVisibleInWindow(selected, window)
                        || !selected.Focus(NavigationMethod.Tab))
                        throw new InvalidOperationException("The selected media row could not receive keyboard focus.");
                    Key forward = page.Grid.FlowDirection == FlowDirection.RightToLeft ? Key.Left : Key.Right;
                    selected.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = forward });
                    if (page.Grid.SelectedIndex != 1) throw new InvalidOperationException("The media grid did not accept selection.");
                    usableMs = watch.Elapsed.TotalMilliseconds;
                    PerformanceDiagnostics.Record("benchmark.media.restore", "selection-accepted");
                }, DispatcherPriority.Input);
            }
            finally
            {
                window.PropertyChanged -= RecordRestoreProperty;
                window.LayoutUpdated -= RecordRestoreLayout;
            }
            return (sync, new { inputDispatchMs, usableMs, targetMs = RestoreBudgetMs,
                targetMet = recorder.Budget("mediaRestoreSelection", usableMs < RestoreBudgetMs) });

            static void RecordRestoreProperty(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property == Window.WindowStateProperty && change.NewValue is WindowState state)
                    PerformanceDiagnostics.Record("benchmark.media.restore", "window-state", value: (int)state);
                else if (change.Property == TopLevel.ClientSizeProperty)
                    PerformanceDiagnostics.Record("benchmark.media.restore", "client-size");
            }

            static void RecordRestoreLayout(object? sender, EventArgs e) =>
                PerformanceDiagnostics.Record("benchmark.media.restore", "window-layout-updated");
        });
        await recorder.StepAsync("3 media restore", "verify unchanged index after background validation", async () =>
        {
            await page.BuildTask.WaitAsync(Long);
            await page.PresentTask.WaitAsync(Long);
            if (!ReferenceEquals(snapshot, page.Snapshot) || !ReferenceEquals(rows, page.Grid.ItemsSource)
                || page.PresentCount != publishes || File.GetLastWriteTimeUtc(cachePath) != cachedBefore)
                throw new InvalidOperationException("An unchanged restore replaced the media presentation or rewrote the cache.");
            return (null, new { retainedRows = page.Tiles.Count, selectedIndex = page.Grid.SelectedIndex });
        });

        Button downloads = window.FindControl<Button>("DownloadsNavigationButton")!;
        int selectedBeforeRevisit = page.Grid.SelectedIndex;
        ScrollViewer scroller = page.Grid.GetVisualDescendants().OfType<ScrollViewer>().First();
        Vector scrollBeforeRevisit = scroller.Offset;
        downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
        await recorder.StepAsync("4 media revisit", "navigate back to retained tiles", async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            PerformanceDiagnostics.Record("benchmark.media.revisit", "click");
            double sync = Sync(() => navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            if (!ReferenceEquals(snapshot, page.Snapshot) || !ReferenceEquals(rows, page.Grid.ItemsSource))
                throw new InvalidOperationException("Page navigation dropped the media index or rows.");
            await UntilAsync(() => RealizedPresentTiles(page).Any(), Short, "first realized tile on revisit");
            double firstTileMs = watch.Elapsed.TotalMilliseconds;
            PerformanceDiagnostics.Record("benchmark.media.revisit", "tile-visible");
            return (sync, new { firstTileMs, targetMs = FirstViewBudgetMs,
                targetMet = recorder.Budget("mediaRevisitTile", firstTileMs < FirstViewBudgetMs) });
        });
        await page.BuildTask.WaitAsync(Long);
        await page.PresentTask.WaitAsync(Long);
        await SettleAsync();
        if (!ReferenceEquals(snapshot, page.Snapshot) || !ReferenceEquals(rows, page.Grid.ItemsSource)
            || page.Grid.SelectedIndex != selectedBeforeRevisit || scroller.Offset != scrollBeforeRevisit
            || File.GetLastWriteTimeUtc(cachePath) != cachedBefore)
            throw new InvalidOperationException("Revisiting Media replaced its rows, selection, scroll position or cache.");

        await recorder.StepAsync("4 media revisit", "first filter click to visible focused fields", async () =>
        {
            FilterToggleButton toggle = Find<FilterToggleButton>(page, "MediaFilters");
            Border surface = Find<Border>(page, "MediaFilterSurface");
            if (page.IsFilterSurfaceOpen) throw new InvalidOperationException("The first filter click requires closed fields.");
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(() =>
            {
                // Raising Click directly bypasses ToggleButton's press-to-checked transition.
                toggle.IsChecked = true;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            try
            {
                await UntilAsync(() => IsVisibleInWindow(surface, window) && surface.IsKeyboardFocusWithin,
                    Short, "visible and focused Media filter fields");
                return (sync, new { firstFilterOpenMs = watch.Elapsed.TotalMilliseconds });
            }
            finally { page.CloseFilterSurface(restoreFocus: false); }
        });
    }

    private static IEnumerable<MediaLibraryTileView> RealizedTiles(MediaPage media) =>
        media.Grid.GetRealizedContainers().OfType<ContentControl>()
            .Select(container => container.Presenter?.Child).OfType<MediaLibraryTileView>()
            .Where(tile => tile.IsEffectivelyVisible);

    private static IEnumerable<MediaLibraryTileView> RealizedPresentTiles(MediaPage media) =>
        TopLevel.GetTopLevel(media) is Window window
            ? RealizedTiles(media).Where(tile => tile.DataContext is MediaLibraryTileRow { Entry.Presence: MediaLibraryPresence.Present }
                && IsVisibleInWindow(tile, window))
            : [];

    private static bool IsVisibleInWindow(Control control, Window window)
    {
        if (!control.IsEffectivelyVisible || !control.IsArrangeValid || window.WindowState == WindowState.Minimized
            || control.TranslatePoint(default, window) is not { } origin) return false;
        Rect bounds = new Rect(origin, control.Bounds.Size).Intersect(new Rect(window.ClientSize));
        foreach (Visual ancestor in control.GetVisualAncestors())
        {
            if (!ancestor.ClipToBounds && ancestor is not ScrollContentPresenter) continue;
            if (ancestor.TranslatePoint(default, window) is not { } clipOrigin) return false;
            bounds = bounds.Intersect(new Rect(clipOrigin, ancestor.Bounds.Size));
        }
        return bounds is { Width: > 0, Height: > 0 };
    }

    private static async Task<long> ObserveVisibleLayoutAsync(Control owner, Func<bool> visible,
        string phase, string outcome, TimeSpan timeout)
    {
        TaskCompletionSource<long> seen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string predicatePhase = phase + "." + outcome + ".predicate";
        owner.LayoutUpdated += Observe;
        try
        {
            Observe(owner, EventArgs.Empty);
            return await seen.Task.WaitAsync(timeout);
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"Media scale: {phase}/{outcome} was not reached within {timeout}.", error);
        }
        finally { owner.LayoutUpdated -= Observe; }

        void Observe(object? sender, EventArgs e)
        {
            if (seen.Task.IsCompleted) return;
            bool isVisible;
            using (PerformanceDiagnostics.Measure(predicatePhase))
                isVisible = visible();
            if (!isVisible) return;
            long observedAt = Stopwatch.GetTimestamp();
            PerformanceDiagnostics.Record(phase, outcome);
            seen.TrySetResult(observedAt);
        }
    }

    private static ArchiveIndexSession BenchmarkIndex(string profile, Func<CancellationToken, Task<ArchiveReader>> open,
        CancellationToken token, Func<string>? mediaRoot = null, Action<CancellationToken>? beforeCacheBody = null) =>
        new(profile, open, mediaRoot ?? (() => profile),
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
                MediaLibraryIndexCache.DefaultThreadLimit), token, beforeCacheBody: beforeCacheBody);

    private static async Task RunArchiveIndexIdleAsync(MainWindow window, Recorder recorder)
    {
        ArchiveIndexSession index = window.ArchiveIndexForTests
            ?? throw new InvalidOperationException("The window has no archive index.");
        Button downloads = window.FindControl<Button>("DownloadsNavigationButton")!;
        Button media = window.FindControl<Button>("MediaNavigationButton")!;
        int minutes = ReadSetting("MEOWCHAN_ARCHIVE_INDEX_IDLE_MINUTES", defaultValue: 5, min: 5, max: 10);
        int rssIntervalSeconds = ReadSetting("MEOWCHAN_ARCHIVE_INDEX_IDLE_RSS_SECONDS", defaultValue: 1, min: 1, max: 5);
        bool parkedFirst = Environment.GetEnvironmentVariable("MEOWCHAN_ARCHIVE_INDEX_IDLE_ORDER") switch
        {
            null or "active-first" => false,
            "parked-first" => true,
            _ => throw new InvalidOperationException("MEOWCHAN_ARCHIVE_INDEX_IDLE_ORDER must be active-first or parked-first.")
        };
        double first = await MeasureIdleAsync(probeActive: !parkedFirst);
        double second = await MeasureIdleAsync(probeActive: parkedFirst);
        double activeCpu = parkedFirst ? second : first;
        double parkedCpu = parkedFirst ? first : second;
        recorder.Note("downloadsIdleCpuComparison", new
        {
            order = parkedFirst ? "parked-first" : "active-first", minutes,
            activeCpuPercent = activeCpu, parkedCpuPercent = parkedCpu,
            activeMinusParkedPercentagePoints = activeCpu - parkedCpu
        });

        async Task<double> MeasureIdleAsync(bool probeActive)
        {
            await recorder.StepAsync("5 archive idle", "repeat the warm Media revisit twice", async () =>
            {
                long builds = index.Work.FullBuilds;
                for (int i = 0; i < 2; i++)
                {
                    downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await SettleAsync();
                    media.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    MediaPage page = window.MediaPageForTests!;
                    await page.BuildTask.WaitAsync(Long);
                    await page.PresentTask.WaitAsync(Long);
                }
                downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await SettleAsync();
                if (index.Work.FullBuilds != builds)
                    throw new InvalidOperationException("Revisiting Media rebuilt the warm archive.");
                return (null, new { revisits = 2, nextWindowProbeActive = probeActive });
            });
            if (window.SelectedPage != MainWindow.WorkspacePage.Downloads)
                throw new InvalidOperationException("The idle run requires the Downloads page.");
            MediaLibrarySnapshot warm = index.Current ?? throw new InvalidOperationException("The archive index is not warm.");
            if (warm.ArchiveThreads.Count != 800 || warm.Entries.Count != 50_000 || !warm.Complete)
                throw new InvalidOperationException("The idle run requires the complete R25 fixture.");

            double cpuPercent = 0;
            if (!probeActive) await recorder.ParkProbeAsync();
            try
            {
                // StepAsync drains any already queued probe callback before taking the window baselines.
                await recorder.StepAsync("5 archive idle", probeActive ? "warm Downloads idle" : "warm Downloads idle (probe parked)",
                    CaptureWindowAsync, probeActive);
            }
            finally { if (!probeActive) recorder.ResumeProbe(); }
            return cpuPercent;

            async Task<(double?, object?)> CaptureWindowAsync()
            {
                using IDisposable counters = PerformanceWorkCounters.ActivateShared();
                string path = Path.Combine(window.SessionHost.ProfileDirectory, "cache", ArchiveIndexCache.FileName);
                if (!File.Exists(path)) throw new InvalidOperationException("The idle run requires a saved archive index.");
                DateTime cacheWrite = File.GetLastWriteTimeUtc(path);
                var cacheWriteResult = index.CacheWrite;
                using Process process = Process.GetCurrentProcess();
                double[] rssMiB = new double[minutes * 60 / rssIntervalSeconds + 1];
                var threadsBefore = CaptureLinuxThreadCpu();
                ArchiveIndexWork before = index.Work;
                MediaReadTotals reads = MediaReadAttribution.Capture();
                PerformanceWorkTotals workloadBefore = PerformanceWorkCounters.Shared.Read();
                TimeSpan gcPauseBefore = GC.GetTotalPauseDuration();
                TimeSpan cpuBefore = process.TotalProcessorTime;
                DateTimeOffset startedAt = DateTimeOffset.UtcNow;
                long startedTimestamp = Stopwatch.GetTimestamp();
                for (int i = 0; i < rssMiB.Length; i++)
                {
                    TimeSpan wait = TimeSpan.FromSeconds(i * rssIntervalSeconds) - Stopwatch.GetElapsedTime(startedTimestamp);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait);
                    long rssKiB = Proc("VmRSS");
                    if (rssKiB < 0) process.Refresh();
                    rssMiB[i] = rssKiB >= 0 ? rssKiB / 1024.0 : process.WorkingSet64 / 1048576.0;
                }
                process.Refresh();
                TimeSpan cpu = process.TotalProcessorTime - cpuBefore;
                long endedTimestamp = Stopwatch.GetTimestamp();
                DateTimeOffset endedAt = DateTimeOffset.UtcNow;
                double gcPauseMs = (GC.GetTotalPauseDuration() - gcPauseBefore).TotalMilliseconds;
                ArchiveIndexWork work = index.Work.Since(before);
                MediaReadTotals readDelta = MediaReadAttribution.Capture().Since(reads);
                PerformanceWorkTotals workload = PerformanceWorkCounters.Shared.Read().Since(workloadBefore);
                bool cacheRewritten = !File.Exists(path) || File.GetLastWriteTimeUtc(path) != cacheWrite
                    || (!ReferenceEquals(cacheWriteResult, index.CacheWrite)
                        && index.CacheWrite?.Status == MediaLibraryIndexCacheWriteStatus.Written);
                if (work.FullBuilds != 0 || work.DeltaThreads != 0 || !ReferenceEquals(warm, index.Current) || cacheRewritten)
                    throw new InvalidOperationException("The warm idle archive was rebuilt or rewritten: " + work);

                double elapsedSeconds = Stopwatch.GetElapsedTime(startedTimestamp, endedTimestamp).TotalSeconds;
                cpuPercent = 100 * cpu.TotalSeconds / elapsedSeconds;
                double maxRssMiB = rssMiB.Max();
                double peakRssMiB = recorder.PeakResettable ? Math.Max(maxRssMiB, Proc("VmHWM") / 1024.0) : maxRssMiB;
                bool rssTargetMet = peakRssMiB / MiBPerGiB <= WarmRssBudgetGiB;
                bool receiptTargetMet = readDelta.Receipt == 0;
                bool? cpuTargetMet = receiptTargetMet ? cpuPercent < IdleCpuBudgetPercent : null;
                if (!probeActive)
                {
                    recorder.Budget("downloadsIdleParkedRss", rssTargetMet);
                    recorder.Budget("downloadsIdleParkedNoReceiptReads", receiptTargetMet);
                    recorder.Budget("downloadsIdleParkedCpu", cpuTargetMet == true);
                }
                return (null, new
                {
                    minutes, elapsedSeconds, probeActive, work, workload, cacheRewritten,
                    processId = process.Id, startedAt, endedAt, startedTimestamp, endedTimestamp, timestampFrequency = Stopwatch.Frequency,
                    cpuSeconds = cpu.TotalSeconds, cpuPercent, cpuTargetMet, cpuBudgetPercent = IdleCpuBudgetPercent,
                    threadCpu = DescribeLinuxThreadCpu(threadsBefore, CaptureLinuxThreadCpu(), recorder.UiThreadId,
                        recorder.ProbeThreadId, cpu.TotalMilliseconds),
                    gcPauseMs, warmRssMaxMiB = maxRssMiB, peakRssMiB, rssTargetMet, warmRssBudgetGiB = WarmRssBudgetGiB,
                    rssIntervalSeconds, rssMiBAtOneSecondIntervals = rssIntervalSeconds == 1 ? rssMiB : null,
                    rssMiBAtConfiguredIntervals = rssIntervalSeconds != 1 ? rssMiB : null,
                    archivePagerEstimateKiB = readDelta.ArchivePagerEstimate / 1024.0, receiptReadKiB = readDelta.Receipt / 1024.0,
                    archive_pager_est = readDelta.ArchivePagerEstimate, receipt_read = readDelta.Receipt
                });
            }
        }
    }

    private static async Task RunArchiveIndexAsync(MainWindow owner, Recorder recorder)
    {
        // A separate synthetic catalog keeps the shell's background refresh from winning the measured cold or delta run.
        // The backup refers to the fixture manifests. The last step parks one of them temporarily.
        string source = owner.SessionHost.ProfileDirectory;
        string profile = Path.Combine(source, "archive-index-measurement");
        await Task.Run(() =>
        {
            Directory.CreateDirectory(profile);
            using var from = OpenDatabase(source, SqliteOpenMode.ReadOnly);
            using var to = OpenDatabase(profile, SqliteOpenMode.ReadWriteCreate);
            from.BackupDatabase(to);
        });
        using CancellationTokenSource lifetime = new();
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using var catalog = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile, lease, lifetime.Token);
        Task<ArchiveReader> Open(CancellationToken token) => ArchiveReader.OpenAsync(profile, token);
        ArchiveIndexSession cold = BenchmarkIndex(profile, Open, lifetime.Token);
        MediaLibrarySnapshot? baseline = null;
        await recorder.StepAsync("5 archive index", "background build without snapshot", async () =>
        {
            if (await cold.ReadAsync(lifetime.Token) != null) throw new InvalidOperationException("The cold index fixture already has a snapshot.");
            Stopwatch watch = Stopwatch.StartNew();
            baseline = await cold.RefreshAsync().WaitAsync(Long);
            if (baseline.ArchiveThreads.Count != 800 || baseline.Entries.Count != 50_000
                || cold.CacheWrite?.Status != MediaLibraryIndexCacheWriteStatus.Written)
                throw new InvalidOperationException("The cold index did not save the complete 800-thread fixture.");
            return (null, new { buildMs = watch.Elapsed.TotalMilliseconds, rows = baseline.ArchiveThreads.Count, targetMaxUiGapMs = UiGapBudgetMs });
        });

        long restartStartedAt = 0;
        await recorder.StepAsync("5 archive index", "restart to archive list and media raster from disk", async () =>
        {
            restartStartedAt = Stopwatch.GetTimestamp();
            var measured = await RestartAsync(restartStartedAt, holdCacheBody: false);
            return (null, new { archiveMs = measured.Archive.VisibleMs, mediaMs = measured.Media.VisibleMs,
                fullIndexMs = measured.FullIndexMs, timing = measured, targetMs = FirstViewBudgetMs,
                archiveTargetMet = recorder.Budget("archiveRestartList", measured.Archive.VisibleMs < FirstViewBudgetMs),
                mediaTargetMet = recorder.Budget("archiveRestartMedia", measured.Media.VisibleMs < FirstViewBudgetMs) });
        });
        recorder.Note("cacheRestartMilestones", recorder.CacheMilestones(restartStartedAt));

        // The timed restart keeps normal disk contention. Independently hold
        // the cache body and live catalog to verify what the prefix can show.
        await SettleAsync();
        long prefixProbeStartedAt = Stopwatch.GetTimestamp();
        var prefix = await RestartAsync(prefixProbeStartedAt, holdCacheBody: true);
        recorder.Note("cachePrefixProbe", new { archiveMs = prefix.Archive.VisibleMs, mediaMs = prefix.Media.VisibleMs,
            fullIndexMs = prefix.FullIndexMs, timing = prefix, cache = recorder.CacheMilestones(prefixProbeStartedAt) });

        async Task<CacheRestartTiming> RestartAsync(long startedAt, bool holdCacheBody)
        {
            using CancellationTokenSource windowLifetime = new();
            TaskCompletionSource releaseCatalog = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource? releaseBody = holdCacheBody ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            async Task<ArchiveReader> GatedOpen(CancellationToken token)
            {
                await releaseCatalog.Task.WaitAsync(token);
                return await Open(token);
            }
            Action<CancellationToken>? beforeBody = null;
            if (releaseBody is { } body)
                beforeBody = token => body.Task.WaitAsync(token).GetAwaiter().GetResult();
            string phase = holdCacheBody ? "benchmark.archive.restart.prefix" : "benchmark.archive.restart";
            PerformanceDiagnostics.Record(phase, "start");
            ArchiveIndexSession restarted = BenchmarkIndex(profile, GatedOpen, windowLifetime.Token, beforeCacheBody: beforeBody);
            ArchivePage archive;
            long archiveBuildAt = Stopwatch.GetTimestamp();
            using (PerformanceDiagnostics.Measure("benchmark.archive.restart.archive-page"))
            {
                archive = new(GatedOpen, (_, _) => Task.CompletedTask, _ => { })
                {
                    ArchiveIndex = restarted, IsReadable = true
                };
            }
            double archiveBuildMs = Stopwatch.GetElapsedTime(archiveBuildAt).TotalMilliseconds;
            MediaPage media;
            long mediaBuildAt = Stopwatch.GetTimestamp();
            using (PerformanceDiagnostics.Measure("benchmark.archive.restart.media-page"))
                media = new(GatedOpen, profileDirectory: profile) { ArchiveIndex = restarted };
            double mediaBuildMs = Stopwatch.GetElapsedTime(mediaBuildAt).TotalMilliseconds;
            Grid panes = new() { ColumnDefinitions = new ColumnDefinitions("*,*") };
            panes.Children.Add(archive);
            Grid.SetColumn(media, 1);
            panes.Children.Add(media);
            Window host = new() { Width = 1280, Height = 820, Content = panes, ShowInTaskbar = false };
            ListBox archiveList = archive.FindControl<ListBox>("ArchiveThreads")!;
            DataGrid archiveTable = archive.FindControl<DataGrid>("ArchiveThreadTable")!;
            long? listBoundAt = null, tableBoundAt = null, mediaBoundAt = null;
            archiveList.PropertyChanged += ObserveBinding;
            archiveTable.PropertyChanged += ObserveBinding;
            media.Grid.PropertyChanged += ObserveBinding;
            Task<double> fullIndex = ObserveFullIndexAsync();
            try
            {
                long showAt = Stopwatch.GetTimestamp();
                using (PerformanceDiagnostics.Measure("benchmark.archive.restart.host-show"))
                    host.Show(owner);
                double showMs = Stopwatch.GetElapsedTime(showAt).TotalMilliseconds;
                PerformanceDiagnostics.Record(phase, "activate");
                long archiveActiveAt = Stopwatch.GetTimestamp();
                Task list;
                using (PerformanceDiagnostics.Measure(phase + ".archive-activate"))
                    list = archive.ActivateAsync();
                double archiveActivateMs = Stopwatch.GetElapsedTime(archiveActiveAt).TotalMilliseconds;
                long mediaActiveAt = Stopwatch.GetTimestamp();
                Task raster;
                using (PerformanceDiagnostics.Measure(phase + ".media-activate"))
                    raster = media.ActivateAsync();
                double mediaActivateMs = Stopwatch.GetElapsedTime(mediaActiveAt).TotalMilliseconds;
                Task<long> archiveShown = ObserveVisibleLayoutAsync(archive, () => archive.GetVisualDescendants()
                    .OfType<Control>().Any(row => row is ListBoxItem or DataGridRow && row.DataContext is ArchiveThreadRow
                        && IsVisibleInWindow(row, host)), phase, "archive-visible", Short);
                Task<long> mediaShown = ObserveVisibleLayoutAsync(media.Grid, () => RealizedPresentTiles(media).Any(),
                    phase, "media-visible", Short);
                long[] observed = await Task.WhenAll(archiveShown, mediaShown);
                long? archiveBoundAt = archiveTable.IsVisible ? tableBoundAt : listBoundAt;
                long? mediaFirstBoundAt = mediaBoundAt, listFirstBoundAt = listBoundAt, tableFirstBoundAt = tableBoundAt;
                if (releaseBody != null)
                {
                    if (fullIndex.IsCompleted || restarted.Current != null || media.Snapshot is not { Complete: false })
                        throw new InvalidOperationException("The first archive row and media tile did not come from the verified cache prefix.");
                    PerformanceDiagnostics.Record(phase, "cache-body-released");
                    releaseBody.TrySetResult();
                }
                releaseCatalog.TrySetResult();
                PerformanceDiagnostics.Record(phase, "live-catalog-released");
                await Task.WhenAll(list, raster).WaitAsync(Long);
                double fullIndexMs = await fullIndex.WaitAsync(Long);
                return new(archiveBuildMs, mediaBuildMs, Offset(showAt), showMs,
                    Pane(archiveActiveAt, archiveActivateMs, archiveBoundAt, observed[0]),
                    Pane(mediaActiveAt, mediaActivateMs, mediaFirstBoundAt, observed[1]),
                    BindOffset(listFirstBoundAt), BindOffset(tableFirstBoundAt), fullIndexMs, Program.MeasurementGeometry(host));
            }
            finally
            {
                archiveList.PropertyChanged -= ObserveBinding;
                archiveTable.PropertyChanged -= ObserveBinding;
                media.Grid.PropertyChanged -= ObserveBinding;
                archive.EndLifetime(); media.EndLifetime(); host.Close();
                windowLifetime.Cancel();
                try { await restarted.DrainAsync(); }
                catch (OperationCanceledException) { }
                await ((Task)fullIndex).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            double Offset(long timestamp) => Stopwatch.GetElapsedTime(startedAt, timestamp).TotalMilliseconds;
            double? BindOffset(long? timestamp) => timestamp is { } bound ? Offset(bound) : null;

            CachePaneTiming Pane(long activeAt, double activateMs, long? boundAt, long visibleAt) =>
                new(Offset(activeAt), activateMs, BindOffset(boundAt), Offset(visibleAt),
                    Stopwatch.GetElapsedTime(activeAt, visibleAt).TotalMilliseconds);

            void ObserveBinding(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                // Record the first nonempty source for each presentation while the live catalog is gated.
                if (change.Property == DataGrid.ItemsSourceProperty || change.Property == ItemsControl.ItemsSourceProperty)
                {
                    if (sender == archiveList && change.NewValue is ArchiveThreadRow[] { Length: > 0 })
                        listBoundAt ??= Stopwatch.GetTimestamp();
                    else if (sender == archiveTable && change.NewValue is ArchiveThreadRow[] { Length: > 0 })
                        tableBoundAt ??= Stopwatch.GetTimestamp();
                    else if (sender == media.Grid && change.NewValue is MediaLibraryTileRow[] { Length: > 0 })
                        mediaBoundAt ??= Stopwatch.GetTimestamp();
                }
            }

            async Task<double> ObserveFullIndexAsync()
            {
                MediaLibrarySnapshot? loaded = await restarted.ReadAsync(windowLifetime.Token).ConfigureAwait(false);
                double elapsed = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
                if (loaded is not { Complete: true, ArchiveThreads.Count: 800, Entries.Count: 50_000 })
                    throw new InvalidOperationException("The restarted archive did not publish the complete R25 index.");
                PerformanceDiagnostics.Record(phase, "full-index-observed", value: loaded.Entries.Count);
                return elapsed;
            }
        }

        await recorder.StepAsync("5 archive index", "reconcile five changed thread revisions", async () =>
        {
            using IDisposable counters = PerformanceWorkCounters.ActivateShared();
            MediaReadTotals reads = MediaReadAttribution.Capture();
            for (int i = 0; i < 5; i++)
                await catalog.UpdateObservedTitleAsync(MediaScaleFixture.ThreadId(i), $"Archive delta {i}", lifetime.Token);
            ArchiveIndexWork before = cold.Work;
            cold.MarkDirty(Enumerable.Range(0, 5).Select(MediaScaleFixture.ThreadId));
            Stopwatch watch = Stopwatch.StartNew();
            MediaLibrarySnapshot delta = await cold.ReconcileAsync(checkExternal: false).WaitAsync(Long);
            double elapsed = watch.Elapsed.TotalMilliseconds;
            ArchiveIndexWork work = cold.Work.Since(before);
            var old = baseline!.Threads.ToDictionary(row => row.Thread);
            int changed = delta.Threads.Count(row => !ReferenceEquals(row, old[row.Thread]));
            if (delta.Threads.Count != 800 || changed != 5 || cold.CacheWrite?.Status != MediaLibraryIndexCacheWriteStatus.Written
                || work != new ArchiveIndexWork(0, 0, 0, 0, 5, 5))
                throw new InvalidOperationException("The five-thread delta did not retain the 795 unchanged projections.");
            return (null, new
            {
                deltaMs = elapsed, changed, reused = delta.Threads.Count - changed,
                targetMet = recorder.Budget("archiveFiveThreadDelta", elapsed < 1000), work,
                archive_pager_est = MediaReadAttribution.Capture().Since(reads).ArchivePagerEstimate
            });
        });
        baseline = null;

        await recorder.StepAsync("5 archive index", "force rebuild of the warm archive", async () =>
        {
            MediaLibrarySnapshot previous = cold.Current!;
            ArchiveIndexWork before = cold.Work;
            MediaLibrarySnapshot rebuilt = await cold.RefreshAsync(force: true).WaitAsync(Long);
            if (!ReferenceEquals(previous, rebuilt) || cold.Work.Since(before).FullBuilds != 1)
                throw new InvalidOperationException("The forced rebuild did not retain the unchanged warm archive.");
            return (null, new { threads = rebuilt.Threads.Count });
        });

        await recorder.StepAsync("5 archive index", "external capture and manifest changes", async () =>
        {
            using IDisposable counters = PerformanceWorkCounters.ActivateShared();
            MediaReadTotals readsBefore = MediaReadAttribution.Capture();
            ArchiveIndexWork before = cold.Work;
            MediaLibrarySnapshot previous = cold.Current!;
            ArchiveThreadSummary capture = previous.ArchiveThreads[0];
            ArchiveThreadSummary receipt = previous.ArchiveThreads[1];
            DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
            await catalog.CaptureAsync(new(capture.Id, capture.Url, "External capture", capture.SourceState,
                capturedAt, capture.MediaDirectory, []), lifetime.Token);
            string manifest = Path.Combine(receipt.MediaDirectory, MediaStore.ManifestFileName);
            string parked = manifest + ".archive-index-benchmark";
            File.Move(manifest, parked);
            MediaLibrarySnapshot delta = previous;
            ArchiveIndexWork work;
            try
            {
                // Resume the same bounded pass across the 800-thread fixture and its known IDs.
                for (int step = 0; step < 12; step++)
                {
                    delta = await cold.ReconcileAsync().WaitAsync(Long);
                    if (delta.ArchiveThreads.Any(row => row.Id == capture.Id && row.LastCapturedAt == capturedAt)
                        && !delta.Entries.Any(entry => entry.Thread == receipt.Id && entry.Presence == MediaLibraryPresence.Present))
                        break;
                }
                var byId = previous.Threads.ToDictionary(row => row.Thread);
                work = cold.Work.Since(before);
                if (!delta.ArchiveThreads.Any(row => row.Id == capture.Id && row.LastCapturedAt == capturedAt)
                    || delta.Entries.Any(entry => entry.Thread == receipt.Id && entry.Presence == MediaLibraryPresence.Present)
                    || delta.Threads.Count != 800 || delta.Threads.Count(row => !ReferenceEquals(byId[row.Thread], row)) != 2
                    || work.FullBuilds != 0 || work.DeltaThreads != 2)
                    throw new InvalidOperationException("External reconciliation did not update only the capture and manifest threads: " + work);
            }
            finally { File.Move(parked, manifest); }

            ArchiveIndexWork beforeManifestOnly = cold.Work;
            MediaLibrarySnapshot restored = delta;
            // Only the manifest has changed since the previous publication. Walk one full manifest rotation.
            int polls = (delta.ArchiveThreads.Count + ArchiveIndexSession.ManifestChecksPerPoll - 1) / ArchiveIndexSession.ManifestChecksPerPoll;
            for (int step = 0; step < polls; step++)
            {
                restored = await cold.ReconcileAsync().WaitAsync(Long);
                if (restored.Entries.Any(entry => entry.Thread == receipt.Id && entry.Presence == MediaLibraryPresence.Present)) break;
            }
            var deltaById = delta.Threads.ToDictionary(row => row.Thread);
            ArchiveIndexWork manifestOnlyWork = cold.Work.Since(beforeManifestOnly);
            if (!restored.Entries.Any(entry => entry.Thread == receipt.Id && entry.Presence == MediaLibraryPresence.Present)
                || restored.Threads.Count != 800 || restored.Threads.Count(row => !ReferenceEquals(deltaById[row.Thread], row)) != 1
                || manifestOnlyWork.FullBuilds != 0 || manifestOnlyWork.DeltaThreads != 1)
                throw new InvalidOperationException("Reconciliation did not detect the isolated manifest change: " + manifestOnlyWork);
            return (null, new { work, manifestOnlyWork,
                archive_pager_est = MediaReadAttribution.Capture().Since(readsBefore).ArchivePagerEstimate });
        });

        static SqliteConnection OpenDatabase(string directory, SqliteOpenMode mode)
        {
            SqliteConnection connection = new(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "archive.db"), Mode = mode, Pooling = false
            }.ToString());
            try { connection.Open(); return connection; }
            catch { connection.Dispose(); throw; }
        }
    }

    // Waits for the page's build (and its cache save) and reports what it did.
    private static async Task<object> BuildDetailsAsync(MediaPage page, string cachePath, Task? activation)
    {
        Stopwatch watch = Stopwatch.StartNew();
        DateTime cacheBefore = File.Exists(cachePath) ? File.GetLastWriteTimeUtc(cachePath) : DateTime.MinValue;
        TextBlock status = Find<TextBlock>(page, "MediaStatus");
        int ticks = 0;
        void OnStatus(object? sender, AvaloniaPropertyChangedEventArgs e) { if (e.Property == TextBlock.TextProperty) ticks++; }
        status.PropertyChanged += OnStatus;
        try
        {
            await UntilAsync(() => page.Snapshot != null, Long, "first index publication");
            double built = watch.Elapsed.TotalMilliseconds;
            await (activation ?? page.BuildTask).WaitAsync(Long);
            await page.BuildTask.WaitAsync(Long);
            await page.PresentTask.WaitAsync(Long);
            double done = watch.Elapsed.TotalMilliseconds;
            MediaLibrarySnapshot snapshot = page.Snapshot!;
            if (!snapshot.Complete) throw new InvalidOperationException("Incomplete index: " + string.Join("; ", snapshot.Warnings.Take(5)));
            return new
            {
                indexBuiltMs = built, saveAndPresentMs = done - built, totalMs = done, statusUpdates = ticks,
                entries = snapshot.Entries.Count, threads = snapshot.Threads.Count, tiles = page.Tiles.Count,
                cacheBytes = File.Exists(cachePath) ? new FileInfo(cachePath).Length : -1,
                cacheRewritten = File.Exists(cachePath) && File.GetLastWriteTimeUtc(cachePath) != cacheBefore
            };
        }
        finally { status.PropertyChanged -= OnStatus; }
    }

    private static async Task SelectAsync(MediaPage page, int index)
    {
        page.Grid.SelectedIndex = index;
        page.Grid.ScrollIntoView(index);
        page.Grid.Focus();
        await SettleAsync();
    }

    private static void PointerClick(Control target)
    {
        TopLevel root = TopLevel.GetTopLevel(target)!;
        Point point = new(target.Bounds.Width / 2, target.Bounds.Height / 2);
        using Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        target.RaiseEvent(new PointerPressedEventArgs(target, pointer, root, point, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, root, point, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        pointer.Capture(null);
    }

    private static double Sync(Action action)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    // Two background turns: pending layout and render of the previous change have run.
    private static async Task SettleAsync()
    {
        for (int turn = 0; turn < 2; turn++) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout) throw new TimeoutException("media-scale benchmark: " + what + " not reached within " + timeout);
            await Task.Delay(5);
        }
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name)
        ?? root.GetLogicalDescendants().OfType<T>().FirstOrDefault(control => control.Name == name)
        ?? throw new InvalidOperationException("Missing control " + name);

    private static int ReadSetting(string variable, int defaultValue, int min, int max) =>
        int.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? Math.Clamp(value, min, max) : defaultValue;

    // RSS fields use KiB in procfs. Missing counters return -1.
    private static long Proc(string field, string path = "/proc/self/status")
    {
        try
        {
            foreach (string line in File.ReadLines(path))
                if (line.StartsWith(field + ":", StringComparison.Ordinal))
                    return long.Parse(line[(field.Length + 1)..].Trim().Split(' ')[0], CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException) { }
        return -1;
    }

    private sealed record LinuxThreadCpu(long Id, string Name, long StartedAt, long Nanoseconds);

    private static Dictionary<long, LinuxThreadCpu>? CaptureLinuxThreadCpu()
    {
        const string Tasks = "/proc/self/task";
        if (!OperatingSystem.IsLinux() || !Directory.Exists(Tasks)) return null;
        Dictionary<long, LinuxThreadCpu> result = new();
        foreach (string path in Directory.GetDirectories(Tasks))
        {
            if (!long.TryParse(Path.GetFileName(path), CultureInfo.InvariantCulture, out long id)) continue;
            try
            {
                string stat = File.ReadAllText(Path.Combine(path, "stat"));
                int nameStart = stat.IndexOf('('), nameEnd = stat.LastIndexOf(')');
                if (nameStart < 0 || nameEnd <= nameStart || nameEnd + 2 >= stat.Length) continue;
                // starttime is field 22; the fields after the closing parenthesis begin at field 3.
                string[] fields = stat[(nameEnd + 2)..].Split(' ');
                if (fields.Length <= 19 || !long.TryParse(fields[19], CultureInfo.InvariantCulture, out long startedAt)) continue;
                string schedstat = File.ReadAllText(Path.Combine(path, "schedstat"));
                int separator = schedstat.IndexOf(' ');
                if (separator <= 0 || !long.TryParse(schedstat.AsSpan(0, separator), CultureInfo.InvariantCulture, out long nanoseconds)) continue;
                result[id] = new(id, stat[(nameStart + 1)..nameEnd], startedAt, nanoseconds);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Thread exited or procfs is restricted. */ }
        }
        return result.Count == 0 ? null : result;
    }

    private static object? DescribeLinuxThreadCpu(Dictionary<long, LinuxThreadCpu>? before, Dictionary<long, LinuxThreadCpu>? after,
        long uiThreadId, long probeThreadId, double processCpuMs)
    {
        if (before == null || after == null) return null;
        var threads = after.Values.Where(thread => before.TryGetValue(thread.Id, out LinuxThreadCpu? earlier)
                && earlier.StartedAt == thread.StartedAt && earlier.Nanoseconds <= thread.Nanoseconds)
            .Select(thread => new { thread.Id, thread.Name, role = Role(thread),
                cpuMs = (thread.Nanoseconds - before[thread.Id].Nanoseconds) / 1_000_000.0 })
            .OrderByDescending(thread => thread.cpuMs).ToArray();
        return new
        {
            source = "Linux procfs schedstat, threads present at both boundaries",
            threads, uiThreadId, probeThreadId,
            startedOrUnmatchedThreads = after.Count - threads.Length, exitedOrUnmatchedThreads = before.Count - threads.Length,
            processMinusMatchedThreadCpuMs = processCpuMs - threads.Sum(thread => thread.cpuMs),
            cpuMsByThreadRole = threads.GroupBy(thread => thread.role)
                .ToDictionary(group => group.Key, group => group.Sum(thread => thread.cpuMs), StringComparer.Ordinal)
        };

        string Role(LinuxThreadCpu thread)
        {
            if (thread.Id == uiThreadId) return "ui";
            if (thread.Id == probeThreadId) return "probe";
            if (thread.Name.Contains("render", StringComparison.OrdinalIgnoreCase)) return "render";
            if (thread.Name.StartsWith(".NET BGC", StringComparison.Ordinal) || thread.Name.StartsWith(".NET Server GC", StringComparison.Ordinal)
                || thread.Name.StartsWith(".NET GC", StringComparison.Ordinal)) return "gc";
            if (thread.Name.StartsWith(".NET TP Worker", StringComparison.Ordinal)) return "thread-pool";
            return "other";
        }
    }

    private static bool ResetPeak()
    {
        try { File.WriteAllText("/proc/self/clear_refs", "5"); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? LoadAverage()
    {
        try { return File.ReadAllText("/proc/loadavg").Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal sealed record DiagnosticSummary(int Count, double TotalMs, double MaxMs, int CpuSamples, double? CpuMs);
    internal sealed record TimingMark(string Phase, string Outcome, double OffsetMs, int Thread, long Request, long Revision, long Epoch, long Value);
    internal sealed record UiPingSecond(int Second, int Answers, double MaxLagMs);
    internal sealed record UiPingTimeline(long StartedAt, long EndedAt, long LongestGapStartedAt,
        long LongestGapEndedAt, UiPingSample[] Samples);
    internal sealed record StepResult(string Phase, string Step, double WallMs, double? SyncMs, double? UiMaxGapMs, double? UiP95LagMs,
        double? UiMaxLagMs, int Pings, int PingsDropped, double RssMiB, double PeakRssMiB, int Gen2, double AllocatedMiB,
        IReadOnlyDictionary<string, DiagnosticSummary> Diagnostics, object? Details, IReadOnlyList<UiPingSecond>? UiPingSeries,
        UiPingTimeline? UiPingTimeline);
    private sealed record CachePaneTiming(double ActivatedMs, double ActivationSyncMs, double? FirstBindingMs,
        double VisibleMs, double ActivationToVisibleMs);
    private sealed record CacheRestartTiming(double ArchivePageBuildMs, double MediaPageBuildMs, double WindowShowStartedMs,
        double WindowShowMs, CachePaneTiming Archive, CachePaneTiming Media, double? ArchiveListFirstBindingMs,
        double? ArchiveTableFirstBindingMs, double FullIndexMs, object Geometry);

    private sealed class Recorder : IDisposable
    {
        private readonly object _sync = new();
        private readonly List<UiPingSample> _pings = new();
        private readonly UiResponsivenessProbe _probe;
        private readonly PerformanceDiagnostics.DiagnosticRun _run;
        private readonly List<StepResult> _steps = new();
        private readonly Dictionary<string, object?> _notes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _budgets = new(StringComparer.Ordinal);
        private readonly string? _loadAtStart = LoadAverage();
        private readonly int _stepPingCapacity;
        private readonly bool _peakResettable;
        private readonly int _probeIntervalMs;
        private readonly int _diagnosticsCapacity;
        private long _probeThreadId;
        private long _spanLastPing;
        private long _spanMaxGap;
        private int _pingsDropped;
        private double _peakMiB;

        internal Recorder()
        {
            _diagnosticsCapacity = ReadSetting("MEOWCHAN_MEDIA_SCALE_DIAGNOSTICS_CAPACITY", defaultValue: 262_144, min: 16, max: 262_144);
            _run = PerformanceDiagnostics.BeginRun(Guid.NewGuid().ToString("N"),
                Environment.GetEnvironmentVariable("MEOWCHAN_PERF_SOURCE_HASH") ?? "assembly-mvid:" + typeof(App).Module.ModuleVersionId,
                "media-scale-" + MediaScaleTier.FromEnvironment().Name, capacity: _diagnosticsCapacity);
            _probeIntervalMs = ReadSetting("MEOWCHAN_MEDIA_SCALE_PROBE_MS", defaultValue: _tier == MediaScaleTier.R25 ? 5 : 20, min: 5, max: 20);
            int hardDeadlineSeconds = ReadSetting("MEOWCHAN_MEDIA_SCALE_PROBE_DEADLINE_SECONDS", defaultValue: 30, min: 1, max: 60);
            int probeCapacity = ReadSetting("MEOWCHAN_MEDIA_SCALE_PROBE_CAPACITY",
                defaultValue: UiResponsivenessProbe.DefaultCapacity, min: UiResponsivenessProbe.MinCapacity, max: 262_144);
            _stepPingCapacity = ReadSetting("MEOWCHAN_MEDIA_SCALE_STEP_PING_CAPACITY", defaultValue: 131_072, min: 16, max: 262_144);
            _probe = new(action => Dispatcher.UIThread.Post(action), TimeSpan.FromMilliseconds(_probeIntervalMs), TimeSpan.FromSeconds(hardDeadlineSeconds),
                report => Console.WriteLine("SMOKE media-scale: UI unanswered for " + report.UnansweredMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms"),
                capacity: probeCapacity, onAnswer: sample =>
                {
                    lock (_sync)
                    {
                        if (_pings.Count < _stepPingCapacity) _pings.Add(sample);
                        else _pingsDropped++;
                        if (_spanLastPing != 0 && sample.ExecutedAt >= _spanLastPing)
                        {
                            _spanMaxGap = Math.Max(_spanMaxGap, sample.ExecutedAt - _spanLastPing);
                            _spanLastPing = sample.ExecutedAt;
                        }
                    }
                }, onThreadStarted: () => Interlocked.Exchange(ref _probeThreadId, Proc("Pid", "/proc/thread-self/status")));
            UiThreadId = Proc("Pid", "/proc/thread-self/status");
            _peakResettable = ResetPeak();
            _probe.Start();
        }

        internal double PeakMiB => _peakMiB;
        internal bool PeakResettable => _peakResettable;
        internal long UiThreadId { get; }
        internal long ProbeThreadId => Interlocked.Read(ref _probeThreadId);
        internal Task ParkProbeAsync() => _probe.ParkAsync();
        internal void ResumeProbe() => _probe.Resume();

        internal void Note(string key, object? value) => _notes[key] = value;

        internal bool Budget(string key, bool met) => _budgets[key] = met;

        internal object CacheMilestones(long startedAt) => _run.Snapshot().Events
            .Where(item => item.Timestamp >= startedAt && (item.Phase is "archive.index.cache.preview" or "archive.index.cache.complete"))
            .Select(item => new
            {
                item.Phase, item.Request, elapsedMs = Stopwatch.GetElapsedTime(startedAt, item.Timestamp).TotalMilliseconds,
                entries = item.Revision, decodedBytes = item.Value
            }).ToArray();

        internal void BeginUiSpan()
        {
            lock (_sync) { _spanLastPing = Stopwatch.GetTimestamp(); _spanMaxGap = 0; }
        }

        internal double EndUiSpan()
        {
            lock (_sync)
            {
                long maxGap = Math.Max(_spanMaxGap, Stopwatch.GetTimestamp() - _spanLastPing);
                _spanLastPing = 0;
                return Stopwatch.GetElapsedTime(0, maxGap).TotalMilliseconds;
            }
        }

        // One synchronous UI change, then the time until layout/render settled.
        internal Task UiStepAsync(string phase, string step, Action change, Func<object> details) => StepAsync(phase, step, async () =>
        {
            Stopwatch watch = Stopwatch.StartNew();
            double sync = Sync(change);
            await SettleAsync();
            return (sync, new { settledMs = watch.Elapsed.TotalMilliseconds, shown = details() });
        });

        internal async Task StepAsync(string phase, string step, Func<Task<(double? Sync, object? Details)>> body, bool probeActive = true)
        {
            // Let the previous step's posted work drain so it is not charged to this one.
            await SettleAsync();
            ResetPeak();
            int gen2 = GC.CollectionCount(2);
            long allocated = GC.GetTotalAllocatedBytes(precise: false);
            lock (_sync) { _pings.Clear(); _pingsDropped = 0; }
            long start = Stopwatch.GetTimestamp();
            (double? sync, object? details) = await body();
            long end = Stopwatch.GetTimestamp();
            UiPingSample[] pings;
            int pingsDropped;
            lock (_sync)
            {
                pings = _pings.Where(ping => ping.ExecutedAt >= start && ping.ExecutedAt <= end).ToArray();
                pingsDropped = _pingsDropped;
            }
            if (!probeActive && (pings.Length != 0 || pingsDropped != 0))
                throw new InvalidOperationException("The parked probe answered pings during the idle window.");
            long previous = start, gapStart = start, gapEnd = start;
            foreach (UiPingSample ping in pings)
            {
                RecordGap(ping.ExecutedAt);
                previous = ping.ExecutedAt;
            }
            RecordGap(end);
            double[] lags = pings.Select(ping => ping.LagMilliseconds).Order().ToArray();
            double peak = Proc("VmHWM") / 1024.0;
            _peakMiB = Math.Max(_peakMiB, peak);
            PerformanceEvent[] events = _run.Snapshot().Events.Where(item => item.Timestamp >= start && item.Timestamp <= end).ToArray();
            Dictionary<string, DiagnosticSummary> diagnostics = events.Where(item => item.Outcome is "end" or "cpu-ns")
                .GroupBy(item => item.Phase, StringComparer.Ordinal).ToDictionary(group => group.Key, SummarizePhase, StringComparer.Ordinal);
            UiPingSecond[]? pingSeries = step == "warm Downloads idle"
                ? pings.GroupBy(ping => (int)Stopwatch.GetElapsedTime(start, ping.ExecutedAt).TotalSeconds)
                    .Select(second => new UiPingSecond(second.Key, second.Count(), second.Max(ping => ping.LagMilliseconds))).ToArray()
                : null;
            StepResult result = new(phase, step, Stopwatch.GetElapsedTime(start, end).TotalMilliseconds, sync,
                probeActive ? (gapEnd - gapStart) * 1000.0 / Stopwatch.Frequency : null,
                probeActive ? (lags.Length == 0 ? 0 : lags[Math.Max(0, (int)Math.Ceiling(lags.Length * .95) - 1)]) : null,
                probeActive ? (lags.Length == 0 ? 0 : lags[^1]) : null, pings.Length, pingsDropped,
                Proc("VmRSS") / 1024.0, peak, GC.CollectionCount(2) - gen2,
                (GC.GetTotalAllocatedBytes(precise: false) - allocated) / 1048576.0, diagnostics, details, pingSeries,
                _tier == MediaScaleTier.R25 && probeActive ? new(start, end, gapStart, gapEnd, pings) : null);
            _steps.Add(result);
            Console.WriteLine("SMOKE media-scale step " + JsonSerializer.Serialize(result with { UiPingTimeline = null }));

            void RecordGap(long until)
            {
                if (until - previous <= gapEnd - gapStart) return;
                gapStart = previous;
                gapEnd = until;
            }
        }

        private static DiagnosticSummary SummarizePhase(IEnumerable<PerformanceEvent> events)
        {
            long[] wall = events.Where(item => item.Outcome == "end").Select(item => item.Value).ToArray();
            long[] cpu = events.Where(item => item.Outcome == "cpu-ns").Select(item => item.Value).ToArray();
            return new(wall.Length, wall.Sum() * 1000.0 / Stopwatch.Frequency,
                wall.DefaultIfEmpty().Max() * 1000.0 / Stopwatch.Frequency, cpu.Length,
                cpu.Length == 0 ? null : cpu.Sum() / 1_000_000.0);
        }

        private static bool IsMediaTimingMark(PerformanceEvent item) =>
            !item.Phase.StartsWith("media.manifest.", StringComparison.Ordinal) && item.Phase != "media.file.hash"
            && (item.Phase.StartsWith("benchmark.", StringComparison.Ordinal)
                || item.Phase.StartsWith("media.", StringComparison.Ordinal)
                || item.Phase.StartsWith("archive.", StringComparison.Ordinal)
                || item.Phase.StartsWith("archive-index.", StringComparison.Ordinal)
                || item.Phase.Contains(".media.", StringComparison.Ordinal)
                || item.Phase.Contains(".restore.", StringComparison.Ordinal));

        private void AddMediaLayoutNotes(PerformanceEvent[] events)
        {
            PerformanceEvent? Mark(string phase, string outcome) =>
                Array.Find(events, item => item.Phase == phase && item.Outcome == outcome);

            PerformanceEvent[] UiEventsBetween(PerformanceEvent start, PerformanceEvent end) => events
                .Where(item => item.Thread == start.Thread && item.Sequence >= start.Sequence && item.Sequence <= end.Sequence).ToArray();

            const string cold = "benchmark.media.cold";
            if (Mark(cold, "click") is { } click && Mark(cold, "tile-visible") is { } visible)
            {
                var realizations = UiEventsBetween(click, visible)
                    .Where(item => item.Phase == "media.grid.container.realize" && item.Outcome == "end").ToArray();
                PerformanceEvent? clickReturned = Mark(cold, "click-returned");
                _notes["mediaColdGrid"] = new
                {
                    realizationsBeforeFirstTile = realizations.Length,
                    realizationsDuringClick = clickReturned == null ? (int?)null
                        : realizations.Count(item => item.Sequence <= clickReturned.Sequence),
                    realizedIndices = realizations.Select(item => item.Revision).ToArray()
                };
            }

            const string restore = "benchmark.media.restore";
            if (Mark(restore, "restore-request") is { } request && Mark(restore, "input-dispatched") is { } input)
            {
                var beforeInput = UiEventsBetween(request, input);
                _notes["mediaRestoreBeforeInput"] = new
                {
                    windowLayoutPasses = beforeInput.Count(item => item.Phase == restore && item.Outcome == "window-layout-updated"),
                    phases = beforeInput.Where(item => item.Outcome == "end")
                        .GroupBy(item => item.Phase, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, SummarizePhase, StringComparer.Ordinal)
                };
            }
        }

        internal void Write(MediaScaleTier tier, MediaScaleFixtureSummary? fixture, double seedMilliseconds)
        {
            if (tier == MediaScaleTier.R25)
            {
                StepResult[] measured = _steps.Where(step => step.UiMaxGapMs.HasValue && !step.Phase.StartsWith("1 ", StringComparison.Ordinal)).ToArray();
                _notes["maxUiGapMs"] = measured.Max(step => step.UiMaxGapMs);
                _notes["maxUiLagMs"] = measured.Max(step => step.UiMaxLagMs);
                _notes["uiGapTargetMet"] = Budget("uiGap", measured.All(UiGapTargetMet));
                StepResult coldArchiveIndex = measured.Single(step => step.Step == "background build without snapshot");
                _notes["archiveIndexColdUiGapTargetMet"] = Budget("archiveIndexColdUiGap", UiGapTargetMet(coldArchiveIndex));
            }
            string[] budgetFailures = _budgets.Where(budget => !budget.Value).Select(budget => budget.Key).ToArray();
            if (tier == MediaScaleTier.R25) _notes["budgetStatus"] = budgetFailures.Length == 0 ? "met" : "exceeded";
            PerformanceSnapshot trace = _run.Snapshot();
            if (tier == MediaScaleTier.R25) AddMediaLayoutNotes(trace.Events);
            TimingMark[]? timingMarks = tier == MediaScaleTier.R25
                ? trace.Events.Where(IsMediaTimingMark).Select(item => new TimingMark(item.Phase, item.Outcome,
                    Stopwatch.GetElapsedTime(trace.StartedAt, item.Timestamp).TotalMilliseconds, item.Thread,
                    item.Request, item.Revision, item.Epoch, item.Value)).ToArray()
                : null;
            Window? mainWindow = (Application.Current?.ApplicationLifetime as
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            object report = new
            {
                benchmark = "media-scale", tier = tier.Name, at = DateTimeOffset.UtcNow, loadAverageAtStart = _loadAtStart, loadAverageAtEnd = LoadAverage(),
                processors = Environment.ProcessorCount, runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
                configuration = typeof(App).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
                serverGc = System.Runtime.GCSettings.IsServerGC, renderScaling = mainWindow?.RenderScaling,
                geometry = mainWindow == null ? null : Program.MeasurementGeometry(mainWindow), sourceHash = trace.SourceHash,
                peakResettable = _peakResettable, seedMs = seedMilliseconds, fixture, notes = _notes, probe = _probe.Summarize(),
                probeIntervalMs = _probeIntervalMs, stepPingCapacity = _stepPingCapacity, diagnosticsCapacity = _diagnosticsCapacity,
                budgets = _budgets, budgetFailures, budgetsMet = budgetFailures.Length == 0,
                diagnosticsDropped = trace.Dropped, timingOriginTimestamp = trace.StartedAt,
                timingFrequency = trace.Frequency, timingMarks, steps = _steps
            };
            string json = JsonSerializer.Serialize(report);
            Console.WriteLine("MEDIA_SCALE_BENCHMARK " + json);
            if (_budgets.Count != 0)
                Console.WriteLine("MEDIA_SCALE_BUDGETS " + JsonSerializer.Serialize(new { budgetsMet = budgetFailures.Length == 0, budgetFailures }));
            string markdown = Markdown(tier, fixture, seedMilliseconds, timingMarks);
            Console.WriteLine(markdown);
            if (Environment.GetEnvironmentVariable("MEOWCHAN_MEDIA_SCALE_REPORT") is { Length: > 0 } target)
            {
                Directory.CreateDirectory(target);
                File.WriteAllText(Path.Combine(target, "media-scale-" + tier.Name + ".json"),
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
                File.WriteAllText(Path.Combine(target, "media-scale-" + tier.Name + ".md"), markdown);
            }
        }

        private static bool UiGapTargetMet(StepResult step) => step.PingsDropped == 0 && step.UiMaxGapMs <= UiGapBudgetMs;

        private string Markdown(MediaScaleTier tier, MediaScaleFixtureSummary? fixture, double seedMilliseconds, TimingMark[]? timingMarks)
        {
            static string F(double? value) => value is { } number ? number.ToString("0", CultureInfo.InvariantCulture) : "–";
            StringBuilder text = new();
            text.AppendLine($"## media-scale {tier.Name}: {tier.Threads} threads, {tier.Media} media, {tier.Tags} private tags (audit: {tier.RequestedTags}; store limit {MeowChan.Tags.PrivateTagStore.MaximumTags}), {tier.BooruPosts} Danbooru posts");
            text.AppendLine();
            if (_notes.TryGetValue("downloadsIdleCpuComparison", out object? comparison))
                text.AppendLine("Downloads idle CPU (% of one core): " + JsonSerializer.Serialize(comparison));
            if (_budgets.Count != 0)
                text.AppendLine("Budget findings: " + string.Join(", ", _budgets.Select(budget => $"{budget.Key} {(budget.Value ? "met" : "missed")}")));
            text.AppendLine();
            text.AppendLine($"Load average start/end: {_loadAtStart} / {LoadAverage()}; {Environment.ProcessorCount} CPUs; seed {F(seedMilliseconds)} ms; "
                + $"private-tags.json {(fixture?.PrivateTagFileBytes ?? 0) / 1048576.0:0.0} MiB; booru-catalog.json {(fixture?.BooruCatalogBytes ?? 0) / 1048576.0:0.0} MiB.");
            text.AppendLine();
            if (tier == MediaScaleTier.R25)
            {
                text.AppendLine($"R25 budget status **{_notes["budgetStatus"]}**.");
                text.AppendLine();
            }
            text.AppendLine("| Phase | Step | Wall ms | Sync UI ms | UI max gap ms | UI p95 lag ms | RSS MiB | Peak MiB | Gen2 | Alloc MiB | Details |");
            text.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach (StepResult step in _steps)
            {
                text.AppendLine($"| {step.Phase} | {step.Step} | {F(step.WallMs)} | {F(step.SyncMs)} | {F(step.UiMaxGapMs)} | {F(step.UiP95LagMs)} | "
                    + $"{F(step.RssMiB)} | {F(step.PeakRssMiB)} | {step.Gen2} | {F(step.AllocatedMiB)} | {JsonSerializer.Serialize(step.Details).Replace("|", "/")} |");
            }
            foreach (StepResult step in _steps.Where(step => step.Step.StartsWith("warm Downloads idle", StringComparison.Ordinal)))
            {
                text.AppendLine();
                foreach (string phase in new[] { ArchiveIndexSession.ReconciliationPhase, ArchiveIndexSession.ManifestCheckPhase })
                    if (step.Diagnostics.TryGetValue(phase, out DiagnosticSummary? summary))
                        text.AppendLine($"- {step.Step}, {phase} — {summary.Count} passes, {summary.TotalMs:0.000} ms elapsed, "
                            + $"{summary.CpuMs?.ToString("0.000", CultureInfo.InvariantCulture) ?? "–"} ms CPU in {summary.CpuSamples} samples.");
            }
            if (timingMarks is { Length: > 0 })
            {
                text.AppendLine();
                text.AppendLine("R25 timing marks, in ms from the diagnostic run start. The JSON includes product phase values and correlation IDs.");
                text.AppendLine();
                foreach (TimingMark mark in timingMarks.Where(mark => mark.Phase.StartsWith("benchmark.", StringComparison.Ordinal)))
                    text.AppendLine($"- {F(mark.OffsetMs)} ms, {mark.Phase}, {mark.Outcome}");
            }
            text.AppendLine();
            text.AppendLine($"Peak RSS whole run: {F(_peakMiB)} MiB (before the benchmark, incl. seed: {_notes.GetValueOrDefault("peakRssBeforeBenchmarkMiB")}).");
            return text.ToString();
        }

        public void Dispose()
        {
            _probe.Dispose();
            _run.Dispose();
        }
    }
}
