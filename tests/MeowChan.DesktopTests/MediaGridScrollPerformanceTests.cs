using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaGridScrollPerformanceTests(ITestOutputHelper output)
{
    private const int TileCount = 2_000;
    private const int ScrollSteps = 50;
    private const int WarmupSteps = 8;
    private const int MaxRealizedTiles = 120;
    private static readonly TimeSpan MeasurementDeadline = TimeSpan.FromMinutes(2);
    // One 60 Hz frame on desktop. Headless measures layout and dispatcher work separately from Skia.
    internal const double NativeStepP95Milliseconds = 16;
    private const double HeadlessAppStepP95Milliseconds = 33;
    private const double ArchiveListAppStepP95Milliseconds = HeadlessAppStepP95Milliseconds;
    private const double LoadingMediaAppStepP95Milliseconds = HeadlessAppStepP95Milliseconds;
    private const double MediaMeasureP95Milliseconds = 8;
    // Managed UI-thread bytes, averaged over the scroll. Skia pixel buffers and worker allocations are separate.
    private const long MaxMeanBytesPerStep = 512 * 1024;
    // A compact row must not rebuild the hidden file-line star or relabel on every viewport entry.
    private const long ArchiveListMaxMeanBindBytesPerStep = 16 * 1024;

    [Fact]
    public void MediaGridKeepsScrollWorkWithinViewportBudget() => Run(() => MeasureGrid(warmCache: false));

    [Fact]
    public void MediaGridReusesDecodedThumbnailsWithinViewportBudget() => Run(() => MeasureGrid(warmCache: true));

    [Fact]
    public void KeepingTheViewAfterTheLastRemovalUnmountsEveryTile() => Run(() =>
    {
        var rows = Enumerable.Range(0, 5).Select(index => CreateRow(index, null)).ToArray();
        MediaPage page = new(_ => throw new InvalidOperationException("The fixture uses synthetic rows.")) { IsAvailable = true };
        ListBox grid = page.Grid;
        grid.ItemsSource = rows;
        Window window = new() { Content = page, Width = 960, Height = 920 };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
            Assert.NotEmpty(grid.GetRealizedContainers());
            panel.BeginKeepViewSwap(rows.Length);
            grid.ItemsSource = Array.Empty<MediaLibraryTileRow>();
            panel.EndKeepViewSwap();
            ContextGestures.Settle(window);
            Assert.Empty(grid.GetRealizedContainers());
            Assert.Equal((0, 0), panel.MediaContainerCounts);
            Assert.Empty(grid.GetVisualDescendants().OfType<MediaLibraryTileView>());
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void MediaGridRebindsMountedTilesAcrossDisjointViewports() => Run(() =>
    {
        MediaLibraryTileRow[] rows = Enumerable.Range(0, TileCount).Select(index => CreateRow(index, null)).ToArray();
        MediaPage page = new(_ => throw new InvalidOperationException("The scroll fixture uses synthetic rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        ListBox grid = page.Grid;
        grid.ItemsSource = rows;
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            grid.AutoScrollToSelectedItem = false;
            grid.SelectedIndex = 0;
            const int first = TileCount / 3, second = 2 * TileCount / 3;
            grid.ScrollIntoView(first);
            window.UpdateLayout();
            MediaLibraryTileView[] mounted = grid.GetRealizedContainers()
                .OfType<ListBoxItem>().Select(item => Assert.IsType<MediaLibraryTileView>(item.Presenter?.Child)).ToArray();
            Assert.NotEmpty(mounted);
            int detached = 0;
            foreach (MediaLibraryTileView tile in mounted) tile.DetachedFromVisualTree += (_, _) => detached++;

            grid.ScrollIntoView(second);
            window.UpdateLayout();

            Assert.Null(grid.ContainerFromIndex(first));
            Assert.Equal(0, grid.SelectedIndex);
            ListBoxItem target = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(second));
            Assert.False(target.IsSelected);
            Assert.Same(rows[second], target.DataContext);
            Assert.Contains(mounted, tile => tile.DataContext is MediaLibraryTileRow row && row.Index >= second - MaxRealizedTiles);
            Assert.Equal(0, detached);
        }
        finally
        {
            try { page.EndLifetime(); }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void MediaGridReleasesRetainedAndLatePreviewsAcrossVisibilityAndReset() => Run(() =>
    {
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        int started = 0, cancelled = 0;
        TaskCompletionSource<CancellationToken> firstDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Bitmap?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaLibraryTileRow[] rows = Enumerable.Range(0, TileCount).Select(index => CreateRow(index, null)).ToArray();
        MediaPage page = new(_ => throw new InvalidOperationException("The scroll fixture uses synthetic rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = async (_, token) =>
            {
                if (Interlocked.Increment(ref started) != 1) return MakeBitmap();
                using CancellationTokenRegistration registration = token.Register(() => Interlocked.Increment(ref cancelled));
                firstDecode.SetResult(token);
                return await late.Task;
            }
        };
        ContentControl host = new() { Content = page };
        Window window = new() { Width = 1280, Height = 800, Content = host, ShowInTaskbar = false };
        ListBox grid = page.Grid;
        grid.ItemsSource = rows;
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return firstDecode.Task.IsCompletedSuccessfully && Volatile.Read(ref started) > 1 && ShownContainers().Any();
            }, "some synthetic thumbnails to be visible while the first decode is pending");
            CancellationToken firstToken = BooruComponentDispatcher.Wait(firstDecode.Task);
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
            ScrollViewer scroll = ScrollOf(grid);
            ListBoxItem focused = ShownContainers().First();
            MediaLibraryTileView tile = Assert.IsType<MediaLibraryTileView>(focused.Presenter?.Child);
            object? boundRow = tile.DataContext;
            Assert.True(focused.Focus());
            int selected = grid.SelectedIndex;
            ScrollAndLayout(window, scroll, panel.ItemHeight * 150);
            Assert.True(focused.IsKeyboardFocusWithin);
            Assert.Same(boundRow, tile.DataContext);
            Assert.False(tile.HasThumbnail);
            Assert.Equal(selected, grid.SelectedIndex);
            Assert.InRange(panel.MediaContainerCounts.Spare, 0, panel.Columns);
            Log("jump", panel);

            BooruReviewTestPlatform.Resize(window, 960);
            window.SetRenderScaling(1.5);
            Render(window);
            Assert.InRange(panel.MediaContainerCounts.Spare, 0, panel.Columns);
            Log("resize", panel);

            host.IsVisible = false;
            Assert.Equal(0, panel.MediaContainerCounts.Spare);
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.MediaGrid).Leases);
            // CancelAsync must cancel the token immediately. Its worker callback must finish before the late result.
            Assert.True(firstToken.IsCancellationRequested);
            BooruComponentDispatcher.WaitUntil(() => Volatile.Read(ref cancelled) > 0, "the cancelled decoder's callback");
            Assert.Equal(1, Volatile.Read(ref cancelled));
            Log("page hidden", panel);

            grid.ItemsSource = Enumerable.Range(0, TileCount).Select(index => CreateRow(index, null)).ToArray();
            Assert.Equal(0, panel.MediaContainerCounts.Bound);
            Assert.InRange(panel.MediaContainerCounts.Spare, 0, panel.Columns);
            late.SetResult(MakeBitmap());
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads <= pendingBefore,
                "recycled thumbnail jobs to retire");
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.MediaGrid).Leases);
            Log("reset, late decode drained", panel);

            host.IsVisible = true;
            WaitForPictures(window, "restored page after reset");
            grid.AutoScrollToSelectedItem = false;
            grid.SelectedIndex = 0;
            double offset = ScrollOf(grid).Offset.Y;
            window.Hide();
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.MediaGrid).Leases);
            Assert.Equal(0, panel.MediaContainerCounts.Spare);
            Log("tray", panel);
            window.Show();
            WaitForPictures(window, "restored page after tray");
            Assert.Equal(0, grid.SelectedIndex);
            Assert.InRange(Math.Abs(ScrollOf(grid).Offset.Y - offset), 0, panel.ItemHeight);

            window.WindowState = WindowState.Minimized;
            Assert.Equal(0, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.MediaGrid).Leases);
            Log("minimized", panel);
            window.WindowState = WindowState.Normal;
            WaitForPictures(window, "restored page after minimize");
        }
        finally
        {
            late.TrySetResult(null);
            try { page.EndLifetime(); }
            finally { window.Close(); }
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads <= pendingBefore,
                "all thumbnail jobs to retire");
        }

        IEnumerable<ListBoxItem> ShownContainers() => grid.GetRealizedContainers().OfType<ListBoxItem>()
            .Where(item => item.Presenter?.Child is MediaLibraryTileView { HasThumbnail: true });

        void WaitForPictures(Window target, string phase)
        {
            BooruComponentDispatcher.WaitUntil(() =>
            {
                target.UpdateLayout();
                return ShownContainers().Any();
            }, phase);
        }

        void Log(string phase, MediaTilePanel panel)
        {
            var (bound, spare) = panel.MediaContainerCounts;
            PreviewMemorySnapshot usage = PreviewMemorySnapshot.Capture();
            var owner = usage.Owners.Single(item => item.Owner == PreviewOwner.MediaGrid);
            output.WriteLine($"{phase}: bound={bound} spare={spare} requests={started} cancelled={cancelled} active={owner.PreviewBytes} "
                + $"warm={usage.Thumbnails.Warm} evictedActive={usage.Thumbnails.EvictedActive} leases={owner.Leases} "
                + $"decode={usage.DecodeBytes} imageInput={usage.OriginalInputBytes} posterInput={usage.PosterInputBytes}");
        }

        static Bitmap MakeBitmap() => new WriteableBitmap(new PixelSize(128, 96), new Vector(96, 96));
    });

    [Fact]
    public void ArchiveListKeepsScrollWorkWithinViewportBudget() => Run(() =>
    {
        ArchivePage page = new() { ArchiveLayoutPreference = "List" };
        ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
        list.ItemsSource = Enumerable.Range(0, TileCount).Select(index =>
        {
            string id = index.ToString(CultureInfo.InvariantCulture);
            return new ArchiveThreadRow(new ArchiveThreadSummary(new ResourceId("offline", "archive", id),
                "https://offline.invalid/" + id, "Thread " + id, string.Empty,
                ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 1))
            {
                PreviewText = "Archived excerpt " + id,
                PreviewAttachment = new ArchiveAttachmentRow(new CapturedAttachment(1, id, OriginalFileName: id + ".png"))
                { Compact = true, KnownAspect = 1, LoadThumbnail = PendingBitmapAsync }
            };
        }).ToArray();
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            ScrollViewer scroll = ScrollOf(list);
            Control first = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            Dictionary<ArchiveFavoriteButton, object?> starsBefore = list.GetVisualDescendants()
                .OfType<ArchiveFavoriteButton>()
                .ToDictionary(star => star, star => star.Content);
            Assert.NotEmpty(starsBefore);
            ScrollResult result = MeasureList("Archive list", window, list, scroll, Math.Max(1, first.Bounds.Height / 2),
                appBudgetMs: ArchiveListAppStepP95Milliseconds);
            Assert.True(result.ThumbnailRequests > 0);
            Assert.InRange(result.MeanBindBytes, 0, ArchiveListMaxMeanBindBytesPerStep);
            CheckMountedRebind(window, list, scroll);
            foreach ((ArchiveFavoriteButton star, object? content) in starsBefore)
            {
                Assert.False(star.IsVisible);
                Assert.Same(content, star.Content);
            }
        }
        finally
        {
            try { page.EndLifetime(); }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void ArchiveListReusesCachedThumbnailsWithoutStartingLoads() => Run(() =>
    {
        ArchivePage page = new() { ArchiveLayoutPreference = "List" };
        ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
        int loads = 0;
        list.ItemsSource = Enumerable.Range(0, TileCount).Select(index =>
        {
            string id = index.ToString(CultureInfo.InvariantCulture);
            return new ArchiveThreadRow(new ArchiveThreadSummary(new ResourceId("offline", "archive", id),
                "https://offline.invalid/" + id, "Thread " + id, string.Empty,
                ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 1))
            {
                PreviewText = "Archived excerpt " + id,
                PreviewAttachment = new ArchiveAttachmentRow(new CapturedAttachment(1, id, OriginalFileName: id + ".png"))
                {
                    Compact = true,
                    KnownAspect = 1,
                    TryGetCachedSized = (_, _) => new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96)),
                    LoadSized = (_, _, _) => { Interlocked.Increment(ref loads); return Task.FromResult<Bitmap?>(null); }
                }
            };
        }).ToArray();
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            ScrollViewer scroll = ScrollOf(list);
            Control first = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            ScrollResult result = MeasureList("Archive list (warm preview cache)", window, list, scroll,
                Math.Max(1, first.Bounds.Height / 2), appBudgetMs: HeadlessAppStepP95Milliseconds);
            Assert.InRange(result.MeanBindBytes, 0, ArchiveListMaxMeanBindBytesPerStep);
            Assert.True(result.CacheHits > 0);
            Assert.Equal(0, result.ThumbnailRequests);
            Assert.Equal(0, loads);
        }
        finally
        {
            try { page.EndLifetime(); }
            finally { window.Close(); }
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArchiveListFitsPortraitAndLandscapePreviewsInsideDensityAwareRows(bool portrait) => Run(() =>
    {
        ArchivePage page = new() { ArchiveLayoutPreference = "List" };
        ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
        List<PixelSize> requests = new();
        ArchiveAttachmentRow attachment = new(new CapturedAttachment(1, "file", OriginalFileName: "opening.png"))
        {
            Compact = true,
            LoadSized = (width, height, _) =>
            {
                requests.Add(new PixelSize(width, height));
                PixelSize decoded = portrait ? new(width / 2, height) : new(width, height / 2);
                return Task.FromResult<Bitmap?>(new WriteableBitmap(decoded, new Vector(96, 96)));
            }
        };
        ArchiveThreadRow picture = Row("1") with { PreviewAttachment = attachment, PreviewText = "Opening post excerpt" };
        list.ItemsSource = new[] { picture, Row("2") };
        Window window = new() { Width = 900, Height = 640, Content = page, ShowInTaskbar = false };
        window.SetRenderScaling(1.5);
        var resources = Assert.IsType<ResourceDictionary>(window.Resources);
        ResolvedDesignTokens normal = DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark);
        DesignTokenRuntime.WriteResources(resources, normal);
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return requests.Count > 0; }, "the thread-list preview");
            Grid card = Card(0);
            ArchiveAttachmentView preview = Assert.Single(card.GetVisualDescendants().OfType<ArchiveAttachmentView>());
            MediaFramePanel frame = Assert.Single(preview.GetVisualDescendants().OfType<MediaFramePanel>());
            StackPanel details = Assert.Single(card.Children.OfType<StackPanel>());
            Assert.Equal(new PixelSize(132, 132), Assert.Single(requests));
            Assert.Equal(new Size(88, 88), preview.Bounds.Size);
            Assert.Equal(portrait ? new Size(44, 88) : new Size(88, 44), frame.PictureSize);
            Assert.Equal(90, card.Bounds.Height);
            Assert.InRange(Math.Abs(details.Bounds.Center.Y - card.Bounds.Height / 2), 0, 1);
            Assert.Equal(attachment.FileLine, ToolTip.GetTip(preview.PreviewButton));
            Assert.DoesNotContain(preview.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == attachment.FileLine);
            Assert.False(Assert.Single(card.Children.OfType<ArchiveListPreviewPlaceholder>()).IsVisible);

            Grid cardWithoutMedia = Card(1);
            ArchiveListPreviewPlaceholder placeholder = Assert.Single(cardWithoutMedia.Children.OfType<ArchiveListPreviewPlaceholder>());
            StackPanel detailsWithoutMedia = Assert.Single(cardWithoutMedia.Children.OfType<StackPanel>());
            Assert.True(placeholder.IsEffectivelyVisible);
            Assert.False(placeholder.IsHitTestVisible);
            Assert.Equal(preview.Bounds.Size, placeholder.Bounds.Size);
            Assert.Equal(card.Bounds.Height, cardWithoutMedia.Bounds.Height);
            Assert.Equal(details.Bounds.X, detailsWithoutMedia.Bounds.X);

            double normalHeight = list.ContainerFromIndex(0)!.Bounds.Height;
            DesignTokenRuntime.WriteResources(resources, normal with { Layout = normal.Layout with { Preset = DensityPreset.Compact } });
            window.UpdateLayout();
            Assert.True(list.ContainerFromIndex(0)!.Bounds.Height < normalHeight);
            Assert.Equal(new Size(88, 88), preview.Bounds.Size);
            Assert.Single(requests);

            page.ArchiveThreadPreviewSizePreference = Config.ArchiveThreadPreviewSizeMinimum;
            BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return requests.Count == 2; }, "the resized thread-list preview");
            Assert.Equal(new PixelSize(96, 96), requests[1]);
            Assert.Equal(new Size(64, 64), preview.Bounds.Size);
            Assert.Equal(preview.Bounds.Size, placeholder.Bounds.Size);
            Assert.Equal(details.Bounds.X, detailsWithoutMedia.Bounds.X);
            Assert.True(card.Bounds.Height > preview.Bounds.Height);
            Assert.Equal(90, card.Bounds.Height);
            Assert.InRange(Math.Abs(details.Bounds.Center.Y - card.Bounds.Height / 2), 0, 1);

            window.SetRenderScaling(2);
            BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return requests.Count == 3; }, "the thread-list preview at 2x scaling");
            Assert.Equal(new PixelSize(128, 128), requests[2]);
            Assert.Equal(new Size(64, 64), preview.Bounds.Size);
            Assert.Equal(preview.Bounds.Size, placeholder.Bounds.Size);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        Grid Card(int index) => Assert.Single(list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Grid>(),
            grid => grid.Name == "ArchiveThreadCard");

        static ArchiveThreadRow Row(string id) => new(new ArchiveThreadSummary(new ResourceId("offline", "archive", id),
            "https://offline.invalid/" + id, "Thread " + id, string.Empty,
            ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 1));
    });

    [Fact]
    public void ArchiveReaderPostsKeepScrollWorkWithinViewportBudget() => Run(() =>
    {
        ResourceId id = new("offline", "archive", "100");
        CapturedPost[] posts = Enumerable.Range(0, TileCount).Select(index =>
            new CapturedPost((100 + index).ToString(CultureInfo.InvariantCulture), index, PostFieldPresence.All,
                Html: index % 4 == 0 ? $"Post {index} with a longer body<br>and a second line." : $"Post {index}")).ToArray();
        ArchivedThreadView thread = new(new ArchiveThreadSummary(id, "https://offline.invalid/100",
            "Reader scroll", string.Empty, ThreadSourceState.Archived, false, DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, posts.Length, 1), posts, decimalPostOrder: true);
        ArchivePage page = new(_ => throw new InvalidOperationException("The scroll fixture uses a prepared thread."),
            (_, _) => Task.CompletedTask, _ => { }) { IsReadable = true };
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(id, preparedThread: thread));
            BooruComponentDispatcher.Wait(page.MediaLoadTask);
            ListBox list = page.FindControl<ListBox>("ArchivePosts")!;
            window.UpdateLayout();
            Assert.Equal(TileCount, list.ItemCount);
            Control first = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            ScrollViewer scroll = ScrollOf(list);
            MeasureList("Archive reader posts", window, list, scroll, Math.Max(1, first.Bounds.Height / 2));
            CheckMountedRebind(window, list, scroll);
        }
        finally
        {
            try { page.EndLifetime(); }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void TaggingGridKeepsScrollWorkWithinViewportBudget() => TaggingPageSelectionTests.WithPage((page, window, _) =>
        WithBenchmarkSettings(() =>
        {
            page.RestoreViewMode(TaggingViewMode.Grid);
            window.UpdateLayout();
            ListBox list = page.ShownList;
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(list.ItemsPanelRoot);
            ScrollViewer scroll = ScrollOf(list);
            MeasureList("Tagging grid", window, list, scroll, panel.ItemHeight / 2);
            CheckMountedRebind(window, list, scroll);
        }), itemCount: 512, width: 1280);

    [Fact]
    public void MountedArchivePreviewReturnsPixelsOnHideResetAndLateCompletion() => Run(() =>
    {
        ArchivePage page = new() { ArchiveLayoutPreference = "List" };
        ListBox list = page.FindControl<ListBox>("ArchiveThreads")!;
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        string key = "archive-scroll-fixture-" + Guid.NewGuid().ToString("N");
        Bitmap bitmap = Assert.IsAssignableFrom<Bitmap>(BooruComponentDispatcher.Wait(MediaTileThumbnails.KeepAsync(key,
            () => Task.FromResult<Bitmap?>(new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96))))));
        TaskCompletionSource<Bitmap?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int leasesBefore = Leases();
        bool requested = false;
        try
        {
            list.ItemsSource = new[] { Row("100", _ => Task.FromResult(MediaTileThumbnails.Cache.TryAcquire(key))) };
            window.Show();
            WaitForLease();
            page.IsVisible = false;
            Assert.Equal(leasesBefore, Leases());
            page.IsVisible = true;
            WaitForLease();
            window.WindowState = WindowState.Minimized;
            Assert.Equal(leasesBefore, Leases());
            window.WindowState = WindowState.Normal;
            WaitForLease();
            window.Hide();
            Assert.Equal(leasesBefore, Leases());
            window.Show();
            WaitForLease();

            list.ItemsSource = new[] { Row("101", _ => { requested = true; return late.Task; }) };
            Assert.Equal(leasesBefore, Leases());
            BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return requested; }, "the replacement archive preview request");
            list.ItemsSource = null;
            late.SetResult(Assert.IsAssignableFrom<Bitmap>(MediaTileThumbnails.Cache.TryAcquire(key)));
            BooruComponentDispatcher.WaitUntil(() => MediaTileThumbnails.Cache.LeasesOf(bitmap) == 1, "the retired archive preview lease");
            Assert.Equal(leasesBefore, Leases());
        }
        finally
        {
            late.TrySetResult(null);
            try { page.EndLifetime(); }
            finally
            {
                window.Close();
                MediaTileThumbnails.Release(bitmap);
            }
        }

        static int Leases() => PreviewPixelBudget.Shared.Snapshot(PreviewOwner.ReaderInline).Leases;

        void WaitForLease() => BooruComponentDispatcher.WaitUntil(() =>
        {
            window.UpdateLayout();
            return Leases() == leasesBefore + 1;
        }, "the archive row's preview lease");

        static ArchiveThreadRow Row(string id, Func<CancellationToken, Task<Bitmap?>> load) =>
            new(new ArchiveThreadSummary(new ResourceId("offline", "archive", id),
                "https://offline.invalid/" + id, "Thread " + id, string.Empty, ThreadSourceState.Archived,
                false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 1, 1))
            {
                PreviewAttachment = new ArchiveAttachmentRow(new CapturedAttachment(1, id, OriginalFileName: id + ".png"))
                { Compact = true, KnownAspect = 1, LoadThumbnail = load }
            };
    });

    [Fact]
    public void MountedTaggingGridReturnsWarmPixelsOnResetAndWindowHide() => TaggingPageSelectionTests.WithPage((page, window, _) =>
    {
        var item = page.Rows[0].Item;
        string key = item.Sha256 + ":" + item.Length;
        Bitmap bitmap = Assert.IsAssignableFrom<Bitmap>(BooruComponentDispatcher.Wait(MediaTileThumbnails.KeepAsync(key,
            () => Task.FromResult<Bitmap?>(new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96))))));
        try
        {
            page.RestoreViewMode(TaggingViewMode.Grid);
            ListBox list = page.TileGrid;
            WaitForLease();
            TaggingThumbnail preview = list.GetVisualDescendants().OfType<TaggingThumbnail>().First(thumb => thumb.HasPicture);
            SlotImage image = Assert.IsType<SlotImage>(Assert.Single(preview.GetVisualDescendants().OfType<Image>()));
            var source = image.Source;
            Assert.Same(bitmap, image.Bitmap);
            Assert.Equal(preview.Bounds.Size, image.Bounds.Size);
            window.Hide();
            Assert.Equal(0, Leases());
            Assert.Null(image.Bitmap);
            Assert.Same(source, image.Source);
            window.Show();
            WaitForLease();
            window.WindowState = WindowState.Minimized;
            Assert.Equal(0, Leases());
            window.WindowState = WindowState.Normal;
            WaitForLease();
            list.ItemsSource = null;
            Assert.Equal(0, Leases());
            Assert.Equal(1, MediaTileThumbnails.Cache.LeasesOf(bitmap));
        }
        finally { MediaTileThumbnails.Release(bitmap); }

        static int Leases() => PreviewPixelBudget.Shared.Snapshot(PreviewOwner.TaggingGrid).Leases;

        void WaitForLease() => BooruComponentDispatcher.WaitUntil(() =>
        {
            window.UpdateLayout();
            return Leases() > 0;
        }, "the tagging grid's warm preview lease");
    }, itemCount: 12, width: 1280);

    [Fact]
    public void BooruGridKeepsScrollWorkWithinViewportBudget() => Run(() =>
    {
        int count = BooruSearchModel.PageSize;
        BooruUiHarness harness = new();
        harness.Serve(pages: 1, perPage: count);
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Grid, MediaTileSize.Medium);
        Window window = new() { Width = 950, Height = 800, Content = view, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(BooruTestSupport.SearchAsync(model.Search, "cat"));
            BooruComponentDispatcher.WaitUntil(() => view.TilePanel is { } tiles && tiles.Children.Count == count
                && tiles.GetVisualDescendants().OfType<Image>().Count(image => image.Source is Bitmap) >= count,
                "the full Booru page and its decoded previews");
            BooruTilePanel panel = view.TilePanel!;
            ScrollViewer scroll = Assert.IsAssignableFrom<ScrollViewer>(panel.FindAncestorOfType<ScrollViewer>());
            scroll.MaxHeight = 420;
            window.UpdateLayout();
            int requests = harness.Previews.Requests;
            int providerRequests = harness.ProviderRequests;
            ScrollResult result = MeasureScroll("Booru grid", window, scroll, count, 84,
                () => panel.Children.Count, bounce: true);
            Assert.Equal(count, result.PeakRealized);
            Assert.Equal(0, result.Templates);
            Assert.Equal(0, result.ThumbnailRequests);
            Assert.Equal(requests, harness.Previews.Requests);
            Assert.Equal(providerRequests, harness.ProviderRequests);
        }
        finally { window.Close(); }
    });

    private static void Run(Action measure) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        WithBenchmarkSettings(measure);
    }, timeout: MeasurementDeadline);

    private static void WithBenchmarkSettings(Action measure)
    {
        string language = Texts.Language;
        string? motion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? reduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        try
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", "on");
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
            measure();
        }
        finally
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", motion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", reduced);
            Texts.SetLanguage(language);
        }
    }

    private void MeasureGrid(bool warmCache)
    {
        int pendingBefore = MediaLibraryTileView.PendingThumbnailLoads;
        string? sha256 = warmCache ? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N") : null;
        MediaLibraryTileRow[] rows = Enumerable.Range(0, TileCount).Select(index => CreateRow(index, sha256)).ToArray();
        Bitmap? cached = warmCache ? BooruComponentDispatcher.Wait(MediaTileThumbnails.KeepAsync(
            MediaLibraryGrouping.ByteKey(rows[0].Entry), () => Task.FromResult<Bitmap?>(new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96))))) : null;
        int decoderCalls = 0;
        long cancelledBefore = MediaLibraryTileView.CancelledThumbnailLoads;
        long completedBefore = MediaLibraryTileView.CompletedThumbnailLoads;
        long failedBefore = MediaLibraryTileView.FailedThumbnailLoads;
        long cancelledPostsBefore = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts;
        long completedPostsBefore = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts;
        MediaPage page = new(_ => throw new InvalidOperationException("The scroll fixture uses synthetic rows."))
        {
            IsAvailable = true,
            TileThumbnailDecoder = async (_, token) =>
            {
                // Keep the real loading presentation in flight and let scrolling cancel it.
                // The time budget covers the UI, independent of disk and decoder speed.
                Interlocked.Increment(ref decoderCalls);
                return await PendingBitmapAsync(token);
            }
        };
        ListBox grid = page.Grid;
        grid.ItemsSource = rows;
        Window window = new() { Width = 1280, Height = 800, Content = page, ShowInTaskbar = false };
        try
        {
            window.Show();
            BooruComponentDispatcher.WaitUntil(() =>
            {
                window.UpdateLayout();
                return warmCache
                    ? grid.GetVisualDescendants().OfType<MediaLibraryTileView>().Any(tile => tile.ThumbnailWasCached)
                    : MediaLibraryTileView.PendingThumbnailLoads > pendingBefore;
            }, "the first visible tiles to enter the thumbnail load path");
            Assert.Equal(TileCount, grid.ItemCount);
            MediaTilePanel panel = Assert.IsType<MediaTilePanel>(grid.ItemsPanelRoot);
            int peakBound = 0, peakSpare = 0;
            long peakActive = 0, peakWarm = 0, peakEvicted = 0, peakDecode = 0, peakInput = 0;
            ScrollResult result = MeasureList(warmCache ? "Media grid (warm)" : "Media grid (loading)",
                window, grid, ScrollOf(grid), panel.ItemHeight / 2,
                appBudgetMs: warmCache ? HeadlessAppStepP95Milliseconds : LoadingMediaAppStepP95Milliseconds, afterStep: () =>
                {
                    var (bound, spare) = panel.MediaContainerCounts;
                    Assert.InRange(bound, 1, panel.RealizationBudget);
                    peakBound = Math.Max(peakBound, bound);
                    peakSpare = Math.Max(peakSpare, spare);
                    var usage = MediaTileThumbnails.Cache.Usage;
                    peakActive = Math.Max(peakActive, usage.Active);
                    peakWarm = Math.Max(peakWarm, usage.Warm);
                    peakEvicted = Math.Max(peakEvicted, usage.EvictedActive);
                    peakDecode = Math.Max(peakDecode, PixelDecodeAdmission.Shared.BytesInUse);
                    peakInput = Math.Max(peakInput, GalleryImageDecoder.BackgroundOriginals.BytesInUse);
                });
            output.WriteLine($"Media peak bound={peakBound} spare={peakSpare} uniqueActive={peakActive} "
                + $"warm={peakWarm} evictedActive={peakEvicted} decode={peakDecode} input={peakInput}");
            Assert.InRange(peakSpare, 0, panel.Columns);
            Assert.InRange(result.MeasureP95, 0, MediaMeasureP95Milliseconds);
            if (!warmCache)
            {
                BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.CancelledThumbnailLoads > cancelledBefore,
                    "cancelled scroll thumbnail loads to retire off the UI thread");
            }
            long cancelledLoads = MediaLibraryTileView.CancelledThumbnailLoads - cancelledBefore;
            long completedLoads = MediaLibraryTileView.CompletedThumbnailLoads - completedBefore;
            long failedLoads = MediaLibraryTileView.FailedThumbnailLoads - failedBefore;
            long cancelledDispatcherPosts = MediaLibraryTileView.CancelledThumbnailLoadDispatcherPosts - cancelledPostsBefore;
            long completedDispatcherPosts = MediaLibraryTileView.CompletedThumbnailLoadDispatcherPosts - completedPostsBefore;
            output.WriteLine($"Thumbnail loads cancelled={cancelledLoads} (uiPosts={cancelledDispatcherPosts}), "
                + $"completed={completedLoads}, failed={failedLoads} (uiPosts={completedDispatcherPosts})");
            // Cancelled loads must retire off-UI with zero dispatcher posts; completed loads are counted separately.
            Assert.Equal(0, cancelledDispatcherPosts);
            Assert.InRange(completedDispatcherPosts, 0, completedLoads + failedLoads);
            if (!warmCache) Assert.True(cancelledLoads > 0);
            if (warmCache)
            {
                Assert.True(result.CacheHits > 0);
                Assert.Equal(0, result.ThumbnailRequests);
                Assert.Equal(0, decoderCalls);
            }
        }
        finally
        {
            try { page.EndLifetime(); }
            finally
            {
                window.Close();
                if (cached is not null) MediaTileThumbnails.Release(cached);
            }
            BooruComponentDispatcher.WaitUntil(() => MediaLibraryTileView.PendingThumbnailLoads <= pendingBefore,
                "the scroll fixture's cancelled preview loads to release their slots");
        }
    }

    private static void CheckMountedRebind(Window window, ListBox list, ScrollViewer scroll)
    {
        Dictionary<Control, Control> mounted = list.GetRealizedContainers().OfType<ListBoxItem>()
            .ToDictionary(item => (Control)item, item => Assert.IsAssignableFrom<Control>(item.Presenter?.Child));
        ScrollAndLayout(window, scroll, scroll.Extent.Height - scroll.Viewport.Height);
        Assert.Contains(list.GetRealizedContainers().OfType<ListBoxItem>(), item =>
            mounted.TryGetValue(item, out Control? content) && ReferenceEquals(content, item.Presenter?.Child)
            && ReferenceEquals(content.DataContext, list.ItemFromContainer(item)));
        Assert.True(scroll.Offset.Y > scroll.Viewport.Height);
    }

    private static async Task<Bitmap?> PendingBitmapAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return null;
    }

    private static ScrollViewer ScrollOf(ListBox list) =>
        Assert.IsAssignableFrom<ScrollViewer>(list.ItemsPanelRoot?.FindAncestorOfType<ScrollViewer>());

    private ScrollResult MeasureList(string surface, Window window, ListBox list, ScrollViewer scroll, double distance,
        Action? afterStep = null, double appBudgetMs = HeadlessAppStepP95Milliseconds)
    {
        ScrollResult result = MeasureScroll(surface, window, scroll, list.ItemCount, distance,
            () => list.GetRealizedContainers().Count(), afterStep: afterStep, appBudgetMs: appBudgetMs);
        Assert.Null(list.ContainerFromIndex(0));
        Assert.InRange(result.PeakRealized, 1, MaxRealizedTiles);
        // A warm pool may grow by a row or two when interior overscan reaches full size.
        Assert.InRange(result.Templates, 0, result.PeakRealized);
        return result;
    }

    private ScrollResult MeasureScroll(string surface, Window window, ScrollViewer scroll, int itemCount,
        double distance, Func<int> realizedCount, bool bounce = false, Action? afterStep = null,
        double appBudgetMs = HeadlessAppStepP95Milliseconds)
    {
        double max = scroll.Extent.Height - scroll.Viewport.Height;
        Assert.True(max > (bounce ? 0 : ScrollSteps * distance));
        int leg = bounce ? Math.Max(1, (int)Math.Ceiling(max / distance)) : ScrollSteps;
        double Target(int step)
        {
            if (!bounce) return step * distance;
            int position = step % (2 * leg);
            return Math.Min(position, 2 * leg - position) * (max / leg);
        }

        for (int step = 1; step <= WarmupSteps; step++) ScrollAndLayout(window, scroll, Target(step));
        ScrollAndLayout(window, scroll, 0);
        using (WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame()))
            Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0);

        ScrollSample[] samples = new ScrollSample[ScrollSteps];
        ScrollWorkProbe.Sample[,] phases = new ScrollWorkProbe.Sample[ScrollSteps, (int)ScrollWorkProbe.Phase.Count];
        int layoutPasses = 0;
        int peakRealized = 0;
        window.LayoutUpdated += CountLayout;
        try
        {
            for (int step = 0; step < samples.Length; step++)
            {
                double target = Target(step + 1);
                double previous = scroll.Offset.Y;
                using ScrollWorkProbe probe = new();
                long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                scroll.Offset = new Vector(0, target);
                window.UpdateLayout();
                long layoutEnd = Stopwatch.GetTimestamp();
                (double dispatcherMs, double tickMs) = Render(window);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
                samples[step] = new(Stopwatch.GetElapsedTime(start, layoutEnd).TotalMilliseconds,
                    dispatcherMs, tickMs, bytes);
                for (int phase = 0; phase < phases.GetLength(1); phase++)
                    phases[step, phase] = probe[(ScrollWorkProbe.Phase)phase];

                bool forward = target > Target(step);
                Assert.True(forward ? scroll.Offset.Y > previous : scroll.Offset.Y < previous,
                    $"{surface} did not scroll toward {target:F1} at step {step + 1} (actual {scroll.Offset.Y:F1}).");
                peakRealized = Math.Max(peakRealized, realizedCount());
                afterStep?.Invoke();
            }
        }
        finally { window.LayoutUpdated -= CountLayout; }

        double appP95 = P95(samples.Select(sample => sample.AppMs));
        double meanBytes = samples.Average(sample => sample.Bytes);
        double meanLayoutMs = samples.Average(sample => sample.LayoutMs);
        double layoutP95 = P95(samples.Select(sample => sample.LayoutMs));
        output.WriteLine(FormattableString.Invariant($"{surface}: {itemCount} items / {ScrollSteps} steps"));
        output.WriteLine(FormattableString.Invariant($"Layout mean/p95 {meanLayoutMs:F2}/{layoutP95:F2} ms, notifications {layoutPasses}"));
        output.WriteLine(FormattableString.Invariant($"Render timer p95 {P95(samples.Select(sample => sample.TickMs)):F2} ms, dispatcher + trailing layout p95 {P95(samples.Select(sample => sample.DispatcherMs)):F2} ms"));
        int[] calls = new int[phases.GetLength(1)];
        double measureP95 = 0, meanBindBytes = 0;
        for (int phase = 0; phase < phases.GetLength(1); phase++)
        {
            ScrollWorkProbe.Sample[] values = Enumerable.Range(0, ScrollSteps).Select(step => phases[step, phase]).ToArray();
            calls[phase] = values.Sum(value => value.Calls);
            double phaseP95 = P95(values.Select(value => value.Milliseconds));
            if (phase == (int)ScrollWorkProbe.Phase.Measure) measureP95 = phaseP95;
            if (phase == (int)ScrollWorkProbe.Phase.Bind) meanBindBytes = values.Average(value => value.Bytes);
            output.WriteLine(FormattableString.Invariant($"{(ScrollWorkProbe.Phase)phase}: {calls[phase]} calls, inclusive p95 {phaseP95:F2} ms/step, mean {values.Average(value => value.Bytes):F0} UI bytes/step"));
        }
        double outsideMeasureP95 = P95(Enumerable.Range(0, ScrollSteps).Select(step =>
            Math.Max(0, samples[step].AppMs - phases[step, (int)ScrollWorkProbe.Phase.Measure].Milliseconds)));
        output.WriteLine(FormattableString.Invariant($"App work outside panel Measure p95 {outsideMeasureP95:F2} ms"));
        output.WriteLine(FormattableString.Invariant($"App work p95 {appP95:F2} ms (budget {appBudgetMs:F0} ms), mean UI bytes {meanBytes:F0}, peak realized {peakRealized}"));
        Assert.InRange(appP95, 0, appBudgetMs);
        Assert.InRange(meanBytes, 0, MaxMeanBytesPerStep);
        return new(peakRealized, calls[(int)ScrollWorkProbe.Phase.Template],
            calls[(int)ScrollWorkProbe.Phase.ThumbnailRequest], calls[(int)ScrollWorkProbe.Phase.ThumbnailCacheHit], measureP95,
            meanBindBytes, meanBytes);

        void CountLayout(object? sender, EventArgs args) => layoutPasses++;
    }

    private static void ScrollAndLayout(Window window, ScrollViewer scroll, double offset)
    {
        scroll.Offset = new Vector(0, offset);
        window.UpdateLayout();
        Render(window);
    }

    private static (double DispatcherMs, double TickMs) Render(Window window)
    {
        long start = Stopwatch.GetTimestamp();
        Dispatcher.UIThread.RunJobs();
        long beforeTick = Stopwatch.GetTimestamp();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        long afterTick = Stopwatch.GetTimestamp();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return (Stopwatch.GetElapsedTime(start, beforeTick).TotalMilliseconds + Stopwatch.GetElapsedTime(afterTick).TotalMilliseconds,
            Stopwatch.GetElapsedTime(beforeTick, afterTick).TotalMilliseconds);
    }

    private static double P95(IEnumerable<double> samples) =>
        samples.Order().ElementAt((int)Math.Ceiling(ScrollSteps * .95) - 1);

    private static MediaLibraryTileRow CreateRow(int index, string? sha256)
    {
        string id = index.ToString(CultureInfo.InvariantCulture);
        MediaLibraryEntry entry = new(new ResourceId("offline", "media", "100"), "Scroll fixture", 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "100", 0, null, index, null,
            null, id, sha256, 1024, id, "original", $"media-{id}.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, false, false);
        return new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), index);
    }

    private readonly record struct ScrollResult(int PeakRealized, int Templates, int ThumbnailRequests, int CacheHits, double MeasureP95,
        double MeanBindBytes, double MeanTotalBytes);
    private readonly record struct ScrollSample(double LayoutMs, double DispatcherMs, double TickMs, long Bytes)
    {
        internal double AppMs => LayoutMs + DispatcherMs;
    }
}
