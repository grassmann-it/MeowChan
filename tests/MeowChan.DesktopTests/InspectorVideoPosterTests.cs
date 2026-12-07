using System.Collections.Concurrent;
using System.Diagnostics;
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
        InspectorPostMediaView media = new() { VideoPosters = new(gate), VideoController = controller, Width = 480 };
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClickingStartsTheInlinePlayerAndScrollingAwayPausesAndReleasesIt(bool mediaTab) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        GalleryEntry video = EntryFor(fixture.Snapshot, fixture.Attachment with { Width = 540, Height = 960 }, "1");
        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true, MaxPlayers = 1 });
        Grid tab = new() { RowDefinitions = new RowDefinitions("*,Auto") };
        ScrollViewer? scroll = null;
        InspectorMediaGrid? tiles = null;
        int galleryOpens = 0;
        if (mediaTab)
        {
            Panel transport = new();
            Grid.SetRow(transport, 1);
            tiles = new InspectorMediaGrid
            {
                Classes = { "inspector-media-grid" }, VideoController = controller, VideoTransportHost = transport
            };
            ScrollViewer.SetVerticalScrollBarVisibility(tiles, Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);
            tiles.FitSquareCellsToViewport();
            tiles.SetTileSize(132);
            tiles.SetEntries(Enumerable.Range(1, 60).Select(index => EntryFor(fixture.Snapshot, video.Attachment!, index.ToString())).ToArray(), 60);
            tiles.SetDecodePaused(false);
            tiles.OpenRequested += (_, _) => galleryOpens++;
            tab.Children.Add(tiles);
            tab.Children.Add(transport);
        }
        else
        {
            InspectorPostMediaView post = new() { VideoController = controller };
            post.Configure(null, () => (280, 4), null);
            post.SetEntries([video]);
            post.SetDecodePaused(false);
            post.OpenRequested += _ => galleryOpens++;
            scroll = new ScrollViewer
            {
                Content = new StackPanel { Children = { post, new Border { Height = 800 } } }
            };
            tab.Children.Add(scroll);
        }
        Window window = new() { Width = 460, Height = 430, Content = tab };
        TaskCompletionSource releaseNativeAdmission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object outgoing = new();
        try
        {
            window.Show();
            Layout(window);
            scroll ??= Assert.IsType<ScrollViewer>(tiles!.Scroll);
            var play = window.GetVisualDescendants().OfType<Button>().First(button =>
                button.Name == "ReaderInlineVideoPlay" && button.IsEffectivelyVisible && button.Bounds.Width > 0);
            Panel field = Assert.IsAssignableFrom<Panel>(play.GetVisualParent());
            Size posterSize = field.Bounds.Size;
            Point? posterOrigin = field.TranslatePoint(default, window);
            Point click = field.TranslatePoint(new Rect(posterSize).Center, window)!.Value;
            Assert.Equal(0, controller.LiveCount);
            Assert.Equal(0L, controller.Created);
            if (!mediaTab)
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

    [Fact]
    public void AnUnavailablePosterKeepsTheSameFieldAndShowsTheReportedDuration() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.InspectorPostMediaSlots);
        InspectorPostMediaView media = new()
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
                // in flight long enough to verify cancellation when that row leaves the viewport.
                if (token.WaitHandle.WaitOne(expanded ? 4000 : 70))
                {
                    Interlocked.Increment(ref cancellations);
                    if (expanded) expandedCanceled.TrySetResult(true);
                    token.ThrowIfCancellationRequested();
                }
                using MemoryStream stream = new(png, writable: false);
                return Task.FromResult(new InspectorVideoPoster(new Bitmap(stream), null));
            }
            finally { Interlocked.Decrement(ref running); }
        });
        list.MediaOpenRequested += (_, _) => activations++;
        list.SetDecodePaused(false);
        Window window = new() { Width = 390, Height = 425, Content = list };
        try
        {
            window.Show();
            Layout(window);
            ScrollViewer scroll = Assert.IsType<ScrollViewer>(list.Scroll);
            ScrollContentPresenter viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            Assert.True(list.FocusPosts());
            Layout(window);
            await BooruTestSupport.WaitAsync(() => concurrency.Contains(2), "both inspector decode slots active");
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Layout(window);

            HashSet<string> visited = [];
            List<double> frames = [];
            var phases = new List<ScrollWorkProbe.Sample[]>();
            SampleViewport();
            while (!visited.Contains(posts[^1].Id))
            {
                double requested = Math.Min(scroll.Offset.Y + 128, scroll.Extent.Height - scroll.Viewport.Height);
                Assert.True(requested > scroll.Offset.Y, "The scroll extent ended before the last video post appeared.");
                using (ScrollWorkProbe probe = new())
                {
                    long frameStart = Stopwatch.GetTimestamp();
                    scroll.Offset = new Vector(scroll.Offset.X, requested);
                    Layout(window);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                    frames.Add(Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds);
                    phases.Add(Enumerable.Range(0, (int)ScrollWorkProbe.Phase.Count)
                        .Select(phase => probe[(ScrollWorkProbe.Phase)phase]).ToArray());
                }
                double expected = Math.Min(requested, scroll.Extent.Height - scroll.Viewport.Height);
                Assert.InRange(scroll.Offset.Y, expected - 1, expected + 1);
                SampleViewport();
                await Task.Delay(8);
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
            await BooruTestSupport.WaitAsync(() => list.PreviewGate.Free == 2, "visible poster work to finish");
            Layout(window);
            var after = VisibleRows().First();
            Assert.Equal(anchor.Id, after.Id);
            Assert.InRange(after.Top, anchor.Top - 1, anchor.Top + 1);
            Assert.InRange(scroll.Offset.Y, settledOffset - 1, settledOffset + 1);
            Assert.Equal(posts.Length, visited.Count);
            Assert.True(expandedCanceled.Task.IsCompletedSuccessfully);
            Assert.True(cancellations > 0);
            Assert.Equal(2, concurrency.Max());
            Assert.Equal(0, onUi);
            Assert.Equal(0, activations);
            Assert.Equal(0L, controller.Created);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Panel>(), panel => panel.Name == "ReaderInlineVideoTransport");
            Assert.True(worst <= 50, $"Slowest UI scroll frame was {worst:F1} ms.");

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
            await BooruTestSupport.WaitAsync(() => list.PreviewGate.Free == 2, "canceled poster work to leave its slots");
            Layout(window);
        }
    });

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
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
