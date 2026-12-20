using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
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
        foreach (string legacyJson in new[]
        {
            """{"MediaSidebarAutoHide":false}""",
            """{"PreferenceDefaultsRevision":2,"MediaSidebarAutoHide":false}""",
            """{"PreferenceDefaultsRevision":10,"MediaSidebarAutoHide":false}"""
        })
        {
            Config old = JsonSerializer.Deserialize<Config>(legacyJson)!;
            Assert.Equal(Config.CurrentPreferenceDefaultsRevision, old.PreferenceDefaultsRevision);
            Assert.Equal("Overlay", old.MediaControls);
            Assert.True(old.MediaSidebarAutoHide);
            Assert.Equal(1500, old.MediaControlsHideMs);
        }

        Config deliberateOff = JsonSerializer.Deserialize<Config>(
            $$"""{"PreferenceDefaultsRevision":{{Config.CurrentPreferenceDefaultsRevision}},"MediaSidebarAutoHide":false}""")!;
        Assert.False(deliberateOff.MediaSidebarAutoHide);
        SettingsImportResult importedOff = SettingsTransfer.TryImport(SettingsTransfer.Export(deliberateOff).ToJsonString());
        Assert.True(importedOff.IsSuccess);
        Assert.False(importedOff.Settings!.MediaSidebarAutoHide);

        foreach (var (stored, expected) in new[] { (-1, 0), (0, 0), (10000, 10000), (10001, 10000) })
        {
            Config config = new() { MediaControls = " fixed ", MediaSidebarAutoHide = false, MediaControlsHideMs = stored };
            Config copy = new();
            copy.CopySettingsFieldsFrom(config);
            foreach (Config result in new[] { config.Clone(), copy, SettingsTransfer.CreatePortableSnapshot(config),
                JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(config))! })
            {
                Assert.Equal("Fixed", result.MediaControls);
                Assert.False(result.MediaSidebarAutoHide);
                Assert.Equal(expected, result.MediaControlsHideMs);
                ReaderMediaPreferences preferences = ReaderMediaPreferences.From(result);
                Assert.False(preferences.UseMediaControlsOverlay);
                Assert.False(preferences.MediaSidebarAutoHide);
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

    [Fact]
    public void AutoHideSwitchControlsCompactOverlayIdleAndLivesInCompactMoreMenu() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using RenderTargetBitmap bitmap = new(new PixelSize(800, 1200));
            Config saved = new() { MediaSidebarAutoHide = false, MediaControls = Config.MediaControlsOverlay, MediaControlsHideMs = 1500 };
            ReaderMediaSidebar sidebar = new()
            {
                Focusable = true,
                SaveSidebarSetting = update => update(saved)
            };
            MediaStageBar bar = sidebar.AttachStageBar("OverlayAutoHideContract", sections: true);
            sidebar.ConfigureMediaDockMenu(
                () => new LayoutMenuModel("Layout", [new LayoutMenuRow(LayoutMenuRowKind.Choice, "dock-right", "Dock right") { Checked = true, Group = "dock" }]),
                _ => { },
                () => false);
            sidebar.ConfigureInfo(ReaderMediaPreferences.From(saved));
            Window window = new() { Content = sidebar, Width = 520, Height = 900, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                sidebar.Describe("#7", "portrait.png", "800 × 1200", true, savedBytes: 240_000, mediumKey: "portrait");
                sidebar.DescribeMediaHeader("#7");
                sidebar.ShowPicture(bitmap, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", bitmap.PixelSize);
                ContextGestures.Settle(window);

                // With Auto-hide disabled, overlay controls stay visible past the idle deadline.
                sidebar.Focus(NavigationMethod.Pointer);
                window.MouseMove(new Point(260, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                long deadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                sidebar.ObserveIdle(deadline);
                sidebar.ObserveIdle(deadline + Stopwatch.Frequency);
                Assert.Equal(1, bar.Opacity);
                Assert.True(bar.IsHitTestVisible);
                Assert.Equal(1, sidebar.PopupHeader.Opacity);

                // Open the compact sidebar ⋯-menu and verify Auto-hide + Overlay entries.
                MenuFlyout menu = Assert.IsType<MenuFlyout>(sidebar.SettingsButton.Flyout);
                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                MenuItem[] items = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
                MenuItem autoHideItem = Assert.Single(items, item => AutomationProperties.GetAutomationId(item) == "ReaderMediaSidebarSettingsAutoHide");
                MenuItem overlayItem = Assert.Single(items, item => AutomationProperties.GetAutomationId(item) == "ReaderMediaSidebarMediaControls");
                Assert.True(autoHideItem.IsEnabled);
                Assert.False(autoHideItem.IsChecked);
                Assert.True(overlayItem.IsChecked);

                // Toggling Auto-hide on persists to Config and resumes idle hiding.
                autoHideItem.Command!.Execute(null);
                ContextGestures.Settle(window);
                Assert.True(saved.MediaSidebarAutoHide);
                Assert.False(menu.IsOpen);

                sidebar.Focus(NavigationMethod.Pointer);
                window.MouseMove(new Point(260, 400), RawInputModifiers.None);
                sidebar.RevealBars();
                long nextDeadline = deadline + 20 * Stopwatch.Frequency;
                sidebar.ObserveIdle(nextDeadline);
                sidebar.ObserveIdle(nextDeadline + Stopwatch.Frequency);
                Assert.Equal(0, bar.Opacity);
                Assert.False(bar.IsHitTestVisible);

                // Switching to Fixed disables Auto-hide in the ⋯-menu.
                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                Assert.True(autoHideItem.IsChecked);
                overlayItem.Command!.Execute(null);
                ContextGestures.Settle(window);
                Assert.Equal(Config.MediaControlsFixed, saved.MediaControls);

                menu.ShowAt(sidebar.SettingsButton);
                ContextGestures.Settle(window);
                Assert.False(overlayItem.IsChecked);
                Assert.False(autoHideItem.IsEnabled);
                menu.Hide();
            }
            finally
            {
                window.Close();
                sidebar.ReleasePicture();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstOpenWithoutResizeHasFullHeightForPost(bool overlay) =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            ResourceId threadId = new("4chan", "an", "5176115");
            string downloads = Path.Combine(profile.Path, "downloads");
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, threadId);
            await ArchiveCleanupFixtures.AssetsAsync(directory,
                new ArchiveCleanupFixtures.Asset("1796943740279614", "original", "Henry.jpg", "1796943740279614.jpg", PngBytes(216, 288)));
            List<CapturedPost> posts =
            [
                new("5180506", 0, PostFieldPresence.All, Html: "Henry turned 13 today!",
                    Attachments: [new(0, "1796943740279614", Url: "https://offline.invalid/Henry.jpg", OriginalFileName: "Henry.jpg") { Width = 2160, Height = 2880 }]),
                new("5180514", 1, PostFieldPresence.All, Html: "&gt;&gt;5180506<br>This is how I look on birthdays too"),
                new("5180631", 2, PostFieldPresence.All, Html: "&gt;&gt;5180506<br>Happy birthday! Hope Henry gets extra treats today.")
            ];
            await using (MeowChan.Archive.ArchiveCatalog archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease))
            {
                await archive.CapturePreservingRevisionsAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, posts));
                await archive.RegisterThreadAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", directory, true, ThreadSourceState.Archived));
            }
            PrivateTagStore store = new(profile.Path, lease);
            MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
            {
                IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(store.ReadSnapshot(), [], []),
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
                Assert.Equal(new Size(1920, 1080), window.Bounds.Size);
                Assert.False(dock.IsExpanded);

                // First open of Post without any window resize.
                ContextGestures.Click(dock.Disclosure);
                ContextGestures.Settle(window);
                await BooruTestSupport.WaitAsync(() => dock.Replies.Opening is not null, "loaded post and replies");
                ContextGestures.Settle(window);
                ContextGestures.Settle(window);

                Assert.Equal(new Size(1920, 1080), window.Bounds.Size);
                Assert.True(dock.IsExpanded);
                Rect tabBefore = Bounds(dock.Disclosure, stage);
                Rect sectionsBefore = Bounds(stage.Sections, stage);
                double heightBefore = tabBefore.Top - sectionsBefore.Top;
                double free = Math.Max(0, stage.Bounds.Height - dock.StageBar.BandHeight - stage.Sections.TabStripHeight);
                double upperLimit = overlay ? Math.Min(free, Math.Floor(stage.Bounds.Height * 0.45)) : Math.Max(0, free - MediaTagDockPreferences.MinimumStageDefault);
                double contentHeight = dock.Section.MeasureBody(stage.Bounds.Width);
                ScrollViewer viewport = Assert.Single(dock.Section.GetVisualDescendants().OfType<ScrollViewer>(),
                    viewer => ReferenceEquals(viewer.GetVisualParent(), dock.Section));
                Rect viewportRect = Bounds(viewport, stage);

                Assert.True(heightBefore > 140, $"First Post open without resize stayed collapsed at {heightBefore} DIP");
                Assert.True(heightBefore >= Math.Min(upperLimit, contentHeight) - 1,
                    $"First Post open height {heightBefore} fell short of content {contentHeight} (cap {upperLimit})");
                Assert.True(viewportRect.Bottom <= tabBefore.Top + 0.5,
                    $"Post drawer viewport {viewportRect} overlapped tab strip {tabBefore}");
                var visibleTexts = dock.Replies.GetVisualDescendants().OfType<ReaderBodyTextBlock>()
                    .Where(block => block.IsEffectivelyVisible).ToArray();
                Assert.NotEmpty(visibleTexts);
                Assert.All(visibleTexts, block =>
                    Assert.True(Bounds(block, stage).Bottom <= tabBefore.Top + 0.5, $"Post text overlapped tab strip {tabBefore}"));

                // A 1-pixel window resize must not suddenly expand the already-open drawer.
                window.PlatformImpl!.Resize(new Size(1921, 1080), WindowResizeReason.User);
                ContextGestures.Settle(window);
                double heightAfter = Bounds(dock.Disclosure, stage).Top - Bounds(stage.Sections, stage).Top;
                Assert.True(heightBefore >= heightAfter - 2,
                    $"First Post open needed a resize to reach full height: before={heightBefore}, after 1px resize={heightAfter}");
            }
            finally
            {
                window.Close();
                page.EndLifetime();
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstOpenWithoutResizeHasFullHeightForTagEditor(bool overlay) =>
        BooruComponentDispatcher.Run(async () =>
        {
            Texts.Initialize();
            Texts.SetLanguage("en");
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            ResourceId threadId = new("4chan", "an", "5176115");
            string downloads = Path.Combine(profile.Path, "downloads");
            string directory = ArchiveCleanupFixtures.DirectoryFor(downloads, threadId);
            byte[] henry = PngBytes(216, 288);
            await ArchiveCleanupFixtures.AssetsAsync(directory,
                new ArchiveCleanupFixtures.Asset("1796943740279614", "original", "Henry.jpg", "1796943740279614.jpg", henry));
            List<CapturedPost> posts =
            [
                new("5180506", 0, PostFieldPresence.All, Html: "Henry turned 13 today!",
                    Attachments: [new(0, "1796943740279614", Url: "https://offline.invalid/Henry.jpg", OriginalFileName: "Henry.jpg",
                        PlannedPath: Path.Combine(directory, "Henry.jpg"), ExpectedSize: henry.Length,
                        ExpectedMd5: Convert.ToBase64String(System.Security.Cryptography.MD5.HashData(henry))) { Width = 2160, Height = 2880 }])
            ];
            await using (MeowChan.Archive.ArchiveCatalog archive = await MeowChan.Archive.ArchiveCatalog.OpenAsync(profile.Path, lease))
            {
                await archive.CapturePreservingRevisionsAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, directory, posts));
                await archive.RegisterThreadAsync(new(threadId, "https://offline.invalid/5176115",
                    "/kot/ - Cat General", directory, true, ThreadSourceState.Archived));
            }
            PrivateTagStore store = new(profile.Path, lease);
            store.Define("cat");
            store.Define("henry");
            store.Define("portrait");
            store.Define("birthday");
            store.Define("indoor");

            MediaPage page = new(token => ArchiveReader.OpenAsync(profile.Path, token))
            {
                IsAvailable = true,
                ReadUserData = () => new MediaLibraryUserData(store.ReadSnapshot(), [], []),
                TagServices = new(() => new(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                    (name, targets, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, targets, revision, token)),
                    (tag, targets, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, targets, assigned, revision, token))),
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
                        && panel.Picture.Source != null && page.PostDock is { StageBar.RateAndTag: { IsEffectivelyVisible: true, IsEnabled: true } };
                }, "Henry picture and stage bar tag action");
                ContextGestures.Settle(window);

                MediaLibraryEntry entry = Assert.IsType<MediaLibraryEntry>(page.PanelRow?.Entry);
                MediaTagSubject subject = Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
                store.DefineAndSetMediaSubjects("cat", [subject], null, CancellationToken.None);
                store.DefineAndSetMediaSubjects("henry", [subject], null, CancellationToken.None);

                MediaStagePostSection dock = Assert.IsType<MediaStagePostSection>(page.PostDock);
                MediaStageLayout stage = Assert.IsType<MediaStageLayout>(dock.Child);
                MediaInfoSection tagsSection = Assert.Single(stage.Sections.Sections, s => s.Kind == MediaInfoSectionKind.Tags);
                Assert.Equal(new Size(1920, 1080), window.Bounds.Size);
                Assert.False(tagsSection.Expanded);

                // First open of the inline Tag-Editor without any window resize.
                ContextGestures.Click(dock.StageBar.RateAndTag!);
                ContextGestures.Settle(window);
                QuickTagSurface? editor = null;
                await BooruTestSupport.WaitAsync(() =>
                {
                    window.UpdateLayout();
                    editor = tagsSection.GetVisualDescendants().OfType<QuickTagSurface>().FirstOrDefault(s => s.IsEffectivelyVisible);
                    return tagsSection.Expanded && editor != null && editor.Bounds.Height > 0;
                }, "inline tag editor mounted in compact Tags drawer");
                ContextGestures.Settle(window);
                ContextGestures.Settle(window);

                Assert.NotNull(editor);
                Assert.Equal(new Size(1920, 1080), window.Bounds.Size);
                Rect tabBefore = Bounds(tagsSection.Header, stage);
                Rect sectionsBefore = Bounds(stage.Sections, stage);
                double heightBefore = tabBefore.Top - sectionsBefore.Top;
                double free = Math.Max(0, stage.Bounds.Height - dock.StageBar.BandHeight - stage.Sections.TabStripHeight);
                double upperLimit = overlay ? Math.Min(free, Math.Floor(stage.Bounds.Height * 0.45)) : Math.Max(0, free - MediaTagDockPreferences.MinimumStageDefault);
                double contentHeight = tagsSection.MeasureBody(stage.Bounds.Width);
                ScrollViewer viewport = Assert.Single(tagsSection.GetVisualDescendants().OfType<ScrollViewer>(),
                    viewer => ReferenceEquals(viewer.GetVisualParent(), tagsSection));
                Rect viewportRect = Bounds(viewport, stage);
                Rect inputRect = Bounds(editor!.Input, stage);

                Assert.True(heightBefore > 100, $"First Tag-Editor open without resize stayed collapsed at {heightBefore} DIP");
                Assert.True(heightBefore >= Math.Min(upperLimit, contentHeight) - 1,
                    $"First Tag-Editor open height {heightBefore} fell short of content {contentHeight} (cap {upperLimit})");
                Assert.True(heightBefore <= upperLimit + 0.5,
                    $"Tag-Editor drawer height {heightBefore} exceeded cap {upperLimit}");
                Assert.True(viewportRect.Bottom <= tabBefore.Top + 0.5,
                    $"Tag-Editor viewport {viewportRect} overlapped tab strip {tabBefore}");
                Assert.True(inputRect.Top >= viewportRect.Top - 0.5 && inputRect.Bottom <= tabBefore.Top + 0.5,
                    $"Tag-Editor input {inputRect} ran behind tab strip {tabBefore}");
                Assert.DoesNotContain(tagsSection.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "MediaSectionTagEdit" && button.IsEffectivelyVisible);

                // A 1-pixel window resize must not suddenly expand the already-open Tag-Editor drawer.
                window.PlatformImpl!.Resize(new Size(1921, 1080), WindowResizeReason.User);
                ContextGestures.Settle(window);
                double heightAfter = Bounds(tagsSection.Header, stage).Top - Bounds(stage.Sections, stage).Top;
                Assert.True(heightBefore >= heightAfter - 2,
                    $"First Tag-Editor open needed a resize to reach full height: before={heightBefore}, after 1px resize={heightAfter}");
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

    [Fact]
    public void SettingsExposesMediaControlsAutoHideAndDelayInUniformRowsWithReset() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            Config config = new();
            using SettingsEditor editor = new(config) { IsAvailable = true };
            Window window = new() { Width = 1100, Height = 900, Content = editor, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                editor.SelectCategory("settings.reading-media");
                editor.FindControl<Expander>("SettingsReadingMediaGroup")!.IsExpanded = true;
                ContextGestures.Settle(window);

                Expander longPosts = editor.FindControl<Expander>("ReaderLongPostsSettings")!;
                Assert.False(longPosts.IsExpanded);

                ComboBox modeInput = editor.FindControl<ComboBox>("MediaControlsInput")!;
                ToggleSwitch autoHideInput = editor.FindControl<ToggleSwitch>("MediaSidebarAutoHideInput")!;
                NumericUpDown delayInput = editor.FindControl<NumericUpDown>("MediaControlsHideMsInput")!;

                // Directly visible under Reading & media, outside the collapsed expander.
                Assert.True(modeInput.IsEffectivelyVisible);
                Assert.True(autoHideInput.IsEffectivelyVisible);
                Assert.True(delayInput.IsEffectivelyVisible);
                Assert.DoesNotContain(longPosts, modeInput.GetLogicalAncestors());
                Assert.DoesNotContain(longPosts, autoHideInput.GetLogicalAncestors());
                Assert.DoesNotContain(longPosts, delayInput.GetLogicalAncestors());

                // 1.1 uniform row contract: label on the left, control on the right.
                foreach (Control input in new Control[] { modeInput, autoHideInput, delayInput })
                {
                    Border row = input.GetLogicalAncestors().OfType<Border>()
                        .First(border => border.Classes.Contains(SettingsRowFactory.DividerClass));
                    Control label = row.GetLogicalDescendants().OfType<StackPanel>()
                        .First(panel => panel.Classes.Contains(SettingsRowFactory.LabelClass));
                    Point labelPos = label.TranslatePoint(default, row)!.Value;
                    Point inputPos = input.TranslatePoint(default, row)!.Value;
                    Assert.True(labelPos.X < inputPos.X, $"{input.Name} at {inputPos} must sit right of label {labelPos} in {row.Bounds}.");
                }

                Assert.Equal(Config.MediaControlsOverlay, editor.SelectedMediaControls?.Value);
                Assert.True(autoHideInput.IsChecked);
                Assert.True(autoHideInput.IsEnabled);
                Assert.True(delayInput.IsEnabled);
                Assert.Equal(0m, delayInput.Minimum);
                Assert.Equal(10000m, delayInput.Maximum);
                Assert.Equal(1500m, delayInput.Value);

                // Turning Auto-hide off marks modified, disables delay, and ↺ resets back to true.
                Button autoHideReset = FindReset(autoHideInput);
                Assert.False(autoHideReset.IsVisible);
                editor.MediaSidebarAutoHide = false;
                ContextGestures.Settle(window);
                Assert.True(autoHideReset.IsVisible);
                Assert.False(delayInput.IsEnabled);
                autoHideReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.True(editor.MediaSidebarAutoHide);
                Assert.False(autoHideReset.IsVisible);
                Assert.True(delayInput.IsEnabled);

                // Changing delay shows ↺ and resets back to 1500 ms.
                Button delayReset = FindReset(delayInput);
                Assert.False(delayReset.IsVisible);
                editor.MediaControlsHideMs = 2500m;
                ContextGestures.Settle(window);
                Assert.True(delayReset.IsVisible);
                delayReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(1500m, editor.MediaControlsHideMs);
                Assert.False(delayReset.IsVisible);

                // Switching to Fixed disables Auto-hide + delay, and ↺ restores Overlay.
                Button modeReset = FindReset(modeInput);
                Assert.False(modeReset.IsVisible);
                editor.SelectedMediaControls = editor.MediaControlsChoices.Single(c => c.Value == Config.MediaControlsFixed);
                ContextGestures.Settle(window);
                Assert.True(modeReset.IsVisible);
                Assert.False(autoHideInput.IsEnabled);
                Assert.False(delayInput.IsEnabled);
                modeReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(Config.MediaControlsOverlay, editor.SelectedMediaControls?.Value);
                Assert.False(modeReset.IsVisible);
                Assert.True(autoHideInput.IsEnabled);
                Assert.True(delayInput.IsEnabled);
            }
            finally { window.Close(); }
        }
        finally { Texts.SetLanguage(previousLanguage); }

        static Button FindReset(Control input) =>
            Assert.Single(Assert.IsType<DockPanel>(input.Parent).Children.OfType<Border>()
                .Select(border => border.Child).OfType<Button>(),
                button => button.Name == "SettingModifiedResetButton");
    });

    [Fact]
    public void MediaControlsAndAutoHideKeysAreTranslatedAcrossAllTwelveLanguages()
    {
        string[] keys =
        [
            "settings.topic.mediaControls",
            "settings.mediaControls",
            "settings.mediaControls.hint",
            "settings.mediaControls.overlay",
            "settings.mediaControls.fixed",
            "command.media.sidebar.autohide",
            "settings.mediaControls.autoHide.hint",
            "settings.mediaControls.delay",
            "settings.mediaControls.delay.hint"
        ];
        string previous = Texts.Language;
        Texts.Initialize();
        try
        {
            List<string> checkedLanguages = ["en", "de"];
            foreach (string key in keys)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english), "Missing EN key: " + key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german), "Missing DE key: " + key);
                Assert.False(string.IsNullOrWhiteSpace(english), key);
                Assert.False(string.IsNullOrWhiteSpace(german), key);
                Assert.NotEqual(english, german);
            }

            foreach (string code in Texts.BundledPackCodes())
            {
                checkedLanguages.Add(code);
                Texts.SetLanguage(code);
                Assert.Empty(Texts.Warnings);
                foreach (string key in keys)
                {
                    string translated = Texts.T(key);
                    Assert.False(string.IsNullOrWhiteSpace(translated), code + "/" + key);
                    Assert.NotEqual(key, translated);
                    Assert.NotEqual(BuiltInCatalog.English[key], translated);
                }
            }

            Assert.Equal(12, checkedLanguages.Count);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private static Rect Bounds(Control child, Control root) => new(child.TranslatePoint(default, root)!.Value, child.Bounds.Size);
}
