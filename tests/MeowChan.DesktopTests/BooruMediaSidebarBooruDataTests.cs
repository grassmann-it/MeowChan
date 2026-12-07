using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruMediaSidebarBooruDataTests
{
    [Fact]
    public void OpenFactsAndCollapsedSummaryShowWhatTheProviderDelivered() => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage("en");
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("101", rating: BooruRating.Questionable, score: 12,
                tags: ["cat", "blue_eyes", "sky", "ice_bear"]))));
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        SelectableTextBlock rating = ById<SelectableTextBlock>(sidebar, "BooruMediaRating");
        Assert.Equal(BooruText.Rating(BooruRating.Questionable), rating.Text);
        AssertDescription(rating, Texts.T("booru.rating.badge", rating.Text));
        Assert.True(ById<Border>(sidebar, "BooruMediaRatingDot").IsEffectivelyVisible);
        Assert.Equal("12", ById<SelectableTextBlock>(sidebar, "BooruMediaScore").Text);
        Assert.Contains("Danbooru", AutomationProperties.GetName(ById<SelectableTextBlock>(sidebar, "BooruMediaSource")));

        TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary");
        Assert.False(summary.IsEffectivelyVisible);
        ContextGestures.Click(sidebar.Info);
        Settle(window);
        Assert.True(summary.IsEffectivelyVisible);
        Assert.Equal(string.Join(" · ", rating.Text, Texts.T("booru.ui.result.short.score", "12"),
            MediaFactGrid.FormatDimensions(1920, 1080), SizeText.Format(1_234_567)), summary.Text);
        Assert.True(In(sidebar.Actions, sidebar).Bottom < In(sidebar.Info, sidebar).Top);
        Assert.True(In(sidebar.Info, sidebar).Bottom < In(sidebar.TagsHeader, sidebar).Top);
        Assert.InRange(In(summary, sidebar).Right, 1, sidebar.Bounds.Width);
        AssertNoLocalEditing(sidebar);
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
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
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
            BooruPost post = BooruUiFixtures.Post("101", rating: rating, rawRating: raw, score: -7).Post;
            BooruPostView row = BooruPostView.From(post with
            {
                RawRating = raw,
                Tags = null,
                Fields = post.Fields & ~BooruFieldPresence.Tags
            });
            harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page(query, page, true, row)));
            Search(model, view);
            Settle(window);
            BooruMediaSidebar sidebar = Sidebar(view);
            ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
            SelectableTextBlock ratingFact = ById<SelectableTextBlock>(sidebar, "BooruMediaRating");
            SelectableTextBlock scoreFact = ById<SelectableTextBlock>(sidebar, "BooruMediaScore");
            TextBlock summary = ById<TextBlock>(sidebar, "BooruMediaInfoSummary");
            string ratingText = BooruText.Rating(rating) + (raw is null ? "" : " (" + raw + ")");
            string scoreText = (-7).ToString(Texts.Culture);
            string ratingName = Texts.T("booru.rating.badge", ratingText);
            string scoreName = Texts.T("booru.media.provider.score", scoreText);

            AssertFactsOpen();
            if (raw is not null)
            {
                CopyFact(ratingFact, ratingText);
                CopyFact(scoreFact, scoreText);
            }
            ContextGestures.Click(info);
            Assert.False(ratingFact.IsEffectivelyVisible);
            Assert.False(scoreFact.IsEffectivelyVisible);
            Assert.True(summary.IsEffectivelyVisible);
            Assert.StartsWith(ratingText + " · " + Texts.T("booru.ui.result.short.score", scoreText), summary.Text);
            ContextGestures.Click(info);
            AssertFactsOpen();

            void AssertFactsOpen()
            {
                Assert.True(ratingFact.IsEffectivelyVisible);
                Assert.True(scoreFact.IsEffectivelyVisible);
                Assert.Equal(ratingText, ratingFact.Text);
                Assert.Equal(scoreText, scoreFact.Text);
                AssertDescription(ratingFact, ratingName);
                AssertDescription(scoreFact, scoreName);
                Assert.False(summary.IsEffectivelyVisible);
            }

            void CopyFact(SelectableTextBlock fact, string expected)
            {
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
            Search(model, view);
            BooruMediaSidebar sidebar = Sidebar(view);
            ToggleButton info = ById<ToggleButton>(sidebar, "BooruMediaInfo");
            ContextGestures.Click(info);
            ScrollViewer tags = ById<ScrollViewer>(sidebar, "BooruMediaTags");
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
    public void AShortPanelFoldsFactsWithoutSavingAndTheShortcutSavesTheUsersChoice() => InWindow((harness, model, view, window) =>
    {
        Config config = new() { MediaSidebarInfo = "On", MediaSidebarFacts = true };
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
        Assert.True(sidebar.FactsFoldedForHeight);
        Assert.False(sidebar.Info.IsChecked);
        Assert.True(config.SidebarFactsVisible);
        Assert.Equal(0, saves);
        Assert.True(ById<TextBlock>(sidebar, "BooruMediaInfoSummary").IsEffectivelyVisible);

        Assert.True(sidebar.Info.Focus(NavigationMethod.Tab));
        window.KeyPress(Key.I, Avalonia.Input.Raw.RawInputModifiers.Shift, PhysicalKey.I, null);
        Settle(window);
        Assert.True(sidebar.Info.IsChecked);
        Assert.Equal(1, saves);
        Assert.True(config.MediaSidebarFacts);
        Assert.False(ById<TextBlock>(sidebar, "BooruMediaInfoSummary").IsEffectivelyVisible);
        window.KeyPress(Key.I, Avalonia.Input.Raw.RawInputModifiers.Shift, PhysicalKey.I, null);
        Settle(window);
        Assert.False(sidebar.Info.IsChecked);
        Assert.Equal(2, saves);
        Assert.False(config.MediaSidebarFacts);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuietPillsUseReadableFillAndHaveDistinctSearchAndExclusionOutlines(bool dark) => InWindow((harness, model, view, window) =>
    {
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        ChipOutline Outline(string tag) => Assert.IsType<ChipOutline>(ById<Button>(sidebar, "BooruPanelTag:" + tag).Content);
        ChipOutline neutral = Outline("blue_eyes");
        TextBlock label = neutral.GetVisualDescendants().OfType<TextBlock>().Single();
        Color fill = ColorOf(neutral.Background);
        Color panel = ColorOf(window.FindResource(window.ActualThemeVariant, "Workspace.Panel"));
        Color text = ColorOf(label.Foreground);
        Assert.True(ContrastRules.Contrast(ThemePalette.Hex(fill), ThemePalette.Hex(panel)) >= 1.5);
        Assert.True(ContrastRules.Contrast(ThemePalette.Hex(text), ThemePalette.Hex(fill)) >= 4.5);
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

        static Color ColorOf(object? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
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
    public void ActionsFitOneLineAndReturnToTheSamePresentation(string language, bool dark) => InWindow((harness, model, view, window) =>
    {
        Texts.SetLanguage(language);
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        harness.Serve(pages: 1, perPage: 1);
        Search(model, view);
        view.SetResultView(BooruResultView.Gallery, save: false);
        BooruMediaSidebar sidebar = Sidebar(view);
        ActionLabelRow actions = sidebar.Actions;
        Button load = ById<Button>(sidebar, "BooruPanelBooruLoad:101");
        Button copy = ById<Button>(sidebar, "BooruPanelBooruCopyLink:101");
        Button open = ById<Button>(sidebar, "BooruPanelBooruOpenPost:101");
        Button more = ById<Button>(sidebar, "BooruPanelPostActions:101");
        string[] initial = Measure(560);
        foreach (int width in new[] { 240, 320, 400 }) Measure(width);
        Assert.Equal(initial, Measure(560));

        string[] Measure(int width)
        {
            view.ApplyMediaSidebarWidthForTests(width);
            Settle(window);
            Assert.Equal(width, sidebar.Bounds.Width);
            Button[] shown = actions.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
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

            List<VisualClipGuard.Finding> findings = [];
            VisualClipGuard.Inspect(window, finding =>
            {
                if (finding.Path.Contains("/BooruMediaActions/", StringComparison.Ordinal)) findings.Add(finding);
            });
            Assert.Empty(findings);
            ContextGestures.Click(more);
            ContextMenu popup = Assert.IsType<ContextMenu>(more.ContextMenu);
            string?[] ids = popup.Items.OfType<MenuItem>().Select(AutomationProperties.GetAutomationId).ToArray();
            Assert.True(ids.Length >= 2);
            Assert.Equal(!ActionLabelRow.OnRow(copy), ids.Contains(BooruWorkbenchView.MenuCopyLink));
            Assert.Equal(!ActionLabelRow.OnRow(open), ids.Contains(BooruWorkbenchView.MenuOpenPost));
            popup.Close();
            return shown.Select(button => button.Content is GalleryToolbarActionContent content && content.ShowLabel
                ? content.Text : button.Name!).ToArray();
        }
    });
}
