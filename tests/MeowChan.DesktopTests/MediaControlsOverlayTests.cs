using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
using SkiaSharp;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaControlsOverlayTests
{
    [Theory]
    [InlineData(450)]
    [InlineData(690)]
    public void OverlayLeavesTheWholePictureSlotAndFixedBarsTakeSixtyFourDip(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap bitmap = new(new PixelSize(800, 1200));
            ReaderMediaSidebar sidebar = new() { Focusable = true };
            MediaStageBar bar = sidebar.AttachStageBar("OverlayContract", sections: true);
            Window window = new() { Content = sidebar, Width = width, Height = 950, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                sidebar.Describe("#7", "portrait.png", "800 × 1200", true, savedBytes: 240_000, mediumKey: "portrait");
                sidebar.DescribeMediaHeader("#7");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["portrait", "test"], null);
                sidebar.SetSectionTagTarget(() => true, null);
                sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
                ContextGestures.Settle(window);

                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(bar.Parent);
                MediaInfoSection tags = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.Tags);
                MediaInfoSection file = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.File);
                Assert.True(tags.Header.IsEffectivelyVisible && file.Header.IsEffectivelyVisible);
                Assert.True(sidebar.HeaderRow.IsVisualAncestorOf(sidebar.InfoToggle));
                Rect frame = Bounds(sidebar.Frame, sidebar);
                Rect barBounds = Bounds(bar, sidebar);
                Rect tagsBounds = Bounds(tags.Header, sidebar);
                Assert.True(stage.IsOverlay);
                Border footer = Assert.Single(stage.Children.OfType<Border>(), b => b.Classes.Contains("dock-controls-scrim"));
                Assert.True(footer.IsEffectivelyVisible && footer.Bounds.Contains(Bounds(bar, stage)));
                Color scrim = Assert.IsAssignableFrom<ISolidColorBrush>(footer.Background).Color;
                Assert.InRange(scrim.A, (byte)1, (byte)254);
                Assert.Equal(new Rect(sidebar.Bounds.Size), frame);
                Assert.Equal(36, barBounds.Height);
                Assert.Equal(28, tagsBounds.Height);
                Assert.Equal(tagsBounds.Bottom, barBounds.Top);
                Assert.Equal(tagsBounds.Top, Bounds(file.Header, sidebar).Top);
                Assert.True(tagsBounds.Right <= Bounds(file.Header, sidebar).Left);

                ContextGestures.Click(tags.Header);
                ContextGestures.Settle(window);
                Assert.True(tags.Expanded);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));
                Assert.Equal(barBounds, Bounds(bar, sidebar));
                Assert.Equal(tagsBounds, Bounds(tags.Header, sidebar));
                sidebar.Focus(NavigationMethod.Pointer);
                Assert.True(sidebar.IsFocused);
                window.MouseMove(new Point(width / 2, 400), RawInputModifiers.None);
                long deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(1, bar.Opacity);

                ContextGestures.Click(file.Header);
                ContextGestures.Settle(window);
                Assert.Same(file, Assert.Single(stage.Sections.Sections, section => section.Expanded));
                sidebar.Focus(NavigationMethod.Pointer);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.False(stage.Sections.HasOpenDrawer);
                Assert.True(sidebar.IsKeyboardFocusWithin);

                sidebar.ToggleDetails();
                ContextGestures.Settle(window);
                Assert.True(sidebar.FactsFlyout.IsOpen);
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.True(bar.IsHitTestVisible);
                sidebar.FactsFlyout.Hide();
                sidebar.Focus(NavigationMethod.Pointer);

                window.MouseMove(new Point(width / 2, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);
                Assert.False(stage.Sections.IsHitTestVisible);
                Assert.True(sidebar.HeaderRow.IsEffectivelyVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));
                Assert.Equal(barBounds, Bounds(bar, sidebar));
                window.MouseMove(new Point(width / 2, 399), RawInputModifiers.None);
                ContextGestures.Settle(window);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));

                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { MediaControlsHideMs = 0 });
                sidebar.ObserveIdle(deadline + 20 * Stopwatch.Frequency);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(frame, Bounds(sidebar.Frame, sidebar));

                sidebar.ConfigureInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = false });
                ContextGestures.Settle(window);
                Assert.False(stage.IsOverlay);
                double header = Bounds(sidebar.HeaderRow, sidebar).Bottom;
                Assert.Equal(header, Bounds(sidebar.Frame, sidebar).Top, 0);
                Assert.Equal(64, sidebar.Bounds.Height - Bounds(sidebar.Frame, sidebar).Bottom, 0);
                Assert.Equal(36, bar.Bounds.Height);
                Assert.Equal(28, tags.Header.Bounds.Height);
            }
            finally
            {
                window.Close();
                sidebar.ReleasePicture();
            }
        });

    [Theory]
    [InlineData(1)]
    [InlineData(1500)]
    [InlineData(10000)]
    public void IdleRespectsTheExactDelayAndRestartsAfterAnInteraction(int delay)
    {
        static long At(int milliseconds) => Stopwatch.Frequency * milliseconds / 1000;
        var idle = new SidebarOverlayIdle(0);
        idle.Observe(At(delay - 1), delay, false, false, false, out bool hide, compact: true);
        Assert.False(hide);
        idle.Observe(At(delay), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);

        var held = idle.Observe(At(delay + 100), delay, false, false, true, out hide, compact: true);
        Assert.False(hide);
        var released = held.Observe(At(delay + 200), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        released.Observe(At(2 * delay + 199), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        released.Observe(At(2 * delay + 200), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);

        int exitDelay = Math.Min(400, delay);
        var leaving = new SidebarOverlayIdle(0, Leaving: true);
        leaving.Observe(At(exitDelay - 1), delay, false, false, false, out hide, compact: true);
        Assert.False(hide);
        leaving.Observe(At(exitDelay), delay, false, false, false, out hide, compact: true);
        Assert.True(hide);
    }

    [Fact]
    public void AZeroDelayKeepsTheControlsVisibleEvenAfterThePointerLeaves()
    {
        new SidebarOverlayIdle(0, Leaving: true).Observe(60 * Stopwatch.Frequency,
            Config.MediaControlsHideMsMinimum, false, false, false, out bool hide, compact: true);
        Assert.False(hide);
    }

    [Fact]
    public void SettingsDefaultForOldProfilesAndRoundTripAtBothLimits()
    {
        Config old = JsonSerializer.Deserialize<Config>("""{"MediaSidebarAutoHide":false}""")!;
        Assert.Equal("Overlay", old.MediaControls);
        Assert.Equal(1500, old.MediaControlsHideMs);
        foreach (var (stored, expected) in new[] { (-1, 0), (0, 0), (10000, 10000), (10001, 10000) })
        {
            Config config = new() { MediaControls = " fixed ", MediaControlsHideMs = stored };
            Config copy = new();
            copy.CopySettingsFieldsFrom(config);
            foreach (Config result in new[] { config.Clone(), copy, SettingsTransfer.CreatePortableSnapshot(config),
                JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))! })
            {
                Assert.Equal("Fixed", result.MediaControls);
                Assert.Equal(expected, result.MediaControlsHideMs);
                ReaderMediaPreferences preferences = ReaderMediaPreferences.From(result);
                Assert.False(preferences.UseMediaControlsOverlay);
                Assert.Equal(expected, preferences.MediaControlsHideMs);
            }
        }
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(true, 14)]
    [InlineData(false, 2)]
    public void PostDrawerFitsLoadedTextAndRepliesAboveTheTabStripUpToItsLimit(bool overlay, int replyCount) =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            ResourceId threadId = new("4chan", "an", "5176115");
            string downloads = Path.Combine(profile.Path, "downloads");
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, threadId);
            await ArchiveCleanupFixtures.AssetsAsync(directory,
                new ArchiveCleanupFixtures.Asset("1796943740279614", "original", "Henry.jpg", "1796943740279614.jpg", PngBytes(216, 288)));
            List<CapturedPost> posts =
            [
                new("5180506", 0, PostFieldPresence.All, Html: "Henry turned 13 today!",
                    Attachments: [new(0, "1796943740279614", Url: "https://offline.invalid/Henry.jpg", OriginalFileName: "Henry.jpg") { Width = 2160, Height = 2880 }])
            ];
            for (int i = 0; i < replyCount; i++)
            {
                string id = (5180514 + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
                string text = i switch
                {
                    0 => "&gt;&gt;5180506<br>This is how I look on birthdays too",
                    1 => "&gt;&gt;5180506<br>Happy birthday! Hope Henry gets extra treats today.",
                    _ => $"&gt;&gt;5180506<br>Reply number {i + 1} with enough detail to fill the post drawer viewport."
                };
                posts.Add(new(id, i + 1, PostFieldPresence.All, Html: text));
            }
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                await using var archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease);
                await archive.CapturePreservingRevisionsAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, posts));
                await archive.RegisterThreadAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", directory, true, ThreadSourceState.Archived));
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
            page.ConfigurePanel(ReaderInlineVideoOptions.Default with { SidebarAutoplay = false }, new());
            page.ConfigurePanelInfo(ReaderMediaPreferences.Default with { UseMediaControlsOverlay = overlay, MediaControlsHideMs = 0 });
            page.RestorePanelSections(new() { InfoVisible = true, AutoExpand = false, OpenSection = MediaInfoSectionKind.None });
            page.ApplyLayout(page.PageLayout with { Panel = true, PanelSide = MediaPanelSide.Right, PanelWidth = 900, TagList = false }, save: false);
            Window window = new() { Content = page, Width = 1920, Height = 1080, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                await page.ActivateAsync();
                ContextGestures.Settle(window);
                ReaderMediaSidebar panel = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                page.Grid.SelectedIndex = 0;
                ContextGestures.Settle(window);
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    return page.PanelTask.IsCompleted && panel is { CanExposeStageSections: true, IsShowingStalePicture: false }
                        && panel.Picture.Source != null && page.PostDock is { HasPost: true, AutomaticCapture: not null };
                }, "Henry picture and preloaded post summary");
                ContextGestures.Settle(window);

                MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(dock.Child);
                Assert.Equal(overlay, stage.IsOverlay);
                Assert.False(dock.IsExpanded);

                // Click the Post tab while the preloaded summary is present, then let the async reply view finish.
                ContextGestures.Click(dock.Disclosure);
                ContextGestures.Settle(window);
                await BooruTestSupport.WaitAsync(() => dock.Replies.Opening is not null, "loaded post and replies");
                ContextGestures.Settle(window);
                ContextGestures.Settle(window);

                Assert.True(dock.IsExpanded);
                Assert.True(dock.Replies.IsEffectivelyVisible);
                Rect tab = Bounds(dock.Disclosure, stage);
                Rect sectionsRect = Bounds(stage.Sections, stage);
                double drawerHeight = tab.Top - sectionsRect.Top;
                double free = Math.Max(0, stage.Bounds.Height - dock.StageBar.BandHeight - stage.Sections.TabStripHeight);
                double minimumStage = MediaTagDockPreferences.MinimumStageDefault;
                double upperLimit = overlay ? Math.Min(free, Math.Floor(stage.Bounds.Height * 0.45)) : Math.Max(0, free - minimumStage);
                ScrollViewer viewport = Assert.Single(dock.Section.GetVisualDescendants().OfType<ScrollViewer>(),
                    viewer => ReferenceEquals(viewer.GetVisualParent(), dock.Section));
                Rect viewportRect = Bounds(viewport, stage);
                double contentHeight = dock.Section.MeasureBody(stage.Bounds.Width);

                Assert.True(drawerHeight >= Math.Min(upperLimit, contentHeight) - 1,
                    $"Post drawer height {drawerHeight} was smaller than expected content {contentHeight} (cap {upperLimit})");
                Assert.True(drawerHeight <= upperLimit + 0.5,
                    $"Post drawer height {drawerHeight} exceeded cap {upperLimit}");
                Assert.True(viewportRect.Bottom <= tab.Top + 0.5,
                    $"Post drawer viewport {viewportRect} ran behind tab strip {tab}");

                var visibleTexts = dock.Replies.GetVisualDescendants().OfType<ReaderBodyTextBlock>()
                    .Where(block => block.IsEffectivelyVisible).ToArray();
                Assert.Contains(visibleTexts, block => Bounds(block, stage).Top >= viewportRect.Top - 0.5
                    && Bounds(block, stage).Bottom <= tab.Top + 0.5);

                if (replyCount <= 2)
                {
                    Assert.True(drawerHeight >= contentHeight - 1,
                        $"Short post with 2 replies should fit without clipping: drawer={drawerHeight}, content={contentHeight}");
                    Assert.True(drawerHeight > 140, $"Post drawer stayed collapsed at {drawerHeight} DIP");
                    Assert.All(visibleTexts, block =>
                    {
                        Rect rect = Bounds(block, stage);
                        Assert.True(rect.Bottom <= tab.Top + 0.5, $"Post text {rect} overlapped tab strip {tab}");
                    });
                    var visibleRows = dock.Replies.GetVisualDescendants().OfType<ListBoxItem>()
                        .Where(item => item.IsEffectivelyVisible).ToArray();
                    Assert.Equal(1 + replyCount, visibleRows.Length);
                    Assert.All(visibleRows, item =>
                    {
                        Rect rect = Bounds(item, stage);
                        Assert.True(rect.Bottom <= tab.Top + 0.5, $"Reply row {rect} overlapped tab strip {tab}");
                    });
                }
                else
                {
                    double expectedCap = Math.Min(upperLimit, contentHeight);
                    Assert.InRange(drawerHeight, expectedCap - 1, expectedCap + 0.5);
                    Assert.True(drawerHeight >= Math.Min(upperLimit, 360),
                        $"Long post drawer should expand to its limit, got {drawerHeight} DIP (cap {upperLimit})");
                    ScrollViewer repliesScroll = Assert.Single(dock.Replies.GetVisualDescendants().OfType<ScrollViewer>(),
                        viewer => viewer.Name == "PART_ScrollViewer");
                    Assert.True(viewport.Extent.Height > viewport.Viewport.Height + 0.5
                        || repliesScroll.Extent.Height > repliesScroll.Viewport.Height + 0.5,
                        "Overflowing replies must remain scrollable inside the bounded drawer");
                }

                if (!overlay)
                {
                    Rect pictureSlot = Bounds(stage.Children[0], stage);
                    Assert.True(pictureSlot.Bottom <= sectionsRect.Top + 0.5,
                        $"Fixed mode drawer {sectionsRect} must displace the stage {pictureSlot}");
                    Assert.True(pictureSlot.Height >= minimumStage - 0.5,
                        $"Stage height {pictureSlot.Height} fell below minimum {minimumStage}");
                }
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    private static byte[] PngBytes(int width, int height)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.SlateGray);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static Rect Bounds(Control child, Control root) => new(child.TranslatePoint(default, root)!.Value, child.Bounds.Size);
}
