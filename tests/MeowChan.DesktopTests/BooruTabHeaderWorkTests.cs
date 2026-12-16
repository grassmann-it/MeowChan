using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Persistence;
using MeowChan.PluginHost.Http;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruTabHeaderWorkTests
{
    [Fact]
    public void ParkedHeaderRedactsOnceWithoutCheckingCachedPreviews() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        int rowChecks = 0, previewLookups = 0;
        bool hideSecond = false;
        harness.Queue.OnResolveContent = post =>
        {
            rowChecks++;
            return hideSecond && post.PostId == "42" ? null : post;
        };
        SourceDescription source = new("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.Previews, [], [new("cdn.donmai.us", HttpHostPurpose.PreviewMedia)], new("1", []));
        using HttpClient client = new();
        using BooruPreviewHttp http = new(client, source);
        BooruHostPreviewPort previews = new(http, source.SourceId, currentHttp: () =>
        {
            previewLookups++;
            return http;
        });
        using BooruWorkbenchView view = new(new BooruWorkbenchServices(harness.Search, harness.Queue, harness.Watchers,
            previews, harness.Clock));
        view.ApplyListProfile(new Config { BooruTabTitleFormat = "{query} ({count})" });
        view.RestoreSearchTabs(new BooruSearchTabState(0,
        [
            null,
            new("danbooru", BooruPostKey.DefaultInstance, null, "cat", Draft: new(BooruTabDraftKind.Tags, "dog"), Rows:
            [
                new(BooruUiFixtures.Post("41").Post, BooruUiFixtures.Png(41)),
                new(BooruUiFixtures.Post("42").Post, BooruUiFixtures.Png(42))
            ])
        ]), tabLimit: 2, resultLimit: 20);
        view.Model.Search.ReleaseParkedPreviews();
        Dispatcher.CurrentDispatcher.RunJobs();
        int parked = view.SearchTabs.Ids[1];
        TabItem item = view.GetLogicalDescendants().OfType<TabControl>()
            .Single(control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.TabsName)
            .Items.OfType<TabItem>().Single(tab => Equals(tab.Tag, parked));

        CheckRender("cat (2)");
        hideSecond = true;
        CheckRender("cat (1)");
        Assert.True(view.SearchTabs.Rename(parked, "Reference"));
        Dispatcher.CurrentDispatcher.RunJobs();
        CheckRender("Reference");

        void CheckRender(string title)
        {
            rowChecks = previewLookups = 0;
            view.ForceRebuildForTests();
            Assert.Equal(title, AutomationProperties.GetName(item));
            string help = Assert.IsType<string>(AutomationProperties.GetHelpText(item));
            Assert.Contains("cat", help);
            Assert.Contains("dog", help);
            Assert.True(rowChecks == 2 && previewLookups == 0,
                $"Expected 2 parked row checks and 0 preview lookups, got {rowChecks} and {previewLookups}.");
        }
    });
}
