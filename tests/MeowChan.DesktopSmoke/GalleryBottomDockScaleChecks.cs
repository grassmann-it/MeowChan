using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopSmoke;

// Root dispatch only: MEOWCHAN_GALLERY_BOTTOM_DOCK_SCALE_ONLY.
// BD-08 scale and data-lifecycle smoke in the real MainWindow gallery with 1,000 posts and 3,000 media:
// - Starts on the 32 DIP rail with zero realization of the Posts tab.
// - Opening the dock measures first rendered row/frame <= 100 ms.
// - Scrolling across 1,000 posts and 3,000 media measures every step <= 50 ms with bounded virtualization
//   and no outer ScrollViewer wrapping BottomDockBody.
// - Switching from Thread A (1,000 posts) to Thread B (5 posts) clears stale Thread A rows completely.
internal static class GalleryBottomDockScaleChecks
{
    private const int PostCount = 1_000;
    private const int MediaPerPost = 3;
    private const int MediaCount = PostCount * MediaPerPost;
    private const int RealizationCeiling = 100;
    private const double FirstDisplayBudgetMs = 100.0;
    private const double ScrollStepBudgetMs = 50.0;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(45);
    internal static readonly ResourceId LargeThreadId = new("4chan", "g", "8600");
    internal static readonly ResourceId SmallThreadId = new("4chan", "g", "8601");

    internal static async Task SeedAsync(string profile)
    {
        await SeedThreadAsync(profile, LargeThreadId, "ScaleThreadA", "ScaleA", 860000, PostCount, MediaPerPost);
        await SeedThreadAsync(profile, SmallThreadId, "ScaleThreadB", "ScaleB", 861000, 5, 1);
    }

    internal static async Task RunAsync(MainWindow window)
    {
        string originalLanguage = Texts.Language;
        Size originalSize = window.ClientSize;
        try
        {
            Texts.SetLanguage("en");
            await ResizeWindowAsync(window, 1280, 720);
            await window.OpenGalleryAsync(LargeThreadId);

            ContentControl galleryHost = window.FindControl<ContentControl>("GalleryHost")!;
            await UntilAsync(() => galleryHost.Content is GalleryViewer);
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            await UntilAsync(() => viewer.Filmstrip.Count == MediaCount);
            await LayoutAsync(window);

            BottomDockHost dock = viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>().SingleOrDefault()
                ?? throw new InvalidOperationException("GalleryViewer does not host a BottomDockHost (BD-08 candidate required).");
            BottomDockTab postsTab = FindTab(dock, "post");
            BottomDockTab mediaTab = FindTab(dock, "media");
            Border dockBody = Find<Border>(dock, "BottomDockBody");
            Compositor compositor = ElementComposition.GetElementVisual(window)?.Compositor
                ?? throw new InvalidOperationException("The gallery smoke window has no compositor.");

            // 1. Rail starts with zero Posts tab realization.
            Require(dock.Plan.IsRail, $"Expected gallery dock to start on rail, got {dock.Plan.Placement.Mode}.");
            Require(!dock.IsTabRealized(postsTab.Id), "Posts tab must not realize while resting on the rail.");

            // 2. Open Posts tab -> first displayed row <= 100 ms, virtualized, no outer ScrollViewer.
            long openedPosts = Stopwatch.GetTimestamp();
            dock.Open(postsTab.Id, focusDock: true);
            await WaitForRenderedContentAsync(compositor, () => CountRealizedRows(dockBody) >= 4);
            double firstPostsMs = Stopwatch.GetElapsedTime(openedPosts).TotalMilliseconds;
            Require(firstPostsMs <= FirstDisplayBudgetMs,
                $"BD-08 scale bar breached (Posts first display): {firstPostsMs:0.0} ms > {FirstDisplayBudgetMs:0} ms.");

            Require(!dockBody.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, dock)).Any(a => a is ScrollViewer),
                "BottomDockBody must not sit inside an outer ScrollViewer.");
            int realizedPostsBeforeScroll = CountRealizedRows(dockBody);
            Require(realizedPostsBeforeScroll > 0 && realizedPostsBeforeScroll < RealizationCeiling,
                $"Posts virtualization breached: {realizedPostsBeforeScroll} realized containers for {PostCount} posts.");

            // 3. Scroll across all 1,000 posts -> every step <= 50 ms and bounded realization.
            ListBox postsList = dockBody.GetVisualDescendants().OfType<ListBox>().FirstOrDefault()
                ?? throw new InvalidOperationException("Posts tab did not render a virtualized ListBox.");
            double worstPostScrollMs = await MeasurePostScrollAsync(compositor, postsList, PostCount);
            Require(worstPostScrollMs <= ScrollStepBudgetMs,
                $"BD-08 scale bar breached (Posts scroll step): {worstPostScrollMs:0.0} ms > {ScrollStepBudgetMs:0} ms.");
            int realizedPostsAfterScroll = CountRealizedRows(dockBody);
            Require(realizedPostsAfterScroll > 0 && realizedPostsAfterScroll < RealizationCeiling,
                $"Posts virtualization breached after scroll: {realizedPostsAfterScroll} realized containers.");

