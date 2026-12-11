using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsBottomDockScaleChecks
{
    private const int PostCount = 1_000;
    private const int MediaPerPost = 3;
    private const int MediaCount = PostCount * MediaPerPost;
    private const long FirstPost = 720000000;
    private const string ThreadTitle = "BD-07 archived thread";
    private static readonly ResourceId ThreadId = new("4chan", "g", FirstPost.ToString(CultureInfo.InvariantCulture));
    private static readonly TimeSpan FrameDeadline = TimeSpan.FromSeconds(5);

    internal static async Task SeedAsync(string profile)
    {
        string directory = Path.Combine(profile, "Downloads", "4chan", ThreadId.Board, ThreadId.Thread!);
        Directory.CreateDirectory(directory);
        Dictionary<string, object> entries = new(MediaCount, StringComparer.Ordinal);
        CapturedPost[] posts = new CapturedPost[PostCount];
        DateTimeOffset epoch = DateTimeOffset.UnixEpoch.AddYears(50);
        for (int ordinal = 0; ordinal < PostCount; ordinal++)
        {
            long number = FirstPost + ordinal;
            string postId = number.ToString(CultureInfo.InvariantCulture);
            CapturedAttachment[] attachments = new CapturedAttachment[MediaPerPost];
            for (int position = 0; position < attachments.Length; position++)
            {
                int index = ordinal * MediaPerPost + position;
                string mediaId = index.ToString("D4", CultureInfo.InvariantCulture);
                string name = mediaId + ".png";
                string url = "https://offline.invalid/dock/" + name;
                string path = Path.Combine(directory, name);
                byte[] bytes = DrawPreview(index);
                await File.WriteAllBytesAsync(path, bytes);
                entries.Add(name, new
                {
                    MediaIdentifier = mediaId, SourceUrl = url, FileName = name, Length = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                });
                attachments[position] = new CapturedAttachment(position, mediaId, Url: url, OriginalFileName: name, PlannedPath: path);
            }
            string quote = ordinal == 0 ? "" : $"<a href='#p{number - 1}'>&gt;&gt;{number - 1}</a><br>";
            posts[ordinal] = new CapturedPost(postId, ordinal, PostFieldPresence.All, epoch.AddMinutes(ordinal),
                Html: quote + $"Archived message {postId} with several local attachments.", Attachments: attachments);
        }

        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        CapturedPost[] bound = await StrictMediaFixture.BindAsync(directory, ThreadId, posts);
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(ThreadId, $"https://boards.4chan.org/g/thread/{ThreadId.Thread}",
            ThreadTitle, ThreadSourceState.Archived, epoch.AddDays(1), directory, bound));
    }

    private static byte[] DrawPreview(int index)
    {
        using SKBitmap bitmap = new(640 + index % 4 * 96, 360 + index % 5 * 48);
        using SKCanvas canvas = new(bitmap);
        canvas.Clear(new SKColor((byte)index, (byte)(index / 256 * 19), (byte)(index % 127 + 64)));
        using SKPaint paint = new() { Color = SKColors.White, IsAntialias = true };
        canvas.DrawCircle(bitmap.Width / 2f, bitmap.Height / 2f, 50 + index % 60, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    internal static async Task RunAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1000, 730);
        var body = window.FindControl<Grid>("WorkspaceBody")!;
        var host = window.FindControl<Grid>("WorkspaceContentGrid")!;
        var inspector = window.FindControl<Border>("WorkspaceInspector")!;
        var toggle = window.FindControl<Button>("DetailsToggleButton")!;
        var entry = SnapshotFixtures.Thread(980000007, ThreadId.Thread!, ThreadTitle, MediaCount, MediaCount, board: ThreadId.Board);
        await using var rows = await SyntheticShellRows.CreateAsync(window, [entry]);
        var threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        threads.SelectedItem = rows.Threads[0];
        Require(!inspector.IsEffectivelyVisible && host.RowDefinitions[2].Height.Value == 0,
            "Thread selection opened a detail surface before the cold open.");

        var grid = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
        Require(grid.ItemCount == 0, "Media loaded before the cold open.");
        Compositor compositor = ElementComposition.GetElementVisual(window)?.Compositor
            ?? throw new InvalidOperationException("The native smoke window has no compositor.");
        long opened = Stopwatch.GetTimestamp();
        WorkViewCaptures.Click(toggle);
        var previewTabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        await Program.WaitUntilAsync(() => previewTabs.IsEffectivelyVisible);
        long firstFrame = await WaitForFirstImageAsync(compositor, grid, opened);
        double openMs = Stopwatch.GetElapsedTime(opened, firstFrame).TotalMilliseconds;
        Console.WriteLine($"BD-07 {PostCount} posts, {MediaCount} files: cold open to rendered image {openMs:F1} ms");
        Require(ReferenceEquals(inspector.GetVisualParent(), host) && Grid.GetRow(inspector) == 2,
            "Auto at 800 DIP did not place details below the list.");
        Require(threads.Bounds.Height > 0, "Opening details obscured the thread table.");

        await Program.WaitUntilAsync(() => grid.ItemCount == MediaCount);
        double mediaMs = await MeasureScrollFramesAsync(compositor, grid);

        previewTabs.SelectedItem = window.FindControl<TabItem>("InspectorPostTab");
        var posts = window.FindControl<ListBox>("InspectorRecentList")!;
        await Program.WaitUntilAsync(() => posts.IsEffectivelyVisible && posts.ItemCount >= Config.InspectorPostLimitMaximum
            && window.InspectorSplitMedia.IsEffectivelyVisible);
        double postsMs = await MeasureScrollFramesAsync(compositor, posts);
        Console.WriteLine($"BD-07 largest rendered frame interval: media {mediaMs:F1} ms, posts {postsMs:F1} ms");

        Require(openMs <= 100, $"Cold open took {openMs:F1} ms. Budget: 100 ms.");
        Require(Math.Max(mediaMs, postsMs) <= 50, $"Scroll frames took up to {Math.Max(mediaMs, postsMs):F1} ms.");

        await WorkViewCaptures.ResizeAsync(window, 1280, 720);
        await Program.WaitUntilAsync(() => ReferenceEquals(inspector.GetVisualParent(), host) && Grid.GetRow(inspector) == 0
            && inspector.IsEffectivelyVisible && posts.IsEffectivelyVisible);
        window.SessionHost.Config.ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom;
        foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720), (1000, 730), (800, 600) })
        {
            bool compact = width <= 1000;
            window.SessionHost.Config.DownloadsDetailsDockSize = compact ? DetailsDockSize.Compact : DetailsDockSize.Half;
            await WorkViewCaptures.ResizeAsync(window, width, height);
            var grip = window.FindControl<Control>("DownloadsDetailsGrip")!;
            var header = window.FindControl<Border>("InspectorPreviewHeader")!;
            var progress = window.FindControl<Control>("InspectorProgressBar")!;
            var slot = window.FindControl<Grid>("InspectorPreviewSlot")!;
            await Program.WaitUntilAsync(() => ReferenceEquals(inspector.GetVisualParent(), host) && Grid.GetRow(inspector) == 2
                && posts.IsEffectivelyVisible && grip.IsEffectivelyVisible && (compact
                    ? !window.InspectorSplitMedia.IsEffectivelyVisible
                    : window.InspectorSplitMedia.IsEffectivelyVisible && window.InspectorSplitMedia.Frame.Bounds.Width > 0));
            Rect list = BoundsIn(threads, body);
            Rect media = BoundsIn(compact ? posts : window.InspectorSplitMedia, body);
            Require(list.Bottom <= media.Top + 1 && media.Right <= body.Bounds.Width + 1
                && media.Bottom <= body.Bounds.Height + 1, $"The preview overlaps the list or overflows at {width} DIP.");
            if (!compact)
            {
                // r87: the Posts stage carries the shared 40 DIP stage bar under the picture, inside the details.
                MediaStageBar splitBar = window.FindControl<Grid>("InspectorSplitPane")!.GetVisualDescendants().OfType<MediaStageBar>().Single();
                Require(splitBar.Name == "InspectorSplitBar", $"The Posts stage bar is missing at {width} DIP.");
                if (splitBar.IsEffectivelyVisible)
                {
                    Rect bar = BoundsIn(splitBar, body);
                    Require(Math.Abs(bar.Height - MediaStageBar.Height40) <= 1
                        && (bar.Left >= media.Right - 1 || bar.Top >= media.Bottom - 1)
                        && bar.Bottom <= body.Bounds.Height + 1, $"The Posts stage bar overlaps the picture or overflows at {width} DIP.");
                }
                Require(!window.InspectorSplitMedia.StripVisible, $"The Posts stage still shows a filmstrip at {width} DIP.");
            }
            Require(BoundsIn(header, inspector).Top - BoundsIn(progress, inspector).Bottom <= 9
                && Math.Abs(BoundsIn(slot, inspector).Bottom - inspector.Bounds.Height) <= 1,
                $"Details left extra space at {width} DIP.");
            var title = window.FindControl<Control>("InspectorThreadTitleLink")!;
            var close = window.FindControl<Control>("InspectorCloseButton")!;
            Require(grip.Bounds.Height >= 7.5 && Math.Abs(BoundsIn(title, inspector).Center.Y - BoundsIn(close, inspector).Center.Y) <= 3,
                $"The bottom grip or single-line header is missing at {width} DIP.");
            if (compact) Require(slot.Bounds.Height >= 80, $"Compact details leave too little content at {width} DIP.");
            Require(!body.GetVisualDescendants().OfType<BottomDockHost>().Any(),
                $"The Downloads detail panel still uses a bottom dock at {width} DIP.");
            Program.CaptureWindow(window, $"downloads-bottom-dock-{width}x{height}.png");
        }

        TabItem infoTab = window.FindControl<TabItem>("InspectorInfoTab")!;
        previewTabs.SelectedItem = infoTab;
        var info = window.FindControl<ScrollViewer>("InspectorInfoBody")!;
        await Program.WaitUntilAsync(() => info.IsEffectivelyVisible && info.Bounds.Height > 0 && !posts.IsEffectivelyVisible);
        var tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        tabs.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        await Program.WaitUntilAsync(() => !inspector.IsEffectivelyVisible);
        tabs.SelectedIndex = 0;
        await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && info.IsEffectivelyVisible);
        Require(ReferenceEquals(previewTabs.SelectedItem, infoTab), "Changing the Downloads page lost the selected detail tab.");

        Require(infoTab.Focus(), "The Info tab could not take focus.");
        Press(infoTab, Key.Escape);
        await Program.WaitUntilAsync(() => !inspector.IsEffectivelyVisible && threads.IsKeyboardFocusWithin);
        Require(host.RowDefinitions[1].Height.Value == 0 && host.RowDefinitions[2].Height.Value == 0,
            "Closing Details left a reserved row.");
    }

    private static Rect BoundsIn(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void Press(Control target, Key key) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    private static async Task<long> WaitForFirstImageAsync(Compositor compositor, ListBox grid, long opened)
    {
        while (Stopwatch.GetElapsedTime(opened) < FrameDeadline)
        {
            var frame = await ObserveFrameAsync(compositor, () => HasImageInViewport(grid));
            if (frame.Observed) return frame.Timestamp;
        }
        throw new TimeoutException("BD-07: no visible image reached a rendered frame.");
    }

    private static bool HasImageInViewport(ListBox grid) =>
        grid.IsEffectivelyVisible && grid.GetVisualDescendants().OfType<Image>().Any(image =>
            image is { Source: Bitmap, IsEffectivelyVisible: true } && image.Bounds.Width > 0 && image.Bounds.Height > 0
            && image.TranslatePoint(default, grid) is { } origin
            && new Rect(grid.Bounds.Size).Intersects(new Rect(origin, image.Bounds.Size)));

    private static async Task<double> MeasureScrollFramesAsync(Compositor compositor, ListBox list)
    {
        ScrollViewer? scroll = null;
        await Program.WaitUntilAsync(() =>
        {
            scroll = list.Scroll as ScrollViewer;
            return scroll != null && scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height;
        });
        ScrollViewer viewer = scroll!;
        double extent = viewer.Extent.Height - viewer.Viewport.Height;
        double step = viewer.Viewport.Height / 4;
        double worst = 0;
        const int frames = 24;
        double sweep = Math.Min(extent, step * frames);
        // Exercise both ends of each actual list, with one scroll update per rendered frame.
        foreach (double start in new[] { 0, extent - sweep })
        {
            viewer.Offset = new Vector(viewer.Offset.X, start);
            var previous = await ObserveFrameAsync(compositor);
            for (int frame = 1; frame <= frames; frame++)
            {
                viewer.Offset = new Vector(viewer.Offset.X, start + sweep * frame / frames);
                var next = await ObserveFrameAsync(compositor);
                worst = Math.Max(worst, Stopwatch.GetElapsedTime(previous.Timestamp, next.Timestamp).TotalMilliseconds);
                previous = next;
            }
        }
        Require(viewer.Offset.Y > 0, "The production scroll viewport did not move.");
        return worst;
    }

    private static Task<(long Timestamp, bool Observed)> ObserveFrameAsync(Compositor compositor, Func<bool>? observe = null)
    {
        var result = new TaskCompletionSource<(long, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var batch = compositor.RequestCompositionBatchCommitAsync();
        compositor.RequestCompositionUpdate(() =>
        {
            try { _ = CompleteAsync(observe?.Invoke() ?? false); }
            catch (Exception error) { result.TrySetException(error); }
        });
        return result.Task.WaitAsync(FrameDeadline);

        async Task CompleteAsync(bool observed)
        {
            try
            {
                await batch.Rendered.WaitAsync(FrameDeadline).ConfigureAwait(false);
                result.TrySetResult((Stopwatch.GetTimestamp(), observed));
            }
            catch (Exception error) { result.TrySetException(error); }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
