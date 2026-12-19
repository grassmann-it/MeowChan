using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tags;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class MediaLiveDownloadStabilityTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    [Fact]
    public void FilteredGridKeepsMountedTilesAndPositionsWithoutPartialStagingOrMatchesFlickerOnLiveDownloads() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile");
            string downloads = Path.Combine(root, "downloads");
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(downloads);

            ResourceId activeThread = ArchiveCleanupFixtures.Id("100");
            List<(string Name, byte Seed)> threadFiles = Enumerable.Range(1, 32)
                .Select(i => ($"cat-{i:D2}.bmp", (byte)i))
                .ToList();
            await CaptureThreadAsync(profile, downloads, activeThread, threadFiles);

            using CancellationTokenSource lifetime = new(Deadline);
            ArchiveIndexSession index = CreateIndex(profile, downloads, lifetime.Token);
            await index.RefreshAsync().WaitAsync(Deadline);

            MediaPage page = new(token => ArchiveReader.OpenAsync(profile, token), profileDirectory: profile)
            {
                ArchiveIndex = index,
                IsAvailable = true
            };
            Window window = new()
            {
                Width = 1280, Height = 820, Content = page, ShowInTaskbar = false,
                Classes = { MotionPolicy.OffClass }
            };

            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync().WaitAsync(Deadline);
                await page.PresentTask.WaitAsync(Deadline);
                ContextGestures.Settle(window);

                // Apply an active filter ("cat-") as in Promo-Probe P3.
                page.NameFilter.Text = "cat-";
                page.NameFilter.FlushQuery();
                await page.PresentTask.WaitAsync(Deadline);
                ContextGestures.Settle(window);

                Assert.Equal(32, page.ShownEntries.Count);
                page.Grid.SelectedIndex = 5;
                ContextGestures.Settle(window);

                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return VisibleTileContainers(page.Grid).Count >= 16
                        && VisibleTileViews(page.Grid).All(tile => tile.HasThumbnail);
                }, "initial filtered viewport thumbnails");

                List<ListBoxItem> initialVisible = VisibleTileContainers(page.Grid);
                int baselineVisibleCount = initialVisible.Count;
                Assert.True(baselineVisibleCount >= 16, $"Expected full viewport >= 16 tiles, got {baselineVisibleCount}.");

                Dictionary<MediaLibraryTileKey, (ListBoxItem Container, Point Position)> beforeByKey = initialVisible
                    .ToDictionary(
                        item => MediaLibraryTileKey.Of(((MediaLibraryTileRow)item.DataContext!).Tile),
                        item => (item, item.TranslatePoint(default, page.Grid)!.Value));
                MediaLibraryTileKey selectedKey = MediaLibraryTileKey.Of(page.Tiles[5]);
                double selectedTopBefore = beforeByKey[selectedKey].Position.Y;

                TextBlock matchesScope = Find<TextBlock>(page, "MediaMatchesScope");
                string updatingMatchesText = Texts.T("media.matches.updating");
                int minObservedVisibleTiles = int.MaxValue;
                bool sawUpdatingMatchesFlicker = false;
                void ObserveLayout(object? sender, EventArgs e)
                {
                    int currentVisible = VisibleTileContainers(page.Grid).Count;
                    if (currentVisible < minObservedVisibleTiles)
                        minObservedVisibleTiles = currentVisible;
                    if (matchesScope.Text == updatingMatchesText)
                        sawUpdatingMatchesFlicker = true;
                }

                page.Grid.LayoutUpdated += ObserveLayout;
                try
                {
                    // 1. Live download of a non-matching file into the same active thread (increments ThreadRevision).
                    threadFiles.Add(("dog-extra-1.bmp", 101));
                    await CaptureThreadAsync(profile, downloads, activeThread, threadFiles);
                    index.MarkDirty([activeThread]);
                    await index.ReconcileAsync(checkExternal: false).WaitAsync(Deadline);
                    page.ArchiveIndexChanged(index.Current, visible: true);
                    await page.BuildTask.WaitAsync(Deadline);
                    await page.PresentTask.WaitAsync(Deadline);
                    ContextGestures.Settle(window);

                    Assert.Equal(32, page.ShownEntries.Count);
                    Assert.True(minObservedVisibleTiles >= baselineVisibleCount,
                        $"Visible tile count flickered down to {minObservedVisibleTiles} (baseline {baselineVisibleCount}).");
                    Assert.False(sawUpdatingMatchesFlicker);

                    foreach (ListBoxItem item in VisibleTileContainers(page.Grid))
                    {
                        MediaLibraryTileKey key = MediaLibraryTileKey.Of(((MediaLibraryTileRow)item.DataContext!).Tile);
                        Assert.True(beforeByKey.TryGetValue(key, out var prior));
                        Assert.Same(prior.Container, item);
                        Point now = item.TranslatePoint(default, page.Grid)!.Value;
                        Assert.InRange(Math.Abs(now.X - prior.Position.X), 0, 0.5);
                        Assert.InRange(Math.Abs(now.Y - prior.Position.Y), 0, 0.5);
                        MediaLibraryTileView view = Assert.IsType<MediaLibraryTileView>(item.Content);
                        Assert.True(view.HasThumbnail);
                        Assert.True(view.KeptThumbnailRebinds >= 1);
                    }

                    // 2. Live downloads of new matching files into the active thread: inserted incrementally without dropping containers.
                    threadFiles.Add(("cat-33.bmp", 102));
                    await CaptureThreadAsync(profile, downloads, activeThread, threadFiles);
                    index.MarkDirty([activeThread]);
                    await index.ReconcileAsync(checkExternal: false).WaitAsync(Deadline);
                    page.ArchiveIndexChanged(index.Current, visible: true);
                    await page.BuildTask.WaitAsync(Deadline);
                    await page.PresentTask.WaitAsync(Deadline);
                    ContextGestures.Settle(window);

                    threadFiles.Add(("cat-34.bmp", 103));
                    await CaptureThreadAsync(profile, downloads, activeThread, threadFiles);
                    index.MarkDirty([activeThread]);
                    await index.ReconcileAsync(checkExternal: false).WaitAsync(Deadline);
                    page.ArchiveIndexChanged(index.Current, visible: true);
                    await page.BuildTask.WaitAsync(Deadline);
                    await page.PresentTask.WaitAsync(Deadline);
                    ContextGestures.Settle(window);

                    Assert.Equal(34, page.ShownEntries.Count);
                    Assert.True(minObservedVisibleTiles >= baselineVisibleCount,
                        $"Visible tile count dropped to {minObservedVisibleTiles} during incremental inserts (baseline {baselineVisibleCount}).");
                    Assert.False(sawUpdatingMatchesFlicker);

                    // Surviving visible tiles kept their exact mounted ListBoxItem instances and kept the selected anchor stable.
                    List<ListBoxItem> afterVisible = VisibleTileContainers(page.Grid);
                    int preservedContainers = 0;
                    foreach (ListBoxItem item in afterVisible)
                    {
                        MediaLibraryTileKey key = MediaLibraryTileKey.Of(((MediaLibraryTileRow)item.DataContext!).Tile);
                        if (beforeByKey.TryGetValue(key, out var prior))
                        {
                            Assert.Same(prior.Container, item);
                            preservedContainers++;
                        }
                    }
                    Assert.True(preservedContainers >= baselineVisibleCount - 4,
                        $"Expected surviving visible containers to stay mounted in place, preserved {preservedContainers} of {baselineVisibleCount}.");

                    ListBoxItem anchoredAfter = afterVisible.Single(item =>
                        MediaLibraryTileKey.Of(((MediaLibraryTileRow)item.DataContext!).Tile) == selectedKey);
                    double selectedTopAfter = anchoredAfter.TranslatePoint(default, page.Grid)!.Value.Y;
                    Assert.InRange(Math.Abs(selectedTopAfter - selectedTopBefore), 0, 1.0);
                }
                finally
                {
                    page.Grid.LayoutUpdated -= ObserveLayout;
                }
            }
            finally
            {
                page.EndLifetime();
                window.Close();
                lifetime.Cancel();
                try { await index.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }
        });

    [Fact]
    public void SidebarDrawerStaysStableAcrossLiveThreadUpdatesAndReactsOnlyToMediumChange() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string root = ProfileDirectoryIdentity.ResolvePhysicalDirectory(temp.Path).Path;
            string profile = Path.Combine(root, "profile");
            string downloads = Path.Combine(root, "downloads");
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(downloads);

            ResourceId activeThread = ArchiveCleanupFixtures.Id("200");
            List<(string Name, byte Seed)> threadFiles =
            [
                ("cat-first.bmp", 11),
                ("cat-second.bmp", 22)
            ];
            await CaptureThreadAsync(profile, downloads, activeThread, threadFiles, postHtml: "Opening cat general post text");

            using CancellationTokenSource lifetime = new(Deadline);
            ArchiveIndexSession index = CreateIndex(profile, downloads, lifetime.Token);
            await index.RefreshAsync().WaitAsync(Deadline);

            PrivateTagStoreSnapshot tags;
            using (ProfileLease lease = ProfileLease.Acquire(profile))
                tags = new PrivateTagStore(profile, lease).ReadSnapshot();

            MediaPage page = new(token => ArchiveReader.OpenAsync(profile, token), profileDirectory: profile)
            {
                ArchiveIndex = index,
                IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(tags, [], []),
                OpenGallery = (_, _) => Task.CompletedTask,
                ShowInThread = _ => Task.CompletedTask,
                ReadPanelPost = (_, _) => { }
            };
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 420 }, save: false);
            page.RestorePanelSections(new MediaSectionPreferences { InfoVisible = true, OpenSection = MediaInfoSectionKind.Post });

            Window window = new()
            {
                Width = 1440, Height = 960, Content = page, ShowInTaskbar = false,
                Classes = { MotionPolicy.OffClass }
            };

            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync().WaitAsync(Deadline);
                await page.PresentTask.WaitAsync(Deadline);
                ContextGestures.Settle(window);

                page.Grid.SelectedIndex = 0;
                ContextGestures.Settle(window);

                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.Panel is { CanExposeStageSections: true, IsReadingMetadata: false }
                        && page.PostDock is { HasPost: true, IsExpanded: true } dock
                        && dock.Read.IsEffectivelyVisible && dock.Read.IsEffectivelyEnabled;
                }, "initial post drawer and Read in thread button");
                ContextGestures.Settle(window);

                MediaStagePostSection postDock = Assert.IsType<MediaStagePostSection>(page.PostDock);
                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(postDock.Child);
                Dictionary<MediaInfoSectionKind, bool> initialStates = stage.Sections.Sections
                    .ToDictionary(section => section.Kind, section => section.Expanded);
                Assert.True(initialStates[MediaInfoSectionKind.Post]);
                Assert.False(initialStates[MediaInfoSectionKind.File]);

                Point readOriginBefore = postDock.Read.TranslatePoint(default, page)!.Value;
                Dictionary<MediaInfoSectionKind, Rect> initialBounds = stage.Sections.Sections
                    .Where(section => section.IsEffectivelyVisible && section.Bounds.Height > 0)
                    .ToDictionary(section => section.Kind, section => BoundsInPage(section));
                // The first published frame must already fit the loaded row, with no space left for the skeleton.
                double gap = BoundsInPage(postDock.Disclosure).Top - BoundsInPage(postDock.Replies).Bottom;
                Assert.InRange(Math.Abs(gap - WorkspaceMetrics.Space8), 0, 1);
                int sectionFlips = 0;
                int readDisabledFrames = 0;
                int sectionMoves = 0;
                string? firstMove = null;
                double maxReadShiftY = 0;
                Rect BoundsInPage(Control control) =>
                    new(control.TranslatePoint(default, page)!.Value, control.Bounds.Size);
                void ObserveSidebarLayout(object? sender, EventArgs e)
                {
                    foreach (MediaInfoSection section in stage.Sections.Sections)
                    {
                        if (initialStates.TryGetValue(section.Kind, out bool expected) && section.Expanded != expected)
                            sectionFlips++;
                        if (initialBounds.TryGetValue(section.Kind, out Rect bounds)
                            && (!section.IsEffectivelyVisible || BoundsInPage(section) != bounds))
                        {
                            firstMove ??= $"{section.Kind}: visible={section.IsEffectivelyVisible}, initial={bounds}, actual={(section.IsEffectivelyVisible ? BoundsInPage(section) : default)}";
                            sectionMoves++;
                        }
                    }
                    if (!postDock.IsExpanded || !postDock.Read.IsEffectivelyVisible || !postDock.Read.IsEffectivelyEnabled)
                        readDisabledFrames++;
                    else if (postDock.Read.TranslatePoint(default, page) is { } origin)
                        maxReadShiftY = Math.Max(maxReadShiftY, Math.Abs(origin.Y - readOriginBefore.Y));
                }

                page.LayoutUpdated += ObserveSidebarLayout;
                try
                {
                    MediaLibraryTileKey selected = MediaLibraryTileKey.Of(page.PanelRow!.Tile);
                    // Model arrivals every two seconds without adding the preceding capture and layout time to each interval.
                    using PeriodicTimer arrivals = new(TimeSpan.FromSeconds(2));
                    for (int arrival = 1; arrival <= 5; arrival++)
                    {
                        Assert.True(await arrivals.WaitForNextTickAsync(lifetime.Token));
                        threadFiles.Add(($"cat-arrival-{arrival}.bmp", (byte)(30 + arrival)));
                        await CaptureThreadAsync(profile, downloads, activeThread, threadFiles, postHtml: "Opening cat general post text");
                        index.MarkDirty([activeThread]);
                        await index.ReconcileAsync(checkExternal: false).WaitAsync(Deadline);
                        page.ArchiveIndexChanged(index.Current, visible: true);
                        await page.BuildTask.WaitAsync(Deadline);
                        await page.PresentTask.WaitAsync(Deadline);
                        ContextGestures.Settle(window);
                        ObserveSidebarLayout(null, EventArgs.Empty);
                        Assert.Equal(selected, MediaLibraryTileKey.Of(page.PanelRow!.Tile));
                    }

                    Assert.Equal(0, sectionFlips);
                    Assert.True(sectionMoves == 0, $"Expected 0 section moves, got {sectionMoves} ({firstMove})");
                    Assert.Equal(0, readDisabledFrames);
                    Assert.InRange(maxReadShiftY, 0, 1.0);
                }
                finally
                {
                    page.LayoutUpdated -= ObserveSidebarLayout;
                }

                // Selecting a genuinely different medium updates the sidebar target cleanly.
                string previousMediumName = page.PanelRow!.Entry.Name!;
                page.Grid.SelectedIndex = Enumerable.Range(0, page.Tiles.Count)
                    .First(candidate => page.Tiles[candidate].Entry.Name != previousMediumName);
                ContextGestures.Settle(window);
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.PanelRow?.Entry.Name != previousMediumName
                        && page.Panel is { CanExposeStageSections: true, IsReadingMetadata: false };
                }, "sidebar switch on actual medium change");
            }
            finally
            {
                page.EndLifetime();
                window.Close();
                lifetime.Cancel();
                try { await index.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }
        });

    [Fact]
    public void MixedAspectNavigationKeepsTheOverlayStageStableWhilePaging() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            string profile = Path.Combine(temp.Path, "profile");
            string downloads = Path.Combine(temp.Path, "downloads");
            Directory.CreateDirectory(profile);
            Directory.CreateDirectory(downloads);
            var files = Enumerable.Range(0, 11).Select(i => ($"shape-{i:D2}.bmp", (byte)i)).ToArray();
            await CaptureThreadAsync(profile, downloads, ArchiveCleanupFixtures.Id("300"), files,
                postHtml: "Text available before the preview", mixedAspects: true);
            using CancellationTokenSource lifetime = new(Deadline);
            ArchiveIndexSession index = CreateIndex(profile, downloads, lifetime.Token);
            await index.RefreshAsync().WaitAsync(Deadline);
            PrivateTagStoreSnapshot tags;
            using (ProfileLease lease = ProfileLease.Acquire(profile))
                tags = new PrivateTagStore(profile, lease).ReadSnapshot();
            MediaPage page = new(token => ArchiveReader.OpenAsync(profile, token), profileDirectory: profile)
            {
                ArchiveIndex = index, IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(tags, [], [])
            };
            page.ApplyLayout(page.PageLayout with
            {
                Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 480,
                TagList = true, TagListSide = MediaTagListSide.Bottom
            }, save: false);
            page.RestorePanelSections(new MediaSectionPreferences { InfoVisible = true, AutoExpand = true });
            Window window = new()
            {
                Width = 1920, Height = 1080, Content = page, ShowInTaskbar = false, Classes = { MotionPolicy.OffClass }
            };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                await page.ActivateAsync().WaitAsync(Deadline);
                await page.PresentTask.WaitAsync(Deadline);
                page.Grid.SelectedIndex = 0;
                await WaitForPictureAsync(0);
                ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(dock.Child);
                Assert.True(stage.IsOverlay);
                (Rect Picture, Rect Bar) Geometry() => (stage.Children[0].Bounds, dock.StageBar.Bounds);
                for (int step = 1; step <= 10; step++)
                {
                    var before = Geometry();
                    Rect tabsBefore = stage.Sections.Bounds;
                    var changes = new List<(Rect Picture, Rect Bar)>();
                    void Observe(object? sender, EventArgs args)
                    {
                        var current = Geometry();
                        if (current != before) changes.Add(current);
                    }
                    TaskCompletionSource decoderEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource allowDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    sidebar.BeforePreviewDecodeForTests = (_, token) =>
                    {
                        decoderEntered.TrySetResult();
                        return allowDecode.Task.WaitAsync(token);
                    };
                    stage.LayoutUpdated += Observe;
                    try
                    {
                        page.Grid.SelectedIndex = step;
                        await decoderEntered.Task.WaitAsync(Deadline);
                        ContextGestures.Settle(window);
                        Assert.Equal(before, Geometry());
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));
                        allowDecode.TrySetResult();
                        await WaitForPictureAsync(step);
                        Assert.Empty(changes);
                        Assert.Equal(before, Geometry());
                        Assert.Equal(tabsBefore, stage.Sections.Bounds);
                        Assert.Equal(new Rect(stage.Bounds.Size), Geometry().Picture);
                        string name = Assert.IsType<MediaLibraryTileRow>(page.PanelRow).Entry.Name!;
                        int fileIndex = Array.FindIndex(files, file => file.Item1 == name);
                        Assert.InRange(fileIndex, 0, files.Length - 1);
                        Assert.Equal(fileIndex % 2 == 0 ? new PixelSize(2, 1) : new PixelSize(1, 2), sidebar.Load.ShownSource);
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.Expanded));
                    }
                    finally
                    {
                        allowDecode.TrySetResult();
                        sidebar.BeforePreviewDecodeForTests = null;
                        stage.LayoutUpdated -= Observe;
                    }
                }
            }
            finally
            {
                page.EndLifetime();
                window.Close();
                lifetime.Cancel();
                try { await index.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }

            async Task WaitForPictureAsync(int selected)
            {
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.PanelRow?.Index == selected && page.PanelTask.IsCompleted
                        && page.Panel is { CanExposeStageSections: true, IsReadingMetadata: false };
                }, "media side dock picture and sections");
                ContextGestures.Settle(window);
            }
        });

    private static List<ListBoxItem> VisibleTileContainers(ListBox grid) =>
        grid.GetRealizedContainers()
            .OfType<ListBoxItem>()
            .Where(item => item.IsEffectivelyVisible
                && item.DataContext is MediaLibraryTileRow
                && item.Bounds.Height > 0
                && item.TranslatePoint(default, grid) is { } pt
                && pt.Y + item.Bounds.Height > 0
                && pt.Y < grid.Bounds.Height)
            .ToList();

    private static IEnumerable<MediaLibraryTileView> VisibleTileViews(ListBox grid) =>
        VisibleTileContainers(grid).Select(item => item.Content).OfType<MediaLibraryTileView>();

    private static ArchiveIndexSession CreateIndex(string profile, string mediaRoot, CancellationToken lifetime) =>
        new(profile, token => ArchiveReader.OpenAsync(profile, token), () => mediaRoot,
            () => (MediaLibraryIndexCache.DefaultLimitBytes, MediaLibraryIndexCache.DefaultEntryLimit,
                MediaLibraryIndexCache.DefaultThreadLimit), lifetime);

    private static async Task CaptureThreadAsync(string profile, string downloads, ResourceId thread,
        IReadOnlyList<(string Name, byte Seed)> files, string? postHtml = null, bool mixedAspects = false)
    {
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, thread);
        ArchiveCleanupFixtures.Asset[] assets = files.Select((item, idx) =>
            new ArchiveCleanupFixtures.Asset("media-" + idx, "original", item.Name, item.Name,
                CreateBmp(item.Seed, mixedAspects && idx % 2 == 0 ? 2 : 1, mixedAspects && idx % 2 != 0 ? 2 : 1))).ToArray();
        await ArchiveCleanupFixtures.AssetsAsync(directory, assets);

        List<CapturedPost> posts = new(files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            string fileName = files[i].Name;
            string path = Path.Combine(directory, fileName);
            string postId = (1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            posts.Add(new CapturedPost(postId, i + 1,
                postHtml != null ? PostFieldPresence.Attachments | PostFieldPresence.Html : PostFieldPresence.Attachments,
                Html: postHtml,
                Attachments:
                [
                    new(0, "media-" + i, Url: "https://offline.invalid/" + fileName,
                        OriginalFileName: fileName, PlannedPath: path, ExpectedSize: mixedAspects ? 62 : 58)
                    {
                        Width = mixedAspects ? (i % 2 == 0 ? 2 : 1) : null,
                        Height = mixedAspects ? (i % 2 == 0 ? 1 : 2) : null
                    }
                ]));
        }

        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        await catalog.CaptureAsync(new(thread, "https://offline.invalid/" + thread.Thread,
            "Cat General", ThreadSourceState.Active, DateTimeOffset.UnixEpoch.AddMinutes(files.Count), directory, posts));
    }

    private static byte[] CreateBmp(byte seed, int width, int height)
    {
        byte[] bmp = Convert.FromHexString(
            "424D3A00000000000000360000002800000001000000010000000100180000000000040000000000000000000000000000000000000000000000");
        Array.Resize(ref bmp, 54 + ((width * 3 + 3) & ~3) * height);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), bmp.Length - 54);
        bmp[54] = seed;
        return bmp;
    }

    private static T Find<T>(Control parent, string id) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(),
            control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
}
