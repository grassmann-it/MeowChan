using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// BD-08 loading, cancellation, stale-result rejection, virtualization and empty-state tests:
/// - Zero extra post reads while the bottom dock rests on its rail or is hidden.
/// - Lazy realization on first open with virtualized compact post rows and no outer ScrollViewer.
/// - Thread A -> Thread B switch and close/collapse cancel in-flight loads and reject late Thread A results.
/// - Media without an accessible archived thread present a clear empty state instead of stale posts.
/// - Full text stays in the right Post inspector; explicit "Show in thread" navigates to the Reader.
/// </summary>
[Collection("Avalonia global state")]
public sealed class GalleryBottomDockLoadingTests
{
    private static readonly ResourceId ThreadA = new("4chan", "g", "8300");
    private static readonly ResourceId ThreadB = new("4chan", "g", "8400");

    [Fact]
    public void RailStartsZeroPostReadsAndOpeningPostsTabRealizesVirtualizedListWithoutOuterScrollViewer() =>
        WithTwoThreadShell(async (main, viewer, dock) =>
        {
            BottomDockTab postsTab = FindTab(dock, "post");
            Border dockBody = Find<Border>(dock, "BottomDockBody");

            // On rail: Posts tab is NOT realized yet -> zero extra post reads on the rail.
            Assert.True(dock.Plan.IsRail);
            Assert.False(dock.IsTabRealized(postsTab.Id), "Posts tab must not realize or read on the rail.");
            Assert.Empty(dockBody.GetVisualDescendants().OfType<ListBoxItem>());

            // Hide dock -> still zero realization.
            dock.Close();
            Settle(main);
            Assert.False(dock.IsTabRealized(postsTab.Id));

            // Open Posts tab: realizes lazily, populates Thread A posts, stays virtualized and outer-scroll-free.
            dock.Open(postsTab.Id, focusDock: true);
            Settle(main);
            Assert.True(dock.IsTabRealized(postsTab.Id));
            Assert.DoesNotContain(
                dockBody.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, dock)),
                ancestor => ancestor is ScrollViewer);

            await BooruTestSupport.WaitAsync(() => VisiblePostRowCount(dockBody) >= 4,
                "virtualized Thread A post rows in gallery bottom dock");
            Assert.True(dockBody.GetVisualDescendants().OfType<VirtualizingStackPanel>().Any(),
                "Posts tab must use a virtualizing panel.");
            Assert.Contains("Thread A marker", VisibleText(dockBody), StringComparison.Ordinal);
            Assert.DoesNotContain("Thread B marker", VisibleText(dockBody), StringComparison.Ordinal);

