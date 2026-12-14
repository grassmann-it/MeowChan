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

    [Fact]
    public void SteppingFromLandscapeToPortraitWhilePreviousPictureIsStaleKeepsSideTagDockInlineAcrossTwoCycles() =>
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
            Border picture = new();
            MediaStageLayout stage = sidebar.PlaceStageSections(picture, bar, postSection, horizontalInfo: true);
            Grid root = new() { Children = { sidebar, stage } };
            sidebar.Width = 1;
            sidebar.Height = 1;
            Window window = new() { Width = 445, Height = 952, Content = root };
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

                MediaTagDock dock = Assert.Single(stage.GetVisualDescendants().OfType<MediaTagDock>());
                Assert.True(dock.IsVisible);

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

                // Keep Post and Facts open while toggling the bottom Tag-Dock button twice.
                postSection.Header.IsChecked = true;
                stage.Sections.Sections[^1].Header.IsChecked = true;
                if (dock.Expanded)
                {
                    ContextGestures.Click(dock.Header);
                    ContextGestures.Settle(window);
                }
                Assert.False(dock.Expanded);
                Assert.False(dock.Header.IsChecked == true);
                double closedPictureHeight = picture.Bounds.Height;

                for (int cycle = 0; cycle < 2; cycle++)
                {
                    ContextGestures.Click(dock.Header);
                    ContextGestures.Settle(window);
                    Assert.Equal(0, fallbackPopups);
                    Assert.True(dock.Expanded);
                    Assert.True(dock.Header.IsChecked == true);
                    Assert.True(picture.Bounds.Height < closedPictureHeight);
                    Assert.True(picture.Bounds.Height >= MediaTagDockPreferences.MinimumStageDefault);

                    ContextGestures.Click(dock.Header);
                    ContextGestures.Settle(window);
                    Assert.Equal(0, fallbackPopups);
                    Assert.False(dock.Expanded);
                    Assert.False(dock.Header.IsChecked == true);
                    Assert.Equal(closedPictureHeight, picture.Bounds.Height, 1);
                }
            }
            finally { window.Close(); }
        });
}
