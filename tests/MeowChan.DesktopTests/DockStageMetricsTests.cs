using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using Semi.Avalonia.DataGrid;
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DockStageMetricsTests
{
    [Theory]
    [InlineData(960)]
    [InlineData(1920)]
    public void HorizontalRatingBarSharesTheStageEdgesWithoutAnInfoColumn(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Border picture = new();
            MediaStageBar bar = new("HorizontalRating");
            bar.EnableRating();
            MediaStageLayout stage = new(picture, bar) { Horizontal = true, Obscured = false };
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, 340));
            Assert.Equal(picture.Bounds.Left, bar.Bounds.Left);
            Assert.Equal(picture.Bounds.Right, bar.Bounds.Right);
            Assert.Equal(picture.Bounds.Bottom, bar.Bounds.Top);
            Assert.Equal(width, bar.Bounds.Width);
        });

    [Theory]
    [InlineData(960, 700, 152)]
    [InlineData(1380, 860, 232)]
    [InlineData(1920, 1040, 292)]
    [InlineData(2560, 1400, 292)]
    public void HorizontalDockKeepsAllColumnsAndTheActionBandInside(int width, int height, int body) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            foreach (bool top in new[] { false, true })
            foreach (double aspect in new[] { 0.67, 1.65 })
            {
                var (stage, picture, bar) = MakeStage(aspect);
                stage.Height = body;
                stage.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                Grid window = new() { Children = { stage } };
                ReaderMediaSidebarLayoutTests.Layout(window, new Size(width, height));
                Assert.Equal(top ? 0 : height - body, stage.Bounds.Top);
                Assert.True(stage.Sections.Horizontal);
                Assert.True(picture.Bounds.Right < stage.Sections.Bounds.Left);
                Assert.True(new Rect(0, 0, width, body).Contains(bar.Bounds));
                Assert.Equal(DockStageMetrics.BandHeight, bar.Bounds.Height);
                Assert.Equal(stage.IsOverlay ? picture.Bounds.Left : stage.Sections.Bounds.Left, bar.Bounds.Left);
                Rect[] occupied = VisibleColumnBounds(stage.Sections);
                Assert.Equal(stage.Sections.Bounds.Width, occupied[^1].Right);
                Assert.All(stage.Sections.Children.Where(column => column.IsVisible), column =>
                {
                    Assert.True(column.Bounds.Width >= DockStageMetrics.InfoColumnMinimum);
                    Assert.True(new Rect(stage.Sections.Bounds.Size).Contains(column.Bounds));
                });
            }
        });

    [Theory]
    [InlineData(607, 96, false)]
    [InlineData(608, 95, false)]
    [InlineData(608, 96, true)]
    [InlineData(608, 199, true)]
    [InlineData(608, 200, true)]
    public void SideBySideSectionsStartAtTheWidthAndHeightThresholds(int width, int height, bool visible) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            var (stage, picture, _) = MakeStage(0.89);
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(width, height));
            Assert.Equal(visible, stage.Sections.Horizontal);
            Assert.Equal(visible, stage.Sections.IsVisible);
            if (visible && height == 200)
            {
                // Avalonia aligns the fractional picture width to whole DIPs at 1×.
                double expected = 200d * 4 / 3;
                Assert.InRange(picture.Bounds.Width, Math.Floor(expected), Math.Ceiling(expected));
            }
            else
                Assert.Equal(visible ? 320 : width, picture.Bounds.Width, 6);
        });

    [Theory]
    [InlineData(1356, 254, 0, 338.66666667)]
    [InlineData(1896, 280, 0, 373.33333333)]
    [InlineData(2536, 280, 0, 373.33333333)]
    [InlineData(1008, 292, 0, 389.33333333)]
    [InlineData(1356, 254, 500, 500)]
    [InlineData(608, 600, 560, 320)]
    public void AutomaticPictureWidthFollowsTheDockAndAStoredWidthWins(
        double width, double height, int stored, double expected) =>
        Assert.Equal(expected, DockStageMetrics.StagePictureWidth(width, height, stored), 7);

    [Fact]
    public void OldPreferencesAndTheTwoInfoTogglesAreIndependent() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Config old = JsonSerializer.Deserialize(
                """{"MediaSections":{"InfoVisible":false},"DownloadPostSections":{"InfoVisible":false}}""",
                ConfigJsonContext.Default.Config)!;
            var sidebar = new ReaderMediaSidebar();
            MediaSectionPreferences saved = old.MediaSections;
            sidebar.ConfigureStageSections(saved, updated => saved = updated);
            var stage = sidebar.PlaceStageSections(new Border(), new MediaStageBar("Info"), horizontalInfo: true);
            stage.Horizontal = true;
            stage.Obscured = false;
            ReaderMediaSidebarLayoutTests.Layout(stage, new Size(1380, 292));
            Assert.True(stage.Sections.IsVisible);
            sidebar.ToggleInfoPanel();
            Assert.False(saved.InfoVisible);
            Assert.True(saved.HorizontalInfoHidden);
            stage.Horizontal = false;
            sidebar.ToggleInfoPanel();
            Assert.False(saved.InfoVisible);
            Assert.True(saved.UsesAutomaticSections);
            Assert.True(saved.HorizontalInfoHidden);

            var posts = new ReaderMediaSidebar();
            posts.ConfigureStageSections(old.DownloadPostSections);
            var postsStage = posts.PlaceStageSections(new Border(), new MediaStageBar("Posts"), allowAutomatic: false);
            postsStage.Horizontal = true;
            postsStage.Obscured = false;
            ReaderMediaSidebarLayoutTests.Layout(postsStage, new Size(1380, 292));
            Assert.False(postsStage.Sections.IsVisible);
        });

    [Theory]
    [InlineData(false, 1380, 860, 232)]
    [InlineData(true, 1380, 860, 232)]
    [InlineData(false, 960, 700, 152)]
    [InlineData(true, 960, 700, 152)]
    [InlineData(false, 960, 700, 199)]
    [InlineData(true, 960, 700, 200)]
    public void HorizontalDockSteppingKeepsSectionAndBarBoundsAcrossTransitions(bool top, int width, int height, int body) =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using LocalPreviewScope privacy = new();
            ReaderMediaSidebar sidebar = new();
            MediaInfoSection post = sidebar.CreatePostSection();
            MediaStageBar bar = new("StepStage");
            Border picture = new();
            MediaStageLayout stage = sidebar.PlaceStageSections(picture, bar, post, horizontalInfo: true);
            stage.Height = body;
            stage.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            sidebar.SetDockPlacement(atBottom: true, width: width);
            Grid root = new() { Children = { sidebar, stage } };
            sidebar.Opacity = 1;
            sidebar.Width = 1;
            sidebar.Height = 1;
            using IDisposable privacyAttachment = privacy.For(LocalPreviewArea.Media).AttachTo(root);
            Window window = new() { Width = width, Height = height, Content = root, Classes = { MotionPolicy.OffClass } };
            using RenderTargetBitmap portrait1 = new(new PixelSize(360, 640));
            using RenderTargetBitmap portrait2 = new(new PixelSize(360, 640));
            using RenderTargetBitmap landscape = new(new PixelSize(640, 360));
            string currentKey = "p1";
            sidebar.SetSectionExposureCallback(exposed =>
            {
                if (exposed) post.Present(() => new TextBlock { Text = "Post " + currentKey }, "#" + currentKey);
                else post.Clear();
            });
            try
            {
                window.Show();
                void PresentReady(string key, string file, RenderTargetBitmap bitmap, int index, int count)
                {
                    currentKey = key;
                    sidebar.Describe("No. " + key, file, $"{bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}", true, mediumKey: key);
                    sidebar.SetImageVerification(true);
                    sidebar.SetTags(["tag-" + key], null);
                    sidebar.SetSectionTagTarget(() => currentKey == key, "blue");
                    sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, key, bitmap.PixelSize);
                    bar.SetPosition(index, count, $"{index} / {count}", key);
                }

                void BeginLoad(string key, string file, int index, int count)
                {
                    currentKey = key;
                    sidebar.Describe("No. " + key, file, string.Empty, true, mediumKey: key);
                    sidebar.SetImageVerification(null);
                    sidebar.ShowLoading(ReaderMediaLoadingLook.DimPrevious, "Loading…");
                    bar.SetPosition(index, count, $"{index} / {count}", key);
                }

                PresentReady("p1", "portrait-1.png", portrait1, 1, 3);
                ContextGestures.Settle(window);
                Assert.True(stage.HorizontalInfoAvailable);
                Assert.True(stage.Sections.Horizontal);
                Assert.Equal(body < DockStageMetrics.StageOverlayBelow, stage.IsOverlay);
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible);
                Assert.True(bar.Next.Focus(NavigationMethod.Tab));
                ContextGestures.Settle(window);
                Assert.Same(bar.Next, window.FocusManager?.GetFocusedElement());
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.Next.IsEffectivelyVisible && bar.Next.IsEffectivelyEnabled);

                Rect pictureBefore = BoundsIn(picture, stage);
                Rect barBefore = BoundsIn(bar, stage);
                Rect sectionsBefore = BoundsIn(stage.Sections, stage);
                Rect[] columnsBefore = VisibleColumnBounds(stage.Sections);
                Rect firstHeaderBefore = BoundsIn(stage.Sections.Sections[0].Header, stage);
                Assert.NotEmpty(columnsBefore);

                // Portrait -> Portrait (slow loading): identical rects before, during and after; focus stays on Next.
                BeginLoad("p2", "portrait-2.png", 2, 3);
                ContextGestures.Settle(window);
                Assert.False(stage.Obscured);
                Assert.True(bar.IsEnabled);
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible);
                Assert.Same(bar.Next, window.FocusManager?.GetFocusedElement());
                Assert.Equal(pictureBefore, BoundsIn(picture, stage));
                Assert.Equal(barBefore, BoundsIn(bar, stage));
                Assert.Equal(sectionsBefore, BoundsIn(stage.Sections, stage));
                Assert.Equal(columnsBefore, VisibleColumnBounds(stage.Sections));
                Assert.Equal(firstHeaderBefore, BoundsIn(stage.Sections.Sections[0].Header, stage));
                Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));

                PresentReady("p2", "portrait-2.png", portrait2, 2, 3);
                ContextGestures.Settle(window);
                Assert.Same(bar.Next, window.FocusManager?.GetFocusedElement());
                Assert.Equal(pictureBefore, BoundsIn(picture, stage));
                Assert.Equal(barBefore, BoundsIn(bar, stage));
                Assert.Equal(sectionsBefore, BoundsIn(stage.Sections, stage));
                Assert.Equal(columnsBefore, VisibleColumnBounds(stage.Sections));
                Assert.Equal(firstHeaderBefore, BoundsIn(stage.Sections.Sections[0].Header, stage));

                // Portrait -> Landscape (slow loading): the dock keeps the same column at every step;
                // reaching 3 / 3 disables Next and transfers focus cleanly to Previous.
                BeginLoad("l3", "landscape-3.png", 3, 3);
                ContextGestures.Settle(window);
                Assert.False(bar.Next.IsEnabled);
                Assert.True(bar.Previous.IsEnabled);
                Assert.Same(bar.Previous, window.FocusManager?.GetFocusedElement());
                Assert.Equal(pictureBefore, BoundsIn(picture, stage));
                Assert.Equal(barBefore, BoundsIn(bar, stage));
                Assert.Equal(sectionsBefore, BoundsIn(stage.Sections, stage));
                Assert.Equal(columnsBefore, VisibleColumnBounds(stage.Sections));

                PresentReady("l3", "landscape-3.png", landscape, 3, 3);
                ContextGestures.Settle(window);
                Assert.Same(bar.Previous, window.FocusManager?.GetFocusedElement());
                Rect pictureLandscape = BoundsIn(picture, stage);
                Rect barLandscape = BoundsIn(bar, stage);
                Rect sectionsLandscape = BoundsIn(stage.Sections, stage);
                Rect[] columnsLandscape = VisibleColumnBounds(stage.Sections);
                Assert.Equal(pictureBefore, pictureLandscape);
                Assert.Equal(barBefore, barLandscape);
                Assert.Equal(sectionsBefore, sectionsLandscape);
                Assert.Equal(columnsBefore, columnsLandscape);
                Assert.Equal(firstHeaderBefore, BoundsIn(stage.Sections.Sections[0].Header, stage));
                if (stage.IsOverlay) Assert.Equal(DockStageMetrics.OverlayActionWidth, pictureLandscape.Width);

                // Landscape -> Portrait (slow loading): the column stays fixed as focus returns to Next.
                BeginLoad("p1", "portrait-1.png", 1, 3);
                ContextGestures.Settle(window);
                Assert.False(bar.Previous.IsEnabled);
                Assert.True(bar.Next.IsEnabled);
                Assert.Same(bar.Next, window.FocusManager?.GetFocusedElement());
                Assert.Equal(pictureLandscape, BoundsIn(picture, stage));
                Assert.Equal(barLandscape, BoundsIn(bar, stage));
                Assert.Equal(sectionsLandscape, BoundsIn(stage.Sections, stage));
                Assert.Equal(columnsLandscape, VisibleColumnBounds(stage.Sections));

                // Synchronous cache hit (Portrait -> Landscape without waiting for Background priority).
                PresentReady("p1", "portrait-1.png", portrait1, 1, 3);
                ContextGestures.Settle(window);
                Assert.Equal(pictureBefore, BoundsIn(picture, stage));
                PresentReady("l3", "landscape-3.png", landscape, 3, 3);
                await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Normal);
                Assert.False(stage.Obscured);
                Assert.True(stage.HorizontalInfoAvailable);
                Assert.Equal(pictureLandscape, BoundsIn(picture, stage));
                Assert.Equal(barLandscape, BoundsIn(bar, stage));
                Assert.Equal(sectionsLandscape, BoundsIn(stage.Sections, stage));
                Assert.True(stage.Sections.Sections.All(section => section.HasContent));

                // Preview privacy clears all metadata and keeps the same side-by-side column bounds.
                PresentReady("p1", "portrait-1.png", portrait1, 1, 3);
                ContextGestures.Settle(window);
                privacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true, LocalMediaPreviewPrivacyMedia = true });
                ContextGestures.Settle(window);
                Assert.True(stage.Protected);
                Assert.False(stage.HorizontalInfoAvailable);
                Assert.True(stage.Sections.IsVisible);
                Assert.True(stage.Sections.Horizontal);
                Assert.All(stage.Sections.Sections, section =>
                {
                    Assert.False(section.HasContent);
                    Assert.Null(section.Header.Content);
                    Assert.Null(ToolTip.GetTip(section.Header));
                    Assert.Null(AutomationProperties.GetName(section.Header));
                });
                Rect privacyPicture = BoundsIn(picture, stage);
                Rect privacyBar = BoundsIn(bar, stage);
                Rect privacySections = BoundsIn(stage.Sections, stage);
                Rect[] privacyColumns = VisibleColumnBounds(stage.Sections);
                Assert.Equal(pictureLandscape.Width, privacyPicture.Width, 0.5);

                // Stepping under Preview privacy keeps identical neutral bounds and exposes zero metadata.
                PresentReady("l3", "landscape-3.png", landscape, 3, 3);
                ContextGestures.Settle(window);
                Assert.Equal(privacyPicture, BoundsIn(picture, stage));
                Assert.Equal(privacyBar, BoundsIn(bar, stage));
                Assert.Equal(privacySections, BoundsIn(stage.Sections, stage));
                Assert.Equal(privacyColumns, VisibleColumnBounds(stage.Sections));
                Assert.All(stage.Sections.Sections, section =>
                {
                    Assert.Null(section.Header.Content);
                    Assert.Null(AutomationProperties.GetName(section.Header));
                });
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RealMediaArchiveReaderAndDownloadsDocksKeepTheFullStageAcrossPaging() =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ResourceId threadId = new("4chan", "g", "981");
            const string threadUrl = "https://boards.4chan.org/g/thread/981";
            using TempDirectory profile = new();
            string downloads = Path.Combine(profile.Path, "downloads");
            Config dlConfig = new()
            {
                DownloadPath = downloads, FirstRunSetupVersion = 1, DownloadsPaused = true, WorkspaceMode = "Advanced",
                Language = "en", SaveUrlsOnExit = false, WindowWidth = 1380, WindowHeight = 860,
                InspectorStartupTab = InspectorDetailTab.Posts,
                ThreadPreviewPlacement = ThreadPreviewPlacement.Bottom,
                DownloadsDetailsDockSize = DetailsDockSize.Large, DownloadsDetailsDockHeight = 280,
                InspectorStageBottomPercent = 65
            };
            dlConfig.SaveConfig(profile.Path);

            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, threadId);
            await ArchiveCleanupFixtures.AssetsAsync(directory,
                new("p1", "original", "a-portrait-1.png", "a-portrait-1.png", PngBytes(360, 640)),
                new("p2", "original", "b-portrait-2.png", "b-portrait-2.png", PngBytes(360, 640, SKColors.LightBlue)),
                new("l3", "original", "c-landscape-3.png", "c-landscape-3.png", PngBytes(640, 360)));
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                await using var archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease);
                await archive.CapturePreservingRevisionsAsync(new(threadId, threadUrl, "Stepping thread",
                    ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                    [
                        new("981", 0, PostFieldPresence.All, Html: "First portrait post",
                            Attachments: [new(0, "p1", Url: "https://offline.invalid/a-portrait-1.png", OriginalFileName: "a-portrait-1.png")]),
                        new("982", 1, PostFieldPresence.All, Html: "Second portrait post",
                            Attachments: [new(0, "p2", Url: "https://offline.invalid/b-portrait-2.png", OriginalFileName: "b-portrait-2.png")]),
                        new("983", 2, PostFieldPresence.All, Html: string.Concat(Enumerable.Repeat("Third landscape post with enough text to wrap across multiple lines. ", 5)),
                            Attachments: [new(0, "l3", Url: "https://offline.invalid/c-landscape-3.png", OriginalFileName: "c-landscape-3.png")])
                    ]));
                await archive.RegisterThreadAsync(new(threadId, threadUrl, "Stepping thread",
                    directory, true, ThreadSourceState.Archived));
            }
            PrivateTagStoreSnapshot tags;
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
                tags = new PrivateTagStore(profile.Path, lease).ReadSnapshot();

            // 1. Real MediaPage host (Bottom & Top, 1380x860 & 960x700 overlay, plus Preview privacy).
            MediaPage mediaPage = new(token => ArchiveReader.OpenAsync(profile.Path, token))
            {
                IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(tags, [], []),
                OpenGallery = (_, _) => Task.CompletedTask
            };
            using LocalPreviewScope mediaPrivacy = new();
            mediaPage.AttachLocalPreviewPrivacy(mediaPrivacy);
            mediaPage.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
            mediaPage.ApplyLayout(mediaPage.PageLayout with { Panel = true, TagList = false }, save: false);
            Window mediaWindow = new() { Content = mediaPage, Width = 1380, Height = 860, Classes = { MotionPolicy.OffClass } };
            try
            {
                mediaWindow.Show();
                await mediaPage.ActivateAsync();
                ContextGestures.Settle(mediaWindow);
                int idxP1 = Enumerable.Range(0, mediaPage.Tiles.Count).Single(i => mediaPage.Tiles[i].Entry.Name == "a-portrait-1.png");
                int idxP2 = Enumerable.Range(0, mediaPage.Tiles.Count).Single(i => mediaPage.Tiles[i].Entry.Name == "b-portrait-2.png");
                int idxL3 = Enumerable.Range(0, mediaPage.Tiles.Count).Single(i => mediaPage.Tiles[i].Entry.Name == "c-landscape-3.png");

                foreach (var (placement, winW, winH, dockH) in new[]
                {
                    (MediaSidebarPlacement.Bottom, 1380, 860, 280),
                    (MediaSidebarPlacement.Top, 1380, 860, 280),
                    (MediaSidebarPlacement.Bottom, 960, 700, 200),
                    (MediaSidebarPlacement.Top, 960, 700, 200)
                })
                {
                    mediaWindow.PlatformImpl!.Resize(new Size(winW, winH), WindowResizeReason.User);
                    mediaPage.RestorePanelDock(placement, dockH);
                    mediaPage.Grid.SelectedIndex = idxP1;
                    ContextGestures.Settle(mediaWindow);
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        mediaWindow.UpdateLayout();
                        return mediaPage.Panel is { CanExposeStageSections: true, IsShowingStalePicture: false }
                            && mediaPage.PostDock is { HasPost: true }
                            && mediaPage.PanelRow?.Index == idxP1 && mediaPage.PanelTask.IsCompleted;
                    }, $"Media ready at {placement} {winW}x{winH}");
                    ContextGestures.Settle(mediaWindow);
                    ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(mediaPage.Panel);
                    MediaStagePostSection postDock = Assert.IsType<MediaStagePostSection>(mediaPage.PostDock);
                    MediaStageLayout stage = Assert.IsType<MediaStageLayout>(postDock.Child);
                    MediaStageBar bar = postDock.StageBar;
                    Assert.True(stage.Horizontal);
                    Assert.True(stage.IsOverlay);
                    Assert.False(stage.Sections.Horizontal);
                    Assert.Equal(new Rect(stage.Bounds.Size), BoundsIn(panel.Card, stage));

                    Rect barBefore = BoundsIn(bar, stage);
                    Rect sectionsBefore = BoundsIn(stage.Sections, stage);
                    Rect cardBefore = BoundsIn(panel.Card, stage);
                    Button activeNav = bar.Next.IsEnabled ? bar.Next : bar.Previous;
                    bool activeStaysEnabled = ReferenceEquals(activeNav, bar.Next)
                        ? idxP2 + 1 < mediaPage.Tiles.Count
                        : idxP2 > 0;
                    Button expectedNav = activeStaysEnabled ? activeNav
                        : ReferenceEquals(activeNav, bar.Next) ? bar.Previous : bar.Next;
                    Assert.True(activeNav.Focus(NavigationMethod.Tab));
                    ContextGestures.Settle(mediaWindow);

                    // Gate portrait-2 decode so we assert the live "during loading" state.
                    TaskCompletionSource decodeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource releaseDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    panel.BeforePreviewDecodeForTests = async (_, ct) =>
                    {
                        decodeStarted.TrySetResult();
                        await releaseDecode.Task.WaitAsync(ct);
                    };
                    try
                    {
                        mediaPage.Grid.SelectedIndex = idxP2;
                        await BooruTestSupport.WaitAsync(() => decodeStarted.Task.IsCompleted, "Media portrait-2 decode start");
                        ContextGestures.Settle(mediaWindow);

                        Assert.False(stage.Obscured);
                        Assert.True(bar.IsEnabled);
                        Assert.Same(expectedNav, mediaWindow.FocusManager?.GetFocusedElement());
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));
                        Assert.Equal(cardBefore, BoundsIn(panel.Card, stage));
                    }
                    finally
                    {
                        panel.BeforePreviewDecodeForTests = null;
                        releaseDecode.TrySetResult();
                    }
                    await BooruTestSupport.WaitAsync(() => mediaPage.PanelRow?.Index == idxP2 && mediaPage.PanelTask.IsCompleted
                        && panel.CanExposeStageSections && !panel.IsShowingStalePicture && postDock.HasPost, "Media portrait-2 loaded");
                    ContextGestures.Settle(mediaWindow);
                    Assert.Equal(barBefore, BoundsIn(bar, stage));
                    Assert.Equal(sectionsBefore, BoundsIn(stage.Sections, stage));
                    Assert.Equal(cardBefore, BoundsIn(panel.Card, stage));

                    // Portrait -> Landscape: holds Portrait aspect during loading.
                    TaskCompletionSource l3Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource l3Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    panel.BeforePreviewDecodeForTests = async (_, ct) =>
                    {
                        l3Started.TrySetResult();
                        await l3Release.Task.WaitAsync(ct);
                    };
                    try
                    {
                        mediaPage.Grid.SelectedIndex = idxL3;
                        await BooruTestSupport.WaitAsync(() => l3Started.Task.IsCompleted, "Media landscape-3 decode start");
                        ContextGestures.Settle(mediaWindow);
                        Assert.Equal(cardBefore, BoundsIn(panel.Card, stage));
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));
                    }
                    finally
                    {
                        panel.BeforePreviewDecodeForTests = null;
                        l3Release.TrySetResult();
                    }
                    await BooruTestSupport.WaitAsync(() => mediaPage.PanelRow?.Index == idxL3 && mediaPage.PanelTask.IsCompleted
                        && panel.CanExposeStageSections && !panel.IsShowingStalePicture && postDock.HasPost, "Media landscape-3 loaded");
                    ContextGestures.Settle(mediaWindow);
                    Assert.Equal(cardBefore, BoundsIn(panel.Card, stage));
                    Assert.Equal(barBefore, BoundsIn(bar, stage));
                    Assert.Equal(sectionsBefore, BoundsIn(stage.Sections, stage));
                }

                foreach (var placement in new[] { MediaSidebarPlacement.Top, MediaSidebarPlacement.Bottom })
                foreach (int width in new[] { 1920, 2560 })
                {
                    mediaWindow.PlatformImpl!.Resize(new Size(width, 1080), WindowResizeReason.User);
                    mediaPage.RestorePanelDock(placement, 360);
                    ContextGestures.Settle(mediaWindow);
                    MediaStagePostSection dock = mediaPage.PostDock!;
                    MediaStageLayout stage = Assert.IsType<MediaStageLayout>(dock.Child);
                    Assert.True(stage.Sections.Horizontal);
                    Assert.True(dock.IsExpanded);
                    await BooruTestSupport.WaitAsync(() => dock.Replies.Opening != null, "wide landscape post");
                    ContextGestures.Settle(mediaWindow);
                    AssertWideColumns(stage, withPost: true);
                    PanelResizeGrip split = Assert.Single(stage.Children.OfType<PanelResizeGrip>());
                    Assert.True(split.IsEffectivelyVisible && split.IsEffectivelyEnabled);
                    mediaPage.ApplyLayoutLock(true, save: false);
                    ContextGestures.Settle(mediaWindow);
                    Assert.False(split.IsEffectivelyVisible);
                    Assert.False(split.IsEffectivelyEnabled);
                    mediaPage.ApplyLayoutLock(false, save: false);
                    ContextGestures.Settle(mediaWindow);
                    Assert.True(split.IsEffectivelyVisible && split.IsEffectivelyEnabled);
                    Assert.Contains(dock.Replies.GetVisualDescendants().OfType<ReaderBodyTextBlock>(),
                        text => text.IsEffectivelyVisible && text.Bounds.Height > 2 * text.FontSize
                            && BoundsIn(text, stage).Bottom <= BoundsIn(dock.Disclosure, stage).Top);
                }

                // MediaPage Preview privacy at 1380x860 bottom dock.
                mediaWindow.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
                mediaPage.RestorePanelDock(MediaSidebarPlacement.Bottom, 280);
                mediaPage.Grid.SelectedIndex = idxP1;
                ContextGestures.Settle(mediaWindow);
                ReaderMediaSidebar mediaPanel = Assert.IsType<ReaderMediaSidebar>(mediaPage.Panel);
                MediaStageLayout mediaStage = Assert.IsType<MediaStageLayout>(mediaPage.PostDock!.Child);
                await BooruTestSupport.WaitAsync(() => mediaPage.PanelRow?.Index == idxP1 && mediaPage.PanelTask.IsCompleted
                    && mediaPanel.CanExposeStageSections, "Media ready before privacy");
                mediaPrivacy.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true, LocalMediaPreviewPrivacyMedia = true });
                ContextGestures.Settle(mediaWindow);
                Assert.True(mediaStage.Protected);
                Assert.False(mediaStage.Sections.IsVisible);
                Assert.Equal(new Rect(mediaStage.Bounds.Size), BoundsIn(mediaPanel.Card, mediaStage));
                Assert.All(mediaStage.Sections.Sections, section =>
                {
                    Assert.Null(section.Header.Content);
                    Assert.Null(AutomationProperties.GetName(section.Header));
                });
                mediaPanel.ToggleDetails();
                ContextGestures.Settle(mediaWindow);
                Assert.False(mediaPanel.FactsFlyout.IsOpen);
            }
            finally
            {
                mediaWindow.Close();
                mediaPage.EndLifetime();
            }

            // 2 & 3. Embedded ArchivePage and detached Large Reader (Bottom & Top, 1380x860 & 960x700).
            ArchivePage archivePage = ReaderMediaSidebarLayoutTests.Page();
            archivePage.IsReadable = true;
            archivePage.ArchiveThreadListHiddenPreference = true;
            using RenderTargetBitmap archiveP1 = new(new PixelSize(360, 640));
            using RenderTargetBitmap archiveP2 = new(new PixelSize(360, 640));
            using RenderTargetBitmap archiveL3 = new(new PixelSize(640, 360));
            foreach (bool largeReader in new[] { false, true })
            {
                Control hostContent = largeReader ? archivePage.DetachReader() : archivePage;
                Window readerWindow = new() { Width = 1380, Height = 860, Content = hostContent, Classes = { MotionPolicy.OffClass } };
                try
                {
                    readerWindow.Show();
                    if (!largeReader)
                    {
                        ArchivedThreadView thread = new(new ArchiveThreadSummary(threadId, "https://offline.invalid/981",
                            "Stepping thread", "", ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 3, 3),
                            [
                                new CapturedPost("981", 0, PostFieldPresence.All, Attachments: [new(0, "p1", OriginalFileName: "portrait-1.png")]),
                                new CapturedPost("982", 1, PostFieldPresence.All, Attachments: [new(0, "p2", OriginalFileName: "portrait-2.png")]),
                                new CapturedPost("983", 2, PostFieldPresence.All, Attachments: [new(0, "l3", OriginalFileName: "landscape-3.png")])
                            ], decimalPostOrder: true);
                        await archivePage.LoadThreadAsync(threadId, true, thread);
                        archivePage.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
                    }
                    foreach (var (placement, winW, winH, dockH) in new[]
                    {
                        (MediaSidebarPlacement.Bottom, 1380, 860, 280),
                        (MediaSidebarPlacement.Top, 1380, 860, 280),
                        (MediaSidebarPlacement.Bottom, 960, 700, 200)
                    })
                    {
                        readerWindow.PlatformImpl!.Resize(new Size(winW, winH), WindowResizeReason.User);
                        archivePage.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
                        {
                            ReaderMediaSidebar = true, ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                            ReaderMediaSidebarPlacement = placement, ReaderMediaSidebarDockHeight = dockH
                        }));
                        ContextGestures.Settle(readerWindow);
                        await archivePage.MediaLoadTask;
                        await archivePage.MediaSidebarTask;
                        ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(archivePage.MediaSidebar);
                        MediaStageLayout stage = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageLayout>());
                        MediaStageBar bar = Assert.IsType<MediaStageBar>(sidebar.StageBar);

                        sidebar.Describe("No. 981", "portrait-1.png", "360×640", true, mediumKey: "r-p1");
                        sidebar.SetImageVerification(true);
                        sidebar.SetTags(["alpha"], null);
                        sidebar.SetSectionTagTarget(() => true, null);
                        sidebar.ShowPicture(archiveP1, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "r-p1", archiveP1.PixelSize);
                        ContextGestures.Settle(readerWindow);
                        Assert.True(stage.Horizontal);
                        Assert.True(stage.IsOverlay);
                        Assert.False(stage.Sections.Horizontal);
                        Rect cardBefore = BoundsIn(sidebar.Card, stage);
                        Assert.Equal(new Rect(stage.Bounds.Size), cardBefore);

                        Rect barBefore = BoundsIn(bar, stage);
                        Rect tabsBefore = BoundsIn(stage.Sections, stage);
                        // Loading the next portrait keeps the picture and action band in place.
                        sidebar.Describe("No. 982", "portrait-2.png", string.Empty, true, mediumKey: "r-p2");
                        sidebar.SetImageVerification(null);
                        sidebar.ShowLoading(ReaderMediaLoadingLook.DimPrevious, "Loading…");
                        ContextGestures.Settle(readerWindow);
                        Assert.False(stage.Obscured);
                        Assert.True(bar.IsEnabled);
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));

                        sidebar.SetImageVerification(true);
                        sidebar.SetTags(["beta"], null);
                        sidebar.SetSectionTagTarget(() => true, null);
                        sidebar.ShowPicture(archiveP2, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "r-p2", archiveP2.PixelSize);
                        ContextGestures.Settle(readerWindow);
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.Equal(cardBefore, BoundsIn(sidebar.Card, stage));
                        Assert.Equal(tabsBefore, BoundsIn(stage.Sections, stage));

                        // Loading and publishing landscape both keep the same stage and action band.
                        sidebar.Describe("No. 983", "landscape-3.png", string.Empty, true, mediumKey: "r-l3");
                        sidebar.SetImageVerification(null);
                        sidebar.ShowLoading(ReaderMediaLoadingLook.DimPrevious, "Loading…");
                        ContextGestures.Settle(readerWindow);
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.All(stage.Sections.Sections, section => Assert.False(section.HasContent));

                        sidebar.SetImageVerification(true);
                        sidebar.ShowPicture(archiveL3, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "r-l3", archiveL3.PixelSize);
                        ContextGestures.Settle(readerWindow);
                        Assert.True(stage.HorizontalInfoAvailable);
                        Assert.Equal(barBefore, BoundsIn(bar, stage));
                        Assert.Equal(cardBefore, BoundsIn(sidebar.Card, stage));
                        Assert.Equal(tabsBefore, BoundsIn(stage.Sections, stage));
                    }
                }
                finally
                {
                    if (largeReader) { readerWindow.Content = null; archivePage.AttachReader(hostContent); }
                    readerWindow.Close();
                }
            }
            archivePage.EndLifetime();

            // 4. Real Downloads · Media host (MainWindow InspectorMediaStage in bottom dock).
            if (!Application.Current!.Styles.OfType<DataGridSemiTheme>().Any())
                Application.Current.Styles.Insert(1, new DataGridSemiTheme());
            using OfflineTransport offline = new();
            using HttpClient http = new(offline, disposeHandler: false);
            await using DesktopSessionHost session = new(profile.Path, [new FourChanImageBoard(http)],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow mainWindow = new(session) { Width = 1380, Height = 860, Classes = { MotionPolicy.OffClass } };
            DownloadWindowFixture downloadsFixture = new(mainWindow, session);
            mainWindow.Show();
            mainWindow.PlatformImpl!.Activated?.Invoke();
            await mainWindow.StartupTimingRestoreTask;
            long watch = Assert.IsType<long>((await session.AddAsync(threadUrl)).WatchId);
            await BooruTestSupport.WaitAsync(() => mainWindow.VisibleThreads.Any(row => row.WatchId == watch), "Downloads watched thread");
            downloadsFixture.Select(watch);
            downloadsFixture.CallWindow("OpenWorkspaceDetails");
            downloadsFixture.SelectInspectorTab("InspectorMediaTab");
            var inspectorGrid = downloadsFixture.Find<InspectorMediaGrid>("InspectorMediaGrid");
            var inspectorStageHost = downloadsFixture.Find<Grid>("InspectorMediaStageHost");
            await BooruTestSupport.WaitAsync(() => inspectorGrid.ItemCount >= 3, "Downloads media grid items");
            Assert.True(mainWindow.TryRunDownloadsDockPlacement(MediaPanelKeys.PlacementBottomCommandId));
            downloadsFixture.Layout();
            int dlIdxP1 = Enumerable.Range(0, inspectorGrid.ItemCount)
                .Single(i => Assert.IsType<GalleryEntry>(inspectorGrid.Items[i]).Asset.OriginalFileName == "a-portrait-1.png");
            int dlIdxP2 = Enumerable.Range(0, inspectorGrid.ItemCount)
                .Single(i => Assert.IsType<GalleryEntry>(inspectorGrid.Items[i]).Asset.OriginalFileName == "b-portrait-2.png");
            int dlIdxL3 = Enumerable.Range(0, inspectorGrid.ItemCount)
                .Single(i => Assert.IsType<GalleryEntry>(inspectorGrid.Items[i]).Asset.OriginalFileName == "c-landscape-3.png");
            inspectorGrid.SelectAndReveal(dlIdxP1);
            await BooruTestSupport.WaitAsync(() => mainWindow.InspectorMediaStage is { IsEffectivelyVisible: true, CanExposeStageSections: true }
                && inspectorStageHost.GetVisualDescendants().OfType<MediaStageLayout>().Any(), "Downloads media stage ready");
            downloadsFixture.Layout();

            ReaderMediaSidebar inspectorStage = Assert.IsType<ReaderMediaSidebar>(mainWindow.InspectorMediaStage);
            MediaStageLayout downloadsLayout = Assert.Single(inspectorStageHost.GetVisualDescendants().OfType<MediaStageLayout>());
            MediaStageBar downloadsBar = Assert.Single(downloadsLayout.Children.OfType<MediaStageBar>());
            Assert.True(downloadsLayout.Horizontal);
            Assert.True(downloadsLayout.IsOverlay);
            Assert.False(downloadsLayout.Sections.Horizontal);
            Rect dlCardBefore = BoundsIn(inspectorStage.Card, downloadsLayout);
            Assert.Equal(new Rect(downloadsLayout.Bounds.Size), dlCardBefore);

            Rect dlBarBefore = BoundsIn(downloadsBar, downloadsLayout);
            Rect dlSectionsBefore = BoundsIn(downloadsLayout.Sections, downloadsLayout);

            // Simulate the exact RefreshInspectorStagedEntry loading sequence (ShowPlaceholder -> Describe -> SetImageVerification(null)).
            inspectorStage.ShowPlaceholder("Loading…");
            inspectorStage.Describe(string.Empty, "b-portrait-2.png", string.Empty, true, mediumKey: "dl-p2");
            inspectorStage.SetImageVerification(null);
            downloadsFixture.Layout();
            Assert.False(downloadsLayout.Obscured);
            Assert.True(downloadsBar.IsEnabled);
            Assert.Equal(dlBarBefore, BoundsIn(downloadsBar, downloadsLayout));
            Assert.Equal(dlCardBefore, BoundsIn(inspectorStage.Card, downloadsLayout));

            inspectorGrid.SelectAndReveal(dlIdxP2);
            await BooruTestSupport.WaitAsync(() => inspectorStage.CanExposeStageSections
                && ReferenceEquals(inspectorGrid.PreviewSelection, inspectorGrid.Items[dlIdxP2]),
                "Downloads portrait-2 loaded");
            downloadsFixture.Layout();
            Assert.Equal(dlSectionsBefore, BoundsIn(downloadsLayout.Sections, downloadsLayout));
            Assert.Equal(dlBarBefore, BoundsIn(downloadsBar, downloadsLayout));
            Assert.Equal(dlCardBefore, BoundsIn(inspectorStage.Card, downloadsLayout));

            // Portrait -> Landscape in Downloads · Media keeps the same bounds throughout.
            inspectorStage.ShowPlaceholder("Loading…");
            inspectorStage.Describe(string.Empty, "c-landscape-3.png", string.Empty, true, mediumKey: "dl-l3");
            inspectorStage.SetImageVerification(null);
            downloadsFixture.Layout();
            Assert.Equal(dlBarBefore, BoundsIn(downloadsBar, downloadsLayout));
            Assert.Equal(dlCardBefore, BoundsIn(inspectorStage.Card, downloadsLayout));

            inspectorGrid.SelectAndReveal(dlIdxL3);
            await BooruTestSupport.WaitAsync(() => inspectorStage.CanExposeStageSections
                && ReferenceEquals(inspectorGrid.PreviewSelection, inspectorGrid.Items[dlIdxL3]),
                "Downloads landscape-3 loaded");
            downloadsFixture.Layout();
            Assert.Equal(dlSectionsBefore, BoundsIn(downloadsLayout.Sections, downloadsLayout));
            Assert.True(downloadsLayout.HorizontalInfoAvailable);
            Assert.Equal(dlBarBefore, BoundsIn(downloadsBar, downloadsLayout));
            Assert.Equal(dlCardBefore, BoundsIn(inspectorStage.Card, downloadsLayout));

            var handle = downloadsFixture.Find<PanelResizeGrip>("InspectorMediaStageGrip");
            Assert.True(handle.Focus(NavigationMethod.Tab));
            await session.FlushPreferencesAsync();
            string settingsPath = Path.Combine(profile.Path, "settings.json");
            string preferencesBefore = File.ReadAllText(settingsPath);
            handle.ResizeStarted!.Invoke();
            for (int step = 1; step <= 20; step++)
            {
                handle.ResizeMoved!.Invoke(step * 2);
                downloadsFixture.Layout();
                Assert.Equal(preferencesBefore, File.ReadAllText(settingsPath));
                Assert.Same(handle, mainWindow.FocusManager?.GetFocusedElement());
            }
            handle.ResizeCompleted!.Invoke();
            Assert.True(handle.IsEffectivelyVisible && handle.IsEffectivelyEnabled);
        });

    [Fact]
    public void BottomDockFactsAndTabsKeepIndependentStateAtNarrowAndWideWidths() =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();

            // Part 1: Direct ReaderMediaSidebar below 608 width and below 96 height.
            ReaderMediaSidebar sidebar = new();
            MediaSectionPreferences saved = new();
            int saves = 0;
            sidebar.ConfigureStageSections(saved, updated => { saved = updated; saves++; });
            MediaStageBar bar = sidebar.AttachStageBar("SmallDockBar", sections: true);
            MediaStageLayout stage = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageLayout>());
            sidebar.VerticalAlignment = VerticalAlignment.Bottom;
            sidebar.Height = 280;
            Window window = new() { Content = new Grid { Children = { sidebar } }, Width = 607, Height = 800, Classes = { MotionPolicy.OffClass } };
            using RenderTargetBitmap picture = new(new PixelSize(360, 640));
            try
            {
                window.Show();
                sidebar.SetDockPlacement(atBottom: true, width: 607);
                sidebar.Describe("No. 7", "small.png", "360×640", true, mediumKey: "small");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["tag"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "small", picture.PixelSize);
                ContextGestures.Settle(window);

                foreach (var (w, h) in new[] { (607, 280), (900, 130), (1380, 320) })
                {
                    BooruReviewTestPlatform.Resize(window, w);
                    sidebar.Height = h;
                    sidebar.SetDockPlacement(atBottom: true, width: w);
                    ContextGestures.Settle(window);
                    Assert.True(stage.HorizontalInfoAvailable);
                    Assert.True(sidebar.InfoVisible);
                    Rect frame = BoundsIn(sidebar.Frame, sidebar);
                    MenuItem infoMenu = Assert.Single(bar.OverflowItems(() => true).OfType<MenuItem>(), item => Equals(item.Tag, MediaInfoSections.InfoKey));
                    Assert.True(infoMenu.IsChecked);
                    int previousSaves = saves;

                    ContextGestures.Click(sidebar.InfoToggle);
                    Assert.True(sidebar.FactsFlyout.IsOpen);
                    Assert.True(sidebar.InfoToggle.IsChecked);
                    Assert.Equal(previousSaves, saves);
                    ContextGestures.Click(sidebar.InfoToggle);
                    Assert.False(sidebar.FactsFlyout.IsOpen);
                    Assert.False(sidebar.InfoToggle.IsChecked);
                    Assert.Equal(previousSaves, saves);

                    sidebar.ToggleInfoPanel();
                    ContextGestures.Settle(window);
                    Assert.False(saved.InfoVisible);
                    Assert.False(saved.HorizontalInfoHidden);
                    Assert.Equal(previousSaves + 1, saves);
                    Assert.False(stage.Sections.IsVisible);
                    Assert.Equal(frame, BoundsIn(sidebar.Frame, sidebar));

                    sidebar.ToggleInfoPanel();
                    ContextGestures.Settle(window);
                    Assert.True(saved.InfoVisible);
                    Assert.False(saved.HorizontalInfoHidden);
                    Assert.Equal(previousSaves + 2, saves);
                    Assert.True(stage.Sections.IsVisible);
                    Assert.False(sidebar.FactsFlyout.IsOpen);
                }
            }
            finally { window.Close(); }

            // The page commands use the same tabs in bottom docks on both sides of the old split threshold.
            ResourceId threadId = new("4chan", "g", "982");
            using TempDirectory profile = new();
            string directory = ArchiveCleanupFixtures.DirectoryFor(Path.Combine(profile.Path, "downloads"), threadId);
            await ArchiveCleanupFixtures.AssetsAsync(directory,
                new ArchiveCleanupFixtures.Asset("m1", "original", "pic.png", "pic.png", PngBytes(360, 640)));
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                await using var archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease);
                await archive.CapturePreservingRevisionsAsync(new(threadId, "https://offline.invalid/982", "Small dock thread",
                    ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory,
                    [
                        new("982", 0, PostFieldPresence.All, Html: "Post body",
                            Attachments: [new(0, "m1", Url: "https://offline.invalid/pic.png", OriginalFileName: "pic.png")])
                    ]));
            }
            PrivateTagStoreSnapshot tags;
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
                tags = new PrivateTagStore(profile.Path, lease).ReadSnapshot();

            MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
            {
                IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(tags, [], []),
                OpenGallery = (_, _) => Task.CompletedTask
            };
            MediaSectionPreferences? savedMedia = null;
            page.SavePanelSetting = apply =>
            {
                Config probe = new();
                apply(probe);
                savedMedia = probe.MediaSections;
            };
            page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
            page.ApplyLayout(page.PageLayout with { Panel = true, TagList = false }, save: false);
            page.RestorePanelDock(MediaSidebarPlacement.Bottom, 280);
            Window pageWindow = new() { Content = page, Width = 580, Height = 800, Classes = { MotionPolicy.OffClass } };
            try
            {
                pageWindow.Show();
                await page.ActivateAsync();
                page.Grid.SelectedIndex = 0;
                await BooruTestSupport.WaitAsync(() => page.Panel is { CanExposeStageSections: true } && page.PostDock is { HasPost: true },
                    "Media page small bottom dock ready");
                ContextGestures.Settle(pageWindow);
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);

                Assert.True(panel.IsBottomDock);
                Assert.True(panel.HorizontalInfoAvailable);
                Assert.True(page.ReadMediaView().Find(MediaInfoSections.InfoKey)!.Checked);
                Assert.True(page.CanTogglePanelPost);

                page.TogglePanelPost();
                ContextGestures.Settle(pageWindow);
                Assert.Equal(MediaInfoSectionKind.Post, savedMedia?.OpenSection);
                Assert.True(dock.IsExpanded);
                Assert.Same(dock.Disclosure, pageWindow.FocusManager?.GetFocusedElement());

                BooruReviewTestPlatform.Resize(pageWindow, 1380);
                ContextGestures.Settle(pageWindow);
                Assert.True(dock.IsExpanded);
                Assert.True(page.CanTogglePanelPost);
                Assert.True(page.ReadMediaView().Find(MediaInfoSections.InfoKey)!.Checked);

                page.TogglePanelPost();
                ContextGestures.Settle(pageWindow);
                Assert.Equal(MediaInfoSectionKind.None, savedMedia?.OpenSection);
                Assert.False(dock.IsExpanded);
                Assert.False(panel.FactsFlyout.IsOpen);
                Assert.True(page.ReadMediaView().Find(MediaInfoSections.InfoKey)!.Checked);
            }
            finally
            {
                pageWindow.Close();
                page.EndLifetime();
            }

            // ArchivePage ReadReaderView checkmark below vs above 608 DIP.
            ArchivePage archivePage = ReaderMediaSidebarLayoutTests.Page();
            archivePage.IsReadable = true;
            archivePage.ArchiveThreadListHiddenPreference = true;
            Window archiveWindow = new() { Content = archivePage, Width = 580, Height = 800, Classes = { MotionPolicy.OffClass } };
            try
            {
                archiveWindow.Show();
                archivePage.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config
                {
                    ReaderMediaSidebar = true, ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways,
                    ReaderMediaSidebarPlacement = MediaSidebarPlacement.Bottom, ReaderMediaSidebarDockHeight = 280
                }));
                ArchivedThreadView thread = new(new ArchiveThreadSummary(threadId, "https://offline.invalid/982",
                    "Small dock thread", "", ThreadSourceState.Archived, true, DateTimeOffset.UnixEpoch, null, 1, 1),
                    [new CapturedPost("982", 0, PostFieldPresence.All, Attachments: [new(0, "m1", OriginalFileName: "pic.png")])],
                    decimalPostOrder: true);
                await archivePage.LoadThreadAsync(threadId, true, thread);
                archivePage.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
                ContextGestures.Settle(archiveWindow);
                Assert.True(archivePage.IsMediaSidebarShown);
                ReaderMediaSidebar sidebarInArchive = Assert.IsType<ReaderMediaSidebar>(archivePage.MediaSidebar);
                sidebarInArchive.Describe("No. 982", "pic.png", "360×640", true, mediumKey: "arch-m1");
                sidebarInArchive.SetImageVerification(true);
                sidebarInArchive.ShowPicture(picture, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "arch-m1", picture.PixelSize);
                ContextGestures.Settle(archiveWindow);

                Assert.True(sidebarInArchive.HorizontalInfoAvailable);
                Assert.True(archivePage.ReadReaderView(new Config()).Find(MediaInfoSections.InfoKey)!.Checked);

                BooruReviewTestPlatform.Resize(archiveWindow, 1380);
                ContextGestures.Settle(archiveWindow);
                Assert.True(sidebarInArchive.HorizontalInfoAvailable);
                Assert.True(archivePage.ReadReaderView(new Config()).Find(MediaInfoSections.InfoKey)!.Checked);
            }
            finally
            {
                archiveWindow.Close();
                archivePage.EndLifetime();
            }
        });

    [Fact]
    public void VerticalSectionHeaderKeepsFocusDuringLoading() =>
        BooruComponentDispatcher.Run(() =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new();
            sidebar.ConfigureStageSections(new() { AutoExpand = false });
            MediaStageBar bar = sidebar.AttachStageBar("VerticalFocusBar", sections: true);
            MediaStageLayout stage = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageLayout>());
            Window window = new() { Content = sidebar, Width = 420, Height = 820, Classes = { MotionPolicy.OffClass } };
            using RenderTargetBitmap first = new(new PixelSize(360, 640));
            using RenderTargetBitmap second = new(new PixelSize(360, 640));
            try
            {
                window.Show();
                sidebar.SetDockPlacement(atBottom: false);
                sidebar.ToggleInfoPanel();
                sidebar.Describe("No. 1", "a.png", "360×640", true, mediumKey: "a");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["one"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(first, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "a", first.PixelSize);
                ContextGestures.Settle(window);

                DisclosureButton header = Assert.IsType<DisclosureButton>(sidebar.SectionFocusTarget);
                Assert.True(header.Focus(NavigationMethod.Tab));
                ContextGestures.Settle(window);
                Assert.Same(header, window.FocusManager?.GetFocusedElement());

                // Stepping to the next medium clears content but keeps focus on the focused section header.
                sidebar.Describe("No. 2", "b.png", string.Empty, true, mediumKey: "b");
                sidebar.ShowLoading(ReaderMediaLoadingLook.DimPrevious, "Loading…");
                ContextGestures.Settle(window);
                Assert.Same(header, window.FocusManager?.GetFocusedElement());

                sidebar.SetImageVerification(true);
                sidebar.SetTags(["two"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(second, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "b", second.PixelSize);
                ContextGestures.Settle(window);
                Assert.Same(header, window.FocusManager?.GetFocusedElement());
            }
            finally { window.Close(); }
        });

    [Fact]
    public void HorizontalBottomDockHidesSectionChevronsWhileShiftITogglesAllColumnsAndSideModeRestoresDisclosures() =>
        BooruComponentDispatcher.Run(() =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new() { DecisionKeyContext = "media" };
            MediaInfoSection post = sidebar.CreatePostSection();
            MediaStageBar bar = new("HorizontalChevrons");
            Border picture = new();
            MediaStageLayout stage = sidebar.PlaceStageSections(picture, bar, post, horizontalInfo: true);
            stage.Height = 280;
            sidebar.SetDockPlacement(atBottom: true, width: 1380);
            sidebar.SetSectionExposureCallback(exposed =>
            {
                if (exposed) post.Present(() => new TextBlock { Text = "Reply body" }, "#1");
                else post.Clear();
            });
            sidebar.Frame.Focusable = true;
            Window window = new()
            {
                Width = 1380, Height = 1040,
                Content = new Grid { Children = { sidebar, stage } },
                Classes = { MotionPolicy.OffClass }
            };
            using RenderTargetBitmap landscape = new(new PixelSize(1920, 1080));
            try
            {
                window.Show();
                sidebar.Describe("No. 1", "IMG_8232.jpg", "1920×1080", true, mediumKey: "m1");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["landscape"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(landscape, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "m1", landscape.PixelSize);
                ContextGestures.Settle(window);

                Assert.True(stage.Sections.Horizontal);
                Assert.True(stage.Sections.IsVisible);
                Assert.All(stage.Sections.Sections, section =>
                {
                    Assert.True(section.HasContent);
                    Assert.False(section.Header.IsEnabled);
                    Assert.False(section.Header.Focusable);
                    Assert.False(section.Header.IsTabStop);
                    Assert.Null(ToolTip.GetTip(section.Header));
                    IconGlyph chevron = Assert.Single(section.Header.GetVisualDescendants().OfType<IconGlyph>());
                    Assert.False(chevron.IsVisible);
                });

                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                Assert.True(sidebar.RouteInfoKey(new KeyEventArgs
                {
                    Key = Key.I, KeyModifiers = KeyModifiers.Shift, Source = sidebar.Frame
                }));
                ContextGestures.Settle(window);
                Assert.False(stage.Sections.IsVisible);

                Assert.True(sidebar.RouteInfoKey(new KeyEventArgs
                {
                    Key = Key.I, KeyModifiers = KeyModifiers.Shift, Source = sidebar.Frame
                }));
                ContextGestures.Settle(window);
                Assert.True(stage.Sections.IsVisible);

                sidebar.SetDockPlacement(atBottom: false);
                stage.Height = double.NaN;
                window.Width = 420;
                ContextGestures.Settle(window);
                Assert.False(stage.Sections.Horizontal);
                Assert.All(stage.Sections.Sections, section =>
                {
                    Assert.True(section.Header.IsEnabled);
                    Assert.True(section.Header.Focusable);
                    Assert.True(section.Header.IsTabStop);
                    Assert.Null(ToolTip.GetTip(section.Header));
                    Assert.StartsWith(section.Title, AutomationProperties.GetName(section.Header));
                    IconGlyph chevron = Assert.Single(section.Header.GetVisualDescendants().OfType<IconGlyph>());
                    Assert.True(chevron.IsVisible);
                });
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ClosingFactsFlyoutRefreshesOpenViewFlyoutInfoSwitchAndStageColumnVisibilityReportsTrue() =>
        BooruComponentDispatcher.Run(() =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new() { DecisionKeyContext = "downloads" };
            Button trigger = new();
            Window window = new()
            {
                Width = 1380, Height = 1040,
                Content = new Grid { Children = { trigger, sidebar } },
                Classes = { MotionPolicy.OffClass }
            };
            ViewFlyout view = null!;
            view = new ViewFlyout("DownloadsInfoSyncView",
                () => new ViewFlyoutModel(
                [
                    new("view.show",
                    [
                        ViewRow.Switch(new(LayoutMenuRowKind.Toggle, MediaInfoSections.InfoKey, Texts.T(MediaInfoSections.InfoKey))
                        {
                            Checked = sidebar.InfoVisible
                        })
                    ])
                ], new(LayoutMenuRowKind.Action, "reset", "")),
                row =>
                {
                    if (row.Id == MediaInfoSections.InfoKey) sidebar.ToggleInfoPanel();
                },
                ViewFlyout.MoreId, () => { });
            sidebar.InfoVisibilityChanged += () => view.Refresh();
            using RenderTargetBitmap landscape = new(new PixelSize(1920, 1080));
            try
            {
                window.Show();
                sidebar.Describe("No. 1", "IMG_8232.jpg", "1920×1080", true, mediumKey: "d1");
                sidebar.SetImageVerification(true);
                sidebar.ShowPicture(landscape, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "d1", landscape.PixelSize);
                ContextGestures.Settle(window);

                view.Show(trigger);
                ContextGestures.Settle(window);
                ToggleSwitch infoSwitch = Assert.IsType<ToggleSwitch>(view.EditorOf(MediaInfoSections.InfoKey));
                Assert.False(infoSwitch.IsChecked == true);
                Assert.False(sidebar.FactsFlyout.IsOpen);

                infoSwitch.IsChecked = true;
                ContextGestures.Settle(window);
                Assert.True(view.IsOpen);
                Assert.True(sidebar.FactsFlyout.IsOpen);
                Assert.True(sidebar.InfoVisible);
                Assert.True(infoSwitch.IsChecked == true);

                sidebar.FactsFlyout.Hide();
                ContextGestures.Settle(window);
                Assert.True(view.IsOpen);
                Assert.False(sidebar.FactsFlyout.IsOpen);
                Assert.False(sidebar.InfoVisible);
                Assert.False(infoSwitch.IsChecked == true);

                bool inlineColumnVisible = false;
                sidebar.ReadStageInfoColumnVisible = () => inlineColumnVisible;
                sidebar.ToggleStageInfoColumn = () =>
                {
                    inlineColumnVisible = !inlineColumnVisible;
                    return true;
                };
                infoSwitch.IsChecked = true;
                ContextGestures.Settle(window);
                Assert.True(inlineColumnVisible);
                Assert.False(sidebar.FactsFlyout.IsOpen);
                Assert.True(sidebar.InfoVisible);
                Assert.True(infoSwitch.IsChecked == true);

                sidebar.ToggleInfoPanel();
                ContextGestures.Settle(window);
                Assert.False(inlineColumnVisible);
                Assert.False(sidebar.InfoVisible);
                Assert.False(infoSwitch.IsChecked == true);
            }
            finally
            {
                view.Dispose();
                window.Close();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerticalSideDockShiftITogglesFileSectionWithoutOpeningDuplicateFactsFlyout(bool fileOnly) =>
        BooruComponentDispatcher.Run(() =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new(keepInlineEditor: fileOnly)
            {
                DecisionKeyContext = fileOnly ? "tagging" : "reader"
            };
            MediaStagePostSection? postDock = fileOnly ? new(sidebar, new MediaPostRepliesView(includeOpening: true)) : null;
            sidebar.AttachStageBar("VerticalShiftIBar", fileOnly: fileOnly, post: postDock, sections: true);
            sidebar.ConfigureStageSections(new());
            if (postDock?.Section is { } post)
            {
                sidebar.SetSectionExposureCallback(exposed =>
                {
                    if (exposed) post.Present(() => new TextBlock { Text = "Short post commentary" }, "#12");
                    else post.Clear();
                });
            }
            sidebar.Frame.Focusable = true;
            Window window = new() { Content = sidebar, Width = 420, Height = 860, Classes = { MotionPolicy.OffClass } };
            using RenderTargetBitmap portrait = new(new PixelSize(360, 640));
            try
            {
                window.Show();
                sidebar.SetDockPlacement(atBottom: false);
                sidebar.Describe("No. 12", "buffalo.jpg", "360×640", true, mediumKey: "p12");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["portrait", "wildlife"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(portrait, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "p12", portrait.PixelSize);
                ContextGestures.Settle(window);

                MediaStageLayout stage = Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageLayout>());
                MediaInfoSection fileSection = Assert.Single(stage.Sections.Sections, section => section.Kind == MediaInfoSectionKind.File);
                Assert.Equal(fileOnly, fileSection.Expanded);
                Assert.False(sidebar.FactsFlyout.IsOpen);

                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                Assert.True(sidebar.RouteInfoKey(new KeyEventArgs
                {
                    Key = Key.I, KeyModifiers = KeyModifiers.Shift, Source = sidebar.Frame
                }));
                ContextGestures.Settle(window);
                Assert.Equal(!fileOnly, fileSection.Expanded);
                Assert.False(sidebar.FactsFlyout.IsOpen);

                sidebar.ToggleFactsFromShortcut(wasShown: true);
                ContextGestures.Settle(window);
                Assert.Equal(fileOnly, fileSection.Expanded);
                Assert.False(sidebar.FactsFlyout.IsOpen);
            }
            finally { window.Close(); }
        });

    internal static void AssertWideColumns(MediaStageLayout stage, bool withPost)
    {
        MediaInfoSections sections = stage.Sections;
        var columns = sections.Sections.Where(s => s.IsEffectivelyVisible && s.Kind != MediaInfoSectionKind.Facts).ToArray();
        Assert.Equal(withPost ? 3 : 2, columns.Length);
        double expected = (sections.Bounds.Width - (columns.Length - 1) * WorkspaceMetrics.Space16) / columns.Length;
        Assert.True(expected > 440);
        double left = 0;
        foreach (var column in columns)
        {
            Assert.True(column.Expanded);
            Assert.Equal(left, column.Bounds.Left, 1d);
            Assert.Equal(expected, column.Bounds.Width, 1d);
            left += expected + WorkspaceMetrics.Space16;
        }
        Assert.Equal(sections.Bounds.Width, columns[^1].Bounds.Right, 1d);
    }

    private static Rect BoundsIn(Visual visual, Visual root) =>
        visual.TranslatePoint(default, root) is { } origin ? new Rect(origin, visual.Bounds.Size) : default;

    private static Rect[] VisibleColumnBounds(MediaInfoSections sections) =>
        sections.Children.OfType<ScrollViewer>().Where(column => column.IsVisible).Select(column => column.Bounds).ToArray();

    private static byte[] PngBytes(int width, int height, SKColor? color = null)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.SlateGray);
        using SKPaint paint = new() { Color = color ?? SKColors.LightGray };
        surface.Canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 4f, paint);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The horizontal stage stepping test requested network access.");
    }

    private static (MediaStageLayout Stage, Border Picture, MediaStageBar Bar) MakeStage(double aspect)
    {
        Border picture = new();
        MediaStageBar bar = new("Info");
        MediaInfoSections sections = new(new MediaInfoSection(MediaInfoSectionKind.Tags, "media.sections.tags"),
            new MediaInfoSection(MediaInfoSectionKind.Post, "media.sections.post"),
            new MediaInfoSection(MediaInfoSectionKind.File, "media.fact.file"));
        foreach (var section in sections.Sections)
            section.Present(() => new Border { Height = 40 });
        MediaStageLayout stage = new(picture, bar, sections, horizontalInfo: true)
        {
            Horizontal = true, Obscured = false, PictureAspect = () => aspect
        };
        return (stage, picture, bar);
    }
}
