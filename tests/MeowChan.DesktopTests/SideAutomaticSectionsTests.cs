using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SideAutomaticSectionsTests
{
    [Theory]
    [InlineData(960, 700, 300)]
    [InlineData(1380, 860, 360)]
    [InlineData(1920, 1040, 420)]
    public void BodiesFitOnEitherSideInBothFormats(int width, int height, int dockWidth) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Window window = new() { Width = width, Height = height };
            window.Show();
            try
            {
                foreach (bool left in new[] { false, true })
                foreach (double aspect in new[] { 0.67, 1.65 })
                foreach (int tagCount in new[] { 2, 120 })
                foreach (bool longPost in new[] { false, true })
                {
                    var (stage, picture, bar, sections) = CreateStage(aspect);
                    WrapPanel tags = new() { ItemSpacing = 6, LineSpacing = 6 };
                    for (int i = 0; i < tagCount; i++)
                        tags.Children.Add(new Border { Width = 84, Height = 24 });
                    TextBlock post = new()
                    {
                        Text = longPost ? string.Concat(Enumerable.Repeat("Long text from the current post. ", 200)) : string.Empty,
                        TextWrapping = TextWrapping.Wrap
                    };
                    StackPanel postBody = new() { Children = { new Border { Height = 32 }, post } };
                    MediaFactGrid file = new("AutoTestFacts");
                    file.Add("Größe", "11 MB");
                    file.Add("Abmessungen", "3508 × 4961");
                    sections[0].Present(() => tags);
                    sections[1].Present(() => postBody);
                    sections[2].Present(() => file);
                    stage.Width = dockWidth;
                    stage.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                    window.Content = new Grid { Children = { stage } };
                    ContextGestures.Settle(window);

                    Assert.Equal(left ? 0 : width - dockWidth, stage.Bounds.X);
                    Assert.Equal(picture.Bounds.Bottom, bar.Bounds.Top);
                    Assert.Equal(bar.Bounds.Bottom, stage.Sections.Bounds.Top);
                    var viewport = Assert.IsType<ScrollViewer>(stage.Sections.Children[0]);
                    Assert.True(viewport.Extent.Height <= viewport.Viewport.Height + 1);
                    if (longPost) Assert.False(sections[1].Expanded);
                    double previous = bar.Bounds.Bottom;
                    foreach (MediaInfoSection section in sections)
                    {
                        Rect bounds = section.TranslatePoint(default, stage) is { } origin
                            ? new Rect(origin, section.Bounds.Size) : throw new InvalidOperationException();
                        Assert.True(bounds.Top >= previous - 1);
                        Assert.True(bounds.Bottom <= height + 1);
                        Assert.True(bounds.Right <= dockWidth + 1);
                        Assert.True(section.Bounds.Height >= section.Header.Bounds.Height);
                        if (section.Expanded) Assert.True(section.Bounds.Height > section.Header.Bounds.Height);
                        previous = bounds.Bottom;
                    }
                    if (stage.Sections.Bounds.Height >= 160)
                    {
                        Assert.True(sections[0].Expanded);
                        if (tagCount == 120)
                        {
                            var tagViewport = tags.FindAncestorOfType<ScrollViewer>()!;
                            Assert.True(tagViewport.Bounds.Height >= 54);
                            Assert.False(sections[1].Expanded);
                            Assert.False(sections[2].Expanded);
                        }
                        else if (!longPost && stage.Sections.Bounds.Height >= 260)
                        {
                            Assert.True(sections[1].Expanded);
                            Assert.True(sections[2].Expanded);
                        }
                    }
                }
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateShortPostOpensAtTheSameSizeOnBothEdges(bool left) =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            var (stage, picture, bar, sections) = CreateStage(3997d / 2581);
            stage.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            sections[0].Present(() => new Border { Height = 32 });
            Func<Control> post = () => new Border { Height = 32 };
            sections[1].Present(post, autoReady: false);
            sections[2].Present(() => new Border { Height = 32 });
            Size size = new(360, 756);
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.False(sections[1].Expanded);
            Rect initialPicture = picture.Bounds;
            Rect initialBar = bar.Bounds;

            sections[1].Present(post, autoReady: true);
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.All(sections, section => Assert.True(section.Expanded));
            Assert.Equal(new Size(360, 233), picture.Bounds.Size);
            Assert.Equal(initialPicture, picture.Bounds);
            Assert.Equal(initialBar, bar.Bounds);

            stage.Protected = true;
            sections[1].InvalidateBodyMeasure();
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.DoesNotContain(sections, section => section.Expanded);
        });

    [Fact]
    public void HysteresisPrivacyAndExplicitChoice() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            var (stage, _, _, sections) = CreateStage(2);
            sections[0].Present(() => new Border { Height = 24 });
            sections[1].Present(() => new Border { Height = 50 });
            sections[2].Present(() => new Border { Height = 24 });
            void Layout(double height) => ReaderMediaSidebarLayoutTests.Layout(stage, new Size(360, height));
            int saves = 0;
            stage.Sections.PreferencesChanged = () => saves++;
            Layout(363);
            Assert.True(sections[0].Expanded);
            Assert.False(sections[1].Expanded);
            Layout(395);
            Assert.False(sections[1].Expanded);
            Layout(414);
            Assert.True(sections[1].Expanded);
            stage.Protected = true;
            Layout(414);
            Assert.DoesNotContain(sections, section => section.Expanded);
            Assert.Equal(0, saves);
            stage.Protected = false;
            Layout(500);
            sections[1].Header.IsChecked = false;
            Assert.True(stage.Sections.SideAutomatic);
            Layout(620);
            Assert.False(sections[1].Expanded);
            Assert.True(sections[0].Expanded);
            Assert.True(sections[2].Expanded);
            Assert.Equal(0, saves);

            stage.Sections.ResetAutomaticOverrides();
            Layout(620);
            Assert.All(sections, section => Assert.True(section.Expanded));

            stage.Sections.SetAutomatic(false);
            Layout(620);
            Assert.False(stage.Sections.SideAutomatic);
            Assert.DoesNotContain(sections, section => section.Expanded);
            sections[2].Header.IsChecked = true;
            Layout(370);
            Assert.Same(sections[2], Assert.Single(sections, section => section.Expanded));
            stage.Sections.SetAutomatic(true);
            Layout(620);
            Assert.All(sections, section => Assert.True(section.Expanded));
            Assert.Equal(3, saves);
        });

    [Fact]
    public void OldDefaultsAndSavedChoicesSurviveConfigCopies()
    {
        Config config = JsonSerializer.Deserialize("""
            { "PreferenceDefaultsRevision": 9,
              "MediaSections": { "TagsExpanded": true },
              "ArchiveSections": { "InfoVisible": true, "OpenSection": 3 },
              "ReaderSections": { "AutoExpand": false },
              "TaggingSections": { "AutoExpand": true, "InfoVisible": true } }
            """, ConfigJsonContext.Default.Config)!;
        Config copy = new();
        copy.CopyFrom(config.Clone());
        Assert.True(copy.MediaSections.UsesAutomaticSections);
        Assert.True(copy.MediaSections.ShowsInfo(false));
        Assert.False(copy.ArchiveSections.UsesAutomaticSections);
        Assert.Equal(MediaInfoSectionKind.File, copy.ArchiveSections.OpenSection);
        Assert.False(copy.ReaderSections.UsesAutomaticSections);
        Assert.True(copy.TaggingSections.UsesAutomaticSections);
        Assert.Equal(config.TaggingSections, copy.TaggingSections);
    }

    [Fact]
    public void AutomaticSectionMenuTextIsPresentInEveryBundledLanguage() =>
        Assert.Empty(MeowChan.Desktop.Localization.Texts.ValidateBundledPacks());

    private static (MediaStageLayout Stage, Border Picture, MediaStageBar Bar, MediaInfoSection[] Sections) CreateStage(double aspect)
    {
        MediaInfoSection[] sections =
        [
            new(MediaInfoSectionKind.Tags, "media.sections.tags"),
            new(MediaInfoSectionKind.Post, "media.sections.post"),
            new(MediaInfoSectionKind.File, "media.fact.file")
        ];
        var disclosures = new MediaInfoSections(sections);
        foreach (var section in sections)
            section.ExpandedChanged = open => disclosures.Select(section, open);
        disclosures.Restore(true, MediaInfoSectionKind.None, automatic: true);
        Border picture = new();
        MediaStageBar bar = new("AutoTestBar");
        MediaStageLayout stage = new(picture, bar, disclosures, horizontalInfo: true)
        {
            PictureAspect = () => aspect, Obscured = false
        };
        return (stage, picture, bar, sections);
    }
}
