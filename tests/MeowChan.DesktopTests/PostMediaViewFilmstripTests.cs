using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

/// <summary>
/// Targeted tests for the Downloads default detail tab ("Posts") and the reusable <see cref="PostMediaView"/> /
/// <see cref="PostMediaFilmstrip"/> component: 1, 2, and 5 media layouts, full filmstrip of all media, click/Enter swap
/// with marker movement and autoplay-on-swap (stopping the previous video), video play-badge without inline controls on
/// filmstrip tiles, double-click and unified context menu, viewport decode virtualization/memory budget, and de/en/ru texts.
/// </summary>
[Collection("Localization")]
public sealed class PostMediaViewFilmstripTests : IDisposable
{
    public PostMediaViewFilmstripTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void DefaultTabIsPostsForNewAndUnknownThreadsWhileWatchersKeepInfo() => Run(fixture =>
    {
        Config fresh = new();
        Assert.Equal(InspectorDetailTab.Posts, fresh.InspectorStartupTab);
        Assert.Equal(InspectorDetailTab.Posts, fresh.LastInspectorTab);
        Assert.Equal(InspectorDetailTab.Info, fresh.LastWatcherInspectorTab);
        Assert.Equal(InspectorDetailTab.Posts, fresh.GetInspectorStartupTab(watcher: false));

        Config lastUsed = new() { InspectorStartupTab = InspectorDetailTab.Last };
        Assert.Equal(InspectorDetailTab.Posts, lastUsed.GetInspectorStartupTab(watcher: false));
        Assert.Equal(InspectorDetailTab.Info, lastUsed.GetInspectorStartupTab(watcher: true));

        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        TabControl tabs = fixture.Find<TabControl>("InspectorPreviewTabs");
        Assert.Same(fixture.Find<TabItem>("InspectorPostTab"), tabs.SelectedItem);
        Assert.True(fixture.Find<Control>("InspectorPostBody").IsEffectivelyVisible);
        Assert.False(fixture.Find<Control>("InspectorInfoBody").IsEffectivelyVisible);
        return Task.CompletedTask;
    }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    [Theory]
    [InlineData(1, false, 0)]
    [InlineData(2, true, 2)]
    [InlineData(5, true, 5)]
    public void OneMediumHasNoFilmstripAndTwoOrFiveMediaHaveOneLargePlusFilmstripOfAllMedia(
        int mediaCount, bool expectedFilmstrip, int expectedStripTiles) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "pic.png");
        GalleryEntry[] entries = BuildPostEntries(fixture.Snapshot, fixture.Attachment, mediaCount, index => index % 2 == 1);

        PostMediaView view = new() { Width = 460, FitInlineWidth = true };
        view.Configure(null, () => (320, 4), null);
        view.Items = entries;
        view.SetDecodePaused(false);
        Window window = new() { Width = 500, Height = 520, Content = view };
        try
        {
            window.Show();
            Layout(window);

            Assert.Equal(mediaCount, view.ImageCount);
            Assert.Equal(0, view.SelectedIndex);
            Assert.Same(entries[0], view.Current);
            Assert.Equal(expectedFilmstrip, view.IsFilmstripVisible);
            Assert.Equal(expectedStripTiles, view.Filmstrip.Count);
            Assert.Equal(1, InspectorPostMedia.LargeSlotCount(mediaCount));

            Border picture = Assert.Single(view.GetVisualDescendants().OfType<Border>(), border => border.Name == "PostMediaPicture");
            Assert.True(picture.IsEffectivelyVisible);
            Assert.True(picture.Bounds.Width > 0 && picture.Bounds.Height > 0);
            if (expectedFilmstrip)
            {
                // From 2 media on, the large field spans the full post width and the filmstrip contains all media (including index 0).
                Assert.InRange(view.Cells[0].Bounds.Width, 458, 462);
                Assert.Equal(Enumerable.Range(0, mediaCount).ToArray(), view.Filmstrip.AllIndexes);
                Assert.Equal(0, view.Filmstrip.CurrentIndex);
                Assert.True(view.Filmstrip.Bounds.Top >= picture.Bounds.Bottom);
                AssertTileMarked(view.Filmstrip, 0);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ClickingAndEnterOnFilmstripSwapsLargeFieldMovesMarkerAutoplaysVideoAndStopsPrevious() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        // Indices: 0 = video, 1 = image, 2 = video, 3 = image, 4 = video
        GalleryEntry[] entries = BuildPostEntries(fixture.Snapshot, fixture.Attachment, 5, index => index % 2 == 0);

        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true, MaxPlayers = 1 });
        PostMediaView view = new() { Width = 460, VideoController = controller, AutoplayOnSwap = true };
        view.Configure(null, () => (280, 4), null);
        view.Items = entries;
        view.SetDecodePaused(false);
        List<int> selectionEvents = [];
        view.SelectedIndexChanged += selectionEvents.Add;