            // 4. Switch to Media tab (3,000 media) -> first frame <= 100 ms, every scroll step <= 50 ms, bounded live tiles.
            long openedMedia = Stopwatch.GetTimestamp();
            dock.SelectTab(mediaTab.Id);
            await WaitForRenderedContentAsync(compositor, () => HasFilmstripImage(dockBody, viewer.Filmstrip));
            double firstMediaMs = Stopwatch.GetElapsedTime(openedMedia).TotalMilliseconds;
            Require(firstMediaMs <= FirstDisplayBudgetMs,
                $"BD-08 scale bar breached (Media first display): {firstMediaMs:0.0} ms > {FirstDisplayBudgetMs:0} ms.");

            double worstMediaScrollMs = await MeasureFilmstripScrollAsync(compositor, viewer.Filmstrip);
            Require(worstMediaScrollMs <= ScrollStepBudgetMs,
                $"BD-08 scale bar breached (Media scroll step): {worstMediaScrollMs:0.0} ms > {ScrollStepBudgetMs:0} ms.");
            int liveTiles = viewer.Filmstrip.LiveTileIndices.Count;
            Require(liveTiles > 0 && liveTiles < RealizationCeiling,
                $"Filmstrip virtualization breached for {MediaCount} media: {liveTiles} live tiles.");

            // 5. Switch from Thread A to Thread B: no stale ScaleA rows remain in Posts tab.
            await window.OpenGalleryAsync(SmallThreadId);
            await UntilAsync(() => galleryHost.Content is GalleryViewer v && v.Filmstrip.Count == 5);
            GalleryViewer viewerB = (GalleryViewer)galleryHost.Content!;
            BottomDockHost dockB = viewerB.GetGalleryVisualDescendants().OfType<BottomDockHost>().Single();
            BottomDockTab postsTabB = FindTab(dockB, "post");
            Border dockBodyB = Find<Border>(dockB, "BottomDockBody");
            if (!dockB.Plan.IsBodyOpen) dockB.Open(postsTabB.Id, focusDock: false);
            else dockB.SelectTab(postsTabB.Id);
            await LayoutAsync(window);

            await UntilAsync(() => VisibleText(dockBodyB).Contains("ScaleB", StringComparison.Ordinal));
            Require(!VisibleText(dockBodyB).Contains("ScaleA", StringComparison.Ordinal),
                "Stale Thread A post rows remained visible after switching to Thread B.");

