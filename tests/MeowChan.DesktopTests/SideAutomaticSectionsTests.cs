using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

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
                    Assert.True(picture.Bounds.Height >= MediaTagDockPreferences.MinimumStageDefault);
                    if (tagCount == 120)
                    {
                        Assert.False(sections[0].Expanded);
                        Assert.True(sections[2].Expanded);
                    }
                    else
                    {
                        Assert.True(sections[0].Expanded);
                        Assert.True(sections[2].Expanded);
                        Assert.Equal(!longPost, sections[1].Expanded);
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
            Layout(363);
            Assert.True(sections[0].Expanded);
            Assert.False(sections[1].Expanded);
            Layout(378);
            Assert.False(sections[1].Expanded);
            Layout(395);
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
    [InlineData(960, 2, 326.0, 208.0)]
    [InlineData(1380, 4, 256.0, 240.0)]
    [InlineData(1920, 6, 258.0, 240.0)]
    [InlineData(2560, 8, 271.5, 240.0)]
    public void ArchiveStripUsesCompleteCardsInsideTheTwelveDipInsets(int windowWidth, int count, double expectedCardWidth, double expectedToolsWidth)
    {
        double paneWidth = windowWidth - 24;
        Assert.Equal(expectedToolsWidth, ArchivePage.ThreadStripToolsWidth(paneWidth));
        var metrics = ArchivePage.ThreadStripMetrics(paneWidth, Config.ArchiveThreadStripCardMinWidthDefault);
        Assert.Equal(count, metrics.Count);
        Assert.Equal(expectedCardWidth, metrics.CardWidth, 0.1);
    }

    [Fact]
    public void ArchiveStripRoundTwoLocalizationTemplatesParseInEveryLanguage()
    {
        string previous = Texts.Language;
        try
        {
            Assert.Empty(Texts.ValidateBundledPacks());
            foreach (LanguageInfo language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                string pageOf = Texts.T("archive.strip.pageOf");
                Assert.Contains("{0}", pageOf, StringComparison.Ordinal);
                Assert.Contains("{1}", pageOf, StringComparison.Ordinal);
                var parsed = ArchivePage.ParsePageOfTemplate(pageOf);
                Assert.False(string.IsNullOrEmpty(parsed.Middle), $"{language.Code} middle separator missing");
                string formatted = Texts.T("archive.strip.pageOf", "3", "149");
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.NotEqual("archive.strip.filtered", Texts.T("archive.strip.filtered", "4chan"));
                Assert.NotEqual("archive.strip.filteredReset", Texts.T("archive.strip.filteredReset"));
                Assert.NotEqual("archive.strip.searchHint", Texts.T("archive.strip.searchHint"));
            }
        }
        finally { Texts.SetLanguage(previous); }
    }

    [Fact]
    public async Task ArchiveStripRendersSixCardsAt1920FourAt1380WideSearchAndInlinePageJump()
    {
        using ReaderArchiveTestFixture archive = new();
        for (int i = 1; i <= 20; i++)
        {
            string number = (4000 + i).ToString(CultureInfo.InvariantCulture);
            await archive.CaptureAsync(new ResourceId("4chan", "s", number), $"Strip thread {i:D2}",
                [new CapturedPost(number, 0, PostFieldPresence.All, Html: "post " + i)]);
        }

        archive.Run(page =>
        {
            page.ArchiveThreadListEdgePreference = ThreadListEdge.Bottom;
            Window window = new() { Content = page, Width = 1920, Height = 900 };
            try
            {
                window.Show();
                window.PlatformImpl!.Activated?.Invoke();
                BooruComponentDispatcher.Wait(page.ActivateAsync());
                ContextGestures.Settle(window);
                ContextGestures.Settle(window);

                SearchBox search = page.FindControl<SearchBox>("ArchiveSearchText")!;
                SearchScopeChip scope = page.FindControl<SearchScopeChip>("ArchiveSearchScope")!;
                Button prev = page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArchiveStripPrevious");
                Button next = page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArchiveStripNext");
                Button pageTrigger = page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArchiveStripPageTrigger");
                StackPanel jumpPanel = page.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ArchiveStripPageJump");
                TextBox pageInput = page.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "ArchiveStripPageInput");
                ListBox threads = page.FindControl<ListBox>("ArchiveThreads")!;

                // 1920: 240 DIP search field, standalone scope button, borderless arrows, 6 complete cards on page 1.
                Assert.True(page.IsThreadListStrip);
                Assert.Equal(240, search.Bounds.Width, 1.0);
                Assert.Null(search.ScopeChip);
                Assert.True(scope.Standalone);
                Assert.Equal(new Thickness(0), prev.BorderThickness);
                Assert.Equal(new Thickness(0), next.BorderThickness);
                Assert.True(pageTrigger.IsVisible);
                Assert.False(jumpPanel.IsVisible);
                Assert.False(pageInput.IsEffectivelyVisible);
                BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return !page.IsBusy && threads.ItemCount == 6; }, "6 cards at 1920");

                // Alt+Down inside SearchBox still opens the standalone SearchScopeChip menu.
                search.Focus();
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.Alt, Source = search });
                ContextGestures.Settle(window);
                Assert.True(scope.OpenMenu?.IsOpen == true);
                scope.OpenMenu!.Close();
                ContextGestures.Settle(window);

                // Inline page jump via trigger click: Enter jumps to page 3, Escape cancels without navigating.
                pageTrigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.True(jumpPanel.IsVisible);
                Assert.True(pageInput.IsEffectivelyVisible);
                Assert.False(pageTrigger.IsVisible);
                pageInput.Text = "3";
                pageInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = pageInput });
                BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return !page.IsBusy && pageTrigger.IsVisible; }, "jump to page 3");
                Assert.False(jumpPanel.IsVisible);
                Assert.True(prev.IsEnabled);

                // Escape cancels inline jump without changing page.
                pageTrigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ContextGestures.Settle(window);
                Assert.True(jumpPanel.IsVisible);
                pageInput.Text = "1";
                pageInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = pageInput });
                ContextGestures.Settle(window);
                Assert.False(jumpPanel.IsVisible);
                Assert.True(pageTrigger.IsVisible);
                Assert.True(prev.IsEnabled);

                // Resize to 1380: 240 DIP search field stays intact, 4 complete cards per page.
                window.PlatformImpl!.Resize(new Size(1380, 900), WindowResizeReason.User);
                ContextGestures.Settle(window);
                BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return !page.IsBusy && threads.ItemCount == 4; }, "4 cards at 1380");
                Assert.Equal(240, search.Bounds.Width, 1.0);

                // Resize to 960: 208 DIP search field stays directly visible (no flyout collapse), 2 complete cards per page.
                window.PlatformImpl!.Resize(new Size(960, 900), WindowResizeReason.User);
                ContextGestures.Settle(window);
                BooruComponentDispatcher.WaitUntil(() => { window.UpdateLayout(); return !page.IsBusy && threads.ItemCount == 2; }, "2 cards at 960");
                Assert.Equal(208, search.Bounds.Width, 1.0);
                Assert.True(search.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }
        }, hosted: true);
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
