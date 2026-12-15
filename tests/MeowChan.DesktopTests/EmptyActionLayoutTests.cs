using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.PluginSdk;
using MeowChan.Rules;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class EmptyActionLayoutTests
{
    private static void CheckActions(Window window, WorkspaceEmptyState state, params string[] names)
    {
        foreach (double width in new[] { 320d, 420d })
        {
            state.MaxWidth = width;
            ContextGestures.Settle(window);
            Assert.Equal(width, state.Bounds.Width);
            var actions = state.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Assert.Equal(names, actions.Select(b => b.Name));
            foreach (Button button in actions)
            {
                Assert.Equal(width, button.Bounds.Width);
                Assert.Equal(32, button.Bounds.Height);
                Assert.Equal(HorizontalAlignment.Center, button.HorizontalContentAlignment);
                Assert.Equal(8, Assert.Single(button.GetVisualDescendants().OfType<IconLabel>()).LabelGap);
            }
            if (actions.Length == 2) Assert.Equal(8, actions[1].Bounds.Top - actions[0].Bounds.Bottom);
        }
    }

    [Fact]
    public void RuleCreationStaysFullWidthBelowTheOptionalTemplate() => BooruComponentDispatcher.Run(() =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        RulesPage rules = new() { IsAvailable = true };
        Window window = new() { Content = rules, Width = 1000, Height = 800 };
        try
        {
            window.Show();
            var state = rules.FindControl<WorkspaceEmptyState>("RulesOverviewEmpty")!;
            CheckActions(window, state, "CreateFirstRuleButton");
            RuleTemplateSet templates = new("test", [new RuleTemplate(Guid.NewGuid(), "Test", MediaTypeSelection.All)]);
            rules.AttachTemplateServices(() => Task.FromResult(new RuleTemplateLoadResult(templates, null, false)),
                (_, _) => throw new InvalidOperationException());
            CheckActions(window, state, "StartFromTemplateButton", "CreateFirstRuleButton");
        }
        finally { rules.EndLifetime(); window.Close(); }
    });

    [Fact]
    public void EmptyReaderGroupOffersOneFullWidthAction() => BooruComponentDispatcher.Run(async () =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        using TempDirectory fixture = new();
        await using DesktopSessionHost host = new(fixture.Path, Array.Empty<IImageBoard>());
        await host.StartAsync();
        ReaderGroupsDialog dialog = new(host);
        try
        {
            dialog.Show();
            var state = dialog.FindControl<WorkspaceEmptyState>("GroupEmptyState")!;
            await BooruTestSupport.WaitAsync(() => state.IsEffectivelyVisible, "empty reader groups");
            CheckActions(dialog, state, "GroupEmptyCreate");
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void BooruRefreshesHelpWhenOnlyTheCountChangesAndStretchesEitherAction() => BooruComponentDispatcher.Run(async () =>
    {
        using var platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        BooruContentSettings settings = new(BooruPostClaimRating.General, "", []);
        BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            Content = new(new(BooruContentProfileState.Ready, settings, new BooruContentFilter(1, settings)))
        };
        var hidden = BooruUiFixtures.Post("1", rating: BooruRating.Explicit);
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            page == 1 ? BooruUiFixtures.Page(query, page, false, hidden)
                : BooruUiFixtures.Page(query, page, true, BooruUiFixtures.Post("2", rating: BooruRating.Explicit),
                    BooruUiFixtures.Post("3", rating: BooruRating.Explicit))));
        using BooruPage page = new(services);
        page.View.EditContent = () => { };
        Window window = new() { Width = 1440, Height = 900, Content = page };
        try
        {
            window.Show();
            var search = page.Model.Search;
            await BooruTestSupport.SearchAsync(search, "cat");
            var state = Assert.Single(page.GetVisualDescendants().OfType<WorkspaceEmptyState>(), s => s.Name == "BooruEmptySearchResults");
            CheckActions(window, state, "BooruEmptyOpenRules");
            string? title = state.Title;
            string? first = state.Sentence!.Text;
            Assert.Equal(first, AutomationProperties.GetHelpText(state));
            await search.GoToPageAsync(2);
            ContextGestures.Settle(window);
            Assert.Equal(2, search.View.HiddenCount);
            Assert.Equal(title, state.Title);
            Assert.NotEqual(first, state.Sentence.Text);
            Assert.Equal(state.Sentence.Text, AutomationProperties.GetHelpText(state));

            harness.Serve(pages: 1);
            await BooruTestSupport.SearchAsync(search, "sky");
            search.SetLoadFilter(BooruLoadFilter.Saved);
            CheckActions(window, state, "BooruResetLoadFilter");
        }
        finally { window.Close(); }
    });
}