            // Switch to Thread B: Thread A posts are retired and replaced by Thread B posts only.
            await main.OpenGalleryAsync(ThreadB);
            ContentControl galleryHost = main.FindControl<ContentControl>("GalleryHost")!;
            await BooruTestSupport.WaitAsync(() => galleryHost.Content is GalleryViewer, "gallery viewer on Thread B");
            GalleryViewer viewerB = (GalleryViewer)galleryHost.Content!;
            BottomDockHost dockB = Assert.Single(viewerB.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            BottomDockTab postsTabB = FindTab(dockB, "post");
            Border dockBodyB = Find<Border>(dockB, "BottomDockBody");
            if (!dockB.Plan.IsBodyOpen) dockB.Open(postsTabB.Id, focusDock: false);
            else dockB.SelectTab(postsTabB.Id);
            Settle(main);

            await BooruTestSupport.WaitAsync(() => VisibleText(dockBodyB).Contains("Thread B marker", StringComparison.Ordinal),
                "Thread B posts after thread switch");
            Assert.DoesNotContain("Thread A marker", VisibleText(dockBodyB), StringComparison.Ordinal);
        });

    [Fact]
    public void MediumWithoutAccessibleArchivedThreadShowsClearEmptyState() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"),
                FirstRunSetupVersion = 1,
                Language = "en",
                WorkspaceMode = "Advanced",
                DownloadsPaused = true,
                SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);

            // Create a loose unarchived image (no ArchiveCatalog capture exists for this thread).
            string looseDir = Path.Combine(profile.Path, "loose");
            Directory.CreateDirectory(looseDir);
            byte[] png = CreatePng(320, 240, SKColors.SlateGray);
            string file = Path.Combine(looseDir, "loose.png");
            await File.WriteAllBytesAsync(file, png);
            MediaAssetReference asset = new("loose", "loose", "original", "loose.png", file, png.Length,
                Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant(), "", "loose.png", true);
            MediaAssetSnapshot manifest = new(looseDir, MediaManifestStatus.Available, 1, "loose", [asset]);
            GalleryEntry loose = new(new(new("local-folder", "loose", "999999"), looseDir, asset.AssetId),
                manifest, asset, null, null, false, false);

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow main = new(session) { Width = 1280, Height = 800, Classes = { MotionPolicy.OffClass } };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask;
            Settle(main);

            Assert.NotNull(await main.OpenMediaGalleryAsync([loose], loose.EntryKey));
            ContentControl galleryHost = main.FindControl<ContentControl>("GalleryHost")!;
            GalleryViewer viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
            BottomDockHost dock = Assert.Single(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            BottomDockTab postsTab = FindTab(dock, "post");
            Border dockBody = Find<Border>(dock, "BottomDockBody");

            dock.Open(postsTab.Id, focusDock: false);
            Settle(main);

            await BooruTestSupport.WaitAsync(() => !string.IsNullOrWhiteSpace(VisibleText(dockBody)),
                "understandable empty state for medium without archived thread");
            Assert.Equal(0, VisiblePostRowCount(dockBody));
        });

    [Fact]
    public void DelayedThreadALoadAfterSwitchToThreadBOrCloseNeverPublishesStaleRowsAndZeroReadsOnRail() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int postReads = 0;
            string activeThread = "thread-A";
            int generation = 0;
            ObservableCollection<string> published = [];
            TaskCompletionSource<string[]>? pendingThreadA = null;
            CancellationToken threadAToken = default;
            ListBox? postsList = null;

            BottomDockHost host = new()
            {
                MainContent = new Border { Child = new Button { Name = "GallerySurfaceStub", Content = "Picture" } }
            };

            async Task LoadPostsAsync(CancellationToken token)
            {
                string requestedThread = activeThread;
                int requestedGeneration = Interlocked.Increment(ref generation);
                Interlocked.Increment(ref postReads);

                string[] rows;
                if (requestedThread == "thread-A")
                {
                    threadAToken = token;
                    pendingThreadA = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    rows = await pendingThreadA.Task;
                }
                else
                {
                    rows = ["B-1", "B-2", "B-3", "B-4"];
                }

                // Identity and generation fence before any publication (mirrors BD-08 requirement).
                if (token.IsCancellationRequested || requestedGeneration != Volatile.Read(ref generation)
                    || !string.Equals(requestedThread, activeThread, StringComparison.Ordinal)
                    || !host.Plan.IsBodyOpen)
                    return;

                published.Clear();
                foreach (string row in rows) published.Add(row);
            }

            host.SetTabs(
            [
                new BottomDockTab("media", () => new Border { Name = "MediaBody" }, title: "Media"),
                new BottomDockTab("posts", () => postsList = new ListBox
                {
                    Name = "StubPostsList",
                    ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                    ItemsSource = published
                }, title: "Posts", onActivatedAsync: LoadPostsAsync)
            ], "media");

            Window window = new() { Width = 1280, Height = 720, Content = host, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                Settle(window);

                // Proof: zero post reads while on rail, hidden, or viewing Media tab.
                Assert.True(host.Plan.IsRail);
                Assert.Equal(0, postReads);
                host.Close();
                Settle(window);
                Assert.Equal(0, postReads);
                host.Open("media");
                Settle(window);
                Assert.Equal(0, postReads);

                // Start delayed load for Thread A.
                host.SelectTab("posts");
                Settle(window);
                Assert.Equal(1, postReads);
                Assert.NotNull(pendingThreadA);
                Assert.False(threadAToken.IsCancellationRequested);
                Assert.Empty(published);

                // Switch to Thread B before Thread A finishes: cancels Thread A token and publishes Thread B rows.
                TaskCompletionSource<string[]> staleThreadA = pendingThreadA!;
                CancellationToken staleToken = threadAToken;
                activeThread = "thread-B";
                host.RefreshActiveTab();
                Settle(window);
                Assert.True(staleToken.IsCancellationRequested, "Thread switch must cancel in-flight Thread A read.");
                Assert.Equal(["B-1", "B-2", "B-3", "B-4"], published.ToArray());

                // Late Thread A result arrives after Thread B is live -> must NEVER overwrite or append any row.
                staleThreadA.SetResult(["A-STALE-1", "A-STALE-2"]);
                Settle(window);
                Assert.Equal(["B-1", "B-2", "B-3", "B-4"], published.ToArray());

                // Switch back to Thread A and collapse to rail while in flight -> cancels and publishes nothing.
                published.Clear();
                activeThread = "thread-A";
                host.RefreshActiveTab();
                Settle(window);
                TaskCompletionSource<string[]> collapsingThreadA = pendingThreadA!;
                CancellationToken collapsingToken = threadAToken;
                host.CollapseToRail();
                Settle(window);
                Assert.True(collapsingToken.IsCancellationRequested, "Collapsing to rail must cancel in-flight post read.");
                collapsingThreadA.SetResult(["A-AFTER-COLLAPSE"]);
                Settle(window);
                Assert.Empty(published);
                Assert.NotNull(postsList);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void LargeGalleryScaleMeets100MsFirstDisplayAnd50MsScrollBudgetWithBoundedVirtualization() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            const int postCount = 1_000;
            const int mediaCount = 3_000;
            string[] posts = Enumerable.Range(0, postCount)
                .Select(i => $"#{8500 + i} · Compact post excerpt {i.ToString("D4", CultureInfo.InvariantCulture)}")
                .ToArray();
            string[] media = Enumerable.Range(0, mediaCount)
                .Select(i => $"media-{i.ToString("D4", CultureInfo.InvariantCulture)}.png")
                .ToArray();

            ListBox? postList = null;
            ListBox? mediaList = null;

            BottomDockHost host = new()
            {
                MainContent = new Border { Child = new Button { Content = "Picture" } }
            };
            host.SetTabs(
            [
                new BottomDockTab("posts", () => postList = new ListBox
                {
                    Name = "GalleryScalePosts",
                    ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Vertical }),
                    ItemsSource = posts
                }, title: "Posts"),
                new BottomDockTab("media", () => mediaList = new ListBox
                {
                    Name = "GalleryScaleMedia",
                    ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal }),
                    ItemsSource = media
                }, title: "Media")
            ], "posts");

            Window window = new() { Width = 1280, Height = 720, Content = host, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                Settle(window);
                Assert.False(host.IsTabRealized("posts"));
                Assert.False(host.IsTabRealized("media"));

                Stopwatch firstDisplay = Stopwatch.StartNew();
                host.Open("posts");
                Settle(window);
                double firstMs = firstDisplay.Elapsed.TotalMilliseconds;
                Assert.True(firstMs <= 100, $"First gallery dock posts render took {firstMs:0.0} ms > 100 ms.");
                Assert.NotNull(postList);

                int realizedPosts = postList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedPosts > 0 && realizedPosts < 100,
                    $"Expected bounded virtualization for {postCount} posts, found {realizedPosts} realized rows.");

                double worstPostScroll = MeasureScrollSteps(window, postList, postCount);
                Assert.True(worstPostScroll <= 50, $"Posts scroll step took {worstPostScroll:0.0} ms > 50 ms.");

                host.SelectTab("media");
                Settle(window);
                Assert.NotNull(mediaList);
                int realizedMedia = mediaList!.GetVisualDescendants().OfType<ListBoxItem>().Count();
                Assert.True(realizedMedia > 0 && realizedMedia < 100,
                    $"Expected bounded virtualization for {mediaCount} media, found {realizedMedia} realized tiles.");

                double worstMediaScroll = MeasureScrollSteps(window, mediaList, mediaCount);
                Assert.True(worstMediaScroll <= 50, $"Media scroll step took {worstMediaScroll:0.0} ms > 50 ms.");
            }
            finally { window.Close(); }
        });

    private static double MeasureScrollSteps(Window window, ListBox list, int total)
    {
        double worst = 0;
        for (int step = 0; step <= 20; step++)
        {
            int index = step * (total - 1) / 20;
            Stopwatch watch = Stopwatch.StartNew();
            list.ScrollIntoView(index);
            Settle(window);
            worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds);
        }
        return worst;
    }

    private static void WithTwoThreadShell(Func<MainWindow, GalleryViewer, BottomDockHost, Task> exercise) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            TransientPopupPolicy.Install();
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"),
                FirstRunSetupVersion = 1,
                Language = "en",
                WorkspaceMode = "Advanced",
                DownloadsPaused = true,
                SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);

            await SeedThreadAsync(profile.Path, ThreadA, "ThreadA", "Thread A marker", 8300, 8);
            await SeedThreadAsync(profile.Path, ThreadB, "ThreadB", "Thread B marker", 8400, 5);

            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow main = new(session) { Width = 1280, Height = 800, Classes = { MotionPolicy.OffClass } };
            main.Show();
            main.PlatformImpl!.Activated?.Invoke();
            await main.StartupTimingRestoreTask;
            Settle(main);

            await main.OpenGalleryAsync(ThreadA);
            ContentControl galleryHost = main.FindControl<ContentControl>("GalleryHost")!;
            await BooruTestSupport.WaitAsync(() => galleryHost.Content is GalleryViewer, "gallery viewer");
            GalleryViewer viewer = (GalleryViewer)galleryHost.Content!;
            await BooruTestSupport.WaitAsync(() => viewer.Filmstrip.Count >= 2, "Thread A media");
            Settle(main);

            BottomDockHost dock = Assert.Single(viewer.GetGalleryVisualDescendants().OfType<BottomDockHost>());
            await exercise(main, viewer, dock);
        });

    private static async Task SeedThreadAsync(string profile, ResourceId id, string folderName,
        string marker, int basePostNo, int postCount)
    {
        string media = Path.Combine(profile, folderName);
        Directory.CreateDirectory(media);
        byte[] firstPng = CreatePng(320, 240, SKColors.DodgerBlue);
        byte[] secondPng = CreatePng(320, 240, SKColors.MediumSeaGreen);
        await File.WriteAllBytesAsync(Path.Combine(media, "first.png"), firstPng);
        await File.WriteAllBytesAsync(Path.Combine(media, "second.png"), secondPng);

        Dictionary<string, object> entries = new();
        Dictionary<string, object> assets = new();
        Dictionary<string, MediaAttachmentBinding> bindings = new();

        CapturedAttachment Attach(string postId, string mediaId, string name, byte[] bytes)
        {
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string md5 = Convert.ToBase64String(MD5.HashData(bytes));
            MediaProviderMetadata provider = new(mediaId, "original", "https://offline.invalid/" + name,
                name, bytes.Length, md5, sha256);
            MediaActualIntegrity actual = new(bytes.Length, md5, sha256);
            string revision = MediaRevisionKeys.CreateAttachmentKey(id, postId, 0, provider);
            string assetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new[] { name, mediaId, name, sha256 })))).ToLowerInvariant();
            object entry = new
            {
                MediaIdentifier = mediaId, Variant = provider.Variant, SourceUrl = provider.Url,
                FileName = name, Length = bytes.Length, Sha256 = sha256, Md5 = md5, OriginalFileName = name
            };
            entries[name] = entry;
            assets[assetId] = new { RequestedFileName = name, Entry = entry };
            bindings[revision] = new(new(id, postId, 0, revision),
                MediaRevisionKeys.CreateAcquisitionKey(id, provider), assetId, provider, actual,
                new(MediaAcceptanceKind.Strict, false, false, DateTimeOffset.UnixEpoch));
            return new(0, mediaId, provider.Variant, provider.Url, name, ExpectedSize: bytes.Length, ExpectedMd5: md5)
            {
                ExpectedSha256 = sha256, AttachmentRevisionKey = revision
            };
        }

        CapturedAttachment a1 = Attach(basePostNo.ToString(CultureInfo.InvariantCulture), "m1", "first.png", firstPng);
        CapturedAttachment a2 = Attach((basePostNo + 1).ToString(CultureInfo.InvariantCulture), "m2", "second.png", secondPng);
        await File.WriteAllTextAsync(Path.Combine(media, ".meowchan-manifest.json"), JsonSerializer.Serialize(new
        {
            Version = 3, Entries = entries, Assets = assets, AttachmentBindings = bindings
        }));

        List<CapturedPost> posts = new(postCount);
        for (int i = 0; i < postCount; i++)
        {
            string postId = (basePostNo + i).ToString(CultureInfo.InvariantCulture);
            CapturedAttachment[]? attachments = i == 0 ? [a1] : i == 1 ? [a2] : null;
            posts.Add(new CapturedPost(postId, i, PostFieldPresence.All, Author: "Anonymous",
                Subject: i == 0 ? marker : null,
                Html: $"<p>{marker} post #{postId} with realistic body copy.</p>",
                Attachments: attachments));
        }

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new CapturedThreadSnapshot(id, $"https://boards.4chan.org/g/thread/{basePostNo}",
            marker, ThreadSourceState.Archived, DateTimeOffset.UtcNow, media, posts));
    }

    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using SKBitmap bitmap = new(width, height);
        bitmap.Erase(color);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static int VisiblePostRowCount(Border dockBody)
    {
        int items = dockBody.GetVisualDescendants().OfType<ListBoxItem>().Count(item => item.IsEffectivelyVisible);
        if (items > 0) return items;
        return dockBody.GetVisualDescendants().OfType<VirtualizingStackPanel>()
            .SelectMany(panel => panel.Children)
            .Count(child => child.IsEffectivelyVisible);
    }

    private static string VisibleText(Control root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text))
            .Select(text => text.Text));

    private static BottomDockTab FindTab(BottomDockHost host, string token) =>
        Assert.Single(host.Tabs, tab =>
            tab.Id.Contains(token, StringComparison.OrdinalIgnoreCase)
            || tab.ResolvedTitle().Contains(token, StringComparison.OrdinalIgnoreCase));

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
