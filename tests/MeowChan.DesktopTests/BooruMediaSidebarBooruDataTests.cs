using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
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
    public void DetailRatingAndFactsShowWhatTheProviderDelivered() => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage("en");
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", rating: BooruRating.Questionable, score: 12,
                tags: ["cat", "blue_eyes", "sky", "ice_bear"]))));
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        Assert.Equal($"Q · Score 12 · 1920 × 1080 · PNG · {SizeText.Format(1_234_567)}",
            ById<TextBlock>(sidebar, "BooruMediaSummary").Text);
        Assert.True(ById<Border>(sidebar, "BooruMediaSummaryRating").IsVisible);
        ExpandInfo(sidebar, window);
        SelectableTextBlock rating = ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating");
        Assert.Equal(BooruText.Rating(BooruRating.Questionable), rating.Text);
        AssertDescription(rating, Texts.T("booru.rating.badge", rating.Text));
        Assert.True(sidebar.Tags.GetVisualDescendants().OfType<Border>()
            .Single(dot => dot.Name == "BooruMediaRatingDot").IsEffectivelyVisible);
        Assert.DoesNotContain(sidebar.Facts.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruMediaRating");
        Assert.Equal("12", Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Contains("Danbooru", AutomationProperties.GetName(Fact<Button>(sidebar, "BooruMediaSource")));

        Assert.Equal(MediaFactGrid.FormatDimensions(1920, 1080), Fact<SelectableTextBlock>(sidebar, "BooruMediaDimensions").Text);
        Assert.Equal(SizeText.Format(1_234_567), Fact<SelectableTextBlock>(sidebar, "BooruMediaSize").Text);
        ContextGestures.Click(sidebar.Info);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.True(rating.IsEffectivelyVisible);
        ToggleSourceTags(sidebar);
        Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<Control>(), control => control.Name == "BooruMediaRating");
        AssertNoLocalEditing(sidebar);
    });

    [Theory]
    [InlineData("DANBOORU - 101 cat.png")]
    [InlineData("danbooru.donmai.us - 101 cat.png")]
    [InlineData("Danbooru - 1012 cat.png")]
    [InlineData("Other - 101 cat.png")]
    public void FileFactShowsOnlyTheFormatAndPreservesTheFullNameForCopy(string fileName) =>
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
            SelectableTextBlock file = Fact<SelectableTextBlock>(Sidebar(view), "BooruMediaFile");
            Assert.Equal("PNG", file.Text);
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
            Tags = tagged ? post.Tags : null,
            Media = post.Media!.Select(media => media.Role == BooruMediaRole.Original
                ? media with { Extension = null, Width = null, Height = null, ExpectedSize = null } : media).ToArray()
        });
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, row)));
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ExpandInfo(sidebar, window);
        TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaSummary");
        Assert.Equal(rated ? "G" : scored ? Texts.T("booru.ui.result.short.score", "0") : "", summary.Text);
        Assert.Equal(rated || scored, summary.IsVisible);
        Assert.Equal(rated, ById<Border>(sidebar, "BooruMediaSummaryRating").IsVisible);
        Assert.False(HasFact("BooruMediaRating"));
        Assert.Equal(rated && !tagged, sidebar.Tags.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Any(control => control.Name == "BooruMediaRating" && control.IsEffectivelyVisible));
        Assert.Equal(scored, HasFact("BooruMediaScore"));
        Assert.Equal(tagged, sidebar.SourceTagsAvailable);
        if (scored) Assert.Equal("0", Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        ContextGestures.Click(sidebar.Info);
        Assert.False(HasFact("BooruMediaRating"));
        Assert.False(HasFact("BooruMediaScore"));
        AssertNoLocalEditing(sidebar);

        bool HasFact(string name) => sidebar.Facts.IsEffectivelyVisible && sidebar.Facts.GetVisualDescendants().OfType<Control>()
            .Any(control => control.Name == name && control.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(BooruRating.General)]
    [InlineData(BooruRating.Sensitive)]
    [InlineData(BooruRating.Questionable)]
    [InlineData(BooruRating.Explicit)]
    [InlineData(BooruRating.Unknown, "x")]
    public void DetailRatingAndFactsSupportCopyEvenWhenTheProviderOmitsTags(BooruRating rating, string? raw = null) =>
        InWindow((harness, model, view, window) =>
        {
            var closedInfo = new BooruDetailSectionChoices(Info: false);
            Config config = new()
            {
                BooruDetailSections = new() { List = closedInfo, Grid = closedInfo, Gallery = closedInfo }
            };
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
            ContentControl facts = sidebar.Facts;
            string ratingText = BooruText.Rating(rating) + (raw is null ? "" : " (" + raw + ")");
            string scoreText = (-7).ToString(Texts.Culture);
            string ratingName = Texts.T("booru.rating.badge", ratingText);
            string scoreName = Texts.T("booru.media.provider.score", scoreText);
            string dimensionsText = MediaFactGrid.FormatDimensions(1920, 1080);
            string sizeText = SizeText.Format(1_234_567);

            SelectableTextBlock ratingValue = ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating");
            Assert.Equal(ratingText, ratingValue.Text);
            AssertDescription(ratingValue, ratingName);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            ClickInfo();
            AssertFactsOpen();
            ClickInfo();
            Assert.False(info.IsChecked);
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            Assert.DoesNotContain(sidebar.GetVisualDescendants().OfType<SelectableTextBlock>(), fact =>
                fact.IsEffectivelyVisible && (fact.Name is "BooruMediaScore" or "BooruMediaDimensions" or "BooruMediaSize"));
            ClickInfo();
            AssertFactsOpen();
            Assert.Equal(new[] { true, false, true }, savedFacts);

            if (raw is not null)
            {
                CopyFact(ratingValue, ratingText);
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
                Assert.True(ratingValue.IsEffectivelyVisible);
                Assert.DoesNotContain(facts.GetVisualDescendants().OfType<Control>(), child => child.Name == "BooruMediaRating");
                AssertDescription(AssertFact("BooruMediaScore", scoreText), scoreName);
                AssertFact("BooruMediaDimensions", dimensionsText);
                AssertFact("BooruMediaSize", sizeText);
            }

            SelectableTextBlock AssertFact(string id, string expected)
            {
                SelectableTextBlock fact = Fact<SelectableTextBlock>(sidebar, id);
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
                BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", rating: BooruRating.Questionable),
                    EmptyOrMissing(empty, BooruFieldPresence.Tags),
                    EmptyOrMissing(BooruUiFixtures.Post("103").Post, BooruFieldPresence.None))));
            view.SetResultView(BooruResultView.Grid, save: false);
            Search(model, view);
            BooruMediaSidebar sidebar = Sidebar(view);
            Assert.True(SourceTag(sidebar, "blue_eyes").IsEffectivelyVisible);
            Assert.Equal(BooruText.Rating(BooruRating.Questionable), ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating").Text);
            ToggleSourceTags(sidebar);
            ExpandInfo(sidebar, window);
            Assert.Equal("12", Fact<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);

            Assert.True(Hit(view, "103").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.False(sidebar.ShowsSourceTagContent);
            Assert.Null(sidebar.Tags.Content);
            Assert.False(sidebar.SourceTagsAvailable);
            Assert.True(sidebar.Facts.IsEffectivelyVisible);
            Assert.DoesNotContain(sidebar.Facts.GetVisualDescendants().OfType<Control>(), control =>
                AutomationProperties.GetAutomationId(control) is "BooruMediaRating" or "BooruMediaScore");

            Assert.True(Hit(view, "102").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.True(sidebar.SourceTagsAvailable);
            Assert.Equal(Texts.T("booru.tags.sourceCount", 0), AutomationProperties.GetName(sidebar.TagsHeader));
            ToggleSourceTags(sidebar);
            Assert.True(sidebar.ShowsSourceTagContent);
            Assert.Equal(Texts.T("booru.media.tags.none"), sidebar.Tags.GetVisualDescendants().OfType<TextBlock>().Single().Text);
            view.SetCursor("103");
            Settle(window);
            Assert.Equal(Texts.T("booru.tags.notProvided"), sidebar.Tags.GetVisualDescendants().OfType<TextBlock>().Single().Text);
            Assert.Empty(sidebar.Tags.GetVisualDescendants().OfType<Button>());

            Assert.True(Hit(view, "101").Focus(NavigationMethod.Directional));
            Settle(window);
            Assert.True(SourceTag(sidebar, "blue_eyes").IsEffectivelyVisible);
            Assert.Equal(Texts.T("booru.tags.sourceCount", 3), AutomationProperties.GetName(sidebar.TagsHeader));
        });

    [Theory]
    [InlineData(240, 320)]
    [InlineData(360, 560)]
    [InlineData(630, 731)]
    [InlineData(900, 850)]
    public void MetadataWrapsAboveTheFullWidthTagFlowAtAnyLegacySetting(int width, int legacy) =>
        InWindow((harness, model, view, window) =>
        {
            string longTag = new('w', 180);
            BooruTag[] tags = new[] { BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character,
                    BooruTagCategory.Unknown }
                .Select(category => new BooruTag("tag" + (int)category, category))
                .Append(new BooruTag(longTag, BooruTagCategory.General))
                .Concat(Enumerable.Range(1, 16).Select(i => new BooruTag($"general_{i}", BooruTagCategory.General)))
                .Append(new BooruTag("meta", BooruTagCategory.Meta)).ToArray();
            var post = BooruPostView.From(BooruUiFixtures.Post("101", rating: BooruRating.Questionable).Post with { Tags = tags });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, post)));
            view.ConfigureMediaSidebarDetails(Config.GetBooruDetailOptions(new Config
            {
                BooruDetailTagColumnsMinimumWidth = legacy
            }));
            Search(model, view);
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            var sidebar = Sidebar(view);
            var credits = sidebar.Tags.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "BooruMediaCredits");
            var flow = sidebar.Tags.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "BooruMediaRemainingTags");
            Rect creditArea = In(credits, sidebar.Tags);
            Rect tagArea = In(flow, sidebar.Tags);
            Assert.True(tagArea.Top > creditArea.Bottom);
            Assert.Equal(creditArea.Width, tagArea.Width, 0);
            Assert.Equal(creditArea.Left, tagArea.Left, 0);
            TextBlock label = SourceTag(sidebar, longTag).GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal(longTag, label.Text);
            Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
            Assert.Equal(TextTrimming.None, label.TextTrimming);
            Assert.True(label.TextLayout.TextLines.Count > 1);
            Assert.True(In(SourceTag(sidebar, longTag), sidebar.Tags).Right <= tagArea.Right + 1);
            Assert.True(In(SourceTag(sidebar, "meta"), sidebar.Tags).Top >= In(SourceTag(sidebar, "general_16"), sidebar.Tags).Top - 1);
            Assert.True(In(ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating"), sidebar.Tags).Bottom <= creditArea.Bottom + 1);
            if (width <= 360)
                Assert.True(In(credits.Children[0], credits).Top < In(credits.Children[6], credits).Top);
        });

    [Theory]
    [InlineData(24, 0, 24, null)]
    [InlineData(40, 0, 30, "+ 10 more")]
    [InlineData(12, 12, 6, "+ 6 more")]
    public void UntypedSourcesShowThirtyTagsBeforePaging(int unknown, int general, int visible, string? more) =>
        InWindow((harness, model, view, window) =>
        {
            Texts.SetLanguage("en");
            BooruTag[] tags = Enumerable.Range(1, unknown).Select(i => new BooruTag($"unknown_{i}", BooruTagCategory.Unknown))
                .Concat(Enumerable.Range(1, general).Select(i => new BooruTag($"general_{i}", BooruTagCategory.General))).ToArray();
            var post = BooruPostView.From(BooruUiFixtures.Post("101").Post with { Tags = tags });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, post)));
            Search(model, view);
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            Button[] buttons = sidebar.Tags.GetVisualDescendants().OfType<Button>().ToArray();
            var chips = buttons.Where(button => button.Name?.StartsWith("BooruPanelTag:unknown_", StringComparison.Ordinal) == true);
            Assert.Equal(visible, chips.Count());
            Assert.All(chips, chip => Assert.True(chip.Focusable && chip.IsTabStop));
            var pager = buttons.SingleOrDefault(button => button.Name == "BooruPanelTagLimit:Unknown");
            Assert.Equal(more, pager?.Content);
        });

    [Fact]
    public void TagFilterSharesTheMeasuredHeaderAndKeepsItsTextWhenTheDockReflows() =>
        InWindow((harness, model, view, window) =>
        {
            var tags = Enumerable.Range(1, 121).Select(i => new BooruTag($"tag_{i}", BooruTagCategory.General)).ToArray();
            BooruPostView Post(string id, int count) => BooruPostView.From(BooruUiFixtures.Post(id).Post with { Tags = tags[..count] });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, Post("101", 121), Post("102", 59))));
            view.ConfigureMediaSidebarDetails(Config.GetBooruDetailOptions(new Config
            {
                BooruDetailFilterInlineWidth = 320,
                BooruDetailFilterMinimumWidth = 140
            }));
            window.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
            Search(model, view);
            var sidebar = Sidebar(view);
            Panel header = Assert.IsAssignableFrom<Panel>(sidebar.TagFilter.Parent);
            Assert.True(Array.IndexOf(header.Children.ToArray(), sidebar.TagsHeader)
                < Array.IndexOf(header.Children.ToArray(), sidebar.TagFilter));
            sidebar.TagFilter.SetTextSilently("tag_1");
            Texts.SetLanguage("en");
            foreach (var (placement, width) in new[]
            {
                (MediaSidebarPlacement.Right, 360), (MediaSidebarPlacement.Left, 480),
                (MediaSidebarPlacement.Bottom, 480), (MediaSidebarPlacement.Top, 480)
            })
            {
                view.RestoreMediaSidebarDock(placement, 280);
                header.Width = width;
                Settle(window);
                CheckInline();
                Assert.Equal("tag_1", sidebar.TagFilter.Text);
            }
            view.RestoreMediaSidebarDock(MediaSidebarPlacement.Right, 280);
            header.Width = 319;
            Settle(window);
            Assert.True(sidebar.TagFilter.Bounds.Top >= sidebar.TagsHeader.Bounds.Bottom);
            Assert.Equal(sidebar.TagsHeader.DesiredSize.Height + sidebar.TagFilter.DesiredSize.Height,
                header.Bounds.Height, precision: 1);
            header.Width = 320;
            Settle(window);
            CheckInline();
            Assert.Equal(Math.Max(sidebar.TagsHeader.DesiredSize.Height, sidebar.TagFilter.DesiredSize.Height),
                header.Bounds.Height, precision: 1);
            foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).Distinct())
            {
                Texts.SetLanguage(language);
                Settle(window);
                TextBlock heading = ById<TextBlock>(sidebar, "BooruMediaTagsCount");
                Assert.Equal(Texts.T("booru.tags.sourceCount", 121), heading.Text);
                if (sidebar.TagFilter.Bounds.Left >= sidebar.TagsHeader.Bounds.Right)
                {
                    CheckInline();
                    double width = heading.Bounds.Width;
                    heading.Measure(Size.Infinity);
                    Assert.True(heading.DesiredSize.Width <= width + 1);
                }
                else Assert.True(sidebar.TagFilter.Bounds.Top >= sidebar.TagsHeader.Bounds.Bottom);
                Assert.Equal("tag_1", sidebar.TagFilter.Text);
            }
            ContextGestures.Click(sidebar.Navigation.Next);
            Settle(window);
            Assert.False(sidebar.TagFilter.IsVisible);

            void CheckInline()
            {
                Assert.True(sidebar.TagFilter.IsEffectivelyVisible);
                Assert.Equal(sidebar.TagsHeader.Bounds.Top + sidebar.TagFilter.Margin.Top, sidebar.TagFilter.Bounds.Top);
                Assert.True(sidebar.TagFilter.Bounds.Left >= sidebar.TagsHeader.Bounds.Right);
                Assert.True(sidebar.TagFilter.Bounds.Width >= 140);
            }
        });

    [Fact]
    public void TagHeadingRemeasuresAcrossLanguagesCountsCollapseAndKeepsFilterFocusAndEnglishCategories() =>
        InWindow((harness, model, view, window) =>
        {
            BooruTag[] BuildTags(int total)
            {
                BooruTag[] typed =
                [
                    new("artist_demo", BooruTagCategory.Artist),
                    new("series_demo", BooruTagCategory.Copyright),
                    new("hero_demo", BooruTagCategory.Character),
                    new("highres", BooruTagCategory.Meta)
                ];
                return typed.Concat(Enumerable.Range(1, total - typed.Length)
                    .Select(i => new BooruTag($"general_{i}", BooruTagCategory.General))).ToArray();
            }

            BooruPostView Post(string id, int count) => BooruPostView.From(BooruUiFixtures.Post(id).Post with { Tags = BuildTags(count) });
            const int wideTagCount = MeowChan.Archive.BooruCatalogStore.MaximumTags;
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, Post("101", 59), Post("102", 121), Post("103", wideTagCount))));
            view.ConfigureMediaSidebarDetails(Config.GetBooruDetailOptions(new Config
            {
                BooruDetailFilterInlineWidth = 320,
                BooruDetailFilterMinimumWidth = 140
            }));
            window.PlatformImpl!.Resize(new Size(1380, 860), WindowResizeReason.User);
            window.Activate();
            Texts.SetLanguage("en");
            Search(model, view);
            Settle(window);

            BooruMediaSidebar sidebar = Sidebar(view);
            Panel header = Assert.IsAssignableFrom<Panel>(sidebar.TagFilter.Parent);
            StackPanel tagsSection = Assert.IsType<StackPanel>(header.Parent);
            TextBlock heading = ById<TextBlock>(sidebar, "BooruMediaTagsCount");

            try
            {
                // Tab / tree order: TagsHeader -> TagFilter -> Tags.
                Assert.Equal(new Control[] { sidebar.TagsHeader, sidebar.TagFilter }, header.Children.ToArray());
                Assert.Equal(new Control[] { header, sidebar.Tags }, tagsSection.Children.ToArray());

                // 59 tags: filter stays hidden and heading takes the full row with no dead height.
                BooruComponentDispatcher.Checkpoint("measuring the sidebar with 59 source tags");
                header.Width = 360;
                Settle(window);
                Assert.False(sidebar.TagFilter.IsVisible);
                Assert.Equal(Texts.T("booru.tags.sourceCount", 59), heading.Text);
                Assert.Equal(sidebar.TagsHeader.Bounds.Height, header.Bounds.Height, precision: 1);
                Assert.Equal(360, sidebar.TagsHeader.Bounds.Width, precision: 1);
                AssertHeadingNotClipped(heading);
                AssertTagsHeaderMetadata(sidebar, heading.Text!, open: true);

                BooruComponentDispatcher.Checkpoint("opening the result with 121 source tags");
                // The filter appears above its threshold, then the heading grows again at the largest supported count.
                ContextGestures.Click(sidebar.Navigation.Next);
                Settle(window);
                Assert.True(sidebar.TagFilter.IsVisible);
                Assert.Equal(Texts.T("booru.tags.sourceCount", 121), heading.Text);
                AssertValidHeaderLayout(sidebar, heading, expectedInline: true);

                BooruComponentDispatcher.Checkpoint("opening the result with 10,000 source tags");
                Assert.True(sidebar.Navigation.Next.IsEffectivelyEnabled,
                    $"The next arrow is disabled at {sidebar.Navigation.Position.Text}, showing {sidebar.CurrentTarget?.Post.PostId}; "
                    + $"visible hits: {string.Join(", ", model.Search.View.VisibleRows.Select(row => row.Post.PostId))}.");
                ContextGestures.Click(sidebar.Navigation.Next);
                BooruComponentDispatcher.WaitUntil(() =>
                {
                    Settle(window);
                    return sidebar.CurrentTarget?.Post.PostId == "103";
                }, "the third result with the largest supported source tag count");
                Assert.True(sidebar.TagFilter.IsVisible);
                Assert.Equal(Texts.T("booru.tags.sourceCount", wideTagCount), heading.Text);
                header.Width = 320;
                Settle(window);
                AssertValidHeaderLayout(sidebar, heading, expectedInline: null);
                header.Width = 360;
                Settle(window);
                AssertValidHeaderLayout(sidebar, heading, expectedInline: true);
                AssertTagsHeaderMetadata(sidebar, heading.Text!, open: true);

                BooruComponentDispatcher.Checkpoint("checking the disclosure after returning to 121 source tags");
                // Back to 121 tags: collapse / expand removes dead height in both inline and two-line forms.
                ContextGestures.Click(sidebar.Navigation.Previous);
                Settle(window);
                foreach (double width in new[] { 360d, 319d })
                {
                    header.Width = width;
                    Settle(window);
                    Assert.True(sidebar.TagFilter.IsVisible);
                    double openHeight = header.Bounds.Height;
                    if (width < 320) Assert.True(openHeight > sidebar.TagsHeader.Bounds.Height + 20);

                    sidebar.SetTagsOpen(false);
                    Settle(window);
                    Assert.False(sidebar.TagFilter.IsVisible);
                    Assert.Equal(sidebar.TagsHeader.Bounds.Height, header.Bounds.Height, precision: 1);
                    Assert.Equal(width, sidebar.TagsHeader.Bounds.Width, precision: 1);
                    AssertHeadingNotClipped(heading);
                    AssertTagsHeaderMetadata(sidebar, heading.Text!, open: false);

                    sidebar.SetTagsOpen(true);
                    Settle(window);
                    Assert.True(sidebar.TagFilter.IsVisible);
                    AssertValidHeaderLayout(sidebar, heading, expectedInline: width >= 320);
                    AssertTagsHeaderMetadata(sidebar, heading.Text!, open: true);
                }

                BooruComponentDispatcher.Checkpoint("checking focus and language changes");
                // Reflow (inline <-> two-line) and live language switches preserve text, caret, focus and parent,
                // keep headings unclipped across all 12 languages, and keep core Booru categories in English.
                header.Width = 360;
                Settle(window);
                sidebar.TagFilter.Text = "general_1";
                sidebar.TagFilter.FlushQuery();
                int matches = BuildTags(121).Count(tag => tag.Name.Contains("general_1", StringComparison.OrdinalIgnoreCase));
                Assert.True(sidebar.TagFilter.Focus(NavigationMethod.Pointer));
                Settle(window);
                sidebar.TagFilter.CaretIndex = 4;
                Settle(window);
                Assert.True(sidebar.TagFilter.IsKeyboardFocusWithin);
                Assert.Equal(4, sidebar.TagFilter.CaretIndex);

                foreach (double width in new[] { 319d, 320d, 480d, 320d })
                {
                    header.Width = width;
                    Settle(window);
                    Assert.Same(header, sidebar.TagFilter.Parent);
                    Assert.Equal("general_1", sidebar.TagFilter.Text);
                    Assert.Equal(4, sidebar.TagFilter.CaretIndex);
                    Assert.True(sidebar.TagFilter.IsKeyboardFocusWithin);
                    AssertValidHeaderLayout(sidebar, heading, expectedInline: width < 320 ? false : null);
                }

                string[] languages = new[] { "en", "ru", "de" }.Concat(Texts.BundledPackCodes()).Distinct().ToArray();
                foreach (string language in languages)
                {
                    Texts.SetLanguage(language);
                    Settle(window);
                    Assert.Same(header, sidebar.TagFilter.Parent);
                    Assert.Equal("general_1", sidebar.TagFilter.Text);
                    Assert.Equal(4, sidebar.TagFilter.CaretIndex);
                    Assert.True(sidebar.TagFilter.IsKeyboardFocusWithin);
                    Assert.Equal(Texts.T("booru.tags.sourceCount", BooruMediaSidebar.FormatTagCount(matches, 121)), heading.Text);
                    AssertValidHeaderLayout(sidebar, heading, expectedInline: null);
                    AssertTagsHeaderMetadata(sidebar, heading.Text!, open: true);
                }

                // Verify core Booru tag category headers stay English across languages when unfiltered.
                sidebar.TagFilter.ClearAndFocus();
                Settle(window);
                foreach (string language in new[] { "en", "de", "ru", "ja", "es" })
                {
                    Texts.SetLanguage(language);
                    Settle(window);
                    foreach (string category in new[] { "Artist", "Copyright", "Character", "General", "Meta" })
                    {
                        DockPanel group = sidebar.Tags.GetVisualDescendants().OfType<DockPanel>()
                            .Single(panel => panel.Name == "BooruPanelTagGroup:" + category);
                        TextBlock groupLabel = group.Children.OfType<TextBlock>().Single();
                        Assert.StartsWith(category, groupLabel.Text, StringComparison.Ordinal);
                    }
                }

                BooruComponentDispatcher.Checkpoint("checking the four dock placements");
                // All four dock placements remain unclipped across en -> ru -> de.
                foreach (MediaSidebarPlacement placement in new[]
                {
                    MediaSidebarPlacement.Right, MediaSidebarPlacement.Left,
                    MediaSidebarPlacement.Bottom, MediaSidebarPlacement.Top
                })
                {
                    view.RestoreMediaSidebarDock(placement, 280);
                    header.Width = placement is MediaSidebarPlacement.Bottom or MediaSidebarPlacement.Top ? 480 : 360;
                    foreach (string language in new[] { "en", "ru", "de" })
                    {
                        Texts.SetLanguage(language);
                        Settle(window);
                        AssertValidHeaderLayout(sidebar, heading, expectedInline: true);
                    }
                }
            }
            finally
            {
                Texts.SetLanguage("en");
            }

            static void AssertHeadingNotClipped(TextBlock heading)
            {
                Assert.Single(heading.TextLayout.TextLines);
                Assert.DoesNotContain(heading.TextLayout.TextLines, line => line.HasCollapsed);
            }

            static void AssertTagsHeaderMetadata(BooruMediaSidebar sidebar, string expectedLabel, bool open)
            {
                string gestures = Texts.T("booru.panel.tagGestures");
                string toggle = Texts.T(open ? "booru.toolbar.hideTags" : "booru.toolbar.showTags");
                Assert.Equal(expectedLabel, AutomationProperties.GetName(sidebar.TagsHeader));
                Assert.Equal(toggle + Environment.NewLine + gestures, AutomationProperties.GetHelpText(sidebar.TagsHeader));
                Assert.Equal(expectedLabel + Environment.NewLine + gestures, ToolTip.GetTip(sidebar.TagsHeader));
            }

            static void AssertValidHeaderLayout(BooruMediaSidebar sidebar, TextBlock heading, bool? expectedInline)
            {
                AssertHeadingNotClipped(heading);
                bool inline = sidebar.TagFilter.Bounds.Left >= sidebar.TagsHeader.Bounds.Right;
                if (expectedInline is { } expected) Assert.Equal(expected, inline);
                if (inline)
                {
                    Assert.Equal(sidebar.TagsHeader.Bounds.Top + sidebar.TagFilter.Margin.Top, sidebar.TagFilter.Bounds.Top);
                    Assert.True(sidebar.TagFilter.Bounds.Width >= 140);
                }
                else
                {
                    Assert.True(sidebar.TagFilter.Bounds.Top >= sidebar.TagsHeader.Bounds.Bottom);
                    Assert.False(sidebar.TagsHeader.Bounds.Intersects(sidebar.TagFilter.Bounds));
                }
            }
        });

    [Fact]
    public void SourceTagsKeepTheFirstCategoriesAndRememberExpandedGroupsAcrossPosts() =>
        InWindow((harness, model, view, window) =>
        {
            Texts.SetLanguage("en");
            BooruTag[] tags = new[] { BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character }
                .SelectMany(category => Enumerable.Range(1, 4).Select(index => new BooruTag($"{category}_{index}".ToLowerInvariant(), category)))
                .Concat(Enumerable.Range(1, 74).Select(index => new BooruTag($"general_{index}", BooruTagCategory.General)))
                .ToArray();
            BooruPostView WithTags(string id) => BooruPostView.From(BooruUiFixtures.Post(id).Post with { Tags = tags });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, WithTags("101"), WithTags("102"))));
            Search(model, view);
            model.Search.SetInput("general_74 -general_73");
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            Assert.Equal(Texts.T("booru.tags.sourceCount", 86), AutomationProperties.GetName(sidebar.TagsHeader));
            foreach (string category in new[] { "artist", "copyright", "character" })
                Assert.Equal(4, Chips().Count(button => button.Name!.StartsWith("BooruPanelTag:" + category, StringComparison.Ordinal)));
            Assert.Equal(30, General().Length);
            Assert.Equal(new[] { "BooruPanelTag:general_73", "BooruPanelTag:general_74" }, General().Take(2).Select(button => button.Name));
            Assert.Contains(WorkspaceChips.Exclude, Assert.IsType<ChipOutline>(General()[0].Content).Classes);
            Assert.Equal(Texts.T("booru.panel.tagGestures"), ToolTip.GetTip(General()[0]));
            Assert.Equal("+ 44 more", More().Content);

            SettlePreview(sidebar, window);
            More().BringIntoView();
            Settle(window);
            ContextGestures.Click(More());
            Assert.Equal(74, General().Length);
            Assert.Equal("Show less", More().Content);
            sidebar.Navigation.Next.BringIntoView();
            Settle(window);
            ContextGestures.Click(sidebar.Navigation.Next);
            Assert.Equal("102", view.CursorPostId);
            Assert.Equal(74, General().Length);
            SettlePreview(sidebar, window);
            More().BringIntoView();
            Settle(window);
            ContextGestures.Click(More());
            Assert.Equal(30, General().Length);
            Button excludedTag = General()[0];
            excludedTag.BringIntoView();
            Settle(window);
            ContextGestures.MenuKey(excludedTag);
            ContextMenu menu = Assert.IsType<ContextMenu>(excludedTag.ContextMenu);
            Assert.Equal("Shift+click", MenuShortcutText.GetText(Assert.Single(menu.Items.OfType<MenuItem>(),
                item => Equals(item.Tag, BooruWorkbenchView.MenuTagExclude))));
            menu.Close();

            Button[] General() => Chips().Where(button => button.Name!.StartsWith("BooruPanelTag:general_", StringComparison.Ordinal)).ToArray();
            Button[] Chips() => sidebar.Tags.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Name?.StartsWith("BooruPanelTag:", StringComparison.Ordinal) == true).ToArray();
            Button More() => ById<Button>(sidebar, "BooruPanelTagLimit:General");
        });

    [Fact]
    public void ShortSideDockScrollsTagsWhilePreviewActionsAndInfoStayReachable() => InWindow((harness, model, view, window) =>
    {
        window.PlatformImpl!.Resize(window.ClientSize.WithHeight(470), WindowResizeReason.User);
        string[] tags = Enumerable.Range(1, 80).Select(index => $"provider_tag_{index}").ToArray();
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", tags: tags))));
        Search(model, view);
        window.Activate();
        view.ApplyMediaSidebarWidthForTests(240);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        SettlePreview(sidebar, window);
        ScrollViewer scroll = sidebar.ContentScroll;
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        Assert.True(sidebar.Tags.IsEffectivelyVisible);
        double preview = In(sidebar.PreviewFrameForTests, sidebar).Top;
        double actions = In(sidebar.Actions, sidebar).Top;
        double info = In(sidebar.Info, sidebar).Top;
        double tagsTop = In(sidebar.TagsHeader, sidebar).Top;
        window.MouseWheel(In(scroll, window).Center, new Vector(0, -1), RawInputModifiers.None);
        Settle(window);
        double move = scroll.Offset.Y;
        Assert.True(move > 0);
        Assert.Equal(preview, In(sidebar.PreviewFrameForTests, sidebar).Top, 0);
        Assert.Equal(actions, In(sidebar.Actions, sidebar).Top, 0);
        Assert.Equal(info, In(sidebar.Info, sidebar).Top, 0);
        Assert.Equal(tagsTop - move, In(sidebar.TagsHeader, sidebar).Top, 0);
        ContextGestures.Click(sidebar.Info);
        Settle(window);
        Assert.NotNull(TopLevel.GetTopLevel(sidebar.Facts));
        Assert.True(sidebar.Facts.IsEffectivelyVisible);
        Assert.DoesNotContain(sidebar.Facts.GetVisualAncestors(), ancestor => ancestor is ScrollViewer);
        Assert.Equal(In(sidebar.Info, sidebar).Top, In(scroll, sidebar).Bottom, 0);
        if (sidebar.IsVisualAncestorOf(sidebar.Facts))
            Assert.True(In(sidebar.Facts, sidebar).Bottom <= sidebar.Bounds.Height);
        else
            Assert.IsType<OverlayPopupHost>(sidebar.Facts.FindAncestorOfType<OverlayPopupHost>());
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
        ChipOutline Outline(string tag) => Assert.IsType<ChipOutline>(SourceTag(sidebar, tag).Content);
        ChipOutline neutral = Outline("blue_eyes");
        Assert.True(neutral.IsEffectivelyVisible);
        TextBlock label = neutral.GetVisualDescendants().OfType<TextBlock>().Single();
        Color fill = ColorOf(neutral.Background);
        Color panel = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Panel"));
        Color text = ColorOf(label.Foreground);
        AssertContrast(fill, panel, 1.5, "pill fill / panel");
        AssertContrast(text, fill, 4.5, "pill text / fill");
        Assert.Equal(24, neutral.Bounds.Height, precision: 0);
        Assert.Equal(11, label.FontSize, precision: 0);
        Assert.Contains("chip-quiet", neutral.Classes);
        Assert.False(neutral.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains(WorkspaceChips.CategoryMark)).IsVisible);
        Assert.Equal(0, neutral.StrokeThickness);
        ChipOutline selected = Outline("cat");
        Assert.Contains(WorkspaceChips.Selected, selected.Classes);
        Assert.Equal(1, selected.StrokeThickness);
        Assert.False(selected.IsDashed);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Accent")), ColorOf(selected.Stroke));

        model.Search.SetInput("cat -blue_eyes");
        Settle(window);
        ChipOutline excluded = Outline("blue_eyes");
        Assert.Contains(WorkspaceChips.Exclude, excluded.Classes);
        Assert.Equal(1, excluded.StrokeThickness);
        Assert.Equal(ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Error")), ColorOf(excluded.Stroke));
        Assert.NotEqual(ColorOf(Outline("cat").Stroke), ColorOf(excluded.Stroke));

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
    public void InlineFactsAndTagGroupsKeepTheirRowsWhenTheDockWidthChanges() => InWindow((harness, model, view, window) =>
    {
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        int[] initial = Measure(560);
        Measure(400);
        Assert.Equal(initial, Measure(560));

        int[] Measure(int width)
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            ExpandInfo(sidebar, window);
            MediaFactGrid grid = Assert.IsType<MediaFactGrid>(sidebar.Facts.Content);
            string[] names = ["Score", "Favorites", "Dimensions", "Size", "Created"];
            Rect[] facts = names.Select(name => In(ById<SelectableTextBlock>(grid, "BooruMedia" + name), grid)).ToArray();
            Assert.Equal(width >= 504 ? 3 : 5, facts.Select(fact => fact.Top).Distinct().Count());
            Assert.True(grid.IsMeasureValid);
            sidebar.ShowFacts(false);

            Button sky = SourceTag(sidebar, "sky");
            Button cat = SourceTag(sidebar, "cat");
            Rect artist = In(Group("Artist"), sidebar.Tags);
            Rect general = In(Group("General"), sidebar.Tags);
            Assert.Equal(artist.Center.Y, In(sky, sidebar.Tags).Center.Y, 0);
            Assert.Equal(general.Center.Y, In(cat, sidebar.Tags).Center.Y, 0);
            Assert.True(artist.Right < In(sky, sidebar.Tags).Left);
            Assert.Equal(artist.X, general.X, precision: 0);
            Assert.True(sidebar.Tags.IsMeasureValid);
            ToggleSourceTags(sidebar);
            return facts.Select(fact => (int)fact.Top).ToArray();
        }

        DockPanel Group(string category) =>
            sidebar.Tags.GetVisualDescendants().OfType<DockPanel>().Single(group => group.Name == "BooruPanelTagGroup:" + category);
    });

    [Fact]
    public void TagFlowsKeepKeyboardOrderNamesAndFocusWhenTheDockReflows() => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage("de");
        BooruTagCategory[] categories =
        [
            BooruTagCategory.Artist, BooruTagCategory.Copyright, BooruTagCategory.Character,
            BooruTagCategory.General, BooruTagCategory.Meta, BooruTagCategory.Unknown
        ];
        string[] labels = ["Artist", "Copyright", "Character", "General", "Meta", "Sonstige"];
        BooruTag[] tags = categories.Select((category, index) => new BooruTag("chip_" + index, category)).ToArray();
        BooruPostView post = BooruPostView.From(BooruUiFixtures.Post("101", rating: BooruRating.Questionable).Post with { Tags = tags });
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, post)));
        view.ApplyMediaSidebarPlacement(MediaSidebarPlacement.Right);
        Search(model, view);
        view.ApplyMediaSidebarWidthForTests(520);
        BooruMediaSidebar sidebar = Sidebar(view);
        SettlePreview(sidebar, window);
        Button[] chips = tags.Select(tag => SourceTag(sidebar, tag.Name)).ToArray();
        BooruSidebarTagGroups groups = Assert.IsType<BooruSidebarTagGroups>(sidebar.Tags.Content);
        TextBlock[] headings = categories.Select(category => groups.GetVisualDescendants().OfType<DockPanel>()
            .Single(heading => heading.Name == "BooruPanelTagGroup:" + category).Children.OfType<TextBlock>().Single()).ToArray();
        Assert.Equal(labels, headings.Select(heading => heading.Text));
        string?[] names = chips.Select(AutomationProperties.GetName).ToArray();
        Assert.Equal(tags.Select(tag => Texts.T("booru.ui.tags.addFor", tag.Name, Texts.T("booru.ui.tagCategory." + tag.Category))), names);

        var rating = ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating");
        AssertFlows();
        view.ApplyMediaSidebarWidthForTests(300);
        Settle(window);
        Assert.True(chips[4].IsFocused);
        AssertFlows();

        foreach (MediaSidebarPlacement dock in new[] { MediaSidebarPlacement.Bottom, MediaSidebarPlacement.Top })
        {
            view.ApplyMediaSidebarPlacement(dock);
            Settle(window);
            Assert.True(sidebar.IsBottomDock);
            Assert.Equal(dock == MediaSidebarPlacement.Bottom, view.IsMediaSidebarAtBottom);
            AssertFlows();
        }

        void AssertFlows()
        {
            Assert.True(In(headings[5], groups).Bottom < In(headings[3], groups).Top);
            Assert.True(In(rating, groups).Bottom < In(headings[3], groups).Top);
            Assert.Equal(In(headings[0], groups).Left, In(headings[3], groups).Left, 0);
            Assert.True(In(headings[4], groups).Top >= In(headings[3], groups).Top - 1);
            Assert.Equal(names, chips.Select(AutomationProperties.GetName));
            AssertTabOrder([0, 1, 2, 5]);
            ContextGestures.KeyStroke(chips[5], Key.Tab, PhysicalKey.Tab);
            Assert.Same(rating, window.FocusManager!.GetFocusedElement());
            ContextGestures.KeyStroke(rating, Key.Tab, PhysicalKey.Tab);
            Assert.Same(chips[3], window.FocusManager!.GetFocusedElement());
            ContextGestures.KeyStroke(chips[3], Key.Tab, PhysicalKey.Tab);
            Assert.Same(chips[4], window.FocusManager!.GetFocusedElement());
        }

        void AssertTabOrder(int[] order)
        {
            Assert.True(chips[order[0]].Focus(NavigationMethod.Tab));
            for (int step = 1; step < order.Length; step++)
            {
                ContextGestures.KeyStroke(chips[order[step - 1]], Key.Tab, PhysicalKey.Tab);
                Assert.Same(chips[order[step]], window.FocusManager!.GetFocusedElement());
            }
        }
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
            Assert.False(sidebar.Facts.IsEffectivelyVisible);
            Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:" + postId);
            Button more = ById<Button>(sidebar, "BooruPanelPostActions:" + postId);
            Assert.Equal(In(more, sidebar).Y, In(load, sidebar).Y);
            Assert.Equal(Texts.T("settings.save"), Assert.IsType<IconLabel>(load.Content).Text);
            ActivateSidebarAction(sidebar, postId, BooruWorkbenchView.MenuCopyLink);
            ActivateSidebarAction(sidebar, postId, BooruWorkbenchView.MenuOpenPost);
            Assert.Equal(canonical, Assert.Single(harness.Links.Copied));
            Assert.Equal(canonical, Assert.Single(harness.Links.Opened));

            view.ApplyMediaSidebarWidthForTests(240);
            Settle(window);
            Assert.Equal(240, sidebar.Bounds.Width);
            ExpandInfo(sidebar, window);
            Assert.Equal(SizeText.Format(expectedBytes), Fact<SelectableTextBlock>(sidebar, "BooruMediaSize").Text);
            Button source = Fact<Button>(sidebar, "BooruMediaSource");
            Assert.Equal("Konachan", Assert.IsType<TextBlock>(source.Content).Text);
            source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(canonical, harness.Links.Opened.Last());
            SelectableTextBlock file = Fact<SelectableTextBlock>(sidebar, "BooruMediaFile");
            Assert.Equal("PNG", file.Text);
            AssertDescription(file, fullFile);
            Assert.Single(file.TextLayout.TextLines);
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
    public void DownloadCancelRetryKeepTheActionRowStableAndSavedShowsAnArchiveLink(int width) => InWindow((harness, model, view, window) =>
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
        Button load = WaitFor(BooruWorkbenchView.LoadPrefix);
        double initial = Neighbor();
        Button menuButton = ById<Button>(sidebar, "BooruPanelPostActions:101");
        Rect navigation = In(sidebar.Navigation, sidebar), actions = In(menuButton, sidebar);
        Assert.True(navigation.Right <= actions.Left,
            $"Navigation {navigation} overlaps the post actions button {actions} at {width} DIP.");
        // FitActions switches the navigation and action widths together. Wait
        // for the compositor to expose this exact button at its arranged center.
        string route = BooruComponentDispatcher.Wait(ContextGestures.TraceCenterClickAsync(window, menuButton, MouseButton.Left));
        Assert.True(menuButton.ContextMenu != null,
            $"Post actions at {width} DIP, attached={menuButton.IsAttachedToVisualTree()}, enabled={menuButton.IsEffectivelyEnabled}, {route}");
        ContextMenu menu = Assert.IsType<ContextMenu>(menuButton.ContextMenu);
        Assert.False(Assert.Single(MediaMenuBuilder.MenuItems(menu), item => AutomationProperties.GetAutomationId(item)
            == BooruWorkbenchView.MenuFindSimilar).IsEnabled);
        menu.Close();
        Assert.Contains("primary", load.Classes);
        ContextGestures.Click(load);
        Button cancel = WaitFor(BooruWorkbenchView.CancelLoadPrefix);
        Assert.Equal(initial, Neighbor(), precision: 0);
        Assert.DoesNotContain("primary", cancel.Classes);
        Assert.True(Assert.Single(((Panel)cancel.Content!).Children.OfType<ProgressBar>()).IsIndeterminate);
        pending.SetResult(new BooruLoadResult(BooruLoadStatus.Failed, BooruCodes.SourceUnavailable));
        Button retry = WaitFor(BooruWorkbenchView.RetryLoadPrefix);
        Assert.Equal(initial, Neighbor(), precision: 0);
        Assert.Contains("primary", retry.Classes);
        Assert.NotEmpty(AutomationProperties.GetHelpText(retry)!);
        ExpandInfo(sidebar, window);
        Assert.False(string.IsNullOrWhiteSpace(Fact<SelectableTextBlock>(sidebar, "BooruMediaOriginal").Text));
        ContextGestures.Click(sidebar.Info);
        Assert.False(sidebar.Facts.IsEffectivelyVisible);
        ContextGestures.Click(retry);
        ExpandInfo(sidebar, window);
        Button? archive = null;
        BooruComponentDispatcher.WaitUntil(() =>
        {
            Settle(window);
            archive = sidebar.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "BooruPanelBooruShowInMedia:101");
            return archive?.IsEnabled == true;
        }, "the archive link");
        Assert.DoesNotContain("primary", archive!.Classes);
        Assert.True(archive.IsEffectivelyVisible);
        Assert.DoesNotContain(sidebar.Actions.Children, button => button.Name == "BooruPanelBooruLoad:101");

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

        double Neighbor() => In(ById<Button>(sidebar, "BooruPanelPostActions:101"), sidebar.Actions).Right;
    });

    private static void AssertDescription(Control control, string expected)
    {
        Assert.Equal(expected, AutomationProperties.GetName(control));
        Assert.Equal(expected, ToolTip.GetTip(control));
    }

    public static IEnumerable<object[]> ActionLanguagesAndThemes() =>
        new[] { "en", "de" }.Concat(Texts.BundledPackCodes())
            .SelectMany(language => new[] { false, true }.Select(dark => new object[] { language, dark }));

    [Theory]
    [MemberData(nameof(ActionLanguagesAndThemes))]
    public void ActionsFitOneLineAndReturnToTheSamePresentation(string language, bool dark) => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage(language);
        Assert.Equal(language, Texts.Language);
        ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        BooruMediaSidebar sidebar = Sidebar(view);
        Grid actions = sidebar.Actions;
        string[] initial = Measure(560, capture: true);
        Measure(240);
        Measure(320, capture: true);
        Measure(400, capture: true);
        Assert.Equal(initial, Measure(560));
        view.SetResultView(BooruResultView.Grid, save: false);
        Measure(360);
        Measure(420);

        string[] Measure(int width, bool capture = false)
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.Equal(theme, window.ActualThemeVariant);
            Assert.Equal(width, sidebar.Bounds.Width);
            Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
            Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
            Button[] shown = actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
            output.WriteLine($"{window.ActualThemeVariant} · {language} · {width} DIP · " +
                string.Join(", ", shown.Select(button => $"{button.Name} {button.Bounds.Width:F0} DIP")));
            Assert.Contains(load, shown);
            Assert.Contains(more, shown);
            string gestures = Texts.T("booru.panel.tagGestures");
            Assert.Contains(gestures, Assert.IsType<string>(ToolTip.GetTip(sidebar.TagsHeader)));
            Assert.Contains(gestures, Assert.IsType<string>(AutomationProperties.GetHelpText(sidebar.TagsHeader)));
            Assert.Single(shown.Select(button => In(button, actions).Y).Distinct());
            Assert.All(shown, button =>
            {
                Assert.True(button.Focusable && button.IsTabStop);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.InRange(In(button, actions).Right, 0, actions.Bounds.Width + 0.5);
            });
            Assert.Equal(actions.Bounds.Width, In(load, actions).Right, precision: 0);
            Assert.Contains("primary", load.Classes);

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
            MenuItem[] entries = MediaMenuBuilder.MenuItems(popup).ToArray();
            Assert.NotEmpty(entries);
            foreach ((string id, string prefix) in new[] { (BooruWorkbenchView.MenuCopyLink, BooruWorkbenchView.CopyLinkPrefix),
                (BooruWorkbenchView.MenuOpenPost, BooruWorkbenchView.OpenPostPrefix) })
            {
                Button link = ById<Button>(sidebar, "BooruPanel" + prefix + "101");
                MenuItem entry = Assert.Single(entries, item => AutomationProperties.GetAutomationId(item) == id);
                Assert.True(entry.IsEffectivelyEnabled && entry.Focusable);
                Assert.NotNull(MenuIcons.KeyOf(entry));
                if (link.IsEffectivelyVisible) Assert.True(link.IsEnabled);
            }
            popup.Close();
            return shown.Select(button => button.Name + ":" + (button.Content as IconLabel)?.Text).ToArray();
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
