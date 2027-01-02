using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPostDockTests
{
    [Theory]
    [InlineData(600, 512)]
    [InlineData(800, 712)]
    [InlineData(990, 902)]
    [InlineData(430, 342)]
    [InlineData(70, 22)]
    [InlineData(228, 180)]
    [InlineData(248, 160)]
    public void FixedStageSlotUsesAllHeightBelowTheHeaderExceptTheActionBand(double dockHeight, double expected) =>
        Assert.Equal(expected, DockStageMetrics.StageSlotHeight(dockHeight - DockStageMetrics.HeaderHeight));

    [Fact]
    public void R55OpenSectionsRemainReadableAndDockDisclosuresStartAutomatically()
    {
        var old = new MediaSectionPreferences { TagsExpanded = true, FileExpanded = true, PostExpanded = true, PictureWidth = 530 };
        Config config = new()
        {
            PreferenceDefaultsRevision = 8, MediaSidebarPostExpanded = true,
            MediaSections = old, DownloadPostSections = old, DownloadMediaSections = old,
            ArchiveSections = old, ReaderSections = old, GallerySections = old
        };
        static Config Reload(Config value) => JsonSerializer.Deserialize(
            JsonSerializer.Serialize(value, ConfigJsonContext.Default.Config), ConfigJsonContext.Default.Config)!;
        Config upgraded = Reload(config);
        Assert.True(upgraded.MediaSidebarPostExpanded);
        Assert.Equal(old, upgraded.GallerySections);
        foreach (var section in new[] { upgraded.MediaSections, upgraded.DownloadPostSections, upgraded.DownloadMediaSections,
            upgraded.ArchiveSections, upgraded.ReaderSections })
        {
            Assert.Equal(old, section);
            Assert.False(section.InfoVisible);
            Assert.True(section.UsesAutomaticSections);
            Assert.True(section.ShowsInfo(false));
            Assert.Equal(MediaInfoSectionKind.None, section.OpenSection);
        }
        upgraded.MediaSections = old with { InfoVisible = true, OpenSection = MediaInfoSectionKind.Post };
        upgraded.MediaSidebarPostExpanded = true;
        upgraded.ReaderSections = old with { FileExpanded = false };
        Config reopened = Reload(upgraded);
        Assert.True(reopened.MediaSidebarPostExpanded);
        Assert.Equal(upgraded.MediaSections, reopened.MediaSections);
        Assert.False(reopened.MediaSections.UsesAutomaticSections);
        Assert.Equal(upgraded.ReaderSections, reopened.ReaderSections);
    }

    [Theory]
    [InlineData(280, 1)]
    [InlineData(575, 1)]
    [InlineData(576, 2)]
    [InlineData(871, 2)]
    [InlineData(872, 3)]
    public void SharedSectionsKeepLaterGroupsInTheLastColumn(double width, int expected) =>
        Assert.Equal(expected, DockStageMetrics.InfoColumnCount(width, 3));

    [Fact]
    public void HorizontalBodyUsesTheFullPictureHeightAndPersistsTheInnerDivider()
    {
        Assert.Equal(382 * 4.0 / 3, DockStageMetrics.StagePictureWidth(1900, 382), 8);
        Assert.Equal(240, DockStageMetrics.StagePictureWidth(1900, 180));
        Config config = new() { ReaderSections = new() { PictureWidth = 640, TagsExpanded = false } };
        Config restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Config copied = new();
        copied.CopyFrom(restored.Clone());
        copied.CopySettingsFieldsFrom(new Config());
        Assert.False(copied.ReaderSections.TagsExpanded);
        Assert.Equal(640, copied.ReaderSections.PictureWidth);
        Assert.Equal(640, DockStageMetrics.StagePictureWidth(1900, 382, copied.ReaderSections.PictureWidth));
        Assert.Equal(MediaSectionPreferences.PictureWidthMinimum, new MediaSectionPreferences { PictureWidth = 1 }.PictureWidth);
        Assert.Equal(MediaSectionPreferences.PictureWidthMaximum, new MediaSectionPreferences { PictureWidth = 9000 }.PictureWidth);
        Assert.Equal(MediaSectionPreferences.PictureWidthDefault, new Config().ReaderSections.PictureWidth);
    }

    [Theory]
    [InlineData(320)]
    [InlineData(360)]
    [InlineData(420)]
    public void TheSideDockAllocatesOneClosedRowAndKeepsAtLeastFortyFourPercentForTheStage(int width)
    {
        Size size = new(width, 420);
        Assert.Equal(new Rect(0, 380, width, 40), MediaPostDock.PostBounds(size, bottom: false, expanded: false));
        Rect expanded = MediaPostDock.PostBounds(size, bottom: false, expanded: true);
        Assert.Equal(width, expanded.Width);
        Assert.Equal(size.Height, expanded.Bottom);
        Assert.InRange(expanded.Height, 180, size.Height * 0.56);
        Assert.True(expanded.Top >= size.Height * 0.44);
    }

    [Theory]
    [InlineData(1920, 691.2)]
    [InlineData(1380, 496.8)]
    [InlineData(900, 340)]
    public void TheBottomDockKeepsThePostBesideTheStage(double width, double expectedPostWidth)
    {
        Size size = new(width, 280);
        Rect post = MediaPostDock.PostBounds(size, bottom: true, expanded: true);
        Assert.Equal(expectedPostWidth, post.Width, 2);
        Assert.Equal(0, post.Top);
        Assert.Equal(size.Height, post.Height);
        Assert.Equal(size.Width, post.Right);
        Assert.True(post.Left > 300);
        Assert.Equal(new Rect(0, 240, width, 40), MediaPostDock.PostBounds(size, bottom: true, expanded: false));
    }

    [Fact]
    public void VeryNarrowBottomDockStillLeavesRoomForTheStage()
    {
        Rect post = MediaPostDock.PostBounds(new Size(420, 270), bottom: true, expanded: true);
        Assert.Equal(420, post.Width);
        Assert.True(post.Top > 110);
    }

    [Fact]
    public void MaskingClearsPostLinksAndKeepsTheStageMounted() => ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
    {
        Grid picture = new();
        var dock = new MediaPostDock(picture, new MediaPostRepliesView(includeOpening: true));
        dock.Describe("700102", "/wg/", "Thread title", "30m", 2);
        dock.SetExpanded(true);
        const string hint = "Open";
        dock.PresentLinks(new("#700102", hint, 1, (_, _) => { }),
            new("/wg/", hint, 2, (_, _) => { }), new("Thread title", hint, 3, (_, _) => { }));
        Grid header = Assert.IsType<Grid>(dock.Disclosure.Content);
        InlineLinkText[] links = header.Children.OfType<InlineLinkText>().ToArray();
        ReaderMediaSidebarLayoutTests.Layout(dock, new Size(420, 480));
        var stage = picture.Parent;
        Assert.All(links, link => Assert.True(link.IsTabStop));
        dock.SetContentExposed(false);
        Assert.All(links, link =>
        {
            Assert.False(link.IsTabStop);
            Assert.Null(link.Text);
            Assert.Null(ToolTip.GetTip(link));
            Assert.Null(AutomationProperties.GetName(link));
            Assert.Null(AutomationProperties.GetHelpText(link));
        });
        Assert.Same(stage, picture.Parent);
        dock.SetContentExposed(true);
        Assert.All(links, link => Assert.True(link.IsTabStop));
        Assert.Same(stage, picture.Parent);
    });

    [Fact]
    public void DisclosureSwapsTheExcerptForTheThreadAndKeepsTheStageMounted() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            Grid stage = new();
            var replies = new MediaPostRepliesView(includeOpening: true);
            MediaPostDock dock = new(stage, replies);
            MediaStageBar bar = dock.StageBar;
            bar.EnableRating();
            dock.Describe("700102", "/wg/", "Thread title", "30m", 2);
            dock.SetSummary(3, "The first sentence.");
            ReaderMediaSidebarLayoutTests.Layout(dock, new Size(320, 420));
            object? parent = stage.Parent;
            Assert.NotNull(parent);
            Grid header = Assert.IsType<Grid>(dock.Disclosure.Content);
            Assert.Contains(header.Children.OfType<TextBlock>(), text => text.IsVisible && text.Text == "The first sentence.");
            Assert.DoesNotContain(header.Children.OfType<TextBlock>(), text => text.IsVisible && text.Text == "/wg/");
            Assert.Equal(40, dock.Disclosure.Bounds.Height);
            Assert.False(replies.IsVisible);
            Assert.False(dock.Toggle.IsChecked);
            Assert.Null(bar[MediaStageSlot.Post]);
            Assert.True(dock.Disclosure.IsVisible);

            dock.SetExpanded(true);
            ReaderMediaSidebarLayoutTests.Layout(dock, new Size(320, 420));
            Assert.Contains(header.Children.OfType<TextBlock>(), text => text.IsVisible && text.Text == "Thread title");
            Assert.Contains(header.Children.OfType<TextBlock>(), text => text.IsVisible && text.Text == "30m");
            Assert.Equal(32, dock.Read.Bounds.Height);
            Assert.Equal(dock.Read.Bounds.Size, dock.Occurrences.Bounds.Size);
            Assert.Equal(8, dock.Occurrences.Bounds.Left - dock.Read.Bounds.Right, 0);
            Assert.True(dock.Toggle.IsChecked);
            Assert.True(replies.IsVisible);
            Assert.Same(parent, stage.Parent);
            Assert.Same(bar, dock.StageBar);
            Assert.Null(bar[MediaStageSlot.Post]);

            dock.SetBottom(true);
            ReaderMediaSidebarLayoutTests.Layout(dock, new Size(900, 320));
            Assert.Same(parent, stage.Parent);
            Assert.True(stage.TranslatePoint(default, dock)!.Value.X < replies.TranslatePoint(default, dock)!.Value.X);
            Assert.Null(replies.Children.OfType<InspectorRecentPostList>().Single().FocusAdorner);
        });

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "Opening text")]
    [InlineData("This post has text.", "This post has text.")]
    [InlineData("Opening text", null)]
    public void CollapsedPostUsesTheThreadLabelForAnEmptyBodyAndSuppressesDuplicates(string? excerpt, string? expected) =>
        Assert.Equal(expected, MediaPostDock.CollapsedText(excerpt, "Opening text"));

    [Theory]
    [InlineData(ShortcutPlatform.Windows)]
    [InlineData(ShortcutPlatform.Linux)]
    [InlineData(ShortcutPlatform.MacOS)]
    public void MediaPostUsesPlainPAndGalleryKeepsShiftP(ShortcutPlatform platform)
    {
        var media = Assert.Single(EffectiveShortcutBindings.Defaults(CommandCatalog.Get("media.post.toggle"), platform));
        Assert.Equal(ShortcutGesture.Parse("P").Resolve(platform), media.Resolve(platform));
        Assert.Contains(EffectiveShortcutBindings.Defaults(CommandCatalog.Get("gallery.context-toggle"), platform),
            gesture => gesture.Resolve(platform).Equals(ShortcutGesture.Parse("Shift+P").Resolve(platform)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void PostExpansionSurvivesPersistenceAndOrdinarySettingsSaves(bool? expanded)
    {
        Config config = new() { MediaSidebarPostExpanded = expanded };
        var persisted = JsonSerializer.Deserialize(JsonSerializer.Serialize(config, ConfigJsonContext.Default.Config),
            ConfigJsonContext.Default.Config)!;
        Config copied = new();
        copied.CopyFrom(persisted.Clone());
        copied.CopySettingsFieldsFrom(new Config());
        Assert.Equal(expanded, copied.MediaSidebarPostExpanded);
        Assert.Null(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!.MediaSidebarPostExpanded);
    }
}
