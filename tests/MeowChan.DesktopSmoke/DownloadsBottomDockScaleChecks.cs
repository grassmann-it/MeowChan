using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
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
        await WorkViewCaptures.ResizeAsync(window, 1440, 900);
        var dock = window.GetVisualDescendants().OfType<BottomDockHost>()
            .SingleOrDefault(host => host.Name == "DownloadsBottomDock")
            ?? throw new InvalidOperationException("BD-07 requires the integrated Downloads bottom dock.");
        var inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (inspector.IsEffectivelyVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        await Program.WaitUntilAsync(() => dock.Plan.IsRail && dock.ActiveTabId == "media" && !inspector.IsEffectivelyVisible);
        var entry = SnapshotFixtures.Thread(980000007, ThreadId.Thread!, ThreadTitle, MediaCount, MediaCount, board: ThreadId.Board);
        await using var rows = await SyntheticShellRows.CreateAsync(window, [entry]);
        var threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        threads.SelectedItem = rows.Threads[0];
        Require(dock.Plan.IsRail && !inspector.IsEffectivelyVisible, "Thread selection opened a preview surface before the cold open.");

        var grid = window.FindControl<InspectorMediaGrid>("InspectorMediaGrid")!;
        Require(grid.ItemCount == 0, "Media loaded before the cold open.");
        Compositor compositor = ElementComposition.GetElementVisual(window)?.Compositor
            ?? throw new InvalidOperationException("The native smoke window has no compositor.");
        var mediaTab = dock.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "BottomDockTab_media");
        long opened = Stopwatch.GetTimestamp();
        WorkViewCaptures.Click(mediaTab);
        long firstFrame = await WaitForFirstImageAsync(compositor, grid, opened);
        double openMs = Stopwatch.GetElapsedTime(opened, firstFrame).TotalMilliseconds;
        Console.WriteLine($"BD-07 {PostCount} posts, {MediaCount} files: cold open to rendered image {openMs:F1} ms");

        await Program.WaitUntilAsync(() => grid.ItemCount == Config.InspectorTileCountMaximum);
        double mediaMs = await MeasureScrollFramesAsync(compositor, grid);

        var postsTab = dock.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "BottomDockTab_posts");
        WorkViewCaptures.Click(postsTab);
        var posts = window.FindControl<ListBox>("InspectorRecentList")!;
        await Program.WaitUntilAsync(() => posts.IsEffectivelyVisible && posts.ItemCount >= Config.InspectorPostLimitMaximum);
        double postsMs = await MeasureScrollFramesAsync(compositor, posts);
        Console.WriteLine($"BD-07 largest rendered frame interval: media {mediaMs:F1} ms, posts {postsMs:F1} ms");

        Require(openMs <= 100, $"Cold open took {openMs:F1} ms. Budget: 100 ms.");
        Require(Math.Max(mediaMs, postsMs) <= 50, $"Scroll frames took up to {Math.Max(mediaMs, postsMs):F1} ms. Budget: 50 ms.");
    }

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
