using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;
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

    [Fact]
    public void ClickRemovesIncludedTagAndShiftStillExcludes() => InWindow((harness, model, view, window) =>
    {
        harness.Serve();
        view.SetResultView(BooruResultView.Grid, save: false);
        Search(model, view);
        BooruMediaSidebar sidebar = Sidebar(view);
        model.Search.SetInput("cat BLUE_EYES");
        Button selected = SourceTag(sidebar, "blue_eyes");
        selected.BringIntoView();
        ContextGestures.MenuKey(selected);
        ContextMenu menu = Assert.IsType<ContextMenu>(selected.ContextMenu);
        Assert.Equal(Texts.T("booru.panel.tagAddGesture"), MenuShortcutText.GetText(
            Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, BooruWorkbenchView.MenuTagRemove))));
        menu.Close();
        ContextGestures.Click(SourceTag(sidebar, "blue_eyes"));
        Assert.Equal("cat", model.Search.View.Input);
        Assert.True(Hit(view, "101").IsFocused);
        ContextGestures.Click(SourceTag(sidebar, "cat"), modifiers: RawInputModifiers.Shift);
        Assert.Equal("-cat", model.Search.View.Input);
        ContextGestures.Click(SourceTag(sidebar, "cat"));
        Assert.Equal("cat", model.Search.View.Input);
        ContextGestures.Click(SourceTag(sidebar, "cat"));
        Assert.Empty(model.Search.View.Input);
        Assert.Equal(1, harness.Search.Requests);
    });

    [Fact]
    public void FilterSearchesCollapsedTagsLocallyFromSixtyAndResetsBetweenPosts() => InWindow((harness, model, view, window) =>
    {
        harness.Search.OnSearch = (query, page, _) => Task.FromResult(BooruCallResult<BooruResultPage>.Ok(
            BooruUiFixtures.Page(query, page, true, Post("101", 60), Post("102", 61), Post("103", 59))));
        Search(model, view);
        view.ApplyMediaSidebarWidthForTests(240);
        Settle(window);
        BooruMediaSidebar sidebar = Sidebar(view);
        SearchBox filter = sidebar.TagFilter;
        Assert.True(filter.IsEffectivelyVisible && filter.Focus());
        filter.Text = "TAG_60";
        filter.FlushQuery();
        Button last = SourceTag(sidebar, "tag_60");
        Assert.True(filter.IsFocused);
        Assert.Single(sidebar.Tags.GetVisualDescendants().OfType<Button>());
        filter.Text = "60";
        filter.FlushQuery();
        Assert.Same(last, SourceTag(sidebar, "tag_60"));
        filter.Text = "missing";
        filter.FlushQuery();
        Assert.Contains(sidebar.Tags.GetVisualDescendants().OfType<TextBlock>(),
            label => label.Text == Texts.T("emptyState.filtered.title"));
        Assert.True(ById<SelectableTextBlock>(sidebar.Tags, "BooruMediaRating").IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.tags.sourceCount", "0/60"), AutomationProperties.GetName(sidebar.TagsHeader));
        ContextGestures.KeyStroke(filter, Key.Escape, PhysicalKey.Escape);
        Assert.False(filter.HasText);
        Assert.True(SourceTag(sidebar, "tag_1").IsEffectivelyVisible);
        filter.Text = "tag_60";
        filter.FlushQuery();
        ContextGestures.Click(sidebar.Navigation.Next);
        Assert.Equal("102", view.CursorPostId);
        Assert.True(filter.IsEffectivelyVisible && !filter.HasText);
        Assert.True(SourceTag(sidebar, "tag_1").IsEffectivelyVisible);
        ContextGestures.Click(sidebar.Navigation.Next);
        Assert.Equal("103", view.CursorPostId);
        Assert.False(filter.IsEffectivelyVisible);
        Assert.Equal("cat", model.Search.View.Input);
        Assert.Equal(1, harness.Search.Requests);
    });

    [Fact]
    public void GalleryUsesAccentForSavingOnStageInDetailsAndInViewer() => InWindow((harness, model, view, window) =>
    {
        harness.Serve();
        Search(model, view);
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows[0].CanLoad, "save available");
        BooruResultRowView row = model.Search.View.Rows[0];
        Assert.True(view.OpenGallery("101"));
        ContextGestures.Settle(window);
        Check(ById<Button>(Sidebar(view), "BooruPanelBooruLoad:101"));
        view.RestoreMediaSidebar(open: false);
        Settle(window);
        Check(view.Gallery.DownloadButton);

        BooruGalleryToolbar toolbar = new("BooruViewer", popout: true);
        window.Content = toolbar;
        toolbar.Present(row, 0, 3, selected: false);
        Settle(window);
        Check(toolbar.Download);

        void Check(Button save)
        {
            Assert.True(save.IsEffectivelyVisible && save.IsEffectivelyEnabled);
            Assert.Equal(Colour("Workspace.Accent"), Assert.IsAssignableFrom<ISolidColorBrush>(save.Background).Color);
            Assert.Equal(Colour("Workspace.OnAccent"), Assert.IsAssignableFrom<ISolidColorBrush>(save.Foreground).Color);
        }

        Color Colour(string name) => Assert.IsAssignableFrom<ISolidColorBrush>(window.FindResource(window.ActualThemeVariant, name)).Color;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedFileGroupFollowsAllPostActions(bool grid) => InWindow((harness, model, view, window) =>
    {
        harness.Serve();
        harness.Queue.States["102"] = BooruLocalState.Loaded;
        view.SetResultView(grid ? BooruResultView.Grid : BooruResultView.List, save: false);
        Search(model, view);
        BooruComponentDispatcher.WaitUntil(() => model.Search.View.Rows[1].Load == BooruRowLoad.AlreadyLoaded, "saved hit");
        foreach (string id in new[] { "101", "102" })
        {
            Border hit = Hit(view, id);
            ContextGestures.MenuKey(hit);
            ContextMenu menu = Assert.IsType<ContextMenu>(hit.ContextMenu);
            var entries = MenuProbe.Entries(menu);
            var ids = entries.Select(entry => entry.Id).ToList();
            int heading = ids.IndexOf("booru.menu.saved-file");
            if (id == "101")
            {
                Assert.Equal(-1, heading);
                Assert.DoesNotContain("favorites.toggle", ids);
            }
            else
            {
                Assert.True(heading > 0);
                Assert.Equal(Texts.T("media.fact.saved"), entries[heading].Item.Header);
                Assert.False(entries[heading].Enabled);
                foreach (string post in new[] { "gallery.open", BooruWorkbenchView.MenuOpenPost, "media.menu.group.copy" })
                    Assert.InRange(ids.IndexOf(post), 0, heading - 1);
                Assert.DoesNotContain(BooruWorkbenchView.MenuLoad, ids);
                var copies = Assert.Single(entries, entry => entry.Id == "media.menu.group.copy").Children;
                var postLink = Assert.Single(copies, entry => entry.Id == BooruWorkbenchView.MenuCopyLink);
                var localFile = Assert.Single(copies, entry => entry.Id == "media.copy-file");
                Assert.True(postLink.Section < localFile.Section);
                Assert.Equal("favorites.toggle", ids[heading + 1]);
                Assert.True(ids.IndexOf("media.details") > heading);
            }
            menu.Close();
        }
    });

    private static BooruPostView Post(string id, int count) => BooruPostView.From(BooruUiFixtures.Post(id).Post with
    {
        Tags = Enumerable.Range(1, count).Select(i => new BooruTag($"tag_{i}", BooruTagCategory.General)).ToArray()
    });
}
