using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using Xunit.Abstractions;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruMediaSidebarBooruDataTests(ITestOutputHelper output)
{
    [Fact]
    public void OpenFactsAndCollapsedSummaryShowWhatTheProviderDelivered() => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage("en");
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", rating: BooruRating.Questionable, score: 12,
                tags: ["cat", "blue_eyes", "sky", "ice_bear"]))));
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        SelectableTextBlock rating = ById<SelectableTextBlock>(sidebar, "BooruMediaRating");
        Assert.Equal(BooruText.Rating(BooruRating.Questionable), rating.Text);
        AssertDescription(rating, Texts.T("booru.rating.badge", rating.Text));
        Assert.True(sidebar.GetVisualDescendants().OfType<Border>().Single(dot => dot.Name == "BooruMediaRatingDot").IsEffectivelyVisible);
        Assert.Equal("12", ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Contains("Danbooru", AutomationProperties.GetName(ById<SelectableTextBlock>(sidebar, "BooruMediaSource")));

        TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary");
        TextBlock size = ById<TextBlock>(sidebar, "BooruMediaInfoSize");
        Assert.False(summary.IsEffectivelyVisible);
        Assert.False(size.IsEffectivelyVisible);
        ContextGestures.Click(sidebar.Info);
        Settle(window);
        Assert.True(summary.IsEffectivelyVisible);
        Assert.True(size.IsEffectivelyVisible);
        Assert.Equal(string.Join(" · ", rating.Text, Texts.T("booru.ui.result.short.score", "12"),
            MediaFactGrid.FormatDimensions(1920, 1080)), summary.Text);
        Assert.Equal(SizeText.Format(1_234_567), size.Text);
        Assert.True(In(sidebar.Actions, sidebar).Bottom < In(sidebar.TagsHeader, sidebar).Top);
        Assert.True(In(sidebar.TagsHeader, sidebar).Bottom < In(sidebar.Info, sidebar).Top);
        Assert.InRange(In(summary, sidebar).Right, 1, sidebar.Bounds.Width);
        AssertNoLocalEditing(sidebar);
    });

    [Theory]
    [InlineData("DANBOORU - 101 cat.png", "cat.png")]
    [InlineData("danbooru.donmai.us - 101 cat.png", "cat.png")]
    [InlineData("Danbooru - 1012 cat.png", "Danbooru - 1012 cat.png")]
    [InlineData("Other - 101 cat.png", "Other - 101 cat.png")]
    public void FilePrefixMustMatchTheCurrentSourceAndPost(string fileName, string displayedName) =>
        InWindow((harness, model, view, window) =>
        {
            BooruPostView template = BooruUiFixtures.Post("101");
            BooruMediaVariant original = template.Original! with
            {
                Url = new Uri("https://cdn.donmai.us/original/" + Uri.EscapeDataString(fileName))
            };
            BooruPostView post = BooruPostView.From(template.Post with
            {
                Media = template.Post.Media!.Select(media => media.Role == BooruMediaRole.Original ? original : media).ToArray()
            });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, post)));
            Search(model, view);
            Settle(window);
            ExpandInfo(Sidebar(view), window);
            SelectableTextBlock file = ById<SelectableTextBlock>(Sidebar(view), "BooruMediaFile");
            Assert.Equal(displayedName, file.Text);
            AssertDescription(file, fileName);
        });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void MissingProviderFactsStayHidden(bool rated, bool scored, bool tagged) => InWindow((harness, model, view, window) =>
    {
        BooruPost post = BooruUiFixtures.Post("101", rating: rated ? BooruRating.General : BooruRating.Unknown, score: 0, rawRating: "").Post;
        BooruFieldPresence fields = post.Fields;
        if (!scored) fields &= ~BooruFieldPresence.Score;
        if (!tagged) fields &= ~BooruFieldPresence.Tags;
        BooruPostView row = BooruPostView.From(post with
        {
            Fields = fields,
            Score = scored ? post.Score : null,
            Tags = tagged ? post.Tags : null
        });
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, row)));
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        Assert.Equal(rated, HasFact("BooruMediaRating"));
        Assert.Equal(scored, HasFact("BooruMediaScore"));
        Assert.Equal(tagged, sidebar.TagsHeader.IsEffectivelyVisible);
        if (scored) Assert.Equal("0", ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        ContextGestures.Click(sidebar.Info);
        Assert.False(HasFact("BooruMediaRating"));
        Assert.False(HasFact("BooruMediaScore"));
        string summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary").Text!;
        Assert.Equal(scored, summary.Contains(Texts.T("booru.ui.result.short.score", "0"), StringComparison.Ordinal));
        Assert.Equal(rated, summary.Contains(BooruText.Rating(BooruRating.General), StringComparison.Ordinal));
        AssertNoLocalEditing(sidebar);

        bool HasFact(string name) => sidebar.GetVisualDescendants().OfType<Control>()
            .Any(control => control.Name == name && control.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(BooruRating.General)]
    [InlineData(BooruRating.Sensitive)]
    [InlineData(BooruRating.Questionable)]
    [InlineData(BooruRating.Explicit)]
    [InlineData(BooruRating.Unknown, "x")]
    public void FactsAndSummaryTakeTurnsShowingEachProviderValue(BooruRating rating, string? raw = null) =>
        InWindow((harness, model, view, window) =>
        {
            Config config = new() { BooruMediaInfoExpanded = true };
            List<bool> savedFacts = [];
            view.MediaSidebarSettings = new QuickSettingsHost
            {
                CurrentConfig = () => config,
                SaveAsync = update =>
                {
                    update(config);
                    savedFacts.Add(config.BooruMediaInfoExpanded);
                    return Task.CompletedTask;
                }
            };
            BooruPost post = BooruUiFixtures.Post("101", rating: rating, rawRating: raw, score: -7).Post;
            BooruPostView row = BooruPostView.From(post with
            {
                RawRating = raw,
                Tags = null,
                Fields = post.Fields & ~BooruFieldPresence.Tags
            });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, row)));
            window.Activate();
            Search(model, view);
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            // Completing the decode can replace the facts grid even when the selected post stays the same.
            BooruComponentDispatcher.Wait(sidebar.PreviewReady);
            Settle(window);
            ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
            ScrollViewer facts = ById<ScrollViewer>(sidebar, "BooruMediaFacts");
            TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary");
            TextBlock size = ById<TextBlock>(sidebar, "BooruMediaInfoSize");
            string ratingText = BooruText.Rating(rating) + (raw is null ? "" : " (" + raw + ")");
            string scoreText = (-7).ToString(Texts.Culture);
            string ratingName = Texts.T("booru.rating.badge", ratingText);
            string scoreName = Texts.T("booru.media.provider.score", scoreText);
            string dimensionsText = MediaFactGrid.FormatDimensions(1920, 1080);
            string sizeText = SizeText.Format(1_234_567);

            Assert.Empty(savedFacts);
            AssertFactsOpen();
            ClickInfo();
            Assert.False(info.IsChecked);
            Assert.False(facts.IsEffectivelyVisible);
            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<SelectableTextBlock>(), fact =>
                fact.IsEffectivelyVisible && (fact.Name is "BooruMediaRating" or "BooruMediaScore" or "BooruMediaDimensions" or "BooruMediaSize"));
            Assert.True(summary.IsEffectivelyVisible);
            Assert.Equal(string.Join(" · ", ratingText, Texts.T("booru.ui.result.short.score", scoreText), dimensionsText), summary.Text);
            Assert.True(size.IsEffectivelyVisible);
            Assert.Equal(sizeText, size.Text);
            Assert.False(Assert.Single(savedFacts));

            ClickInfo();
            AssertFactsOpen();
            Assert.Equal(new[] { false, true }, savedFacts);

            if (raw is not null)
            {
                CopyFact(ById<SelectableTextBlock>(facts, "BooruMediaRating"), ratingText);
                CopyFact(ById<SelectableTextBlock>(facts, "BooruMediaScore"), scoreText);
            }

            void ClickInfo()
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                BooruComponentDispatcher.DrainJobs();
                ContextGestures.Click(info);
            }

            void AssertFactsOpen()
            {
                Assert.True(info.IsChecked);
                Assert.True(facts.IsEffectivelyVisible);
                AssertDescription(AssertFact("BooruMediaRating", ratingText), ratingName);
                AssertDescription(AssertFact("BooruMediaScore", scoreText), scoreName);
                AssertFact("BooruMediaDimensions", dimensionsText);
                AssertFact("BooruMediaSize", sizeText);
                Assert.False(summary.IsEffectivelyVisible);
                Assert.False(size.IsEffectivelyVisible);
            }

            SelectableTextBlock AssertFact(string id, string expected)
            {
                SelectableTextBlock fact = ById<SelectableTextBlock>(sidebar, id);
                Assert.True(facts.IsVisualAncestorOf(fact));
                Assert.True(fact.IsEffectivelyVisible);
                Assert.Equal(expected, fact.Text);
                return fact;
            }

            void CopyFact(SelectableTextBlock fact, string expected)
            {
                Assert.True(fact.IsTabStop);
                ContextGestures.ShiftF10(fact);
                ContextMenu menu = Assert.IsType<ContextMenu>(fact.ContextMenu);
                Assert.True(menu.IsOpen);
                Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "panel.copy-value").Activate();
                Assert.Equal(expected, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
                menu.Close();
                Settle(window);
            }
        });

    [Fact]
    public void SwitchingHitsDistinguishesEmptyAndMissingTagsAndClearsPreviousValues() =>
        InWindow((harness, model, view, window) =>
        {
            BooruPost empty = BooruUiFixtures.Post("102", tags: []).Post;
            BooruPostView EmptyOrMissing(BooruPost post, BooruFieldPresence keep) =>
                BooruPostView.From(post with
                {
                    Fields = BooruFieldPresence.Media | keep,
                    CreatedAt = null,
                    Rating = BooruRating.Unknown,
                    RawRating = null,
                    Score = null,
                    FavoriteCount = null,
                    Tags = keep.HasFlag(BooruFieldPresence.Tags) ? post.Tags : null,
                    SourceClaim = null,
                    IsDeleted = false,
                    IsBanned = false
                });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101"),
                    EmptyOrMissing(empty, BooruFieldPresence.Tags),
                    EmptyOrMissing(BooruUiFixtures.Post("103").Post, BooruFieldPresence.None))));
            view.SetResultView(BooruResultView.Grid, save: false);
            Search(model, view);
            BooruMediaSidebar sidebar = Sidebar(view);
            ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
            ContentControl tags = ById<ContentControl>(sidebar, "BooruMediaTags");
            Control heading = sidebar.TagsHeader;
            TextBlock count = ById<TextBlock>(heading, "BooruMediaTagsCount");
            TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary");
            Assert.True(ById<Button>(tags, "BooruPanelTag:blue_eyes").IsEffectivelyVisible);
            Assert.Contains(BooruText.Rating(BooruRating.General), summary.Text);
            Assert.Contains(Texts.T("booru.ui.result.short.score", "12"), summary.Text);

            Assert.True(Hit(view, "103").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.False(tags.IsEffectivelyVisible);
            Assert.Null(tags.Content);
            Assert.False(heading.IsEffectivelyVisible);
            Assert.DoesNotContain(BooruText.Rating(BooruRating.General), summary.Text);
            Assert.DoesNotContain(Texts.T("booru.ui.result.short.score", "12"), summary.Text);
            ContextGestures.Click(info);
            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), control =>
                AutomationProperties.GetAutomationId(control) is "BooruMediaRating" or "BooruMediaScore");

            Assert.True(Hit(view, "102").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.True(tags.IsEffectivelyVisible);
            Assert.True(heading.IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.tags.sourceCount", 0), count.Text);
            Assert.DoesNotContain(tags.GetVisualDescendants().OfType<Button>(), button =>
                AutomationProperties.GetAutomationId(button) == "BooruPanelTag:blue_eyes");

            Assert.True(Hit(view, "101").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.True(ById<Button>(tags, "BooruPanelTag:blue_eyes").IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.tags.sourceCount", 3), count.Text);
        });

    [Fact]
    public void AShortPanelKeepsTheSavedInfoOpenAndScrollsTheFacts() => InWindow((harness, model, view, window) =>
    {
        Config config = new() { BooruMediaInfoExpanded = true };
        int saves = 0;
        view.MediaSidebarSettings = new QuickSettingsHost
        {
            CurrentConfig = () => config,
            SaveAsync = update => { saves++; update(config); return Task.CompletedTask; }
        };
        window.PlatformImpl!.Resize(window.ClientSize.WithHeight(470), WindowResizeReason.User);
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        window.Activate();
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Border header = ById<Border>(sidebar, "BooruMediaInfoHeader");
        ScrollViewer facts = ById<ScrollViewer>(sidebar, "BooruMediaFacts");
        Assert.True(sidebar.Info.IsChecked);
        Assert.True(config.BooruMediaInfoExpanded);
        Assert.Equal(0, saves);
        Assert.False(ById<TextBlock>(sidebar, "BooruMediaInfoSummary").IsEffectivelyVisible);
        Assert.True(facts.Extent.Height > facts.Viewport.Height);
        Rect headerPosition = In(header, sidebar);
        Assert.Equal(headerPosition.Bottom, In(facts, sidebar).Top, precision: 0);
        Assert.InRange(sidebar.Bounds.Height - headerPosition.Top, headerPosition.Height + 1, sidebar.Bounds.Height * 0.4 + 1);
        window.MouseWheel(In(facts, window).Center, new Vector(0, -1), RawInputModifiers.None);
        Settle(window);
        Assert.True(facts.Offset.Y > 0);
        Assert.Equal(headerPosition, In(header, sidebar));

        Assert.True(sidebar.Info.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.I, RawInputModifiers.Shift, PhysicalKey.I, null);
        Settle(window);
        Assert.False(sidebar.Info.IsChecked);
        Assert.Equal(1, saves);
        Assert.False(config.BooruMediaInfoExpanded);
        Assert.True(ById<TextBlock>(sidebar, "BooruMediaInfoSummary").IsEffectivelyVisible);
        window.KeyPress(Key.I, RawInputModifiers.Shift, PhysicalKey.I, null);
        Settle(window);
        Assert.True(sidebar.Info.IsChecked);
        Assert.Equal(2, saves);
        Assert.True(config.BooruMediaInfoExpanded);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuietPillsUseReadableFillAndHaveDistinctSearchAndExclusionOutlines(bool dark) => InWindow((harness, model, view, window) =>
    {
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        harness.Serve(pages: 1, perPage: 1);
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        Assert.Equal(theme, window.ActualThemeVariant);
        BooruMediaSidebar sidebar = Sidebar(view);
        ChipOutline Outline(string tag) => Assert.IsType<ChipOutline>(ById<Button>(sidebar, "BooruPanelTag:" + tag).Content);
        ChipOutline neutral = Outline("blue_eyes");
        Assert.True(neutral.IsEffectivelyVisible);
        TextBlock label = neutral.GetVisualDescendants().OfType<TextBlock>().Single();
        Color fill = ColorOf(neutral.Background);
        Color panel = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Panel"));
        Color text = ColorOf(label.Foreground);
        AssertContrast(fill, panel, 1.5, "pill fill / panel");
        AssertContrast(text, fill, 4.5, "pill text / fill");
        Assert.Equal(22, neutral.Bounds.Height, precision: 0);
        Assert.Equal(12, label.FontSize, precision: 0);
        Assert.Contains("chip-quiet", neutral.Classes);
        Assert.False(neutral.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains(WorkspaceChips.CategoryMark)).IsVisible);
        Assert.Equal(0, neutral.StrokeThickness);
        ChipOutline selected = Outline("cat");
        Assert.Contains(WorkspaceChips.Selected, selected.Classes);
        Assert.Equal(2, selected.StrokeThickness);
        Assert.False(selected.IsDashed);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ChipSelectedBorder")), ColorOf(selected.Stroke));

        model.Search.SetInput("cat -blue_eyes");
        Settle(window);
        ChipOutline excluded = Outline("blue_eyes");
        Assert.Contains(WorkspaceChips.Exclude, excluded.Classes);
        Assert.Equal(2, excluded.StrokeThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.ChipExcludeBorder")), ColorOf(excluded.Stroke));
        Assert.NotEqual(ColorOf(selected.Stroke), ColorOf(excluded.Stroke));

        void AssertContrast(Color foreground, Color background, double minimum, string surfaces)
        {
            string foregroundHex = ThemePalette.Hex(foreground);
            string backgroundHex = ThemePalette.Hex(background);
            double ratio = ContrastRules.Contrast(foregroundHex, backgroundHex);
            output.WriteLine($"{theme} · {surfaces} · {foregroundHex} / {backgroundHex} · {ratio:F2}:1");
            Assert.True(ratio >= minimum,
                $"{window.ActualThemeVariant}: {surfaces} ({foregroundHex} / {backgroundHex}) is {ratio:F2}:1, expected at least {minimum:F1}:1.");
        }

        static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    });

    [Fact]
    public void WideFactsAndTagGroupsShareThreeRowsAndReturnToSingleColumns() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        int[] initial = Measure(560);
        Measure(400);
        Assert.Equal(initial, Measure(560));

        int[] Measure(int width)
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);

            MediaFactGrid grid = Assert.IsType<MediaFactGrid>(ById<ScrollViewer>(sidebar, "BooruMediaFacts").Content);
            string[] names = ["Rating", "Score", "Favorites", "Dimensions", "Size", "Created"];
            Rect[] facts = names.Select(name => In(ById<SelectableTextBlock>(grid, "BooruMedia" + name), grid)).ToArray();
            Control file = ById<SelectableTextBlock>(grid, "BooruMediaFile");
            Control source = ById<SelectableTextBlock>(grid, "BooruMediaSource");
            Rect artist = In(Group("Artist"), sidebar);
            Rect general = In(Group("General"), sidebar);
            Rect sky = In(ById<Button>(sidebar, "BooruPanelTag:sky"), sidebar);
            Rect cat = In(ById<Button>(sidebar, "BooruPanelTag:cat"), sidebar);
            if (width == 560)
            {
                Assert.Equal(3, Grid.GetColumnSpan(file));
                Assert.Equal(3, Grid.GetColumnSpan(source));
                for (int i = 0; i < 3; i++)
                {
                    Assert.Equal(facts[i].Y, facts[i + 3].Y, precision: 0);
                    Assert.True(facts[i].Right < facts[i + 3].Left);
                }
                Assert.True(facts.Max(fact => fact.Bottom) <= In(file, grid).Top);
                Assert.InRange(artist.Width, 8, 96);
                Assert.Equal(artist.Width, general.Width, precision: 0);
                Assert.Equal(sky.X, cat.X, precision: 0);
                Assert.Equal(artist.Y, sky.Y, precision: 0);
                Assert.Equal(general.Y, cat.Y, precision: 0);
                Assert.True(artist.Right < sky.Left);
            }
            else
            {
                Assert.Equal(1, Grid.GetColumnSpan(file));
                Assert.Equal(1, Grid.GetColumnSpan(source));
                Assert.Equal(6, facts.Select(fact => fact.Top).Distinct().Count());
                Assert.True(artist.Bottom < sky.Top);
                Assert.True(general.Bottom < cat.Top);
                Assert.Equal(artist.X, sky.X, precision: 0);
            }
            Assert.True(grid.IsMeasureValid && sidebar.Tags.IsMeasureValid);
            return facts.Select(fact => (int)fact.Top).ToArray();
        }

        Grid Group(string category) =>
            sidebar.Tags.GetVisualDescendants().OfType<Grid>().Single(group => group.Name == "BooruPanelTagGroup:" + category);
    });

    [Fact]
    public void KonachanShortGalleryShowsBothPostLinksAndKeepsTheActionsTogether() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("en");
        BooruUiHarness harness = new();
        FakeBooruSearchPort konachan = new() { ProviderId = "konachan", ProviderName = "Konachan (konachan.com)" };
        const string postId = "411153";
        const string canonical = "https://konachan.com/post/show/411153";
        const string displayedFile = "animal animal_ears bell black_hair blush cat catgirl fang gray_eyes kneehighs "
            + "nakamasa_ichika school_uniform shirt shirt_lift shj1998z skirt tail wings.png";
        const string fullFile = "Konachan.com - " + postId + " " + displayedFile;
        const long expectedBytes = 25_794_970;
        BooruPostView[] posts = Enumerable.Range(0, 20).Select(index =>
        {
            string id = (411158 - index).ToString(System.Globalization.CultureInfo.InvariantCulture);
            BooruPost template = BooruUiFixtures.Post(id).Post;
            return BooruPostView.From(template with
            {
                Id = new BooruPostId(konachan.ProviderId, id),
                PostUrl = new Uri("https://konachan.com/post/show/" + id),
                Media = template.Media!.Select(media => media.Role == BooruMediaRole.Original && id == postId
                    ? media with
                    {
                        Url = new Uri("https://konachan.com/image/" + Uri.EscapeDataString(fullFile)),
                        ExpectedSize = expectedBytes
                    }
                    : media).ToArray()
            });
        }).ToArray();
        konachan.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, posts)));
        BooruWorkbenchServices services = new(konachan, harness.Queue, harness.Watchers, harness.Previews, harness.Clock, harness.Links.Actions);
        using BooruWorkbenchModel model = new(services);
        using BooruWorkbenchView view = new(model, ownsModel: false);
        Window window = new() { Content = view, Width = 1520, Height = 470, RequestedThemeVariant = ThemeVariant.Dark };
        try
        {
            view.ApplyWorkView(MeowChan.Desktop.WorkViews.WorkView.Advanced, viewChanged: true);
            view.ApplyMediaSidebarWidthForTests(660);
            view.RestoreMediaSidebar(open: true);
            window.Show();
            Search(model, view);
            Assert.True(view.OpenGallery(postId));
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            Assert.Equal(660, sidebar.Bounds.Width);
            Assert.Equal("6/20", ById<TextBlock>(view, "BooruItemStepperValue").Text);
            Assert.False(sidebar.Info.IsChecked);
            Assert.True(ById<TextBlock>(sidebar, "BooruMediaInfoSummary").IsEffectivelyVisible);
            Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:" + postId);
            Button copy = ById<Button>(sidebar, "BooruPanelBooruCopyLink:" + postId);
            Button open = ById<Button>(sidebar, "BooruPanelBooruOpenPost:" + postId);
            Button more = ById<Button>(sidebar, "BooruPanelPostActions:" + postId);
            Assert.Equal(new[] { load, copy, open, more }, sidebar.Actions.Children.OfType<Button>());
            Assert.Equal(In(load, sidebar).Y, In(more, sidebar).Y);
            Assert.Equal(ActionLabelRow.ItemGap, In(more, sidebar).X - In(open, sidebar).Right, precision: 0);
            AssertActionLabelFits(load, requireLabel: true);
            AssertActionLabelFits(copy, requireLabel: true);
            AssertActionLabelFits(open, requireLabel: true);
            ContextGestures.Click(copy);
            ContextGestures.Click(open);
            Assert.Equal(canonical, Assert.Single(harness.Links.Copied));
            Assert.Equal(canonical, Assert.Single(harness.Links.Opened));

            view.ApplyMediaSidebarWidthForTests(240);
            Settle(window);
            Assert.Equal(240, sidebar.Bounds.Width);
            TextBlock size = ById<TextBlock>(sidebar, "BooruMediaInfoSize");
            Assert.True(size.IsEffectivelyVisible);
            Assert.Equal(SizeText.Format(expectedBytes), size.Text);
            Assert.False(Assert.Single(size.TextLayout.TextLines).HasCollapsed);
            Assert.InRange(size.TextLayout.WidthIncludingTrailingWhitespace, 1, size.Bounds.Width + 1);
            Assert.InRange(In(size, sidebar).Right, 1, sidebar.Bounds.Width);

            ContextGestures.Click(sidebar.Info);
            Settle(window);
            Assert.False(size.IsEffectivelyVisible);
            Assert.Equal(SizeText.Format(expectedBytes), ById<SelectableTextBlock>(sidebar, "BooruMediaSize").Text);
            SelectableTextBlock source = ById<SelectableTextBlock>(sidebar, "BooruMediaSource");
            Assert.Equal("Konachan", source.Text);
            SelectableTextBlock file = ById<SelectableTextBlock>(sidebar, "BooruMediaFile");
            Assert.Equal(displayedFile, file.Text);
            AssertDescription(file, fullFile);
            Assert.True(file.TextLayout.TextLines.Count > 2);
            Assert.DoesNotContain(file.TextLayout.TextLines, line => line.HasCollapsed);
            ContextGestures.ShiftF10(file);
            ContextMenu menu = Assert.IsType<ContextMenu>(file.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "panel.copy-value").Activate();
            Assert.Equal(fullFile, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
            menu.Close();
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(240)]
    [InlineData(320)]
    [InlineData(560)]
    public void DownloadCancelRetryAndSavedKeepTheNeighborInPlace(int width) => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        view.ShowInMedia = (_, _) => Task.FromResult(true);
        view.FindSimilar = (_, _) => Task.FromResult(true);
        var pending = new TaskCompletionSource<BooruLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Queue.OnLoad = (_, _) => pending.Task;
        harness.Queue.OnRetry = id =>
        {
            harness.Queue.States[id] = BooruLocalState.Loaded;
            return Task.FromResult(new BooruLoadResult(BooruLoadStatus.AlreadyLoaded));
        };
        Search(model, view);
        view.ApplyMediaSidebarWidthForTests(width);
        Settle(window);

        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        Button load = WaitFor(BooruWorkbenchView.LoadPrefix);
        double initial = Neighbor();
        string similarId = "BooruPanel" + BooruWorkbenchView.FindSimilarPrefix + "101";
        Assert.False(ById<Button>(sidebar, similarId).IsEffectivelyVisible);
        Assert.Contains("primary", load.Classes);
        ContextGestures.Click(load);
        Button cancel = WaitFor(BooruWorkbenchView.CancelLoadPrefix);
        Assert.Equal(initial, Neighbor(), precision: 0);
        Assert.DoesNotContain("primary", cancel.Classes);
        pending.SetResult(new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.SourceUnavailable));
        Button retry = WaitFor(BooruWorkbenchView.RetryLoadPrefix);
        Assert.Equal(initial, Neighbor(), precision: 0);
        Assert.Contains("primary", retry.Classes);
        Assert.NotEmpty(AutomationProperties.GetHelpText(retry)!);
        Assert.False(string.IsNullOrWhiteSpace(ById<SelectableTextBlock>(sidebar, "BooruMediaOriginal").Text));
        ContextGestures.Click(retry);
        Button saved = WaitFor(BooruWorkbenchView.ShowInMediaPrefix);
        Assert.Equal(initial, Neighbor(), precision: 0);
        Assert.DoesNotContain("primary", saved.Classes);
        if (width == 560) Assert.True(ById<Button>(sidebar, similarId).IsEffectivelyVisible);

        Button WaitFor(string prefix)
        {
            Button? target = null;
            BooruComponentDispatcher.WaitUntil(() =>
            {
                Settle(window);
                target = sidebar.Actions.Children.OfType<Button>().SingleOrDefault(button => button.Name == "BooruPanel" + prefix + "101");
                return target?.IsEffectivelyVisible == true;
            }, prefix);
            return target!;
        }

        double Neighbor() => In(ById<Button>(sidebar, "BooruPanelBooruCopyLink:101"), sidebar.Actions).X;
    });

    private static void AssertDescription(Control control, string expected)
    {
        Assert.Equal(expected, AutomationProperties.GetName(control));
        Assert.Equal(expected, ToolTip.GetTip(control));
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("de", false)]
    [InlineData("de", true)]
    [InlineData("ru", false)]
    [InlineData("ru", true)]
    [InlineData("ko", false)]
    [InlineData("ko", true)]
    public void ActionsFitOneLineAndReturnToTheSamePresentation(string language, bool dark) => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage(language);
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        BooruMediaSidebar sidebar = Sidebar(view);
        ActionLabelRow actions = sidebar.Actions;
        string[] initial = Measure(560, capture: true);
        Measure(240);
        Measure(320, capture: true);
        Measure(400, capture: true);
        Assert.Equal(initial, Measure(560));

        string[] Measure(int width, bool capture = false)
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.Equal(width, sidebar.Bounds.Width);
            Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
            Button copy = ById<Button>(sidebar, "BooruPanelBooruCopyLink:101");
            Button open = ById<Button>(sidebar, "BooruPanelBooruOpenPost:101");
            Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
            Button[] shown = actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            output.WriteLine($"{window.ActualThemeVariant} · {language} · {width} DIP · " +
                string.Join(", ", shown.Select(button => $"{button.Name} {button.Bounds.Width:F0} DIP")));
            Assert.Same(load, shown[0]);
            Assert.Same(more, shown[^1]);
            Assert.Single(shown.Select(button => In(button, actions).Y).Distinct());
            Assert.All(shown, button =>
            {
                Assert.True(button.Focusable && button.IsTabStop);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.InRange(In(button, actions).Right, 0, actions.Bounds.Width + 0.5);
            });
            Assert.Equal(0, In(load, actions).Left, precision: 0);
            Assert.True(In(load, actions).Right < actions.Bounds.Width - more.Bounds.Width);
            foreach (var (left, right) in shown.Zip(shown.Skip(1)))
                Assert.Equal(ActionLabelRow.ItemGap, In(right, actions).Left - In(left, actions).Right, precision: 0);
            AssertActionLabelFits(load, requireLabel: width >= 400);
            if (ActionLabelRow.OnRow(copy)) AssertActionLabelFits(copy, requireLabel: width >= 560);
            if (ActionLabelRow.OnRow(open)) AssertActionLabelFits(open, requireLabel: false);

            AssertNoClipping();
            if (capture && Environment.GetEnvironmentVariable("MEOWCHAN_CAPTURE_BOORU_DETAILS_DIR") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                using WriteableBitmap frame = window.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException("The Booru details fixture did not render.");
                string file = $"booru-details-{width}-{language}-{(dark ? "dark" : "light")}.png";
                frame.Save(Path.Combine(directory, file), PngBitmapEncoderOptions.Default);
            }
            ContextGestures.Click(sidebar.Info);
            Settle(window);
            AssertNoClipping();
            ContextGestures.Click(sidebar.Info);
            Settle(window);
            ContextGestures.Click(more);
            ContextMenu popup = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.True(popup.IsOpen);
            MenuItem[] entries = popup.Items.OfType<MenuItem>().ToArray();
            Assert.True(entries.Length >= 2);
            AssertPresentation(copy, BooruWorkbenchView.MenuCopyLink);
            AssertPresentation(open, BooruWorkbenchView.MenuOpenPost);
            popup.Close();
            return shown.Select(button => button.Content is GalleryToolbarActionContent content && content.ShowLabel
                ? content.Text : button.Name!).ToArray();

            void AssertPresentation(Button button, string id)
            {
                var matching = entries.Where(item => AutomationProperties.GetAutomationId(item) == id);
                if (ActionLabelRow.OnRow(button))
                {
                    Assert.True(button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop);
                    Assert.Empty(matching);
                }
                else
                {
                    MenuItem entry = Assert.Single(matching);
                    Assert.True(entry.IsEffectivelyEnabled && entry.Focusable);
                }
            }
        }

        void AssertNoClipping()
        {
            List<VisualClipGuard.Finding> findings = [];
            VisualClipGuard.Inspect(window, finding =>
            {
                if (finding.Path.Contains("/BooruMediaSidebar/", StringComparison.Ordinal)) findings.Add(finding);
            });
            Assert.Empty(findings);
        }
    });
}
