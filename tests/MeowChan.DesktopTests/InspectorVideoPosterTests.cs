using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;
using SkiaSharp;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class InspectorVideoPosterTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShellVideoShutdownJoinsTheFilmstripHoverBeforeItHasAPlayer(bool pointerAlreadyLeft) =>
        DownloadWindowFixture.Run(async fixture =>
        {
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            ReaderInlineVideoController controller = fixture.WindowField<ReaderInlineVideoController>("_inspectorVideoController");
            await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true });
            Grid workspace = fixture.Find<Grid>("WorkspaceContentGrid");
            Panel host = new();
            Panel frame = new() { Children = { host } };
            workspace.Children.Add(frame);
            ReaderInlineVideoSlot slot = new(host, activatorWhenIdle: false, silentPreview: true);
            TaskCompletionSource<GalleryEntry?> metadata = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken hoverToken = default;
            slot.Offer(controller, "hover-clip", token => { hoverToken = token; return metadata.Task; }, "clip.webm");
            Task playing = slot.PlayAsync(muted: true);
            try
            {
                Assert.True(hoverToken.CanBeCanceled);
                Assert.Equal(0, controller.Created);
                typeof(MainWindow).GetField("_inspectorVideoHover", privateInstance)!.SetValue(fixture.Window, (frame, host, slot));
                if (pointerAlreadyLeft)
                    typeof(MainWindow).GetMethod("EndInspectorVideoHover", privateInstance)!.Invoke(fixture.Window, [true]);

                Task shutdown = Assert.IsAssignableFrom<Task>(fixture.CallWindow("ReleaseShellVideosForShutdown"));
                Assert.True(hoverToken.IsCancellationRequested);
                BooruComponentDispatcher.DrainJobs();
                Assert.False(shutdown.IsCompleted);

                metadata.SetResult(null);
                await shutdown;
                await playing;
                Assert.Equal(0, controller.Created);
            }
            finally
            {
                metadata.TrySetResult(null);
                await playing;
                workspace.Children.Remove(frame);
            }
        });

    [Theory]
    [InlineData(0, 0, 640, 360)]
    [InlineData(540, 960, 360, 640)]
    public void TheVerifiedPosterFillsTheReservedFieldWithACentredPlayMark(int width, int height, int pngWidth, int pngHeight)
        => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(fixture.Directory, fixture.Directory, CancellationToken.None);
        GalleryEntry video = EntryFor(manifest, fixture.Attachment with { Width = width > 0 ? width : null, Height = height > 0 ? height : null }, "1");
        string cache = Directory.CreateDirectory(Path.Combine(fixture.Directory, "cache", VideoPosterCache.DirectoryName)).FullName;
        await File.WriteAllBytesAsync(Path.Combine(cache, video.Asset.Sha256.ToLowerInvariant() + ".png"), PosterPng(pngWidth, pngHeight));

        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true });
        PostMediaView media = new() { VideoPosters = new(gate), VideoController = controller, Width = 480 };
        media.Configure(gate, () => (320, 4), null);
        media.SetEntries([video]);
        media.SetInViewport(false);
        media.SetDecodePaused(false);
        Window window = new() { Width = 500, Height = 410, Content = media };
        try
        {
            window.Show();
            Layout(window);
            Rect reserved = Assert.Single(media.Cells).Bounds;
            double aspect = (double)pngWidth / pngHeight;
            Assert.Equal(aspect, reserved.Width / reserved.Height, 6);
            Border poster = Assert.Single(media.GetVisualDescendants().OfType<Border>().Where(border => border.Background is ImageBrush));
            ImageBrush brush = Assert.IsType<ImageBrush>(poster.Background);
            Assert.Null(brush.Source);
            Assert.Equal(Stretch.UniformToFill, brush.Stretch);
            TextBlock placeholder = Assert.Single(media.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Text == "WEBM · –:–"));
            Assert.Equal(1d, placeholder.Opacity);

            media.SetInViewport(true);
            await BooruTestSupport.WaitAsync(() => brush.Source is Bitmap, "the verified panel-sized video poster");
            Layout(window);
            Assert.Equal(reserved, Assert.Single(media.Cells).Bounds);
            Assert.Equal(0d, placeholder.Opacity);
            Bitmap bitmap = Assert.IsAssignableFrom<Bitmap>(brush.Source);
            Assert.Equal(InspectorVideoPosters.Target(reserved.Size, window.RenderScaling).Width, bitmap.PixelSize.Width);
            Assert.True(bitmap.PixelSize.Height > ArchiveListThumbnails.MaximumHeight);

            var play = Assert.Single(media.GetVisualDescendants().OfType<VideoPlayMarkView>());
            Assert.Equal(VideoPlayMark.Diameter(reserved.Size), play.Diameter);
            Point centre = play.TranslatePoint(new Point(play.Bounds.Width / 2, play.Bounds.Height / 2), poster)!.Value;
            Assert.InRange(centre.X, poster.Bounds.Width / 2 - 1, poster.Bounds.Width / 2 + 1);
            Assert.InRange(centre.Y, poster.Bounds.Height / 2 - 1, poster.Bounds.Height / 2 + 1);

            using WriteableBitmap frame = Assert.IsType<WriteableBitmap>(window.CaptureRenderedFrame());
            using MemoryStream png = new();
            frame.Save(png);
            png.Position = 0;
            using SKBitmap rendered = SKBitmap.Decode(png);
            AssertPosterPixel(new(12, 12));
            AssertPosterPixel(new(poster.Bounds.Width - 12, poster.Bounds.Height - 12));
            media.SetInViewport(false);
            Assert.Null(brush.Source);
            media.SetInViewport(true);
            await BooruTestSupport.WaitAsync(() => ReferenceEquals(brush.Source, bitmap), "the retained decoded poster");

            void AssertPosterPixel(Point inset)
            {
                Point point = poster.TranslatePoint(inset, window)!.Value;
                SKColor pixel = rendered.GetPixel((int)(point.X * window.RenderScaling), (int)(point.Y * window.RenderScaling));
                Assert.True(pixel.Blue > 180 && pixel.Green > 125 && pixel.Red < 60, $"Poster pixel at {point} was {pixel}");
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ClickingStartsTheInlinePostPlayerAndScrollingAwayPausesAndReleasesIt() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry video = EntryFor(fixture.Snapshot, fixture.Attachment with { Width = 540, Height = 960 }, "1");
        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true, MaxPlayers = 1 });
        int galleryOpens = 0;
        PostMediaView post = new() { VideoController = controller };
        post.Configure(null, () => (280, 4), null);
        post.SetEntries([video]);
        post.SetDecodePaused(false);
        post.OpenRequested += _ => galleryOpens++;
        ScrollViewer scroll = new()
        {
            Content = new StackPanel { Children = { post, new Border { Height = 800 } } }
        };
        Window window = new() { Width = 460, Height = 430, Content = scroll };
        TaskCompletionSource releaseNativeAdmission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object outgoing = new();
        try
        {
            window.Show();
            Layout(window);
            var play = window.GetVisualDescendants().OfType<Button>().First(button =>
                button.Name == "ReaderInlineVideoPlay" && button.IsEffectivelyVisible && button.Bounds.Width > 0);
            Panel field = Assert.IsAssignableFrom<Panel>(play.GetVisualParent());
            Size posterSize = field.Bounds.Size;
            Point? posterOrigin = field.TranslatePoint(default, window);
            Point click = field.TranslatePoint(new Rect(posterSize).Center, window)!.Value;
            Assert.Equal(0, controller.LiveCount);
            Assert.Equal(0L, controller.Created);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Panel>(), panel => panel.Name == "ReaderInlineVideoTransport");

            // Hold the real application's admission barrier. The click builds the real slot and sets its playback intent
            // while native decoding waits, so the viewport retirement can be tested without VLC or a working audio device.
            await VideoPlaybackCoordinator.Shared.Claim(outgoing, () => releaseNativeAdmission.Task);
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            await BooruTestSupport.WaitAsync(() => controller.LiveCount == 1, "the inline player from a pointer click");
            Layout(window);
            GalleryVideoPlayer player = Assert.Single(field.Children.OfType<GalleryVideoPlayer>());
            Assert.True(player.HasMinimalTransport);
            Assert.Equal(VideoPlaybackMode.Playing, player.PlaybackMode);
            Assert.Equal(posterOrigin, field.TranslatePoint(default, window));
            Assert.Equal(posterSize, field.Bounds.Size);
            Assert.Equal(posterSize, player.Bounds.Size);
            Assert.Contains(window.GetVisualDescendants().OfType<InlineVideoBarPanel>(), bar => bar.IsEffectivelyVisible);
            Assert.Equal(0, galleryOpens);
            var live = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.Name == "ReaderInlineVideoLive" && text.IsEffectivelyVisible);

            scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height);
            await BooruTestSupport.WaitAsync(() =>
            {
                Layout(window);
                return controller.LiveCount == 0;
            }, "the scrolled-out video to leave its slot");
            await controller.WhenReleasedAsync();
            Assert.Equal(Texts.T("reader.video.paused", "clip.webm"), live.Text);
            Assert.Equal(VideoPlaybackMode.Stopped, player.PlaybackMode);
            Assert.True((await player.InspectPlaybackAsync()).Disposed);
            Assert.DoesNotContain(player, field.Children);
            Assert.Equal(1L, controller.Released);

            scroll.Offset = default;
            Layout(window);
            Assert.Equal(0, controller.LiveCount);
            Assert.Equal(1L, controller.Created);
        }
        finally
        {
            releaseNativeAdmission.TrySetResult();
            VideoPlaybackCoordinator.Shared.Release(outgoing, Task.CompletedTask);
            window.Close();
            await controller.CloseForShutdownAsync();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MediaTabClickSelectsAndDoubleClickOpensTheExactVideoWithoutCreatingAnInlinePlayer(bool doubleClick) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry first = EntryFor(fixture.Snapshot, fixture.Attachment, "1");
        GalleryEntry video = EntryFor(fixture.Snapshot, fixture.Attachment, "2");
        InspectorMediaGrid tiles = new() { Classes = { "inspector-media-grid" } };
        tiles.FitCellsToViewport();
        tiles.SetEntries([first, video], 2);
        tiles.SetDecodePaused(false);
        TaskCompletionSource finishOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<GalleryEntryKey> opened = [];
        tiles.OpenRequested = (entry, _) => { opened.Add(entry.EntryKey); return finishOpen.Task; };
        Window window = new() { Width = 880, Height = 360, Content = tiles };
        try
        {
            window.Show();
            Layout(window);
            var tile = Assert.IsType<ListBoxItem>(tiles.ContainerFromIndex(1));
            var play = Assert.Single(tile.GetVisualDescendants().OfType<VideoPlayMarkView>());
            Assert.True(play.IsEffectivelyVisible);
            Assert.False(play.IsHitTestVisible);
            Point click = tile.TranslatePoint(new Rect(tile.Bounds.Size).Center, window)!.Value;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            if (doubleClick)
            {
                window.MouseDown(click, MouseButton.Left);
                window.MouseUp(click, MouseButton.Left);
                Assert.Equal(video.EntryKey, Assert.Single(opened));
            }
            else
            {
                Assert.Same(video, tiles.SelectedItem);
                Assert.Empty(opened);
            }
            Assert.DoesNotContain(tiles.GetVisualDescendants(), child => child is GalleryVideoPlayer
                || child is Button { Name: "ReaderInlineVideoPlay" } || child is InlineVideoBarPanel);
        }
        finally
        {
            finishOpen.TrySetResult();
            window.Close();
        }
    });

    [Theory]
    [InlineData(1, 360)]
    [InlineData(1, 520)]
    [InlineData(1, 800)]
    [InlineData(6, 360)]
    [InlineData(6, 520)]
    [InlineData(6, 800)]
    [InlineData(20, 360)]
    [InlineData(20, 520)]
    [InlineData(20, 800)]
    [InlineData(200, 360)]
    [InlineData(200, 520)]
    [InlineData(200, 800)]
    public void MediaTabFitsBoundedCellsWithoutWrappingAtPostBoundaries(int count, int width) => BooruComponentDispatcher.Run(async () =>
    {
        const int minimum = Config.InspectorTileMinimumEdgeDefault;
        const int maximum = Config.InspectorTileMaximumEdgeDefault;
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry first = EntryFor(fixture.Snapshot, fixture.Attachment, "1");
        CapturedAttachment[] openingAttachments = Enumerable.Range(0, Math.Min(5, count))
            .Select(position => fixture.Attachment with { Position = position }).ToArray();
        CapturedPost opening = first.Post! with { Attachments = openingAttachments };
        GalleryEntry[] entries = Enumerable.Range(0, count).Select(index => index < openingAttachments.Length
            ? first with { Post = opening, Attachment = openingAttachments[index] }
            : EntryFor(fixture.Snapshot, fixture.Attachment, (index - 3).ToString())).ToArray();
        InspectorMediaGrid tiles = new() { Classes = { "inspector-media-grid" } };
        ScrollViewer.SetHorizontalScrollBarVisibility(tiles, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(tiles, Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);
        tiles.FitCellsToViewport();
        tiles.SetEntries(entries, count);
        tiles.SetDecodePaused(false);
        Window window = new() { Width = width, Height = 460, Content = tiles };
        try
        {
            window.Show();
            Layout(window);
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(tiles.Scroll);
            MediaTilePanel panel = Assert.Single(tiles.GetVisualDescendants().OfType<MediaTilePanel>());
            Assert.True(panel.Columns >= 2);
            Assert.InRange(panel.ItemWidth, minimum, maximum);
            Assert.InRange(Math.Abs(panel.ItemWidth * panel.Columns - scroll.Viewport.Width), 0, 1);
            // The Inspector uses 3:2 media cards in an 8 DIP grid gap, with the same row height for partial rows.
            const double gap = 8;
            double expectedHeight = (panel.ItemWidth - gap) * 2 / 3 + gap;
            Assert.InRange(Math.Abs(panel.ItemHeight - expectedHeight), 0, 1);
            if (count == 6)
            {
                for (int index = 0; index < count; index++)
                {
                    var tile = Assert.IsType<ListBoxItem>(tiles.ContainerFromIndex(index));
                    Assert.Same(entries[index], tile.DataContext);
                    Assert.InRange(Math.Abs(index % panel.Columns * panel.ItemWidth - tile.Bounds.Left), 0, 1);
                    Assert.InRange(Math.Abs(index / panel.Columns * panel.ItemHeight - tile.Bounds.Top), 0, 1);
                }
                Assert.Equal(tiles.ContainerFromIndex(4)!.Bounds.Top, tiles.ContainerFromIndex(5)!.Bounds.Top);
            }
            if (count == 200) Assert.Null(tiles.ContainerFromIndex(count - 1));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MediaTabDecodesThePosterAtTheResizedTileWidth() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(fixture.Directory, fixture.Directory, CancellationToken.None);
        GalleryEntry video = EntryFor(manifest, fixture.Attachment, "1");
        string cache = Directory.CreateDirectory(Path.Combine(fixture.Directory, "cache", VideoPosterCache.DirectoryName)).FullName;
        await File.WriteAllBytesAsync(Path.Combine(cache, video.Asset.Sha256.ToLowerInvariant() + ".png"), PosterPng(960, 240));
        InspectorMediaGrid tiles = new() { Classes = { "inspector-media-grid" } };
        tiles.FitCellsToViewport();
        tiles.UseDecodeGate(new ThumbnailDecodeGate(ThumbnailDecodeGate.InspectorPostMediaSlots));
        tiles.SetEntries([video], 1);
        tiles.SetDecodePaused(false);
        Window window = new() { Width = 360, Height = 360, Content = tiles };
        Bitmap? Poster() => tiles.GetVisualDescendants().OfType<Image>().Select(image => image.Source).OfType<Bitmap>().SingleOrDefault();
        try
        {
            window.Show();
            Layout(window);
            await BooruTestSupport.WaitAsync(() => Poster() != null, "the initial verified video poster");
            int initialWidth = Poster()!.PixelSize.Width;
            Assert.InRange(initialWidth, 160, 192);
            BooruReviewTestPlatform.Resize(window, 490);
            await BooruTestSupport.WaitAsync(() => Poster()?.PixelSize.Width > initialWidth, "the larger video poster after resize");
            Assert.InRange(Poster()!.PixelSize.Width, 224, Config.InspectorTileMaximumEdgeDefault);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstGalleryVideoKeepsItsAutoplayPolicyWhileItsHostIsHidden(bool autoplay) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry video = EntryFor(fixture.Snapshot, fixture.Attachment, "1");
        GalleryViewer viewer = new() { IsVisible = false };
        viewer.Configure(contextOpen: false, showShortcutHelp: false, videoAutoplay: autoplay, videoStartMuted: true, videoVolume: 0);
        Window window = new() { Width = 640, Height = 480, Content = viewer };
        TaskCompletionSource nativeAdmission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object outgoing = new();
        try
        {
            window.Show();
            Layout(window);
            await VideoPlaybackCoordinator.Shared.Claim(outgoing, () => nativeAdmission.Task);
            await viewer.ShowAsync(video, CancellationToken.None);
            Assert.DoesNotContain(viewer.GetVisualDescendants(), child => child is GalleryVideoPlayer);
            viewer.IsVisible = true;
            GalleryVideoPlayer? player = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                player = viewer.GetVisualDescendants().OfType<GalleryVideoPlayer>().SingleOrDefault();
                return player?.InspectPlaybackLifecycle().Generation > 0;
            }, "admission of the initial gallery video after its host became visible");
            Assert.Equal(autoplay ? VideoPlaybackMode.Playing : VideoPlaybackMode.Stopped, player!.PlaybackMode);
            Assert.Equal(video.EntryKey, viewer.CurrentEntry?.EntryKey);
        }
        finally
        {
            Task stop = viewer.StopAsync();
            nativeAdmission.TrySetResult();
            VideoPlaybackCoordinator.Shared.Release(outgoing, Task.CompletedTask);
            await stop;
            window.Close();
        }
    });

    [Fact]
    public void AnUnavailablePosterKeepsTheSameFieldAndShowsTheReportedDuration() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
        PostMediaView media = new()
        {
            VideoPosters = new(gate, (_, _, _) => Task.FromResult(new InspectorVideoPoster(null, TimeSpan.FromSeconds(83)))),
            Width = 400
        };
        media.Configure(gate, () => (300, 4), null);
        media.SetEntries([EntryFor(fixture.Snapshot, fixture.Attachment, "1")]);
        media.SetInViewport(false);
        media.SetDecodePaused(false);
        Window window = new() { Width = 460, Height = 360, Content = media };
        try
        {
            window.Show();
            Layout(window);
            Rect field = Assert.Single(media.Cells).Bounds;
            media.SetInViewport(true);
            await BooruTestSupport.WaitAsync(() => media.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "WEBM · 1:23" && text.IsEffectivelyVisible), "format and duration on the missing-poster field");
            Layout(window);
            Assert.Equal(field, Assert.Single(media.Cells).Bounds);
            Assert.Equal(InspectorPostMediaLayout.DefaultVideoAspect, field.Width / field.Height, 6);
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task PosterReadsKeepTheirOwnSlotsUntilTheyExit()
    {
        ThumbnailDecodeGate images = new(2);
        TaskCompletionSource allRunning = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        InspectorVideoPosters posters = new(images, async (_, _, _) =>
        {
            if (Interlocked.Increment(ref reads) == 2) allRunning.TrySetResult();
            await exit.Task;
            return default;
        });
        using CancellationTokenSource cancel = new();
        Task<InspectorVideoPoster> first = posters.LoadAsync(null!, default, ThumbnailDecodePriority.Poster, cancel.Token);
        Task<InspectorVideoPoster> second = posters.LoadAsync(null!, default, ThumbnailDecodePriority.Poster, CancellationToken.None);
        try
        {
            await allRunning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            Task<InspectorVideoPoster> queued = posters.LoadAsync(null!, default, ThumbnailDecodePriority.Poster, CancellationToken.None);
            Assert.Equal(2, Volatile.Read(ref reads));
            Assert.Equal(2, images.Free);
            Assert.Equal(7, await images.RunAsync(ThumbnailDecodePriority.Image, () => Task.FromResult(7), CancellationToken.None));
            exit.TrySetResult();
            await queued.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            exit.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void ScrollingTwoHundredVideoPostsKeepsFramesUnderFiftyMsAndTheTopRowStable() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true });
        InspectorRecentPostList list = new() { Classes = { "inspector-recent-posts" }, VideoController = controller };
        InspectorRecentPost[] posts = Enumerable.Range(1, 200).Select(index =>
            new InspectorRecentPost(index.ToString(), $"Post {index}", "", "Reply with a video", "", "1")).ToArray();
        list.SetPosts(posts, openingPostId: posts[0].Id);
        list.SetThumbnails(posts.ToDictionary(post => post.Id, post => (IReadOnlyList<GalleryEntry>)
            [EntryFor(fixture.Snapshot, fixture.Attachment, post.Id)]));

        int running = 0, onUi = 0, cancellations = 0, activations = 0;
        ConcurrentBag<int> concurrency = new();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(BooruComponentDispatcher.Cancellation);
        TaskCompletionSource<CancellationToken> expandedStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> expandedCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] png = PosterPng(40, 24);
        list.VideoPosters = new(list.PreviewGate, (entry, target, token) =>
        {
            if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref onUi);
            concurrency.Add(Interlocked.Increment(ref running));
            bool expanded = entry.Post!.PostId == posts[0].Id && target.Width > 100;
            try
            {
                // A synchronous decoder of this duration would miss the UI frame budget. Keep the opening poster
                // in flight until that row leaves the viewport or the fixture shuts down.
                if (expanded) expandedStarted.TrySetResult(token);
                if (expanded ? WaitHandle.WaitAny([token.WaitHandle, stop.Token.WaitHandle]) == 0 : token.WaitHandle.WaitOne(70))
                {
                    Interlocked.Increment(ref cancellations);
                    if (expanded) expandedCanceled.TrySetResult(true);
                    token.ThrowIfCancellationRequested();
                }
                if (expanded) return Task.FromResult(default(InspectorVideoPoster));
                using MemoryStream stream = new(png, writable: false);
                return Task.FromResult(new InspectorVideoPoster(new Bitmap(stream), null));
            }
            finally { Interlocked.Decrement(ref running); }
        });
        list.MediaOpenRequested += (_, _) => activations++;
        list.SetDecodePaused(false);
        // The narrow row uses the compact thumbnail; leave room for the expanded opening poster.
        Window window = new() { Width = 600, Height = 425, Content = list };
        try
        {
            window.Show();
            Layout(window);
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(list.Scroll);
            ScrollContentPresenter viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            Assert.True(list.FocusPosts());
            Layout(window);
            BooruComponentDispatcher.Checkpoint("waiting for the opening video poster decode");
            CancellationToken openingPoster = await expandedStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
            await BooruTestSupport.WaitAsync(() => concurrency.Contains(2), "both inspector decode slots active");
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Layout(window);
            Assert.False(openingPoster.IsCancellationRequested);

            HashSet<string> visited = [];
            List<double> frames = [];
            var phases = new List<ScrollWorkProbe.Sample[]>();
            SampleViewport();
            BooruComponentDispatcher.Checkpoint("scrolling through the 200 video posts");
            while (!visited.Contains(posts[^1].Id))
            {
                BooruComponentDispatcher.CheckDeadline();
                double requested = Math.Min(scroll.Offset.Y + 128, scroll.Extent.Height - scroll.Viewport.Height);
                Assert.True(requested > scroll.Offset.Y, "The scroll extent ended before the last video post appeared.");
                using (ScrollWorkProbe probe = new())
                {
                    long frameStart = Stopwatch.GetTimestamp();
                    scroll.Offset = new Vector(scroll.Offset.X, requested);
                    Layout(window);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    BooruComponentDispatcher.DrainJobs();
                    frames.Add(Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds);
                    phases.Add(Enumerable.Range(0, (int)ScrollWorkProbe.Phase.Count)
                        .Select(phase => probe[(ScrollWorkProbe.Phase)phase]).ToArray());
                }
                double expected = Math.Min(requested, scroll.Extent.Height - scroll.Viewport.Height);
                Assert.InRange(scroll.Offset.Y, expected - 1, expected + 1);
                SampleViewport();
                await Task.Delay(8, BooruComponentDispatcher.Cancellation);
            }
            double worst = frames.Max();
            int slowest = frames.IndexOf(worst);
            output.WriteLine(FormattableString.Invariant($"{posts.Length} video posts, {frames.Count} frames, p95 {P95(frames):F2} ms, max {worst:F2} ms (frame {slowest + 1})"));
            foreach (ScrollWorkProbe.Phase phase in Enum.GetValues<ScrollWorkProbe.Phase>().Where(phase => phase != ScrollWorkProbe.Phase.Count))
            {
                var samples = phases.Select(frame => frame[(int)phase]).ToArray();
                output.WriteLine(FormattableString.Invariant($"{phase}: {samples.Sum(sample => sample.Calls)} calls, inclusive p95 {P95(samples.Select(sample => sample.Milliseconds)):F2} ms, slowest frame {samples[slowest].Milliseconds:F2} ms, mean {samples.Average(sample => sample.Bytes):F0} UI bytes/frame"));
            }
            double settledOffset = scroll.Offset.Y;
            var anchor = VisibleRows().First();
            BooruComponentDispatcher.Checkpoint("waiting for the final visible poster work");
            await BooruTestSupport.WaitAsync(() => list.PreviewGate.Free == 2, "visible poster work to finish");
            Layout(window);
            var after = VisibleRows().First();
            Assert.Equal(anchor.Id, after.Id);
            Assert.InRange(after.Top, anchor.Top - 1, anchor.Top + 1);
            Assert.InRange(scroll.Offset.Y, settledOffset - 1, settledOffset + 1);
            Assert.Equal(posts.Length, visited.Count);
            Assert.True(openingPoster.IsCancellationRequested);
            Assert.True(await expandedCanceled.Task.WaitAsync(BooruComponentDispatcher.Cancellation));
            Assert.True(cancellations > 0);
            Assert.Equal(2, concurrency.Max());
            Assert.Equal(0, onUi);
            Assert.Equal(0, activations);
            Assert.Equal(0L, controller.Created);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Panel>(), panel => panel.Name == "ReaderInlineVideoTransport");
            Architecture? mac = OperatingSystem.IsMacOS() ? RuntimeInformation.ProcessArchitecture : null;
            int overBudget = frames.Count(ms => ms > 50);
            double longestPhase = phases.Max(frame => frame.Max(sample => sample.Milliseconds));
            Assert.True(WithinScrollBudget(mac, frames, longestPhase),
                $"Slowest UI scroll frame was {worst:F1} ms, {overBudget} over 50 ms, " +
                $"{frames.Count(ms => ms > 100)} over 100 ms, longest UI phase {longestPhase:F1} ms.");

            static double P95(IEnumerable<double> values)
            {
                double[] ordered = values.Order().ToArray();
                return ordered[(int)Math.Ceiling(ordered.Length * .95) - 1];
            }

            void SampleViewport()
            {
                Assert.InRange(list.GetRealizedContainers().Count(), 1, 24);
                foreach (var row in VisibleRows()) visited.Add(row.Id);
            }

            IEnumerable<(string Id, double Top)> VisibleRows() => list.GetRealizedContainers()
                .Select(item => (Item: item, Top: item.TranslatePoint(default, viewport)?.Y ?? double.NaN))
                .Where(row => row.Top + row.Item.Bounds.Height > 0 && row.Top < viewport.Bounds.Height)
                .OrderBy(row => row.Top)
                .Select(row => (((InspectorRecentPost)row.Item.DataContext!).Id, row.Top));
        }
        finally
        {
            window.Close();
            stop.Cancel();
            await BooruTestSupport.WaitAsync(() => Volatile.Read(ref running) == 0 && list.PreviewGate.Free == 2,
                "canceled poster work to leave its slots");
            Layout(window);
        }
    });

    // Both Mac runners can have one long frame. On Apple Silicon the other
    // two allowed outliers must still fit in 100 ms. UI work stays at 50 ms.
    private static bool WithinScrollBudget(Architecture? mac, IReadOnlyList<double> frames, double longestPhase)
    {
        double worst = frames.Max();
        int overBudget = frames.Count(ms => ms > 50);
        return longestPhase <= 50 && (worst <= 50 || mac switch
        {
            Architecture.X64 => worst <= 300 && overBudget == 1,
            Architecture.Arm64 => worst <= 300 && overBudget is >= 1 and <= 3 && frames.Count(ms => ms > 100) <= 1,
            _ => false
        });
    }

    [Theory]
    [InlineData(false, 50, true, 50)]
    [InlineData(false, 1, false, 51)]
    [InlineData(true, 50, true, 300)]
    [InlineData(true, 1, false, 301)]
    [InlineData(true, 1, false, 284, 51)]
    [InlineData(true, 51, false, 284)]
    public void ScrollBudgetBoundsIsolatedDelaysAndStillRejectsSlowWork(
        bool intelMac, double longestPhase, bool expected, params int[] frames) =>
        Assert.Equal(expected, WithinScrollBudget(intelMac ? Architecture.X64 : null,
            frames.Select(ms => (double)ms).ToArray(), longestPhase));

    [Theory]
    [InlineData(50, true, 100, 100, 100)]
    [InlineData(10, true, 101)]
    [InlineData(50, true, 100, 300, 100)]
    [InlineData(10, false, 301)]
    [InlineData(10, false, 101, 50, 232)]
    [InlineData(10, false, 98, 98, 98, 98)]
    [InlineData(10, false, 51, 300, 52, 53)]
    [InlineData(51, false, 98, 98, 98)]
    public void AppleSiliconScrollBudgetBoundsFrameCountAndWork(
        double longestPhase, bool expected, params int[] frames) =>
        Assert.Equal(expected, WithinScrollBudget(Architecture.Arm64, frames.Select(ms => (double)ms).ToArray(), longestPhase));

    private static GalleryEntry EntryFor(MediaAssetSnapshot manifest, CapturedAttachment attachment, string id)
    {
        ResourceId thread = new("fixture", "g", "1");
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        return new(new(thread, manifest.Directory, asset.AssetId), manifest, asset,
            new CapturedPost(id, 1, PostFieldPresence.All), attachment, false, false);
    }

    private static byte[] PosterPng(int width, int height)
    {
        using SKBitmap image = new(width, height);
        image.Erase(new SKColor(32, 148, 212));
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void Layout(Window window)
    {
        BooruComponentDispatcher.DrainJobs();
        window.UpdateLayout();
        BooruComponentDispatcher.DrainJobs();
    }
}
