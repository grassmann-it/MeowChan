using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.PluginSdk;
using static MeowChan.DesktopTests.BooruMediaSidebarTests;

namespace MeowChan.DesktopTests;

[Collection("Booru exact navigation")]
public sealed class BooruSidebarInteractionTests
{
    [Fact]
    public void TypingReusesButtonsUntilAPostTagChangesState() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Post("101", 80))));
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        Button first = SourceTag(sidebar, "tag_1");
        foreach (string input in new[] { "t", "ta", "tag_", "tag_8x" })
        {
            model.Search.SetInput(input);
            Assert.Same(first, SourceTag(sidebar, "tag_1"));
        }

        model.Search.SetInput("tag_80");
        Button selected = SourceTag(sidebar, "tag_80");
        Assert.Same(selected, sidebar.Tags.GetVisualDescendants().OfType<Button>().First(b => b.Name?.StartsWith("BooruPanelTag:") == true));
        Assert.Contains(WorkspaceChips.Selected, Assert.IsType<ChipOutline>(selected.Content).Classes);
        model.Search.SetInput("TAG_80 other");
        Assert.Same(selected, SourceTag(sidebar, "tag_80"));
        model.Search.SetInput("-tag_80");
        Assert.Contains(WorkspaceChips.Exclude, Assert.IsType<ChipOutline>(SourceTag(sidebar, "tag_80").Content).Classes);
        Assert.Equal(1, harness.Search.Requests);
    });

    private static BooruPostView Post(string id, int count) => BooruPostView.From(BooruUiFixtures.Post(id).Post with
    {
        Tags = Enumerable.Range(1, count).Select(i => new BooruTag($"tag_{i}", BooruTagCategory.General)).ToArray()
    });
}
