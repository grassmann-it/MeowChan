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
                    var ordered = Assert.IsType<StackPanel>(viewport.Content).Children.OfType<MediaInfoSection>().ToArray();
                    Assert.Equal(sections.OrderByDescending(section => section.Expanded).ToArray(), ordered);
                    foreach (MediaInfoSection section in ordered)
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
                    double expectedNaturalStage = Math.Clamp(Math.Ceiling(dockWidth / aspect),
                        MediaTagDockPreferences.MinimumStageDefault,
                        Math.Min(height - DockStageMetrics.BandHeight, MediaTagDockPreferences.MaximumStageDefault));
                    Assert.True(picture.Bounds.Height >= expectedNaturalStage - 1);
                    if (tagCount == 120)
                    {
                        Assert.False(sections[0].Expanded);
                        Assert.True(sections[2].Expanded);
                    }
                    else
                    {
                        Assert.True(sections[0].Expanded);
                        Assert.Equal(!longPost, sections[1].Expanded);
                        bool factsFitsAfterStage = width > 960 || aspect >= 1 || longPost;
                        Assert.Equal(factsFitsAfterStage, sections[2].Expanded);
                    }
                }
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateShortPostBorrowsItsMeasuredBodyHeightOnBothEdges(bool left) =>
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
            double added = sections[1].Bounds.Height - sections[1].MeasureHeader(size.Width);
            Assert.True(added > 0);
            Assert.Equal(initialPicture.Height - added, picture.Bounds.Height, 1);
            Assert.Equal(initialBar.Top - added, bar.Bounds.Top, 1);

            stage.Protected = true;
            sections[1].InvalidateBodyMeasure();
            ReaderMediaSidebarLayoutTests.Layout(stage, size);
            Assert.DoesNotContain(sections, section => section.Expanded);
        });

    [Fact]
    public void MeasuredFitPrivacyAndPersistedExplicitChoice() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            var (stage, _, _, sections) = CreateStage(2);
            sections[0].Present(() => new Border { Height = 24 });
            sections[1].Present(() => new Border { Height = 50 });
            sections[2].Present(() => new Border { Height = 24 });
            void Layout(double height) => ReaderMediaSidebarLayoutTests.Layout(stage, new Size(360, height));
            int saves = 0;
            stage.Sections.PreferencesChanged = () => saves++;
            Layout(383);
            Assert.True(sections[0].Expanded);
            Assert.False(sections[1].Expanded);
            Layout(398);
            Assert.False(sections[1].Expanded);
            Assert.True(sections[2].Expanded);
            Layout(415);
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
            Assert.Equal(1, saves);
            Assert.NotEqual(0, stage.Sections.OverriddenBodies);
            Assert.Equal(0, stage.Sections.ForcedOpenBodies);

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
            Assert.Equal(4, saves);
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

    [Theory]
    [InlineData(960, 3)]
    [InlineData(1380, 4)]
    [InlineData(1920, 6)]
    [InlineData(2560, 8)]
    public void ArchiveStripUsesCompleteCardsInsideTheTwelveDipInsets(int windowWidth, int count)
    {
        double paneWidth = windowWidth - 24;
        var metrics = ArchivePage.ThreadStripMetrics(paneWidth, Config.ArchiveThreadStripCardMinWidthDefault);
        Assert.Equal(count, metrics.Count);
        Assert.InRange(metrics.CardWidth, Config.ArchiveThreadStripCardMinWidthDefault - 1, 280);
    }

    [Fact]
    public void AutomaticSectionMenuTextIsPresentInEveryBundledLanguage() =>
        Assert.Empty(MeowChan.Desktop.Localization.Texts.ValidateBundledPacks());

    [Fact]
    public void StageFirstPriorityCapsPortraitByMaximumStageAndHonorsTaggingTagDockPriority() =>
        ReaderMediaSidebarLayoutTests.OnDispatcher(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            // 16:9 landscape in a 640 DIP dock needs 360 DIP stage height first (not just 160 DIP MinimumStage).
            var (mediaStage, mediaPicture, _, mediaSections) = CreateStage(16d / 9);
            mediaSections[0].Present(() => new Border { Height = 28 });
            mediaSections[1].Present(() => new Border { Height = 70 });
            mediaSections[2].Present(() => new Border { Height = 70 });
            MediaTagDock mediaDock = new();
            bool? dockChoice = null;
            int maxStage = MediaTagDockPreferences.MaximumStageDefault;
            mediaStage.ReadMaximumStage = () => maxStage;
            mediaStage.AttachTagDock(mediaDock, () => new() { InlineHeight = 148 }, () => dockChoice, () => true, _ => { });

            // free = 580 - 40 = 540, naturalStage = 360 -> 180 left for 3 section headers (96) + dock header (~36) + bodies (~48).
            // Tags (28 + 10 = 38) fits, while Post, Facts and Tag-Dock collapse so the 16:9 stage keeps full 640 width (>= 360 height).
            ReaderMediaSidebarLayoutTests.Layout(mediaStage, new Size(640, 580));
            Assert.True(mediaPicture.Bounds.Height >= 360);
            Assert.True(mediaSections[0].Expanded);
            Assert.False(mediaSections[1].Expanded);
            Assert.False(mediaSections[2].Expanded);
            Assert.False(mediaDock.Expanded);

            // Manual disclosure override may shrink the stage down to MinimumStage (D37).
            mediaSections[1].Header.IsChecked = true;
            ReaderMediaSidebarLayoutTests.Layout(mediaStage, new Size(640, 580));
            Assert.True(mediaSections[1].Expanded);
            Assert.True(mediaPicture.Bounds.Height < 360);
            Assert.True(mediaPicture.Bounds.Height >= MediaTagDockPreferences.MinimumStageDefault);
            mediaStage.Sections.ResetAutomaticOverrides();

            // Portrait (2:3) is bounded by MaximumStage so remaining height opens sections.
            var (portraitStage, portraitPicture, _, portraitSections) = CreateStage(2d / 3);
            maxStage = 420;
            portraitStage.ReadMaximumStage = () => maxStage;
            portraitSections[0].Present(() => new Border { Height = 28 });
            portraitSections[1].Present(() => new Border { Height = 44 });
            portraitSections[2].Present(() => new Border { Height = 48 });
            ReaderMediaSidebarLayoutTests.Layout(portraitStage, new Size(440, 760));
            Assert.All(portraitSections, section => Assert.True(section.Expanded));
            Assert.True(portraitPicture.Bounds.Height >= 420);

            // In Tagging (TagDockPriority = true), Tag-Dock takes automatic room before Post and Facts.
            var (taggingStage, taggingPicture, _, taggingSections) = CreateStage(16d / 9);
            taggingStage.TagDockPriority = true;
            taggingSections[0].Clear();
            taggingSections[1].Present(() => new Border { Height = 64 });
            taggingSections[2].Present(() => new Border { Height = 64 });
            MediaTagDock taggingDock = new();
            taggingStage.AttachTagDock(taggingDock, () => new() { InlineHeight = 148 }, () => null, () => true, _ => { });
            // free = 540 - 40 = 500, naturalStage = ceil(440 / (16/9)) = 248 -> autoDetailLimit = 252.
            // Post + Facts headers = 64, dock header ~36 -> 152 >= 148 so Tag-Dock opens first, leaving no room for Post/Facts bodies.
            ReaderMediaSidebarLayoutTests.Layout(taggingStage, new Size(440, 540));
            Assert.True(taggingDock.Expanded);
            Assert.False(taggingSections[1].Expanded);
            Assert.False(taggingSections[2].Expanded);
            Assert.True(taggingPicture.Bounds.Height >= 248);
        });

    [Theory]
    [InlineData(null, false)]
    [InlineData("   ", false)]
    [InlineData("Blowjob", false)]
    [InlineData("blowjob", false)]
    [InlineData("#48", false)]
    [InlineData("#48 /adults/", false)]
    [InlineData("#48 /adults/ Blowjob", false)]
    [InlineData("OP Subject Only", false)]
    [InlineData("Actual commentary in the opening post.", true)]
    public void PostWithoutRealTextBeyondHeaderOrThreadTitleCountsAsEmptyForAutomaticExpansion(string? body, bool expected)
    {
        bool actual = MediaStagePostSection.HasAutomaticBodyText(body, "adults", "Blowjob", "48", "OP Subject Only");
        Assert.Equal(expected, actual);
    }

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
