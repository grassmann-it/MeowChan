using Avalonia;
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

namespace MeowChan.DesktopTests;

/// <summary>
/// Motion-aware opacity pulses for gallery and media loading skeletons.
/// </summary>
[Collection("Avalonia global state")]
public sealed class TileLoadingSkeletonTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ScrollQuietDelayPreventsPulseStartupForFastLoadsOrRecycledTiles() => BooruComponentDispatcher.Run(() =>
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
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsHitTestVisible);

            // Fast load or rapid scroll out: static skeleton shows immediately, pulse stays inactive until Delay elapses.
            skeleton.IsLoading = true;
            window.UpdateLayout();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);

            skeleton.IsLoading = false;
            window.UpdateLayout();
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);

            // Pumping past the original delay confirms the cancelled timer never activates Pulse.
            DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(260);
            while (DateTime.UtcNow < until)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void PulseActivatesAfterSettleDelayFollowsLiveMotionPolicyThemeAndDetach() => BooruComponentDispatcher.Run(() =>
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
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "tile loading pulse activation");
            BooruComponentDispatcher.WaitUntil(() => skeleton.Opacity < 0.9, "pulse changes opacity");
            Assert.InRange(skeleton.Opacity, 0.6, 1);
            Color darkFill = Assert.IsAssignableFrom<ISolidColorBrush>(skeleton.Background).Color;
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(ThemeVariant.Dark, "Workspace.Raised")).Color, darkFill);
            Assert.Equal(new CornerRadius(0), skeleton.CornerRadius);
            Assert.Equal(new Size(skeleton.Width, skeleton.Height), skeleton.Bounds.Size);

            // Switching the Animations setting off stops Pulse live while keeping the quiet static skeleton visible.
            MotionPolicy.SetSetting(MotionPolicy.Off);
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);
            Assert.Equal(1d, skeleton.Opacity);

            // Re-enabling motion resumes on the quiet-period poll.
            MotionPolicy.SetSetting(MotionPolicy.On);
            Assert.False(skeleton.IsPulseActive);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "tile loading pulse resumes after motion is enabled");
            Assert.InRange(skeleton.Opacity, 0.6, 1);

            // Window-level motion-off class also suppresses Pulse live.
            window.Classes.Add(MotionPolicy.OffClass);
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);

            window.Classes.Remove(MotionPolicy.OffClass);
            Assert.False(skeleton.IsPulseActive);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "tile loading pulse resumes after motion-off class is removed");

            // Theme changes update the placeholder fill from the active Raised token.
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            Color lightFill = Assert.IsAssignableFrom<ISolidColorBrush>(skeleton.Background).Color;
            Assert.NotEqual(darkFill, lightFill);
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(ThemeVariant.Light, "Workspace.Raised")).Color, lightFill);

            // Detaching from the visual tree (container recycled or hidden page) stops Pulse immediately.
            window.Content = null;
            window.UpdateLayout();
            Assert.False(skeleton.IsPulseActive);
            Assert.Equal(1d, skeleton.Opacity);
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
                Assert.False(skeleton.IsPulseActive);
                Thread.Sleep(10);
            }
            Assert.True(skeleton.IsVisible);

            // Scroll rest: pulse starts only after the quiet period.
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "pulse after scroll rest");

            // A new extent at the same offset does not restart the quiet period.
            tail.Height += 100;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(offset, viewer.Offset.Y);
            Assert.True(skeleton.IsPulseActive);

            // Scrolling again stops it immediately.
            viewer.Offset = new Avalonia.Vector(0, offset + 40);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(skeleton.IsPulseActive);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("hidden")]
    [InlineData("minimized")]
    [InlineData("covered")]
    public void HidingOrCoveringStopsThePulseClockUntilTheTileReturns(string reason) => BooruComponentDispatcher.Run(() =>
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
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "pulse activation");
            Assert.True(skeleton.IsWatchingPulse);

            SetAway(true);
            Assert.True(skeleton.IsLoading);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsPulseActive);

            SetAway(false);
            Assert.True(skeleton.IsWatchingPulse);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "pulse resumes when the loading tile returns");
        }
        finally
        {
            window.Close();
        }

        void SetAway(bool away)
        {
            if (reason == "minimized") window.WindowState = away ? WindowState.Minimized : WindowState.Normal;
            else if (reason == "covered")
            {
                TileLoadingSkeleton.SetPulseSuspended(parent, away);
                Assert.True(skeleton.IsEffectivelyVisible);
            }
            else parent.IsVisible = !away;
        }
    });

    [Theory]
    [InlineData("setting-off")]
    [InlineData("env-off")]
    [InlineData("window-class")]
    public void ReducedMotionKeepsSkeletonStaticWithoutActivatingPulse(string reason) => BooruComponentDispatcher.Run(() =>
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
            Assert.False(skeleton.IsPulseActive);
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
                Assert.True(archiveTile.LoadingSkeleton.IsPulseActive);

                pendingDecode.SetResult(CreateTestBitmap());
                BooruComponentDispatcher.WaitUntil(() => archiveTile.HasThumbnail, "archive tile decoded bitmap");
                Assert.False(archiveTile.LoadingSkeleton.IsLoading);
                Assert.False(archiveTile.LoadingSkeleton.IsVisible);
                Assert.False(archiveTile.LoadingSkeleton.IsPulseActive);

                // Switching to a failing row clears the loading skeleton once the failure settles.
                archiveTile.ThumbnailDecoder = (_, _) => Task.FromException<Bitmap?>(new IOException("unreadable"));
                archiveTile.DataContext = CreateArchiveRow("broken.png");
                BooruComponentDispatcher.WaitUntil(
                    () => archiveTile.PreviewMessage.Text == Texts.T("archive.previewLoadFailed"),
                    "archive tile failure message");
                Assert.False(archiveTile.LoadingSkeleton.IsLoading);
                Assert.False(archiveTile.LoadingSkeleton.IsVisible);
                Assert.False(archiveTile.LoadingSkeleton.IsPulseActive);
            }
            finally
            {
                pendingDecode.TrySetResult(null);
                archiveWindow.Close();
            }

            // 2. MediaLibraryTileView: synchronous cache hit never activates the loading skeleton or Pulse.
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
                Assert.False(mediaTile.LoadingSkeleton.IsPulseActive);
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

    [Fact]
    public void KeepLayoutSkeletonStopsClockAndGlobalsOnLoadEndAndReusesTreeObservation() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new(keepLayout: true) { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(20) };
        TileLoadingSkeleton sibling = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(20) };
        StackPanel panel = new() { Children = { skeleton, sibling } };
        Window window = new() { Width = 360, Height = 320, Content = panel, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(skeleton.IsVisible);
            Assert.Equal(0d, skeleton.Opacity);
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsObservingTree);
            Assert.False(skeleton.IsObservingGlobals);
            Assert.False(TileLoadingSkeleton.IsSharedTimerRunning);

            skeleton.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "keepLayout skeleton pulse activation");
            Assert.True(skeleton.IsVisible);
            Assert.True(skeleton.IsWatchingPulse);
            Assert.True(skeleton.IsObservingTree);
            Assert.True(skeleton.IsObservingGlobals);
            Assert.True(TileLoadingSkeleton.IsSharedTimerRunning);

            // Keep a sibling ticking so the shared timer fires several polls while the finished keepLayout tile is idle.
            sibling.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => sibling.IsPulseActive, "sibling pulse activation");

            skeleton.IsLoading = false;
            Assert.True(skeleton.IsVisible);
            Assert.Equal(0d, skeleton.Opacity);
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsObservingGlobals);
            Assert.True(skeleton.IsObservingTree);

            DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(120);
            while (DateTime.UtcNow < until)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert.True(skeleton.IsVisible);
            Assert.Equal(0d, skeleton.Opacity);
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsObservingGlobals);

            // Ending the last loading tile stops the shared clock completely (no idle polling).
            sibling.IsLoading = false;
            Assert.False(TileLoadingSkeleton.IsSharedTimerRunning);

            // Recycling the attached keepLayout skeleton resumes pulsing cleanly.
            skeleton.IsLoading = true;
            Assert.True(skeleton.IsObservingTree);
            Assert.True(skeleton.IsObservingGlobals);
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "recycled keepLayout skeleton pulse activation");
            Assert.InRange(skeleton.Opacity, 0.6, 1d);

            // Detaching while idle must also tear down local tree observation.
            skeleton.IsLoading = false;
            Assert.True(skeleton.IsObservingTree);
            Assert.False(skeleton.IsObservingGlobals);
            Assert.False(TileLoadingSkeleton.IsSharedTimerRunning);

            window.Content = null;
            window.UpdateLayout();
            Assert.False(skeleton.IsObservingTree);
            Assert.False(skeleton.IsObservingGlobals);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsPulseActive);
            Assert.Equal(0d, skeleton.Opacity);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ZeroDelaySkeletonPulsesWithoutBindingScrollViewerAndIgnoresScrollMovement() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.Zero };
        Border tail = new() { Height = 4000 };
        StackPanel content = new() { Children = { skeleton, tail } };
        ScrollViewer viewer = new() { Content = content };
        Window window = new() { Width = 320, Height = 240, Content = viewer, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();

            skeleton.IsLoading = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsVisible);
            Assert.True(skeleton.IsPulseActive);
            Assert.True(skeleton.IsWatchingPulse);
            Assert.True(skeleton.IsObservingGlobals);
            Assert.False(skeleton.HasScrollActivity);

            viewer.Offset = new Avalonia.Vector(0, 120);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsPulseActive);
            Assert.False(skeleton.HasScrollActivity);

            skeleton.IsLoading = false;
            Assert.False(skeleton.IsVisible);
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsWatchingPulse);
            Assert.False(skeleton.IsObservingGlobals);
            Assert.False(TileLoadingSkeleton.IsSharedTimerRunning);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ThemeAndResourceChangesUpdatePulseTokensAcrossActiveAndIdleLoads() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.Zero };
        Window window = new() { Width = 320, Height = 240, Content = skeleton, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            window.Show();
            window.UpdateLayout();

            skeleton.IsLoading = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsPulseActive);
            Assert.Equal(0.6d, skeleton.PulseMinimumOpacity);
            Color darkFill = Assert.IsAssignableFrom<ISolidColorBrush>(skeleton.Background).Color;

            // Theme variant switch while active refreshes both the fill brush and pulse resource.
            window.Resources["Workspace.Media.LoadingPulseMinOpacity"] = 0.25d;
            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.25d, skeleton.PulseMinimumOpacity);
            Color lightFill = Assert.IsAssignableFrom<ISolidColorBrush>(skeleton.Background).Color;
            Assert.NotEqual(darkFill, lightFill);
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(ThemeVariant.Light, "Workspace.Raised")).Color, lightFill);

            // Resource override while idle with the same theme variant must still be read on the next load
            // (not skipped by a ResolvedDesignTokens reference comparison).
            skeleton.IsLoading = false;
            Assert.False(skeleton.IsObservingGlobals);
            window.Resources["Workspace.Media.LoadingPulseMinOpacity"] = 0.4d;
            skeleton.IsLoading = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsPulseActive);
            Assert.Equal(0.4d, skeleton.PulseMinimumOpacity);

            // Theme variant switch while idle also takes effect when the recycled tile starts loading again.
            skeleton.IsLoading = false;
            window.Resources["Workspace.Media.LoadingPulseMinOpacity"] = 0.35d;
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.False(skeleton.IsPulseActive);
            Assert.False(skeleton.IsWatchingPulse);

            skeleton.IsLoading = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsPulseActive);
            Assert.Equal(0.35d, skeleton.PulseMinimumOpacity);
            Assert.Equal(darkFill, Assert.IsAssignableFrom<ISolidColorBrush>(skeleton.Background).Color);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ReparentingBetweenScrollViewersAndWindowsRebindsObserversCleanly() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable motion = EnterMotionScope(MotionPolicy.On);
        TileLoadingSkeleton skeleton = new() { Width = 160, Height = 120, Delay = TimeSpan.FromMilliseconds(40) };
        StackPanel contentA = new() { Children = { skeleton, new Border { Height = 4000 } } };
        ScrollViewer viewerA = new() { Content = contentA };
        Window windowA = new() { Width = 320, Height = 240, Content = viewerA, RequestedThemeVariant = ThemeVariant.Dark };

        StackPanel contentB = new() { Children = { new Border { Height = 4000 } } };
        ScrollViewer viewerB = new() { Content = contentB };
        Window windowB = new() { Width = 320, Height = 240, Content = viewerB, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            windowA.Show();
            windowB.Show();
            windowA.UpdateLayout();
            windowB.UpdateLayout();

            skeleton.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "initial pulse in first window");
            Assert.True(skeleton.HasScrollActivity);

            // Stop loading before moving to the second ScrollViewer / Window: detaching must still drop old tree bindings.
            skeleton.IsLoading = false;
            Assert.True(skeleton.IsObservingTree);
            Assert.True(skeleton.HasScrollActivity);

            contentA.Children.Remove(skeleton);
            windowA.UpdateLayout();
            Assert.False(skeleton.IsObservingTree);
            Assert.False(skeleton.HasScrollActivity);

            contentB.Children.Insert(0, skeleton);
            windowB.UpdateLayout();
            skeleton.IsLoading = true;
            BooruComponentDispatcher.WaitUntil(() => skeleton.IsPulseActive, "pulse in second window");
            Assert.True(skeleton.HasScrollActivity);

            // Old ScrollViewer and old Window must no longer affect the reparented skeleton.
            viewerA.Offset = new Avalonia.Vector(0, 80);
            windowA.UpdateLayout();
            windowA.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.True(skeleton.IsPulseActive);

            // New ScrollViewer pauses the pulse immediately.
            viewerB.Offset = new Avalonia.Vector(0, 80);
            windowB.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.False(skeleton.IsPulseActive);
        }
        finally
        {
            windowA.Close();
            windowB.Close();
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
