using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Storage;
using Ursa.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// Motion-aware, scroll-quiet Ursa 2.3.1 <see cref="Shimmer"/> loading skeletons for gallery and media tiles.
/// </summary>
[Collection("Avalonia global state")]
public sealed class TileLoadingSkeletonTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ScrollQuietDelayPreventsShimmerStartupForFastLoadsOrRecycledTiles() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(200) };
        Window window = new() { Width = 320, Height = 240, Content = skeleton, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);
            Assert.False(skeleton.IsHitTestVisible);

            // Fast load or rapid scroll out: static skeleton shows immediately, shimmer stays inactive until Delay elapses.
            skeleton.IsLoading = true;
            window.UpdateLayout();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);

            skeleton.IsLoading = false;
            window.UpdateLayout();
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);

            // Pumping past the original delay confirms the cancelled timer never activates Shimmer.
            DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(260);
            while (DateTime.UtcNow < until)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ShimmerActivatesAfterSettleDelayFollowsLiveMotionPolicyThemeAndDetach() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(20) };
        Window window = new() { Width = 320, Height = 240, Content = skeleton, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();

            skeleton.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "tile loading shimmer activation");
            Assert.True(Shimmer.GetIsActive(skeleton));
            Color? darkBase = Shimmer.GetBaseColor(skeleton);
            Color? darkHighlight = Shimmer.GetHighlightColor(skeleton);
            Assert.NotNull(darkBase);
            Assert.NotNull(darkHighlight);
            Assert.NotEqual(darkBase, darkHighlight);

            // Switching the Animations setting off stops Shimmer live while keeping the quiet static skeleton visible.
            MotionPolicy.SetSetting(MotionPolicy.Off);
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);
            Assert.False(Shimmer.GetIsActive(skeleton));

            // Re-enabling motion resumes on the quiet-period poll.
            MotionPolicy.SetSetting(MotionPolicy.On);
            Assert.False(skeleton.IsShimmerActive);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "tile loading shimmer resumes after motion is enabled");
            Assert.True(Shimmer.GetIsActive(skeleton));

            // Window-level motion-off class also suppresses Shimmer live.
            window.Classes.Add(MotionPolicy.OffClass);
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);

            window.Classes.Remove(MotionPolicy.OffClass);
            Assert.False(skeleton.IsShimmerActive);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "tile loading shimmer resumes after motion-off class is removed");

            // Theme changes update Shimmer's base and highlight colors from workspace tokens.
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(darkBase, Shimmer.GetBaseColor(skeleton));

            // Detaching from the visual tree (container recycled or hidden page) stops Shimmer immediately.
            window.Content = null;
            window.UpdateLayout();
            Assert.False(skeleton.IsShimmerActive);
            Assert.False(Shimmer.GetIsActive(skeleton));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ContinuedScrollingKeepsSlowLoadingTilesStaticUntilViewportRests() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(150) };
        Border tail = new() { Height = 4000 };
        StackPanel content = new() { Children = { skeleton, tail } };
        ScrollViewer viewer = new() { Content = content };
        Window window = new() { Width = 320, Height = 240, Content = viewer, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();
            skeleton.IsLoading = true;

            // Keep scrolling for well over the delay while the tile is still loading: it must never animate.
            DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(450);
            double offset = 0;
            while (DateTime.UtcNow < until)
            {
                offset += 3;
                viewer.Offset = new Avalonia.Vector(0, offset);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.False(skeleton.IsShimmerActive);
                Thread.Sleep(10);
            }
            Assert.True(skeleton.IsVisible);

            // Scroll rest: shimmer starts only after the quiet period.
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "shimmer after scroll rest");

            // A new extent at the same offset does not restart the quiet period.
            tail.Height += 100;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(offset, viewer.Offset.Y);
            Assert.True(skeleton.IsShimmerActive);

            // Scrolling again stops it immediately.
            viewer.Offset = new Avalonia.Vector(0, offset + 40);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(skeleton.IsShimmerActive);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void HidingParentViewStopsShimmerAndShowingRestartsAfterDelay() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(20) };
        Border parent = new() { Child = skeleton };
        Window window = new() { Width = 320, Height = 240, Content = parent, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();
            skeleton.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "shimmer activation");

            parent.IsVisible = false;
            BooruComponentDispatcher.WaitUntil(() => !skeleton.IsShimmerActive, "shimmer stops when parent hidden");

            parent.IsVisible = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsShimmerActive, "shimmer resumes when parent shown");
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("setting-off")]
    [InlineData("env-off")]
    [InlineData("window-class")]
    public void ReducedMotionKeepsSkeletonStaticWithoutActivatingShimmer(string reason) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(
            reason == "setting-off" ? MotionPolicy.Off : MotionPolicy.On,
            envMotion: reason == "env-off" ? "off" : null);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.Zero };
        Window window = new() { Width = 320, Height = 240, Content = skeleton, RequestedThemeVariant = ThemeVariant.Dark };
        if (reason == "window-class") window.Classes.Add(MotionPolicy.OffClass);
        try
        {
            window.Show();
            window.UpdateLayout();

            skeleton.IsLoading = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsShimmerActive);
            Assert.True(skeleton.IsMotionOff());
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ArchiveAndMediaTilesShowSkeletonOnlyDuringAsyncLoadAndNeverOnCacheHit() => BooruComponentDispatcher.Run(() =>
    {
        string savedLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        try
        {
            // 1. ArchiveMediaTileView: shows skeleton while decoder task is in flight, clears on arrival and on failure.
            ArchiveAssetRow archiveRow = CreateArchiveRow("still.png");
            TaskCompletionSource<Bitmap?> pendingDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ArchiveMediaTileView archiveTile = new()
            {
                ThumbnailDecoder = (_, _) => pendingDecode.Task,
                DataContext = archiveRow
            };
            archiveTile.LoadingSkeleton.Delay = TimeSpan.Zero;
            Window archiveWindow = new() { Width = 400, Height = 320, Content = new ListBoxItem { Content = archiveTile } };
            try
            {
                archiveWindow.Show();
                archiveWindow.UpdateLayout();
                BooruComponentDispatcher.WaitUntil(() => archiveTile.LoadingSkeleton.IsLoading, "archive tile async loading skeleton");
                Assert.True(archiveTile.LoadingSkeleton.IsVisible);
                Assert.True(archiveTile.LoadingSkeleton.IsShimmerActive);

                pendingDecode.SetResult(CreateTestBitmap());
                BooruComponentDispatcher.WaitUntil(() => archiveTile.HasThumbnail, "archive tile decoded bitmap");
                Assert.False(archiveTile.LoadingSkeleton.IsLoading);
                Assert.False(archiveTile.LoadingSkeleton.IsVisible);
                Assert.False(archiveTile.LoadingSkeleton.IsShimmerActive);

                // Switching to a failing row clears the loading skeleton once the failure settles.
                archiveTile.ThumbnailDecoder = (_, _) => Task.FromException<Bitmap?>(new IOException("unreadable"));
                archiveTile.DataContext = CreateArchiveRow("broken.png");
                BooruComponentDispatcher.WaitUntil(
                    () => archiveTile.PreviewMessage.Text == Texts.T("archive.previewLoadFailed"),
                    "archive tile failure message");
                Assert.False(archiveTile.LoadingSkeleton.IsLoading);
                Assert.False(archiveTile.LoadingSkeleton.IsVisible);
                Assert.False(archiveTile.LoadingSkeleton.IsShimmerActive);
            }
            finally
            {
                pendingDecode.TrySetResult(null);
                archiveWindow.Close();
            }

            // 2. MediaLibraryTileView: synchronous cache hit never activates the loading skeleton or Shimmer.
            using Bitmap cachedBitmap = CreateTestBitmap();
            MediaLibraryEntry entry = new(
                new ResourceId("s", "b", "1"), "T1", 1, Day, Day, "1", 1, null, 0, "att-v1:" + new string('a', 64),
                "/dir/1", "asset-1", new string('a', 64), 1, "m1", "original", "cached.png", SavedMediaKind.Image,
                MediaLibraryPresence.Present, false, false);
            MediaLibraryTileView mediaTile = new()
            {
                ThumbnailCached = _ => cachedBitmap,
                ThumbnailRelease = _ => { },
                ThumbnailLoader = (_, _) => throw new InvalidOperationException("Cache hit must not start an async decode."),
                DataContext = new MediaLibraryTileRow(new MediaLibraryTile(entry, [entry]), 0)
            };
            mediaTile.LoadingSkeleton.Delay = TimeSpan.Zero;
            Window mediaWindow = new() { Width = 400, Height = 320, Content = new ListBoxItem { Content = mediaTile } };
            try
            {
                mediaWindow.Show();
                mediaWindow.UpdateLayout();
                BooruComponentDispatcher.WaitUntil(() => mediaTile.HasThumbnail, "media tile cached bitmap");
                Assert.True(mediaTile.ThumbnailWasCached);
                Assert.False(mediaTile.LoadingSkeleton.IsLoading);
                Assert.False(mediaTile.LoadingSkeleton.IsVisible);
                Assert.False(mediaTile.LoadingSkeleton.IsShimmerActive);
            }
            finally
            {
                mediaWindow.Close();
            }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(savedLanguage);
        }
    });

    private static ArchiveAssetRow CreateArchiveRow(string name)
    {
        string directory = Path.Combine(Path.GetTempPath(), "meowchan-tile-skeleton-fixture");
        string sha = new('a', 64);
        MediaAssetReference asset = new("asset-" + name, name, "original", name, Path.Combine(directory, name),
            3, sha, "https://offline.invalid/" + name, OriginalFileName: name, IsCurrent: true);
        MediaAssetSnapshot snapshot = new(directory, MediaManifestStatus.Available, 3, "fixture", [asset]);
        return new ArchiveAssetRow(snapshot, asset);
    }

    private static Bitmap CreateTestBitmap()
    {
        byte[] png = MeowChan.Tests.Shared.BooruUiFixtures.Png(1);
        using MemoryStream stream = new(png, writable: false);
        return new Bitmap(stream);
    }

    private static IDisposable EnterMotionScope(string setting, string? envMotion = null)
    {
        string? savedMotion = Environment.GetEnvironmentVariable("MEOWCHAN_MOTION");
        string? savedReduced = Environment.GetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION");
        string savedSetting = MotionPolicy.Setting;
        bool savedOs = MotionPolicy.OsReduced;
        Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", envMotion);
        Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", null);
        MotionPolicy.SetOsReduced(false);
        MotionPolicy.SetSetting(setting);
        MotionPolicy.Refresh();
        return new MotionScope(savedMotion, savedReduced, savedSetting, savedOs);
    }

    private sealed class MotionScope(string? motion, string? reduced, string setting, bool osReduced) : IDisposable
    {
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("MEOWCHAN_MOTION", motion);
            Environment.SetEnvironmentVariable("MEOWCHAN_REDUCED_MOTION", reduced);
            MotionPolicy.SetOsReduced(osReduced);
            MotionPolicy.SetSetting(setting);
            MotionPolicy.Refresh();
        }
    }
}