        Window window = new() { Width = 500, Height = 480, Content = view };
        TaskCompletionSource releaseNativeAdmission = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object outgoing = new();
        try
        {
            window.Show();
            Layout(window);

            Assert.Equal(0, view.SelectedIndex);
            Assert.Equal(0, controller.LiveCount);
            AssertTileMarked(view.Filmstrip, 0);

            // Hold native admission so video play/retire transitions can be verified deterministically without VLC/audio hardware.
            await VideoPlaybackCoordinator.Shared.Claim(outgoing, () => releaseNativeAdmission.Task);

            // Click thumbnail 2 (video): swaps into large field, moves marker, starts playback directly.
            ContextGestures.Click(view.Filmstrip.ItemAt(2)!);
            await BooruTestSupport.WaitAsync(() => controller.LiveCount == 1, "autoplay after clicking video thumbnail 2");
            Layout(window);
            Assert.Equal(2, view.SelectedIndex);
            Assert.Same(entries[2], view.Current);
            AssertTileMarked(view.Filmstrip, 2);
            ReaderInlineVideoSlot? secondSlot = view.ActiveVideoSlot;
            Assert.NotNull(secondSlot);
            Assert.True(secondSlot!.IsLive);

            // Click thumbnail 4 (another video): previous video 2 is retired/stopped and video 4 starts in the large field.
            ContextGestures.Click(view.Filmstrip.ItemAt(4)!);
            await BooruTestSupport.WaitAsync(() => controller.Released >= 1 && controller.LiveCount == 1 && !ReferenceEquals(view.ActiveVideoSlot, secondSlot),
                "previous video retired and video 4 started");
            Layout(window);
            Assert.Equal(4, view.SelectedIndex);
            Assert.Same(entries[4], view.Current);
            AssertTileMarked(view.Filmstrip, 4);
            Assert.False(secondSlot.IsLive);

            // Click thumbnail 1 (image): previous video 4 stops/retires completely.
            ContextGestures.Click(view.Filmstrip.ItemAt(1)!);
            await BooruTestSupport.WaitAsync(() => controller.LiveCount == 0, "video stopped when swapping to image");
            Layout(window);
            Assert.Equal(1, view.SelectedIndex);
            Assert.Same(entries[1], view.Current);
            AssertTileMarked(view.Filmstrip, 1);

            // Enter on focused thumbnail 3 swaps it into the large field and moves the marker.
            ListBoxItem tile3 = view.Filmstrip.ItemAt(3)!;
            Assert.True(tile3.Focus());
            ContextGestures.KeyStroke(tile3, Key.Enter, PhysicalKey.Enter);
            Layout(window);
            Assert.Equal(3, view.SelectedIndex);
            Assert.Same(entries[3], view.Current);
            AssertTileMarked(view.Filmstrip, 3);
            Assert.Equal([2, 4, 1, 3], selectionEvents);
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
    public void FilmstripVideoThumbnailsShowOnlyPlayBadgeAndNeverInlineVideoControls() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "clip.webm");
        // Indices: 0 = image, 1 = video, 2 = image, 3 = video, 4 = video
        GalleryEntry[] entries = BuildPostEntries(fixture.Snapshot, fixture.Attachment, 5, index => index is 1 or 3 or 4);

