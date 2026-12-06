using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using SkiaSharp;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsDockScaleChecks
{
    private const int PostCount = 1000;
    private const int MediaCount = 3 * PostCount;
    private const string ThreadId = "980022000";
    private const string SecondThreadId = "980032000";

    internal static async Task SeedAsync(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile, lease);
        await SeedThreadAsync(archive, profile, ThreadId, 166);
        await SeedThreadAsync(archive, profile, SecondThreadId, 117);
    }

    private static async Task SeedThreadAsync(ArchiveCatalog archive, string profile, string threadId, byte color)
    {
        ResourceId thread = new("4chan", "g", threadId);
        int first = int.Parse(threadId, CultureInfo.InvariantCulture);
        string directory = Path.Combine(profile, "Downloads", "4chan", "g", threadId);
        Directory.CreateDirectory(directory);
        var entries = new Dictionary<string, object>(MediaCount, StringComparer.Ordinal);
        var posts = new CapturedPost[PostCount];
        using var bitmap = new SKBitmap(640, 480);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        for (int index = 0; index < posts.Length; index++)
        {
            CapturedAttachment[] attachments = new CapturedAttachment[3];
            for (int position = 0; position < attachments.Length; position++)
            {
                int sequence = index * attachments.Length + position;
                string media = sequence.ToString("D5", CultureInfo.InvariantCulture);
                string name = media + ".png";
                string source = "https://fixture.invalid/" + threadId + "/" + name;
                string path = Path.Combine(directory, name);
                canvas.Clear(new SKColor((byte)sequence, (byte)(sequence / 256), color));
                paint.Color = new SKColor(246, 209, 94);
                canvas.DrawCircle(80 + sequence % 480, 200 + position * 40, 130, paint);
                using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                byte[] bytes = encoded.ToArray();
                await File.WriteAllBytesAsync(path, bytes);
                entries.Add(name, new
                {
                    MediaIdentifier = media, Variant = "original", SourceUrl = source, FileName = name,
                    OriginalFileName = name, Length = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    Md5 = Convert.ToBase64String(MD5.HashData(bytes))
                });
                attachments[position] = new CapturedAttachment(position, media, Url: source, OriginalFileName: name)
                    { Width = 640, Height = 480 };
            }
            string postId = (first + index).ToString(CultureInfo.InvariantCulture);
            posts[index] = new CapturedPost(postId, index, PostFieldPresence.All,
                Html: "Locally captured post " + postId, Attachments: attachments);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = entries }));
        await archive.CapturePreservingRevisionsAsync(new(thread, "https://boards.4chan.org/g/thread/" + threadId, "Downloads dock scale",
            ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, posts));
    }

    internal static async Task RunAsync(MainWindow window)
    {
        await WorkViewCaptures.ResizeAsync(window, 1280, 720);
        BottomDockHost dock = window.DownloadsDock;
        dock.Close();
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        if (inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("InspectorCloseButton")!);

        DesktopThreadEntry entry = SnapshotFixtures.Thread(980022000, ThreadId, "Downloads dock scale", MediaCount, MediaCount);
        DesktopThreadEntry second = SnapshotFixtures.Thread(980032000, SecondThreadId, "Downloads dock media scale", MediaCount, MediaCount);
        await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window, [entry, second], []);
        DataGrid threads = window.FindControl<DataGrid>("ThreadsDataGrid")!;
        threads.SelectedItem = rows.Threads[0];
        await Program.WaitUntilAsync(() => window.SelectedThreadsForTests().Length == 1);

        var posts = window.FindControl<ListBox>("InspectorRecentList")!;
        var media = window.FindControl<ListBox>("InspectorMediaGrid")!;
        var reads = window.InspectorReads;
        long before = reads.FullReads + reads.ExcerptReads + reads.ManifestReads;
        await NextFrameAsync(window);
        Require(reads.FullReads + reads.ExcerptReads + reads.ManifestReads == before, "The closed Downloads dock read the archive.");

        (double postsOpen, double postsFrame) = await MeasureTabAsync(window, dock, MainWindow.DockPostsTab, posts);
        dock.Close();
        threads.SelectedItem = rows.Threads[1];
        long excerpts = reads.ExcerptReads;
        (double mediaOpen, double mediaFrame) = await MeasureTabAsync(window, dock, MainWindow.DockMediaTab, media);
        Require(reads.ExcerptReads == excerpts, "Opening Media with the right inspector closed read a post excerpt.");
        Console.WriteLine(FormattableString.Invariant(
            $"Downloads dock 1000/3000: posts first={postsOpen:F1} ms, frames={postsFrame:F1} ms; media first={mediaOpen:F1} ms, frames={mediaFrame:F1} ms."));
        await CheckLayoutMatrixAsync(window, dock, posts, inspector);
        await CheckArchiveRecyclingAsync(window);
        Require(postsOpen <= 100 && mediaOpen <= 100, "Cold first-image latency exceeded 100 ms.");
        Require(postsFrame <= 50 && mediaFrame <= 50, "A scrolling frame gap exceeded 50 ms.");
    }

    private static async Task CheckLayoutMatrixAsync(MainWindow window, BottomDockHost dock, ListBox posts, Border inspector)
    {
        if (!inspector.IsVisible) SmokeActionClick.Execute(window.FindControl<Button>("DetailsToggleButton")!);
        string originalTheme = window.SessionHost.Config.Theme;
        var column = window.FindControl<Grid>("WorkspaceContentGrid")!.ColumnDefinitions[2];
        GridLength originalWidth = column.Width;
        try
        {
            foreach (string theme in new[] { "Dark", "Light" })
            {
                await WorkViewCaptures.SetThemeAsync(window, theme);
                ThemeVariant variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
                foreach (int width in new[] { 288, 480 })
                {
                    column.Width = new GridLength(width);
                    dock.SelectTab(MainWindow.DockPostsTab);
                    dock.Open();
                    await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant
                        && Math.Abs(inspector.Bounds.Width - width) < 1 && posts.IsEffectivelyVisible && posts.ItemCount > 4);
                    posts.ScrollIntoView(0);
                    await NextFrameAsync(window);
                    ScrollContentPresenter viewport = posts.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
                    int fullyVisible = posts.GetRealizedContainers().OfType<ListBoxItem>().Count(row =>
                        row.TranslatePoint(default, viewport) is { } location && location.Y >= -1
                        && location.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
                    Require(fullyVisible >= 4, $"{theme}, {width} DIP: only {fullyVisible} fully visible posts at 1280 × 720.");
                    Program.CaptureWindow(window, $"downloads-dock-1280x720-{width}-{theme.ToLowerInvariant()}.png");
                }
            }
        }
        finally
        {
            column.Width = originalWidth;
            await WorkViewCaptures.SetThemeAsync(window, originalTheme);
        }
    }

    private static async Task CheckArchiveRecyclingAsync(MainWindow window)
    {
        await WorkViewCaptures.OpenArchiveAsync(window);
        ArchivePage page = window.ArchivePage;
        ResourceId thread = new("4chan", "g", ThreadId);
        await page.LoadThreadAsync(thread);
        string filtered = (int.Parse(ThreadId, CultureInfo.InvariantCulture) + 980).ToString(CultureInfo.InvariantCulture);
        await Program.WaitUntilAsync(() => page.PostFilters?.Current?.CanWrite == true);
        await page.PostFilters!.SetHiddenPostsActionAsync(HiddenPostsAction.Stub);
        Require(await page.HidePostAsync(thread, filtered, replies: false), "The Archive post filter could not be saved.");
        await Program.WaitUntilAsync(() => page.VisibleThreadProjection?.IsConcealed(filtered) == true);
        page.FindControl<TabControl>("ArchiveContentTabs")!.SelectedIndex = ArchiveDockRules.MediaTabIndex;
        page.Dock.Open();
        ListBox? list = null;
        await Program.WaitUntilAsync(() =>
        {
            list = page.Dock.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(control => control.Name == "ArchiveDockPosts");
            return list?.ItemCount == PostCount;
        });
        ListBox posts = list!;
        foreach (int index in new[] { 4, 240, 560, 980 })
        {
            posts.ScrollIntoView(index);
            var expected = (ArchiveDockPostLine)posts.Items[index]!;
            await Program.WaitUntilAsync(() => posts.ContainerFromIndex(index) is ListBoxItem);
            var container = (ListBoxItem)posts.ContainerFromIndex(index)!;
            StackPanel row = container.GetVisualDescendants().OfType<StackPanel>()
                .Single(panel => Equals(panel.DataContext, expected) && panel.Children.Count == 2
                    && panel.Children.All(child => child is TextBlock));
            Require(AutomationProperties.GetName(row) == expected.Description && Equals(ToolTip.GetTip(row), expected.Description)
                && ((TextBlock)row.Children[0]).Text == expected.Header && ((TextBlock)row.Children[1]).Text == expected.Body,
                "A recycled Archive dock row described a different post from its selection.");
        }
        posts.SelectedIndex = 980;
        var selected = (ArchiveDockPostLine)posts.SelectedItem!;
        Require(selected.PostId == filtered && selected.Body.Length == 0 && selected.MediaCount == 0
            && !selected.Description.Contains("Locally captured", StringComparison.Ordinal),
            "The Archive dock leaked filtered post content through its row, tooltip, or accessible name.");
        posts.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Program.WaitUntilAsync(() => page.FindControl<ListBox>("ArchivePosts")!.SelectedItem is ArchivePostRow post
            && post.Id == selected.PostId && post.IsStub);
    }

    private static async Task<(double Open, double Frame)> MeasureTabAsync(MainWindow window, BottomDockHost dock,
        string tab, ListBox list)
    {
        dock.SelectTab(tab);
        await NextFrameAsync(window);
        long opened = Stopwatch.GetTimestamp();
        dock.Open();
        long painted;
        do
        {
            painted = await NextFrameAsync(window);
            Require(Stopwatch.GetElapsedTime(opened, painted) < TimeSpan.FromSeconds(5), "No Downloads dock thumbnail became visible.");
        }
        while (!list.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible && image.Source is Bitmap
            && image.Bounds.Width > 0 && image.Bounds.Height > 0));

        ScrollViewer scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        double maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        Require(maximum > 0, "The Downloads list has no scrollable extent.");
        long previous = await NextFrameAsync(window);
        double worst = 0;
        for (int step = 1; step <= 40; step++)
        {
            scroll.Offset = new Vector(scroll.Offset.X, maximum * step / 40);
            long timestamp = await NextFrameAsync(window);
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(previous, timestamp).TotalMilliseconds);
            previous = timestamp;
        }
        return (Stopwatch.GetElapsedTime(opened, painted).TotalMilliseconds, worst);
    }

    private static Task<long> NextFrameAsync(Window window)
    {
        var frame = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.RequestAnimationFrame(_ => Dispatcher.UIThread.Post(
            () => frame.TrySetResult(Stopwatch.GetTimestamp()), DispatcherPriority.Render));
        return frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
