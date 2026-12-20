using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaTagDockTests
{
    [Fact]
    public void ReadOnlyTagsCountOnlyHiddenBadgesAcrossWidthsAndOpenTheCompleteDrawer() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new() { ReadTagDockPreferences = () => new() { ReadOnlyTagRows = 5 } };
            sidebar.ConfigureStageSections(new() { InfoVisible = true, AutoExpand = false, OpenSection = MediaInfoSectionKind.Tags });
            sidebar.AttachStageBar("TagPreview", sections: true);
            Window window = new() { Width = 420, Height = 840, Content = sidebar };
            using RenderTargetBitmap picture = new(new PixelSize(640, 480));
            try
            {
                window.Show();
                void Show(int count)
                {
                    string key = $"picture-{count}";
                    sidebar.Describe(key, "image.png", "", true, mediumKey: key);
                    sidebar.SetImageVerification(true);
                    sidebar.SetTags(Enumerable.Range(1, count).Select(i => $"tag-{i:00}").ToArray(), null);
                    sidebar.SetSectionTagTarget(() => true, null);
                    sidebar.ShowPicture(picture, _ => { }, false, 640, 480, key);
                    ContextGestures.Settle(window);
                }

                MediaStageTagPreview Preview() => Assert.Single(sidebar.GetVisualDescendants().OfType<MediaStageTagPreview>());
                static int Visible(MediaStageTagPreview preview) => preview.Children.OfType<Border>().Count(c => c.IsEffectivelyVisible);
                Show(72);
                MediaStageTagPreview preview = Preview();
                Button more = Assert.Single(preview.Children.OfType<Button>());
                // Three 100 DIP tags plus the shorter disclosure fit each final row, four tags do not.
                foreach (Border badge in preview.Children.OfType<Border>()) badge.Width = 100;
                preview.Width = 380;
                ContextGestures.Settle(window);
                Assert.Equal(15, Visible(preview));
                Assert.Equal("+57", more.Content);
                Assert.True(more.Bounds.Width >= 24 && more.Bounds.Height >= 24);
                Assert.True(more.Bounds.Bottom <= preview.Bounds.Height);
                string action = MeowChan.Desktop.Localization.Texts.T("media.sidebar.showAllTags");
                Assert.Equal(action, ToolTip.GetTip(more));
                Assert.Equal("+57 · " + action, Avalonia.Automation.AutomationProperties.GetName(more));
                preview.Width = 280;
                ContextGestures.Settle(window);
                Assert.Equal(10, Visible(preview));
                Assert.Equal("+62", more.Content);
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.Equal(72, Visible(Preview()));
                Assert.False(more.IsVisible);
                Show(15);
                preview = Preview();
                foreach (Border badge in preview.Children.OfType<Border>()) badge.Width = 100;
                preview.Width = 380;
                ContextGestures.Settle(window);
                Assert.Equal(15, Visible(preview));
                Assert.False(Assert.Single(preview.Children.OfType<Button>()).IsVisible);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(279, 89, false)]
    [InlineData(280, 87, false)]
    [InlineData(280, 88, true)]
    [InlineData(281, 89, true)]
    public void AutomaticDockFitsAtTheConfiguredInnerWidthAndFreeHeight(int width, int freeHeight, bool expected) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border picture = new();
            MediaStageBar bar = new("TagDockTest");
            MediaInfoSections sections = new();
            sections.Restore(true, MediaInfoSectionKind.None, automatic: true);
            MediaTagDock dock = new();
            MediaStageLayout stage = new(picture, bar, sections) { PictureAspect = () => 2, Obscured = false };
            bool? choice = null;
            stage.AttachTagDock(dock, () => new() { InlineHeight = 88 }, () => choice, () => true, _ => { });
            double outerWidth = width + 2 * Desktop.WorkspaceMetrics.SectionInset;
            double imageHeight = Math.Max(MediaTagDockPreferences.MinimumStageDefault, Math.Ceiling(outerWidth / 2));
            double header = dock.MeasureHeader(outerWidth);
            Size bounds = new(outerWidth, imageHeight + DockStageMetrics.BandHeight + header + freeHeight);
            stage.Measure(bounds);
            stage.Arrange(new Rect(bounds));
            Assert.Equal(expected, dock.Expanded);
            Assert.True(picture.Bounds.Height >= MediaTagDockPreferences.MinimumStageDefault);
            Assert.Equal(bounds.Height, dock.Bounds.Bottom);
            Assert.True(bar.Bounds.Bottom <= dock.Bounds.Top);
            choice = false;
            stage.InvalidateMeasure();
            stage.Measure(bounds);
            Assert.False(dock.Expanded);
            stage.Protected = true;
            stage.Measure(bounds);
            Assert.False(dock.IsVisible);
            Assert.False(stage.CanOpenTagDock);
        });

    [Theory]
    [InlineData(1.5, null)]
    [InlineData(0.7, true)]
    public void TaggingKeepsItsCaptionAndStageAcrossCollapseAndSuggestionChanges(double aspect, bool? initialChoice) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Border picture = new();
            MediaStageBar bar = new("Tagging");
            MediaInfoSections sections = new();
            sections.Restore(true, MediaInfoSectionKind.None, automatic: true);
            MediaTagDock dock = new(headerAboveEditor: true) { SeparateAssignments = true };
            Border content = new() { Height = 48 };
            dock.EditorHost.Children.Add(content);
            bool? choice = initialChoice;
            MediaStageLayout stage = new(picture, bar, sections)
            {
                TagDockPriority = true, PictureAspect = () => aspect, Obscured = false
            };
            stage.AttachTagDock(dock, () => new(), () => choice, () => true, _ => { });
            Size size = new(360, 760);
            dock.Present([], null, true);
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.True(dock.Expanded);
            Rect initial = picture.Bounds;
            content.Height = 326;
            dock.Present(["first", "second"], null, true);
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.Equal(initial, picture.Bounds);
            choice = false;
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.False(dock.Expanded);
            Assert.Equal(initial, picture.Bounds);
            Assert.Equal(MeowChan.Desktop.Localization.Texts.T("media.tags.edit"),
                Assert.IsType<TextBlock>(dock.Header.Content).Text);
            choice = true;
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.True(dock.Expanded);
            Assert.Equal(initial, picture.Bounds);
        });

    [Fact]
    public void DisclosureTogglesTwiceAndTheHeaderStaysBelowTheEditor() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaTagDock dock = new() { IsVisible = true };
            dock.EditorHost.Children.Add(new Border { Height = 90 });
            dock.Requested = dock.SetExpanded;
            dock.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dock.Expanded);
            dock.Measure(new Size(330, 200));
            dock.Arrange(new Rect(dock.DesiredSize));
            Control head = (Control)dock.Header.Parent!.Parent!;
            Assert.Equal(dock.Bounds.Height, head.Bounds.Bottom + head.Margin.Bottom);
            Assert.True(dock.Children[0].Bounds.Bottom <= head.Bounds.Top);
            dock.Header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(dock.Expanded);

            IExpandCollapseProvider peer = Assert.IsAssignableFrom<IExpandCollapseProvider>(
                ControlAutomationPeer.CreatePeerForElement(dock.Header));
            peer.Expand();
            Assert.True(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Assert.False(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            Assert.True(dock.Expanded);
            dock.Header.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(dock.Expanded);
        });

    [Fact]
    public void ManualTagDockChoiceRoundTripsPerSurfaceAndResetsToAutomatic()
    {
        Config original = new()
        {
            MediaSections = new() { TagDockExpanded = false },
            TaggingSections = new() { TagDockExpanded = true }
        };
        Config read = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(original))!;
        Assert.False(read.MediaSections.TagDockExpanded);
        Assert.True(read.TaggingSections.TagDockExpanded);
        Assert.Null(read.MediaSections.RestoreAutomatic().TagDockExpanded);
    }

    [Fact]
    public void ProfileAppliesDefaultsAndClampsTagDockLimits()
    {
        Config defaults = new();
        Assert.True(defaults.TagDock.FillFreeSpace);
        Assert.Equal(MediaTagDockPreferences.MaximumStageDefault, defaults.TagDock.MaximumStage);
        Config config = JsonSerializer.Deserialize<Config>("""{"TagDock":{"FillFreeSpace":false,"InlineWidth":180,"InlineHeight":999,"MaximumStage":9999,"SuggestionRows":0,"ReplyLimit":80}}""")!;
        Assert.False(config.TagDock.FillFreeSpace);
        Assert.Equal(200, config.TagDock.InlineWidth);
        Assert.Equal(240, config.TagDock.InlineHeight);
        Assert.Equal(MediaTagDockPreferences.MaximumStageMaximum, config.TagDock.MaximumStage);
        Assert.Equal(MediaTagDockPreferences.MaximumStageMinimum, (config.TagDock with { MaximumStage = 10 }).MaximumStage);
        Assert.Equal(1, config.TagDock.SuggestionRows);
        Assert.Equal(40, config.TagDock.ReplyLimit);
    }

    [Theory]
    [InlineData(320)]
    [InlineData(500)]
    public void SteppingFromLandscapeToPortraitKeepsTheTagEditorInTheDrawer(int width) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ReaderMediaSidebar sidebar = new(colorLabelActions: true);
            int fallbackPopups = 0;
            sidebar.OpenTagsAsync = (_, _) =>
            {
                fallbackPopups++;
                return Task.CompletedTask;
            };
            sidebar.EnableSideTagDock();
            MediaInfoSection postSection = sidebar.CreatePostSection();
            MediaStageBar bar = new("PortraitTransitionBar");
            MediaStageLayout stage = sidebar.PlaceStageSections(sidebar, bar, postSection, compactTabs: true);
            Window window = new() { Width = width, Height = 952, Content = stage };
            using RenderTargetBitmap landscape = new(new PixelSize(1134, 776));
            using RenderTargetBitmap portrait = new(new PixelSize(776, 1134));
            string currentKey = "landscape";
            sidebar.SetSectionExposureCallback(exposed =>
            {
                if (exposed) postSection.Present(() => new Border { Height = 68 }, "#12");
                else postSection.Clear();
            });
            PrivateTagStoreSnapshot snapshot = new(1, string.Empty, [], [], [], LocalMediaRegistry.Empty, []);
            PrivateTagLoadSnapshot loaded = new(PrivateTagLoadState.Ready, snapshot, null);
            MediaSelectionTagServices services = new(
                () => loaded,
                (_, _, _, _) => throw new InvalidOperationException(),
                (_, _, _, _, _) => throw new InvalidOperationException(),
                AllowsWrite: _ => true);
            static MediaTagSubject SubjectFor(string postId, string name, char hashChar)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                MediaLibraryEntry entry = new(
                    new ResourceId("4chan", "out", "1"), "Outings", 1, now, now,
                    postId, 0, now, 0, null, "/media", new string(hashChar, 64), new string(hashChar, 64), 512_000,
                    "media-" + postId, "original", name, SavedMediaKind.Image, MediaLibraryPresence.Present,
                    false, false, LocalSlot: name);
                return Assert.IsAssignableFrom<MediaTagSubject>(MediaTagSubjects.Of(entry));
            }
            MediaTagSubject subjectA = SubjectFor("10", "IMG_8232.jpg", 'a');
            MediaTagSubject subjectB = SubjectFor("11", "Buffalo.jpg", 'b');

            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            try
            {
                // 1. Show landscape IMG_8232 first.
                sidebar.Describe("No. 10", "IMG_8232.jpg", "1134×776", true, savedBytes: 512_000, mediumKey: "landscape");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["nature"], null);
                Func<bool> landscapeCurrent = () => currentKey == "landscape" && !sidebar.IsShowingStalePicture;
                sidebar.SetSectionTagTarget(landscapeCurrent, null);
                sidebar.SetBottomTagTarget(subjectA, services, current: landscapeCurrent);
                sidebar.ShowPicture(landscape, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "landscape", landscape.PixelSize);
                ContextGestures.Settle(window);

                MediaInfoSection tags = Assert.Single(stage.Sections.Sections, section => section.Kind == MediaInfoSectionKind.Tags);
                Assert.True(tags.Header.IsEffectivelyVisible);

                // 2. Step to portrait Buffalo (776×1134): metadata/SetBottomTagTarget arrives BEFORE portrait bitmap replaces stale landscape!
                currentKey = "portrait";
                sidebar.Describe("No. 11", "Buffalo.jpg", "776×1134", true, savedBytes: 640_000, mediumKey: "portrait");
                sidebar.SetImageVerification(true);
                sidebar.SetTags(["wildlife"], null);
                Func<bool> portraitCurrent = () => currentKey == "portrait" && !sidebar.IsShowingStalePicture;
                Assert.True(sidebar.IsShowingStalePicture);
                sidebar.SetSectionTagTarget(portraitCurrent, null);
                sidebar.SetBottomTagTarget(subjectB, services, current: portraitCurrent);
                sidebar.ShowPicture(portrait, _ => { }, false, double.PositiveInfinity, double.PositiveInfinity, "portrait", portrait.PixelSize);
                ContextGestures.Settle(window);

                stage.Sections.Select(postSection, true);
                Assert.Same(postSection, Assert.Single(stage.Sections.Sections, section => section.Expanded));
                Rect portraitBounds = sidebar.Bounds;
                Rect tabBounds = tags.Header.Bounds;

                for (int cycle = 0; cycle < 2; cycle++)
                {
                    Assert.True(sidebar.CanExposeStageSections);
                    _ = sidebar.EditTagsFromShortcutAsync();
                    ContextGestures.Settle(window);
                    Assert.Equal(0, fallbackPopups);
                    Assert.True(tags.Expanded, $"cycle {cycle}: {tags.Bounds}, {stage.Bounds}");
                    BooruComponentDispatcher.WaitUntil(() =>
                        tags.GetVisualDescendants().OfType<QuickTagSurface>().Any(editor => editor.IsEffectivelyVisible),
                        "the inline tag editor in the Tags drawer");
                    ContextGestures.Settle(window);
                    Assert.Equal(0, fallbackPopups);
                    Assert.Same(tags, Assert.Single(stage.Sections.Sections, section => section.Expanded));
                    Assert.Equal(portraitBounds, sidebar.Bounds);
                    Assert.Equal(tabBounds.X, tags.Header.Bounds.X);

                    Assert.True(stage.Sections.CloseDrawer());
                    ContextGestures.Settle(window);
                    Assert.False(tags.Expanded);
                    Assert.Equal(portraitBounds, sidebar.Bounds);
                }
            }
            finally { window.Close(); }
        });
}