        ReaderInlineVideoController controller = new();
        await controller.ConfigureAsync(ReaderInlineVideoOptions.Default with { Enabled = true, MaxPlayers = 1 });
        PostMediaView view = new() { Width = 460, VideoController = controller };
        view.Configure(null, () => (280, 4), null);
        view.Items = entries;
        view.SetDecodePaused(false);
        Window window = new() { Width = 500, Height = 460, Content = view };
        try
        {
            window.Show();
            Layout(window);

            Assert.True(view.IsFilmstripVisible);
            Assert.False(view.Filmstrip.HasPlayMark(0));
            Assert.True(view.Filmstrip.HasPlayMark(1));
            Assert.False(view.Filmstrip.HasPlayMark(2));
            Assert.True(view.Filmstrip.HasPlayMark(3));
            Assert.True(view.Filmstrip.HasPlayMark(4));

            // Filmstrip thumbnails must never host inline video transport bars, buttons, or players.
            Assert.DoesNotContain(view.Filmstrip.GetVisualDescendants().OfType<Control>(), control =>
                control is InlineVideoBarPanel or GalleryVideoPlayer
                || control.Name is "ReaderInlineVideoTransport" or "ReaderInlineVideoPlay");
        }
        finally
        {
            window.Close();
            await controller.CloseForShutdownAsync();
        }
    });

    [Fact]
    public void DoubleClickAndUnifiedContextMenuWorkOnFilmstripThumbnailsAndRaiseGalleryAndReaderEvents() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var fixture = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(bound: false, mismatch: false, fileName: "pic.png");
        GalleryEntry[] entries = BuildPostEntries(fixture.Snapshot, fixture.Attachment, 5, _ => false);

        PostMediaView view = new() { Width = 460 };
        view.Configure(null, () => (280, 4), null);
        view.Items = entries;
        view.SetDecodePaused(false);
        List<GalleryEntry> galleryOpens = [];
        List<GalleryEntry> readerOpens = [];
        view.OpenGalleryRequested += galleryOpens.Add;
        view.OpenReaderRequested += readerOpens.Add;

        Window window = new() { Width = 500, Height = 460, Content = view };
        try
        {
            window.Show();
            Layout(window);

            // Double-click on thumbnail 3 opens entry 3 in the gallery.
            ContextGestures.DoubleClick(view.Filmstrip.ItemAt(3)!);
            Layout(window);
            Assert.Equal([entries[3]], galleryOpens);

            // Right-click on thumbnail 2 opens the unified media context menu targeting entry 2.
            ListBoxItem tile2 = view.Filmstrip.ItemAt(2)!;
            ContextGestures.RightClick(tile2);
            Layout(window);
            ContextMenu menu = Assert.IsType<ContextMenu>(view.Filmstrip.ContextMenu);
            Assert.True(menu.IsOpen);
            string[] expectedIds =
            [
                "gallery.open", "media.queue.add", "media.show-in-folder", "media.open-external",
                "gallery.show-in-thread", "media.copy-file-name"
            ];
            MenuItem[] actions = MediaMenuBuilder.MenuItems(menu).ToArray();
            Assert.Equal(expectedIds, actions.Select(item => Assert.IsType<string>(item.Tag)));

            MenuItem openReader = Assert.Single(actions, item => Equals(item.Tag, "gallery.show-in-thread"));
            Assert.True(openReader.Command!.CanExecute(null));
            openReader.Command.Execute(null);
            Assert.Equal([entries[2]], readerOpens);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FilmstripVirtualizesDecodedThumbnailsToVisibleViewportAndReleasesBudgetLeases() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        // Pure visible range check: 20 media in a 220 dip viewport decodes only visible tiles + preload, not all 20.
        (int start0, int count0) = InspectorPostMediaLayout.VisibleFilmstripRange(20, scrollOffset: 0, viewportWidth: 220,
            tileHeight: PostMediaView.FilmstripHeightDefault, selectedIndex: 0);
        Assert.Equal(0, start0);
        Assert.True(count0 < 10, $"Expected bounded visible window, got {count0}.");

        (int startScrolled, int countScrolled) = InspectorPostMediaLayout.VisibleFilmstripRange(20, scrollOffset: 720, viewportWidth: 220,
            tileHeight: PostMediaView.FilmstripHeightDefault, selectedIndex: 10);
        Assert.True(startScrolled > 5);
        Assert.True(startScrolled + countScrolled <= 20);

        PostMediaFilmstrip strip = new() { Width = 220, PixelOwner = PreviewOwner.InspectorInline };
        Window window = new() { Width = 240, Height = 120, Content = strip };
        List<Bitmap> released = [];
        try
        {
            strip.Show(20, 0, i => $"item-{i}.png", samePost: false);
            window.Show();
            Layout(window);

            int visibleCount = strip.VisibleIndexes.Count;
            Assert.True(visibleCount > 0 && visibleCount < 12, $"Visible window was {visibleCount}.");
            int offscreen = 19;
            Assert.False(strip.IsInVisibleWindow(offscreen));

            long leasesBefore = PreviewPixelBudget.Shared.Snapshot(PreviewOwner.InspectorInline).Leases;
            using WriteableBitmap visibleBitmap = new(new PixelSize(32, 24), new Vector(96, 96));
            using WriteableBitmap offscreenBitmap = new(new PixelSize(32, 24), new Vector(96, 96));

            Assert.True(strip.SetPicture(0, visibleBitmap, released.Add));
            Assert.True(strip.HasPicture(0));
            // Offscreen thumbnail is rejected immediately and returned without occupying memory budget.
            Assert.False(strip.SetPicture(offscreen, offscreenBitmap, released.Add));
            Assert.False(strip.HasPicture(offscreen));
            Assert.Contains(offscreenBitmap, released);
            Assert.Equal(leasesBefore + 1, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.InspectorInline).Leases);

            strip.Clear();
            Assert.Equal(0, strip.HeldBitmapCount);
            Assert.Contains(visibleBitmap, released);
            Assert.Equal(leasesBefore, PreviewPixelBudget.Shared.Snapshot(PreviewOwner.InspectorInline).Leases);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PublicPropertiesClampFilmstripHeightAndExposeConfiguredValues() => BooruComponentDispatcher.Run(() =>
    {
        PostMediaView view = new();
        Assert.Equal(PostMediaView.FilmstripHeightDefault, view.FilmstripHeight);
        Assert.True(view.AutoplayOnSwap);
        Assert.Empty(view.Items);
        Assert.Equal(0, view.SelectedIndex);

        view.FilmstripHeight = 10;
        Assert.Equal(PostMediaView.FilmstripHeightMinimum, view.FilmstripHeight);
        view.FilmstripHeight = 300;
        Assert.Equal(PostMediaView.FilmstripHeightMaximum, view.FilmstripHeight);
        view.FilmstripHeight = double.NaN;
        Assert.Equal(PostMediaView.FilmstripHeightDefault, view.FilmstripHeight);
        view.AutoplayOnSwap = false;
        Assert.False(view.AutoplayOnSwap);
    });

    [Fact]
    public void PostMediaTextsExistInEnglishGermanRussianAndAllBundledPacks()
    {
        (string Key, int Placeholders)[] keys =
        [
            ("postMedia.filmstrip", 0),
            ("postMedia.filmstripItem", 3),
            ("postMedia.filmstripVideoItem", 3),
            ("gallery.post.media", 1)
        ];

        Texts.SetLanguage("en");
        Assert.Equal("Media filmstrip of this post", Texts.T("postMedia.filmstrip"));
        Assert.Equal("Show medium 2 of 5: cat.png", Texts.T("postMedia.filmstripItem", 2, 5, "cat.png"));
        Assert.Equal("Show video 3 of 5: clip.webm", Texts.T("postMedia.filmstripVideoItem", 3, 5, "clip.webm"));
        Assert.Equal("Media in this post (5)", Texts.T("gallery.post.media", 5));

        Texts.SetLanguage("de");
        Assert.Equal("Medien-Filmstreifen dieses Posts", Texts.T("postMedia.filmstrip"));
        Assert.Equal("Medium 2 von 5 anzeigen: cat.png", Texts.T("postMedia.filmstripItem", 2, 5, "cat.png"));
        Assert.Equal("Video 3 von 5 anzeigen: clip.webm", Texts.T("postMedia.filmstripVideoItem", 3, 5, "clip.webm"));
        Assert.Equal("Medien in diesem Post (5)", Texts.T("gallery.post.media", 5));

        Texts.SetLanguage("ru");
        Assert.Equal("Лента медиафайлов этого поста", Texts.T("postMedia.filmstrip"));
        Assert.Equal("Показать медиафайл 2 из 5: cat.png", Texts.T("postMedia.filmstripItem", 2, 5, "cat.png"));
        Assert.Equal("Показать видео 3 из 5: clip.webm", Texts.T("postMedia.filmstripVideoItem", 3, 5, "clip.webm"));
        Assert.Equal("Медиа в этом посте (5)", Texts.T("gallery.post.media", 5));

        foreach (string code in Texts.Languages.Select(language => language.Code))
        {
            Texts.SetLanguage(code);
            foreach ((string key, int placeholders) in keys)
            {
                string formatted = Texts.T(key, 2, 5, "sample.png");
                Assert.NotEqual(key, formatted);
                Assert.False(string.IsNullOrWhiteSpace(formatted), $"{code}/{key}");
                Assert.DoesNotContain("{", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("}", formatted, StringComparison.Ordinal);
                if (placeholders >= 1) Assert.Contains("2", formatted, StringComparison.Ordinal);
            }
        }
    }

    private static GalleryEntry[] BuildPostEntries(MediaAssetSnapshot manifest, CapturedAttachment template,
        int count, Func<int, bool> isVideo)
    {
        ResourceId thread = new("fixture", "g", "1");
        MediaAssetReference baseAsset = Assert.Single(manifest.GetPage());
        CapturedPost post = new("100", 0, PostFieldPresence.All);
        GalleryEntry[] entries = new GalleryEntry[count];
        for (int i = 0; i < count; i++)
        {
            bool video = isVideo(i);
            string fileName = video ? $"clip-{i + 1}.webm" : $"pic-{i + 1}.png";
            MediaAssetReference asset = baseAsset with
            {
                AssetId = $"asset-{i + 1}",
                MediaIdentifier = $"media-{i + 1}",
                OriginalFileName = fileName,
                RequestedFileName = fileName
            };
            CapturedAttachment attachment = template with
            {
                Position = i,
                MediaId = asset.MediaIdentifier,
                OriginalFileName = fileName,
                Width = video ? 640 : 800,
                Height = video ? 360 : 600
            };
            entries[i] = new GalleryEntry(new GalleryAssetKey(thread, manifest.Directory, asset.AssetId),
                manifest, asset, post, attachment, false, false);
        }
        return entries;
    }

    private static void AssertTileMarked(PostMediaFilmstrip strip, int markedIndex)
    {
        for (int i = 0; i < strip.Count; i++)
        {
            ListBoxItem item = strip.ItemAt(i)!;
            Border frame = Assert.IsType<Border>(item.Content);
            Panel layers = Assert.IsType<Panel>(frame.Child);
            Border ring = Assert.Single(layers.Children.OfType<Border>(), edge => edge.Classes.Contains("tile-selection-ring"));
            Border gap = Assert.IsType<Border>(ring.Child);
            Grid pixels = Assert.Single(layers.Children.OfType<Grid>());
            bool expected = i == markedIndex;
            Assert.Equal(expected, item.IsSelected);
            Assert.Equal(new Thickness(2), ring.BorderThickness);
            Assert.Equal(new Thickness(1), gap.BorderThickness);
            Assert.Equal(expected || item.Classes.Contains(":focus-visible") ? 1d : 0d, ring.Opacity);
            Assert.Equal(expected ? 1d : 0.55d, pixels.Opacity, 3);
        }
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
