using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.PluginSdk;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Tests.Shared;
using SkiaSharp;
using Xunit;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class GridArrowDebounceTests
{
    private static readonly ResourceId ThreadId = new("4chan", "g", "311");

    [Fact]
    public void BooruGalleryPostsDockDebouncesArrowKeysSkipsIntermediateTilesAndKeepsEnterImmediate() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true,
                BooruUiFixtures.Post("101"), BooruUiFixtures.Post("102"), BooruUiFixtures.Post("103"), BooruUiFixtures.Post("104"))));
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        view.RestoreResultView(BooruResultView.Gallery, MediaTileSize.Medium);
        view.RestoreMediaSidebar(true);

        Window window = new() { Content = view, Width = 1280, Height = 800, Classes = { MotionPolicy.OffClass } };
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            await BooruTestSupport.SearchAsync(model.Search, "cat");
            FakeDebounceClock clock = new();
            BooruGalleryHitsDock dock = Find<BooruGalleryHitsDock>(view, "BooruGalleryHitsDock");
            dock.ArrowDebounceClock = clock;
            Assert.Equal(Config.GridArrowDebounceMillisecondsDefault, dock.ArrowDebounceMilliseconds);

            List<string> stageHistory = [];
            Action<string>? baseActivate = dock.ActivatePost;
            dock.ActivatePost = postId =>
            {
                stageHistory.Add(postId);
                baseActivate?.Invoke(postId);
            };
            await BooruTestSupport.WaitAsync(() => dock.RealizedCount == 4, "the four gallery hits");
            Assert.Equal("101", view.Gallery.CurrentPostId);

            Control hits = Find<Panel>(dock, "BooruGalleryHits");
            Assert.True(hits.Focus(NavigationMethod.Tab));

            // Rapidly holding/pressing ArrowRight across 3 tiles does not load intermediate posts 102 or 103.
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(40), window);
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(40), window);
            Press(window, PhysicalKey.ArrowRight);
            Assert.Equal("101", view.Gallery.CurrentPostId);
            Assert.Empty(stageHistory);

            clock.Advance(TimeSpan.FromMilliseconds(149), window);
            Assert.Equal("101", view.Gallery.CurrentPostId);
            Assert.Empty(stageHistory);

            clock.Advance(TimeSpan.FromMilliseconds(1), window);
            Assert.Equal("104", view.Gallery.CurrentPostId);
            Assert.Equal(["104"], stageHistory);

            // Enter still shows the focused post immediately and cancels any pending arrow timer.
            stageHistory.Clear();
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal("104", view.Gallery.CurrentPostId);
            Press(window, PhysicalKey.Enter);
            Assert.Equal("103", view.Gallery.CurrentPostId);
            Assert.Equal(["103"], stageHistory);
            clock.Advance(TimeSpan.FromMilliseconds(300), window);
            Assert.Equal(["103"], stageHistory);

            // Setting debounce to 0 ms displays the newly focused post immediately on arrow key.
            view.ConfigureGridArrowDebounce(0);
            Assert.Equal(0, dock.ArrowDebounceMilliseconds);
            stageHistory.Clear();
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal("102", view.Gallery.CurrentPostId);
            Assert.Equal(["102"], stageHistory);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void MediaPageSidePanelDebouncesArrowKeysSkipsIntermediateMediaAndKeepsEnterWorking() => BooruComponentDispatcher.Run(async () =>
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        string downloads = Path.Combine(profile.Path, "downloads");
        string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, ThreadId);
        await ArchiveCleanupFixtures.AssetsAsync(directory,
            new("media-1", "original", "01-alpha.png", "01-alpha.png", PngBytes(160, 120, SKColors.Teal)),
            new("media-2", "original", "02-beta.png", "02-beta.png", PngBytes(160, 120, SKColors.Coral)),
            new("media-3", "original", "03-gamma.png", "03-gamma.png", PngBytes(160, 120, SKColors.Gold)),
            new("media-4", "original", "04-delta.png", "04-delta.png", PngBytes(160, 120, SKColors.Plum)));
        await ArchiveCleanupFixtures.RegisterAsync(profile.Path, downloads, ThreadId);
        PrivateTagStoreSnapshot tags = ReadEmptyTags(profile.Path);

        FakeDebounceClock clock = new();
        List<MediaLibraryEntry> openedGallery = [];
        MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
        {
            IsAvailable = true,
            ArrowDebounceClock = clock,
            ReadUserData = () => new MediaLibraryUserData(tags, [], []),
            OpenGallery = (entries, start) => { openedGallery.Add(entries[start]); return Task.CompletedTask; }
        };
        page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
        page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 480, TagList = false }, save: false);
        Window window = new() { Content = page, Width = 1600, Height = 850, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            window.Activate();
            await page.ActivateAsync();
            ContextGestures.Settle(window);
            Assert.Equal(4, page.Tiles.Count);

            page.Grid.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == 0 && page.PanelTask.IsCompleted, "initial media panel row 0");
            ListBoxItem firstTile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(0));
            Assert.True(firstTile.Focus(NavigationMethod.Directional));

            // Rapid ArrowRight bursts move grid selection/focus to index 3 without loading rows 1 or 2 into the side panel.
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(35), window);
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(35), window);
            Press(window, PhysicalKey.ArrowRight);
            Assert.Equal(3, page.Grid.SelectedIndex);
            Assert.Equal(0, page.PanelRow?.Index);

            clock.Advance(TimeSpan.FromMilliseconds(149), window);
            Assert.Equal(0, page.PanelRow?.Index);

            clock.Advance(TimeSpan.FromMilliseconds(1), window);
            await BooruTestSupport.WaitAsync(() => page.PanelRow?.Index == 3 && page.PanelTask.IsCompleted, "debounced media panel row 3");

            // ArrowLeft followed immediately by Enter flushes the panel to row 2 and opens the gallery.
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal(2, page.Grid.SelectedIndex);
            Assert.Equal(3, page.PanelRow?.Index);
            Press(window, PhysicalKey.Enter);
            Assert.Equal(2, page.PanelRow?.Index);
            Assert.Single(openedGallery);
            Assert.Equal(page.Tiles[2].Entry.AssetId, openedGallery[0].AssetId);

            // Setting debounce to 0 ms updates the side panel immediately on arrow key.
            page.ConfigureArrowDebounce(0);
            ListBoxItem thirdTile = Assert.IsType<ListBoxItem>(page.Grid.ContainerFromIndex(2));
            Assert.True(thirdTile.Focus(NavigationMethod.Directional));
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal(1, page.Grid.SelectedIndex);
            Assert.Equal(1, page.PanelRow?.Index);
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void InspectorMediaGridDebouncesArrowStagePreviewSkipsIntermediateTilesAndKeepsEnterImmediate() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "image.png");
        GalleryEntry[] entries = Enumerable.Range(1, 5)
            .Select(index => EntryFor(fixture.Snapshot, fixture.Attachment, index.ToString()))
            .ToArray();

        FakeDebounceClock clock = new();
        List<GalleryEntryKey?> previewHistory = [];
        List<GalleryEntryKey> opened = [];
        InspectorMediaGrid grid = new()
        {
            Classes = { "inspector-media-grid" },
            ArrowDebounceClock = clock,
            OpenRequested = (entry, _) => { opened.Add(entry.EntryKey); return Task.CompletedTask; }
        };
        grid.FitCellsToViewport();
        grid.SetEntries(entries, entries.Length);
        grid.SetDecodePaused(false);
        grid.SelectPreviewIndex(0);
        grid.PreviewSelectionChanged += () => previewHistory.Add(grid.PreviewSelection?.EntryKey);

        Window window = new() { Width = 880, Height = 360, Content = grid, Classes = { MotionPolicy.OffClass } };
        try
        {
            window.Show();
            Settle(window);
            ListBoxItem firstTile = Assert.IsType<ListBoxItem>(grid.ContainerFromIndex(0));
            Assert.True(firstTile.Focus(NavigationMethod.Directional));
            Assert.Equal(0, grid.PreviewIndex);

            // Rapid ArrowRight presses move focus/cursor to index 3 without notifying the stage for 1 or 2.
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(30), window);
            Press(window, PhysicalKey.ArrowRight);
            clock.Advance(TimeSpan.FromMilliseconds(30), window);
            Press(window, PhysicalKey.ArrowRight);
            Assert.Equal(3, grid.SelectedIndex);
            Assert.Equal(0, grid.PreviewIndex);
            Assert.Empty(previewHistory);

            clock.Advance(TimeSpan.FromMilliseconds(149), window);
            Assert.Equal(0, grid.PreviewIndex);
            Assert.Empty(previewHistory);

            clock.Advance(TimeSpan.FromMilliseconds(1), window);
            Assert.Equal(3, grid.PreviewIndex);
            Assert.Equal([entries[3].EntryKey], previewHistory);

            // ArrowLeft followed immediately by Enter updates stage preview and opens immediately.
            previewHistory.Clear();
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal(2, grid.SelectedIndex);
            Assert.Equal(3, grid.PreviewIndex);
            Press(window, PhysicalKey.Enter);
            Assert.Equal(2, grid.PreviewIndex);
            Assert.Equal([entries[2].EntryKey], previewHistory);
            Assert.Equal([entries[2].EntryKey], opened);
            clock.Advance(TimeSpan.FromMilliseconds(300), window);
            Assert.Equal([entries[2].EntryKey], previewHistory);

            // Setting debounce to 0 ms updates stage preview immediately on arrow key.
            grid.ConfigureArrowDebounce(0);
            previewHistory.Clear();
            Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal(1, grid.SelectedIndex);
            Assert.Equal(1, grid.PreviewIndex);
            Assert.Equal([entries[1].EntryKey], previewHistory);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void NumericRepairClampsOutOfRangeGridArrowDebounceMilliseconds()
    {
        using TempDirectory profile = new();
        File.WriteAllText(Path.Combine(profile.Path, "settings.json"),
            """{"SchemaVersion":1,"GridArrowDebounceMilliseconds":5000,"MaxParallelDownloads":"invalid"}""");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using var admission = lease.Admission.EnterStartupWriter();
        Config loaded = Config.LoadConfig(profile.Path, lease);
        Assert.Equal(Config.GridArrowDebounceMillisecondsMaximum, loaded.GridArrowDebounceMilliseconds);
        loaded.PersistNumericRepair(lease, admission);
        Config persisted = Config.LoadConfig(profile.Path, lease);
        Assert.Equal(Config.GridArrowDebounceMillisecondsMaximum, persisted.GridArrowDebounceMilliseconds);
        string notice = Assert.IsType<string>(loaded.TakeNumericRepairNotice());
        Assert.Contains(nameof(Config.GridArrowDebounceMilliseconds) + " → ", notice);
    }

    private static GalleryEntry EntryFor(MediaAssetSnapshot manifest, CapturedAttachment attachment, string id)
    {
        ResourceId thread = new("fixture", "g", "1");
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        return new(new(thread, manifest.Directory, asset.AssetId), manifest, asset,
            new CapturedPost(id, 1, PostFieldPresence.All), attachment, false, false);
    }

    private static PrivateTagStoreSnapshot ReadEmptyTags(string profile)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        return new PrivateTagStore(profile, lease).ReadSnapshot();
    }

    private static byte[] PngBytes(int width, int height, SKColor color)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(color);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static T Find<T>(Visual root, string name) where T : Control =>
        Assert.Single(root.GetSelfAndVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    internal sealed class FakeDebounceClock : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync) return _now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            FakeTimer timer = new(this, callback, state);
            lock (_sync) _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan step, Window window)
        {
            List<FakeTimer> ready = [];
            lock (_sync)
            {
                _now += step;
                foreach (FakeTimer timer in _timers)
                {
                    if (!timer.Disposed && timer.Due is { } due && due <= _now)
                    {
                        timer.Due = null;
                        ready.Add(timer);
                    }
                }
            }
            foreach (FakeTimer timer in ready) timer.Fire();
            Settle(window);
        }

        private sealed class FakeTimer(FakeDebounceClock owner, TimerCallback callback, object? state) : ITimer
        {
            internal DateTimeOffset? Due;
            internal bool Disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._sync)
                {
                    if (Disposed) return false;
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
                    return true;
                }
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (owner._sync)
                {
                    Disposed = true;
                    Due = null;
                    owner._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