            Console.WriteLine("SMOKE gallery bottom dock scale PASS: " + JsonSerializer.Serialize(new
            {
                posts = PostCount,
                media = MediaCount,
                firstPostsMs = Math.Round(firstPostsMs, 2),
                worstPostScrollMs = Math.Round(worstPostScrollMs, 2),
                realizedPostsBeforeScroll,
                realizedPostsAfterScroll,
                firstMediaMs = Math.Round(firstMediaMs, 2),
                worstMediaScrollMs = Math.Round(worstMediaScrollMs, 2),
                liveTiles
            }));
        }
        finally
        {
            Texts.SetLanguage(originalLanguage);
            window.WindowState = WindowState.Normal;
            window.Width = originalSize.Width;
            window.Height = originalSize.Height;
        }
    }

    private static async Task<double> MeasurePostScrollAsync(Compositor compositor, ListBox list, int count)
    {
        double worst = 0;
        for (int step = 1; step <= 20; step++)
        {
            int index = step * (count - 1) / 20;
            Stopwatch watch = Stopwatch.StartNew();
            list.ScrollIntoView(index);
            await ObserveFrameAsync(compositor);
            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
        }
        return worst;
    }

    private static async Task<double> MeasureFilmstripScrollAsync(Compositor compositor, GalleryFilmstrip filmstrip)
    {
        double maxOffset = GalleryFilmstripPlan.MaximumOffset(
            filmstrip.Count, filmstrip.TileSize, Math.Max(1, filmstrip.ViewportWidth), filmstrip.TileGapSize);
        double worst = 0;
        for (int step = 1; step <= 20; step++)
        {
            double offset = maxOffset * step / 20.0;
            Stopwatch watch = Stopwatch.StartNew();
            filmstrip.ScrollTo(offset);
            await ObserveFrameAsync(compositor);
            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
        }
        return worst;
    }

    private static bool HasFilmstripImage(Border dockBody, GalleryFilmstrip filmstrip) =>
        dockBody.IsVisualAncestorOf(filmstrip) && filmstrip.GetVisualDescendants().OfType<Image>().Any(image =>
            image is { Source: Bitmap, IsEffectivelyVisible: true }
            && image.Bounds.Width > 0 && image.Bounds.Height > 0
            && image.TranslatePoint(default, filmstrip) is { } origin
            && new Rect(filmstrip.Bounds.Size).Intersects(new Rect(origin, image.Bounds.Size)));

    private static async Task WaitForRenderedContentAsync(Compositor compositor, Func<bool> observe)
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < Deadline)
            if (await ObserveFrameAsync(compositor, observe)) return;
        throw new TimeoutException("Gallery bottom dock content did not reach a rendered frame.");
    }

    private static async Task<bool> ObserveFrameAsync(Compositor compositor, Func<bool>? observe = null)
    {
        var observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var batch = compositor.RequestCompositionBatchCommitAsync();
        compositor.RequestCompositionUpdate(() =>
        {
            try { observed.TrySetResult(observe?.Invoke() ?? true); }
            catch (Exception error) { observed.TrySetException(error); }
        });
        bool contentVisible = await observed.Task.WaitAsync(Deadline);
        await batch.Rendered.WaitAsync(Deadline);
        return contentVisible;
    }

    private static async Task SeedThreadAsync(string profile, ResourceId threadId, string folderName,
        string marker, int basePostNo, int postCount, int mediaPerPost)
    {
        string mediaDir = Path.Combine(profile, folderName);
        Directory.CreateDirectory(mediaDir);

        byte[][] palette =
        [
            TinyPng(new SKColor(65, 105, 195)),
            TinyPng(new SKColor(75, 155, 110)),
            TinyPng(new SKColor(190, 120, 65)),
            TinyPng(new SKColor(145, 85, 165))
        ];
        string[] paletteSha = palette.Select(bytes => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()).ToArray();
        string[] paletteMd5 = palette.Select(bytes => Convert.ToBase64String(MD5.HashData(bytes))).ToArray();

        Dictionary<string, object> entries = new(postCount * mediaPerPost);
        Dictionary<string, object> assets = new(postCount * mediaPerPost);
        Dictionary<string, MediaAttachmentBinding> bindings = new(postCount * mediaPerPost);
        List<CapturedPost> posts = new(postCount);

        for (int p = 0; p < postCount; p++)
        {
            string postId = (basePostNo + p).ToString(CultureInfo.InvariantCulture);
            CapturedAttachment[] attachments = new CapturedAttachment[mediaPerPost];
            for (int m = 0; m < mediaPerPost; m++)
            {
                int slot = (p + m) % palette.Length;
                byte[] bytes = palette[slot];
                string sha256 = paletteSha[slot];
                string md5 = paletteMd5[slot];
                string mediaId = $"{postId}-m{m}";
                string fileName = $"p{p:D4}_m{m}.png";
                File.WriteAllBytes(Path.Combine(mediaDir, fileName), bytes);

                MediaProviderMetadata provider = new(mediaId, "original", "https://offline.invalid/" + fileName,
                    fileName, bytes.Length, md5, sha256);
                MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
                string revision = MediaRevisionKeys.CreateAttachmentKey(threadId, postId, m, provider);
                string assetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{fileName}|{mediaId}|{sha256}"))).ToLowerInvariant();
                object entry = new
                {
                    MediaIdentifier = mediaId, Variant = provider.Variant, SourceUrl = provider.Url,
                    FileName = fileName, Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = fileName
                };
                entries[fileName] = entry;
                assets[assetId] = new { RequestedFileName = fileName, Entry = entry };
                bindings[revision] = new(new(threadId, postId, m, revision),
                    MediaRevisionKeys.CreateAcquisitionKey(threadId, provider), assetId, provider, actual,
                    new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
                attachments[m] = new(m, mediaId, provider.Variant, provider.Url, fileName,
                    ExpectedSize: bytes.Length, ExpectedMd5: md5)
                {
                    ExpectedSha256 = sha256,
                    AttachmentRevisionKey = revision
                };
            }

            posts.Add(new CapturedPost(postId, p, PostFieldPresence.All, Author: "Anonymous",
                Subject: p == 0 ? marker : null,
                Html: $"<p>{marker} #{postId} compact post excerpt for gallery bottom dock scale verification.</p>",
                Attachments: attachments));
        }

        await File.WriteAllTextAsync(Path.Combine(mediaDir, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(threadId,
            $"https://boards.4chan.org/g/thread/{basePostNo}", marker,
            ThreadSourceState.Archived, DateTimeOffset.UtcNow, mediaDir, posts));
    }

    private static byte[] TinyPng(SKColor color)
    {
        using SKBitmap bitmap = new(64, 48);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static int CountRealizedRows(Border dockBody)
    {
        int items = dockBody.GetVisualDescendants().OfType<ListBoxItem>().Count();
        if (items > 0) return items;
        return dockBody.GetVisualDescendants().OfType<VirtualizingStackPanel>()
            .Sum(panel => panel.Children.Count);
    }

    private static string VisibleText(Control root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text))
            .Select(text => text.Text));

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        host.Tabs.Single(tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static async Task ResizeWindowAsync(MainWindow window, int width, int height)
    {
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        await UntilAsync(() => PresentationChecks.MatchesRequestedSize(window, width, height));
        await LayoutAsync(window);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task LayoutAsync(Window window)
    {
        for (int pass = 0; pass < 3; pass++)
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Deadline;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Gallery bottom dock scale smoke deadline.");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }
}
